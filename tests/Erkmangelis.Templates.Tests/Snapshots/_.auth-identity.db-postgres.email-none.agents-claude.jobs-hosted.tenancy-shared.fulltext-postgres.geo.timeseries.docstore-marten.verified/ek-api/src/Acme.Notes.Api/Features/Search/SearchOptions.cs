
namespace Acme.Notes.Api.Features.Search;

/// <summary>Search settings, bound from the <c>Search</c> section.</summary>
internal sealed class SearchOptions
{
    public const string SectionName = "Search";

    /// <summary>
    /// Fill the search table from the notes at startup when it is empty, so turning search on in an
    /// app that already has notes needs no manual step. Later gaps are closed by the rebuild endpoint.
    /// </summary>
    public bool RebuildWhenEmpty { get; set; } = true;
}
