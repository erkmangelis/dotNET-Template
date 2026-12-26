namespace Acme.Notes.Api.UnitTests.Features.Media;

public sealed class FfmpegProgressTests
{
    [Theory]
    [InlineData("out_time_us=5000000", 10, 50)]
    [InlineData("out_time_us=0", 10, 0)]
    [InlineData("out_time_us=12000000", 10, 99)]
    [InlineData("progress=end", 10, 100)]
    public void Progress_lines_become_a_percentage_of_the_duration(string line, double duration, int expected)
    {
        Assert.Equal(expected, FfmpegProgress.Parse(line, duration));
    }

    [Theory]
    [InlineData("frame=12", 10)]
    [InlineData("out_time_us=N/A", 10)]
    [InlineData("out_time_us=5000000", 0)]
    [InlineData("progress=continue", 10)]
    public void Other_lines_say_nothing(string line, double duration)
    {
        Assert.Null(FfmpegProgress.Parse(line, duration));
    }
}
