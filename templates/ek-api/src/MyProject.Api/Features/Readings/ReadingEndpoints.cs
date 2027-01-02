using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MyProject.Api.Features.Readings;

public sealed record ReadingInput
{
    [Required]
    [StringLength(Reading.SensorIdMaxLength, MinimumLength = 1)]
    public string SensorId { get; init; } = "";

    [Required]
    public DateTimeOffset? Time { get; init; }

    public double Value { get; init; }
}

/// <summary>A batch of readings, as a device or gateway sends them.</summary>
public sealed record IngestReadingsRequest
{
    public const int MaxReadings = 1_000;

    [Required]
    [MinLength(1)]
    [MaxLength(MaxReadings)]
    public IReadOnlyList<ReadingInput> Readings { get; init; } = [];
}

/// <param name="Received">Readings in the request.</param>
/// <param name="Stored">Readings that were new. The others were already stored (a repeated send).</param>
public sealed record IngestReadingsResponse(int Received, int Stored);

public sealed record ReadingResponse(string SensorId, DateTimeOffset Time, double Value);

/// <summary>A sensor's readings between two moments.</summary>
public sealed record ReadingRangeQuery : IValidatableObject
{
    [Required]
    public DateTimeOffset? From { get; init; }

    [Required]
    public DateTimeOffset? To { get; init; }

    /// <summary>Minutes per bucket, for the bucket endpoint. Nullable only so the query string may leave it out.</summary>
    [Range(1, 1440)]
    public int? BucketMinutes { get; init; }

    [Range(1, ReadingEndpoints.MaxRawReadings)]
    public int? Limit { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (From >= To)
        {
            yield return new ValidationResult("From must be before to.", [nameof(From), nameof(To)]);
        }
        else if (To - From > TimeSpan.FromDays(ReadingEndpoints.MaxRangeDays))
        {
            yield return new ValidationResult($"Ask for at most {ReadingEndpoints.MaxRangeDays} days at a time.", [nameof(From), nameof(To)]);
        }
    }
}

/// <summary>One bucket of a sensor's readings: a fixed slice of time and what was measured in it.</summary>
public sealed record ReadingBucket(DateTimeOffset Bucket, double Average, double Minimum, double Maximum, long Count);

internal static class ReadingEndpoints
{
    public const int MaxRangeDays = 31;
    public const int MaxRawReadings = 10_000;
    public const int MaxSensors = 1_000;

    public static WebApplicationBuilder AddReadings(this WebApplicationBuilder builder)
    {
        builder.Services.AddOptions<ReadingsOptions>()
            .BindConfiguration(ReadingsOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        ModuleDatabase.Add<ReadingsDbContext>(builder.Services, ReadingsDbContext.HistoryTable);
        builder.Services.AddHostedService<ReadingsRetentionLoop>();
        builder.Services.AddScoped<ReadingRollup>();
        builder.Services.AddHostedService<ReadingRollupLoop>();
#if (UseTenancy)
        builder.Services.AddScoped<IOrganizationData, ReadingData>();
#endif
        return builder;
    }

    public static IEndpointRouteBuilder MapReadingEndpoints(this IEndpointRouteBuilder routes)
    {
#if (UseTenancy)
        var readings = routes.MapGroup("/readings").WithTags("Readings").RequireOrganization().RequireAuthorization();
#elif (UseAuth)
        var readings = routes.MapGroup("/readings").WithTags("Readings").RequireAuthorization();
#else
        var readings = routes.MapGroup("/readings").WithTags("Readings");
#endif
        readings.MapPost("/", IngestAsync).WithName("IngestReadings").WithSummary("Store a batch of readings; ones already stored are skipped");
        readings.MapGet("/latest", LatestAsync).WithName("ListLatestReadings").WithSummary("The latest reading of every sensor");
        readings.MapGet("/{sensorId}", RangeAsync).WithName("ListReadings").WithSummary("A sensor's readings between two moments, oldest first");
        readings.MapGet("/{sensorId}/buckets", BucketsAsync).WithName("ListReadingBuckets").WithSummary("A sensor's average, minimum and maximum per time bucket, from the raw readings");
        readings.MapGet("/{sensorId}/series", SeriesAsync).WithName("GetReadingSeries").WithSummary("A chart of a sensor over any range up to ten years, read from the raw, minute or hour table");
        return routes;
    }

    /// <summary>
    /// One INSERT for the whole batch, with the values passed as arrays and unnested into rows. A
    /// reading already stored conflicts with the key and is skipped, so a device that sends a batch
    /// again (it never saw the answer) stores nothing twice. Hand-written SQL, because EF Core has no
    /// INSERT ... ON CONFLICT; it bypasses the interceptor, so the organization is set here.
    /// </summary>
    private static async Task<Ok<IngestReadingsResponse>> IngestAsync(
        IngestReadingsRequest request,
        ReadingsDbContext db,
        ReadingRollup rollup,
#if (UseTenancy)
        ITenantContext tenant,
#endif
        CancellationToken cancellationToken)
    {
        var sensors = request.Readings.Select(reading => reading.SensorId).ToArray();
        // PostgreSQL stores timestamptz in UTC; Npgsql only sends DateTimeOffset values with a zero offset.
        var times = request.Readings.Select(reading => reading.Time!.Value.ToUniversalTime()).ToArray();
        var values = request.Readings.Select(reading => reading.Value).ToArray();
#if (UseTenancy)
        var organizationId = tenant.OrganizationId!.Value;
        var stored = await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "Readings" ("OrganizationId", "SensorId", "Time", "Value")
            SELECT {organizationId}, sensor, time, value FROM unnest({sensors}, {times}, {values}) AS batch (sensor, time, value)
            ON CONFLICT DO NOTHING
            """,
            cancellationToken);
#else
        var stored = await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "Readings" ("SensorId", "Time", "Value")
            SELECT sensor, time, value FROM unnest({sensors}, {times}, {values}) AS batch (sensor, time, value)
            ON CONFLICT DO NOTHING
            """,
            cancellationToken);
#endif
        if (stored > 0)
        {
            // Readings older than what the summaries already cover (a device catching up after a
            // day offline) move the rollup back, so their minutes and hours are made again.
            await rollup.RewindAsync(times.Min(), cancellationToken);
        }

        return TypedResults.Ok(new IngestReadingsResponse(request.Readings.Count, stored));
    }

    private static async Task<Ok<List<ReadingResponse>>> RangeAsync(string sensorId, [AsParameters] ReadingRangeQuery query, ReadingsDbContext db, CancellationToken cancellationToken)
    {
        var (from, to) = (query.From!.Value.ToUniversalTime(), query.To!.Value.ToUniversalTime());
        // The time condition lets TimescaleDB skip every chunk outside the range.
        var readings = await db.Readings.AsNoTracking()
            .Where(reading => reading.SensorId == sensorId && reading.Time >= from && reading.Time < to)
            .OrderBy(reading => reading.Time)
            .Take(query.Limit ?? MaxRawReadings)
            .Select(reading => new ReadingResponse(reading.SensorId, reading.Time, reading.Value))
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(readings);
    }

    /// <summary>
    /// time_bucket groups readings into fixed slices (5 minutes, an hour) so a chart of a month needs
    /// a few hundred points, not millions. Hand-written SQL, because EF Core cannot express it.
    /// </summary>
    private static async Task<Results<Ok<List<ReadingBucket>>, ValidationProblem>> BucketsAsync(
        string sensorId,
        [AsParameters] ReadingRangeQuery query,
        ReadingsDbContext db,
#if (UseTenancy)
        ITenantContext tenant,
#endif
        CancellationToken cancellationToken)
    {
        var (from, to) = (query.From!.Value.ToUniversalTime(), query.To!.Value.ToUniversalTime());
        var minutes = query.BucketMinutes ?? 60;
        if ((to - from).TotalMinutes / minutes > MaxRawReadings)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(query.BucketMinutes)] = [$"That range and bucket size make more than {MaxRawReadings} buckets; choose larger buckets."],
            });
        }

#if (UseTenancy)
        // Raw SQL skips the query filter, so the organization is named here.
        var organizationId = tenant.OrganizationId!.Value;
        var buckets = await db.Database.SqlQuery<ReadingBucket>(
            $"""
            SELECT time_bucket(make_interval(mins => {minutes}), "Time") AS "Bucket",
                   avg("Value") AS "Average", min("Value") AS "Minimum", max("Value") AS "Maximum", count(*) AS "Count"
            FROM "Readings"
            WHERE "OrganizationId" = {organizationId} AND "SensorId" = {sensorId} AND "Time" >= {from} AND "Time" < {to}
            GROUP BY 1
            ORDER BY 1
            """).ToListAsync(cancellationToken);
#else
        var buckets = await db.Database.SqlQuery<ReadingBucket>(
            $"""
            SELECT time_bucket(make_interval(mins => {minutes}), "Time") AS "Bucket",
                   avg("Value") AS "Average", min("Value") AS "Minimum", max("Value") AS "Maximum", count(*) AS "Count"
            FROM "Readings"
            WHERE "SensorId" = {sensorId} AND "Time" >= {from} AND "Time" < {to}
            GROUP BY 1
            ORDER BY 1
            """).ToListAsync(cancellationToken);
#endif
        return TypedResults.Ok(buckets);
    }

    /// <summary>A chart: <see cref="SeriesPlan.For"/> picks the table and the step, <see cref="SeriesReader"/> reads it.</summary>
    private static async Task<Ok<SeriesResponse>> SeriesAsync(
        string sensorId,
        [AsParameters] SeriesQuery query,
        ReadingsDbContext db,
        IOptions<ReadingsOptions> options,
        TimeProvider time,
#if (UseTenancy)
        ITenantContext tenant,
#endif
        CancellationToken cancellationToken)
    {
        var (from, to) = (query.From!.Value.ToUniversalTime(), query.To!.Value.ToUniversalTime());
        var plan = SeriesPlan.For(from, to, time.GetUtcNow(), options.Value);
#if (UseTenancy)
        var points = await SeriesReader.ReadAsync(db, tenant.OrganizationId!.Value, sensorId, from, to, plan, cancellationToken);
#else
        var points = await SeriesReader.ReadAsync(db, sensorId, from, to, plan, cancellationToken);
#endif
        return TypedResults.Ok(new SeriesResponse(sensorId, from, to, plan.Source, (int)plan.Step.TotalSeconds, points));
    }

    /// <summary>DISTINCT ON keeps the first row of each sensor in the given order: its latest reading.</summary>
    private static async Task<Ok<List<ReadingResponse>>> LatestAsync(
        ReadingsDbContext db,
#if (UseTenancy)
        ITenantContext tenant,
#endif
        CancellationToken cancellationToken)
    {
#if (UseTenancy)
        var organizationId = tenant.OrganizationId!.Value;
        var latest = await db.Database.SqlQuery<ReadingResponse>(
            $"""
            SELECT DISTINCT ON ("SensorId") "SensorId", "Time", "Value"
            FROM "Readings"
            WHERE "OrganizationId" = {organizationId}
            ORDER BY "SensorId", "Time" DESC
            LIMIT {MaxSensors}
            """).ToListAsync(cancellationToken);
#else
        var latest = await db.Database.SqlQuery<ReadingResponse>(
            $"""
            SELECT DISTINCT ON ("SensorId") "SensorId", "Time", "Value"
            FROM "Readings"
            ORDER BY "SensorId", "Time" DESC
            LIMIT {MaxSensors}
            """).ToListAsync(cancellationToken);
#endif
        return TypedResults.Ok(latest);
    }
}

/// <summary>
/// Drops raw readings and both summaries once they are older than their retention with TimescaleDB's
/// drop_chunks: whole chunks go at once, which is far cheaper than DELETE (no dead rows, no vacuum).
/// TimescaleDB's own retention policies are a Timescale License feature; this loop uses only the
/// Apache-2 function, and is safe to run on every instance.
/// </summary>
internal sealed class ReadingsRetentionLoop(IServiceScopeFactory scopes, IOptions<ReadingsOptions> options, TimeProvider time, ILogger<ReadingsRetentionLoop> logger)
    : ScopedBackgroundLoop(scopes, time, logger)
{
    private readonly TimeProvider _time = time;

    protected override string Name => "readings retention";

    protected override TimeSpan Interval => TimeSpan.FromMinutes(options.Value.RetentionIntervalMinutes);

    protected override Task RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        DropExpiredAsync(services.GetRequiredService<ReadingsDbContext>(), cancellationToken);

    /// <summary>Drops every chunk whose rows are all older than their table's retention (0 keeps a table forever).</summary>
    internal async Task DropExpiredAsync(ReadingsDbContext db, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        var settings = options.Value;
        // drop_chunks answers the names of the chunks it dropped; nothing here needs them. The table
        // names are constants in the SQL; only the times are parameters.
        if (settings.RetentionDays > 0)
        {
            await db.Database.SqlQuery<string>($"""SELECT drop_chunks('"Readings"', older_than => {now.AddDays(-settings.RetentionDays)})::text AS "Value" """)
                .ToListAsync(cancellationToken);
        }

        if (settings.MinuteRetentionDays > 0)
        {
            await db.Database.SqlQuery<string>($"""SELECT drop_chunks('"ReadingsPerMinute"', older_than => {now.AddDays(-settings.MinuteRetentionDays)})::text AS "Value" """)
                .ToListAsync(cancellationToken);
        }

        if (settings.HourRetentionDays > 0)
        {
            await db.Database.SqlQuery<string>($"""SELECT drop_chunks('"ReadingsPerHour"', older_than => {now.AddDays(-settings.HourRetentionDays)})::text AS "Value" """)
                .ToListAsync(cancellationToken);
        }
    }
}
#if (UseTenancy)

/// <summary>Readings live in their own context, so an organization's export and deletion reach them here.</summary>
internal sealed class ReadingData(ReadingsDbContext db) : IOrganizationData
{
    /// <summary>Streamed as it is read: a sensor's history can be millions of rows.</summary>
    public Task ExportAsync(Guid organizationId, ExportArchive archive, CancellationToken cancellationToken) =>
        archive.WriteJsonAsync(
            "readings.json",
            db.Readings.AsNoTracking()
                .IgnoreQueryFilters([TenantFilter.Name])
                .Where(reading => reading.OrganizationId == organizationId)
                .OrderBy(reading => reading.SensorId).ThenBy(reading => reading.Time)
                .Select(reading => new ReadingResponse(reading.SensorId, reading.Time, reading.Value))
                .AsAsyncEnumerable(),
            cancellationToken);

    /// <summary>
    /// The readings and the summaries made from them. Under the rollup's lock, so a rollup that read the
    /// readings a moment before cannot write their minutes back. Safe to run twice: a second run finds nothing.
    /// </summary>
    public async Task EraseAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await db.Database.SqlQuery<int>($"""SELECT 1 AS "Value" FROM (SELECT pg_advisory_lock({ReadingRollup.LockKey})) AS held""").SingleAsync(cancellationToken);
            try
            {
                await EraseRowsAsync(organizationId, cancellationToken);
            }
            finally
            {
                await db.Database.SqlQuery<bool>($"""SELECT pg_advisory_unlock({ReadingRollup.LockKey}) AS "Value" """).SingleAsync(CancellationToken.None);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private async Task EraseRowsAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await db.Readings.IgnoreQueryFilters([TenantFilter.Name]).Where(reading => reading.OrganizationId == organizationId).ExecuteDeleteAsync(cancellationToken);
        await db.Minutes.IgnoreQueryFilters([TenantFilter.Name]).Where(minute => minute.OrganizationId == organizationId).ExecuteDeleteAsync(cancellationToken);
        await db.Hours.IgnoreQueryFilters([TenantFilter.Name]).Where(hour => hour.OrganizationId == organizationId).ExecuteDeleteAsync(cancellationToken);
    }
}
#endif
