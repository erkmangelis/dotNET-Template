using Microsoft.AspNetCore.Http.HttpResults;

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
        notes.MapGet("/search", SearchAsync)
            .WithName("SearchNotes").WithSummary("Search notes by their words, best match first");
        return notes;
    }

    private static async Task<Ok<PageSlice<NoteSearchHit>>> SearchAsync(
        [AsParameters] NoteSearchQuery query,
        INoteSearch search,
        CancellationToken cancellationToken)
    {
        var hits = await search.SearchAsync(query.Q!, ownerId: null, query.PageNumber, query.PageLength, cancellationToken);
        return TypedResults.Ok(hits);
    }
}
