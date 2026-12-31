using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace Acme.Notes.Api.UnitTests.Features.Readings;

public sealed class HypertablesTests
{
    [Fact]
    public void A_hypertable_is_made_with_quoted_names_and_a_readable_interval()
    {
        var migration = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");

        migration.CreateHypertable("Readings", "Time", TimeSpan.FromDays(1));

        var sql = Assert.IsType<SqlOperation>(Assert.Single(migration.Operations)).Sql;
        Assert.Equal("""SELECT create_hypertable('"Readings"', by_range('Time', INTERVAL '1 day'));""", sql);
    }

    [Theory]
    [InlineData(7 * 24, "7 days")]
    [InlineData(6, "6 hours")]
    [InlineData(1, "1 hour")]
    public void Intervals_read_as_PostgreSQL_writes_them(int hours, string expected)
    {
        Assert.Equal(expected, Hypertables.Interval(TimeSpan.FromHours(hours)));
    }

    [Fact]
    public void A_name_cannot_break_out_of_its_quotes()
    {
        var migration = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");

        migration.CreateHypertable("Odd'name\"", "Time", TimeSpan.FromMinutes(30));

        var sql = Assert.IsType<SqlOperation>(Assert.Single(migration.Operations)).Sql;
        Assert.Equal(""""SELECT create_hypertable('"Odd''name"""', by_range('Time', INTERVAL '1800 seconds'));"""", sql);
    }

    [Fact]
    public void A_chunk_must_hold_some_time()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MigrationBuilder(null).CreateHypertable("Readings", "Time", TimeSpan.Zero));
    }
}
