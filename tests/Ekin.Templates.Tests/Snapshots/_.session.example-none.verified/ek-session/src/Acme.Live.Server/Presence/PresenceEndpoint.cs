using Microsoft.Extensions.Options;

namespace Acme.Live.Server.Presence;

/// <summary>Who is online: people connected, and how many are in each room that has anyone in it.</summary>
internal sealed record PresenceSnapshot(int Online, IReadOnlyDictionary<string, int> Rooms, int Servers);

/// <summary>Where presence comes from: this server's own sessions, or every server's through Redis.</summary>
internal interface IPresence
{
    Task<PresenceSnapshot> GetAsync(CancellationToken cancellationToken);
}

/// <summary>This server only. Right for one server; with several behind a load balancer, use --presence redis.</summary>
internal sealed class LocalPresence(SessionRegistry sessions, RoomRegistry rooms) : IPresence
{
    public PresenceSnapshot Now() => new(sessions.ConnectedCount, rooms.MemberCounts(), Servers: 1);

    public Task<PresenceSnapshot> GetAsync(CancellationToken cancellationToken) => Task.FromResult(Now());
}

/// <summary>What <c>/presence</c> answers. <c>rooms</c> is empty unless <c>Rooms:ListNames</c> is on.</summary>
internal sealed record PresenceResponse(int Online, int RoomCount, IReadOnlyDictionary<string, int> Rooms, int Servers)
{
    private static readonly IReadOnlyDictionary<string, int> _noNames = new Dictionary<string, int>(StringComparer.Ordinal);

    public static PresenceResponse From(PresenceSnapshot snapshot, bool listNames) =>
        new(snapshot.Online, snapshot.Rooms.Count, listNames ? snapshot.Rooms : _noNames, snapshot.Servers);
}

internal static class PresenceEndpoint
{
    /// <summary>
    /// <c>GET /presence</c>, open to anyone who can reach the server: a lobby or a status page can show
    /// how many are online and how many rooms are busy. Room names are listed only with
    /// <c>Rooms:ListNames</c>; leave it off wherever a name lets someone in.
    /// </summary>
    public static IEndpointRouteBuilder MapPresence(this IEndpointRouteBuilder endpoints, string path)
    {
        endpoints.MapGet(path, async (IPresence presence, IOptions<RoomOptions> rooms, CancellationToken cancellationToken) =>
            Results.Ok(PresenceResponse.From(await presence.GetAsync(cancellationToken), rooms.Value.ListNames)));
        return endpoints;
    }
}
