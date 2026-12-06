using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Acme.Notes.Api.Features.Search;

internal static class SearchEndpoints
{
    public static WebApplicationBuilder AddSearch(this WebApplicationBuilder builder)
    {
        var services = builder.Services.AddSearchIndexing();
        services.AddSingleton<SearchRebuild>();
        services.AddHostedService<SearchStartup>();
        services.AddScoped<INoteSearch, MeilisearchNoteSearch>();
        services.AddScoped<MeilisearchSync>();
        services.AddHostedService<MeilisearchSyncLoop>();

        // Its address is OutboundHttp:Meilisearch:BaseAddress. Writes replace documents by id, so
        // retrying them is safe, and appsettings.json turns RetryUnsafeMethods on for this client.
        services.AddOutboundClient<MeilisearchClient, MeilisearchClient>(MeilisearchClient.ClientName);
        services.AddOptions<OutboundClientOptions>(MeilisearchClient.ClientName)
            .Validate(options => options.BaseAddress is not null, $"Set {OutboundClientOptions.SectionName}:{MeilisearchClient.ClientName}:BaseAddress to the Meilisearch address.")
            .ValidateOnStart();
        services.AddScoped<IOrganizationData, SearchData>();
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
            .Validate(options => MeilisearchOptions.AreValid(options.Meilisearch), "Search:Meilisearch:RetryDelaysSeconds cannot be negative.")
            .ValidateOnStart();
        ModuleDatabase.Add<SearchDbContext>(services, SearchDbContext.HistoryTable);
        services.AddScoped<SearchProjection>();
        services.AddScoped<IAppEventSink, SearchIndexer>();
        return services;
    }

    /// <summary>Search inside the notes group, so it shares its organization and version handling.</summary>
    public static RouteGroupBuilder MapNoteSearchEndpoints(this RouteGroupBuilder notes)
    {
        notes.MapGet("/search", SearchAsync).RequireAuthorization(NotePolicies.Read)
            .WithName("SearchNotes").WithSummary("Search your notes by their words, best match first");
        return notes;
    }

    public static RouteGroupBuilder MapSearchAdminEndpoints(this IEndpointRouteBuilder admin)
    {
        var search = admin.MapGroup("/search").RequirePermission(Permissions.SearchManage);
        search.MapGet("/", StatusAsync).WithName("GetSearchStatus").WithSummary("How many rows the search table holds, and what is still to be indexed");
        search.MapPost("/rebuild", RebuildAsync).WithName("RebuildSearch").WithSummary("Refill the search table from the notes");
        search.MapPost("/reindex", ReindexAsync).WithName("ReindexSearch").WithSummary("Build a fresh Meilisearch index from the search table and swap it in");
        return search;
    }

    private static async Task<Ok<PageSlice<NoteSearchHit>>> SearchAsync(
        [AsParameters] NoteSearchQuery query,
        INoteSearch search,
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        // Like the note list: a caller searches their own notes only.
        var hits = await search.SearchAsync(query.Q!, user.GetUserId(), query.PageNumber, query.PageLength, cancellationToken);
        return TypedResults.Ok(hits);
    }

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

    private static async Task<Ok<SearchRebuildResult>> RebuildAsync(SearchRebuild rebuild, CancellationToken cancellationToken) =>
        TypedResults.Ok(await rebuild.RebuildAsync(cancellationToken));

    private static async Task<Ok<int>> ReindexAsync(MeilisearchSync sync, CancellationToken cancellationToken) =>
        TypedResults.Ok(await sync.ReindexAsync(cancellationToken));
}

/// <summary>
/// The search table copies notes, so an export needs nothing from it; deleting an organization
/// removes its rows here, and with Meilisearch its documents there too.
/// </summary>
internal sealed class SearchData(SearchDbContext db, MeilisearchClient client) : IOrganizationData
{
    public Task ExportAsync(Guid organizationId, ExportArchive archive, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task EraseAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await client.WaitForTaskAsync(
            await client.DeleteDocumentsAsync(client.IndexName, $"organizationId = {MeilisearchClient.Quote(organizationId)}", cancellationToken),
            cancellationToken,
            "index_not_found");
        await db.Documents.Where(document => document.OrganizationId == organizationId).ExecuteDeleteAsync(cancellationToken);
    }
}
