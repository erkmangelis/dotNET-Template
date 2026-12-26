namespace Acme.Notes.Api.UnitTests.Features.Media;

public sealed class MediaProbeTests
{
    private const string Video = """
        {"streams":[
          {"index":0,"codec_type":"video","width":1280,"height":720,"disposition":{"attached_pic":0}},
          {"index":1,"codec_type":"audio","disposition":{"attached_pic":0}}],
         "format":{"format_name":"mov,mp4,m4a,3gp,3g2,mj2","duration":"12.500000"}}
        """;

    private static readonly MediaOptions _limits = new() { MaxDurationSeconds = 60, MaxWidth = 1920, MaxHeight = 1080, MaxStreams = 4 };

    [Fact]
    public void A_video_with_sound_is_read_with_its_size_and_duration()
    {
        var probe = MediaProbe.Parse(Video);

        Assert.NotNull(probe);
        Assert.True(probe.HasVideo);
        Assert.True(probe.HasAudio);
        Assert.Equal((1280, 720), (probe.Width, probe.Height));
        Assert.Equal(12.5, probe.DurationSeconds);
        Assert.Equal(2, probe.Streams);
        Assert.Null(probe.Refusal(_limits));
    }

    [Fact]
    public void Cover_art_does_not_make_an_audio_file_a_video()
    {
        var probe = MediaProbe.Parse("""
            {"streams":[
              {"codec_type":"audio"},
              {"codec_type":"video","width":600,"height":600,"disposition":{"attached_pic":1}}],
             "format":{"format_name":"mp3","duration":"180.0"}}
            """);

        Assert.NotNull(probe);
        Assert.False(probe.HasVideo);
        Assert.True(probe.HasAudio);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"format":{}}""")]
    public void Output_that_is_not_ffprobe_json_reads_as_nothing(string json)
    {
        Assert.Null(MediaProbe.Parse(json));
    }

    [Theory]
    [InlineData(61, 1280, 720, 2, "longer than 60 seconds")]
    [InlineData(10, 3840, 2160, 2, "larger than 1920x1080")]
    [InlineData(10, 1280, 720, 9, "more than 4 streams")]
    [InlineData(0, 1280, 720, 2, "duration cannot be read")]
    public void A_file_outside_the_limits_is_refused_before_any_conversion(double duration, int width, int height, int streams, string reason)
    {
        var probe = new MediaProbe("mov", duration, streams, width, height, HasAudio: true);

        Assert.Contains(reason, probe.Refusal(_limits), StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_without_video_or_audio_is_refused()
    {
        Assert.Contains("no video or audio", new MediaProbe("mov", 5, 1, null, null, HasAudio: false).Refusal(_limits), StringComparison.Ordinal);
    }
}
