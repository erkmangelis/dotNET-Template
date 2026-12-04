using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MyProject.Api.Data;

internal sealed class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> builder)
    {
        builder.HasKey(entry => entry.Id);
        builder.Property(entry => entry.Id).ValueGeneratedNever();
        builder.Property(entry => entry.EntityType).HasMaxLength(AuditEntry.EntityTypeMaxLength);
        builder.Property(entry => entry.EntityId).HasMaxLength(AuditEntry.EntityIdMaxLength);
        builder.Property(entry => entry.Action).HasConversion<string>().HasMaxLength(20);
#if (UseAuth)
        builder.Property(entry => entry.ActorId).HasMaxLength(450);
        builder.HasIndex(entry => new { entry.ActorId, entry.OccurredAt });
#endif
#if (UseImpersonation)
        builder.Property(entry => entry.ImpersonatorId).HasMaxLength(450);
#endif
#if (UseTenancy)
        // An organization's history, newest first, for its owners and for platform admins.
        builder.HasIndex(entry => new { entry.OrganizationId, entry.OccurredAt });
#endif
        builder.Property(entry => entry.TraceId).HasMaxLength(32);
        builder.HasIndex(entry => new { entry.EntityType, entry.EntityId, entry.OccurredAt });
    }
}
