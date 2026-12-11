
namespace Acme.Notes.Api.Features.Search;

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
