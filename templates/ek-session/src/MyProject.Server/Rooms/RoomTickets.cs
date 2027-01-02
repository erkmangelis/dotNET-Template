using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace MyProject.Server.Rooms;

/// <summary>Join tickets, bound from the <c>RoomTickets</c> section.</summary>
internal sealed class RoomTicketOptions
{
    public const string SectionName = "RoomTickets";

    /// <summary>The smallest key, in bytes.</summary>
    public const int MinimumKeyBytes = 32;

    /// <summary>
    /// The key that signs tickets, base64, at least 32 bytes (<c>openssl rand -base64 32</c>). A
    /// secret: set it in the environment (<c>RoomTickets__Key</c>), never in appsettings. Empty, tickets
    /// are off and a <c>join</c> with one answers <c>bad-ticket</c>. The code that issues tickets (this
    /// server, or the API that runs your lobby) must use the same key.
    /// </summary>
    public string Key { get; set; } = string.Empty;

    public static bool AreValid(RoomTicketOptions options)
    {
        if (options.Key.Length == 0)
        {
            return true;
        }

        var bytes = new byte[options.Key.Length];
        return Convert.TryFromBase64String(options.Key, bytes, out var written) && written >= MinimumKeyBytes;
    }
}

/// <summary>What a valid ticket says: the role its holder has in the room.</summary>
/// <param name="Role">Lower-case letters, digits and dashes, up to 32, such as <c>host</c>.</param>
internal sealed record RoomTicket(string Role);

/// <summary>
/// Signed join tickets: how a member gets a role the server gave them (a quiz's host, a board's
/// owner, a match's referee) instead of one they claim. Server code that decided the role (a lobby
/// endpoint, a matchmaker, the API that started the game) issues a ticket for one room, one role and
/// a short time, optionally for one user; the client sends it in <c>join</c> and the game sees the
/// role on <see cref="RoomMember.Role"/>. A ticket is an HMAC-SHA256 over its contents with
/// <c>RoomTickets:Key</c>, so nobody without the key can make or change one. It is a bearer
/// credential until it expires: keep the lifetime short and, where members sign in, bind it to the user.
/// </summary>
internal sealed partial class RoomTickets(IOptions<RoomTicketOptions> options, TimeProvider time)
{
    /// <summary>The longest ticket this server reads, so junk is refused before any work.</summary>
    public const int MaxLength = 1024;

    /// <summary>Whether a key is set, so tickets can be issued and read.</summary>
    public bool Enabled => options.Value.Key.Length > 0;

    /// <summary>A role name: lower-case letters, digits and dashes, up to 32.</summary>
    public static bool IsValidRole(string role) => ValidRole().IsMatch(role);

    /// <summary>
    /// A ticket for <paramref name="role"/> in <paramref name="room"/>, good for <paramref name="lifetime"/>.
    /// With <paramref name="userId"/>, only a session signed in as that user may use it.
    /// </summary>
    public string Issue(string room, string role, TimeSpan lifetime, string? userId = null)
    {
        if (!RoomRegistry.IsValidName(room))
        {
            throw new ArgumentException("Not a valid room name.", nameof(room));
        }

        if (!IsValidRole(role))
        {
            throw new ArgumentException("A role is 1 to 32 lower-case letters, digits and dashes.", nameof(role));
        }

        if (lifetime <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime), "A ticket lives for some time.");
        }

        var body = new Body(room, role, userId, (time.GetUtcNow() + lifetime).ToUnixTimeSeconds());
        var payload = Base64Url(JsonSerializer.SerializeToUtf8Bytes(body, JsonSerializerOptions.Web));
        return $"{payload}.{Base64Url(Sign(payload))}";
    }

    /// <summary>
    /// The ticket's role when it is signed with this server's key, for <paramref name="room"/>, not
    /// expired, and for <paramref name="userId"/> if it names a user; otherwise null.
    /// </summary>
    public RoomTicket? Read(string ticket, string room, string? userId)
    {
        if (!Enabled || ticket.Length is 0 or > MaxLength || ticket.Split('.') is not [var payload, var signature])
        {
            return null;
        }

        byte[] sent;
        byte[] json;
        try
        {
            sent = FromBase64Url(signature);
            json = FromBase64Url(payload);
        }
        catch (FormatException)
        {
            return null;
        }

        if (!CryptographicOperations.FixedTimeEquals(sent, Sign(payload)))
        {
            return null;
        }

        Body? body;
        try
        {
            body = JsonSerializer.Deserialize<Body>(json, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return null;
        }

        if (body is null
            || !string.Equals(body.Room, room, StringComparison.Ordinal)
            || body.Role is null || !IsValidRole(body.Role)
            || body.ExpiresAt <= time.GetUtcNow().ToUnixTimeSeconds()
            || (body.UserId is not null && !string.Equals(body.UserId, userId, StringComparison.Ordinal)))
        {
            return null;
        }

        return new RoomTicket(body.Role);
    }

    private byte[] Sign(string payload) =>
        HMACSHA256.HashData(Convert.FromBase64String(options.Value.Key), Encoding.ASCII.GetBytes(payload));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string text)
    {
        var base64 = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '='));
    }

    [GeneratedRegex("^[a-z](?:[a-z0-9-]{0,30}[a-z0-9])?$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidRole();

    private sealed record Body(string Room, string? Role, string? UserId, long ExpiresAt);
}
