namespace MyProject.Server.Presence;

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

internal static class PresenceEndpoint
{
    /// <summary>
    /// <c>GET /presence</c>: a lobby or a status page can show how many are online and which rooms
    /// are busy. Room names are visible to anyone who can reach the server; leave this out if they
    /// are private.
    /// </summary>
    public static IEndpointRouteBuilder MapPresence(this IEndpointRouteBuilder endpoints, string path)
    {
        endpoints.MapGet(path, async (IPresence presence, CancellationToken cancellationToken) =>
            Results.Ok(await presence.GetAsync(cancellationToken)));
        return endpoints;
    }
}
