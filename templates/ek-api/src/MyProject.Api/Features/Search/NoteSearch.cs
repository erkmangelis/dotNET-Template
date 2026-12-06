#if (UsePostgresSearch)
using Microsoft.EntityFrameworkCore;
#endif

namespace MyProject.Api.Features.Search;

/// <summary>Finds notes by their words. Only the rows a caller may see are searched.</summary>
internal interface INoteSearch
{
    /// <param name="text">What the caller typed.</param>
    /// <param name="ownerId">The caller, whose notes are searched; null when notes have no owner.</param>
    /// <param name="page">The page, from 1.</param>
    /// <param name="pageSize">Matches per page.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    Task<PageSlice<NoteSearchHit>> SearchAsync(string text, string? ownerId, int page, int pageSize, CancellationToken cancellationToken);
}
#if (UsePostgresSearch)

/// <summary>
/// PostgreSQL full-text search over the search table. <c>websearch_to_tsquery</c> reads the text the
/// way a search box does and never fails on odd input; <c>@@</c> uses the GIN index; <c>ts_rank</c>
/// orders the matches (a title match outweighs a body match, see <see cref="SearchDbContext"/>);
/// <c>ts_headline</c> cuts the snippet, only for the rows on the page.
/// </summary>
#if (UseTenancy)
internal sealed class PostgresNoteSearch(SearchDbContext db, ITenantContext tenant) : INoteSearch
#else
internal sealed class PostgresNoteSearch(SearchDbContext db) : INoteSearch
#endif
{
    private const string Config = SearchDbContext.TextSearchConfig;

    // About 25 words around the best match; the marks become <mark> once the text is escaped.
    private const string HeadlineOptions = $"StartSel={SearchHighlight.Start}, StopSel={SearchHighlight.End}, MaxWords=25, MinWords=10";

    public async Task<PageSlice<NoteSearchHit>> SearchAsync(string text, string? ownerId, int page, int pageSize, CancellationToken cancellationToken)
    {
#if (UseTenancy)
        var organizationId = tenant.OrganizationId;
        var documents = db.Documents.AsNoTracking()
            .Where(document => document.Kind == SearchKinds.Note && document.OrganizationId == organizationId && document.OwnerId == ownerId);
#else
        var documents = db.Documents.AsNoTracking()
            .Where(document => document.Kind == SearchKinds.Note && document.OwnerId == ownerId);
#endif
        var rows = await documents
            .Where(document => document.SearchVector.Matches(EF.Functions.WebSearchToTsQuery(Config, text)))
            .Select(document => new
            {
                document.Id,
                document.Title,
                document.UpdatedAt,
                Score = document.SearchVector.Rank(EF.Functions.WebSearchToTsQuery(Config, text)),
                Snippet = EF.Functions.WebSearchToTsQuery(Config, text).GetResultHeadline(Config, document.Body ?? "", HeadlineOptions),
            })
            .OrderByDescending(row => row.Score).ThenByDescending(row => row.UpdatedAt).ThenBy(row => row.Id)
            .Skip(Paging.Skip(page, pageSize))
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken);

        var hits = rows.Select(row => new NoteSearchHit(row.Id, row.Title, SearchHighlight.ToHtml(row.Snippet), row.Score, row.UpdatedAt)).ToList();
        return PageSlice<NoteSearchHit>.FromOneExtra(hits, page, pageSize);
    }
}
#endif
