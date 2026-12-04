using Microsoft.EntityFrameworkCore;

namespace MyProject.Api.Features.Billing;

internal enum SubscriptionStatus
{
    /// <summary>Paid up.</summary>
    Active,

    /// <summary>In a free trial.</summary>
    Trialing,

    /// <summary>A payment failed and the provider is retrying. The plan stays until it gives up.</summary>
    PastDue,

    /// <summary>Checkout began but the first payment has not gone through.</summary>
    Incomplete,

    /// <summary>Stopped for now by the provider or the customer.</summary>
    Paused,

    /// <summary>Ended. The organization is back on the default plan.</summary>
    Canceled,
}

/// <summary>
/// The plan an organization is on and, when a provider bills it, the provider's ids for it. An
/// organization without a row is on the default plan. Lives in the main database with accounts
/// and organizations: it says what the tenant may do, it is not the tenant's data.
/// </summary>
internal sealed class Subscription
{
    public const int PlanIdMaxLength = 50;
    public const int ProviderIdMaxLength = 200;

    public Guid OrganizationId { get; init; }

    /// <summary>A plan id from <c>Billing:Plans</c>.</summary>
    public required string PlanId { get; set; }

    public SubscriptionStatus Status { get; set; }

    /// <summary>The provider that bills it, such as "stripe"; null when a platform admin assigned the plan.</summary>
    public string? Provider { get; set; }

    /// <summary>The organization's customer at the provider. Kept after a subscription ends, for the next one.</summary>
    public string? CustomerId { get; set; }

    /// <summary>The subscription at the provider.</summary>
    public string? ProviderSubscriptionId { get; set; }

    /// <summary>When the current paid period ends.</summary>
    public DateTimeOffset? CurrentPeriodEnd { get; set; }

    /// <summary>Whether it ends at <see cref="CurrentPeriodEnd"/> instead of renewing.</summary>
    public bool CancelAtPeriodEnd { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>The user who last changed it, or null for the provider (a webhook).</summary>
    public string? UpdatedBy { get; set; }

    /// <summary>Whether the plan applies. A payment being retried keeps it; anything else falls back to the default plan.</summary>
    public bool IsActive => Status is SubscriptionStatus.Active or SubscriptionStatus.Trialing or SubscriptionStatus.PastDue;
}

/// <summary>How much of a monthly meter (<see cref="Meters.Monthly"/>) an organization used in one calendar month.</summary>
internal sealed class UsageCounter
{
    public const int MeterMaxLength = 50;

    public Guid OrganizationId { get; init; }

    public required string Meter { get; init; }

    /// <summary>The first day of the month, in UTC.</summary>
    public DateOnly PeriodStart { get; init; }

    public long Quantity { get; set; }
}

/// <summary>A provider's webhook this app has handled, so a retried or repeated one is acknowledged and skipped.</summary>
internal sealed class BillingEvent
{
    public const int ProviderMaxLength = 20;
    public const int EventIdMaxLength = 200;

    public required string Provider { get; init; }

    public required string EventId { get; init; }

    public string? Type { get; init; }

    public DateTimeOffset ReceivedAt { get; init; }
}

/// <summary>A checkout someone started: which organization and plan the provider's session is for, and who began it.</summary>
internal sealed class CheckoutSession
{
    public required string Provider { get; init; }

    /// <summary>The provider's id for the session (a Stripe Checkout Session id, an iyzico checkout form token).</summary>
    public required string Id { get; init; }

    public Guid OrganizationId { get; init; }

    public required string PlanId { get; init; }

    public required string StartedBy { get; init; }

    public DateTimeOffset StartedAt { get; init; }

    public DateTimeOffset? CompletedAt { get; set; }
}

/// <summary>The billing tables. A context of its own, with its own migrations (see <see cref="ModuleDatabase"/>), always in the main database.</summary>
internal sealed class BillingDbContext(DbContextOptions<BillingDbContext> options) : DbContext(options)
{
    public const string HistoryTable = "__EFMigrationsHistory_Billing";

    public DbSet<Subscription> Subscriptions => Set<Subscription>();

    public DbSet<UsageCounter> Usage => Set<UsageCounter>();

    public DbSet<BillingEvent> Events => Set<BillingEvent>();

    public DbSet<CheckoutSession> Checkouts => Set<CheckoutSession>();
#if (UseSqlite)

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcTicksConverter>();
    }
#endif

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Subscription>(subscription =>
        {
            subscription.ToTable("Subscriptions");
            subscription.HasKey(item => item.OrganizationId);
            subscription.Property(item => item.OrganizationId).ValueGeneratedNever();
            subscription.Property(item => item.PlanId).HasMaxLength(Subscription.PlanIdMaxLength);
            subscription.Property(item => item.Status).HasConversion<string>().HasMaxLength(20);
            subscription.Property(item => item.Provider).HasMaxLength(BillingEvent.ProviderMaxLength);
            subscription.Property(item => item.CustomerId).HasMaxLength(Subscription.ProviderIdMaxLength);
            subscription.Property(item => item.ProviderSubscriptionId).HasMaxLength(Subscription.ProviderIdMaxLength);
            subscription.Property(item => item.UpdatedBy).HasMaxLength(450);
            subscription.Ignore(item => item.IsActive);
            // A webhook names the provider's subscription, never our organization.
            subscription.HasIndex(item => new { item.Provider, item.ProviderSubscriptionId }).IsUnique();
        });

        modelBuilder.Entity<UsageCounter>(usage =>
        {
            usage.ToTable("UsageCounters");
            usage.HasKey(item => new { item.OrganizationId, item.Meter, item.PeriodStart });
            usage.Property(item => item.Meter).HasMaxLength(UsageCounter.MeterMaxLength);
        });

        modelBuilder.Entity<BillingEvent>(billingEvent =>
        {
            billingEvent.ToTable("BillingEvents");
            billingEvent.HasKey(item => new { item.Provider, item.EventId });
            billingEvent.Property(item => item.Provider).HasMaxLength(BillingEvent.ProviderMaxLength);
            billingEvent.Property(item => item.EventId).HasMaxLength(BillingEvent.EventIdMaxLength);
            billingEvent.Property(item => item.Type).HasMaxLength(100);
            billingEvent.HasIndex(item => item.ReceivedAt);
        });

        modelBuilder.Entity<CheckoutSession>(checkout =>
        {
            checkout.ToTable("CheckoutSessions");
            checkout.HasKey(item => new { item.Provider, item.Id });
            checkout.Property(item => item.Provider).HasMaxLength(BillingEvent.ProviderMaxLength);
            checkout.Property(item => item.Id).HasMaxLength(BillingEvent.EventIdMaxLength);
            checkout.Property(item => item.PlanId).HasMaxLength(Subscription.PlanIdMaxLength);
            checkout.Property(item => item.StartedBy).HasMaxLength(450);
            checkout.HasIndex(item => item.OrganizationId);
        });
    }
}

internal sealed class BillingDbContextFactory()
    : ModuleDbContextFactory<BillingDbContext>(BillingDbContext.HistoryTable, options => new BillingDbContext(options));
