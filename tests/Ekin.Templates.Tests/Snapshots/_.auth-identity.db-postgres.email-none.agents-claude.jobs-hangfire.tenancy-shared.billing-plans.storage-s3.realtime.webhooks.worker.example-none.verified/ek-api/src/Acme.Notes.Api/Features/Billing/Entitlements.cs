using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Acme.Notes.Api.Features.Billing;

/// <summary>
/// What the current organization's plan allows, and how much of it is used: the one place code asks.
/// Works for the organization the scope entered (<see cref="ITenantContext"/>); pass an id to ask
/// about another. Reads the main database, so it works before and after the organization is entered.
/// </summary>
internal sealed class Entitlements(BillingDbContext db, PlanCatalog plans, ITenantContext tenant, TimeProvider time, IEnumerable<ICountedMeter> counted)
{
    private readonly Dictionary<Guid, Plan> _plans = [];

    /// <summary>The plan that applies to <paramref name="organizationId"/>, or to the current organization.</summary>
    public async Task<Plan> PlanAsync(CancellationToken cancellationToken, Guid? organizationId = null)
    {
        var id = organizationId ?? CurrentOrganization;
        if (_plans.TryGetValue(id, out var cached))
        {
            return cached;
        }

        var subscription = await db.Subscriptions.AsNoTracking().FirstOrDefaultAsync(item => item.OrganizationId == id, cancellationToken);
        var plan = EffectivePlan(subscription, plans);
        _plans[id] = plan;
        return plan;
    }

    /// <summary>Whether the plan includes <paramref name="feature"/>, one of <see cref="PlanFeatures"/>.</summary>
    public async Task<bool> HasAsync(string feature, CancellationToken cancellationToken) =>
        (await PlanAsync(cancellationToken)).Includes(feature);

    /// <summary>
    /// Counts <paramref name="quantity"/> of a monthly meter against this month's limit. Returns false,
    /// and counts nothing, when that would go over it. The check and the count are one conditional
    /// update, so two requests at once cannot both take the last unit. Without a limit it only counts.
    /// </summary>
    public async Task<bool> TryUseAsync(string meter, long quantity, CancellationToken cancellationToken)
    {
        if (!Meters.Monthly.Contains(meter, StringComparer.Ordinal))
        {
            throw new ArgumentException($"{meter} is not a monthly meter; count it from the data and compare with Plan.LimitFor.", nameof(meter));
        }

        var organizationId = CurrentOrganization;
        var limit = (await PlanAsync(cancellationToken)).LimitFor(meter);
        if (limit < quantity)
        {
            return false;
        }

        var period = PeriodStart(time.GetUtcNow());
        var counter = db.Usage.Where(item => item.OrganizationId == organizationId && item.Meter == meter && item.PeriodStart == period);
        Task<int> CountAsync() => limit is { } max
            ? counter.Where(item => item.Quantity + quantity <= max).ExecuteUpdateAsync(update => update.SetProperty(item => item.Quantity, item => item.Quantity + quantity), cancellationToken)
            : counter.ExecuteUpdateAsync(update => update.SetProperty(item => item.Quantity, item => item.Quantity + quantity), cancellationToken);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (await CountAsync() == 1)
            {
                return true;
            }

            if (await counter.AnyAsync(cancellationToken))
            {
                // The month's row is there, but another request may have made it after the update
                // above ran, which then found nothing to update. Now that the row is certainly there,
                // one more update decides: 0 rows means the limit.
                return await CountAsync() == 1;
            }

            // The month's first use: make its row, then count. A request that makes it first wins the race harmlessly.
            db.Usage.Add(new UsageCounter { OrganizationId = organizationId, Meter = meter, PeriodStart = period });
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
            {
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }

        throw new InvalidOperationException($"The usage row for {meter} was made and then removed.");
    }

    /// <summary>Gives back what <see cref="TryUseAsync"/> counted, when the work it was for did not happen.</summary>
    public Task ReleaseAsync(string meter, long quantity, CancellationToken cancellationToken)
    {
        var organizationId = CurrentOrganization;
        var period = PeriodStart(time.GetUtcNow());
        return db.Usage
            .Where(item => item.OrganizationId == organizationId && item.Meter == meter && item.PeriodStart == period && item.Quantity >= quantity)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.Quantity, item => item.Quantity - quantity), cancellationToken);
    }

    /// <summary>This month's count of each monthly meter for <paramref name="organizationId"/>.</summary>
    public async Task<Dictionary<string, long>> MonthlyUsageAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var period = PeriodStart(time.GetUtcNow());
        return await db.Usage.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.PeriodStart == period)
            .ToDictionaryAsync(item => item.Meter, item => item.Quantity, StringComparer.Ordinal, cancellationToken);
    }

    /// <summary>
    /// How much of each meter <paramref name="organizationId"/> uses now: this month's count for a
    /// monthly meter, and for any other the count its <see cref="ICountedMeter"/> makes.
    /// </summary>
    public async Task<Dictionary<string, long>> UsageAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var usage = await MonthlyUsageAsync(organizationId, cancellationToken);
        foreach (var meter in Meters.All.Where(meter => !Meters.Monthly.Contains(meter, StringComparer.Ordinal)))
        {
            var counter = counted.FirstOrDefault(candidate => string.Equals(candidate.Meter, meter, StringComparison.Ordinal))
                ?? throw new InvalidOperationException($"Meter '{meter}' is not monthly and has no ICountedMeter. Register one that counts it.");
            usage[meter] = await counter.CountAsync(organizationId, cancellationToken);
        }

        return usage;
    }

    /// <summary>The first day of <paramref name="now"/>'s month in UTC: the period monthly meters count in.</summary>
    public static DateOnly PeriodStart(DateTimeOffset now) => new(now.UtcDateTime.Year, now.UtcDateTime.Month, 1);

    /// <summary>The plan a subscription gives: its own while it is active, the default plan otherwise or without one.</summary>
    public static Plan EffectivePlan(Subscription? subscription, PlanCatalog plans) =>
        subscription is { IsActive: true } && plans.Find(subscription.PlanId) is { } plan ? plan : plans.Default;

    private Guid CurrentOrganization => tenant.OrganizationId
        ?? throw new InvalidOperationException("No organization is entered. Mark the endpoint with RequireOrganization(), or enter one in the job.");
}

/// <summary>The answers for a plan that does not allow something. 402, so a client can offer an upgrade.</summary>
internal static class PlanProblems
{
    public static ProblemHttpResult FeatureNotInPlan(string feature) => TypedResults.Problem(
        statusCode: StatusCodes.Status402PaymentRequired,
        title: "Not in your plan",
        detail: $"This organization's plan does not include {feature}. Upgrade the plan to use it.",
        extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["feature"] = feature });

    public static ProblemHttpResult LimitReached(string meter, long? limit) => TypedResults.Problem(
        statusCode: StatusCodes.Status402PaymentRequired,
        title: "Plan limit reached",
        detail: $"This organization reached its plan's limit of {limit ?? 0} {meter}. Upgrade the plan for more.",
        extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["meter"] = meter, ["limit"] = limit });
}

internal static class EntitlementEndpoints
{
    /// <summary>
    /// Lets the request through only when the organization's plan includes <paramref name="feature"/>;
    /// otherwise 402. Needs <see cref="TenantResolution.RequireOrganization{TBuilder}"/> on the endpoint or its group.
    /// </summary>
    public static TBuilder RequireEntitlement<TBuilder>(this TBuilder builder, string feature)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
        {
            var entitlements = context.HttpContext.RequestServices.GetRequiredService<Entitlements>();
            return await entitlements.HasAsync(feature, context.HttpContext.RequestAborted)
                ? await next(context)
                : PlanProblems.FeatureNotInPlan(feature);
        });
}
