using System.Diagnostics;

namespace Acme.Notes.Api.IntegrationTests.Media;

/// <summary>
/// Clips made at test time from ffmpeg's built-in test sources, so no video or audio files sit in
/// the repository. Needs ffmpeg on the PATH (CI installs it; see docs/media.md).
/// </summary>
internal static class TestClips
{
    /// <summary>An MP4 with H.264 video and AAC sound.</summary>
    public static Task<byte[]> VideoAsync(int seconds = 3, int width = 1280, int height = 720) =>
        MakeAsync("clip.mp4", ["-f", "lavfi", "-i", $"testsrc=size={width}x{height}:rate=25", "-f", "lavfi", "-i", "sine=frequency=440",
            "-t", seconds.ToString(System.Globalization.CultureInfo.InvariantCulture), "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest"]);

    /// <summary>A WAV tone.</summary>
    public static Task<byte[]> AudioAsync(int seconds = 2) =>
        MakeAsync("tone.wav", ["-f", "lavfi", "-i", "sine=frequency=330", "-t", seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)]);

    /// <summary>An MP4 signature followed by noise: it passes the upload's type check, and ffprobe cannot read it.</summary>
    public static byte[] Corrupt()
    {
        var bytes = new byte[64 * 1024];
        Random.Shared.NextBytes(bytes);
        byte[] header = [0, 0, 0, 0x20, 0x66, 0x74, 0x79, 0x70, 0x69, 0x73, 0x6F, 0x6D];
        header.CopyTo(bytes, 0);
        return bytes;
    }

    private static async Task<byte[]> MakeAsync(string name, string[] arguments)
    {
        var folder = Directory.CreateTempSubdirectory("clip-");
        try
        {
            var output = Path.Combine(folder.FullName, name);
            var start = new ProcessStartInfo("ffmpeg") { RedirectStandardError = true, UseShellExecute = false };
            foreach (var argument in (string[])["-hide_banner", "-nostdin", "-y", "-v", "error", .. arguments, output])
            {
                start.ArgumentList.Add(argument);
            }

            using var process = Process.Start(start)!;
            var errors = await process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.True(process.ExitCode == 0, $"ffmpeg could not make the test clip: {errors}");
            return await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
