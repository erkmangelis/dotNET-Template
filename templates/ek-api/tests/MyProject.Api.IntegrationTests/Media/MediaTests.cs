using System.Net;
using System.Net.Http.Json;

namespace MyProject.Api.IntegrationTests.Media;

/// <summary>Real conversions: clips made with ffmpeg, uploaded, converted by the job and played back from storage.</summary>
public sealed class MediaTests(ApiFactory api) : IAsyncLifetime
{
    private HttpClient _client = null!;

#if (UseAuth)
    public async ValueTask InitializeAsync() => _client = (await TestUsers.SignInNewUserAsync(api)).Client;
#else
    public ValueTask InitializeAsync()
    {
        _client = api.CreateClient();
        return ValueTask.CompletedTask;
    }
#endif

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_video_becomes_hls_an_mp4_and_a_poster_that_play_from_storage()
    {
        var file = await TestFiles.UploadOkAsync(_client, await TestClips.VideoAsync(width: 1280, height: 720), "clip.mp4");
        Assert.Equal("video/mp4", file.ContentType);

        var created = await CreateAsync(file.Id);
        var media = await ReadyAsync(created.Id);

        Assert.Equal("video", media.Kind);
        Assert.Equal([360, 720], media.Renditions);
        Assert.Equal((1280, 720), (media.Width, media.Height));
        Assert.InRange(media.DurationSeconds!.Value, 2.5, 3.5);
        Assert.NotNull(media.Links);

        // The master playlist comes from the API with the token, and passes it on to each size's playlist.
        using var master = await _client.GetAsync(media.Links.Hls!.PathAndQuery, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, master.StatusCode);
        Assert.Equal("application/vnd.apple.mpegurl", master.Content.Headers.ContentType?.MediaType);
        var masterText = await master.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var variant = masterText.Split('\n').First(line => line.StartsWith("0/index.m3u8?token=", StringComparison.Ordinal));

        // A size's playlist lists signed storage links, which a player fetches without the API.
        var playlistPath = media.Links.Hls.AbsolutePath.Replace("master.m3u8", variant, StringComparison.Ordinal);
        using var sizePlaylist = await _client.GetAsync(playlistPath, TestContext.Current.CancellationToken);
        var segment = (await sizePlaylist.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Split('\n').First(line => line.StartsWith("http", StringComparison.Ordinal));
        using var storage = new HttpClient();
        var segmentBytes = await storage.GetByteArrayAsync(new Uri(segment), TestContext.Current.CancellationToken);
        Assert.Equal(0x47, segmentBytes[0]);

        var mp4 = await storage.GetByteArrayAsync(media.Links.Mp4!, TestContext.Current.CancellationToken);
        Assert.Equal("ftyp"u8.ToArray(), mp4[4..8]);
        var poster = await storage.GetByteArrayAsync(media.Links.Poster!, TestContext.Current.CancellationToken);
        Assert.Equal([0xFF, 0xD8, 0xFF], poster[..3]);
    }

    [Fact]
    public async Task Audio_becomes_a_normalised_aac_file()
    {
        var file = await TestFiles.UploadOkAsync(_client, await TestClips.AudioAsync(), "tone.wav");

        var media = await ReadyAsync((await CreateAsync(file.Id)).Id);

        Assert.Equal("audio", media.Kind);
        Assert.Empty(media.Renditions);
        Assert.Null(media.Links!.Hls);
        using var storage = new HttpClient();
        var audio = await storage.GetByteArrayAsync(media.Links.Audio!, TestContext.Current.CancellationToken);
        Assert.Equal("ftyp"u8.ToArray(), audio[4..8]);
    }

    [Fact]
    public async Task A_file_ffprobe_cannot_read_fails_with_a_reason_and_is_not_retried()
    {
        var file = await TestFiles.UploadOkAsync(_client, TestClips.Corrupt(), "broken.mp4");

        var media = await DoneAsync((await CreateAsync(file.Id)).Id);

        Assert.Equal("failed", media.Status);
        Assert.Contains("not a video or audio file that can be read", media.Error, StringComparison.Ordinal);
        Assert.Null(media.Links);
    }

    [Fact]
    public async Task A_file_over_the_limits_is_refused_before_conversion()
    {
        // The tests allow 10 seconds (ApiFactory); this clip plays for 12.
        var file = await TestFiles.UploadOkAsync(_client, await TestClips.VideoAsync(seconds: 12, width: 160, height: 90), "long.mp4");

        var media = await DoneAsync((await CreateAsync(file.Id)).Id);

        Assert.Equal("failed", media.Status);
        Assert.Contains("longer than 10 seconds", media.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_conversion_that_runs_past_its_time_limit_is_killed()
    {
        // An endless test source: only the token ends it.
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var started = DateTimeOffset.UtcNow;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FfmpegRunner.RunAsync(
            "ffmpeg", ["-hide_banner", "-nostdin", "-f", "lavfi", "-i", "testsrc=size=1920x1080", "-f", "null", "-"], Path.GetTempPath(), static _ => { }, limit.Token));

        Assert.True(DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(10), "ffmpeg was not killed when the time ran out");
    }

    [Fact]
    public async Task Asking_twice_for_the_same_file_gives_the_same_conversion()
    {
        var file = await TestFiles.UploadOkAsync(_client, await TestClips.AudioAsync(seconds: 1), "twice.wav");

        var first = await CreateAsync(file.Id);
        using var second = await _client.PostAsJsonAsync("/v1/media", new { fileId = file.Id }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(first.Id, (await second.Content.ReadFromJsonAsync<MediaResponse>(TestContext.Current.CancellationToken))!.Id);
    }

    [Fact]
    public async Task A_file_that_is_not_video_or_audio_cannot_be_converted()
    {
        var file = await TestFiles.UploadOkAsync(_client, TestFiles.Png(), "photo.png");

        using var response = await _client.PostAsJsonAsync("/v1/media", new { fileId = file.Id }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task A_playlist_needs_the_token_of_its_own_media()
    {
        var file = await TestFiles.UploadOkAsync(_client, await TestClips.VideoAsync(seconds: 1, width: 320, height: 240), "short.mp4");
        var media = await ReadyAsync((await CreateAsync(file.Id)).Id);
        var token = media.Links!.Hls!.Query;
        using var anonymous = api.CreateClient();

        using var withToken = await anonymous.GetAsync(media.Links.Hls.PathAndQuery, TestContext.Current.CancellationToken);
        using var noToken = await anonymous.GetAsync(media.Links.Hls.AbsolutePath, TestContext.Current.CancellationToken);
        using var otherMedia = await anonymous.GetAsync($"/media-playlists/{Guid.NewGuid()}/master.m3u8{token}", TestContext.Current.CancellationToken);
        using var notAPlaylist = await anonymous.GetAsync($"/media-playlists/{media.Id}/0/seg_000.ts{token}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, withToken.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, noToken.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, otherMedia.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, notAPlaylist.StatusCode);
    }

    [Fact]
    public async Task Deleting_a_conversion_removes_it_and_keeps_the_file()
    {
        var file = await TestFiles.UploadOkAsync(_client, await TestClips.AudioAsync(seconds: 1), "delete.wav");
        var media = await ReadyAsync((await CreateAsync(file.Id)).Id);

        using var deleted = await _client.DeleteAsync($"/v1/media/{media.Id}", TestContext.Current.CancellationToken);
        using var gone = await _client.GetAsync($"/v1/media/{media.Id}", TestContext.Current.CancellationToken);
        using var kept = await _client.GetAsync($"/v1/files/{file.Id}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
    }
#if (UseAuth)

    [Fact]
    public async Task Another_user_cannot_see_or_convert_my_media()
    {
        var file = await TestFiles.UploadOkAsync(_client, await TestClips.AudioAsync(seconds: 1), "mine.wav");
        var media = await CreateAsync(file.Id);
        using var other = (await TestUsers.SignInNewUserAsync(api)).Client;

        using var read = await other.GetAsync($"/v1/media/{media.Id}", TestContext.Current.CancellationToken);
        using var convert = await other.PostAsJsonAsync("/v1/media", new { fileId = file.Id }, TestContext.Current.CancellationToken);
        using var delete = await other.DeleteAsync($"/v1/media/{media.Id}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, convert.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
    }
#endif

    private async Task<MediaResponse> CreateAsync(Guid fileId)
    {
        using var response = await _client.PostAsJsonAsync("/v1/media", new { fileId }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<MediaResponse>(TestContext.Current.CancellationToken))!;
    }

    private async Task<MediaResponse> ReadyAsync(Guid id)
    {
        var media = await DoneAsync(id);
        Assert.True(media.Status == "ready", $"The conversion failed: {media.Error}");
        return media;
    }

    private Task<MediaResponse> DoneAsync(Guid id) => Eventually.HoldsAsync(
        async () => (await _client.GetFromJsonAsync<MediaResponse>($"/v1/media/{id}", TestContext.Current.CancellationToken))!,
        media => media.Status is "ready" or "failed");
}
