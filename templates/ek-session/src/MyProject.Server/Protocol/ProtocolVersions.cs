namespace MyProject.Server.Protocol;

internal static class ProtocolVersions
{
    /// <summary>Protocol versions this server speaks. Add a version here before changing any message.</summary>
    public static readonly int[] Supported = [1];

    /// <summary>The highest version both sides speak, or null when there is none.</summary>
    public static int? Negotiate(IEnumerable<int> offered) =>
        offered.Where(Supported.Contains).Select(version => (int?)version).Max();
}

/// <summary>The <c>code</c> of an <see cref="ErrorMessage"/>. Clients may switch on these; never rename one.</summary>
internal static class ErrorCodes
{
    public const string BadMessage = "bad-message";
    public const string HandshakeFirst = "handshake-first";
    public const string UnsupportedVersion = "unsupported-version";
    public const string RateLimited = "rate-limited";
    public const string InvalidRoom = "invalid-room";
    public const string RoomFull = "room-full";
    public const string TooManyRooms = "too-many-rooms";
    public const string ServerFull = "server-full";
    public const string NotInRoom = "not-in-room";
    public const string Busy = "busy";
    public const string InvalidText = "invalid-text";
    public const string InvalidName = "invalid-name";
    public const string BadInput = "bad-input";

    /// <summary>No room by that name is open, and the server's <see cref="IRoomGate"/> does not let a client open it.</summary>
    public const string NoSuchRoom = "no-such-room";

    /// <summary>The room's game did not let this member in (<see cref="IRoomGame.CanJoin"/>).</summary>
    public const string JoinRefused = "join-refused";

    /// <summary>The join ticket is not for this room, has expired, is for another user, or tickets are off.</summary>
    public const string BadTicket = "bad-ticket";

    /// <summary>Chat is turned off on this server (<c>Rooms:AllowChat</c>).</summary>
    public const string ChatOff = "chat-off";
#if (UseTokenAuth)
    public const string Unauthorized = "unauthorized";
#endif
}

/// <summary>
/// WebSocket close codes. 1000–1015 are the standard ones; 4000–4999 are this protocol's own, so a
/// client can tell why it was closed and whether resuming makes sense.
/// </summary>
internal static class CloseCodes
{
    public const int Normal = 1000;
    public const int ProtocolError = 1002;
    public const int UnsupportedData = 1003;
    public const int InvalidData = 1007;
    public const int PolicyViolation = 1008;
    public const int TooBig = 1009;
    public const int ServerRestart = 1012;
    public const int TryAgainLater = 1013;

    /// <summary>Another connection resumed this session. Do not reconnect automatically.</summary>
    public const int Replaced = 4001;

    /// <summary>The client read too slowly and reliable messages piled up. Reconnect and resume.</summary>
    public const int TooSlow = 4002;

    /// <summary>No hello arrived in time.</summary>
    public const int HandshakeTimeout = 4003;
#if (UseTokenAuth)

    /// <summary>The access token was missing, expired or not for this server. Get a new one before reconnecting.</summary>
    public const int Unauthorized = 4004;
#endif
}
