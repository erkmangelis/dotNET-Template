#if (UseTenancy)
using System.Reflection;
#endif
#if (UseIdentity)
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
#endif
using Microsoft.EntityFrameworkCore;
#if (UseSqlite)
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
#endif
#if (UseMessaging)
using Wolverine.EntityFrameworkCore;
#endif

namespace MyProject.Api.Data;

#if (UseNotes)
#if (UseIdentity && UseTenancy)
internal sealed class AppDbContext(DbContextOptions<AppDbContext> options, ITenantContext tenant)
    : IdentityDbContext<AppUser>(options), IDataProtectionKeyContext, INotesDbContext, ITenantDbContext
#elif (UseIdentity)
internal sealed class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<AppUser>(options), IDataProtectionKeyContext, INotesDbContext
#elif (UseTenancy)
internal sealed class AppDbContext(DbContextOptions<AppDbContext> options, ITenantContext tenant) : DbContext(options), INotesDbContext, ITenantDbContext
#else
internal sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options), INotesDbContext
#endif
#else
#if (UseIdentity && UseTenancy)
internal sealed class AppDbContext(DbContextOptions<AppDbContext> options, ITenantContext tenant)
    : IdentityDbContext<AppUser>(options), IDataProtectionKeyContext, ITenantDbContext
#elif (UseIdentity)
internal sealed class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<AppUser>(options), IDataProtectionKeyContext
#elif (UseTenancy)
internal sealed class AppDbContext(DbContextOptions<AppDbContext> options, ITenantContext tenant) : DbContext(options), ITenantDbContext
#else
internal sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
#endif
#endif
{
#if (UseTenancy)
    private static readonly MethodInfo _applyTenantFilter =
        typeof(AppDbContext).GetMethod(nameof(ApplyTenantFilter), BindingFlags.NonPublic | BindingFlags.Instance)!;

#endif
#if (UseNotes)
    public DbSet<Note> Notes => Set<Note>();

#endif
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
#if (UseStorage)

    public DbSet<StoredFile> Files => Set<StoredFile>();
#endif
#if (UseAuth)

    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();

    public DbSet<UserProfile> UserProfiles => Set<UserProfile>();
#endif
#if (UseTenancy)

    public DbSet<Organization> Organizations => Set<Organization>();

    public DbSet<OrganizationSettings> OrganizationSettings => Set<OrganizationSettings>();

    public DbSet<Membership> Memberships => Set<Membership>();

    public DbSet<Invitation> Invitations => Set<Invitation>();

    public DbSet<AccountDeletion> AccountDeletions => Set<AccountDeletion>();

    public DbSet<ApprovalRequest> ApprovalRequests => Set<ApprovalRequest>();
#if (UseImpersonation)

    public DbSet<ImpersonationSession> ImpersonationSessions => Set<ImpersonationSession>();
#endif

    /// <summary>
    /// The organization this context reads and writes for, or null when none was named. The tenant
    /// query filter compares rows with it, and EF Core reads it again for every query.
    /// </summary>
    public Guid? OrganizationId => tenant.OrganizationId;
#if (UseTenantDatabases)

    /// <summary>Who this context works for, which decides its database (see <see cref="TenantConnectionInterceptor"/>).</summary>
    internal ITenantContext Tenant => tenant;
#endif
#endif

#if (UseIdentity)
    /// <summary>Keys that sign bearer tokens, kept in the database so tokens survive restarts.</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    public DbSet<UserSession> UserSessions => Set<UserSession>();

#endif
#if (UseSqlite)
    /// <summary>
    /// SQLite cannot compare or sort <see cref="DateTimeOffset"/> values, so they are stored as UTC ticks.
    /// Every time the app writes is UTC already.
    /// </summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcTicksConverter>();
    }

#endif
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
#if (UseLayered || UseModular)
        // The notes table's configuration lives with the notes store, in its own project.
        modelBuilder.ApplyConfiguration(new NoteConfiguration());
#endif
#if (UseTenancy)

        // Every tenant-owned entity gets the filter here, so a new one cannot be left without it.
        foreach (var entity in modelBuilder.Model.GetEntityTypes().Where(entity => typeof(ITenantOwned).IsAssignableFrom(entity.ClrType)).ToList())
        {
            _applyTenantFilter.MakeGenericMethod(entity.ClrType).Invoke(this, [modelBuilder]);
        }
#endif
#if (UseMessaging)

        // Wolverine's outbox table, so an event saves in the same SaveChanges as the change it describes.
        // Wolverine creates and updates its own tables, so they stay out of the migrations.
#if (UseSqlite)
        modelBuilder.MapWolverineEnvelopeStorage();
#else
        modelBuilder.MapWolverineEnvelopeStorage(MessagingOptions.Schema);
#endif
        foreach (var entity in modelBuilder.Model.GetEntityTypes().Where(entity => entity.ClrType.Namespace?.StartsWith("Wolverine", StringComparison.Ordinal) == true))
        {
            entity.SetIsTableExcludedFromMigrations(true);
        }
#endif
    }

#if (UseNotes)
    bool INotesDbContext.IsUniqueViolation(DbUpdateException exception) => DatabaseErrors.IsUniqueViolation(exception);
#endif
#if (UseTenancy)

    /// <summary>Hides rows of every organization but <see cref="OrganizationId"/>. With no organization named, it hides them all.</summary>
    private void ApplyTenantFilter<TEntity>(ModelBuilder modelBuilder)
        where TEntity : class, ITenantOwned =>
        modelBuilder.Entity<TEntity>().HasQueryFilter(TenantFilter.Name, entity => entity.OrganizationId == OrganizationId);
#endif
}
#if (UseSqlite)

/// <summary>Stores a <see cref="DateTimeOffset"/> as UTC ticks, which SQLite can compare and sort.</summary>
internal sealed class UtcTicksConverter() : ValueConverter<DateTimeOffset, long>(
    value => value.UtcTicks,
    ticks => new DateTimeOffset(ticks, TimeSpan.Zero));
#endif
