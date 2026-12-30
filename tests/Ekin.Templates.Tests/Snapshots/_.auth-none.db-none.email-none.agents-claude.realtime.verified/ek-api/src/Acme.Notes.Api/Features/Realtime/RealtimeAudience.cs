
namespace Acme.Notes.Api.Features.Realtime;

/// <summary>
/// Who hears a real-time message. Pick the narrowest that fits: one user's connections, or
/// everyone connected.
/// </summary>
/// <remarks>
/// A connection's organization and permissions are checked once, when it opens. Someone removed
/// from an organization, or who lost a role, keeps hearing until they reconnect, as with a token
/// that is still valid. Send what only some may know to a user, not to a group.
/// </remarks>
internal sealed record RealtimeAudience
{
    private RealtimeAudience()
    {
    }

    /// <summary>One user's connections; null for a group.</summary>
    public string? UserId { get; private init; }

    /// <summary>Every connected client.</summary>
    public static RealtimeAudience Everyone { get; } = new();

    /// <summary>Every connection of one user.</summary>
    public static RealtimeAudience User(string userId) => new() { UserId = userId };

    /// <summary>Without sign-in there are no groups: a message goes to everyone.</summary>
#pragma warning disable CA1822 // An instance member, so callers read it the same way with sign-in.
    public string? Group => null;
#pragma warning restore CA1822

    /// <summary>Whether a listener on an event stream or WebSocket hears it.</summary>
    public bool Includes(RealtimeListener listener)
    {
        if (UserId is not null)
        {
            return listener.UserId == UserId;
        }

        return true;
    }
}

/// <summary>
/// Who one connection is: the user, the organization they connected to and the permissions they held
/// when it opened.
/// </summary>
internal sealed record RealtimeListener(string? UserId, Guid? OrganizationId, IReadOnlySet<string> Permissions)
{
    public static RealtimeListener Anonymous { get; } = new(null, null, new HashSet<string>(StringComparer.Ordinal));

    /// <summary>The SignalR groups this listener joins, one for each group audience it belongs to.</summary>
    public IEnumerable<string> Groups()
    {
        foreach (var permission in Permissions)
        {
            yield return RealtimeGroups.Permission(permission);
        }

        if (OrganizationId is { } organization)
        {
            yield return RealtimeGroups.Organization(organization, permission: null);
            foreach (var permission in Permissions)
            {
                yield return RealtimeGroups.Organization(organization, permission);
            }
        }
    }
}

internal static class RealtimeGroups
{
    public static string Permission(string permission) => $"permission:{permission}";

    public static string Organization(Guid organizationId, string? permission) =>
        permission is null ? $"organization:{organizationId:N}" : $"organization:{organizationId:N}:permission:{permission}";
}
