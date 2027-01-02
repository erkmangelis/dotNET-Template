namespace Acme.Notes.Api.UnitTests.Features.Readings;

public sealed class SeriesPlanTests
{
    private static readonly DateTimeOffset _now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly ReadingsOptions _retention = new() { RetentionDays = 90, MinuteRetentionDays = 365, HourRetentionDays = 0 };

    [Theory]
    [InlineData(1, SeriesSource.Raw)]
    [InlineData(6, SeriesSource.Raw)]
    [InlineData(7, SeriesSource.Minute)]
    [InlineData(24 * 7, SeriesSource.Minute)]
    [InlineData(24 * 7 + 1, SeriesSource.Hour)]
    [InlineData(24 * 365, SeriesSource.Hour)]
    public void The_longer_the_range_the_coarser_the_table(int hours, SeriesSource source)
    {
        Assert.Equal(source, SeriesPlan.For(_now.AddHours(-hours), _now, _now, _retention).Source);
    }

    [Fact]
    public void A_range_older_than_a_tables_retention_reads_a_coarser_table()
    {
        var longAgo = _now.AddDays(-100);

        Assert.Equal(SeriesSource.Minute, SeriesPlan.For(longAgo, longAgo.AddHours(1), _now, _retention).Source);
        Assert.Equal(SeriesSource.Hour, SeriesPlan.For(_now.AddDays(-400), _now.AddDays(-399), _now, _retention).Source);
    }

    [Fact]
    public void A_table_kept_forever_holds_any_range()
    {
        var forever = new ReadingsOptions { RetentionDays = 0, MinuteRetentionDays = 0 };

        Assert.Equal(SeriesSource.Raw, SeriesPlan.For(_now.AddYears(-5), _now.AddYears(-5).AddHours(1), _now, forever).Source);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(24 * 7)]
    [InlineData(24 * 30)]
    [InlineData(24 * 3650)]
    public void A_chart_has_about_300_points_in_whole_slices_of_its_table(int hours)
    {
        var plan = SeriesPlan.For(_now.AddHours(-hours), _now, _now, _retention);
        var slice = plan.Source switch
        {
            SeriesSource.Raw => TimeSpan.FromSeconds(1),
            SeriesSource.Minute => TimeSpan.FromMinutes(1),
            _ => TimeSpan.FromHours(1),
        };

        Assert.Equal(0, plan.Step.Ticks % slice.Ticks);
        Assert.InRange(TimeSpan.FromHours(hours) / plan.Step, 1, SeriesPlan.TargetPoints);
    }
}
