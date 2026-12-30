using System.ComponentModel.DataAnnotations;

namespace Acme.Live.Server.Infrastructure;

/// <summary>Connection, session and limit settings, bound from the <c>Server</c> section.</summary>
internal sealed class ServerOptions
{
    public const string SectionName = "Server";

    /// <summary>The largest message a client may send, in bytes. A bigger one closes the connection with 1009.</summary>
    [Range(256, 1_048_576)]
    public int MaxMessageBytes { get; set; } = 4096;

    /// <summary>Messages waiting to be written to one client. When reliable ones fill it, the client is too slow and is closed.</summary>
    [Range(8, 65_536)]
    public int SendQueueLength { get; set; } = 256;

    /// <summary>How long a write to one client may take before the connection is given up.</summary>
    [Range(1, 120)]
    public int SendTimeoutSeconds { get; set; } = 10;

    /// <summary>How long a new connection has to send hello.</summary>
    [Range(1, 120)]
    public int HandshakeTimeoutSeconds { get; set; } = 10;

    /// <summary>How long a session survives a dropped connection, waiting for the client to resume it.</summary>
    [Range(0, 3600)]
    public int ResumeSeconds { get; set; } = 30;

    /// <summary>Reliable messages kept per session for replay on resume. Older ones are gone; the client then gets fresh room state.</summary>
    [Range(0, 65_536)]
    public int ReplayBufferLength { get; set; } = 256;

    /// <summary>Messages per second one session may send, on average (a token bucket).</summary>
    [Range(1, 10_000)]
    public int MessagesPerSecond { get; set; } = 30;

    /// <summary>Messages one session may send at once before the per-second limit applies.</summary>
    [Range(1, 10_000)]
    public int MessageBurst { get; set; } = 60;

    /// <summary>Open connections from one IP address. Behind a proxy, set ForwardedHeaders so this is the client's address.</summary>
    [Range(1, 100_000)]
    public int MaxConnectionsPerAddress { get; set; } = 20;

    /// <summary>Sessions this server holds at once, connected or waiting to resume.</summary>
    [Range(1, 1_000_000)]
    public int MaxSessions { get; set; } = 10_000;

    /// <summary>Rooms one session may be in at once.</summary>
    [Range(1, 100)]
    public int MaxRoomsPerSession { get; set; } = 4;

    /// <summary>
    /// Browser origins allowed to connect, such as <c>https://play.example.com</c>. Clients that send
    /// no Origin header (game engines, mobile apps, servers) are not affected. Empty: no browser may
    /// connect, except in Development, where any may. Blank entries are dropped, so an unset
    /// variable such as <c>Server__AllowedOrigins__0=</c> means none rather than a broken origin.
    /// </summary>
    public string[] AllowedOrigins
    {
        get;
        set => field = [.. value.Where(origin => !string.IsNullOrWhiteSpace(origin))];
    } = [];

    /// <summary>How long clients are told to wait before reconnecting when the server stops.</summary>
    [Range(1, 300)]
    public int RetryAfterSeconds { get; set; } = 5;

    /// <summary>How long connections and rooms get to finish after a stop signal.</summary>
    [Range(1, 300)]
    public int ShutdownTimeoutSeconds { get; set; } = 30;

    internal static bool AreValid(ServerOptions options) =>
        options.MessageBurst >= options.MessagesPerSecond
        && options.AllowedOrigins.All(origin =>
            origin != "*"
            && Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            && uri.Scheme is "https" or "http"
            && uri.AbsolutePath == "/");
}

/// <summary>Room settings, bound from the <c>Rooms</c> section.</summary>
internal sealed class RoomOptions
{
    public const string SectionName = "Rooms";

    /// <summary>Game ticks per second. Each tick applies the inputs that arrived and sends the state.</summary>
    [Range(1, 120)]
    public int TickRate { get; set; } = 20;

    /// <summary>Members one room holds.</summary>
    [Range(1, 10_000)]
    public int Capacity { get; set; } = 16;

    /// <summary>Rooms this server runs at once.</summary>
    [Range(1, 100_000)]
    public int MaxRooms { get; set; } = 1000;

    /// <summary>
    /// Rooms that clients from one address may have opened and still running at once; 0 for no limit.
    /// A room counts against the address of the member who started it until it closes. With the open
    /// gate (any name opens a room) this keeps a few addresses from filling <see cref="MaxRooms"/>:
    /// they would need <c>MaxRooms / MaxOpenedPerAddress</c> addresses. Raise it where many people
    /// share one address (a school, an office behind one NAT) and each starts rooms of their own.
    /// </summary>
    [Range(0, 100_000)]
    public int MaxOpenedPerAddress { get; set; } = 10;

    /// <summary>How long an empty room stays before it is closed.</summary>
    [Range(0, 86_400)]
    public int IdleSeconds { get; set; } = 60;

    /// <summary>Messages waiting for one room's loop. When it is full, new ones are refused with "busy".</summary>
    [Range(16, 1_000_000)]
    public int InboxLength { get; set; } = 4096;

    /// <summary>The longest chat message, in characters.</summary>
    [Range(1, 10_000)]
    public int MaxChatLength { get; set; } = 500;

    /// <summary>
    /// Whether members may chat in rooms. Off, a <c>chat</c> message is refused with <c>chat-off</c>,
    /// and nothing is kept or replayed. Turn it off where a room is not meant to be a channel between
    /// strangers (a quiz on a projector, say).
    /// </summary>
    public bool AllowChat { get; set; } = true;

    /// <summary>
    /// Whether <c>/presence</c> lists room names with their member counts. Off (the default), it shows
    /// only how many are online and how many rooms are busy: a room name that works as a secret (a
    /// PIN, an invite code) never leaks.
    /// </summary>
    public bool ListNames { get; set; }

    /// <summary>
    /// Whether everyone in a room hears <c>member-joined</c> and <c>member-left</c>. Off, a join or a
    /// leave sends nothing to the others (<c>joined</c> still lists who was there), so a lobby of 200
    /// costs 200 messages rather than about 20,000. Turn it off where the game's own state says who
    /// is playing.
    /// </summary>
    public bool AnnounceMembers { get; set; } = true;
}

/// <summary>Which proxies may set X-Forwarded-For and X-Forwarded-Proto, bound from the <c>ForwardedHeaders</c> section.</summary>
internal sealed class ForwardedHeadersSettings
{
    public const string SectionName = "ForwardedHeaders";

    /// <summary>Proxy networks in CIDR form, for example <c>172.16.0.0/12</c> for a Docker network.</summary>
    public string[] KnownNetworks { get; set; } = [];

    /// <summary>Single proxy addresses, for example <c>10.0.0.5</c>.</summary>
    public string[] KnownProxies { get; set; } = [];

    [Range(1, 10)]
    public int ForwardLimit { get; set; } = 1;

    internal static bool AreValid(ForwardedHeadersSettings settings) =>
        settings.KnownNetworks.All(network => System.Net.IPNetwork.TryParse(network, out _))
        && settings.KnownProxies.All(proxy => System.Net.IPAddress.TryParse(proxy, out _));
}
