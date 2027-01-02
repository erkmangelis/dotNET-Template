using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace MyProject.Server.Rooms;

/// <summary>
/// One room: an actor. A single loop reads the room's inbox and does one thing at a time (a join,
/// an input, a tick), so the members and the game state are only ever touched by that loop and need
/// no locks. A timer puts a tick into the inbox <c>Rooms:TickRate</c> times a second.
/// </summary>
internal sealed partial class Room : IDisposable
{
    private readonly Channel<RoomWork> _inbox;
    private readonly Dictionary<string, (Session Session, RoomMember Member)> _members = new(StringComparer.Ordinal);
    private readonly IRoomGame _game;
    private readonly RoomOptions _options;
    private readonly ServerMetrics _metrics;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Func<Room, bool> _closeWhenIdle;
#if (UsePostgres)
    private readonly RoomArchive _archive;
    private readonly List<ChatEntry> _history = [];
#endif
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _posting = new();
    private readonly TimeSpan _period;
    private int _memberCount;
    private long _tick;
    private long _lastTickAt;
    private long _emptySince;
    private Task _loop = Task.CompletedTask;
    private Task _ticker = Task.CompletedTask;
    private bool _closed;

    #if (UsePostgres)
    public Room(string name, IRoomGame game, RoomOptions options, ServerMetrics metrics, TimeProvider time, ILogger logger, Func<Room, bool> closeWhenIdle, RoomArchive archive)
#else
    public Room(string name, IRoomGame game, RoomOptions options, ServerMetrics metrics, TimeProvider time, ILogger logger, Func<Room, bool> closeWhenIdle)
#endif
    {
        Name = name;
        _game = game;
        _options = options;
        _metrics = metrics;
        _time = time;
        _logger = logger;
        _closeWhenIdle = closeWhenIdle;
#if (UsePostgres)
        _archive = archive;
#endif
        _period = TimeSpan.FromSeconds(1.0 / options.TickRate);
        _inbox = Channel.CreateBounded<RoomWork>(new BoundedChannelOptions(options.InboxLength)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
        });
        _lastTickAt = _emptySince = time.GetTimestamp();
    }

    public string Name { get; }

    /// <summary>Members right now, for presence. Read from other threads, so it may be a moment behind.</summary>
    public int MemberCount => Volatile.Read(ref _memberCount);

    /// <summary>True once the room stopped taking work; a new room of the same name may be made.</summary>
    public bool IsClosed
    {
        get
        {
            lock (_posting)
            {
                return _closed;
            }
        }
    }

    public void Start()
    {
        _ticker = TickAsync(_stop.Token);
        _loop = RunAsync();
    }

    /// <summary>Queues work without waiting. False when the inbox is full or the room has closed.</summary>
    public bool TryPost(RoomWork work)
    {
        lock (_posting)
        {
            return !_closed && _inbox.Writer.TryWrite(work);
        }
    }

    /// <summary>
    /// Closes the room if nothing is waiting in its inbox. Under the same lock as <see cref="TryPost"/>,
    /// so no join can slip in between the check and the close.
    /// </summary>
    public bool TryCloseIdle()
    {
        lock (_posting)
        {
            if (_closed || _inbox.Reader.Count > 0)
            {
                return false;
            }

            _closed = true;
            _inbox.Writer.TryComplete();
            return true;
        }
    }

    /// <summary>Stops taking work, lets the loop finish what is queued, and stops the timer.</summary>
    public async Task StopAsync()
    {
        lock (_posting)
        {
            _closed = true;
            _inbox.Writer.TryComplete();
        }

        await Task.WhenAll(_loop, _ticker);
    }

    public void Dispose() => _stop.Dispose();

    private async Task TickAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(_period, _time);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                if (!_inbox.Writer.TryWrite(RoomWork.RunTick.Instance))
                {
                    _metrics.TickSkipped();
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task RunAsync()
    {
#if (UsePostgres)
        // Before the first join is handled, so the first member already gets the history. With chat
        // off there is none to replay: lines kept while it was on stay in the database only.
        if (_options.AllowChat)
        {
            _history.AddRange(await _archive.RecentChatAsync(Name));
        }

#endif
        await foreach (var work in _inbox.Reader.ReadAllAsync())
        {
            try
            {
                Handle(work);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // A bug in one message must not kill the room for everyone in it.
                LogWorkFailed(_logger, exception, Name, work.GetType().Name);
            }
        }

        // The inbox is closed and empty: stop the timer too, and let it finish before letting go.
        await _stop.CancelAsync();
        await _ticker;
        Dispose();
    }

    private void Handle(RoomWork work)
    {
        switch (work)
        {
            case RoomWork.RunTick:
                RunTick();
                break;
            case RoomWork.JoinRoom join:
                Join(join.Session, join.Role);
                SendDirectMessages();
                break;
            case RoomWork.LeaveRoom leave:
                Leave(leave.Session, leave.Notify);
                SendDirectMessages();
                break;
            case RoomWork.GameInput input when _members.TryGetValue(input.Session.Id, out var entry):
                var accepted = _game.Input(entry.Member, input.Data);
                var refusal = TakeRefusal();
                if (!accepted)
                {
                    input.Session.Reply(refusal is null
                        ? new ErrorMessage(ErrorCodes.BadInput, "That input is not valid in this room.", input.ReplyTo)
                        : new ErrorMessage(refusal.Code, refusal.Message, input.ReplyTo));
                }

                SendDirectMessages();
                break;
            case RoomWork.SendChat chat when _members.TryGetValue(chat.Session.Id, out _):
                Broadcast(new ChatMessage(Name, chat.Session.Member, chat.Text));
#if (UsePostgres)
                Remember(chat.Session, chat.Text);
#endif
                break;
            case RoomWork.GameInput or RoomWork.SendChat:
                // The member left between sending and this loop reading it; nothing to do.
                break;
        }
    }

    private void Join(Session session, string? role)
    {
        if (!_members.ContainsKey(session.Id))
        {
            if (_members.Count >= _options.Capacity)
            {
                session.Reply(new ErrorMessage(ErrorCodes.RoomFull, $"Room {Name} is full."));
                return;
            }

            var member = new RoomMember(session.Id, session.Name, role);
            var allowed = _game.CanJoin(member);
            var refusal = TakeRefusal();
            if (!allowed)
            {
                // A room nobody got into still closes after Rooms:IdleSeconds, as an empty one does.
                session.Reply(refusal is null
                    ? new ErrorMessage(ErrorCodes.JoinRefused, $"Room {Name} did not let you in.")
                    : new ErrorMessage(refusal.Code, refusal.Message));
                return;
            }

            if (_options.AnnounceMembers)
            {
                Broadcast(new MemberJoined(Name, session.Member));
            }

            _members[session.Id] = (session, member);
            Volatile.Write(ref _memberCount, _members.Count);
            session.AddRoom(Name);
            _game.Join(member);
        }

        // Also sent again to a member who is already here: a resumed client that missed messages
        // asks for it to start from fresh state.
        session.SendReliable(new Joined(Name, [.. _members.Values.Select(entry => entry.Session.Member)], _game.Snapshot()));
#if (UsePostgres)
        if (_history.Count > 0)
        {
            session.SendReliable(new ChatHistory(Name, [.. _history]));
        }
#endif
    }
#if (UsePostgres)

    private void Remember(Session from, string text)
    {
        var at = _time.GetUtcNow();
        _archive.Chat(Name, from, text, at);
        _history.Add(new ChatEntry(from.Member, text, at));
        if (_history.Count > _archive.HistoryLength)
        {
            _history.RemoveAt(0);
        }
    }
#endif

    private void Leave(Session session, bool notify)
    {
        if (!_members.Remove(session.Id, out var entry))
        {
            return;
        }

        Volatile.Write(ref _memberCount, _members.Count);
        session.RemoveRoom(Name);
        _game.Leave(entry.Member);
        if (notify)
        {
            session.SendReliable(new Left(Name));
        }

        if (_options.AnnounceMembers)
        {
            Broadcast(new MemberLeft(Name, session.Id));
        }

        if (_members.Count == 0)
        {
            _emptySince = _time.GetTimestamp();
        }
    }

    private void RunTick()
    {
        var started = _time.GetTimestamp();
        var elapsed = _time.GetElapsedTime(_lastTickAt, started);
        _lastTickAt = started;
        _tick++;

        if (_members.Count == 0)
        {
            if (_time.GetElapsedTime(_emptySince, started) >= TimeSpan.FromSeconds(_options.IdleSeconds))
            {
                _closeWhenIdle(this);
            }

            return;
        }

        var state = _game.Tick(elapsed);
        SendDirectMessages();
#if (UsePostgres)
        if (_game.TakeResult() is { } result)
        {
            _archive.Result(Name, result);
        }

#endif
        if (state is not null)
        {
            // Encoded once per codec, not per member: state goes out every tick, so this is the hot path.
            var message = new RoomState(Name, _tick, state.Value);
            var encoded = new Dictionary<IMessageCodec, ReadOnlyMemory<byte>>(capacity: 2);
            foreach (var (session, _) in _members.Values)
            {
                var codec = session.Codec;
                if (!encoded.TryGetValue(codec, out var bytes))
                {
                    encoded[codec] = bytes = codec.Encode(message);
                }

                session.SendDroppable(bytes, codec);
            }
        }

        _metrics.Tick(_time.GetElapsedTime(started), _period);
    }

    /// <summary>Sends what the game left for single members; a member who is gone gets nothing.</summary>
    private void SendDirectMessages()
    {
        foreach (var direct in _game.TakeDirectMessages())
        {
            if (_members.TryGetValue(direct.MemberId, out var entry))
            {
                entry.Session.SendReliable(new Direct(Name, direct.Data));
            }
        }
    }

    private void Broadcast(ServerMessage message)
    {
        foreach (var (session, _) in _members.Values)
        {
            session.SendReliable(message);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Room {Room} failed to handle {Work}")]
    private static partial void LogWorkFailed(ILogger logger, Exception exception, string room, string work);

    /// <summary>
    /// The game's reason for its last answer, when it gave a well-formed one. A code or message that
    /// breaks the rules is dropped with a warning and the member gets the plain error: a bug in a
    /// game never sends markup, control characters or a wall of text to a client.
    /// </summary>
    private GameRefusal? TakeRefusal()
    {
        if (_game.TakeRefusal() is not { } refusal)
        {
            return null;
        }

        if (RefusalCode().IsMatch(refusal.Code) && refusal.Message is { Length: > 0 and <= MaxRefusalLength } message && !message.Any(char.IsControl))
        {
            return refusal;
        }

        LogBadRefusal(_logger, Name);
        return null;
    }

    private const int MaxRefusalLength = 200;

    [GeneratedRegex("^[a-z](?:[a-z0-9-]{0,30}[a-z0-9])?$", RegexOptions.CultureInvariant)]
    private static partial Regex RefusalCode();

    [LoggerMessage(Level = LogLevel.Warning, Message = "The game in room {Room} gave a refusal with a code or message outside the rules; sent the plain error instead")]
    private static partial void LogBadRefusal(ILogger logger, string room);
}
