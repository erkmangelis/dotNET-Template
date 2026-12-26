namespace Acme.Notes.Api.UnitTests.Features.Media;

public sealed class FfmpegArgumentsTests
{
    private static readonly MediaOptions _options = new();
    private static readonly MediaProbe _video = new("mov", 30, 2, 1920, 1080, HasAudio: true);

    public static TheoryData<string, List<string>> Commands => new()
    {
        { "probe", FfmpegArguments.Probe("input", _options) },
        { "video", FfmpegArguments.Video("input", "out", _video, [360, 720, 1080], _options) },
        { "poster", FfmpegArguments.Poster("input", "out", _video, _options) },
        { "audio", FfmpegArguments.Audio("input", "out", _options) },
    };

    [Theory]
    [MemberData(nameof(Commands))]
    public void Every_command_reads_only_a_local_file_with_an_allowed_container(string command, List<string> args)
    {
        var input = args.IndexOf("-i") is var at and >= 0 ? at : args.IndexOf("input");
        var protocols = args.IndexOf("-protocol_whitelist");
        var formats = args.IndexOf("-format_whitelist");

        Assert.True(protocols >= 0 && protocols < input, $"{command}: -protocol_whitelist must come before the input");
        Assert.Equal("file", args[protocols + 1]);
        Assert.True(formats >= 0 && formats < input, $"{command}: -format_whitelist must come before the input");
        Assert.DoesNotContain("hls", args[formats + 1].Split(','));
        Assert.DoesNotContain("concat", args[formats + 1].Split(','));
        Assert.Single(args, arg => arg == "input");
    }

    [Theory]
    [InlineData(1080, new[] { 360, 720, 1080 })]
    [InlineData(800, new[] { 360, 720 })]
    [InlineData(720, new[] { 360, 720 })]
    [InlineData(240, new[] { 240 })]
    [InlineData(241, new[] { 240 })]
    public void Sizes_taller_than_the_source_are_left_out(int source, int[] expected)
    {
        Assert.Equal(expected, FfmpegArguments.Heights(source, [1080, 360, 720]));
    }

    [Fact]
    public void A_video_without_sound_maps_no_audio()
    {
        var silent = _video with { HasAudio = false };

        var args = FfmpegArguments.Video("input", "out", silent, [360, 720], _options);

        Assert.DoesNotContain("0:a:0", args);
        Assert.Equal("v:0 v:1", args[args.IndexOf("-var_stream_map") + 1]);
    }

    [Fact]
    public void A_video_with_sound_pairs_each_size_with_the_audio()
    {
        var args = FfmpegArguments.Video("input", "out", _video, [360, 720], _options);

        Assert.Equal("v:0,a:0 v:1,a:1", args[args.IndexOf("-var_stream_map") + 1]);
        Assert.Contains("[v0s]scale=-2:360,format=yuv420p[v0]", args[args.IndexOf("-filter_complex") + 1], StringComparison.Ordinal);
    }

    [Fact]
    public void Audio_is_normalised_to_the_configured_loudness()
    {
        var args = FfmpegArguments.Audio("input", "out", new MediaOptions { LoudnessTarget = -23 });

        Assert.Contains(args, arg => arg.StartsWith("loudnorm=I=-23:", StringComparison.Ordinal));
    }
}
