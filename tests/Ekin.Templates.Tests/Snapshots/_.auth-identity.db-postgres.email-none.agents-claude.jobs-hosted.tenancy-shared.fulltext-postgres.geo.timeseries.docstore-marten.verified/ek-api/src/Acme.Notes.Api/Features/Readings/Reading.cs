using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace Acme.Notes.Api.Features.Readings;

/// <summary>
/// The time-series example: one measurement from one sensor at one moment, such as a temperature,
/// a speed or a battery level. Rows only ever arrive and, once old, leave in bulk: they are never
/// updated, so they carry no audit columns, version or soft delete.
/// </summary>
internal sealed class Reading : ITenantOwned
{
    public const int SensorIdMaxLength = 100;

    public Guid OrganizationId { get; set; }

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
internal sealed class ReadingsDbContext(DbContextOptions<ReadingsDbContext> options, ITenantContext tenant) : DbContext(options), ITenantDbContext
{
    public const string HistoryTable = "__EFMigrationsHistory_Readings";

    /// <summary>How much time one chunk of the hypertable holds. Retention drops whole chunks.</summary>
    public static readonly TimeSpan ChunkInterval = TimeSpan.FromDays(1);

    public DbSet<Reading> Readings => Set<Reading>();

    public Guid? OrganizationId => tenant.OrganizationId;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Migrations run CREATE EXTENSION timescaledb; the database image must ship it preloaded.
        modelBuilder.HasPostgresExtension("timescaledb");
        modelBuilder.Entity<Reading>(reading =>
        {
            reading.ToTable("Readings");
            reading.Property(item => item.SensorId).HasMaxLength(Reading.SensorIdMaxLength);
            // A hypertable's unique keys must include its time column. The key also makes a repeated
            // reading (same sensor, same moment) a duplicate that ingestion skips.
            reading.HasKey(item => new { item.OrganizationId, item.SensorId, item.Time });

            // Like every tenant-owned table (see AppDbContext): no organization named, no rows.
            reading.HasQueryFilter(TenantFilter.Name, item => item.OrganizationId == OrganizationId);
        });
    }
}

internal sealed class ReadingsDbContextFactory()
    : ModuleDbContextFactory<ReadingsDbContext>(ReadingsDbContext.HistoryTable, options => new ReadingsDbContext(options, new TenantContext()));
