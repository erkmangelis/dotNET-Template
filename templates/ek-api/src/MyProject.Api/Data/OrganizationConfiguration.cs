using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MyProject.Api.Data;

internal sealed class OrganizationConfiguration : IEntityTypeConfiguration<Organization>
{
    public void Configure(EntityTypeBuilder<Organization> builder)
    {
        builder.HasKey(organization => organization.Id);
        builder.Property(organization => organization.Id).ValueGeneratedNever();
        builder.Property(organization => organization.Name).HasMaxLength(Organization.NameMaxLength);
        builder.Property(organization => organization.PersonalOwnerId).HasMaxLength(450);
        builder.Property(organization => organization.DatabaseName).HasMaxLength(128);
        builder.Property(organization => organization.SuspendedReason).HasMaxLength(Organization.SuspendedReasonMaxLength);
        builder.Property(organization => organization.DeletionRequestedBy).HasMaxLength(450);
        // The cleanup loop looks for deletions that are due.
        builder.HasIndex(organization => organization.DeletionScheduledFor);
        builder.Property(organization => organization.CreatedBy).HasMaxLength(450);
        builder.Property(organization => organization.UpdatedBy).HasMaxLength(450);
        // One personal organization per user, even when two first requests race.
        builder.HasIndex(organization => organization.PersonalOwnerId).IsUnique();
    }
}

internal sealed class OrganizationSettingsConfiguration : IEntityTypeConfiguration<OrganizationSettings>
{
    public void Configure(EntityTypeBuilder<OrganizationSettings> builder)
    {
        builder.HasKey(settings => settings.OrganizationId);
        builder.Property(settings => settings.OrganizationId).ValueGeneratedNever();
        builder.Property(settings => settings.Language).HasMaxLength(OrganizationSettings.LanguageMaxLength);
        builder.Property(settings => settings.TimeZone).HasMaxLength(OrganizationSettings.TimeZoneMaxLength);
        builder.HasOne<Organization>().WithOne().HasForeignKey<OrganizationSettings>(settings => settings.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class MembershipConfiguration : IEntityTypeConfiguration<Membership>
{
    public void Configure(EntityTypeBuilder<Membership> builder)
    {
        builder.HasKey(membership => new { membership.OrganizationId, membership.UserId });
        builder.Property(membership => membership.UserId).HasMaxLength(450);
        builder.Property(membership => membership.Role).HasMaxLength(20);
        // "Which organizations is this user in?" runs on every request that names one.
        builder.HasIndex(membership => membership.UserId);
        builder.HasOne<Organization>().WithMany().HasForeignKey(membership => membership.OrganizationId).OnDelete(DeleteBehavior.Cascade);
#if (UseIdentity)

        // Deleting the account removes its memberships.
        builder.HasOne<AppUser>().WithMany().HasForeignKey(membership => membership.UserId).OnDelete(DeleteBehavior.Cascade);
#endif
    }
}

internal sealed class InvitationConfiguration : IEntityTypeConfiguration<Invitation>
{
    public void Configure(EntityTypeBuilder<Invitation> builder)
    {
        builder.HasKey(invitation => invitation.Id);
        builder.Property(invitation => invitation.Id).ValueGeneratedNever();
        builder.Property(invitation => invitation.Email).HasMaxLength(Invitation.EmailMaxLength);
        builder.Property(invitation => invitation.NormalizedEmail).HasMaxLength(Invitation.EmailMaxLength);
        builder.Property(invitation => invitation.Role).HasMaxLength(20);
        builder.Property(invitation => invitation.TokenHash).HasMaxLength(32);
        builder.Property(invitation => invitation.InvitedBy).HasMaxLength(450);
        builder.Property(invitation => invitation.AcceptedBy).HasMaxLength(450);
        builder.HasIndex(invitation => invitation.TokenHash).IsUnique();
        builder.HasIndex(invitation => invitation.OrganizationId);
        builder.HasOne<Organization>().WithMany().HasForeignKey(invitation => invitation.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}
