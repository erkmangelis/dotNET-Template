namespace Acme.Notes.Api.UnitTests.Features.Ai;

public sealed class AiPricingTests
{
    private static readonly Dictionary<string, AiModelPrice> _prices = new(StringComparer.OrdinalIgnoreCase)
    {
        ["small-model"] = new AiModelPrice { InputPerMillion = 0.25m, OutputPerMillion = 2.00m },
        ["small-model-mini"] = new AiModelPrice { InputPerMillion = 0.05m, OutputPerMillion = 0.40m },
    };

    [Fact]
    public void A_million_tokens_cost_the_price_per_million() =>
        Assert.Equal(AiUsageMeter.ToMicros(0.25m + 2.00m), AiPricing.CostMicros(_prices, "small-model", 1_000_000, 1_000_000));

    [Fact]
    public void Small_calls_add_up_exactly() =>
        // 1,234 input tokens at 0.25 and 567 output tokens at 2.00 per million: 308.5 + 1,134 millionths.
        Assert.Equal(1443, AiPricing.CostMicros(_prices, "small-model", 1234, 567));

    [Theory]
    [InlineData("small-model-2025-08-07", 2_250_000)]
    [InlineData("small-model-mini-2025-08-07", 450_000)]
    [InlineData("SMALL-MODEL", 2_250_000)]
    public void A_dated_or_differently_cased_model_id_takes_its_models_price(string model, long expected) =>
        Assert.Equal(expected, AiPricing.CostMicros(_prices, model, 1_000_000, 1_000_000));

    [Fact]
    public void A_model_without_a_price_has_no_cost() =>
        Assert.Null(AiPricing.CostMicros(_prices, "other-model", 1000, 1000));

    [Fact]
    public void Months_and_days_start_at_midnight_utc()
    {
        var now = new DateTimeOffset(2026, 12, 8, 23, 30, 0, TimeSpan.FromHours(3));

        Assert.Equal(new DateTimeOffset(2026, 12, 8, 0, 0, 0, TimeSpan.Zero), AiUsageMeter.DayStart(now));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), AiUsageMeter.MonthStart(now));
    }

    [Fact]
    public void Tokens_are_estimated_at_four_characters_each()
    {
        Assert.Equal(0, TokenEstimate.Of(0));
        Assert.Equal(1, TokenEstimate.Of(1));
        Assert.Equal(25, TokenEstimate.Of(100));
    }
}
