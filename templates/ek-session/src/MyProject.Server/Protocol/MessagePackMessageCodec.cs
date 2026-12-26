using System.Net.WebSockets;
using System.Text;
using MessagePack;

namespace MyProject.Server.Protocol;

/// <summary>
/// MessagePack, for game engines and clients that prefer binary frames. The messages have the
/// same shape as the JSON ones (the same fields, the same <c>type</c>): each one is written as
/// JSON and turned into MessagePack, and read back the same way. So the JSON contracts stay the
/// one schema, and the same checks (unknown fields, missing <c>type</c>) apply to both.
/// </summary>
internal sealed class MessagePackMessageCodec(JsonMessageCodec json) : IMessageCodec
{
    public string Subprotocol => "ek-msgpack";

    public WebSocketMessageType MessageType => WebSocketMessageType.Binary;

    public ReadOnlyMemory<byte> Encode(ServerMessage message) =>
        MessagePackSerializer.ConvertFromJson(json.Encode(message).Span);

    public ClientMessage Decode(ReadOnlySpan<byte> bytes)
    {
        string text;
        try
        {
            text = MessagePackSerializer.ConvertToJson(bytes);
        }
        catch (MessagePackSerializationException exception)
        {
            throw new InvalidMessageException("A message must be one MessagePack map.", exception);
        }

        return json.Decode(Encoding.UTF8.GetBytes(text));
    }
}
