using System.Diagnostics.Metrics;
using System.Net;
using System.Net.WebSockets;
using Microsoft.Extensions.DependencyInjection;

namespace MyProject.Server.UnitTests;

public sealed class SessionTests
{
    [Fact]
    public void State_encoded_for_the_old_codec_is_dropped_after_a_resume_on_another_codec()
    {
        // A room reads the session's codec and encodes its state; the client resumes on the other
        // codec before the room sends. The old bytes must not reach the new connection: a MessagePack
        // client reading a JSON frame sees garbage.
        using var services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        var text = new FakeCodec("text");
        var binary = new FakeCodec("binary");
        var session = new Session("id", "token", "Ada", 1, new ServerOptions(), text, new ServerMetrics(services.GetRequiredService<IMeterFactory>()), TimeProvider.System);
        session.Attach(new FakeConnection(text), _ => null!, lastSeq: null);

        var codecTheRoomRead = session.Codec;
        var resumed = new FakeConnection(binary);
        session.Attach(resumed, _ => null!, lastSeq: null);
        session.SendDroppable(new byte[] { 1 }, codecTheRoomRead);
        session.SendDroppable(new byte[] { 2 }, session.Codec);

        Assert.Equal([binary.Welcome, 2], resumed.Sent.Select(message => message.Bytes.Span[0]));
    }

    private sealed class FakeCodec(string name) : IMessageCodec
    {
        public byte Welcome { get; } = (byte)(name.Length + 100);

        public string Subprotocol => name;

        public WebSocketMessageType MessageType => WebSocketMessageType.Binary;

        public ReadOnlyMemory<byte> Encode(ServerMessage message) => new[] { Welcome };

        public ClientMessage Decode(ReadOnlySpan<byte> bytes) => throw new InvalidMessageException("not used");
    }

    private sealed class FakeConnection(IMessageCodec codec) : IClientConnection
    {
        public List<OutboundMessage> Sent { get; } = [];

        public IPAddress? RemoteAddress => null;

        public IMessageCodec Codec => codec;

        public bool ClientSaidGoodbye => false;

        public ValueTask<ClientMessage?> ReceiveAsync(CancellationToken cancellationToken) => ValueTask.FromResult<ClientMessage?>(null);

        public Task CompleteAsync() => Task.CompletedTask;

        public bool TrySend(OutboundMessage message)
        {
            Sent.Add(message);
            return true;
        }

        public void Close(int code, string reason, bool flush = true)
        {
        }
    }
}
