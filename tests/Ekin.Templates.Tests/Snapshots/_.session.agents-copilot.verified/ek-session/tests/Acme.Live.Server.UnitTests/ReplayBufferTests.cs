namespace Acme.Live.Server.UnitTests;

public sealed class ReplayBufferTests
{
    [Fact]
    public void Returns_the_messages_after_the_last_one_seen()
    {
        var buffer = Filled(capacity: 8, count: 5);

        Assert.Equal([4, 5], buffer.After(lastSeq: 3, newestSeq: 5)!.Select(First));
    }

    [Fact]
    public void Returns_nothing_when_the_client_has_everything()
    {
        var buffer = Filled(capacity: 8, count: 5);

        Assert.Empty(buffer.After(lastSeq: 5, newestSeq: 5)!);
    }

    [Fact]
    public void Returns_null_when_missed_messages_have_already_been_overwritten()
    {
        var buffer = Filled(capacity: 4, count: 10);

        Assert.Null(buffer.After(lastSeq: 2, newestSeq: 10));
        Assert.Equal([7, 8, 9, 10], buffer.After(lastSeq: 6, newestSeq: 10)!.Select(First));
    }

    private static ReplayBuffer Filled(int capacity, int count)
    {
        var buffer = new ReplayBuffer(capacity);
        for (var seq = 1; seq <= count; seq++)
        {
            buffer.Add(seq, new[] { (byte)seq });
        }

        return buffer;
    }

    private static int First(ReadOnlyMemory<byte> bytes) => bytes.Span[0];
}
