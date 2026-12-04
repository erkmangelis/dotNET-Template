namespace MyProject.Api.Features.Tenancy;

/// <summary>A tenant: a group of users who share data, such as a company or a team.</summary>
internal sealed class Organization : IRecordMetadata, IAudited
{
    public const int NameMaxLength = 200;
    public const int SuspendedReasonMaxLength = 500;

    public Guid Id { get; init; }

    public required string Name { get; set; }

    /// <summary>
    /// Set on the organization made for a user the first time they need one, so each user has exactly
    /// one: a unique index stops two requests from both making it.
    /// </summary>
    public string? PersonalOwnerId { get; init; }

    /// <summary>
    /// The database that holds this organization's data, or null for the app's main database.
#if (UseTenantDatabases)
    /// Organizations people create get one of their own (see <see cref="TenantDatabases"/>); personal
    /// ones stay in the main database. It never changes after the organization is made.
#else
    /// Always null with one shared database; a template with <c>--tenancy database</c> sets it.
#endif
    /// </summary>
    public string? DatabaseName { get; init; }

    /// <summary>
    /// When a platform admin suspended the organization, or null. Its members still see it, export
    /// its data and manage it, but its data endpoints answer 403 until an admin lifts the suspension.
    /// </summary>
    public DateTimeOffset? SuspendedAt { get; set; }

    /// <summary>Why it was suspended, for the members and the admins who read it.</summary>
    public string? SuspendedReason { get; set; }

    /// <summary>
    /// When the organization and all its data are erased, or null when no deletion is pending. Until
    /// then an owner can cancel it, and its data endpoints answer 409. See <see cref="DataDeletion"/>.
    /// </summary>
    public DateTimeOffset? DeletionScheduledFor { get; set; }

    /// <summary>Who asked for the pending deletion: an owner, or the admin whose request another admin approved.</summary>
    public string? DeletionRequestedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public string? CreatedBy { get; set; }

    public string? UpdatedBy { get; set; }
}

/// <summary>
/// What an organization's owners and admins choose for it. An organization without a row has the
/// defaults. Add a setting here, to <see cref="TenantSettings"/> and to the settings endpoints.
/// </summary>
internal sealed class OrganizationSettings : IAudited
{
    public const int LanguageMaxLength = 20;
    public const int TimeZoneMaxLength = 64;

    public Guid OrganizationId { get; init; }

    /// <summary>The language of responses to requests that send no <c>Accept-Language</c>. Null for the app's default.</summary>
    public string? Language { get; set; }

    /// <summary>An IANA time zone such as <c>Europe/Istanbul</c>, for dates the organization reads. Null for UTC.</summary>
    public string? TimeZone { get; set; }
#if (UseImpersonation)

    /// <summary>Whether platform support may work in this organization while signed in as one of its members.</summary>
    public bool AllowSupportAccess { get; set; } = true;
#endif
}

/// <summary>A user's place in an organization, and what they may do there.</summary>
internal sealed class Membership : IAudited
{
    public Guid OrganizationId { get; init; }

    public required string UserId { get; init; }

    /// <summary>One of <see cref="OrganizationRoles"/>.</summary>
    public required string Role { get; set; }

    public DateTimeOffset JoinedAt { get; init; }
}

/// <summary>
/// An offer to join an organization, sent to an email address. Only a hash of its token is stored,
/// and only the account with that email can accept it, once, before it expires.
/// </summary>
internal sealed class Invitation
{
    public const int EmailMaxLength = 256;

    public Guid Id { get; init; }

    public Guid OrganizationId { get; init; }

    public required string Email { get; init; }

    /// <summary>The email in upper case, to compare without caring about case.</summary>
    public required string NormalizedEmail { get; init; }

    /// <summary>The role the new member gets. One of <see cref="OrganizationRoles"/>.</summary>
    public required string Role { get; init; }

    public required byte[] TokenHash { get; init; }

    public required string InvitedBy { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset ExpiresAt { get; init; }

    public DateTimeOffset? AcceptedAt { get; set; }

    public string? AcceptedBy { get; set; }

    public bool IsPending(DateTimeOffset now) => AcceptedAt is null && ExpiresAt > now;
}

/// <summary>
/// Roles inside one organization. They are separate from the app-wide <see cref="Roles"/>: an
/// organization's owner is not an admin of the whole app.
/// </summary>
internal static class OrganizationRoles
{
    /// <summary>Everything an admin may do, and may make others owners. Every organization keeps at least one.</summary>
    public const string Owner = "owner";

    /// <summary>Renames the organization, invites people and manages members below owner.</summary>
    public const string Admin = "admin";

    /// <summary>Works with the organization's data.</summary>
    public const string Member = "member";

    public static readonly string[] All = [Owner, Admin, Member];

    public static bool IsValid(string? role) => role is not null && All.Contains(role, StringComparer.Ordinal);

    /// <summary>Whether <paramref name="role"/> may manage members and invitations.</summary>
    public static bool CanManage(string role) => role is Owner or Admin;
}
