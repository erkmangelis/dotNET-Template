namespace Acme.Live.Server.IntegrationTests;

/// <summary>With --presence redis, every server sees who is online on all of them.</summary>
public sealed class RedisPresenceTests(ServerFactory factory)
{
    [Fact]
    public async Task One_server_sees_the_rooms_of_another()
    {
        // A second server instance on the same Redis, as behind a load balancer.
        await using var other = factory.WithWebHostBuilder(_ => { });
        await using var reader = factory.WithWebHostBuilder(builder => builder.UseSetting("Rooms:ListNames", "true"));
        var room = $"elsewhere-{Guid.NewGuid():N}"[..20];
        await using var ana = await ServerFactory.ConnectAsync(other, "Ana");
        await ana.ReceiveAsync("welcome");
        await ana.SendAsync(new { type = "join", room });
        await ana.ReceiveAsync("joined");
        using var http = reader.CreateClient();

        var presence = await PresenceTests.EventuallyAsync(http, snapshot => snapshot.GetProperty("rooms").TryGetProperty(room, out _));

        Assert.Equal(1, presence.GetProperty("rooms").GetProperty(room).GetInt32());
        Assert.True(presence.GetProperty("servers").GetInt32() >= 2);
    }
}
