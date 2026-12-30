using Microsoft.EntityFrameworkCore;

namespace MyProject.Api.Features.Tenancy;

/// <summary>Looks up who belongs where. Organizations and memberships are not tenant-owned rows: they are what decides the tenant.</summary>
internal sealed class OrganizationDirectory(AppDbContext db, TimeProvider time)
{
    public const string PersonalName = "Personal";

    /// <summary>
    /// An organization's members, first to join first, with what the app knows of each: the email
#if (UseIdentity)
    /// of their account
#else
    /// their invitation went to (the provider keeps accounts, so someone who made the organization has none)
#endif
    /// and the display name in their profile.
    /// </summary>
    public static async Task<MemberResponse[]> MembersAsync(AppDbContext db, Guid organizationId, CancellationToken cancellationToken)
    {
        var members = await db.Memberships.AsNoTracking()
            .Where(membership => membership.OrganizationId == organizationId)
            .OrderBy(membership => membership.JoinedAt).ThenBy(membership => membership.UserId)
            .ToListAsync(cancellationToken);
        var ids = members.Select(member => member.UserId).ToList();
#if (UseIdentity)
        var emails = await db.Users.AsNoTracking()
            .Where(user => ids.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, user => user.Email, StringComparer.Ordinal, cancellationToken);
#else
        var emails = (await db.Invitations.AsNoTracking()
                .Where(invitation => invitation.OrganizationId == organizationId && invitation.AcceptedBy != null && ids.Contains(invitation.AcceptedBy))
                .Select(invitation => new { invitation.AcceptedBy, invitation.Email, invitation.AcceptedAt })
                .ToListAsync(cancellationToken))
            .GroupBy(invitation => invitation.AcceptedBy!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => (string?)group.MaxBy(invitation => invitation.AcceptedAt)!.Email, StringComparer.Ordinal);
#endif
        var names = await db.UserProfiles.AsNoTracking()
            .Where(profile => ids.Contains(profile.UserId) && profile.DisplayName != null)
            .ToDictionaryAsync(profile => profile.UserId, profile => profile.DisplayName, StringComparer.Ordinal, cancellationToken);

        return [.. members.Select(member => new MemberResponse(
            member.UserId,
            member.Role,
            member.JoinedAt,
            emails.GetValueOrDefault(member.UserId),
            names.GetValueOrDefault(member.UserId)))];
    }

    public Task<Membership?> FindMembershipAsync(Guid organizationId, string userId, CancellationToken cancellationToken) =>
        db.Memberships.AsNoTracking()
            .FirstOrDefaultAsync(membership => membership.OrganizationId == organizationId && membership.UserId == userId, cancellationToken);

    /// <summary>
    /// The user's personal organization, made the first time they need one, so a new user can work
    /// without creating an organization first. Two requests that race both get the same one.
    /// </summary>
    public async Task<Membership> PersonalMembershipAsync(string userId, CancellationToken cancellationToken)
    {
        if (await FindPersonalAsync(userId, cancellationToken) is { } existing)
        {
            return existing;
        }

        var now = time.GetUtcNow();
        var organization = new Organization { Id = Guid.CreateVersion7(now), Name = PersonalName, PersonalOwnerId = userId };
        var membership = new Membership { OrganizationId = organization.Id, UserId = userId, Role = OrganizationRoles.Owner, JoinedAt = now };
        db.Organizations.Add(organization);
        db.Memberships.Add(membership);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return membership;
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            // Another request made it first: use theirs.
            db.ChangeTracker.Clear();
            return await FindPersonalAsync(userId, cancellationToken)
                ?? throw new InvalidOperationException("The personal organization was made and then removed.");
        }
    }

    /// <summary>The organization's settings, with defaults for those it never set.</summary>
    public async Task<TenantSettings> SettingsAsync(Guid organizationId, CancellationToken cancellationToken) =>
        TenantSettings.From(await db.OrganizationSettings.AsNoTracking()
            .FirstOrDefaultAsync(settings => settings.OrganizationId == organizationId, cancellationToken));

    /// <summary>
    /// What a request needs to know about an organization before it works in it: its settings, and
    /// whether it is suspended or about to be deleted. One read, on every request that names one.
    /// </summary>
    public async Task<TenantState> StateAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var row = await db.Organizations.AsNoTracking()
            .Where(organization => organization.Id == organizationId)
            .Select(organization => new
            {
                organization.SuspendedAt,
                organization.DeletionScheduledFor,
                Settings = db.OrganizationSettings.FirstOrDefault(settings => settings.OrganizationId == organization.Id),
            })
            .FirstOrDefaultAsync(cancellationToken);
        return new TenantState(TenantSettings.From(row?.Settings), row?.SuspendedAt is not null, row?.DeletionScheduledFor is not null);
    }

    private Task<Membership?> FindPersonalAsync(string userId, CancellationToken cancellationToken) =>
        db.Memberships.AsNoTracking()
            .Where(membership => membership.UserId == userId
                && db.Organizations.Any(organization => organization.Id == membership.OrganizationId && organization.PersonalOwnerId == userId))
            .FirstOrDefaultAsync(cancellationToken);
}

/// <summary>An organization as a request finds it.</summary>
/// <param name="Settings">Its settings, with defaults for those it never set.</param>
/// <param name="Suspended">A platform admin suspended it: its data is out of reach until the suspension is lifted.</param>
/// <param name="DeletionPending">Its deletion is scheduled: its data is out of reach unless an owner cancels it.</param>
internal sealed record TenantState(TenantSettings Settings, bool Suspended, bool DeletionPending);
