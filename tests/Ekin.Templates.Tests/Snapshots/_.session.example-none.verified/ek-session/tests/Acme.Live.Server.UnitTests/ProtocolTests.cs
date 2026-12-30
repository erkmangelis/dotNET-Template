using System.Text;

namespace Acme.Live.Server.UnitTests;

public sealed class ProtocolTests
{
    private readonly JsonMessageCodec _codec = new();

    [Fact]
    public void Client_messages_are_read_by_their_type()
    {
        var message = _codec.Decode(Encoding.UTF8.GetBytes("""{"room":"lobby","type":"join","id":3}"""));

        var join = Assert.IsType<Join>(message);
        Assert.Equal("lobby", join.Room);
        Assert.Equal(3, join.Id);
    }

    [Theory]
    [InlineData("""{"type":"teleport"}""")]
    [InlineData("""{"room":"lobby"}""")]
    [InlineData("""{"type":"join","room":"lobby","admin":true}""")]
    [InlineData("""{"type":"join"}""")]
    [InlineData("null")]
    [InlineData("not json")]
    public void Anything_else_is_refused(string text)
    {
        Assert.Throws<InvalidMessageException>(() => _codec.Decode(Encoding.UTF8.GetBytes(text)));
    }

    [Fact]
    public void Server_messages_carry_their_type_and_leave_out_nulls()
    {
        var json = Encoding.UTF8.GetString(_codec.Encode(new ErrorMessage(ErrorCodes.NotInRoom, "No.", ReplyTo: null)).Span);

        Assert.Equal("""{"type":"error","code":"not-in-room","message":"No."}""", json);
    }

    [Theory]
    [InlineData(new[] { 1 }, 1)]
    [InlineData(new[] { 1, 2, 3 }, 1)]
    [InlineData(new[] { 7 }, null)]
    [InlineData(new int[0], null)]
    public void The_highest_shared_version_wins(int[] offered, int? expected)
    {
        Assert.Equal(expected, ProtocolVersions.Negotiate(offered));
    }
}
