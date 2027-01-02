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

/// <summary>
/// One minute of one sensor's readings, summed up by <see cref="ReadingRollup"/>: what a chart of a
/// day or a week reads instead of every reading. Written only by the rollup, never by a request.
/// </summary>
#if (UseTenancy)
internal sealed class ReadingMinute : ITenantOwned
#else
internal sealed class ReadingMinute
#endif
{
#if (UseTenancy)
    public Guid OrganizationId { get; set; }

#endif
    public required string SensorId { get; init; }

    /// <summary>The start of the minute.</summary>
    public DateTimeOffset Bucket { get; init; }

    public double Average { get; init; }

    public double Minimum { get; init; }

    public double Maximum { get; init; }

    public long Count { get; init; }
}

/// <summary>One hour of one sensor's readings, made from its minutes by <see cref="ReadingRollup"/>: what a chart of months reads.</summary>
#if (UseTenancy)
internal sealed class ReadingHour : ITenantOwned
#else
internal sealed class ReadingHour
#endif
{
#if (UseTenancy)
    public Guid OrganizationId { get; set; }

#endif
    public required string SensorId { get; init; }

    /// <summary>The start of the hour.</summary>
    public DateTimeOffset Bucket { get; init; }

    public double Average { get; init; }

    public double Minimum { get; init; }

    public double Maximum { get; init; }

    public long Count { get; init; }
}

/// <summary>
/// How far each summary table is up to date: <c>minute</c> and <c>hour</c>, each the end of the last
/// slice made. Ingestion moves it back when older readings arrive, so the rollup makes those again.
/// </summary>
internal sealed class RollupProgress
{
    public required string Name { get; init; }

    public DateTimeOffset UpTo { get; set; }
}

/// <summary>Readings settings, bound from the <c>Readings</c> section.</summary>
internal sealed class ReadingsOptions
{
    public const string SectionName = "Readings";

    /// <summary>Raw readings older than this are dropped, a whole chunk at a time. 0 keeps them forever.</summary>
    [Range(0, 36_500)]
    public int RetentionDays { get; set; } = 90;

    /// <summary>Minute summaries older than this are dropped. 0 keeps them forever.</summary>
    [Range(0, 36_500)]
    public int MinuteRetentionDays { get; set; } = 365;

    /// <summary>Hour summaries older than this are dropped. 0 (the default) keeps them forever: a sensor makes 8,760 a year.</summary>
    [Range(0, 36_500)]
    public int HourRetentionDays { get; set; }

    /// <summary>How often the rollup brings the minute and hour tables up to date.</summary>
    [Range(5, 3600)]
    public int RollupIntervalSeconds { get; set; } = 60;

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

    public DbSet<ReadingMinute> Minutes => Set<ReadingMinute>();

    public DbSet<ReadingHour> Hours => Set<ReadingHour>();

    public DbSet<RollupProgress> RollupProgress => Set<RollupProgress>();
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
        modelBuilder.Entity<ReadingMinute>(minute =>
        {
            // Hypertables too (see the AddRollups migration), keyed like readings so the rollup can upsert.
            minute.ToTable("ReadingsPerMinute");
            minute.Property(item => item.SensorId).HasMaxLength(Reading.SensorIdMaxLength);
#if (UseTenancy)
            minute.HasKey(item => new { item.OrganizationId, item.SensorId, item.Bucket });
            minute.HasQueryFilter(TenantFilter.Name, item => item.OrganizationId == OrganizationId);
#else
            minute.HasKey(item => new { item.SensorId, item.Bucket });
#endif
        });
        modelBuilder.Entity<ReadingHour>(hour =>
        {
            hour.ToTable("ReadingsPerHour");
            hour.Property(item => item.SensorId).HasMaxLength(Reading.SensorIdMaxLength);
#if (UseTenancy)
            hour.HasKey(item => new { item.OrganizationId, item.SensorId, item.Bucket });
            hour.HasQueryFilter(TenantFilter.Name, item => item.OrganizationId == OrganizationId);
#else
            hour.HasKey(item => new { item.SensorId, item.Bucket });
#endif
        });
        modelBuilder.Entity<RollupProgress>(progress =>
        {
            progress.ToTable("RollupProgress");
            progress.HasKey(item => item.Name);
            progress.Property(item => item.Name).HasMaxLength(16);
        });
    }
}

internal sealed class ReadingsDbContextFactory()
#if (UseTenancy)
    : ModuleDbContextFactory<ReadingsDbContext>(ReadingsDbContext.HistoryTable, options => new ReadingsDbContext(options, new TenantContext()));
#else
    : ModuleDbContextFactory<ReadingsDbContext>(ReadingsDbContext.HistoryTable, options => new ReadingsDbContext(options));
#endif
