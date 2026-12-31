using System.Globalization;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Migrations.Operations.Builders;

namespace Acme.Notes.Api.Features.Readings;

/// <summary>
/// TimescaleDB in migrations. EF Core knows nothing of hypertables, so a migration that makes a
/// time-series table calls this after <c>CreateTable</c>, instead of a hand-written
/// <c>create_hypertable</c> line that is easy to lose when the migration is made again:
/// <code>
/// migrationBuilder.CreateTable(name: "Measurements", ...);
/// migrationBuilder.CreateHypertable("Measurements", "Time", TimeSpan.FromDays(1));
/// </code>
/// Uses only the Apache-2 part of TimescaleDB. See docs/time-series.md.
/// </summary>
internal static class Hypertables
{
    /// <summary>
    /// Turns <paramref name="table"/> into a hypertable split by <paramref name="timeColumn"/> into
    /// chunks of <paramref name="chunkInterval"/>. Retention drops whole chunks, so pick the slice you
    /// would delete at once (a day for data kept for weeks). The table's primary key must include the
    /// time column. Give the names as EF Core does (the table and column names, unquoted).
    /// </summary>
    public static OperationBuilder<SqlOperation> CreateHypertable(this MigrationBuilder migrationBuilder, string table, string timeColumn, TimeSpan chunkInterval)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(chunkInterval, TimeSpan.Zero);
        return migrationBuilder.Sql(
            $"SELECT create_hypertable({Literal(Identifier(table))}, by_range({Literal(timeColumn)}, INTERVAL {Literal(Interval(chunkInterval))}));");
    }

    /// <summary>A double-quoted identifier, as EF Core names tables: <c>"Readings"</c>.</summary>
    private static string Identifier(string name) => $"\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    /// <summary>A single-quoted SQL string literal.</summary>
    private static string Literal(string value) => $"'{value.Replace("'", "''", StringComparison.Ordinal)}'";

    /// <summary>"1 day", "7 days", "6 hours" or a number of seconds: what PostgreSQL reads as an interval.</summary>
    internal static string Interval(TimeSpan interval) => interval switch
    {
        { Ticks: var ticks } when ticks % TimeSpan.TicksPerDay == 0 => Unit((long)interval.TotalDays, "day"),
        { Ticks: var ticks } when ticks % TimeSpan.TicksPerHour == 0 => Unit((long)interval.TotalHours, "hour"),
        _ => $"{interval.TotalSeconds.ToString(CultureInfo.InvariantCulture)} seconds",
    };

    private static string Unit(long count, string unit) => count == 1 ? $"1 {unit}" : $"{count.ToString(CultureInfo.InvariantCulture)} {unit}s";
}
