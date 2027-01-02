using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Acme.Notes.Api.Features.Billing;

/// <summary>
/// What the current organization's plan allows, and how much of it is used: the one place code asks.
/// Works for the organization the scope entered (<see cref="ITenantContext"/>); pass an id to ask
/// about another. Reads the main database, so it works before and after the organization is entered.
/// </summary>
internal sealed class Entitlements(BillingDbContext db, PlanCatalog plans, ITenantContext tenant, TimeProvider time, IEnumerable<ICountedMeter> counted, IMeterLocks locks)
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

    /// <summary>
    /// Checks that adding <paramref name="quantity"/> of a meter counted from the data (members, projects,
    /// stored bytes: every meter outside <see cref="Meters.Monthly"/>) stays within the plan's limit,
    /// and holds this organization's lock on the meter until the result is disposed. Add the thing and
    /// save it while holding, so two requests at once cannot both take the last place:
    /// <code>
    /// await using var use = await entitlements.TryUseCountedAsync(Meters.Projects, 1, cancellationToken);
    /// if (!use.Allowed)
    /// {
    ///     return PlanProblems.LimitReached(Meters.Projects, use.Limit);
    /// }
    ///
    /// db.Projects.Add(project);
    /// await db.SaveChangesAsync(cancellationToken);
    /// </code>
    /// Call it before adding anything to the context: the count reads the database. Nothing is given
    /// back when the work fails, because nothing was counted. A plan without a limit takes no lock.
    /// </summary>
    public async Task<CountedUse> TryUseCountedAsync(string meter, long quantity, CancellationToken cancellationToken, Guid? organizationId = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(quantity);
        var hold = await HoldAsync(meter, cancellationToken, organizationId);
        try
        {
            if (hold.Limit is not { } limit)
            {
                return new CountedUse(true, null, hold);
            }

            var used = await hold.CountAsync(cancellationToken);
            if (used + quantity > limit)
            {
                await hold.DisposeAsync();
                return new CountedUse(false, limit, MeterHold.None);
            }

            return new CountedUse(true, limit, hold);
        }
        catch
        {
            await hold.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Holds this organization's lock on a counted meter, for a check <see cref="TryUseCountedAsync"/>
    /// cannot express (accepting an invitation turns a seat it held into a member). Without a limit
    /// on the plan it holds nothing. Dispose it after the save.
    /// </summary>
    public async Task<MeterHold> HoldAsync(string meter, CancellationToken cancellationToken, Guid? organizationId = null)
    {
        var counter = CounterFor(meter);
        var id = organizationId ?? CurrentOrganization;
        var limit = (await PlanAsync(cancellationToken, id)).LimitFor(meter);
        if (limit is null)
        {
            return new MeterHold(null, id, counter, null);
        }

        var held = await locks.AcquireAsync(MeterLocks.NameFor(id, meter), cancellationToken);
        return new MeterHold(limit, id, counter, held);
    }

    /// <summary>
    /// <see cref="HoldAsync"/> for several organizations at once, taken in id order so that two
    /// callers holding overlapping sets never wait for each other. Dispose it after the save.
    /// </summary>
    public async Task<MeterHolds> HoldEachAsync(string meter, IEnumerable<Guid> organizationIds, CancellationToken cancellationToken)
    {
        var holds = new MeterHolds();
        try
        {
            foreach (var id in organizationIds.Distinct().Order())
            {
                holds.Add(id, await HoldAsync(meter, cancellationToken, id));
            }

            return holds;
        }
        catch
        {
            await holds.DisposeAsync();
            throw;
        }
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
            usage[meter] = await CounterFor(meter).CountAsync(organizationId, cancellationToken);
        }

        return usage;
    }

    private ICountedMeter CounterFor(string meter)
    {
        if (Meters.Monthly.Contains(meter, StringComparer.Ordinal))
        {
            throw new ArgumentException($"{meter} is a monthly meter; take it with TryUseAsync.", nameof(meter));
        }

        return counted.FirstOrDefault(candidate => string.Equals(candidate.Meter, meter, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"Meter '{meter}' is not monthly and has no ICountedMeter. Register one that counts it.");
    }

    /// <summary>The first day of <paramref name="now"/>'s month in UTC: the period monthly meters count in.</summary>
    public static DateOnly PeriodStart(DateTimeOffset now) => new(now.UtcDateTime.Year, now.UtcDateTime.Month, 1);

    /// <summary>The plan a subscription gives: its own while it is active, the default plan otherwise or without one.</summary>
    public static Plan EffectivePlan(Subscription? subscription, PlanCatalog plans) =>
        subscription is { IsActive: true } && plans.Find(subscription.PlanId) is { } plan ? plan : plans.Default;

    private Guid CurrentOrganization => tenant.OrganizationId
        ?? throw new InvalidOperationException("No organization is entered. Mark the endpoint with RequireOrganization(), or enter one in the job.");
}

/// <summary>
/// One organization's lock on a counted meter, from <see cref="Entitlements.HoldAsync"/>. Dispose it
/// after the save that changes what the meter counts.
/// </summary>
internal sealed class MeterHold(long? limit, Guid organizationId, ICountedMeter? counter, IAsyncDisposable? held) : IAsyncDisposable
{
    /// <summary>A hold on nothing.</summary>
    public static readonly MeterHold None = new(null, Guid.Empty, null, null);

    /// <summary>The plan's limit; null when it has none (and nothing is held).</summary>
    public long? Limit { get; } = limit;

    /// <summary>How much of the meter the organization uses now, counted from the data.</summary>
    public Task<long> CountAsync(CancellationToken cancellationToken) =>
        counter?.CountAsync(organizationId, cancellationToken) ?? Task.FromResult(0L);

    public ValueTask DisposeAsync() => held?.DisposeAsync() ?? ValueTask.CompletedTask;
}

/// <summary>Holds on one meter for several organizations, from <see cref="Entitlements.HoldEachAsync"/>.</summary>
internal sealed class MeterHolds : IAsyncDisposable
{
    private readonly Dictionary<Guid, MeterHold> _holds = [];

    public void Add(Guid organizationId, MeterHold hold) => _holds.Add(organizationId, hold);

    /// <summary>The hold for <paramref name="organizationId"/>, which must be one of those asked for.</summary>
    public MeterHold For(Guid organizationId) => _holds[organizationId];

    public async ValueTask DisposeAsync()
    {
        // Released in the opposite order; each release is independent, so one failing does not keep the others.
        List<Exception>? failures = null;
        foreach (var hold in _holds.Values.Reverse())
        {
            try
            {
                await hold.DisposeAsync();
            }
            catch (Exception exception)
            {
                (failures ??= []).Add(exception);
            }
        }

        _holds.Clear();
        if (failures is not null)
        {
            throw new AggregateException(failures);
        }
    }
}

/// <summary>The answer of <see cref="Entitlements.TryUseCountedAsync"/>. Dispose it after the save.</summary>
/// <param name="Allowed">Whether the plan's limit leaves room.</param>
/// <param name="Limit">The plan's limit; null when it has none.</param>
/// <param name="Hold">The lock, held while <paramref name="Allowed"/> until this is disposed.</param>
internal sealed record CountedUse(bool Allowed, long? Limit, MeterHold Hold) : IAsyncDisposable
{
    public ValueTask DisposeAsync() => Hold.DisposeAsync();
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
