using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MyProject.Api.Features.Billing;

/// <summary>The simulated provider's settings, bound from <c>Billing:Simulated</c>.</summary>
internal sealed class SimulatedBillingOptions
{
    /// <summary>The placeholder in <see cref="CheckoutUrl"/> that the checkout's id replaces.</summary>
    public const string CheckoutIdPlaceholder = "{CHECKOUT_ID}";

    /// <summary>
    /// Where checkout sends the customer: the app's own payment page, which reads
    /// <c>GET /v1/billing/simulated/checkouts/{id}</c> and posts the card to its <c>pay</c> endpoint.
    /// </summary>
    public string CheckoutUrl { get; set; } = "https://localhost/billing/pay?checkout=" + CheckoutIdPlaceholder;

    /// <summary>Where the payment page sends the customer after paying.</summary>
    public string SuccessUrl { get; set; } = "https://localhost/billing/success";

    /// <summary>
    /// The simulated provider gives paid plans for a test card, so it refuses to start in Production
    /// unless this is true: for a public demo, never for a product that charges.
    /// </summary>
    public bool AllowInProduction { get; set; }

    /// <summary>How often the provider renews and ends subscriptions and sends events that did not arrive.</summary>
    [Range(5, 3600)]
    public int CycleSeconds { get; set; } = 60;

    public static bool AreValid(SimulatedBillingOptions options, out string error)
    {
        error = !IsWebUrl(options.CheckoutUrl.Replace(CheckoutIdPlaceholder, "cs_sim_x", StringComparison.Ordinal)) || !options.CheckoutUrl.Contains(CheckoutIdPlaceholder, StringComparison.Ordinal)
            ? $"Billing:Simulated:CheckoutUrl must be an http or https URL with {CheckoutIdPlaceholder} in it."
            : !IsWebUrl(options.SuccessUrl)
                ? "Billing:Simulated:SuccessUrl must be an http or https URL."
                : options.CycleSeconds is < 5 or > 3600
                    ? "Billing:Simulated:CycleSeconds must be between 5 and 3600."
                    : "";
        return error.Length == 0;
    }

    private static bool IsWebUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
}

/// <summary>Refuses to start the simulated provider in Production unless it is allowed there on purpose.</summary>
internal sealed class SimulatedBillingGuard(IHostEnvironment environment) : IValidateOptions<BillingOptions>
{
    public ValidateOptionsResult Validate(string? name, BillingOptions options)
    {
        if (!SimulatedBillingOptions.AreValid(options.Simulated, out var error))
        {
            return ValidateOptionsResult.Fail(error);
        }

        return environment.IsProduction() && !options.Simulated.AllowInProduction
            ? ValidateOptionsResult.Fail("--billing simulated gives paid plans for a test card. Set Billing:Simulated:AllowInProduction to true only for a public demo, or bill with a real provider.")
            : ValidateOptionsResult.Success;
    }
}

/// <summary>What the payment page shows. Holding the checkout's id is what lets a browser open it, as with a provider's hosted page.</summary>
/// <param name="Id">The checkout.</param>
/// <param name="Plan">The plan's name.</param>
/// <param name="Amount">What the first month costs.</param>
/// <param name="Currency">The ISO 4217 code.</param>
/// <param name="Members">Members billed, for a plan priced per member.</param>
/// <param name="Status">open, paid or expired.</param>
public sealed record SimulatedCheckoutResponse(string Id, string Plan, decimal Amount, string Currency, int Members, string Status);

public sealed record SimulatedPaymentRequest
{
    /// <summary>A test card: 4242 4242 4242 4242 pays, 4000 0000 0000 0002 is declined. Spaces and dashes are ignored.</summary>
    [Required]
    [StringLength(23, MinimumLength = 12)]
    public string CardNumber { get; init; } = string.Empty;
}

/// <param name="Status">paid.</param>
/// <param name="ReturnUrl">Where to send the customer now (Billing:Simulated:SuccessUrl).</param>
public sealed record SimulatedPaymentResponse(string Status, string ReturnUrl);

/// <summary>A checkout at the simulated provider: what it sells, to whom, and whether it was paid.</summary>
internal sealed class SimulatedCheckout
{
    public const int IdLength = 39;

    public required string Id { get; init; }

    public Guid OrganizationId { get; init; }

    /// <summary>The plan bought. The simulated provider's "price" is the plan id itself.</summary>
    public required string PlanId { get; init; }

    public decimal Amount { get; init; }

    public required string Currency { get; init; }

    public int Members { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset ExpiresAt { get; init; }

    public DateTimeOffset? PaidAt { get; set; }

    public string? SubscriptionId { get; set; }
}

/// <summary>A subscription as the simulated provider keeps it: the state the app reads back after every event.</summary>
internal sealed class SimulatedSubscription
{
    public required string Id { get; init; }

    public Guid OrganizationId { get; init; }

    public required string CustomerId { get; init; }

    public required string PlanId { get; init; }

    public SubscriptionStatus Status { get; set; }

    public DateTimeOffset CurrentPeriodEnd { get; set; }

    public bool CancelAtPeriodEnd { get; set; }

    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>An event the provider owes the app. Sent until the app accepts it, as a provider retries a webhook.</summary>
internal sealed class SimulatedEvent
{
    public required string Id { get; init; }

    public required string Type { get; init; }

    public required string SubscriptionId { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? DeliveredAt { get; set; }

    public int Attempts { get; set; }
}

/// <summary>
/// The simulated provider's own tables. A real provider keeps these on its side; here they sit in
/// the app's database, in a context of their own, so the app's billing tables stay exactly as they are
/// with Stripe or iyzico.
/// </summary>
internal sealed class SimulatedProviderDbContext(DbContextOptions<SimulatedProviderDbContext> options) : DbContext(options)
{
    public const string HistoryTable = "__EFMigrationsHistory_SimulatedProvider";

    public DbSet<SimulatedCheckout> Checkouts => Set<SimulatedCheckout>();

    public DbSet<SimulatedSubscription> Subscriptions => Set<SimulatedSubscription>();

    public DbSet<SimulatedEvent> Events => Set<SimulatedEvent>();
#if (UseSqlite)

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcTicksConverter>();
        // SQLite has no decimal type; amounts are stored as text, exactly.
        configurationBuilder.Properties<decimal>().HaveConversion<string>();
    }
#endif

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SimulatedCheckout>(checkout =>
        {
            checkout.ToTable("SimulatedCheckouts");
            checkout.HasKey(item => item.Id);
            checkout.Property(item => item.Id).HasMaxLength(SimulatedCheckout.IdLength);
            checkout.Property(item => item.PlanId).HasMaxLength(Subscription.PlanIdMaxLength);
            checkout.Property(item => item.Currency).HasMaxLength(3);
            checkout.Property(item => item.Amount).HasPrecision(18, 2);
            checkout.Property(item => item.SubscriptionId).HasMaxLength(Subscription.ProviderIdMaxLength);
        });

        modelBuilder.Entity<SimulatedSubscription>(subscription =>
        {
            subscription.ToTable("SimulatedSubscriptions");
            subscription.HasKey(item => item.Id);
            subscription.Property(item => item.Id).HasMaxLength(Subscription.ProviderIdMaxLength);
            subscription.Property(item => item.CustomerId).HasMaxLength(Subscription.ProviderIdMaxLength);
            subscription.Property(item => item.PlanId).HasMaxLength(Subscription.PlanIdMaxLength);
            subscription.Property(item => item.Status).HasConversion<string>().HasMaxLength(20);
            // One subscription that has not ended per organization, whatever two payments at once try.
#if (UseSqlServer)
            subscription.HasIndex(item => item.OrganizationId).IsUnique().HasFilter("[Status] <> 'Canceled'");
#else
            subscription.HasIndex(item => item.OrganizationId).IsUnique().HasFilter("\"Status\" <> 'Canceled'");
#endif
            subscription.HasIndex(item => new { item.Status, item.CurrentPeriodEnd });
        });

        modelBuilder.Entity<SimulatedEvent>(simulated =>
        {
            simulated.ToTable("SimulatedEvents");
            simulated.HasKey(item => item.Id);
            simulated.Property(item => item.Id).HasMaxLength(BillingEvent.EventIdMaxLength);
            simulated.Property(item => item.Type).HasMaxLength(100);
            simulated.Property(item => item.SubscriptionId).HasMaxLength(Subscription.ProviderIdMaxLength);
            simulated.HasIndex(item => item.DeliveredAt);
        });
    }
}

internal sealed class SimulatedProviderDbContextFactory()
    : ModuleDbContextFactory<SimulatedProviderDbContext>(SimulatedProviderDbContext.HistoryTable, options => new SimulatedProviderDbContext(options));

/// <summary>
/// A payment provider that charges nothing, so paid plans can be tried end to end without a card or
/// an account anywhere. It follows a real provider's steps, and the app's side is the same code that
/// serves Stripe and iyzico: the owner starts a checkout, the payment page takes a test card, the
/// provider sends a signed event, and the app reads the subscription back and applies it. Nothing a
/// client sends changes a subscription. Swap it for <c>--billing stripe</c> or <c>iyzico</c> to charge.
/// </summary>
internal sealed partial class SimulatedBilling(
    SimulatedProviderDbContext provider,
    AppDbContext app,
    PlanCatalog plans,
    IOptions<BillingOptions> options,
    IDataProtectionProvider protection,
    TimeProvider time) : IBillingProvider
{
    public const string ClientName = "simulated";
    public const string SignatureHeader = "Simulated-Signature";

    /// <summary>A test card that always pays.</summary>
    public const string SuccessCard = "4242424242424242";

    /// <summary>A test card the bank always declines.</summary>
    public const string DeclinedCard = "4000000000000002";

    /// <summary>How long a checkout can be paid, as with a provider's hosted page.</summary>
    public static readonly TimeSpan CheckoutLifetime = TimeSpan.FromHours(24);

    private const string SignaturePurpose = "MyProject.Billing.Simulated.Webhook.v1";

    private SimulatedBillingOptions Settings => options.Value.Simulated;

    public string Name => ClientName;

    public bool IsConfigured => true;

    public async Task<CheckoutStarted> StartCheckoutAsync(CheckoutStart checkout, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var members = (int)Math.Max(1, await BillingEndpoints.SeatsUsedAsync(app, checkout.OrganizationId, now, cancellationToken));
        var price = checkout.Plan.Price ?? throw new BillingProviderException($"Plan {checkout.Plan.Id} has no MonthlyPrice to charge.");
        var started = new SimulatedCheckout
        {
            Id = NewId("cs_sim_"),
            OrganizationId = checkout.OrganizationId,
            PlanId = checkout.Plan.Id,
            Amount = price.For(members),
            Currency = price.Currency,
            Members = members,
            CreatedAt = now,
            ExpiresAt = now + CheckoutLifetime,
        };
        provider.Checkouts.Add(started);
        await provider.SaveChangesAsync(cancellationToken);
        return new CheckoutStarted(started.Id, new CheckoutResponse(Settings.CheckoutUrl.Replace(SimulatedBillingOptions.CheckoutIdPlaceholder, started.Id, StringComparison.Ordinal)));
    }

    public async Task CancelAsync(Subscription subscription, CancellationToken cancellationToken)
    {
        await using var transaction = await provider.Database.BeginTransactionAsync(cancellationToken);
        var changed = await provider.Subscriptions
            .Where(item => item.Id == subscription.ProviderSubscriptionId && item.Status == SubscriptionStatus.Active && !item.CancelAtPeriodEnd)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.CancelAtPeriodEnd, true), cancellationToken);
        if (changed == 1)
        {
            provider.Events.Add(NewEvent("subscription.updated", subscription.ProviderSubscriptionId!));
            await provider.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    public BillingNotification? ReadWebhook(IHeaderDictionary headers, byte[] body)
    {
        if (headers[SignatureHeader].ToString() is not { Length: > 0 } signature)
        {
            return null;
        }

        byte[] signed;
        try
        {
            signed = Convert.FromBase64String(protection.CreateProtector(SignaturePurpose).Unprotect(signature));
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        {
            return null;
        }

        if (!CryptographicOperations.FixedTimeEquals(signed, SHA256.HashData(body)))
        {
            return null;
        }

        var sent = JsonSerializer.Deserialize<EventBody>(body, JsonSerializerOptions.Web) ?? throw new JsonException("An event has a body.");
        return new BillingNotification(sent.Id ?? throw new JsonException("An event has an id."), sent.Type, sent.Subscription);
    }

    public async Task<ProviderSubscription?> FindSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken)
    {
        var found = await provider.Subscriptions.AsNoTracking().FirstOrDefaultAsync(item => item.Id == subscriptionId, cancellationToken);
        return found is null
            ? null
            : new ProviderSubscription(found.Id, found.OrganizationId, found.CustomerId, found.PlanId, found.Status, found.CurrentPeriodEnd, found.CancelAtPeriodEnd);
    }

    /// <summary>The payment page's view of a checkout; null for one that does not exist.</summary>
    public async Task<SimulatedCheckoutResponse?> DescribeAsync(string checkoutId, CancellationToken cancellationToken)
    {
        if (await FindCheckoutAsync(checkoutId, cancellationToken) is not { } checkout)
        {
            return null;
        }

        var status = checkout.PaidAt is not null ? "paid" : checkout.ExpiresAt <= time.GetUtcNow() ? "expired" : "open";
        return new SimulatedCheckoutResponse(checkout.Id, plans.Find(checkout.PlanId)?.Name ?? checkout.PlanId, checkout.Amount, checkout.Currency, checkout.Members, status);
    }

    /// <summary>
    /// Takes a test card for a checkout. The checkout is marked paid, its subscription made and the
    /// event queued in one transaction, so paying twice (two tabs, a retried request) makes one.
    /// The event goes to the app at once with <see cref="SimulatedProviderCycle"/>, and again later if that fails.
    /// </summary>
    public async Task<PaymentOutcome> PayAsync(string checkoutId, string cardNumber, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        if (await FindCheckoutAsync(checkoutId, cancellationToken) is not { } checkout || (checkout.PaidAt is null && checkout.ExpiresAt <= now))
        {
            return PaymentOutcome.NotFound;
        }

        var card = new string([.. cardNumber.Where(char.IsAsciiDigit)]);
        if (card == DeclinedCard)
        {
            return PaymentOutcome.Declined;
        }

        if (card != SuccessCard)
        {
            return PaymentOutcome.NotATestCard;
        }

        if (checkout.PaidAt is not null)
        {
            return PaymentOutcome.Paid;
        }

        var subscription = new SimulatedSubscription
        {
            Id = NewId("sub_sim_"),
            OrganizationId = checkout.OrganizationId,
            CustomerId = $"cus_sim_{checkout.OrganizationId:N}",
            PlanId = checkout.PlanId,
            Status = SubscriptionStatus.Active,
            CurrentPeriodEnd = now.AddMonths(1),
            CreatedAt = now,
        };
        await using var transaction = await provider.Database.BeginTransactionAsync(cancellationToken);
        var marked = await provider.Checkouts
            .Where(item => item.Id == checkout.Id && item.PaidAt == null)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.PaidAt, now).SetProperty(item => item.SubscriptionId, subscription.Id), cancellationToken);
        if (marked == 0)
        {
            // Paid by another request a moment ago.
            return PaymentOutcome.Paid;
        }

        provider.Subscriptions.Add(subscription);
        provider.Events.Add(NewEvent("subscription.created", subscription.Id));
        try
        {
            await provider.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            // The organization has a subscription that has not ended, from another checkout.
            await transaction.RollbackAsync(cancellationToken);
            return PaymentOutcome.AlreadySubscribed;
        }
        finally
        {
            provider.ChangeTracker.Clear();
        }

        await transaction.CommitAsync(cancellationToken);
        return PaymentOutcome.Paid;
    }

    /// <summary>The body of an event: which subscription changed. The app reads the rest back.</summary>
    internal static byte[] Body(SimulatedEvent simulated) =>
        JsonSerializer.SerializeToUtf8Bytes(new EventBody(simulated.Id, simulated.Type, simulated.SubscriptionId), JsonSerializerOptions.Web);

    /// <summary>The signature of <paramref name="body"/>: its SHA-256, sealed with the app's data protection keys.</summary>
    internal static string Sign(IDataProtectionProvider protection, byte[] body) =>
        protection.CreateProtector(SignaturePurpose).Protect(Convert.ToBase64String(SHA256.HashData(body)));

    private Task<SimulatedCheckout?> FindCheckoutAsync(string checkoutId, CancellationToken cancellationToken) =>
        checkoutId.Length == SimulatedCheckout.IdLength && checkoutId.StartsWith("cs_sim_", StringComparison.Ordinal)
            ? provider.Checkouts.AsNoTracking().FirstOrDefaultAsync(item => item.Id == checkoutId, cancellationToken)
            : Task.FromResult<SimulatedCheckout?>(null);

    private SimulatedEvent NewEvent(string type, string subscriptionId) =>
        new() { Id = NewId("evt_sim_"), Type = type, SubscriptionId = subscriptionId, CreatedAt = time.GetUtcNow() };

    /// <summary>A prefix and 32 random hex digits: an id nobody can guess, which is what opens a checkout.</summary>
    internal static string NewId(string prefix) => prefix + RandomNumberGenerator.GetHexString(32, lowercase: true);

    private sealed record EventBody(string? Id, string? Type, string? Subscription);
}

internal enum PaymentOutcome
{
    Paid,
    NotFound,
    Declined,
    NotATestCard,
    AlreadySubscribed,
}

/// <summary>
/// The simulated provider's cycle: renews paid subscriptions at the end of their period (every
/// charge succeeds), ends the ones cancelled, and sends the app every event it has not accepted yet.
/// Each change is a conditional update, so instances running it at once change each subscription once;
/// an event sent twice is skipped by the app, which records every event it handled.
/// </summary>
internal sealed partial class SimulatedProviderCycle(
    SimulatedProviderDbContext provider,
    IServiceScopeFactory scopes,
    IDataProtectionProvider protection,
    TimeProvider time,
    ILogger<SimulatedProviderCycle> logger)
{
    /// <summary>After this many attempts an event is left for someone to look at.</summary>
    public const int MaxAttempts = 50;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await RenewDueAsync(time.GetUtcNow(), cancellationToken);
        await DeliverPendingAsync(cancellationToken);
    }

    /// <summary>Renews or ends every active subscription whose period ended by <paramref name="now"/>.</summary>
    public async Task RenewDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var due = await provider.Subscriptions.AsNoTracking()
            .Where(item => item.Status == SubscriptionStatus.Active && item.CurrentPeriodEnd <= now)
            .OrderBy(item => item.CurrentPeriodEnd)
            .Take(500)
            .ToListAsync(cancellationToken);
        foreach (var subscription in due)
        {
            var end = subscription.CurrentPeriodEnd;
            await using var transaction = await provider.Database.BeginTransactionAsync(cancellationToken);
            var row = provider.Subscriptions.Where(item => item.Id == subscription.Id && item.Status == SubscriptionStatus.Active && item.CurrentPeriodEnd == end);
            int changed;
            if (subscription.CancelAtPeriodEnd)
            {
                changed = await row.ExecuteUpdateAsync(update => update.SetProperty(item => item.Status, SubscriptionStatus.Canceled), cancellationToken);
            }
            else
            {
                var next = end;
                while (next <= now)
                {
                    next = next.AddMonths(1);
                }

                changed = await row.ExecuteUpdateAsync(update => update.SetProperty(item => item.CurrentPeriodEnd, next), cancellationToken);
            }

            if (changed == 1)
            {
                provider.Events.Add(new SimulatedEvent { Id = SimulatedBilling.NewId("evt_sim_"), Type = "subscription.updated", SubscriptionId = subscription.Id, CreatedAt = now });
                await provider.SaveChangesAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
    }

    /// <summary>Sends every event the app has not accepted yet, oldest first.</summary>
    public async Task DeliverPendingAsync(CancellationToken cancellationToken)
    {
        var pending = await provider.Events.AsNoTracking()
            .Where(item => item.DeliveredAt == null && item.Attempts < MaxAttempts)
            .OrderBy(item => item.CreatedAt)
            .Take(100)
            .ToListAsync(cancellationToken);
        foreach (var simulated in pending)
        {
            await DeliverAsync(simulated, cancellationToken);
        }
    }

    /// <summary>
    /// Sends one event through the same handler that receives Stripe's and iyzico's webhooks, signed as
    /// the HTTP endpoint expects, in a scope of its own as a separate request would be.
    /// </summary>
    public async Task<bool> DeliverAsync(SimulatedEvent simulated, CancellationToken cancellationToken)
    {
        var body = SimulatedBilling.Body(simulated);
        var headers = new HeaderDictionary { [SimulatedBilling.SignatureHeader] = SimulatedBilling.Sign(protection, body) };
        WebhookOutcome outcome;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            outcome = await BillingWebhooks.HandleAsync(headers, body, scope.ServiceProvider, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogDeliveryFailed(logger, simulated.Id, exception);
            outcome = WebhookOutcome.Failed;
        }

        var events = provider.Events.Where(item => item.Id == simulated.Id && item.DeliveredAt == null);
        if (outcome == WebhookOutcome.Handled)
        {
            var now = time.GetUtcNow();
            await events.ExecuteUpdateAsync(update => update.SetProperty(item => item.DeliveredAt, now).SetProperty(item => item.Attempts, item => item.Attempts + 1), cancellationToken);
            return true;
        }

        await events.ExecuteUpdateAsync(update => update.SetProperty(item => item.Attempts, item => item.Attempts + 1), cancellationToken);
        return false;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The simulated provider could not deliver event {EventId}; it tries again on its next cycle")]
    private static partial void LogDeliveryFailed(ILogger logger, string eventId, Exception exception);
}

/// <summary>Runs <see cref="SimulatedProviderCycle"/> every <see cref="SimulatedBillingOptions.CycleSeconds"/>.</summary>
internal sealed class SimulatedProviderLoop(IServiceScopeFactory scopes, IOptions<BillingOptions> options, TimeProvider time, ILogger<SimulatedProviderLoop> logger)
    : ScopedBackgroundLoop(scopes, time, logger)
{
    protected override string Name => "simulated payment provider";

    protected override TimeSpan Interval => TimeSpan.FromSeconds(options.Value.Simulated.CycleSeconds);

    protected override Task RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        services.GetRequiredService<SimulatedProviderCycle>().RunAsync(cancellationToken);
}

/// <summary>
/// The provider's side, which a real deployment does not host: the payment page's two calls. Anyone
/// with a checkout's id may pay it, as with a provider's hosted page; the id is 128 random bits.
/// </summary>
internal static class SimulatedProviderEndpoints
{
    public static IServiceCollection AddSimulatedBilling(this IServiceCollection services)
    {
        services.AddDataProtection();
        services.AddSingleton<IValidateOptions<BillingOptions>, SimulatedBillingGuard>();
        ModuleDatabase.Add<SimulatedProviderDbContext>(services, SimulatedProviderDbContext.HistoryTable);
        services.AddScoped<SimulatedBilling>();
        services.AddScoped<IBillingProvider>(provider => provider.GetRequiredService<SimulatedBilling>());
        services.AddScoped<SimulatedProviderCycle>();
        services.AddHostedService<SimulatedProviderLoop>();
        return services;
    }

    public static RouteGroupBuilder MapSimulatedProviderEndpoints(this RouteGroupBuilder billing)
    {
        var checkout = billing.MapGroup("/simulated/checkouts/{checkoutId}").WithTags("Simulated payment provider").AllowAnonymous().RequireRateLimiting(RateLimitPolicies.PublicForm);
        checkout.MapGet("/", GetAsync).WithName("GetSimulatedCheckout").WithSummary("What a checkout sells, for the payment page");
        checkout.MapPost("/pay", PayAsync).WithName("PaySimulatedCheckout").WithSummary("Pay with a test card: 4242 4242 4242 4242 pays, 4000 0000 0000 0002 is declined");
        return billing;
    }

    private static async Task<Results<Ok<SimulatedCheckoutResponse>, NotFound>> GetAsync(string checkoutId, SimulatedBilling simulated, CancellationToken cancellationToken) =>
        await simulated.DescribeAsync(checkoutId, cancellationToken) is { } checkout ? TypedResults.Ok(checkout) : TypedResults.NotFound();

    private static async Task<Results<Ok<SimulatedPaymentResponse>, NotFound, ProblemHttpResult>> PayAsync(
        string checkoutId,
        SimulatedPaymentRequest request,
        SimulatedBilling simulated,
        SimulatedProviderCycle cycle,
        SimulatedProviderDbContext provider,
        IOptions<BillingOptions> options,
        CancellationToken cancellationToken)
    {
        var outcome = await simulated.PayAsync(checkoutId, request.CardNumber, cancellationToken);
        switch (outcome)
        {
            case PaymentOutcome.NotFound:
                return TypedResults.NotFound();
            case PaymentOutcome.Declined:
                return Problem(StatusCodes.Status402PaymentRequired, "card_declined", "Card declined", "The bank declined this card. Try another card.");
            case PaymentOutcome.NotATestCard:
                return Problem(StatusCodes.Status422UnprocessableEntity, "not_a_test_card", "Use a test card", "This is a simulated payment: pay with 4242 4242 4242 4242, or 4000 0000 0000 0002 to see a decline.");
            case PaymentOutcome.AlreadySubscribed:
                return Problem(StatusCodes.Status409Conflict, "already_subscribed", "Already subscribed", "This organization already has a subscription. Change or cancel it instead.");
        }

        // A real provider sends its webhook a moment later; this one sends it now, so the plan applies
        // by the time the customer is back. If it fails, the provider's cycle sends it again.
        foreach (var pending in await provider.Events.AsNoTracking()
            .Where(item => item.DeliveredAt == null && provider.Checkouts.Any(paid => paid.Id == checkoutId && paid.SubscriptionId == item.SubscriptionId))
            .OrderBy(item => item.CreatedAt)
            .ToListAsync(cancellationToken))
        {
            await cycle.DeliverAsync(pending, cancellationToken);
        }

        return TypedResults.Ok(new SimulatedPaymentResponse("paid", options.Value.Simulated.SuccessUrl));
    }

    private static ProblemHttpResult Problem(int status, string code, string title, string detail) =>
        TypedResults.Problem(detail, statusCode: status, title: title, extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = code });
}
