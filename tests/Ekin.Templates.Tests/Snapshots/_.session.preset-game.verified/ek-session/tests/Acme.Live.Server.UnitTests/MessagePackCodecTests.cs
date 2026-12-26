using MessagePack;

namespace Acme.Live.Server.UnitTests;

public sealed class MessagePackCodecTests
{
    private readonly MessagePackMessageCodec _codec = new(new JsonMessageCodec());

    [Fact]
    public void Client_messages_have_the_same_shape_as_in_JSON()
    {
        var bytes = MessagePackSerializer.ConvertFromJson("""{"type":"join","room":"lobby","id":3}""");

        var join = Assert.IsType<Join>(_codec.Decode(bytes));

        Assert.Equal("lobby", join.Room);
        Assert.Equal(3, join.Id);
    }

    [Fact]
    public void Server_messages_round_trip_to_the_same_JSON()
    {
        var bytes = _codec.Encode(new ErrorMessage(ErrorCodes.NotInRoom, "No.", ReplyTo: 7));

        Assert.Equal("""{"type":"error","code":"not-in-room","message":"No.","replyTo":7}""", MessagePackSerializer.ConvertToJson(bytes.Span));
    }

    [Theory]
    [InlineData(new byte[] { 0xC1 })]
    [InlineData(new byte[] { 0x92, 0x01 })]
    [InlineData(new byte[] { 0x81, 0xA4, 0x74, 0x79, 0x70, 0x65, 0xA8, 0x74, 0x65, 0x6C, 0x65, 0x70, 0x6F, 0x72, 0x74 })]
    public void Bytes_that_are_not_a_protocol_message_are_refused(byte[] bytes)
    {
        Assert.Throws<InvalidMessageException>(() => _codec.Decode(bytes));
    }

    [Fact]
    public void The_codec_is_picked_by_subprotocol_and_JSON_is_the_default()
    {
        var codecs = new MessageCodecs([new JsonMessageCodec(), _codec]);

        Assert.IsType<JsonMessageCodec>(codecs.Negotiate([]));
        Assert.Same(_codec, codecs.Negotiate(["ek-msgpack", "ek-json"]));
        Assert.Null(codecs.Negotiate(["ek-xml"]));
    }
}
