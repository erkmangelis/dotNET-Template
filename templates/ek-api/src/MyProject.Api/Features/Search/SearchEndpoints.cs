#if (UseAuth)
using System.Security.Claims;
#endif
using Microsoft.AspNetCore.Http.HttpResults;
#if (UseAuth)
using Microsoft.EntityFrameworkCore;
#endif

namespace MyProject.Api.Features.Search;

internal static class SearchEndpoints
{
    public static WebApplicationBuilder AddSearch(this WebApplicationBuilder builder)
    {
        var services = builder.Services.AddSearchIndexing();
        services.AddSingleton<SearchRebuild>();
        services.AddHostedService<SearchStartup>();
#if (UsePostgresSearch)
        services.AddScoped<INoteSearch, PostgresNoteSearch>();
#else
        services.AddScoped<INoteSearch, MeilisearchNoteSearch>();
        services.AddScoped<MeilisearchSync>();
        services.AddHostedService<MeilisearchSyncLoop>();

        // Its address is OutboundHttp:Meilisearch:BaseAddress. Writes replace documents by id, so
        // retrying them is safe, and appsettings.json turns RetryUnsafeMethods on for this client.
        services.AddOutboundClient<MeilisearchClient, MeilisearchClient>(MeilisearchClient.ClientName);
        services.AddOptions<OutboundClientOptions>(MeilisearchClient.ClientName)
            .Validate(options => options.BaseAddress is not null, $"Set {OutboundClientOptions.SectionName}:{MeilisearchClient.ClientName}:BaseAddress to the Meilisearch address.")
            .ValidateOnStart();
#endif
#if (UseTenancy)
        services.AddScoped<IOrganizationData, SearchData>();
#endif
        return builder;
    }

    /// <summary>
    /// What keeps the search table in step with the notes, and nothing more: for any process that
    /// changes notes, such as the worker running an import.
    /// </summary>
    public static IServiceCollection AddSearchIndexing(this IServiceCollection services)
    {
        services.AddOptions<SearchOptions>()
            .BindConfiguration(SearchOptions.SectionName)
            .ValidateDataAnnotations()
#if (UseMeilisearch)
            .Validate(options => MeilisearchOptions.AreValid(options.Meilisearch), "Search:Meilisearch:RetryDelaysSeconds cannot be negative.")
#endif
            .ValidateOnStart();
        ModuleDatabase.Add<SearchDbContext>(services, SearchDbContext.HistoryTable);
        services.AddScoped<SearchProjection>();
        services.AddScoped<IAppEventSink, SearchIndexer>();
        return services;
    }

    /// <summary>Search inside the notes group, so it shares its organization and version handling.</summary>
    public static RouteGroupBuilder MapNoteSearchEndpoints(this RouteGroupBuilder notes)
    {
#if (UseAuth)
        notes.MapGet("/search", SearchAsync).RequireAuthorization(NotePolicies.Read)
            .WithName("SearchNotes").WithSummary("Search your notes by their words, best match first");
#else
        notes.MapGet("/search", SearchAsync)
            .WithName("SearchNotes").WithSummary("Search notes by their words, best match first");
#endif
        return notes;
    }
#if (UseAuth)

    public static RouteGroupBuilder MapSearchAdminEndpoints(this IEndpointRouteBuilder admin)
    {
        var search = admin.MapGroup("/search").RequirePermission(Permissions.SearchManage);
        search.MapGet("/", StatusAsync).WithName("GetSearchStatus").WithSummary("How many rows the search table holds, and what is still to be indexed");
        search.MapPost("/rebuild", RebuildAsync).WithName("RebuildSearch").WithSummary("Refill the search table from the notes");
#if (UseMeilisearch)
        search.MapPost("/reindex", ReindexAsync).WithName("ReindexSearch").WithSummary("Build a fresh Meilisearch index from the search table and swap it in");
#endif
        return search;
    }
#endif

    private static async Task<Ok<PageSlice<NoteSearchHit>>> SearchAsync(
        [AsParameters] NoteSearchQuery query,
        INoteSearch search,
#if (UseAuth)
        ClaimsPrincipal user,
#endif
        CancellationToken cancellationToken)
    {
#if (UseAuth)
        // Like the note list: a caller searches their own notes only.
        var hits = await search.SearchAsync(query.Q!, user.GetUserId(), query.PageNumber, query.PageLength, cancellationToken);
#else
        var hits = await search.SearchAsync(query.Q!, ownerId: null, query.PageNumber, query.PageLength, cancellationToken);
#endif
        return TypedResults.Ok(hits);
    }
#if (UseAuth)

#if (UseMeilisearch)
    private static async Task<Ok<SearchStatus>> StatusAsync(SearchDbContext db, MeilisearchClient client, CancellationToken cancellationToken)
    {
        var counts = await db.Documents.AsNoTracking()
            .GroupBy(document => document.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);
        MeilisearchIndexStats? stats;
        try
        {
            stats = await client.StatsAsync(client.IndexName, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or MeilisearchException or TimeoutException)
        {
            stats = null;
        }

        return TypedResults.Ok(new SearchStatus(
            counts.Sum(count => count.Count),
            counts.Where(count => count.Status == OutboxStatus.Pending).Sum(count => count.Count),
            counts.Where(count => count.Status == OutboxStatus.Failed).Sum(count => count.Count),
            stats?.NumberOfDocuments,
            stats?.IsIndexing));
    }
#else
    private static async Task<Ok<SearchStatus>> StatusAsync(SearchDbContext db, CancellationToken cancellationToken) =>
        TypedResults.Ok(new SearchStatus(await db.Documents.CountAsync(cancellationToken)));
#endif

    private static async Task<Ok<SearchRebuildResult>> RebuildAsync(SearchRebuild rebuild, CancellationToken cancellationToken) =>
        TypedResults.Ok(await rebuild.RebuildAsync(cancellationToken));
#if (UseMeilisearch)

    private static async Task<Ok<int>> ReindexAsync(MeilisearchSync sync, CancellationToken cancellationToken) =>
        TypedResults.Ok(await sync.ReindexAsync(cancellationToken));
#endif
#endif
}
#if (UseTenancy)

/// <summary>
/// The search table copies notes, so an export needs nothing from it; deleting an organization
/// removes its rows here, and with Meilisearch its documents there too.
/// </summary>
#if (UseMeilisearch)
internal sealed class SearchData(SearchDbContext db, MeilisearchClient client) : IOrganizationData
#else
internal sealed class SearchData(SearchDbContext db) : IOrganizationData
#endif
{
    public Task ExportAsync(Guid organizationId, ExportArchive archive, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task EraseAsync(Guid organizationId, CancellationToken cancellationToken)
    {
#if (UseMeilisearch)
        await client.WaitForTaskAsync(
            await client.DeleteDocumentsAsync(client.IndexName, $"organizationId = {MeilisearchClient.Quote(organizationId)}", cancellationToken),
            cancellationToken,
            "index_not_found");
#endif
        await db.Documents.Where(document => document.OrganizationId == organizationId).ExecuteDeleteAsync(cancellationToken);
    }
}
#endif
