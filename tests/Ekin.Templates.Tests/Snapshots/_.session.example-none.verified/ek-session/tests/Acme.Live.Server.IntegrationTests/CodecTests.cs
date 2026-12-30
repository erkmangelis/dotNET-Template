using System.Net.WebSockets;

namespace Acme.Live.Server.IntegrationTests;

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
}
