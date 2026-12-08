#if (UseAuth)
using System.Security.Claims;
#endif
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Pgvector;
using Pgvector.EntityFrameworkCore;

namespace MyProject.Api.Features.Ai;

/// <summary>A chunk close to a query, with its note's title.</summary>
internal sealed record RetrievedChunk(Guid NoteId, string Title, string Text, double Distance);

/// <summary>
/// Finds the chunks closest in meaning to a text, among the caller's own notes only: the owner and
/// organization filters are part of every query, so a question can never be answered from someone
/// else's notes.
/// </summary>
#if (UseTenancy)
internal sealed class NoteRetrieval(RetrievalDbContext db, IEmbeddingGenerator<string, Embedding<float>> embeddings, ITenantContext tenant)
#else
internal sealed class NoteRetrieval(RetrievalDbContext db, IEmbeddingGenerator<string, Embedding<float>> embeddings)
#endif
{
    /// <param name="text">The question or text to compare with.</param>
    /// <param name="ownerId">The caller, whose notes are searched; null when notes have no owner.</param>
    /// <param name="count">Chunks to return, closest first.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public async Task<List<RetrievedChunk>> FindAsync(string text, string? ownerId, int count, CancellationToken cancellationToken)
    {
        var query = new Vector(await embeddings.GenerateVectorAsync(text, cancellationToken: cancellationToken));
#if (UseTenancy)
        var organizationId = tenant.OrganizationId;
#endif

        // HNSW finds the nearest chunks first and filters after, so a filter that keeps few of them
        // (one user's notes among everyone's) could leave too few. Iterative scans (pgvector 0.8) keep
        // searching the graph until enough rows pass the filter, and a wider search list (ef_search,
        // 40 by default) finds the true nearest more often. SET LOCAL lasts until the transaction ends.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync("SET LOCAL hnsw.iterative_scan = strict_order; SET LOCAL hnsw.ef_search = 100", cancellationToken);
#if (UseTenancy)
        var chunks = db.Chunks.AsNoTracking().Where(chunk => chunk.OrganizationId == organizationId && chunk.OwnerId == ownerId);
#else
        var chunks = db.Chunks.AsNoTracking().Where(chunk => chunk.OwnerId == ownerId);
#endif
        var rows = await chunks
            .OrderBy(chunk => chunk.Embedding.CosineDistance(query))
            .Take(count)
            .Join(db.Sources, chunk => chunk.SourceId, source => source.Id, (chunk, source) => new
            {
                NoteId = chunk.SourceId,
                source.Title,
                chunk.Text,
                Distance = chunk.Embedding.CosineDistance(query),
            })
            .ToListAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return [.. rows.OrderBy(row => row.Distance).Select(row => new RetrievedChunk(row.NoteId, row.Title, row.Text, row.Distance))];
    }
}

/// <summary>
/// Refills the sources from the notes themselves and queues every one to be embedded again: for
/// turning retrieval on in an app that already has notes, after changing the embedding model, and
/// for closing gaps the indexer left. Safe to run at any time.
/// </summary>
#if (UseTenantDatabases)
internal sealed partial class RetrievalRebuild(TenantDatabases databases, IServiceScopeFactory scopes, TimeProvider time, ILogger<RetrievalRebuild> logger)
#else
internal sealed partial class RetrievalRebuild(IServiceScopeFactory scopes, TimeProvider time, ILogger<RetrievalRebuild> logger)
#endif
{
    private const int BatchSize = 500;

    /// <summary>Returns how many notes were queued.</summary>
    public async Task<int> RebuildAsync(CancellationToken cancellationToken)
    {
        var started = time.GetUtcNow();
#if (UseTenantDatabases)
        // The notes of organizations with a database of their own live there; the sources live in the main one.
        var queued = (await databases.ForEachDatabaseAsync(CopyNotesAsync, cancellationToken)).Sum();
#else
        await using var scope = scopes.CreateAsyncScope();
        var queued = await CopyNotesAsync(scope.ServiceProvider, cancellationToken);
#endif

        // Sources the copy did not touch belong to notes that no longer exist.
        await using (var cleanup = scopes.CreateAsyncScope())
        {
            await cleanup.ServiceProvider.GetRequiredService<RetrievalDbContext>().Sources
                .Where(source => source.UpdatedAt < started)
                .ExecuteDeleteAsync(cancellationToken);
        }

        LogRebuilt(logger, queued);
        return queued;
    }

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
                .Select(note => new RetrievalEntry(note.Id, note.OrganizationId, note.OwnerId, note.Title, note.Content))
                .ToListAsync(cancellationToken);
#elif (UseAuth)
            var batch = await query.OrderBy(note => note.Id).Take(BatchSize)
                .Select(note => new RetrievalEntry(note.Id, null, note.OwnerId, note.Title, note.Content))
                .ToListAsync(cancellationToken);
#else
            var batch = await query.OrderBy(note => note.Id).Take(BatchSize)
                .Select(note => new RetrievalEntry(note.Id, null, null, note.Title, note.Content))
                .ToListAsync(cancellationToken);
#endif
            if (batch.Count == 0)
            {
                return count;
            }

            // A scope per batch keeps the change tracker small.
            await using (var scope = scopes.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<RetrievalProjection>().UpsertAsync(batch, cancellationToken);
            }

            count += batch.Count;
            after = batch[^1].Id;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Retrieval index rebuilt: {Queued} notes queued to be embedded")]
    private static partial void LogRebuilt(ILogger logger, int queued);
}

/// <summary>Fills an empty index once at startup (see <see cref="RetrievalOptions.IndexWhenEmpty"/>).</summary>
internal sealed partial class RetrievalStartup(IServiceScopeFactory scopes, IOptions<AiOptions> options, ILogger<RetrievalStartup> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Retrieval.IndexWhenEmpty)
        {
            return;
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<RetrievalDbContext>().Sources.AnyAsync(stoppingToken))
            {
                return;
            }

            await scope.ServiceProvider.GetRequiredService<RetrievalRebuild>().RebuildAsync(stoppingToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogStartupRebuildFailed(logger, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Filling the empty retrieval index at startup failed; call the rebuild endpoint")]
    private static partial void LogStartupRebuildFailed(ILogger logger, Exception exception);
}

internal static class RetrievalEndpoints
{
    public static WebApplicationBuilder AddRetrieval(this WebApplicationBuilder builder)
    {
        var services = builder.Services.AddRetrievalIndexing();
        services.AddScoped<RetrievalIndexing>();
        services.AddScoped<NoteRetrieval>();
        services.AddSingleton<RetrievalRebuild>();
        services.AddHostedService<RetrievalIndexLoop>();
        services.AddHostedService<RetrievalStartup>();
#if (UseTenancy)
        services.AddScoped<IOrganizationData, RetrievalData>();
#endif
        return builder;
    }

    /// <summary>
    /// What keeps the sources in step with the notes, and nothing more: for any process that changes
    /// notes, such as the worker running an import. The indexing loop runs in the API.
    /// </summary>
    public static IServiceCollection AddRetrievalIndexing(this IServiceCollection services)
    {
        services.AddDbContext<RetrievalDbContext>((provider, options) =>
            RetrievalDatabase.Use(options, provider.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString));
        services.AddSingleton(new ModuleDatabase(typeof(RetrievalDbContext)));
        services.AddScoped<RetrievalProjection>();
        services.AddScoped<IAppEventSink, RetrievalIndexer>();
        return services;
    }

    internal static async Task<Results<Ok<List<SimilarNote>>, ProblemHttpResult>> SimilarAsync(
        [AsParameters] SimilarNotesQuery query,
        NoteRetrieval retrieval,
#if (UseAuth)
        ClaimsPrincipal user,
#endif
        CancellationToken cancellationToken)
    {
        try
        {
            // More chunks than notes asked for, since one note can hold several of the closest.
#if (UseAuth)
            var chunks = await retrieval.FindAsync(query.Q!, user.GetUserId(), query.Count * 3, cancellationToken);
#else
            var chunks = await retrieval.FindAsync(query.Q!, ownerId: null, query.Count * 3, cancellationToken);
#endif
            return TypedResults.Ok(chunks
                .GroupBy(chunk => chunk.NoteId)
                .Select(note => note.First())
                .Take(query.Count)
                .Select(chunk => new SimilarNote(chunk.NoteId, chunk.Title, chunk.Text, 1 - chunk.Distance))
                .ToList());
        }
        catch (Exception exception) when (AiProblems.For(exception) is { } problem)
        {
            return problem;
        }
    }

    internal static async Task<Results<Ok<AiAskResponse>, ProblemHttpResult>> AskAsync(
        AiAskRequest request,
        NoteRetrieval retrieval,
        IChatClient chat,
        AiCaller caller,
        AiUsageMeter meter,
        IOptions<AiOptions> options,
#if (UseAuth)
        ClaimsPrincipal user,
#endif
        CancellationToken cancellationToken)
    {
        try
        {
#if (UseAuth)
            var chunks = await retrieval.FindAsync(request.Question!, user.GetUserId(), options.Value.Retrieval.Sources, cancellationToken);
#else
            var chunks = await retrieval.FindAsync(request.Question!, ownerId: null, options.Value.Retrieval.Sources, cancellationToken);
#endif
            if (chunks.Count == 0)
            {
                // Nothing to ground an answer in: say so without paying for a model call.
                return TypedResults.Ok(new AiAskResponse("Your notes hold nothing to answer this from.", [], meter.LastRecorded!));
            }

            var sources = chunks.Select((chunk, index) => new AiSource(index + 1, chunk.NoteId, chunk.Title, chunk.Text)).ToList();
            var numbered = string.Join("\n\n", sources.Select(source => $"[{source.Number}] {source.Title}\n{source.Text}"));
            caller.Operation = AiOperations.Answer;
            ChatMessage[] prompt =
            [
                new(ChatRole.System, Prompts.Answer),
                new(ChatRole.User, $"{Prompts.Data("sources", numbered)}\n\nQuestion: {request.Question}"),
            ];
            var response = await chat.GetResponseAsync(prompt, AiEndpoints.ChatOptions(options.Value), cancellationToken);
            return TypedResults.Ok(new AiAskResponse(response.Text, sources, meter.LastRecorded!));
        }
        catch (Exception exception) when (AiProblems.For(exception) is { } problem)
        {
            return problem;
        }
    }
#if (UseAuth)

    internal static async Task<Ok<RetrievalStatus>> StatusAsync(RetrievalDbContext db, CancellationToken cancellationToken)
    {
        var counts = await db.Sources.AsNoTracking()
            .GroupBy(source => source.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(new RetrievalStatus(
            counts.Sum(count => count.Count),
            counts.Where(count => count.Status == OutboxStatus.Pending).Sum(count => count.Count),
            counts.Where(count => count.Status == OutboxStatus.Failed).Sum(count => count.Count),
            await db.Chunks.CountAsync(cancellationToken)));
    }

    internal static async Task<Ok<int>> RebuildAsync(RetrievalRebuild rebuild, CancellationToken cancellationToken) =>
        TypedResults.Ok(await rebuild.RebuildAsync(cancellationToken));
#endif
}
#if (UseTenancy)

/// <summary>
/// The sources and chunks copy notes, so an export needs nothing from them; deleting an organization
/// removes them, chunks with their sources.
/// </summary>
internal sealed class RetrievalData(RetrievalDbContext db) : IOrganizationData
{
    public Task ExportAsync(Guid organizationId, ExportArchive archive, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task EraseAsync(Guid organizationId, CancellationToken cancellationToken) =>
        db.Sources.Where(source => source.OrganizationId == organizationId).ExecuteDeleteAsync(cancellationToken);
}
#endif
