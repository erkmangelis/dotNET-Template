using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace MyProject.Server.Rooms;

/// <summary>What <see cref="RoomRegistry.Open"/> did.</summary>
internal enum RoomOpening
{
    /// <summary>The room runs with the game you gave it.</summary>
    Opened,

    /// <summary>A room of that name is already running; its game was kept. Pick another name (a new PIN).</summary>
    AlreadyRunning,

    /// <summary>The name is not 1 to 32 lower-case letters, digits and dashes.</summary>
    InvalidName,

    /// <summary>The server runs <c>Rooms:MaxRooms</c> rooms already.</summary>
    ServerFull,
}

/// <summary>The running rooms by name. A room starts when the first member asks to join it (or server code opens it) and closes when it has been empty for <c>Rooms:IdleSeconds</c>.</summary>
internal sealed partial class RoomRegistry(
    IOptions<RoomOptions> options,
    IRoomGameFactory games,
    IRoomGate gate,
    ServerMetrics metrics,
    TimeProvider time,
#if (UsePostgres)
    RoomArchive archive,
#endif
    ILoggerFactory loggers)
{
    private readonly Dictionary<string, Room> _rooms = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IPAddress> _openers = new(StringComparer.Ordinal);
    private readonly Dictionary<IPAddress, int> _openedBy = [];
    private readonly Lock _lock = new();
    private readonly ILogger _logger = loggers.CreateLogger<Room>();

    /// <summary>Rooms with members, and how many each has.</summary>
    public Dictionary<string, int> MemberCounts()
    {
        lock (_lock)
        {
            return _rooms.Values.Where(room => room.MemberCount > 0).ToDictionary(room => room.Name, room => room.MemberCount, StringComparer.Ordinal);
        }
    }

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _rooms.Count;
            }
        }
    }

    /// <summary>Lower-case letters, digits and dashes, up to 32: safe in logs, URLs and metrics.</summary>
    public static bool IsValidName(string name) => ValidName().IsMatch(name);

    /// <summary>
    /// Queues work for a room, starting the room if it is not running; a started room counts against
    /// <paramref name="opener"/> until it closes. Answers why not, or null when queued.
    /// </summary>
    public string? PostOrStart(string name, RoomWork work, IPAddress? opener = null)
    {
        // A room that closed between the lookup and the post is replaced by a new one: try twice.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            Room room;
            lock (_lock)
            {
                if (!_rooms.TryGetValue(name, out room!))
                {
                    if (!gate.CanOpen(name))
                    {
                        return ErrorCodes.NoSuchRoom;
                    }

                    if (_rooms.Count >= options.Value.MaxRooms)
                    {
                        return ErrorCodes.ServerFull;
                    }

                    var address = ConnectionLimiter.Key(opener);
                    var opened = _openedBy.GetValueOrDefault(address);
                    if (options.Value.MaxOpenedPerAddress > 0 && opened >= options.Value.MaxOpenedPerAddress)
                    {
                        return ErrorCodes.TooManyRooms;
                    }

#if (UsePostgres)
                    room = new Room(name, games.Create(name), options.Value, metrics, time, _logger, RemoveIfIdle, archive);
#else
                    room = new Room(name, games.Create(name), options.Value, metrics, time, _logger, RemoveIfIdle);
#endif
                    _rooms[name] = room;
                    _openers[name] = address;
                    _openedBy[address] = opened + 1;
                    room.Start();
                }
            }

            if (room.TryPost(work))
            {
                return null;
            }

            if (!room.IsClosed)
            {
                return ErrorCodes.Busy;
            }
        }

        return ErrorCodes.Busy;
    }

    /// <summary>
    /// Opens a room from server code with a game you made for it (a quiz with its questions, a match
    /// with its players and settings), which <see cref="IRoomGameFactory"/> cannot do because it only
    /// gets the name. The gate is not asked and no address is charged: the server decided. Members then
    /// join it by name as usual; until the first does, it closes after <c>Rooms:IdleSeconds</c> like
    /// any empty room, so open it when someone is about to join. Safe to call from any thread.
    /// </summary>
    public RoomOpening Open(string name, IRoomGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (!IsValidName(name))
        {
            return RoomOpening.InvalidName;
        }

        lock (_lock)
        {
            if (_rooms.TryGetValue(name, out var running) && !running.IsClosed)
            {
                return RoomOpening.AlreadyRunning;
            }

            if (_rooms.Count >= options.Value.MaxRooms)
            {
                return RoomOpening.ServerFull;
            }

#if (UsePostgres)
            var room = new Room(name, game, options.Value, metrics, time, _logger, RemoveIfIdle, archive);
#else
            var room = new Room(name, game, options.Value, metrics, time, _logger, RemoveIfIdle);
#endif
            Forget(name);
            _rooms[name] = room;
            room.Start();
            return RoomOpening.Opened;
        }
    }

    /// <summary>Whether a room of that name is running now.</summary>
    public bool IsRunning(string name)
    {
        lock (_lock)
        {
            return _rooms.TryGetValue(name, out var room) && !room.IsClosed;
        }
    }

    /// <summary>Queues work for a running room only. Answers why not, or null when queued.</summary>
    public string? Post(string name, RoomWork work)
    {
        Room? room;
        lock (_lock)
        {
            _rooms.TryGetValue(name, out room);
        }

        return room is null || room.IsClosed ? ErrorCodes.NotInRoom : room.TryPost(work) ? null : ErrorCodes.Busy;
    }

    /// <summary>Takes an expired session out of every room it was in.</summary>
    public void LeaveAll(Session session)
    {
        foreach (var name in session.Rooms)
        {
            Post(name, new RoomWork.LeaveRoom(session, Notify: false));
        }
    }

    public async Task StopAllAsync()
    {
        Room[] rooms;
        lock (_lock)
        {
            rooms = [.. _rooms.Values];
            _rooms.Clear();
            _openers.Clear();
            _openedBy.Clear();
        }

        await Task.WhenAll(rooms.Select(room => room.StopAsync()));
    }

    // Called by the room's own loop when it has been empty long enough. Only the registered room of
    // that name is removed, and only if it closes with nothing waiting in its inbox.
    private bool RemoveIfIdle(Room room)
    {
        lock (_lock)
        {
            if (_rooms.TryGetValue(room.Name, out var current) && ReferenceEquals(current, room) && room.TryCloseIdle())
            {
                _rooms.Remove(room.Name);
                Forget(room.Name);
                LogClosed(_logger, room.Name);
                return true;
            }

            return false;
        }
    }

    private void Forget(string name)
    {
        if (_openers.Remove(name, out var address))
        {
            var opened = _openedBy.GetValueOrDefault(address) - 1;
            if (opened > 0)
            {
                _openedBy[address] = opened;
            }
            else
            {
                _openedBy.Remove(address);
            }
        }
    }

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]{0,30}[a-z0-9])?$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidName();

    [LoggerMessage(Level = LogLevel.Debug, Message = "Room {Room} closed after being empty")]
    private static partial void LogClosed(ILogger logger, string room);
}
