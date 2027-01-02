using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Acme.Notes.Api.Features.Billing;

public sealed record AssignPlanRequest
{
    /// <summary>A plan id from Billing:Plans.</summary>
    [Required]
    [StringLength(Subscription.PlanIdMaxLength)]
    public string PlanId { get; init; } = string.Empty;
}

/// <param name="Id">The plan's id.</param>
/// <param name="Name">The name customers see.</param>
/// <param name="Features">What it includes.</param>
/// <param name="Limits">How much of each meter it allows; a meter left out has no limit.</param>
/// <param name="Purchasable">Whether an organization can subscribe to it through checkout.</param>
/// <param name="Price">What it costs a month, for a pricing page; null for a plan with no listed price.</param>
public sealed record PlanResponse(string Id, string Name, IReadOnlyList<string> Features, IReadOnlyDictionary<string, long> Limits, bool Purchasable, PriceResponse? Price);

/// <param name="Amount">A month, in major units of <paramref name="Currency"/> (9.99 is nine dollars ninety-nine).</param>
/// <param name="Currency">The ISO 4217 code, such as USD.</param>
/// <param name="PerMember">Whether the amount is for each member rather than for the organization.</param>
public sealed record PriceResponse(decimal Amount, string Currency, bool PerMember);

/// <param name="Meter">What is counted.</param>
/// <param name="Used">How much is used: this month for a monthly meter, right now otherwise.</param>
/// <param name="Limit">The plan's limit; null for none.</param>
/// <param name="Monthly">Whether it counts per calendar month (UTC).</param>
public sealed record UsageResponse(string Meter, long Used, long? Limit, bool Monthly);

/// <summary>An organization's plan, its subscription and what it used.</summary>
/// <param name="Plan">The plan that applies now.</param>
/// <param name="Status">The subscription's state: active, trialing, past_due, incomplete, paused or canceled. An organization that never subscribed is active on the default plan.</param>
/// <param name="Provider">Who bills it, or null when nobody does (the default plan, or a plan an admin assigned).</param>
/// <param name="CurrentPeriodEnd">When the paid period ends.</param>
/// <param name="CancelAtPeriodEnd">Whether it ends then instead of renewing.</param>
/// <param name="Usage">Each meter's use against the plan's limit.</param>
public sealed record BillingResponse(PlanResponse Plan, string Status, string? Provider, DateTimeOffset? CurrentPeriodEnd, bool CancelAtPeriodEnd, IReadOnlyList<UsageResponse> Usage);

/// <summary>
/// Plans and subscriptions. Any member reads an organization's billing; only owners pay, change or
/// cancel. Another organization answers 404. See docs/billing.md.
/// </summary>
internal static class BillingEndpoints
{
    public static WebApplicationBuilder AddBilling(this WebApplicationBuilder builder)
    {
        var services = builder.Services;
        services.AddOptions<BillingOptions>()
            .BindConfiguration(BillingOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        // Names the first problem in the plans, such as a typo in a feature.
        services.AddSingleton<IValidateOptions<BillingOptions>, BillingOptionsValidator>();
        ModuleDatabase.Add<BillingDbContext>(services, BillingDbContext.HistoryTable);
        services.AddSingleton<PlanCatalog>();
        services.AddScoped<Entitlements>();
        services.AddScoped<ICountedMeter, MemberSeats>();
        services.AddSingleton<IMeterLocks, SqlServerMeterLocks>();
        return builder;
    }

    public static IEndpointRouteBuilder MapBillingEndpoints(this IEndpointRouteBuilder routes)
    {
        var billing = routes.MapGroup("/billing").WithTags("Billing");
        // For a pricing page, before anyone signs in.
        billing.MapGet("/plans", ListPlans).AllowAnonymous().WithName("ListPlans").WithSummary("List the plans");

        var organization = routes.MapGroup("/organizations/{id:guid}/billing").WithTags("Billing").RequireAuthorization();
        organization.MapGet("/", GetAsync).WithName("GetBilling").WithSummary("Get an organization's plan, subscription and usage");

        return routes;
    }

    /// <summary>Any organization's billing for roles with <see cref="Permissions.OrganizationsRead"/>; assigning plans for <see cref="Permissions.BillingManage"/>.</summary>
    public static IEndpointRouteBuilder MapBillingAdminEndpoints(this IEndpointRouteBuilder admin)
    {
        var organization = admin.MapGroup("/organizations/{id:guid}").WithTags("Billing");
        organization.MapGet("/billing", GetAnyAsync)
            .RequirePermission(Permissions.OrganizationsRead)
            .WithName("GetOrganizationBilling")
            .WithSummary("Get any organization's plan, subscription and usage");
        organization.MapPut("/plan", AssignPlanAsync)
            .RequirePermission(Permissions.BillingManage)
            .WithName("AssignPlan")
            .WithSummary("Put an organization on a plan without a payment provider, such as an invoiced customer");
        return admin;
    }

    /// <summary>
    /// The places a member is counted against <see cref="Meters.Members"/>: members, and invitations
    /// still open, so inviting cannot run past the limit before anyone accepts.
    /// </summary>
    public static async Task<long> SeatsUsedAsync(AppDbContext db, Guid organizationId, DateTimeOffset now, CancellationToken cancellationToken) =>
        await db.Memberships.LongCountAsync(membership => membership.OrganizationId == organizationId, cancellationToken)
        + await db.Invitations.LongCountAsync(invitation => invitation.OrganizationId == organizationId && invitation.AcceptedAt == null && invitation.ExpiresAt > now, cancellationToken);

    private static Ok<PlanResponse[]> ListPlans(PlanCatalog plans) =>
        TypedResults.Ok(plans.All.Select(ToResponse).ToArray());

    private static async Task<Results<Ok<BillingResponse>, NotFound>> GetAsync(
        Guid id,
        ClaimsPrincipal user,
        OrganizationDirectory directory,
        AppDbContext db,
        BillingDbContext billing,
        Entitlements entitlements,
        PlanCatalog plans,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (await directory.FindMembershipAsync(id, user.GetUserId(), cancellationToken) is null)
        {
            return TypedResults.NotFound();
        }

        return TypedResults.Ok(await ResponseAsync(id, billing, entitlements, plans, cancellationToken));
    }

    private static async Task<Results<Ok<BillingResponse>, NotFound>> GetAnyAsync(
        Guid id,
        AppDbContext db,
        BillingDbContext billing,
        Entitlements entitlements,
        PlanCatalog plans,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (!await db.Organizations.AnyAsync(organization => organization.Id == id, cancellationToken))
        {
            return TypedResults.NotFound();
        }

        return TypedResults.Ok(await ResponseAsync(id, billing, entitlements, plans, cancellationToken));
    }

    /// <summary>
    /// Billing outside any provider: a customer on an invoice, a partner, a trial extended by hand. A
    /// subscription a provider bills must be cancelled first, or its next webhook would undo this.
    /// </summary>
    private static async Task<Results<Ok<BillingResponse>, NotFound, ProblemHttpResult, ValidationProblem>> AssignPlanAsync(
        Guid id,
        AssignPlanRequest request,
        ClaimsPrincipal user,
        AppDbContext db,
        BillingDbContext billing,
        Entitlements entitlements,
        PlanCatalog plans,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (plans.Find(request.PlanId) is not { } plan)
        {
            return UnknownPlan(plans);
        }

        if (!await db.Organizations.AnyAsync(organization => organization.Id == id, cancellationToken))
        {
            return TypedResults.NotFound();
        }

        var subscription = await billing.Subscriptions.FirstOrDefaultAsync(item => item.OrganizationId == id, cancellationToken);
        if (subscription is { Provider: not null, IsActive: true })
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Billed by a provider", detail: "This organization pays through a payment provider. Cancel that subscription first.");
        }

        if (subscription is null)
        {
            subscription = new Subscription { OrganizationId = id, PlanId = plan.Id };
            billing.Subscriptions.Add(subscription);
        }

        subscription.PlanId = plan.Id;
        subscription.Status = SubscriptionStatus.Active;
        subscription.Provider = null;
        subscription.ProviderSubscriptionId = null;
        subscription.CurrentPeriodEnd = null;
        subscription.CancelAtPeriodEnd = false;
        subscription.UpdatedAt = time.GetUtcNow();
        subscription.UpdatedBy = user.GetUserId();
        try
        {
            await billing.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            return Changed();
        }

        return TypedResults.Ok(await ResponseAsync(id, billing, entitlements, plans, cancellationToken));
    }

    private static async Task<BillingResponse> ResponseAsync(
        Guid id,
        BillingDbContext billing,
        Entitlements entitlements,
        PlanCatalog plans,
        CancellationToken cancellationToken)
    {
        var subscription = await billing.Subscriptions.AsNoTracking().FirstOrDefaultAsync(item => item.OrganizationId == id, cancellationToken);
        var plan = Entitlements.EffectivePlan(subscription, plans);
        var used = await entitlements.UsageAsync(id, cancellationToken);
        var usage = Meters.All.Select(meter => new UsageResponse(
            meter, used.GetValueOrDefault(meter), plan.LimitFor(meter), Monthly: Meters.Monthly.Contains(meter, StringComparer.Ordinal)));
        return new BillingResponse(
            ToResponse(plan),
            subscription is null ? "active" : StatusName(subscription.Status),
            subscription?.Provider,
            subscription?.CurrentPeriodEnd,
            subscription?.CancelAtPeriodEnd ?? false,
            [.. usage]);
    }

    private static PlanResponse ToResponse(Plan plan) => new(
        plan.Id, plan.Name, plan.Features, plan.Limits, plan.Purchasable, plan.Price is { } price ? new PriceResponse(price.Amount, price.Currency, price.PerMember) : null);

    private static string StatusName(SubscriptionStatus status) => status switch
    {
        SubscriptionStatus.PastDue => "past_due",
        _ => status.ToString().ToLowerInvariant(),
    };

    private static ValidationProblem UnknownPlan(PlanCatalog plans) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [nameof(AssignPlanRequest.PlanId)] = [$"PlanId must be one of: {string.Join(", ", plans.All.Select(plan => plan.Id))}."],
        });

    private static ProblemHttpResult Changed() =>
        TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Subscription changed", detail: "The subscription changed at the same time. Read it and try again.");
}

/// <summary>Names the first problem in <c>Billing:Plans</c>, so a typo fails at startup with a reason.</summary>
internal sealed class BillingOptionsValidator : IValidateOptions<BillingOptions>
{
    public ValidateOptionsResult Validate(string? name, BillingOptions options) =>
        BillingOptions.AreValid(options, out var error) ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(error);
}
