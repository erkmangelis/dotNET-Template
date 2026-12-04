using Microsoft.EntityFrameworkCore;

namespace Acme.Notes.Api.Features.Compliance;

/// <summary>
/// The organization's subscription and usage, kept in the main database. An organization a payment
/// provider still bills is not deleted: its owners cancel first, so nobody pays for data that is gone.
/// </summary>
internal sealed class BillingData(BillingDbContext billing) : IOrganizationData
{
    public async Task<string?> DeletionBlockerAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var subscription = await billing.Subscriptions.AsNoTracking().FirstOrDefaultAsync(subscription => subscription.OrganizationId == organizationId, cancellationToken);
        return subscription is { Provider: not null, IsActive: true, CancelAtPeriodEnd: false }
            ? "A payment provider still bills this organization. Cancel its subscription first."
            : null;
    }

    public async Task ExportAsync(Guid organizationId, ExportArchive archive, CancellationToken cancellationToken)
    {
        var subscription = await billing.Subscriptions.AsNoTracking().FirstOrDefaultAsync(subscription => subscription.OrganizationId == organizationId, cancellationToken);
        var usage = await billing.Usage.AsNoTracking()
            .Where(counter => counter.OrganizationId == organizationId)
            .OrderBy(counter => counter.PeriodStart).ThenBy(counter => counter.Meter)
            .Select(counter => new ExportedUsage(counter.Meter, counter.PeriodStart, counter.Quantity))
            .ToListAsync(cancellationToken);
        await archive.WriteJsonAsync(
            "billing.json",
            new BillingExport(
                subscription is null ? null : new ExportedSubscription(subscription.PlanId, subscription.Status.ToString(), subscription.Provider, subscription.CurrentPeriodEnd, subscription.CancelAtPeriodEnd),
                usage),
            cancellationToken);
    }

    public async Task EraseAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await billing.Usage.Where(counter => counter.OrganizationId == organizationId).ExecuteDeleteAsync(cancellationToken);
        await billing.Checkouts.Where(checkout => checkout.OrganizationId == organizationId).ExecuteDeleteAsync(cancellationToken);
        await billing.Subscriptions.Where(subscription => subscription.OrganizationId == organizationId).ExecuteDeleteAsync(cancellationToken);
    }
}

public sealed record ExportedSubscription(string PlanId, string Status, string? Provider, DateTimeOffset? CurrentPeriodEnd, bool CancelAtPeriodEnd);

public sealed record ExportedUsage(string Meter, DateOnly PeriodStart, long Quantity);

/// <summary><c>billing.json</c> in an organization's export.</summary>
public sealed record BillingExport(ExportedSubscription? Subscription, IReadOnlyList<ExportedUsage> Usage);
