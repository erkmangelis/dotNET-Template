using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MyProject.Api.Features.Billing;

#if (UseBillingProvider)
public sealed record CheckoutRequest
{
    /// <summary>The plan to subscribe to, one that can be bought (see GET /v1/billing/plans).</summary>
    [Required]
    [StringLength(Subscription.PlanIdMaxLength)]
    public string PlanId { get; init; } = string.Empty;
#if (UseIyzico)

    /// <summary>The customer iyzico bills. iyzico requires all of it for a subscription.</summary>
    [Required]
    public IyzicoCustomer? Customer { get; init; }
#endif
}

#if (UseIyzico)
/// <summary>The person or company iyzico bills, as its subscription API requires.</summary>
public sealed record IyzicoCustomer
{
    [Required]
    [StringLength(100)]
    public string Name { get; init; } = string.Empty;

    [Required]
    [StringLength(100)]
    public string Surname { get; init; } = string.Empty;

    [Required]
    [EmailAddress]
    [StringLength(256)]
    public string Email { get; init; } = string.Empty;

    /// <summary>A mobile number in E.164 form, such as +905555555555.</summary>
    [Required]
    [RegularExpression(@"^\+[1-9][0-9]{7,14}$")]
    public string GsmNumber { get; init; } = string.Empty;

    /// <summary>The Turkish identity number (TCKN), or for others what iyzico accepts in its place.</summary>
    [Required]
    [StringLength(20, MinimumLength = 5)]
    public string IdentityNumber { get; init; } = string.Empty;

    [Required]
    [StringLength(500)]
    public string Address { get; init; } = string.Empty;

    [Required]
    [StringLength(100)]
    public string City { get; init; } = string.Empty;

    [Required]
    [StringLength(100)]
    public string Country { get; init; } = string.Empty;

    [StringLength(20)]
    public string? ZipCode { get; init; }
}

/// <summary>A started iyzico checkout. Put <paramref name="CheckoutFormContent"/> in the page inside <c>&lt;div id="iyzipay-checkout-form"&gt;</c>.</summary>
/// <param name="Token">The checkout form's token.</param>
/// <param name="CheckoutFormContent">The HTML and script that draw iyzico's form.</param>
public sealed record CheckoutResponse(string Token, string CheckoutFormContent);
#else
/// <summary>A started Stripe Checkout.</summary>
/// <param name="Url">Send the customer here to pay. They come back to Billing:Stripe:SuccessUrl.</param>
public sealed record CheckoutResponse(string Url);

/// <param name="Url">The Stripe customer portal, where the customer manages cards, invoices, the plan and cancelling.</param>
public sealed record PortalResponse(string Url);
#endif

#endif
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
public sealed record PlanResponse(string Id, string Name, IReadOnlyList<string> Features, IReadOnlyDictionary<string, long> Limits, bool Purchasable);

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
#if (UseBillingProvider)
    /// <summary>The largest webhook body read; providers' events are a few kilobytes.</summary>
    private const int MaxWebhookBytes = 256 * 1024;

#endif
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
#if (UseStripe)
        // Retrying a POST could start two checkouts, so only reads are retried (the default).
        services.AddOutboundClient<StripeBilling, StripeBilling>(StripeBilling.ClientName, StripeBilling.ApiHost);
        services.AddTransient<IBillingProvider>(provider => provider.GetRequiredService<StripeBilling>());
        services.AddScoped<SubscriptionSync>();
#elif (UseIyzico)
        services.AddOutboundClient<IyzicoBilling, IyzicoBilling>(IyzicoBilling.ClientName, IyzicoBilling.ApiHosts);
        services.AddTransient<IBillingProvider>(provider => provider.GetRequiredService<IyzicoBilling>());
        services.AddScoped<SubscriptionSync>();
#endif
        return builder;
    }

    public static IEndpointRouteBuilder MapBillingEndpoints(this IEndpointRouteBuilder routes)
    {
        var billing = routes.MapGroup("/billing").WithTags("Billing");
        // For a pricing page, before anyone signs in.
        billing.MapGet("/plans", ListPlans).AllowAnonymous().WithName("ListPlans").WithSummary("List the plans");
#if (UseBillingProvider)
        // Providers prove who they are with the signature, not with a sign-in.
        billing.MapPost("/webhooks/{provider}", ReceiveWebhookAsync).AllowAnonymous().ExcludeFromDescription().WithName("ReceiveBillingWebhook");
#endif
#if (UseIyzico)
        // The customer's browser, posted back by iyzico's checkout form. The token is checked with iyzico.
        billing.MapPost("/iyzico/callback", CompleteIyzicoCheckoutAsync).AllowAnonymous().ExcludeFromDescription().WithName("CompleteIyzicoCheckout");
#endif

        var organization = routes.MapGroup("/organizations/{id:guid}/billing").WithTags("Billing").RequireAuthorization();
        organization.MapGet("/", GetAsync).WithName("GetBilling").WithSummary("Get an organization's plan, subscription and usage");
#if (UseBillingProvider && UseImpersonation)
        // Support signed in as a member never spends the customer's money.
        organization.MapPost("/checkout", CheckoutAsync).NotWhileImpersonating().WithName("StartCheckout").WithSummary("Start paying for a plan (owners)");
        organization.MapPost("/cancel", CancelAsync).NotWhileImpersonating().WithName("CancelSubscription").WithSummary("Stop the subscription renewing (owners)");
#elif (UseBillingProvider)
        organization.MapPost("/checkout", CheckoutAsync).WithName("StartCheckout").WithSummary("Start paying for a plan (owners)");
        organization.MapPost("/cancel", CancelAsync).WithName("CancelSubscription").WithSummary("Stop the subscription renewing (owners)");
#endif
#if (UseStripe && UseImpersonation)
        organization.MapPost("/portal", PortalAsync).NotWhileImpersonating().WithName("OpenBillingPortal").WithSummary("Get a link to Stripe's customer portal (owners)");
#elif (UseStripe)
        organization.MapPost("/portal", PortalAsync).WithName("OpenBillingPortal").WithSummary("Get a link to Stripe's customer portal (owners)");
#endif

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

        return TypedResults.Ok(await ResponseAsync(id, db, billing, entitlements, plans, time, cancellationToken));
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

        return TypedResults.Ok(await ResponseAsync(id, db, billing, entitlements, plans, time, cancellationToken));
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

        return TypedResults.Ok(await ResponseAsync(id, db, billing, entitlements, plans, time, cancellationToken));
    }
#if (UseBillingProvider)

    private static async Task<Results<Ok<CheckoutResponse>, NotFound, ProblemHttpResult, ValidationProblem>> CheckoutAsync(
        Guid id,
        CheckoutRequest request,
        ClaimsPrincipal user,
        OrganizationDirectory directory,
        BillingDbContext billing,
        PlanCatalog plans,
        IBillingProvider provider,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (plans.Find(request.PlanId) is not { Purchasable: true } plan || plans.PriceFor(plan) is not { } price)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                [nameof(request.PlanId)] = [$"PlanId must be one of: {string.Join(", ", plans.All.Where(plan => plan.Purchasable).Select(plan => plan.Id))}."],
            });
        }

        var userId = user.GetUserId();
        if (await directory.FindMembershipAsync(id, userId, cancellationToken) is not { } membership)
        {
            return TypedResults.NotFound();
        }

        if (membership.Role != OrganizationRoles.Owner)
        {
            return OwnersOnly();
        }

        if (!provider.IsConfigured)
        {
            return NotConfigured();
        }

        var subscription = await billing.Subscriptions.AsNoTracking().FirstOrDefaultAsync(item => item.OrganizationId == id, cancellationToken);
        if (subscription is { Provider: not null, IsActive: true })
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Already subscribed", detail: "This organization already has a subscription. Change or cancel it instead.");
        }

        CheckoutStarted started;
        try
        {
            started = await provider.StartCheckoutAsync(new CheckoutStart(id, plan, price, subscription?.CustomerId, request), cancellationToken);
        }
        catch (BillingProviderException)
        {
            return ProviderFailed();
        }

        billing.Checkouts.Add(new CheckoutSession
        {
            Provider = provider.Name,
            Id = started.SessionId,
            OrganizationId = id,
            PlanId = plan.Id,
            StartedBy = userId,
            StartedAt = time.GetUtcNow(),
        });
        await billing.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(started.Response);
    }

    private static async Task<Results<Ok<BillingResponse>, NotFound, ProblemHttpResult>> CancelAsync(
        Guid id,
        ClaimsPrincipal user,
        OrganizationDirectory directory,
        AppDbContext db,
        BillingDbContext billing,
        Entitlements entitlements,
        PlanCatalog plans,
        IBillingProvider provider,
        SubscriptionSync sync,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (await directory.FindMembershipAsync(id, user.GetUserId(), cancellationToken) is not { } membership)
        {
            return TypedResults.NotFound();
        }

        if (membership.Role != OrganizationRoles.Owner)
        {
            return OwnersOnly();
        }

        var subscription = await billing.Subscriptions.AsNoTracking().FirstOrDefaultAsync(item => item.OrganizationId == id, cancellationToken);
        if (subscription is not { Provider: not null, IsActive: true, ProviderSubscriptionId: not null })
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "No subscription", detail: "This organization has no subscription to cancel.");
        }

        if (!provider.IsConfigured)
        {
            return NotConfigured();
        }

        try
        {
            await provider.CancelAsync(subscription, cancellationToken);
            // Read it back rather than guess what cancelling did; the webhook that follows changes nothing more.
            if (await provider.FindSubscriptionAsync(subscription.ProviderSubscriptionId, cancellationToken) is { } reported)
            {
                await sync.ApplyAsync(reported, id, cancellationToken);
                await billing.SaveChangesAsync(cancellationToken);
            }
        }
        catch (BillingProviderException)
        {
            return ProviderFailed();
        }

        return TypedResults.Ok(await ResponseAsync(id, db, billing, entitlements, plans, time, cancellationToken));
    }

    /// <summary>
    /// A provider's webhook. Each one only says that a subscription changed: the subscription is read
    /// back from the provider and its state written here, so webhooks that arrive late or out of order
    /// cannot leave an old state behind. A failure answers 500, and the provider sends it again.
    /// </summary>
    private static async Task<Results<Ok, NotFound, ProblemHttpResult>> ReceiveWebhookAsync(
        string provider,
        HttpRequest request,
        IBillingProvider billingProvider,
        BillingDbContext billing,
        SubscriptionSync sync,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(provider, billingProvider.Name, StringComparison.OrdinalIgnoreCase) || !billingProvider.IsConfigured)
        {
            return TypedResults.NotFound();
        }

        if (request.ContentLength > MaxWebhookBytes)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "Webhook too large");
        }

        // Read one byte more than allowed, so a body without a Content-Length cannot be any bigger.
        var body = new byte[MaxWebhookBytes + 1];
        var length = await request.Body.ReadAtLeastAsync(body, body.Length, throwOnEndOfStream: false, cancellationToken);
        if (length > MaxWebhookBytes)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "Webhook too large");
        }

        body = body[..length];
        BillingNotification? notification;
        try
        {
            notification = billingProvider.ReadWebhook(request.Headers, body);
        }
        catch (System.Text.Json.JsonException)
        {
            notification = null;
        }

        if (notification is null)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Webhook not verified", detail: "The signature does not match the body.");
        }

        if (await billing.Events.AnyAsync(item => item.Provider == billingProvider.Name && item.EventId == notification.EventId, cancellationToken))
        {
            return TypedResults.Ok();
        }

        if (notification.SubscriptionId is { } subscriptionId)
        {
            var reported = await billingProvider.FindSubscriptionAsync(subscriptionId, cancellationToken);
            if (reported is not null && !await sync.ApplyAsync(reported, organizationId: null, cancellationToken))
            {
                // Its checkout has not come back yet; the provider sends the webhook again later.
                return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Unknown subscription", detail: "No organization has this subscription yet.");
            }
        }

        billing.Events.Add(new BillingEvent { Provider = billingProvider.Name, EventId = notification.EventId, Type = notification.Type, ReceivedAt = time.GetUtcNow() });
        try
        {
            // The change and the record of the event commit together: a retry either finds both or neither.
            await billing.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            // The same event twice at once; the other request applied it.
        }

        return TypedResults.Ok();
    }
#endif
#if (UseStripe)

    private static async Task<Results<Ok<PortalResponse>, NotFound, ProblemHttpResult>> PortalAsync(
        Guid id,
        ClaimsPrincipal user,
        OrganizationDirectory directory,
        BillingDbContext billing,
        StripeBilling stripe,
        CancellationToken cancellationToken)
    {
        if (await directory.FindMembershipAsync(id, user.GetUserId(), cancellationToken) is not { } membership)
        {
            return TypedResults.NotFound();
        }

        if (membership.Role != OrganizationRoles.Owner)
        {
            return OwnersOnly();
        }

        if (!stripe.IsConfigured)
        {
            return NotConfigured();
        }

        var customer = await billing.Subscriptions.AsNoTracking()
            .Where(item => item.OrganizationId == id && item.Provider == StripeBilling.ClientName)
            .Select(item => item.CustomerId)
            .FirstOrDefaultAsync(cancellationToken);
        if (customer is null)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "No billing account", detail: "This organization has not subscribed yet.");
        }

        try
        {
            return TypedResults.Ok(new PortalResponse(await stripe.PortalUrlAsync(customer, cancellationToken)));
        }
        catch (BillingProviderException)
        {
            return ProviderFailed();
        }
    }
#endif
#if (UseIyzico)

    /// <summary>
    /// Where iyzico's checkout form posts the customer back. The token in the form is only a pointer:
    /// the result is read from iyzico with it, and it must belong to a checkout this app started.
    /// </summary>
    private static async Task<RedirectHttpResult> CompleteIyzicoCheckoutAsync(
        HttpRequest request,
        BillingDbContext billing,
        IyzicoBilling iyzico,
        SubscriptionSync sync,
        IOptions<BillingOptions> options,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var returnUrl = options.Value.Iyzico.ReturnUrl;
        var separator = returnUrl.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        var failed = TypedResults.Redirect($"{returnUrl}{separator}status=failure");
        if (!request.HasFormContentType || (await request.ReadFormAsync(cancellationToken))["token"].ToString() is not { Length: > 0 } token)
        {
            return failed;
        }

        var checkout = await billing.Checkouts.FirstOrDefaultAsync(item => item.Provider == IyzicoBilling.ClientName && item.Id == token, cancellationToken);
        if (checkout is null || !iyzico.IsConfigured)
        {
            return failed;
        }

        try
        {
            var reported = await iyzico.CompleteCheckoutAsync(token, cancellationToken);
            await sync.ApplyAsync(reported, checkout.OrganizationId, cancellationToken);
        }
        catch (BillingProviderException)
        {
            return failed;
        }

        checkout.CompletedAt ??= time.GetUtcNow();
        await billing.SaveChangesAsync(cancellationToken);
        return TypedResults.Redirect($"{returnUrl}{separator}status=success");
    }
#endif

    private static async Task<BillingResponse> ResponseAsync(
        Guid id,
        AppDbContext db,
        BillingDbContext billing,
        Entitlements entitlements,
        PlanCatalog plans,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var subscription = await billing.Subscriptions.AsNoTracking().FirstOrDefaultAsync(item => item.OrganizationId == id, cancellationToken);
        var plan = Entitlements.EffectivePlan(subscription, plans);
        var monthly = await entitlements.MonthlyUsageAsync(id, cancellationToken);
        var seats = await SeatsUsedAsync(db, id, time.GetUtcNow(), cancellationToken);
        var usage = Meters.All.Select(meter => Meters.Monthly.Contains(meter, StringComparer.Ordinal)
            ? new UsageResponse(meter, monthly.GetValueOrDefault(meter), plan.LimitFor(meter), Monthly: true)
            : new UsageResponse(meter, seats, plan.LimitFor(meter), Monthly: false));
        return new BillingResponse(
            ToResponse(plan),
            subscription is null ? "active" : StatusName(subscription.Status),
            subscription?.Provider,
            subscription?.CurrentPeriodEnd,
            subscription?.CancelAtPeriodEnd ?? false,
            [.. usage]);
    }

    private static PlanResponse ToResponse(Plan plan) => new(plan.Id, plan.Name, plan.Features, plan.Limits, plan.Purchasable);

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
#if (UseBillingProvider)

    private static ProblemHttpResult OwnersOnly() =>
        TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Owners only", detail: "Only the organization's owners manage its billing.");

    private static ProblemHttpResult NotConfigured() =>
        TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Billing not configured", detail: "The payment provider's keys are not configured.");

    private static ProblemHttpResult ProviderFailed() =>
        TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway, title: "Billing provider unavailable", detail: "The payment provider could not complete the request. Try again later.");
#endif
}

/// <summary>Names the first problem in <c>Billing:Plans</c>, so a typo fails at startup with a reason.</summary>
internal sealed class BillingOptionsValidator : IValidateOptions<BillingOptions>
{
    public ValidateOptionsResult Validate(string? name, BillingOptions options) =>
        BillingOptions.AreValid(options, out var error) ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(error);
}
