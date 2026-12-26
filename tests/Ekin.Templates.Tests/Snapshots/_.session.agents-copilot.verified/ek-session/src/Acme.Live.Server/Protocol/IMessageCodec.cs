using System.Net.WebSockets;
using System.Text.Json;

namespace Acme.Live.Server.Protocol;

/// <summary>
/// Turns protocol messages into bytes and back. The transport and the rooms only see this, so a
/// binary format can replace JSON without touching them.
/// </summary>
internal interface IMessageCodec
{
    /// <summary>The WebSocket subprotocol a client asks for to get this codec; JSON is also the default with none.</summary>
    string Subprotocol { get; }

    /// <summary>Text for JSON, binary for a binary format; the transport frames messages with it.</summary>
    WebSocketMessageType MessageType { get; }

    ReadOnlyMemory<byte> Encode(ServerMessage message);

    /// <summary>Reads one message, or throws <see cref="InvalidMessageException"/>.</summary>
    ClientMessage Decode(ReadOnlySpan<byte> bytes);
}

internal sealed class InvalidMessageException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>JSON, one object per message, with the source-generated <see cref="ProtocolJson"/> serializers.</summary>
internal sealed class JsonMessageCodec : IMessageCodec
{
    public string Subprotocol => "ek-json";

    public WebSocketMessageType MessageType => WebSocketMessageType.Text;

    public ReadOnlyMemory<byte> Encode(ServerMessage message) =>
        JsonSerializer.SerializeToUtf8Bytes(message, ProtocolJson.Default.ServerMessage);

    public ClientMessage Decode(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return JsonSerializer.Deserialize(bytes, ProtocolJson.Default.ClientMessage)
                ?? throw new InvalidMessageException("A message must be a JSON object.");
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            throw new InvalidMessageException(exception.Message, exception);
        }
    }
}
