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

    /// <summary>Queues a message without waiting. False when the client's send queue is full.</summary>
    bool TrySend(OutboundMessage message);

    /// <summary>
    /// Starts closing without waiting. With <paramref name="flush"/>, queued messages go out first;
    /// without it, they are dropped. Only the first call counts.
    /// </summary>
    void Close(int code, string reason, bool flush = true);
}
