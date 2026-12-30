using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace MyProject.Server.IntegrationTests;

/// <summary>With --transport udp, native clients play over LiteNetLib in the same rooms as WebSocket clients.</summary>
public sealed class UdpTests(ServerFactory factory)
{
    private int Port => PortOf(factory);

    [Fact]
    public async Task A_UDP_client_shares_a_room_with_a_WebSocket_client()
    {
        var room = $"udp-{Guid.NewGuid():N}"[..20];
        using var engine = new UdpTestClient(Port, "ek-app-slug/1");
        await engine.ConnectedAsync();
        engine.Hello("Engine");
        await engine.ReceiveAsync("welcome");
        engine.Send(new { type = "join", room });
        await engine.ReceiveAsync("joined");
        await using var browser = await factory.ConnectAsync("Browser");
        await browser.ReceiveAsync("welcome");
        await browser.SendAsync(new { type = "join", room });
        await browser.ReceiveAsync("joined");

        await browser.SendAsync(new { type = "chat", room, text = "hi engine" });
        Assert.Equal("hi engine", (await engine.ReceiveAsync("chat")).GetProperty("text").GetString());

#if (UseExample)
        engine.Send(new { type = "input", room, data = new { dx = 1, dy = 0 } });
#else
        engine.Send(new { type = "input", room, data = new { value = 1 } });
#endif
        Assert.Equal(room, (await engine.ReceiveAsync("state")).GetProperty("room").GetString());
    }

    [Fact]
    public async Task The_wrong_connection_key_is_turned_away()
    {
        using var stranger = new UdpTestClient(Port, "some-other-game");

        Assert.Null(await stranger.ClosedAsync());
    }

    [Fact]
    public async Task No_hello_in_time_closes_the_connection()
    {
        await using var impatient = factory.WithWebHostBuilder(builder => builder.UseSetting("Server:HandshakeTimeoutSeconds", "1"));
        using var quiet = new UdpTestClient(PortOf(impatient), "ek-app-slug/1");

        Assert.Equal(4003, await quiet.ClosedAsync());
    }

    private static int PortOf(WebApplicationFactory<Program> server) => server.Services.GetRequiredService<UdpTransport>().LocalPort;
}
