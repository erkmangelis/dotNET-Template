using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace MyProject.Api.Features.Readings;

/// <summary>
/// The time-series example: one measurement from one sensor at one moment, such as a temperature,
/// a speed or a battery level. Rows only ever arrive and, once old, leave in bulk: they are never
/// updated, so they carry no audit columns, version or soft delete.
/// </summary>
#if (UseTenancy)
internal sealed class Reading : ITenantOwned
#else
internal sealed class Reading
#endif
{
    public const int SensorIdMaxLength = 100;
#if (UseTenancy)

    public Guid OrganizationId { get; set; }
#endif

    /// <summary>The device or sensor's own id, as it reports it.</summary>
    public required string SensorId { get; init; }

    /// <summary>When it was measured: the hypertable's time column, which TimescaleDB splits into chunks.</summary>
    public DateTimeOffset Time { get; init; }

    public double Value { get; init; }
}

/// <summary>Readings settings, bound from the <c>Readings</c> section.</summary>
internal sealed class ReadingsOptions
{
    public const string SectionName = "Readings";

    /// <summary>Readings older than this are dropped, a whole chunk at a time. 0 keeps them forever.</summary>
    [Range(0, 36_500)]
    public int RetentionDays { get; set; } = 90;

    [Range(1, 1440)]
    public int RetentionIntervalMinutes { get; set; } = 60;
}

/// <summary>
/// The readings table, a TimescaleDB hypertable. A context of its own, with its own migrations (see
/// <see cref="ModuleDatabase"/>); its first migration turns the table into a hypertable.
/// </summary>
#if (UseTenancy)
internal sealed class ReadingsDbContext(DbContextOptions<ReadingsDbContext> options, ITenantContext tenant) : DbContext(options), ITenantDbContext
#else
internal sealed class ReadingsDbContext(DbContextOptions<ReadingsDbContext> options) : DbContext(options)
#endif
{
    public const string HistoryTable = "__EFMigrationsHistory_Readings";

    /// <summary>How much time one chunk of the hypertable holds. Retention drops whole chunks.</summary>
    public static readonly TimeSpan ChunkInterval = TimeSpan.FromDays(1);

    public DbSet<Reading> Readings => Set<Reading>();
#if (UseTenancy)

    public Guid? OrganizationId => tenant.OrganizationId;
#endif

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Migrations run CREATE EXTENSION timescaledb; the database image must ship it preloaded.
        modelBuilder.HasPostgresExtension("timescaledb");
        modelBuilder.Entity<Reading>(reading =>
        {
            reading.ToTable("Readings");
            reading.Property(item => item.SensorId).HasMaxLength(Reading.SensorIdMaxLength);
#if (UseTenancy)
            // A hypertable's unique keys must include its time column. The key also makes a repeated
            // reading (same sensor, same moment) a duplicate that ingestion skips.
            reading.HasKey(item => new { item.OrganizationId, item.SensorId, item.Time });

            // Like every tenant-owned table (see AppDbContext): no organization named, no rows.
            reading.HasQueryFilter(TenantFilter.Name, item => item.OrganizationId == OrganizationId);
#else
            // A hypertable's unique keys must include its time column. The key also makes a repeated
            // reading (same sensor, same moment) a duplicate that ingestion skips.
            reading.HasKey(item => new { item.SensorId, item.Time });
#endif
        });
    }
}

internal sealed class ReadingsDbContextFactory()
#if (UseTenancy)
    : ModuleDbContextFactory<ReadingsDbContext>(ReadingsDbContext.HistoryTable, options => new ReadingsDbContext(options, new TenantContext()));
#else
    : ModuleDbContextFactory<ReadingsDbContext>(ReadingsDbContext.HistoryTable, options => new ReadingsDbContext(options));
#endif
