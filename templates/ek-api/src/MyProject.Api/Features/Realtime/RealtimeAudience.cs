#if (UseAuth)
using System.Security.Claims;
#endif

namespace MyProject.Api.Features.Realtime;

/// <summary>
/// Who hears a real-time message. Pick the narrowest that fits: one user's connections, or
#if (UseTenancy && UseAuth)
/// the members of one organization, or the people who hold a permission (also inside one
/// organization), or everyone connected.
#elif (UseAuth)
/// the people who hold a permission, or everyone connected.
#else
/// everyone connected.
#endif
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
#if (UseTenancy)

    /// <summary>The organization whose members hear it; null for any.</summary>
    public Guid? OrganizationId { get; private init; }
#endif
#if (UseAuth)

    /// <summary>The permission a listener must hold (<see cref="Permissions"/>); null for any.</summary>
    public string? Permission { get; private init; }
#endif

    /// <summary>Every connected client.</summary>
    public static RealtimeAudience Everyone { get; } = new();

    /// <summary>Every connection of one user.</summary>
    public static RealtimeAudience User(string userId) => new() { UserId = userId };
#if (UseAuth)

    /// <summary>Everyone connected who holds <paramref name="permission"/>, from <see cref="Permissions"/>.</summary>
    public static RealtimeAudience WithPermission(string permission) => new() { Permission = permission };
#endif
#if (UseTenancy)

    /// <summary>
    /// The members of one organization connected to it (they name it when they connect), or only
    /// those of them who hold <paramref name="permission"/>.
    /// </summary>
    public static RealtimeAudience Organization(Guid organizationId, string? permission = null) =>
        new() { OrganizationId = organizationId, Permission = permission };
#endif

#if (UseAuth)
    /// <summary>The SignalR group for a group audience; null for one user or for everyone.</summary>
    public string? Group =>
#if (UseTenancy)
        OrganizationId is { } organization ? RealtimeGroups.Organization(organization, Permission)
        : Permission is { } permission ? RealtimeGroups.Permission(permission)
        : null;
#else
        Permission is { } permission ? RealtimeGroups.Permission(permission) : null;
#endif
#else
    /// <summary>Without sign-in there are no groups: a message goes to everyone.</summary>
#pragma warning disable CA1822 // An instance member, so callers read it the same way with sign-in.
    public string? Group => null;
#pragma warning restore CA1822
#endif

    /// <summary>Whether a listener on an event stream or WebSocket hears it.</summary>
    public bool Includes(RealtimeListener listener)
    {
        if (UserId is not null)
        {
            return listener.UserId == UserId;
        }
#if (UseTenancy)

        if (OrganizationId is { } organization && listener.OrganizationId != organization)
        {
            return false;
        }
#endif
#if (UseAuth)

        return Permission is null || listener.Permissions.Contains(Permission);
#else

        return true;
#endif
    }
}

/// <summary>
/// Who one connection is: the user, the organization they connected to and the permissions they held
/// when it opened.
/// </summary>
#if (UseTenancy)
internal sealed record RealtimeListener(string? UserId, Guid? OrganizationId, IReadOnlySet<string> Permissions)
{
    public static RealtimeListener Anonymous { get; } = new(null, null, new HashSet<string>(StringComparer.Ordinal));
#else
internal sealed record RealtimeListener(string? UserId, IReadOnlySet<string> Permissions)
{
    public static RealtimeListener Anonymous { get; } = new(null, new HashSet<string>(StringComparer.Ordinal));
#endif

    /// <summary>The SignalR groups this listener joins, one for each group audience it belongs to.</summary>
    public IEnumerable<string> Groups()
    {
        foreach (var permission in Permissions)
        {
            yield return RealtimeGroups.Permission(permission);
        }
#if (UseTenancy)

        if (OrganizationId is { } organization)
        {
            yield return RealtimeGroups.Organization(organization, permission: null);
            foreach (var permission in Permissions)
            {
                yield return RealtimeGroups.Organization(organization, permission);
            }
        }
#endif
    }
}

internal static class RealtimeGroups
{
    public static string Permission(string permission) => $"permission:{permission}";
#if (UseTenancy)

    public static string Organization(Guid organizationId, string? permission) =>
        permission is null ? $"organization:{organizationId:N}" : $"organization:{organizationId:N}:permission:{permission}";
#endif
}
#if (UseAuth)

/// <summary>Works out a connection's <see cref="RealtimeListener"/> as it opens.</summary>
internal static class RealtimeListeners
{
#if (UseTenancy)
    /// <summary>
    /// The query parameter a connection names its organization in. Browsers cannot set headers on a
    /// WebSocket or EventSource, so it is not <c>X-Organization-Id</c>. Without it, the connection
    /// is in the caller's personal organization, as a request without the header is.
    /// </summary>
    public const string OrganizationParameter = "organization";

#endif
    /// <summary>The listener, or the problem that refuses the connection (an organization the caller is not a member of).</summary>
#if (UseTenancy)
    public static async Task<(RealtimeListener? Listener, RealtimeRefusal? Refusal)> ForAsync(HttpContext http, ClaimsPrincipal user, CancellationToken cancellationToken)
#else
    public static Task<(RealtimeListener? Listener, RealtimeRefusal? Refusal)> ForAsync(HttpContext http, ClaimsPrincipal user, CancellationToken cancellationToken)
#endif
    {
        var userId = user.GetUserId();
        var permissions = user.FindAll(Permissions.ClaimType).Select(claim => claim.Value).ToHashSet(StringComparer.Ordinal);
#if (UseTenancy)
        var organizations = http.RequestServices.GetRequiredService<OrganizationDirectory>();
        Membership? membership;
        if (http.Request.Query.TryGetValue(OrganizationParameter, out var named))
        {
            if (named.Count != 1 || !Guid.TryParse(named[0], out var organizationId))
            {
                return (null, new RealtimeRefusal(StatusCodes.Status400BadRequest, "Invalid organization", $"{OrganizationParameter} must be one organization id."));
            }

            membership = await organizations.FindMembershipAsync(organizationId, userId, cancellationToken);
            if (membership is null)
            {
                return (null, new RealtimeRefusal(StatusCodes.Status403Forbidden, "Not a member", "You are not a member of this organization."));
            }
        }
        else
        {
            membership = await organizations.PersonalMembershipAsync(userId, cancellationToken);
        }

        return (new RealtimeListener(userId, membership.OrganizationId, permissions), null);
#else
        // Without organizations there is nothing to look up; the parameters match the other build.
        _ = http;
        _ = cancellationToken;
        return Task.FromResult<(RealtimeListener?, RealtimeRefusal?)>((new RealtimeListener(userId, permissions), null));
#endif
    }
}

/// <summary>Why a connection was refused, as a problem's status, title and detail.</summary>
internal sealed record RealtimeRefusal(int Status, string Title, string Detail);
#endif
