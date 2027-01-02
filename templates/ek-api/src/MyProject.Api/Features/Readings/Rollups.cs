using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MyProject.Api.Features.Readings;

/// <summary>
/// Sums raw readings up into one row per sensor and minute, and minutes into one row per hour, so a
/// chart of a month reads a few thousand rows instead of millions, and keeps working after the raw
/// readings are dropped. TimescaleDB's continuous aggregates do this inside the database, but they are
/// a Timescale License feature; this uses only Apache-2 functions and plain upserts.
/// </summary>
/// <remarks>
/// <para>
/// Each table has a mark in <see cref="RollupProgress"/>: everything before it is summed up. A run
/// goes from the mark to the last whole minute (hour) in steps of a day, each one statement, and moves
/// the mark only if nobody moved it meanwhile. Ingestion moves the mark back to the oldest reading of
/// every batch that is older than it, so a device that uploads a day it kept while offline gets its
/// minutes and hours made again. Rows are written with <c>ON CONFLICT DO UPDATE</c>, so making a
/// slice twice gives the same rows: the rollup is safe to run on every instance at once, and an
/// advisory lock only spares the second one the work.
/// </para>
/// <para>
/// Readings written around <c>POST /v1/readings</c> (a bulk import in SQL) do not move the mark:
/// move it back by hand with <see cref="RewindAsync"/>.
/// </para>
/// </remarks>
internal sealed partial class ReadingRollup(ReadingsDbContext db, TimeProvider time, ILogger<ReadingRollup> logger)
{
    public const string MinuteMark = "minute";
    public const string HourMark = "hour";

    /// <summary>The widest slice one statement sums up, so catching up after a long gap never runs one huge query.</summary>
    public static readonly TimeSpan Step = TimeSpan.FromDays(1);

    // pg_try_advisory_lock takes a bigint; any constant the app uses for nothing else.
    internal const long LockKey = 0x656B_726F_6C6C_7570; // "ekrollup"

    /// <summary>Brings both tables up to the last whole minute and hour. Skips when another instance is at it.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            if (!await db.Database.SqlQuery<bool>($"""SELECT pg_try_advisory_lock({LockKey}) AS "Value" """).SingleAsync(cancellationToken))
            {
                LogSkipped(logger);
                return;
            }

            try
            {
                await RollUpAsync(cancellationToken);
            }
            finally
            {
                await db.Database.SqlQuery<bool>($"""SELECT pg_advisory_unlock({LockKey}) AS "Value" """).SingleAsync(CancellationToken.None);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    /// <summary>The work of <see cref="RunAsync"/> without the lock, for tests and for callers that hold it.</summary>
    internal async Task RollUpAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        await RollUpMinutesAsync(Floor(now, TimeSpan.FromMinutes(1)), cancellationToken);
        var minutesDone = await MarkAsync(MinuteMark, cancellationToken);
        if (minutesDone is { } upTo)
        {
            // An hour is made only once all of its minutes are.
            await RollUpHoursAsync(Floor(upTo, TimeSpan.FromHours(1)), cancellationToken);
        }
    }

    /// <summary>
    /// Moves both marks back to <paramref name="from"/> when they are past it, so the next run sums up
    /// again from there. Ingestion calls it for every batch; call it after writing readings any other way.
    /// </summary>
    public Task RewindAsync(DateTimeOffset from, CancellationToken cancellationToken)
    {
        var minute = Floor(from, TimeSpan.FromMinutes(1));
        var hour = Floor(from, TimeSpan.FromHours(1));
        return db.Database.ExecuteSqlAsync(
            $"""
            UPDATE "RollupProgress" SET "UpTo" = CASE "Name" WHEN {MinuteMark} THEN {minute} ELSE {hour} END
            WHERE ("Name" = {MinuteMark} AND "UpTo" > {minute}) OR ("Name" = {HourMark} AND "UpTo" > {hour})
            """,
            cancellationToken);
    }

    private async Task RollUpMinutesAsync(DateTimeOffset end, CancellationToken cancellationToken)
    {
        var from = await MarkAsync(MinuteMark, cancellationToken) ?? await OldestReadingAsync(cancellationToken);
        while (from is { } start && start < end)
        {
            var stop = Min(start + Step, end);
#if (UseTenancy)
            // Raw SQL skips the tenant filter: this sums up every organization's readings at once, each in rows of its own.
            await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO "ReadingsPerMinute" ("OrganizationId", "SensorId", "Bucket", "Average", "Minimum", "Maximum", "Count")
                SELECT "OrganizationId", "SensorId", time_bucket(INTERVAL '1 minute', "Time"), avg("Value"), min("Value"), max("Value"), count(*)
                FROM "Readings"
                WHERE "Time" >= {start} AND "Time" < {stop}
                GROUP BY 1, 2, 3
                ON CONFLICT ("OrganizationId", "SensorId", "Bucket") DO UPDATE
                SET "Average" = excluded."Average", "Minimum" = excluded."Minimum", "Maximum" = excluded."Maximum", "Count" = excluded."Count"
                """,
                cancellationToken);
#else
            await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO "ReadingsPerMinute" ("SensorId", "Bucket", "Average", "Minimum", "Maximum", "Count")
                SELECT "SensorId", time_bucket(INTERVAL '1 minute', "Time"), avg("Value"), min("Value"), max("Value"), count(*)
                FROM "Readings"
                WHERE "Time" >= {start} AND "Time" < {stop}
                GROUP BY 1, 2
                ON CONFLICT ("SensorId", "Bucket") DO UPDATE
                SET "Average" = excluded."Average", "Minimum" = excluded."Minimum", "Maximum" = excluded."Maximum", "Count" = excluded."Count"
                """,
                cancellationToken);
#endif
            if (!await MoveMarkAsync(MinuteMark, start, stop, cancellationToken))
            {
                // Ingestion moved the mark back meanwhile: the next run starts from there.
                return;
            }

            from = stop;
        }
    }

    private async Task RollUpHoursAsync(DateTimeOffset end, CancellationToken cancellationToken)
    {
        var first = await MarkAsync(HourMark, cancellationToken) ?? await OldestMinuteAsync(cancellationToken);
        var from = first is { } found ? Floor(found, TimeSpan.FromHours(1)) : (DateTimeOffset?)null;
        while (from is { } start && start < end)
        {
            var stop = Min(start + Step, end);
            // An hour's average is its minutes' averages weighted by how many readings each had.
#if (UseTenancy)
            await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO "ReadingsPerHour" ("OrganizationId", "SensorId", "Bucket", "Average", "Minimum", "Maximum", "Count")
                SELECT "OrganizationId", "SensorId", time_bucket(INTERVAL '1 hour', "Bucket"), sum("Average" * "Count") / sum("Count"), min("Minimum"), max("Maximum"), sum("Count")
                FROM "ReadingsPerMinute"
                WHERE "Bucket" >= {start} AND "Bucket" < {stop}
                GROUP BY 1, 2, 3
                ON CONFLICT ("OrganizationId", "SensorId", "Bucket") DO UPDATE
                SET "Average" = excluded."Average", "Minimum" = excluded."Minimum", "Maximum" = excluded."Maximum", "Count" = excluded."Count"
                """,
                cancellationToken);
#else
            await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO "ReadingsPerHour" ("SensorId", "Bucket", "Average", "Minimum", "Maximum", "Count")
                SELECT "SensorId", time_bucket(INTERVAL '1 hour', "Bucket"), sum("Average" * "Count") / sum("Count"), min("Minimum"), max("Maximum"), sum("Count")
                FROM "ReadingsPerMinute"
                WHERE "Bucket" >= {start} AND "Bucket" < {stop}
                GROUP BY 1, 2
                ON CONFLICT ("SensorId", "Bucket") DO UPDATE
                SET "Average" = excluded."Average", "Minimum" = excluded."Minimum", "Maximum" = excluded."Maximum", "Count" = excluded."Count"
                """,
                cancellationToken);
#endif
            if (!await MoveMarkAsync(HourMark, start, stop, cancellationToken))
            {
                return;
            }

            from = stop;
        }
    }

    private Task<DateTimeOffset?> MarkAsync(string name, CancellationToken cancellationToken) =>
        db.RollupProgress.AsNoTracking().Where(progress => progress.Name == name).Select(progress => (DateTimeOffset?)progress.UpTo).FirstOrDefaultAsync(cancellationToken);

    /// <summary>The first run starts at the oldest reading kept, to the minute; null when there is none.</summary>
    private async Task<DateTimeOffset?> OldestReadingAsync(CancellationToken cancellationToken)
    {
#if (UseTenancy)
        var oldest = await db.Readings.AsNoTracking().IgnoreQueryFilters([TenantFilter.Name]).MinAsync(reading => (DateTimeOffset?)reading.Time, cancellationToken);
#else
        var oldest = await db.Readings.AsNoTracking().MinAsync(reading => (DateTimeOffset?)reading.Time, cancellationToken);
#endif
        return oldest is { } value ? Floor(value, TimeSpan.FromMinutes(1)) : null;
    }

#if (UseTenancy)
    private Task<DateTimeOffset?> OldestMinuteAsync(CancellationToken cancellationToken) =>
        db.Minutes.AsNoTracking().IgnoreQueryFilters([TenantFilter.Name]).MinAsync(minute => (DateTimeOffset?)minute.Bucket, cancellationToken);
#else
    private Task<DateTimeOffset?> OldestMinuteAsync(CancellationToken cancellationToken) =>
        db.Minutes.AsNoTracking().MinAsync(minute => (DateTimeOffset?)minute.Bucket, cancellationToken);
#endif

    /// <summary>
    /// Moves a mark from <paramref name="from"/> to <paramref name="to"/>, or makes it, only if it
    /// still stands where this run read it. False when ingestion moved it back meanwhile.
    /// </summary>
    private async Task<bool> MoveMarkAsync(string name, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var moved = await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "RollupProgress" ("Name", "UpTo") VALUES ({name}, {to})
            ON CONFLICT ("Name") DO UPDATE SET "UpTo" = excluded."UpTo"
            WHERE "RollupProgress"."UpTo" = {from}
            """,
            cancellationToken);
        return moved == 1;
    }

    internal static DateTimeOffset Floor(DateTimeOffset value, TimeSpan slice) =>
        new(value.UtcTicks - (value.UtcTicks % slice.Ticks), TimeSpan.Zero);

    private static DateTimeOffset Min(DateTimeOffset left, DateTimeOffset right) => left < right ? left : right;

    [LoggerMessage(Level = LogLevel.Debug, Message = "Readings rollup skipped: another instance is running it")]
    private static partial void LogSkipped(ILogger logger);
}

/// <summary>Runs <see cref="ReadingRollup"/> every <see cref="ReadingsOptions.RollupIntervalSeconds"/>.</summary>
internal sealed class ReadingRollupLoop(IServiceScopeFactory scopes, IOptions<ReadingsOptions> options, TimeProvider time, ILogger<ReadingRollupLoop> logger)
    : ScopedBackgroundLoop(scopes, time, logger)
{
    protected override string Name => "readings rollup";

    protected override TimeSpan Interval => TimeSpan.FromSeconds(options.Value.RollupIntervalSeconds);

    protected override Task RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        services.GetRequiredService<ReadingRollup>().RunAsync(cancellationToken);
}
