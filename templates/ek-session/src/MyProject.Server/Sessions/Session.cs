namespace MyProject.Server.Sessions;

/// <summary>
/// One player or user, from hello until the session expires. It outlives connections: when a
/// connection drops, the session waits <c>Server:ResumeSeconds</c> for the client to come back with
/// its token, keeps its rooms, and keeps the reliable messages sent meanwhile for replay.
/// Thread-safe: rooms send from their own loops while the connection's loop reads.
/// </summary>
internal sealed class Session(string id, string token, string name, int version, ServerOptions options, IMessageCodec codec, ServerMetrics metrics, TimeProvider time)
{
    private readonly Lock _lock = new();
    private ReplayBuffer _replay = new(options.ReplayBufferLength);
    private IMessageCodec _codec = codec;
    private readonly HashSet<string> _rooms = new(StringComparer.Ordinal);
    private IClientConnection? _connection;
    private long _seq;
    private long? _detachedAt;
    private long _lastRateLimitNotice = long.MinValue;

    /// <summary>Public: other members see it. Short and random, never the token.</summary>
    public string Id { get; } = id;

    /// <summary>Secret: proves the session is yours when you resume it.</summary>
    public string Token { get; } = token;

    public string Name { get; } = name;

    public int Version { get; } = version;

    /// <summary>The <c>sub</c> of the access token that started the session; null without sign-in. Only the same user can resume it.</summary>
    public string? UserId { get; init; }

    public MemberInfo Member => new(Id, Name);

    /// <summary>Used only by the connection's receive loop.</summary>
    public TokenBucket Limiter { get; } = new(options.MessagesPerSecond, options.MessageBurst, time);

    public bool IsConnected
    {
        get
        {
            lock (_lock)
            {
                return _connection is not null;
            }
        }
    }

    /// <summary>The codec of the session's current connection: rooms encode state with it.</summary>
    public IMessageCodec Codec
    {
        get
        {
            lock (_lock)
            {
                return _codec;
            }
        }
    }

    public IClientConnection? Connection
    {
        get
        {
            lock (_lock)
            {
                return _connection;
            }
        }
    }

    public int RoomCount
    {
        get
        {
            lock (_lock)
            {
                return _rooms.Count;
            }
        }
    }

    public string[] Rooms
    {
        get
        {
            lock (_lock)
            {
                return [.. _rooms.Order(StringComparer.Ordinal)];
            }
        }
    }

    /// <summary>Called by a room's loop when the session joins or leaves it.</summary>
    public void AddRoom(string room)
    {
        lock (_lock)
        {
            _rooms.Add(room);
        }
    }

    public void RemoveRoom(string room)
    {
        lock (_lock)
        {
            _rooms.Remove(room);
        }
    }

    /// <summary>
    /// Sends a message the client must not miss: it gets the next sequence number and is kept for
    /// replay. A client whose queue is full of them is too slow: its connection is closed, and it can
    /// resume and catch up from the replay buffer.
    /// </summary>
    public void SendReliable(ServerMessage message)
    {
        lock (_lock)
        {
            var bytes = _codec.Encode(message with { Seq = ++_seq });
            _replay.Add(_seq, bytes);
            if (_connection is { } connection && !connection.TrySend(new OutboundMessage(bytes, Reliable: true)))
            {
                metrics.Dropped("too-slow");
                connection.Close(CloseCodes.TooSlow, "too slow", flush: false);
            }
        }
    }

    /// <summary>
    /// Sends state that the next tick replaces, encoded with <paramref name="codec"/>. A full queue or a
    /// missing connection drops it, and so does a connection on another codec: a client can resume on
    /// the other codec between the room reading <see cref="Codec"/> and this send.
    /// </summary>
    public void SendDroppable(ReadOnlyMemory<byte> bytes, IMessageCodec codec)
    {
        var connection = Connection;
        if (connection is null || connection.Codec != codec || !connection.TrySend(new OutboundMessage(bytes, Reliable: false)))
        {
            metrics.Dropped("queue-full");
        }
    }

    /// <summary>Sends an answer to this connection only (an error, a pong): no sequence number, no replay.</summary>
    public void Reply(ServerMessage message)
    {
        var codec = Codec;
        SendDroppable(codec.Encode(message), codec);
    }

    /// <summary>Rate-limit errors go out at most once a second, so a flood does not turn into a flood of errors.</summary>
    public bool ShouldNoticeRateLimit()
    {
        var now = time.GetTimestamp();
        lock (_lock)
        {
            if (_lastRateLimitNotice != long.MinValue && time.GetElapsedTime(_lastRateLimitNotice, now) < TimeSpan.FromSeconds(1))
            {
                return false;
            }

            _lastRateLimitNotice = now;
            return true;
        }
    }

    /// <summary>
    /// Puts a connection on the session: the welcome first, then, when resuming, the reliable
    /// messages after <paramref name="lastSeq"/>. All under the session's lock, so nothing a room
    /// sends meanwhile can overtake them. Returns the connection it replaces, and false for
    /// <c>Complete</c> when some missed messages are gone and the client needs fresh room state.
    /// </summary>
    public (IClientConnection? Previous, bool Complete) Attach(IClientConnection connection, Func<Session, ServerMessage> welcome, long? lastSeq)
    {
        lock (_lock)
        {
            var previous = _connection;
            _connection = connection;
            _detachedAt = null;
            if (connection.Codec != _codec)
            {
                // Resumed with another codec: kept messages are in the old one, so start afresh.
                _codec = connection.Codec;
                _replay = new ReplayBuffer(options.ReplayBufferLength);
            }

            connection.TrySend(new OutboundMessage(_codec.Encode(welcome(this)), Reliable: true));
            if (lastSeq is not { } last)
            {
                return (previous, true);
            }

            var missed = _replay.After(last, _seq);
            foreach (var bytes in missed ?? [])
            {
                if (!connection.TrySend(new OutboundMessage(bytes, Reliable: true)))
                {
                    connection.Close(CloseCodes.TooSlow, "too slow", flush: false);
                    break;
                }
            }

            return (previous, missed is not null);
        }
    }

    /// <summary>Takes the connection off, if it is still the current one, and starts the resume clock.</summary>
    public bool Detach(IClientConnection connection)
    {
        lock (_lock)
        {
            if (!ReferenceEquals(_connection, connection))
            {
                return false;
            }

            _connection = null;
            _detachedAt = time.GetTimestamp();
            return true;
        }
    }

    public bool HasExpired()
    {
        lock (_lock)
        {
            return _detachedAt is { } detached && time.GetElapsedTime(detached) >= TimeSpan.FromSeconds(options.ResumeSeconds);
        }
    }
}
