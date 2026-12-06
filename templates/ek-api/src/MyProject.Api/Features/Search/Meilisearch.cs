using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MyProject.Api.Features.Search;

/// <summary>A row of the search table as Meilisearch stores it.</summary>
internal sealed record MeilisearchDocument(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("organizationId")] Guid? OrganizationId,
    [property: JsonPropertyName("ownerId")] string? OwnerId,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("body")] string? Body,
    [property: JsonPropertyName("updatedAt")] long UpdatedAt)
{
    public static MeilisearchDocument From(SearchDocument document) => new(
        document.Id, document.Kind, document.OrganizationId, document.OwnerId, document.Title, document.Body, document.UpdatedAt.ToUnixTimeMilliseconds());
}

/// <summary>
/// The parts of Meilisearch's REST API this app uses, over the shared outbound client (timeouts,
/// retries, allowed hosts). No SDK: a handful of JSON calls is easier to read, test and keep up to
/// date than a dependency. Meilisearch queues every write as a task and answers 202 at once; the
/// task id comes back so a caller that must know the outcome can wait for it.
/// </summary>
internal sealed class MeilisearchClient(HttpClient http, IOptions<SearchOptions> options, TimeProvider time)
{
    public const string ClientName = "Meilisearch";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private static readonly string[] _searchable = ["title", "body"];
    private static readonly string[] _filterable = ["kind", "organizationId", "ownerId"];
    private static readonly string[] _sortable = ["updatedAt"];

    public string IndexName => options.Value.Meilisearch.IndexName;

    /// <summary>Creates the index if it is missing and sets what is searched and filtered. Returns the settings task.</summary>
    public async Task<long> PrepareIndexAsync(string index, CancellationToken cancellationToken)
    {
        // Answers with a task that fails if the index exists already, which is fine.
        await SendAsync(HttpMethod.Post, "indexes", new { uid = index, primaryKey = "id" }, cancellationToken);
        return await SendAsync(HttpMethod.Patch, $"indexes/{index}/settings", new
        {
            searchableAttributes = _searchable,
            filterableAttributes = _filterable,
            sortableAttributes = _sortable,
        }, cancellationToken);
    }

    /// <summary>Adds documents, or replaces those with the same id.</summary>
    public Task<long> AddDocumentsAsync(string index, IEnumerable<MeilisearchDocument> documents, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Post, $"indexes/{index}/documents", documents, cancellationToken);

    public Task<long> DeleteDocumentsAsync(string index, IEnumerable<Guid> ids, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Post, $"indexes/{index}/documents/delete-batch", ids, cancellationToken);

    /// <summary>Removes every document that matches <paramref name="filter"/>, such as one organization's.</summary>
    public Task<long> DeleteDocumentsAsync(string index, string filter, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Post, $"indexes/{index}/documents/delete", new { filter }, cancellationToken);

    /// <summary>Swaps two indexes' contents in one step: searches move from one to the other with no gap.</summary>
    public Task<long> SwapIndexesAsync(string first, string second, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Post, "swap-indexes", new[] { new { indexes = new[] { first, second } } }, cancellationToken);

    public Task<long> DeleteIndexAsync(string index, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Delete, $"indexes/{index}", null, cancellationToken);

    /// <summary>Waits until Meilisearch has run the task. Throws if it failed, unless with one of <paramref name="allowedErrors"/>.</summary>
    public async Task WaitForTaskAsync(long taskUid, CancellationToken cancellationToken, params string[] allowedErrors)
    {
        var deadline = time.GetUtcNow().AddSeconds(options.Value.Meilisearch.TaskTimeoutSeconds);
        var delay = TimeSpan.FromMilliseconds(50);
        while (true)
        {
            using var response = await http.SendAsync(Request(HttpMethod.Get, $"tasks/{taskUid}", null), cancellationToken);
            response.EnsureSuccessStatusCode();
            var task = (await response.Content.ReadFromJsonAsync<MeilisearchTask>(_json, cancellationToken))!;
            switch (task.Status)
            {
                case "succeeded":
                    return;
                case "failed" when task.Error?.Code is { } code && allowedErrors.Contains(code, StringComparer.Ordinal):
                    return;
                case "failed" or "canceled":
                    throw new MeilisearchException($"Meilisearch task {taskUid} {task.Status}: {task.Error?.Message}");
            }

            if (time.GetUtcNow() > deadline)
            {
                throw new TimeoutException($"Meilisearch task {taskUid} was still {task.Status} after {options.Value.Meilisearch.TaskTimeoutSeconds} s.");
            }

            await Task.Delay(delay, time, cancellationToken);
            delay = TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * 2, 1000));
        }
    }

    /// <summary>A page of matches, or null when the index does not exist yet.</summary>
    public async Task<MeilisearchSearchResponse?> SearchAsync(string index, object request, CancellationToken cancellationToken)
    {
        using var response = await http.SendAsync(Request(HttpMethod.Post, $"indexes/{index}/search", request), cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<MeilisearchSearchResponse>(_json, cancellationToken);
    }

    /// <summary>How many documents the index holds, and whether it is still indexing; null when the index does not exist.</summary>
    public async Task<MeilisearchIndexStats?> StatsAsync(string index, CancellationToken cancellationToken)
    {
        using var response = await http.SendAsync(Request(HttpMethod.Get, $"indexes/{index}/stats", null), cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<MeilisearchIndexStats>(_json, cancellationToken);
    }

    /// <summary>Puts a quoted value into a filter expression.</summary>
    public static string Quote(string value) =>
        "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    public static string Quote(Guid value) => Quote(value.ToString("D", CultureInfo.InvariantCulture));

    private async Task<long> SendAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var response = await http.SendAsync(Request(method, path, body), cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var task = (await response.Content.ReadFromJsonAsync<MeilisearchTask>(_json, cancellationToken))!;
        return task.TaskUid ?? task.Uid ?? 0;
    }

    private HttpRequestMessage Request(HttpMethod method, string path, object? body)
    {
        var request = new HttpRequestMessage(method, path);
        if (options.Value.Meilisearch.ApiKey is { Length: > 0 } key)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: _json);
        }

        return request;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        // Meilisearch explains errors as { message, code, type, link }.
        var error = await response.Content.ReadAsStringAsync(cancellationToken);
        throw new MeilisearchException($"Meilisearch answered {(int)response.StatusCode}: {(error.Length > 300 ? error[..300] : error)}");
    }
}

internal sealed class MeilisearchException(string message) : Exception(message);

internal sealed record MeilisearchTask(long? TaskUid, long? Uid, string? Status, MeilisearchError? Error);

internal sealed record MeilisearchError(string? Message, string? Code);

internal sealed record MeilisearchIndexStats(long NumberOfDocuments, bool IsIndexing);

internal sealed record MeilisearchSearchResponse(IReadOnlyList<MeilisearchHit> Hits);

internal sealed record MeilisearchHit(
    Guid Id,
    string Title,
    long UpdatedAt,
    [property: JsonPropertyName("_formatted")] MeilisearchFormatted? Formatted,
    [property: JsonPropertyName("_rankingScore")] double RankingScore);

internal sealed record MeilisearchFormatted(string? Body);

/// <summary>
/// Meilisearch search: typo tolerance, prefix matching and relevancy ranking out of the box. Every
/// search is filtered on the server by organization and owner; Meilisearch is never exposed to
/// clients, so its key never leaves the API.
/// </summary>
#if (UseTenancy)
internal sealed class MeilisearchNoteSearch(MeilisearchClient client, ITenantContext tenant) : INoteSearch
#else
internal sealed class MeilisearchNoteSearch(MeilisearchClient client) : INoteSearch
#endif
{
    private static readonly string[] _retrieve = ["id", "title", "updatedAt"];
    private static readonly string[] _body = ["body"];

    public async Task<PageSlice<NoteSearchHit>> SearchAsync(string text, string? ownerId, int page, int pageSize, CancellationToken cancellationToken)
    {
        List<string> filter = [$"kind = {MeilisearchClient.Quote(SearchKinds.Note)}"];
#if (UseTenancy)
        filter.Add(tenant.OrganizationId is { } organizationId ? $"organizationId = {MeilisearchClient.Quote(organizationId)}" : "organizationId IS NULL");
#endif
        filter.Add(ownerId is null ? "ownerId IS NULL" : $"ownerId = {MeilisearchClient.Quote(ownerId)}");

        var response = await client.SearchAsync(client.IndexName, new
        {
            q = text,
            filter = string.Join(" AND ", filter),
            offset = Paging.Skip(page, pageSize),
            limit = pageSize + 1,
            attributesToRetrieve = _retrieve,
            attributesToCrop = _body,
            cropLength = 25,
            attributesToHighlight = _body,
            highlightPreTag = SearchHighlight.Start,
            highlightPostTag = SearchHighlight.End,
            showRankingScore = true,
        }, cancellationToken);

        var hits = (response?.Hits ?? [])
            .Select(hit => new NoteSearchHit(hit.Id, hit.Title, SearchHighlight.ToHtml(hit.Formatted?.Body), hit.RankingScore, DateTimeOffset.FromUnixTimeMilliseconds(hit.UpdatedAt)))
            .ToList();
        return PageSlice<NoteSearchHit>.FromOneExtra(hits, page, pageSize);
    }
}

/// <summary>
/// Sends changed rows of the search table to Meilisearch. Each run claims a batch of pending rows
/// (so instances share the work), sends the new and changed ones and the deletions, then marks each
/// row done only if it did not change while it was on its way; a row that did stays pending and goes
/// again. A failed batch is retried after <see cref="MeilisearchOptions.RetryDelaysSeconds"/>.
/// </summary>
internal sealed class MeilisearchSync(SearchDbContext db, MeilisearchClient client, IOptions<SearchOptions> options, TimeProvider time)
{
    /// <summary>How long a claim lasts: longer than one batch can take to send.</summary>
    private static readonly TimeSpan _lease = TimeSpan.FromMinutes(2);

    private static bool _indexPrepared;

    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value.Meilisearch;
        if (!_indexPrepared)
        {
            await client.WaitForTaskAsync(await client.PrepareIndexAsync(client.IndexName, cancellationToken), cancellationToken);
            _indexPrepared = true;
        }

        var now = time.GetUtcNow();
        var batch = await Outbox.ClaimDueAsync(db.Documents, now, _lease, settings.BatchSize, cancellationToken);
        if (batch.Count == 0)
        {
            return 0;
        }

        try
        {
            if (batch.Where(document => !document.Deleted).Select(MeilisearchDocument.From).ToList() is { Count: > 0 } changed)
            {
                await client.AddDocumentsAsync(client.IndexName, changed, cancellationToken);
            }

            if (batch.Where(document => document.Deleted).Select(document => document.Id).ToList() is { Count: > 0 } deleted)
            {
                await client.DeleteDocumentsAsync(client.IndexName, deleted, cancellationToken);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            foreach (var document in batch)
            {
                Outbox.Failed(document, exception.Message, now, settings.RetryDelaysSeconds);
            }

            await db.SaveChangesAsync(cancellationToken);
            return 0;
        }

        foreach (var document in batch)
        {
            var (id, changeId) = (document.Id, document.ChangeId);
            var done = document.Deleted
                ? await db.Documents.Where(row => row.Id == id && row.ChangeId == changeId).ExecuteDeleteAsync(cancellationToken)
                : await db.Documents.Where(row => row.Id == id && row.ChangeId == changeId).ExecuteUpdateAsync(
                    update => update
                        .SetProperty(row => row.Status, OutboxStatus.Succeeded)
                        .SetProperty(row => row.Attempts, 0)
                        .SetProperty(row => row.LockedUntil, (DateTimeOffset?)null)
                        .SetProperty(row => row.LastError, (string?)null),
                    cancellationToken);
            if (done == 0)
            {
                // Changed on the way: still pending, so the next run sends the new version.
                await db.Documents.Where(row => row.Id == id)
                    .ExecuteUpdateAsync(update => update.SetProperty(row => row.LockedUntil, (DateTimeOffset?)null), cancellationToken);
            }
        }

        return batch.Count;
    }

    /// <summary>
    /// Builds a fresh index from the whole search table and swaps it in, so searches never see a
    /// half-built index. Rows that change during the build are sent again afterwards. For when the
    /// index is lost, or its settings change.
    /// </summary>
    public async Task<int> ReindexAsync(CancellationToken cancellationToken)
    {
        var started = time.GetUtcNow();
        var live = client.IndexName;
        var fresh = $"{live}_rebuild";
        await client.WaitForTaskAsync(await client.DeleteIndexAsync(fresh, cancellationToken), cancellationToken, "index_not_found");
        await client.WaitForTaskAsync(await client.PrepareIndexAsync(live, cancellationToken), cancellationToken);
        await client.WaitForTaskAsync(await client.PrepareIndexAsync(fresh, cancellationToken), cancellationToken);

        var count = 0;
        long lastTask = 0;
        Guid? after = null;
        while (true)
        {
            var query = db.Documents.AsNoTracking().Where(document => !document.Deleted);
            if (after is { } last)
            {
                query = query.Where(document => document.Id.CompareTo(last) > 0);
            }

            var batch = await query.OrderBy(document => document.Id).Take(1000).ToListAsync(cancellationToken);
            if (batch.Count == 0)
            {
                break;
            }

            lastTask = await client.AddDocumentsAsync(fresh, batch.Select(MeilisearchDocument.From), cancellationToken);
            count += batch.Count;
            after = batch[^1].Id;
        }

        if (lastTask != 0)
        {
            await client.WaitForTaskAsync(lastTask, cancellationToken);
        }

        await client.WaitForTaskAsync(await client.SwapIndexesAsync(live, fresh, cancellationToken), cancellationToken);
        await client.DeleteIndexAsync(fresh, cancellationToken);

        // Rows that changed while the fresh index was built, and rows that had failed, go again.
        await db.Documents.Where(document => document.UpdatedAt >= started || document.Status == OutboxStatus.Failed)
            .ExecuteUpdateAsync(
                update => update
                    .SetProperty(document => document.Status, OutboxStatus.Pending)
                    .SetProperty(document => document.Attempts, 0)
                    .SetProperty(document => document.NextAttemptAt, started),
                cancellationToken);
        return count;
    }
}

/// <summary>Runs <see cref="MeilisearchSync"/> every <c>Search:Meilisearch:SyncIntervalSeconds</c>, draining what is pending.</summary>
internal sealed class MeilisearchSyncLoop(IServiceScopeFactory scopes, IOptions<SearchOptions> options, TimeProvider time, ILogger<MeilisearchSyncLoop> logger)
    : ScopedBackgroundLoop(scopes, time, logger)
{
    protected override string Name => "search sync";

    protected override TimeSpan Interval => TimeSpan.FromSeconds(options.Value.Meilisearch.SyncIntervalSeconds);

    protected override async Task RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var sync = services.GetRequiredService<MeilisearchSync>();
        while (await sync.RunAsync(cancellationToken) == options.Value.Meilisearch.BatchSize)
        {
            // A full batch: there may be more.
        }
    }
}
