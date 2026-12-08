using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MyProject.Api.Features.Search;

/// <summary>What search keeps of one record.</summary>
internal sealed record SearchEntry(Guid Id, string Kind, Guid? OrganizationId, string? OwnerId, string Title, string? Body);

/// <summary>
/// Keeps the search table in step with the notes: every note change the app publishes (see
/// <see cref="AppEvents"/>) updates the note's row. It runs after the note is saved, so a failure
/// here never loses the note; it leaves the row behind, until the next change or a rebuild
/// (<see cref="SearchRebuild"/>) puts it right.
/// </summary>
#if (UseTenancy)
internal sealed class SearchIndexer(SearchProjection projection, ITenantContext tenant) : IAppEventSink
#else
internal sealed class SearchIndexer(SearchProjection projection) : IAppEventSink
#endif
{
    public Task HandleAsync(AppEvent appEvent, DateTimeOffset occurredAt, CancellationToken cancellationToken) => appEvent switch
    {
#if (UseTenancy)
        { Type: AppEventTypes.NoteCreated or AppEventTypes.NoteUpdated, Data: NoteResponse note } =>
            projection.UpsertAsync(new SearchEntry(note.Id, SearchKinds.Note, tenant.OrganizationId, appEvent.UserId, note.Title, note.Content), cancellationToken),
#else
        { Type: AppEventTypes.NoteCreated or AppEventTypes.NoteUpdated, Data: NoteResponse note } =>
            projection.UpsertAsync(new SearchEntry(note.Id, SearchKinds.Note, null, appEvent.UserId, note.Title, note.Content), cancellationToken),
#endif
        { Type: AppEventTypes.NoteDeleted, Data: NoteDeletedEvent deleted } => projection.RemoveAsync([deleted.Id], cancellationToken),
        _ => Task.CompletedTask,
    };
}

/// <summary>Writes rows of the search table. The one place that changes it, for the indexer and the rebuild alike.</summary>
internal sealed class SearchProjection(SearchDbContext db, TimeProvider time)
{
    public Task UpsertAsync(SearchEntry entry, CancellationToken cancellationToken) => UpsertAsync([entry], cancellationToken);

    /// <summary>Adds or replaces the rows of <paramref name="entries"/>.</summary>
    public async Task UpsertAsync(IReadOnlyCollection<SearchEntry> entries, CancellationToken cancellationToken)
    {
        if (entries.Count == 0)
        {
            return;
        }

        var now = time.GetUtcNow();
        var ids = entries.Select(entry => entry.Id).ToList();
        var existing = await db.Documents.Where(document => ids.Contains(document.Id)).ToDictionaryAsync(document => document.Id, cancellationToken);
        foreach (var entry in entries)
        {
            if (!existing.TryGetValue(entry.Id, out var document))
            {
                document = new SearchDocument { Id = entry.Id, Kind = entry.Kind, Title = "" };
                db.Documents.Add(document);
            }

            document.OrganizationId = entry.OrganizationId;
            document.OwnerId = entry.OwnerId;
            document.Title = Truncate(entry.Title, SearchDocument.TitleMaxLength)!;
            document.Body = Truncate(entry.Body, SearchDocument.BodyMaxLength);
            document.UpdatedAt = now;
#if (UseMeilisearch)
            document.Deleted = false;
            Pending(document, now);
#endif
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            // Another request added one of the rows first. Start over: they all exist now.
            db.ChangeTracker.Clear();
            await UpsertAsync(entries, cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A row went while this ran: its record was deleted, so it must not come back. Start over
            // with the others.
            db.ChangeTracker.Clear();
            var known = existing.Keys.ToList();
            var stillThere = await db.Documents.Where(document => known.Contains(document.Id)).Select(document => document.Id).ToListAsync(cancellationToken);
            await UpsertAsync([.. entries.Where(entry => !existing.ContainsKey(entry.Id) || stillThere.Contains(entry.Id))], cancellationToken);
        }
    }

#if (UsePostgresSearch)
    /// <summary>Removes the rows of records that are gone.</summary>
    public Task RemoveAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        db.Documents.Where(document => ids.Contains(document.Id)).ExecuteDeleteAsync(cancellationToken);
#else
    /// <summary>
    /// Marks the rows of records that are gone. Each row stays until the sync loop has removed the
    /// document from Meilisearch too; deleting it here would leave the document there for good.
    /// </summary>
    public async Task RemoveAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var documents = await db.Documents.Where(document => ids.Contains(document.Id) && !document.Deleted).ToListAsync(cancellationToken);
        foreach (var document in documents)
        {
            document.Deleted = true;
            document.Title = "";
            document.Body = null;
            document.UpdatedAt = now;
            Pending(document, now);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Queues the row for the sync loop. A claim in progress is left alone: the loop sees the new change id and sends the row again.</summary>
    private static void Pending(SearchDocument document, DateTimeOffset now)
    {
        document.ChangeId = Guid.NewGuid();
        document.Status = OutboxStatus.Pending;
        document.Attempts = 0;
        document.NextAttemptAt = now;
        document.LastError = null;
    }
#endif

    private static string? Truncate(string? text, int maxLength) => text is { Length: var length } && length > maxLength ? text[..maxLength] : text;
}

/// <summary>
/// Refills the search table from the notes themselves: for turning search on in an app that already
/// has notes, and for closing gaps the indexer left (a failure after a save, a bulk change in SQL).
/// Safe to run at any time and on several instances at once; it only writes what the notes say.
/// </summary>
#if (UseTenantDatabases)
internal sealed partial class SearchRebuild(TenantDatabases databases, IServiceScopeFactory scopes, TimeProvider time, ILogger<SearchRebuild> logger)
#else
internal sealed partial class SearchRebuild(IServiceScopeFactory scopes, TimeProvider time, ILogger<SearchRebuild> logger)
#endif
{
    private const int BatchSize = 500;

    public async Task<SearchRebuildResult> RebuildAsync(CancellationToken cancellationToken)
    {
        var started = time.GetUtcNow();
#if (UseTenantDatabases)
        // The notes of organizations with a database of their own live there; the search table lives in the main one.
        var indexed = (await databases.ForEachDatabaseAsync(CopyNotesAsync, cancellationToken)).Sum();
#else
        await using var scope = scopes.CreateAsyncScope();
        var indexed = await CopyNotesAsync(scope.ServiceProvider, cancellationToken);
#endif
        var removed = await RemoveUntouchedAsync(started, cancellationToken);
        LogRebuilt(logger, indexed, removed);
        return new SearchRebuildResult(indexed, removed);
    }

    /// <summary>Copies every note the scope's database holds into the search table, a batch at a time.</summary>
    private async Task<int> CopyNotesAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var notes = services.GetRequiredService<AppDbContext>().Notes.AsNoTracking();
        var count = 0;
        Guid? after = null;
        while (true)
        {
#if (UseTenancy)
            // Serves every organization at once, so the tenant filter is off; soft-deleted notes stay out.
            var query = notes.IgnoreQueryFilters([TenantFilter.Name]);
#else
            var query = notes;
#endif
            if (after is { } last)
            {
                query = query.Where(note => note.Id.CompareTo(last) > 0);
            }

#if (UseTenancy)
            var batch = await query.OrderBy(note => note.Id).Take(BatchSize)
                .Select(note => new SearchEntry(note.Id, SearchKinds.Note, note.OrganizationId, note.OwnerId, note.Title, note.Content))
                .ToListAsync(cancellationToken);
#elif (UseAuth)
            var batch = await query.OrderBy(note => note.Id).Take(BatchSize)
                .Select(note => new SearchEntry(note.Id, SearchKinds.Note, null, note.OwnerId, note.Title, note.Content))
                .ToListAsync(cancellationToken);
#else
            var batch = await query.OrderBy(note => note.Id).Take(BatchSize)
                .Select(note => new SearchEntry(note.Id, SearchKinds.Note, null, null, note.Title, note.Content))
                .ToListAsync(cancellationToken);
#endif
            if (batch.Count == 0)
            {
                return count;
            }

            // A scope per batch keeps the change tracker small.
            await using (var scope = scopes.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<SearchProjection>().UpsertAsync(batch, cancellationToken);
            }

            count += batch.Count;
            after = batch[^1].Id;
        }
    }

    /// <summary>Rows the copy did not touch belong to notes that no longer exist.</summary>
    private async Task<int> RemoveUntouchedAsync(DateTimeOffset started, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SearchDbContext>();
        var removed = 0;
        while (true)
        {
#if (UseMeilisearch)
            var stale = await db.Documents.AsNoTracking()
                .Where(document => document.Kind == SearchKinds.Note && !document.Deleted && document.UpdatedAt < started)
                .Select(document => document.Id).Take(BatchSize).ToListAsync(cancellationToken);
#else
            var stale = await db.Documents.AsNoTracking()
                .Where(document => document.Kind == SearchKinds.Note && document.UpdatedAt < started)
                .Select(document => document.Id).Take(BatchSize).ToListAsync(cancellationToken);
#endif
            if (stale.Count == 0)
            {
                return removed;
            }

            await scope.ServiceProvider.GetRequiredService<SearchProjection>().RemoveAsync(stale, cancellationToken);
            removed += stale.Count;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Search table rebuilt: {Indexed} notes indexed, {Removed} rows removed")]
    private static partial void LogRebuilt(ILogger logger, int indexed, int removed);
}

/// <summary>Fills an empty search table once at startup (see <see cref="SearchOptions.RebuildWhenEmpty"/>).</summary>
internal sealed partial class SearchStartup(IServiceScopeFactory scopes, IOptions<SearchOptions> options, ILogger<SearchStartup> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.RebuildWhenEmpty)
        {
            return;
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<SearchDbContext>().Documents.AnyAsync(stoppingToken))
            {
                return;
            }

            await scope.ServiceProvider.GetRequiredService<SearchRebuild>().RebuildAsync(stoppingToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogStartupRebuildFailed(logger, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Filling the empty search table at startup failed; call the rebuild endpoint")]
    private static partial void LogStartupRebuildFailed(ILogger logger, Exception exception);
}
