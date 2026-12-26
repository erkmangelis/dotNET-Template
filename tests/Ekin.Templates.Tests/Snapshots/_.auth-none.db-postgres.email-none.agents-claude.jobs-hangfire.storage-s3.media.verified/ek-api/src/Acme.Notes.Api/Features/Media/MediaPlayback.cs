using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace Acme.Notes.Api.Features.Media;

/// <summary>
/// Playback without a sign-in header, which video players do not send. The MP4, poster and audio
/// are short-lived signed storage links. HLS is a set of files that point at each other, so its
/// playlists are served by the API: a playlist link carries a time-limited token for that one media,
/// the master playlist passes the token on to the size playlists, and those list signed storage
/// links for their segments. Nothing in the bucket becomes public.
/// </summary>
internal sealed partial class MediaPlayback(IObjectStorage storage, IDataProtectionProvider protection, IOptions<MediaOptions> options, TimeProvider time)
{
    private const string Purpose = "Media.Hls";

    private TimeSpan Lifetime => TimeSpan.FromMinutes(options.Value.LinkMinutes);

    /// <summary>The token for <paramref name="id"/>'s playlists, valid for <see cref="MediaOptions.LinkMinutes"/>.</summary>
    public string CreateToken(Guid id) =>
        Protector().Protect(id.ToString("N"), time.GetUtcNow().Add(Lifetime));

    /// <summary>Whether <paramref name="token"/> was made for <paramref name="id"/> and has not expired.</summary>
    public bool IsValid(string? token, Guid id)
    {
        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        try
        {
            var payload = Protector().Unprotect(token, out var expiration);
            return expiration > time.GetUtcNow()
                && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(payload), Encoding.ASCII.GetBytes(id.ToString("N")));
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>A signed link that plays <paramref name="name"/> inline. Outputs are made by ffmpeg, never uploaded, so inline is safe.</summary>
    public Task<Uri> LinkAsync(Guid id, string name) =>
        storage.CreateViewUrlAsync(MediaKeys.For(id, name), MediaKeys.ContentType(name), Lifetime);

    /// <summary>Only the playlists ffmpeg writes: <c>master.m3u8</c> and <c>&lt;n&gt;/index.m3u8</c>.</summary>
    public static bool IsPlaylist(string path) => PlaylistPath().IsMatch(path);

    /// <summary>
    /// The playlist at <paramref name="path"/>, rewritten for the client: in the master, each size's
    /// playlist gets the token; in a size playlist, each segment becomes a signed storage link.
    /// Null when there is no such playlist.
    /// </summary>
    public async Task<string?> PlaylistAsync(Guid id, string path, string token, CancellationToken cancellationToken)
    {
        await using var content = await storage.OpenReadAsync(MediaKeys.For(id, "hls/" + path), cancellationToken);
        if (content is null)
        {
            return null;
        }

        using var reader = new StreamReader(content);
        var text = await reader.ReadToEndAsync(cancellationToken);
        var folder = path.Contains('/', StringComparison.Ordinal) ? path[..path.IndexOf('/', StringComparison.Ordinal)] : null;
        var lines = new List<string>();
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            if (line.Length == 0 || line.StartsWith('#'))
            {
                lines.Add(line);
            }
            else if (folder is null && IsPlaylist(line))
            {
                lines.Add($"{line}?token={Uri.EscapeDataString(token)}");
            }
            else if (folder is not null && SegmentName().IsMatch(line))
            {
                var link = await storage.CreateViewUrlAsync(MediaKeys.For(id, $"hls/{folder}/{line}"), MediaKeys.ContentType(line), Lifetime);
                lines.Add(link.ToString());
            }

            // Any other line is left out: the client only ever gets URIs this class built.
        }

        return string.Join('\n', lines);
    }

    private ITimeLimitedDataProtector Protector() => protection.CreateProtector(Purpose).ToTimeLimitedDataProtector();

    [GeneratedRegex(@"^(master|[0-9]{1,2}/index)\.m3u8$")]
    private static partial Regex PlaylistPath();

    [GeneratedRegex(@"^seg_[0-9]{3,6}\.ts$")]
    private static partial Regex SegmentName();
}
