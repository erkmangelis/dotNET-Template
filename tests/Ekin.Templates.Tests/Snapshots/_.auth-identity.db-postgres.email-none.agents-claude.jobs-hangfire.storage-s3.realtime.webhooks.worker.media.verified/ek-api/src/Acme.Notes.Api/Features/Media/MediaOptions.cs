using System.ComponentModel.DataAnnotations;

namespace Acme.Notes.Api.Features.Media;

/// <summary>Media processing settings, bound from the <c>Media</c> section.</summary>
internal sealed class MediaOptions
{
    public const string SectionName = "Media";

    /// <summary>The ffmpeg program: a name on the PATH or a full path. The worker image installs it.</summary>
    [Required]
    public string FfmpegPath { get; set; } = "ffmpeg";

    /// <summary>The ffprobe program, which reads a file's streams before anything is converted.</summary>
    [Required]
    public string FfprobePath { get; set; } = "ffprobe";

    /// <summary>Files that play for longer are refused before any conversion.</summary>
    [Range(1, 24 * 60 * 60)]
    public int MaxDurationSeconds { get; set; } = 2 * 60 * 60;

    /// <summary>Video wider than this is refused.</summary>
    [Range(16, 16384)]
    public int MaxWidth { get; set; } = 3840;

    /// <summary>Video taller than this is refused.</summary>
    [Range(16, 16384)]
    public int MaxHeight { get; set; } = 2160;

    /// <summary>Files with more streams (video, audio, subtitles, data) are refused: a real recording has a handful.</summary>
    [Range(1, 64)]
    public int MaxStreams { get; set; } = 8;

    /// <summary>How long one conversion may run before ffmpeg is killed and the media marked failed.</summary>
    [Range(1, 24 * 60 * 60)]
    public int TimeoutSeconds { get; set; } = 60 * 60;

    /// <summary>Conversions running at once in one process. Each uses several cores; raise it only with the CPUs to match.</summary>
    [Range(1, 64)]
    public int MaxConcurrent { get; set; } = 1;

    /// <summary>Threads ffmpeg may use per conversion. 0 lets ffmpeg choose, usually one per core.</summary>
    [Range(0, 64)]
    public int Threads { get; set; }

    /// <summary>The HLS sizes to make, by height in pixels. Sizes taller than the source are left out; the smallest is always made.</summary>
    [MinLength(1)]
    public int[] Renditions { get; set; } = [360, 720, 1080];

    /// <summary>x264's speed and size trade-off: faster presets make bigger files. See ffmpeg's H.264 guide.</summary>
    [Required]
    [AllowedValues("ultrafast", "superfast", "veryfast", "faster", "fast", "medium", "slow", "slower", "veryslow")]
    public string Preset { get; set; } = "veryfast";

    /// <summary>The loudness audio is normalised to, in LUFS (EBU R128 measurement). -16 suits streaming and podcasts.</summary>
    [Range(-70, -5)]
    public double LoudnessTarget { get; set; } = -16;

    /// <summary>How long the playback links in a media response work.</summary>
    [Range(1, 24 * 60)]
    public int LinkMinutes { get; set; } = 60;

    /// <summary>
    /// The containers ffmpeg may read, by demuxer name. Anything else is refused, which keeps out the
    /// playlist and concat formats that can make ffmpeg open other files.
    /// </summary>
    [MinLength(1)]
    public string[] AllowedFormats { get; set; } = ["mov", "mp4", "m4a", "matroska", "webm", "mp3", "wav", "ogg", "flac", "aac"];
}
