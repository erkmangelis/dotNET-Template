using System.Net;
using System.Threading.Channels;
using LiteNetLib;
using LiteNetLib.Utils;

namespace Acme.Live.Server.Transport.Udp;

/// <summary>
/// One client over LiteNetLib. Reliable messages go reliable and ordered; room state goes unreliable,
/// so a lost packet is never resent: the next tick replaces it. Clients drop state with an older
/// <c>tick</c> than one they have shown, as packets may arrive out of order.
/// </summary>
internal sealed class UdpConnection(NetPeer peer, IMessageCodec codec, ServerOptions options, ServerMetrics metrics) : IClientConnection
{
    private const byte ReliableChannel = 0;
    private const byte StateChannel = 1;

    private readonly Channel<byte[]> _inbox = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(options.MessageBurst * 2)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait,
    });
    private int _closeCode;
    private bool _gone;
    private DisconnectReason? _disconnected;

    public IPAddress? RemoteAddress => peer.Address;

    public IMessageCodec Codec => codec;

    public bool ClientSaidGoodbye => _disconnected == DisconnectReason.RemoteConnectionClose && Volatile.Read(ref _closeCode) == 0;

    /// <summary>Called on LiteNetLib's thread for every packet: copies it and hands it to the session's reader.</summary>
    public void Deliver(ReadOnlySpan<byte> bytes)
    {
        metrics.BytesReceived(bytes.Length);
        if (!_inbox.Writer.TryWrite(bytes.ToArray()))
        {
            // More than a burst waiting: the session's rate limit would drop them anyway.
            metrics.Dropped("rate-limited");
        }
    }

    /// <summary>Called on LiteNetLib's thread when the peer is gone, for whatever reason.</summary>
    public void Disconnected(DisconnectReason reason)
    {
        _disconnected = reason;
        Volatile.Write(ref _gone, true);
        _inbox.Writer.TryComplete();
    }

    public async ValueTask<ClientMessage?> ReceiveAsync(CancellationToken cancellationToken)
    {
        if (!await _inbox.Reader.WaitToReadAsync(cancellationToken) || !_inbox.Reader.TryRead(out var bytes))
        {
            return null;
        }

        if (bytes.Length > options.MaxMessageBytes)
        {
            throw new MessageTooBigException();
        }

        return codec.Decode(bytes);
    }

    public bool TrySend(OutboundMessage message)
    {
        if (Volatile.Read(ref _gone))
        {
            return false;
        }

        var bytes = message.Bytes.Span;
        // Unreliable packets are not split; state too big for one goes reliable instead.
        var unreliable = !message.Reliable && bytes.Length <= peer.GetMaxSinglePacketSize(DeliveryMethod.Unreliable);
        peer.Send(bytes, unreliable ? StateChannel : ReliableChannel, unreliable ? DeliveryMethod.Unreliable : DeliveryMethod.ReliableOrdered);
        metrics.BytesSent(bytes.Length);
        return true;
    }

    /// <summary>Disconnects with the close code and reason, as a WebSocket close would carry them.</summary>
    public void Close(int code, string reason, bool flush = true)
    {
        if (Interlocked.CompareExchange(ref _closeCode, code, 0) != 0 || Volatile.Read(ref _gone))
        {
            return;
        }

        var writer = new NetDataWriter();
        writer.Put(code);
        writer.Put(reason);
        peer.Disconnect(writer);
    }

    public Task CompleteAsync()
    {
        Close(CloseCodes.Normal, "bye");
        return Task.CompletedTask;
    }
}
