namespace MyProject.Server.Protocol;

/// <summary>
/// The codecs this server speaks. A client picks one with a WebSocket subprotocol
/// (<c>Sec-WebSocket-Protocol: ek-msgpack</c>); a client that asks for none gets JSON. Each
/// connection keeps its own codec, so browsers on JSON and engines on a binary format share rooms.
/// </summary>
internal sealed class MessageCodecs(IEnumerable<IMessageCodec> codecs)
{
    private readonly IMessageCodec[] _codecs = [.. codecs];

    public IMessageCodec Default => _codecs[0];

    public IReadOnlyList<IMessageCodec> All => _codecs;

    /// <summary>The first requested subprotocol this server speaks, or null when the client asked only for ones it does not.</summary>
    public IMessageCodec? Negotiate(IList<string> requested) =>
        requested.Count == 0
            ? Default
            : requested.Select(name => _codecs.FirstOrDefault(codec => string.Equals(codec.Subprotocol, name, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(codec => codec is not null);
}
