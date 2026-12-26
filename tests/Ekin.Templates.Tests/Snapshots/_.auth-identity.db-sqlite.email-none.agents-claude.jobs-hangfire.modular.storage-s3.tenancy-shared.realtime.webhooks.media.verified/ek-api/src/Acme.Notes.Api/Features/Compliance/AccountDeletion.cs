using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Acme.Notes.Api.Features.Compliance;

/// <summary>
/// A user asked for their account to be deleted. Until <see cref="ScheduledFor"/> they can still sign
/// in and cancel it; after that <see cref="DataDeletion"/> erases the account and what it owns.
/// </summary>
internal sealed class AccountDeletion : IAudited
{
    /// <summary>The account. Not a foreign key: with OpenID Connect the account lives at the provider.</summary>
    public required string UserId { get; init; }

    public DateTimeOffset RequestedAt { get; init; }

    public DateTimeOffset ScheduledFor { get; init; }
}

internal sealed class AccountDeletionConfiguration : IEntityTypeConfiguration<AccountDeletion>
{
    public void Configure(EntityTypeBuilder<AccountDeletion> builder)
    {
        builder.HasKey(deletion => deletion.UserId);
        builder.Property(deletion => deletion.UserId).HasMaxLength(450);
        builder.HasIndex(deletion => deletion.ScheduledFor);
    }
}
