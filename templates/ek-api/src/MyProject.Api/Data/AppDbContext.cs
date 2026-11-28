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

#if (UseIdentity)
internal sealed class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<AppUser>(options), IDataProtectionKeyContext, INotesDbContext
#else
internal sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options), INotesDbContext
#endif
{
    public DbSet<Note> Notes => Set<Note>();

    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
#if (UseStorage)

    public DbSet<StoredFile> Files => Set<StoredFile>();
#endif
#if (UseAuth)

    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();

    public DbSet<UserProfile> UserProfiles => Set<UserProfile>();
#endif

#if (UseIdentity)
    /// <summary>Keys that sign bearer tokens, kept in the database so tokens survive restarts.</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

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

    bool INotesDbContext.IsUniqueViolation(DbUpdateException exception) => DatabaseErrors.IsUniqueViolation(exception);
}
#if (UseSqlite)

/// <summary>Stores a <see cref="DateTimeOffset"/> as UTC ticks, which SQLite can compare and sort.</summary>
internal sealed class UtcTicksConverter() : ValueConverter<DateTimeOffset, long>(
    value => value.UtcTicks,
    ticks => new DateTimeOffset(ticks, TimeSpan.Zero));
#endif
