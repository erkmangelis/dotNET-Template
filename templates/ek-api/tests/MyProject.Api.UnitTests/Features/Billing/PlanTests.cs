namespace MyProject.Api.UnitTests.Features.Billing;

public sealed class PlanTests
{
    [Fact]
    public void The_shipped_plans_are_valid()
    {
        Assert.True(BillingOptions.AreValid(Options(), out var error), error);
    }

    [Theory]
    [InlineData("missing-default")]
    [InlineData("unknown-feature")]
    [InlineData("unknown-meter")]
    [InlineData("negative-limit")]
    [InlineData("bad-id")]
    public void Plans_that_cannot_work_fail_with_a_reason(string problem)
    {
        var options = Options();
        switch (problem)
        {
            case "missing-default":
                options.DefaultPlan = "gold";
                break;
            case "unknown-feature":
                options.Plans["pro"].Features = ["note-exports"];
                break;
            case "unknown-meter":
                options.Plans["pro"].Limits["note"] = 5;
                break;
            case "negative-limit":
#if (UseNotes)
                options.Plans["pro"].Limits[Meters.Notes] = -1;
#else
                options.Plans["pro"].Limits[Meters.Members] = -1;
#endif
                break;
            default:
                options.Plans["Pro Plan"] = new PlanOptions { Name = "Pro" };
                break;
        }

        Assert.False(BillingOptions.AreValid(options, out var error));
        Assert.NotEmpty(error);
    }

    [Fact]
    public void Monthly_usage_counts_from_the_first_of_the_utc_month()
    {
        Assert.Equal(new DateOnly(2026, 12, 1), Entitlements.PeriodStart(new DateTimeOffset(2026, 12, 31, 23, 30, 0, TimeSpan.Zero)));
        // Already January in UTC, though still December in New York.
        Assert.Equal(new DateOnly(2027, 1, 1), Entitlements.PeriodStart(new DateTimeOffset(2026, 12, 31, 20, 30, 0, TimeSpan.FromHours(-5))));
    }

    [Theory]
    [InlineData(nameof(SubscriptionStatus.Active), "pro")]
    [InlineData(nameof(SubscriptionStatus.Trialing), "pro")]
    [InlineData(nameof(SubscriptionStatus.PastDue), "pro")]
    [InlineData(nameof(SubscriptionStatus.Incomplete), "free")]
    [InlineData(nameof(SubscriptionStatus.Paused), "free")]
    [InlineData(nameof(SubscriptionStatus.Canceled), "free")]
    public void A_subscription_gives_its_plan_only_while_it_is_active(string status, string expected)
    {
        var plans = new PlanCatalog(new Monitor(Options()));

        Assert.Equal(expected, Entitlements.EffectivePlan(new Subscription { OrganizationId = Guid.NewGuid(), PlanId = "pro", Status = Enum.Parse<SubscriptionStatus>(status) }, plans).Id);
        Assert.Equal("free", Entitlements.EffectivePlan(null, plans).Id);
    }

    private static BillingOptions Options() => new()
    {
        DefaultPlan = "free",
        Plans = new(StringComparer.Ordinal)
        {
#if (UseNotes)
            ["free"] = new PlanOptions { Name = "Free", Limits = new(StringComparer.Ordinal) { [Meters.Notes] = 100, [Meters.Members] = 3 } },
            ["pro"] = new PlanOptions { Name = "Pro", Features = [PlanFeatures.NoteExport], Limits = new(StringComparer.Ordinal) { [Meters.Notes] = 10_000 } },
#else
            ["free"] = new PlanOptions { Name = "Free", Limits = new(StringComparer.Ordinal) { [Meters.Members] = 3 } },
            ["pro"] = new PlanOptions { Name = "Pro", Limits = new(StringComparer.Ordinal) { [Meters.Members] = 50 } },
#endif
        },
    };

    private sealed class Monitor(BillingOptions value) : Microsoft.Extensions.Options.IOptionsMonitor<BillingOptions>
    {
        public BillingOptions CurrentValue => value;

        public BillingOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<BillingOptions, string?> listener) => null;
    }
}
