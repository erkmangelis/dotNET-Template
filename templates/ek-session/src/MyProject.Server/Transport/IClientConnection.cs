using System.Net;

namespace MyProject.Server.Transport;

/// <summary>A message on its way to one client: bytes already encoded, and whether it may be dropped.</summary>
internal readonly record struct OutboundMessage(ReadOnlyMemory<byte> Bytes, bool Reliable);

/// <summary>
/// One client's connection, whatever carries it. Sessions and rooms only use this, so another
/// transport can sit beside WebSockets without changing them.
/// </summary>
internal interface IClientConnection
{
    IPAddress? RemoteAddress { get; }

    /// <summary>How this client's messages are encoded: picked when it connected.</summary>
    IMessageCodec Codec { get; }

    /// <summary>
    /// Waits for the next message from the client, or null once it has gone. Throws
    /// <see cref="InvalidMessageException"/> for bytes that are no protocol message.
    /// </summary>
    ValueTask<ClientMessage?> ReceiveAsync(CancellationToken cancellationToken);

    /// <summary>True when the client closed on purpose: its session ends now instead of waiting for a resume.</summary>
    bool ClientSaidGoodbye { get; }

    /// <summary>Lets queued messages go out (up to a short limit), then closes the connection.</summary>
    Task CompleteAsync();

    /// <summary>Queues a message without waiting. False when the client's send queue is full.</summary>
    bool TrySend(OutboundMessage message);

    /// <summary>
    /// Starts closing without waiting. With <paramref name="flush"/>, queued messages go out first;
    /// without it, they are dropped. Only the first call counts.
    /// </summary>
    void Close(int code, string reason, bool flush = true);
}
