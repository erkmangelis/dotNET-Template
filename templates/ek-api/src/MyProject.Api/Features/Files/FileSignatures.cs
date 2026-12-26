using System.Text;

namespace MyProject.Api.Features.Files;

/// <summary>
/// Tells a file's type from its first bytes, its signature, never from the name or the type the
/// client sent: a renamed executable stays an executable. Add a signature here to accept a new type,
/// then list the type in <c>Files:AllowedTypes</c>.
/// </summary>
internal static class FileSignatures
{
    /// <summary>How many bytes <see cref="Detect"/> looks at.</summary>
    public const int HeaderLength = 4096;

    public const string Png = "image/png";
    public const string Jpeg = "image/jpeg";
    public const string Gif = "image/gif";
    public const string Webp = "image/webp";
    public const string Pdf = "application/pdf";
    public const string Xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    public const string Zip = "application/zip";
    public const string Csv = "text/csv";
    public const string Text = "text/plain";
#if (UseMedia)
    public const string Mp4 = "video/mp4";
    public const string QuickTime = "video/quicktime";
    public const string Webm = "video/webm";
    public const string Matroska = "video/x-matroska";
    public const string M4a = "audio/mp4";
    public const string Mp3 = "audio/mpeg";
    public const string Aac = "audio/aac";
    public const string Wav = "audio/wav";
    public const string Ogg = "audio/ogg";
    public const string Flac = "audio/flac";
#endif

    private static readonly UTF8Encoding _strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static bool IsImage(string contentType) => contentType is Png or Jpeg or Gif or Webp;
#if (UseMedia)

    /// <summary>A video or audio type that media processing (Features/Media) can convert.</summary>
    public static bool IsMedia(string contentType) => contentType is Mp4 or QuickTime or Webm or Matroska or M4a or Mp3 or Aac or Wav or Ogg or Flac;
#endif

    /// <summary>The content type <paramref name="header"/> starts, or null when it is none this app knows.</summary>
    /// <param name="header">The file's first bytes, up to <see cref="HeaderLength"/>.</param>
    /// <param name="fileName">Only tells apart types that share a signature: a spreadsheet from another zip, CSV from plain text.</param>
    public static string? Detect(ReadOnlySpan<byte> header, string fileName)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        return header switch
        {
            [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, ..] => Png,
            [0xFF, 0xD8, 0xFF, ..] => Jpeg,
            [0x47, 0x49, 0x46, 0x38, 0x37 or 0x39, 0x61, ..] => Gif,
            [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, ..] => Webp,
            [0x25, 0x50, 0x44, 0x46, 0x2D, ..] => Pdf,
            [0x50, 0x4B, 0x03, 0x04, ..] => extension == ".xlsx" ? Xlsx : Zip,
#if (UseMedia)
            // ISO base media: an "ftyp" box whose brand tells audio-only M4A and QuickTime from MP4.
            [_, _, _, _, 0x66, 0x74, 0x79, 0x70, 0x4D, 0x34, 0x41, 0x20, ..] => M4a,
            [_, _, _, _, 0x66, 0x74, 0x79, 0x70, 0x71, 0x74, 0x20, 0x20, ..] => QuickTime,
            [_, _, _, _, 0x66, 0x74, 0x79, 0x70, ..] => Mp4,
            // EBML: WebM and Matroska share it; WebM is the stricter subset browsers play.
            [0x1A, 0x45, 0xDF, 0xA3, ..] => extension == ".mkv" ? Matroska : Webm,
            [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x41, 0x56, 0x45, ..] => Wav,
            [0x4F, 0x67, 0x67, 0x53, ..] => Ogg,
            [0x66, 0x4C, 0x61, 0x43, ..] => Flac,
            [0x49, 0x44, 0x33, ..] => Mp3,
            [0xFF, 0xF1 or 0xF9, ..] => Aac,
            [0xFF, 0xFB or 0xFA or 0xF3 or 0xF2 or 0xE3 or 0xE2, ..] => Mp3,
#endif
            _ when IsText(header) => extension == ".csv" ? Csv : Text,
            _ => null,
        };
    }

    /// <summary>UTF-8 without control characters (DEL included) other than tab and line breaks. A sequence cut off at the end of the header still counts.</summary>
    private static bool IsText(ReadOnlySpan<byte> header)
    {
        if (header.IsEmpty)
        {
            return false;
        }

        foreach (var value in header)
        {
            if ((value < 0x20 && value is not ((byte)'\t' or (byte)'\n' or (byte)'\r')) || value == 0x7F)
            {
                return false;
            }
        }

        // Drop a multi-byte character the header may have cut in two.
        var end = header.Length;
        for (var back = 1; back <= 3 && back <= header.Length; back++)
        {
            var value = header[^back];
            if ((value & 0xC0) == 0xC0)
            {
                end = header.Length - back;
                break;
            }

            if ((value & 0x80) == 0)
            {
                break;
            }
        }

        try
        {
            _strictUtf8.GetCharCount(header[..end]);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }
}
