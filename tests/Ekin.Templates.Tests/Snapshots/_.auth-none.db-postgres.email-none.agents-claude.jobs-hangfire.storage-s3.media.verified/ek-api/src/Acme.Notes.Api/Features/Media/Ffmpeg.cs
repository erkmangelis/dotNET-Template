using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Acme.Notes.Api.Features.Media;

/// <summary>What ffprobe read from a file.</summary>
/// <param name="Format">The demuxer ffprobe used, such as <c>mov,mp4,m4a,3gp,3g2,mj2</c>.</param>
/// <param name="DurationSeconds">How long it plays; 0 when ffprobe could not tell.</param>
/// <param name="Streams">How many streams of any kind the file has.</param>
/// <param name="Width">The first video stream's width, or null for audio.</param>
/// <param name="Height">The first video stream's height, or null for audio.</param>
/// <param name="HasAudio">Whether it has an audio stream.</param>
internal sealed record MediaProbe(string Format, double DurationSeconds, int Streams, int? Width, int? Height, bool HasAudio)
{
    public bool HasVideo => Width is > 0 && Height is > 0;

    /// <summary>Reads ffprobe's <c>-print_format json -show_format -show_streams</c> output; null when it is not that.</summary>
    public static MediaProbe? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!root.TryGetProperty("format", out var format) || !root.TryGetProperty("streams", out var streams) || streams.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var formatName = format.TryGetProperty("format_name", out var name) ? name.GetString() ?? "" : "";
            var duration = format.TryGetProperty("duration", out var d) && double.TryParse(d.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ? seconds : 0;
            int? width = null, height = null;
            var hasAudio = false;
            foreach (var stream in streams.EnumerateArray())
            {
                var type = stream.TryGetProperty("codec_type", out var t) ? t.GetString() : null;
                // Cover art in an audio file is a one-frame "video" stream; it does not make the file a video.
                var attachedPicture = stream.TryGetProperty("disposition", out var disposition)
                    && disposition.TryGetProperty("attached_pic", out var pic) && pic.GetInt32() == 1;
                if (type == "video" && !attachedPicture && width is null
                    && stream.TryGetProperty("width", out var w) && stream.TryGetProperty("height", out var h))
                {
                    width = w.GetInt32();
                    height = h.GetInt32();
                }
                else if (type == "audio")
                {
                    hasAudio = true;
                }
            }

            return new MediaProbe(formatName, duration, streams.GetArrayLength(), width, height, hasAudio);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>Why the file is refused before conversion, or null when it is within the limits.</summary>
    public string? Refusal(MediaOptions options)
    {
        if (!HasVideo && !HasAudio)
        {
            return "The file has no video or audio stream.";
        }

        if (DurationSeconds <= 0)
        {
            return "The file's duration cannot be read.";
        }

        if (DurationSeconds > options.MaxDurationSeconds)
        {
            return $"The file plays for longer than {options.MaxDurationSeconds} seconds.";
        }

        if (Streams > options.MaxStreams)
        {
            return $"The file has more than {options.MaxStreams} streams.";
        }

        return HasVideo && (Width > options.MaxWidth || Height > options.MaxHeight)
            ? $"The video is larger than {options.MaxWidth}x{options.MaxHeight}."
            : null;
    }
}

/// <summary>
/// The argument lists for ffprobe and ffmpeg. Every list reads one local file through the file
/// protocol only, and only with a demuxer from <see cref="MediaOptions.AllowedFormats"/>, so a
/// crafted file cannot make ffmpeg open a URL or another file (the HLS and concat tricks).
/// </summary>
internal static class FfmpegArguments
{
    // Bitrate caps per height, for players that pick a size by bandwidth.
    private static readonly (int Height, string MaxRate, string Buffer)[] _rates =
        [(240, "500k", "1000k"), (360, "800k", "1600k"), (480, "1400k", "2800k"), (720, "2800k", "5600k"), (1080, "5000k", "10000k"), (1440, "9000k", "18000k"), (2160, "16000k", "32000k")];

    public static List<string> Probe(string input, MediaOptions options) =>
        [.. InputGuards(options), "-v", "error", "-print_format", "json", "-show_format", "-show_streams", input];

    /// <summary>The HLS heights to make: those not taller than the source, and at least the smallest (or the source's own when it is smaller still).</summary>
    public static int[] Heights(int sourceHeight, int[] wanted)
    {
        var sorted = wanted.Where(height => height > 0).Distinct().Order().ToArray();
        var fitting = sorted.Where(height => height <= sourceHeight).ToArray();
        return fitting.Length > 0 ? fitting : [Even(Math.Min(sourceHeight, sorted.FirstOrDefault(sourceHeight)))];
    }

    /// <summary>One ffmpeg run: HLS at <paramref name="heights"/> with a master playlist, and an MP4 at the largest.</summary>
    public static List<string> Video(string input, string output, MediaProbe probe, int[] heights, MediaOptions options)
    {
        var args = Start(options);
        args.AddRange(["-i", input]);

        var labels = heights.Select((_, index) => $"v{index}").ToList();
        var split = string.Join("", labels.Select(label => $"[{label}s]")) + "[mps]";
        var scales = heights.Select((height, index) => $"[v{index}s]scale=-2:{height},format=yuv420p[v{index}]");
        var filter = $"[0:v]split={heights.Length + 1}{split};{string.Join(";", scales)};[mps]scale=-2:{heights[^1]},format=yuv420p[mp]";
        args.AddRange(["-filter_complex", filter]);

        for (var index = 0; index < heights.Length; index++)
        {
            args.AddRange(["-map", $"[v{index}]"]);
            if (probe.HasAudio)
            {
                args.AddRange(["-map", "0:a:0"]);
            }
        }

        args.AddRange(["-c:v", "libx264", "-preset", options.Preset, "-profile:v", "main", "-crf", "23"]);
        for (var index = 0; index < heights.Length; index++)
        {
            var (_, maxRate, buffer) = RateFor(heights[index]);
            args.AddRange([$"-maxrate:v:{index}", maxRate, $"-bufsize:v:{index}", buffer]);
        }

        // A keyframe every two seconds at most, so every segment starts with one.
        args.AddRange(["-force_key_frames", "expr:gte(t,n_forced*2)", "-sc_threshold", "0"]);
        if (probe.HasAudio)
        {
            args.AddRange(["-c:a", "aac", "-b:a", "128k", "-ac", "2"]);
        }

        var streamMap = string.Join(" ", heights.Select((_, index) => probe.HasAudio ? $"v:{index},a:{index}" : $"v:{index}"));
        args.AddRange(
        [
            "-f", "hls", "-hls_time", "6", "-hls_playlist_type", "vod", "-hls_flags", "independent_segments",
            "-hls_segment_filename", Path.Combine(output, "hls", "%v", "seg_%03d.ts"),
            "-master_pl_name", "master.m3u8", "-var_stream_map", streamMap,
            Path.Combine(output, "hls", "%v", "index.m3u8"),
        ]);

        args.AddRange(["-map", "[mp]"]);
        if (probe.HasAudio)
        {
            args.AddRange(["-map", "0:a:0", "-c:a", "aac", "-b:a", "128k", "-ac", "2"]);
        }

        args.AddRange(["-c:v", "libx264", "-preset", options.Preset, "-profile:v", "main", "-crf", "23", "-movflags", "+faststart", Path.Combine(output, MediaKeys.Mp4)]);
        return args;
    }

    /// <summary>A poster frame a second in (or halfway through a shorter video), at most 720 pixels tall.</summary>
    public static List<string> Poster(string input, string output, MediaProbe probe, MediaOptions options)
    {
        var at = Math.Min(1, probe.DurationSeconds / 2).ToString("0.###", CultureInfo.InvariantCulture);
        var height = Math.Min(probe.Height ?? 720, 720);
        var args = Start(options);
        args.AddRange(["-ss", at, "-i", input, "-frames:v", "1", "-vf", $"scale=-2:{Even(height)}", "-q:v", "3", Path.Combine(output, MediaKeys.Poster)]);
        return args;
    }

    /// <summary>Audio only: loudness-normalised (EBU R128 loudnorm) to AAC in an M4A file.</summary>
    public static List<string> Audio(string input, string output, MediaOptions options)
    {
        var target = options.LoudnessTarget.ToString("0.#", CultureInfo.InvariantCulture);
        var args = Start(options);
        args.AddRange(["-i", input, "-vn", "-af", $"loudnorm=I={target}:TP=-1.5:LRA=11", "-c:a", "aac", "-b:a", "160k", "-ar", "48000", "-movflags", "+faststart", Path.Combine(output, MediaKeys.Audio)]);
        return args;
    }

    // Options that go before every input: only local files, only the allowed containers.
    private static string[] InputGuards(MediaOptions options) =>
        ["-protocol_whitelist", "file", "-format_whitelist", string.Join(",", options.AllowedFormats)];

    private static List<string> Start(MediaOptions options)
    {
        List<string> args = ["-hide_banner", "-nostdin", "-y", "-v", "error", "-progress", "pipe:1", "-nostats"];
        if (options.Threads > 0)
        {
            args.AddRange(["-threads", options.Threads.ToString(CultureInfo.InvariantCulture)]);
        }

        args.AddRange(InputGuards(options));
        return args;
    }

    private static (int Height, string MaxRate, string Buffer) RateFor(int height) =>
        _rates.FirstOrDefault(rate => rate.Height >= height, _rates[^1]);

    // x264 needs even sizes.
    private static int Even(int value) => Math.Max(2, value - (value % 2));
}

/// <summary>Turns ffmpeg's <c>-progress</c> lines into a percentage of the file's duration.</summary>
internal static class FfmpegProgress
{
    /// <summary>0 to 100 for an <c>out_time_us=</c> line, 100 for <c>progress=end</c>, null for any other line.</summary>
    public static int? Parse(string line, double durationSeconds)
    {
        if (line == "progress=end")
        {
            return 100;
        }

        const string Prefix = "out_time_us=";
        if (durationSeconds <= 0 || !line.StartsWith(Prefix, StringComparison.Ordinal)
            || !long.TryParse(line.AsSpan(Prefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out var micros))
        {
            return null;
        }

        return (int)Math.Clamp(micros / 10_000d / durationSeconds, 0, 99);
    }
}

/// <param name="ExitCode">ffmpeg's exit code; 0 means it finished.</param>
/// <param name="Output">What it wrote to standard output (ffprobe's JSON), when that was asked for.</param>
/// <param name="ErrorTail">The end of what it wrote to standard error, for the log. Never shown to clients.</param>
internal sealed record FfmpegResult(int ExitCode, string Output, string ErrorTail);

/// <summary>
/// Starts ffmpeg or ffprobe as a child process: the arguments one by one (no shell), in the job's
/// own folder, and killed with everything it started when the token is cancelled.
/// </summary>
internal static class FfmpegRunner
{
    private const int ErrorTailLength = 4000;

    /// <param name="program">ffmpeg or ffprobe, from <see cref="MediaOptions"/>.</param>
    /// <param name="arguments">The arguments, each passed as it is: no shell ever reads them.</param>
    /// <param name="workingDirectory">The job's own folder.</param>
    /// <param name="onProgressLine">Each standard output line, for <c>-progress pipe:1</c>; null keeps the output instead.</param>
    /// <param name="cancellationToken">Kills the process and everything it started.</param>
    public static async Task<FfmpegResult> RunAsync(string program, IReadOnlyList<string> arguments, string workingDirectory, Action<string>? onProgressLine, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(program)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{program} did not start.");
        var output = new StringBuilder();
        var errors = new StringBuilder();
        var readOutput = Task.Run(async () =>
        {
            while (await process.StandardOutput.ReadLineAsync(CancellationToken.None) is { } line)
            {
                if (onProgressLine is null)
                {
                    output.AppendLine(line);
                }
                else
                {
                    onProgressLine(line);
                }
            }
        }, CancellationToken.None);
        var readErrors = Task.Run(async () =>
        {
            var buffer = new char[1024];
            int read;
            while ((read = await process.StandardError.ReadAsync(buffer, CancellationToken.None)) > 0)
            {
                errors.Append(buffer, 0, read);
                if (errors.Length > ErrorTailLength * 2)
                {
                    errors.Remove(0, errors.Length - ErrorTailLength);
                }
            }
        }, CancellationToken.None);

        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }
        finally
        {
            await Task.WhenAll(readOutput, readErrors);
        }

        var tail = errors.Length > ErrorTailLength ? errors.ToString(errors.Length - ErrorTailLength, ErrorTailLength) : errors.ToString();
        return new FfmpegResult(process.ExitCode, output.ToString(), tail.Trim());
    }
}
