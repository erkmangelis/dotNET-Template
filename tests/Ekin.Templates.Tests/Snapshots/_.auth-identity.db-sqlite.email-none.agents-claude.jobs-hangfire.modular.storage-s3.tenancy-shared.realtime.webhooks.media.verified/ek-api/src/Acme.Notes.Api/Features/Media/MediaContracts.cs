using System.ComponentModel.DataAnnotations;

namespace Acme.Notes.Api.Features.Media;

/// <summary>Asks for an uploaded video or audio file to be converted.</summary>
public sealed record CreateMediaRequest
{
    /// <summary>An available file of a video or audio type, from <c>POST /files</c>.</summary>
    [Required]
    public Guid FileId { get; init; }
}

/// <summary>
/// A conversion. <c>status</c> is <c>queued</c>, <c>processing</c>, <c>ready</c> or <c>failed</c>;
/// <c>kind</c> is <c>video</c> or <c>audio</c> once the file has been read. <c>links</c> is set when ready.
/// </summary>
public sealed record MediaResponse(
    Guid Id,
    Guid FileId,
    string Status,
    string? Kind,
    int Progress,
    string? Error,
    double? DurationSeconds,
    int? Width,
    int? Height,
    int[] Renditions,
    MediaLinks? Links,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt)
{
    internal static MediaResponse From(MediaAsset asset, MediaLinks? links = null) => new(
        asset.Id,
        asset.FileId,
        asset.Status.ToString().ToLowerInvariant(),
        asset.Kind?.ToString().ToLowerInvariant(),
        asset.Progress,
        asset.Error,
        asset.DurationSeconds,
        asset.Width,
        asset.Height,
        asset.RenditionHeights,
        links,
        asset.CreatedAt,
        asset.CompletedAt);
}

/// <summary>
/// Where to play the result, until <c>expiresAt</c>; ask for the media again for fresh links.
/// Video has <c>hls</c> (the master playlist, for adaptive streaming), <c>mp4</c> and <c>poster</c>;
/// audio has <c>audio</c>.
/// </summary>
public sealed record MediaLinks(Uri? Hls, Uri? Mp4, Uri? Poster, Uri? Audio, DateTimeOffset ExpiresAt);

/// <summary>Sent to real-time clients while a conversion runs.</summary>
public sealed record MediaProgress(Guid Id, int Progress);
