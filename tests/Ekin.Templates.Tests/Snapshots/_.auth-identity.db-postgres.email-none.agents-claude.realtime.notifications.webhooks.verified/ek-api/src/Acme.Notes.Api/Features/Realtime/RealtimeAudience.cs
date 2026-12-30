using System.Security.Claims;

namespace Acme.Notes.Api.Features.Realtime;

/// <summary>
/// Who hears a real-time message. Pick the narrowest that fits: one user's connections, or
/// the people who hold a permission, or everyone connected.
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

    /// <summary>The permission a listener must hold (<see cref="Permissions"/>); null for any.</summary>
    public string? Permission { get; private init; }

    /// <summary>Every connected client.</summary>
    public static RealtimeAudience Everyone { get; } = new();

    /// <summary>Every connection of one user.</summary>
    public static RealtimeAudience User(string userId) => new() { UserId = userId };

    /// <summary>Everyone connected who holds <paramref name="permission"/>, from <see cref="Permissions"/>.</summary>
    public static RealtimeAudience WithPermission(string permission) => new() { Permission = permission };

    /// <summary>The SignalR group for a group audience; null for one user or for everyone.</summary>
    public string? Group =>
        Permission is { } permission ? RealtimeGroups.Permission(permission) : null;

    /// <summary>Whether a listener on an event stream or WebSocket hears it.</summary>
    public bool Includes(RealtimeListener listener)
    {
        if (UserId is not null)
        {
            return listener.UserId == UserId;
        }

        return Permission is null || listener.Permissions.Contains(Permission);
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

/// <summary>Works out a connection's <see cref="RealtimeListener"/> as it opens.</summary>
internal static class RealtimeListeners
{
    /// <summary>The listener, or the problem that refuses the connection (an organization the caller is not a member of).</summary>
    public static Task<(RealtimeListener? Listener, RealtimeRefusal? Refusal)> ForAsync(HttpContext http, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var userId = user.GetUserId();
        var permissions = user.FindAll(Permissions.ClaimType).Select(claim => claim.Value).ToHashSet(StringComparer.Ordinal);
        // Without organizations there is nothing to look up; the parameters match the other build.
        _ = http;
        _ = cancellationToken;
        return Task.FromResult<(RealtimeListener?, RealtimeRefusal?)>((new RealtimeListener(userId, null, permissions), null));
    }
}

/// <summary>Why a connection was refused, as a problem's status, title and detail.</summary>
internal sealed record RealtimeRefusal(int Status, string Title, string Detail);
