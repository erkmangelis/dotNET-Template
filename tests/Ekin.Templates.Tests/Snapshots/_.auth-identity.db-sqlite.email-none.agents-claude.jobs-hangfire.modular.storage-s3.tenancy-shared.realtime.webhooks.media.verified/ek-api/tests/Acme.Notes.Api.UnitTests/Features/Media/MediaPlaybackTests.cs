namespace Acme.Notes.Api.UnitTests.Features.Media;

public sealed class MediaPlaybackTests
{
    [Theory]
    [InlineData("master.m3u8", true)]
    [InlineData("0/index.m3u8", true)]
    [InlineData("12/index.m3u8", true)]
    [InlineData("../master.m3u8", false)]
    [InlineData("0/../../files/x", false)]
    [InlineData("0/seg_000.ts", false)]
    [InlineData("master.m3u8/../x", false)]
    [InlineData("", false)]
    public void Only_the_playlists_ffmpeg_writes_can_be_asked_for(string path, bool allowed)
    {
        Assert.Equal(allowed, MediaPlayback.IsPlaylist(path));
    }
}
