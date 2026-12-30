namespace Acme.Live.Server.Sessions;

/// <summary>
/// The last reliable messages sent to a session, by sequence number, so a client that reconnects
/// gets what it missed. A fixed-size ring: the oldest message makes room for the newest.
/// Not thread-safe; <see cref="Session"/> locks around it.
/// </summary>
internal sealed class ReplayBuffer(int capacity)
{
    private readonly (long Seq, ReadOnlyMemory<byte> Bytes)[] _items = new (long, ReadOnlyMemory<byte>)[capacity];
    private int _count;
    private int _next;

    public void Add(long seq, ReadOnlyMemory<byte> bytes)
    {
        if (capacity == 0)
        {
            return;
        }

        _items[_next] = (seq, bytes);
        _next = (_next + 1) % capacity;
        _count = Math.Min(_count + 1, capacity);
    }

    /// <summary>
    /// Every message after <paramref name="lastSeq"/>, oldest first, or null when some of them are
    /// no longer kept (a gap), so the caller must send fresh state instead.
    /// </summary>
    public IReadOnlyList<ReadOnlyMemory<byte>>? After(long lastSeq, long newestSeq)
    {
        if (lastSeq >= newestSeq)
        {
            return [];
        }

        var oldest = _count == 0 ? newestSeq + 1 : _items[(_next - _count + capacity) % capacity].Seq;
        if (lastSeq + 1 < oldest)
        {
            return null;
        }

        var missed = new List<ReadOnlyMemory<byte>>((int)(newestSeq - lastSeq));
        for (var i = 0; i < _count; i++)
        {
            var item = _items[(_next - _count + i + capacity) % capacity];
            if (item.Seq > lastSeq)
            {
                missed.Add(item.Bytes);
            }
        }

        return missed;
    }
}
