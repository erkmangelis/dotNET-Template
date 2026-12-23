using System.Reflection;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Acme.Notes.Api.Data;

internal sealed class AppDbContext(DbContextOptions<AppDbContext> options, ITenantContext tenant)
    : IdentityDbContext<AppUser>(options), IDataProtectionKeyContext, INotesDbContext, ITenantDbContext
{
    private static readonly MethodInfo _applyTenantFilter =
        typeof(AppDbContext).GetMethod(nameof(ApplyTenantFilter), BindingFlags.NonPublic | BindingFlags.Instance)!;

    public DbSet<Note> Notes => Set<Note>();

    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();

    public DbSet<StoredFile> Files => Set<StoredFile>();

    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();

    public DbSet<UserProfile> UserProfiles => Set<UserProfile>();

    public DbSet<Organization> Organizations => Set<Organization>();

    public DbSet<OrganizationSettings> OrganizationSettings => Set<OrganizationSettings>();

    public DbSet<Membership> Memberships => Set<Membership>();

    public DbSet<Invitation> Invitations => Set<Invitation>();

    public DbSet<AccountDeletion> AccountDeletions => Set<AccountDeletion>();

    public DbSet<ApprovalRequest> ApprovalRequests => Set<ApprovalRequest>();

    public DbSet<ImpersonationSession> ImpersonationSessions => Set<ImpersonationSession>();

    /// <summary>
    /// The organization this context reads and writes for, or null when none was named. The tenant
    /// query filter compares rows with it, and EF Core reads it again for every query.
    /// </summary>
    public Guid? OrganizationId => tenant.OrganizationId;

    /// <summary>Who this context works for, which decides its database (see <see cref="TenantConnectionInterceptor"/>).</summary>
    internal ITenantContext Tenant => tenant;

    /// <summary>Keys that sign bearer tokens, kept in the database so tokens survive restarts.</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    public DbSet<UserSession> UserSessions => Set<UserSession>();

    /// <summary>
    /// SQLite cannot compare or sort <see cref="DateTimeOffset"/> values, so they are stored as UTC ticks.
    /// Every time the app writes is UTC already.
    /// </summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcTicksConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
        // The notes table's configuration lives with the notes store, in its own project.
        modelBuilder.ApplyConfiguration(new NoteConfiguration());

        // Every tenant-owned entity gets the filter here, so a new one cannot be left without it.
        foreach (var entity in modelBuilder.Model.GetEntityTypes().Where(entity => typeof(ITenantOwned).IsAssignableFrom(entity.ClrType)).ToList())
        {
            _applyTenantFilter.MakeGenericMethod(entity.ClrType).Invoke(this, [modelBuilder]);
        }
    }

    bool INotesDbContext.IsUniqueViolation(DbUpdateException exception) => DatabaseErrors.IsUniqueViolation(exception);

    /// <summary>Hides rows of every organization but <see cref="OrganizationId"/>. With no organization named, it hides them all.</summary>
    private void ApplyTenantFilter<TEntity>(ModelBuilder modelBuilder)
        where TEntity : class, ITenantOwned =>
        modelBuilder.Entity<TEntity>().HasQueryFilter(TenantFilter.Name, entity => entity.OrganizationId == OrganizationId);
}

/// <summary>Stores a <see cref="DateTimeOffset"/> as UTC ticks, which SQLite can compare and sort.</summary>
internal sealed class UtcTicksConverter() : ValueConverter<DateTimeOffset, long>(
    value => value.UtcTicks,
    ticks => new DateTimeOffset(ticks, TimeSpan.Zero));
