using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace MyProject.Api.Features.Readings;

/// <summary>Which table a chart reads.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SeriesSource>))]
public enum SeriesSource
{
    Raw,
    Minute,
    Hour,
}

/// <summary>How a chart of one range is answered: from which table, in steps of what size.</summary>
internal sealed record SeriesPlan(SeriesSource Source, TimeSpan Step)
{
    /// <summary>About this many points per chart, whatever the range.</summary>
    public const int TargetPoints = 300;

    /// <summary>Raw readings answer ranges up to this long: past it the minute table gives the same chart from far fewer rows.</summary>
    public static readonly TimeSpan RawSpan = TimeSpan.FromHours(6);

    /// <summary>The minute table answers ranges up to this long; longer ones read hours.</summary>
    public static readonly TimeSpan MinuteSpan = TimeSpan.FromDays(7);

    /// <summary>
    /// The finest table that still holds the start of the range and is not needlessly detailed for its
    /// length, and a step that gives about <see cref="TargetPoints"/> points, in whole slices of that
    /// table so a step never splits a summary row. Pure, so it is unit tested; never pick a table another way.
    /// </summary>
    public static SeriesPlan For(DateTimeOffset from, DateTimeOffset to, DateTimeOffset now, ReadingsOptions retention)
    {
        var span = to - from;
        var source = span <= RawSpan && Holds(retention.RetentionDays, from, now) ? SeriesSource.Raw
            : span <= MinuteSpan && Holds(retention.MinuteRetentionDays, from, now) ? SeriesSource.Minute
            : SeriesSource.Hour;
        var slice = source switch
        {
            SeriesSource.Raw => TimeSpan.FromSeconds(1),
            SeriesSource.Minute => TimeSpan.FromMinutes(1),
            _ => TimeSpan.FromHours(1),
        };
        var slices = Math.Max(1, (long)Math.Ceiling((double)span.Ticks / TargetPoints / slice.Ticks));
        return new SeriesPlan(source, TimeSpan.FromTicks(slices * slice.Ticks));
    }

    /// <summary>Whether a table kept for <paramref name="days"/> (0: forever) still has rows from <paramref name="from"/>.</summary>
    private static bool Holds(int days, DateTimeOffset from, DateTimeOffset now) => days == 0 || from >= now.AddDays(-days);
}

/// <summary>A chart of one sensor between two moments, at any length up to <see cref="MaxRangeDays"/>.</summary>
public sealed record SeriesQuery : IValidatableObject
{
    public const int MaxRangeDays = 3_660;

    [Required]
    public DateTimeOffset? From { get; init; }

    [Required]
    public DateTimeOffset? To { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (From >= To)
        {
            yield return new ValidationResult("From must be before to.", [nameof(From), nameof(To)]);
        }
        else if (To - From > TimeSpan.FromDays(MaxRangeDays))
        {
            yield return new ValidationResult($"Ask for at most {MaxRangeDays} days at a time.", [nameof(From), nameof(To)]);
        }
    }
}

/// <summary>One step of a chart: what was measured in it.</summary>
public sealed record SeriesPoint(DateTimeOffset Time, double Average, double Minimum, double Maximum, long Count);

/// <summary>A chart of one sensor.</summary>
/// <param name="SensorId">The sensor.</param>
/// <param name="From">The start of the range, in UTC.</param>
/// <param name="To">The end of the range, in UTC (not included).</param>
/// <param name="Source">The table the points came from. Minute and hour tables are filled in the background, so their latest slice may be missing for a minute or an hour.</param>
/// <param name="StepSeconds">The length of each point.</param>
/// <param name="Points">The steps that have readings, oldest first.</param>
public sealed record SeriesResponse(string SensorId, DateTimeOffset From, DateTimeOffset To, SeriesSource Source, int StepSeconds, IReadOnlyList<SeriesPoint> Points);

/// <summary>Reads a chart's points with the plan from <see cref="SeriesPlan.For"/>.</summary>
internal static class SeriesReader
{
    /// <summary>
    /// time_bucket groups rows into steps; summary rows are combined weighted by their counts, so an
    /// hour's average is the average of its readings, not of its minutes. Hand-written SQL, because
    /// EF Core cannot express time_bucket. Every value is a parameter, and the organization is named
    /// because raw SQL skips the tenant filter.
    /// </summary>
#if (UseTenancy)
    public static Task<List<SeriesPoint>> ReadAsync(ReadingsDbContext db, Guid organizationId, string sensorId, DateTimeOffset from, DateTimeOffset to, SeriesPlan plan, CancellationToken cancellationToken)
    {
        var step = plan.Step;
        return plan.Source switch
        {
            SeriesSource.Raw => db.Database.SqlQuery<SeriesPoint>(
                $"""
                SELECT time_bucket({step}, "Time") AS "Time", avg("Value") AS "Average", min("Value") AS "Minimum", max("Value") AS "Maximum", count(*) AS "Count"
                FROM "Readings"
                WHERE "OrganizationId" = {organizationId} AND "SensorId" = {sensorId} AND "Time" >= {from} AND "Time" < {to}
                GROUP BY 1 ORDER BY 1
                """).ToListAsync(cancellationToken),
            SeriesSource.Minute => db.Database.SqlQuery<SeriesPoint>(
                $"""
                SELECT time_bucket({step}, "Bucket") AS "Time", sum("Average" * "Count") / sum("Count") AS "Average", min("Minimum") AS "Minimum", max("Maximum") AS "Maximum", sum("Count")::bigint AS "Count"
                FROM "ReadingsPerMinute"
                WHERE "OrganizationId" = {organizationId} AND "SensorId" = {sensorId} AND "Bucket" >= {from} AND "Bucket" < {to}
                GROUP BY 1 ORDER BY 1
                """).ToListAsync(cancellationToken),
            _ => db.Database.SqlQuery<SeriesPoint>(
                $"""
                SELECT time_bucket({step}, "Bucket") AS "Time", sum("Average" * "Count") / sum("Count") AS "Average", min("Minimum") AS "Minimum", max("Maximum") AS "Maximum", sum("Count")::bigint AS "Count"
                FROM "ReadingsPerHour"
                WHERE "OrganizationId" = {organizationId} AND "SensorId" = {sensorId} AND "Bucket" >= {from} AND "Bucket" < {to}
                GROUP BY 1 ORDER BY 1
                """).ToListAsync(cancellationToken),
        };
    }
#else
    public static Task<List<SeriesPoint>> ReadAsync(ReadingsDbContext db, string sensorId, DateTimeOffset from, DateTimeOffset to, SeriesPlan plan, CancellationToken cancellationToken)
    {
        var step = plan.Step;
        return plan.Source switch
        {
            SeriesSource.Raw => db.Database.SqlQuery<SeriesPoint>(
                $"""
                SELECT time_bucket({step}, "Time") AS "Time", avg("Value") AS "Average", min("Value") AS "Minimum", max("Value") AS "Maximum", count(*) AS "Count"
                FROM "Readings"
                WHERE "SensorId" = {sensorId} AND "Time" >= {from} AND "Time" < {to}
                GROUP BY 1 ORDER BY 1
                """).ToListAsync(cancellationToken),
            SeriesSource.Minute => db.Database.SqlQuery<SeriesPoint>(
                $"""
                SELECT time_bucket({step}, "Bucket") AS "Time", sum("Average" * "Count") / sum("Count") AS "Average", min("Minimum") AS "Minimum", max("Maximum") AS "Maximum", sum("Count")::bigint AS "Count"
                FROM "ReadingsPerMinute"
                WHERE "SensorId" = {sensorId} AND "Bucket" >= {from} AND "Bucket" < {to}
                GROUP BY 1 ORDER BY 1
                """).ToListAsync(cancellationToken),
            _ => db.Database.SqlQuery<SeriesPoint>(
                $"""
                SELECT time_bucket({step}, "Bucket") AS "Time", sum("Average" * "Count") / sum("Count") AS "Average", min("Minimum") AS "Minimum", max("Maximum") AS "Maximum", sum("Count")::bigint AS "Count"
                FROM "ReadingsPerHour"
                WHERE "SensorId" = {sensorId} AND "Bucket" >= {from} AND "Bucket" < {to}
                GROUP BY 1 ORDER BY 1
                """).ToListAsync(cancellationToken),
        };
    }
#endif
}
