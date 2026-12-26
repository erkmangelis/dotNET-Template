using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using LiteNetLib;
using LiteNetLib.Utils;

namespace MyProject.Server.IntegrationTests;

/// <summary>A test's end of a LiteNetLib connection: the same JSON messages as <see cref="TestClient"/>, over UDP.</summary>
public sealed class UdpTestClient : IDisposable
{
    private readonly Channel<JsonElement> _received = Channel.CreateUnbounded<JsonElement>();
    private readonly TaskCompletionSource<DisconnectInfo> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly NetManager _manager;
    private readonly NetPeer _peer;

    public UdpTestClient(int port, string key)
    {
        var listener = new EventBasedNetListener();
        listener.NetworkReceiveEvent += (_, reader, _, _) =>
            _received.Writer.TryWrite(JsonDocument.Parse(reader.GetRemainingBytes()).RootElement.Clone());
        listener.PeerConnectedEvent += _ => _connected.TrySetResult();
        listener.PeerDisconnectedEvent += (_, info) => _closed.TrySetResult(info);
        _manager = new NetManager(listener) { UnsyncedEvents = true, ChannelsCount = 2 };
        _manager.Start();
        var hello = new NetDataWriter();
        hello.Put(key);
        _peer = _manager.Connect(new IPEndPoint(IPAddress.Loopback, port), hello);
    }

    /// <summary>Waits until LiteNetLib has connected: anything sent before that is lost.</summary>
    public Task ConnectedAsync() => _connected.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

    public void Hello(string name) =>
        Send(new Dictionary<string, object?>
        {
            ["type"] = "hello",
            ["versions"] = TestClient.Versions,
            ["name"] = name,
#if (UseTokenAuth)
            ["accessToken"] = TestTokens.For($"user-{name}", name),
#endif
        });

    public void Send(object message) =>
        _peer.Send(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message, JsonSerializerOptions.Web)), 0, DeliveryMethod.ReliableOrdered);

    public async Task<JsonElement> ReceiveAsync(string type)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (true)
        {
            var message = await _received.Reader.ReadAsync(timeout.Token);
            if (message.GetProperty("type").GetString() == type)
            {
                return message;
            }
        }
    }

    /// <summary>Waits for the server to disconnect, and returns the close code it sent, if any.</summary>
    public async Task<int?> ClosedAsync()
    {
        var info = await _closed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        return info.AdditionalData is { AvailableBytes: >= 4 } data ? data.GetInt() : null;
    }

    public void Dispose() => _manager.Stop();
}
