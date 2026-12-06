using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Text;

namespace MyProject.Api.Features.Search;

/// <summary>A search: the words, and which page of matches.</summary>
public sealed record NoteSearchQuery
{
    /// <summary>
    /// What to look for, the way people type into a search box: words match in any order,
    /// "quoted phrases" match together, and -word leaves out matches with that word.
    /// </summary>
    [Required]
    [StringLength(200, MinimumLength = 1)]
    public string? Q { get; init; }

    /// <summary>The page to return, from 1. Nullable only so the query string may leave it out.</summary>
    [Range(1, Paging.MaxPage)]
    public int? Page { get; init; }

    [Range(1, Paging.MaxPageSize)]
    public int? PageSize { get; init; }

    internal int PageNumber => Page ?? 1;

    internal int PageLength => PageSize ?? Paging.DefaultPageSize;
}

/// <summary>One match, best first.</summary>
/// <param name="Id">The note's id.</param>
/// <param name="Title">The note's title, as plain text.</param>
/// <param name="Snippet">
/// A short part of the content around the match, as HTML: the content is escaped and the matched
/// words are wrapped in <c>&lt;mark&gt;</c>, so it can be shown as it is.
/// </param>
/// <param name="Score">How well it matched. Only comparable within one search.</param>
/// <param name="UpdatedAt">When the note last changed.</param>
public sealed record NoteSearchHit(Guid Id, string Title, string? Snippet, double Score, DateTimeOffset UpdatedAt);

/// <summary>What a rebuild did.</summary>
/// <param name="Indexed">Notes copied into the search table.</param>
/// <param name="Removed">Rows that no longer had a note.</param>
public sealed record SearchRebuildResult(int Indexed, int Removed);
#if (UseMeilisearch)

/// <summary>The search table and the Meilisearch index.</summary>
/// <param name="Documents">Rows in the search table, deleted ones waiting for Meilisearch included.</param>
/// <param name="Pending">Rows Meilisearch does not have yet.</param>
/// <param name="Failed">Rows the sync loop gave up on; a reindex sends them again.</param>
/// <param name="IndexedDocuments">Documents in the Meilisearch index, or null when it could not be reached.</param>
/// <param name="IsIndexing">Meilisearch is still working through what it was sent.</param>
public sealed record SearchStatus(int Documents, int Pending, int Failed, long? IndexedDocuments, bool? IsIndexing);
#else

/// <summary>The search table.</summary>
/// <param name="Documents">Rows in the search table.</param>
public sealed record SearchStatus(int Documents);
#endif

/// <summary>
/// Highlighted text from the search engine, made safe to show as HTML. The engine marks matches with
/// two characters people never type, the text around them is HTML-escaped, and only then do the
/// marks become <c>&lt;mark&gt;</c> tags: a note containing <c>&lt;script&gt;</c> comes out as text.
/// </summary>
internal static class SearchHighlight
{
    /// <summary>Starts a match in the engine's output (a private-use character).</summary>
    public const string Start = "";

    /// <summary>Ends a match in the engine's output (a private-use character).</summary>
    public const string End = "";

    public static string? ToHtml(string? marked)
    {
        if (string.IsNullOrEmpty(marked))
        {
            return null;
        }

        // Before the first mark is plain text; every later part starts inside a match.
        var parts = marked.Split(Start);
        var html = new StringBuilder(marked.Length + 32).Append(Encode(parts[0]));
        foreach (var part in parts.Skip(1))
        {
            var end = part.IndexOf(End, StringComparison.Ordinal);
            var match = end < 0 ? part : part[..end];
            html.Append("<mark>").Append(Encode(match)).Append("</mark>");
            if (end >= 0)
            {
                html.Append(Encode(part[(end + End.Length)..]));
            }
        }

        return html.ToString();
    }

    /// <summary>Escapes text for HTML, dropping any stray end mark.</summary>
    private static string Encode(string text) => WebUtility.HtmlEncode(text.Replace(End, "", StringComparison.Ordinal));
}
