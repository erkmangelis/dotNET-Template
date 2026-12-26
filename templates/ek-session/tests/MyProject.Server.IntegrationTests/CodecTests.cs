using System.Net.WebSockets;

namespace MyProject.Server.IntegrationTests;

/// <summary>Each connection picks its codec with a subprotocol; one room serves all of them.</summary>
public sealed class CodecTests(ServerFactory factory)
{
    [Fact]
    public async Task No_subprotocol_means_JSON()
    {
        await using var client = await factory.ConnectAsync("Ada");

        await client.ReceiveAsync("welcome");

        Assert.Equal(WebSocketMessageType.Text, client.LastMessageType);
        Assert.Null(client.Socket.SubProtocol);
    }

    [Fact]
    public async Task An_unknown_subprotocol_is_refused_before_the_upgrade()
    {
        var ws = factory.Server.CreateWebSocketClient();
        ws.SubProtocols.Add("ek-xml");

        var error = await Assert.ThrowsAnyAsync<Exception>(() => ws.ConnectAsync(new Uri(factory.Server.BaseAddress, "/ws"), TestContext.Current.CancellationToken));

        Assert.Contains("400", error.Message, StringComparison.Ordinal);
    }
#if (UseMessagePack)

    [Fact]
    public async Task The_msgpack_subprotocol_gets_binary_frames()
    {
        await using var client = await factory.ConnectAsync("Ada", subprotocol: "ek-msgpack");

        var welcome = await client.ReceiveAsync("welcome");

        Assert.Equal(WebSocketMessageType.Binary, client.LastMessageType);
        Assert.Equal("ek-msgpack", client.Socket.SubProtocol);
        Assert.False(string.IsNullOrEmpty(welcome.GetProperty("token").GetString()));
    }

    [Fact]
    public async Task JSON_and_MessagePack_clients_share_a_room()
    {
        var room = $"mixed-{Guid.NewGuid():N}"[..20];
        await using var browser = await factory.ConnectAsync("Ada");
        await using var engine = await factory.ConnectAsync("Grace", subprotocol: "ek-msgpack");
        await browser.ReceiveAsync("welcome");
        await engine.ReceiveAsync("welcome");
        await browser.SendAsync(new { type = "join", room });
        await browser.ReceiveAsync("joined");
        await engine.SendAsync(new { type = "join", room });
        await engine.ReceiveAsync("joined");

        await engine.SendAsync(new { type = "chat", room, text = "hello from the engine" });

        var chat = await browser.ReceiveAsync("chat");
        Assert.Equal("hello from the engine", chat.GetProperty("text").GetString());
        Assert.Equal(WebSocketMessageType.Text, browser.LastMessageType);
        var state = await engine.ReceiveAsync("state");
        Assert.Equal(room, state.GetProperty("room").GetString());
        Assert.Equal(WebSocketMessageType.Binary, engine.LastMessageType);
    }

    [Fact]
    public async Task Text_frames_on_a_msgpack_connection_are_refused()
    {
        await using var client = await factory.ConnectAsync("Ada", hello: false, subprotocol: "ek-msgpack");

        await client.Socket.SendAsync("""{"type":"hello","versions":[1]}"""u8.ToArray(), WebSocketMessageType.Text, endOfMessage: true, TestContext.Current.CancellationToken);

        Assert.Equal((int)WebSocketCloseStatus.InvalidMessageType, await client.ClosedAsync());
    }

    [Fact]
    public async Task A_resume_on_the_other_codec_starts_the_rooms_afresh()
    {
        var room = $"switch-{Guid.NewGuid():N}"[..20];
        var first = await factory.ConnectAsync("Ada");
        var welcome = await first.ReceiveAsync("welcome");
        await first.SendAsync(new { type = "join", room });
        var joined = await first.ReceiveAsync("joined");
        first.Socket.Abort();

        await using var again = await factory.ConnectAsync("Ada", hello: false, subprotocol: "ek-msgpack");
        await again.SendAsync(new
        {
            type = "hello",
            versions = TestClient.Versions,
            // Claims to have missed the joined message: kept in JSON, it cannot be replayed as MessagePack.
            resume = new { token = welcome.GetProperty("token").GetString(), lastSeq = joined.GetProperty("seq").GetInt64() - 1 },
        });

        var resumed = await again.ReceiveAsync("welcome");
        Assert.True(resumed.GetProperty("resumed").GetBoolean());
        Assert.Equal(room, (await again.ReceiveAsync("joined")).GetProperty("room").GetString());
        first.Socket.Dispose();
    }
#endif
}
