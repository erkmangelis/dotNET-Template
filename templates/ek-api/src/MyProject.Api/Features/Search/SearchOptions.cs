#if (UseMeilisearch)
using System.ComponentModel.DataAnnotations;
#endif

namespace MyProject.Api.Features.Search;

/// <summary>Search settings, bound from the <c>Search</c> section.</summary>
internal sealed class SearchOptions
{
    public const string SectionName = "Search";

    /// <summary>
    /// Fill the search table from the notes at startup when it is empty, so turning search on in an
    /// app that already has notes needs no manual step. Later gaps are closed by the rebuild endpoint.
    /// </summary>
    public bool RebuildWhenEmpty { get; set; } = true;
#if (UseMeilisearch)

    public MeilisearchOptions Meilisearch { get; set; } = new();
#endif
}
#if (UseMeilisearch)

/// <summary>
/// The Meilisearch index. Its address is <c>OutboundHttp:Meilisearch:BaseAddress</c>, like every other
/// service this app calls (see docs/outbound-http.md).
/// </summary>
internal sealed class MeilisearchOptions
{
    /// <summary>
    /// A key that may write documents and change the index: the master key, or better an admin key
    /// made from it. Keep it in user secrets or an environment variable.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>The index's uid. A rebuild builds <c>{IndexName}_rebuild</c> and swaps it in.</summary>
    [Required]
    [RegularExpression("^[A-Za-z0-9_-]{1,100}$")]
    public string IndexName { get; set; } = "search";

    /// <summary>How often the sync loop sends changed rows of the search table to Meilisearch.</summary>
    [Range(1, 3600)]
    public int SyncIntervalSeconds { get; set; } = 2;

    /// <summary>Rows sent in one request.</summary>
    [Range(1, 1000)]
    public int BatchSize { get; set; } = 100;

    /// <summary>Waits before each retry of a batch that Meilisearch refused or did not answer. Then the rows are marked failed until a rebuild.</summary>
    public int[] RetryDelaysSeconds { get; set; } = [5, 30, 120, 600, 1800, 3600];

    /// <summary>How long a rebuild waits for Meilisearch to finish indexing before it gives up.</summary>
    [Range(10, 3600)]
    public int TaskTimeoutSeconds { get; set; } = 300;

    public static bool AreValid(MeilisearchOptions options) => options.RetryDelaysSeconds.All(delay => delay >= 0);
}
#endif
