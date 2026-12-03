using Microsoft.EntityFrameworkCore;

namespace Acme.Notes.Api.Features.Billing;

/// <summary>What starting a checkout needs.</summary>
/// <param name="OrganizationId">The organization that will be billed.</param>
/// <param name="Plan">The plan being bought.</param>
/// <param name="Price">The provider's price for the plan.</param>
/// <param name="CustomerId">The organization's customer at the provider from an earlier subscription, if any.</param>
/// <param name="Request">What the caller sent.</param>
internal sealed record CheckoutStart(Guid OrganizationId, Plan Plan, string Price, string? CustomerId, CheckoutRequest Request);

/// <summary>A started checkout: the provider's id for it, and what the client shows the customer.</summary>
internal sealed record CheckoutStarted(string SessionId, CheckoutResponse Response);

/// <summary>A verified webhook, reduced to what changed.</summary>
/// <param name="EventId">The provider's id for this notification, the same on every retry of it.</param>
/// <param name="Type">The provider's event type.</param>
/// <param name="SubscriptionId">The subscription to read again, or null for an event this app does not act on.</param>
internal sealed record BillingNotification(string EventId, string? Type, string? SubscriptionId);

/// <summary>A subscription as the provider sees it now.</summary>
/// <param name="Id">The provider's id for it.</param>
/// <param name="OrganizationId">The organization, when the provider carries it (Stripe metadata); null otherwise.</param>
/// <param name="CustomerId">The provider's customer.</param>
/// <param name="Price">The price (Stripe) or pricing plan (iyzico) it bills.</param>
/// <param name="Status">Its state, mapped to this app's.</param>
/// <param name="CurrentPeriodEnd">When the current paid period ends, if the provider says.</param>
/// <param name="CancelAtPeriodEnd">Whether it ends then instead of renewing.</param>
internal sealed record ProviderSubscription(
    string Id,
    Guid? OrganizationId,
    string? CustomerId,
    string? Price,
    SubscriptionStatus Status,
    DateTimeOffset? CurrentPeriodEnd,
    bool CancelAtPeriodEnd);

/// <summary>A payment provider. This app has one; adding a second means a second implementation and a provider column check in each endpoint.</summary>
internal interface IBillingProvider
{
    /// <summary>The name stored with subscriptions and events, such as "stripe".</summary>
    string Name { get; }

    /// <summary>Whether its keys are configured. Without them checkout answers 503 and webhooks are refused.</summary>
    bool IsConfigured { get; }

    Task<CheckoutStarted> StartCheckoutAsync(CheckoutStart checkout, CancellationToken cancellationToken);

    /// <summary>Stops the subscription renewing. The provider's webhook, or a read straight after, reports the result.</summary>
    Task CancelAsync(Subscription subscription, CancellationToken cancellationToken);

    /// <summary>Checks a webhook's signature and reads it. Null when the signature is missing or wrong.</summary>
    BillingNotification? ReadWebhook(IHeaderDictionary headers, byte[] body);

    /// <summary>Reads the subscription from the provider, so the state applied is the newest, whatever order webhooks arrive in.</summary>
    Task<ProviderSubscription?> FindSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken);
}

/// <summary>A provider call that failed. Endpoints answer 502; webhooks answer 500, so the provider sends them again.</summary>
internal sealed class BillingProviderException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Writes what a provider reports about a subscription onto this app's <see cref="Subscription"/> row.</summary>
internal sealed partial class SubscriptionSync(BillingDbContext db, PlanCatalog plans, IBillingProvider provider, TimeProvider time, ILogger<SubscriptionSync> logger)
{
    /// <summary>
    /// Applies <paramref name="reported"/> to its organization's row, without saving. Returns false when
    /// no organization can be found for it yet (a webhook that arrived before checkout finished).
    /// </summary>
    public async Task<bool> ApplyAsync(ProviderSubscription reported, Guid? organizationId, CancellationToken cancellationToken)
    {
        var named = organizationId ?? reported.OrganizationId;
        var subscription = named is { } key
            ? await db.Subscriptions.FirstOrDefaultAsync(item => item.OrganizationId == key, cancellationToken)
            : await db.Subscriptions.FirstOrDefaultAsync(item => item.Provider == provider.Name && item.ProviderSubscriptionId == reported.Id, cancellationToken);
        var organization = named ?? subscription?.OrganizationId;
        if (organization is null)
        {
            return false;
        }

        // A subscription that ended after the organization took out a new one must not undo the new one.
        if (subscription is { IsActive: true, ProviderSubscriptionId: not null } current && current.ProviderSubscriptionId != reported.Id
            && reported.Status is not (SubscriptionStatus.Active or SubscriptionStatus.Trialing or SubscriptionStatus.PastDue))
        {
            LogStaleSubscription(logger, reported.Id, organization.Value);
            return true;
        }

        var plan = plans.ForPrice(reported.Price)
            ?? throw new BillingProviderException($"No plan in Billing:Plans has the price '{reported.Price}' that subscription {reported.Id} bills.");
        if (subscription is null)
        {
            subscription = new Subscription { OrganizationId = organization.Value, PlanId = plan.Id };
            db.Subscriptions.Add(subscription);
        }

        subscription.PlanId = plan.Id;
        subscription.Status = reported.Status;
        subscription.Provider = provider.Name;
        subscription.CustomerId = reported.CustomerId ?? subscription.CustomerId;
        subscription.ProviderSubscriptionId = reported.Id;
        subscription.CurrentPeriodEnd = reported.CurrentPeriodEnd;
        subscription.CancelAtPeriodEnd = reported.CancelAtPeriodEnd;
        subscription.UpdatedAt = time.GetUtcNow();
        subscription.UpdatedBy = null;
        LogApplied(logger, reported.Id, organization.Value, plan.Id, reported.Status);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Subscription {SubscriptionId} of organization {OrganizationId} is {Status} on plan {PlanId}")]
    private static partial void LogApplied(ILogger logger, string subscriptionId, Guid organizationId, string planId, SubscriptionStatus status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Subscription {SubscriptionId} ended after organization {OrganizationId} took out another; kept the newer one")]
    private static partial void LogStaleSubscription(ILogger logger, string subscriptionId, Guid organizationId);
}
