using Microsoft.EntityFrameworkCore;

namespace Acme.Notes.Api.Features.Tenancy;

/// <summary>Looks up who belongs where. Organizations and memberships are not tenant-owned rows: they are what decides the tenant.</summary>
internal sealed class OrganizationDirectory(AppDbContext db, TimeProvider time)
{
    public const string PersonalName = "Personal";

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

    private Task<Membership?> FindPersonalAsync(string userId, CancellationToken cancellationToken) =>
        db.Memberships.AsNoTracking()
            .Where(membership => membership.UserId == userId
                && db.Organizations.Any(organization => organization.Id == membership.OrganizationId && organization.PersonalOwnerId == userId))
            .FirstOrDefaultAsync(cancellationToken);
}
