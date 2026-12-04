using Microsoft.EntityFrameworkCore;

namespace MyProject.Api.Features.Compliance;
#if (UseStorage)

/// <summary>Files' content lives in object storage: the export carries it, and deletion removes it before the records go.</summary>
internal sealed class StoredFileData(AppDbContext db, IObjectStorage storage) : IOrganizationData
{
    /// <summary>Each available file as <c>files/&lt;id&gt;</c>; <c>data/StoredFile.json</c> has its name and type.</summary>
    public async Task ExportAsync(Guid organizationId, ExportArchive archive, CancellationToken cancellationToken)
    {
        var files = await db.Files.AsNoTracking()
            .Where(file => file.Status == FileStatus.Available)
            .OrderBy(file => file.CreatedAt)
            .Select(file => file.Id)
            .ToListAsync(cancellationToken);
        foreach (var id in files)
        {
            await using var content = await storage.OpenReadAsync(ObjectKeys.Content(id), cancellationToken);
            if (content is not null)
            {
                await archive.WriteAsync($"files/{id:N}", content, cancellationToken);
            }
        }
    }

    public async Task EraseAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var files = await db.Files.AsNoTracking().Select(file => file.Id).ToListAsync(cancellationToken);
        foreach (var id in files)
        {
            await storage.DeleteAsync(ObjectKeys.Content(id), cancellationToken);
            await storage.DeleteAsync(ObjectKeys.Thumbnail(id), cancellationToken);
        }
    }
}
#endif
#if (UseBilling)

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
#endif
#if (UseNotifications)

/// <summary>A user's notifications, preferences, devices and phone number, kept by user id in the notifications context.</summary>
internal sealed class NotificationData(NotificationsDbContext notifications) : IAccountData
{
    public async Task ExportAsync(string userId, ExportArchive archive, CancellationToken cancellationToken)
    {
        var items = await notifications.Notifications.AsNoTracking()
            .Where(notification => notification.UserId == userId)
            .OrderBy(notification => notification.CreatedAt)
            .Select(notification => new ExportedNotification(notification.Type, notification.Title, notification.Body, notification.Link, notification.CreatedAt, notification.ReadAt))
            .ToListAsync(cancellationToken);
        var preferences = await notifications.Preferences.AsNoTracking()
            .Where(preference => preference.UserId == userId)
            .Select(preference => new ExportedPreference(preference.Type, preference.Channel.ToString(), preference.Enabled))
            .ToListAsync(cancellationToken);
        var devices = await notifications.Devices.AsNoTracking()
            .Where(device => device.UserId == userId)
            .Select(device => new ExportedDevice(device.Platform.ToString(), device.CreatedAt, device.LastSeenAt))
            .ToListAsync(cancellationToken);
        var phone = await notifications.Contacts.AsNoTracking()
            .Where(contact => contact.UserId == userId)
            .Select(contact => contact.PhoneNumber)
            .FirstOrDefaultAsync(cancellationToken);
        await archive.WriteJsonAsync("notifications.json", new NotificationsExport(items, preferences, devices, phone), cancellationToken);
    }

    /// <summary>Deliveries go with their notifications (cascade).</summary>
    public async Task EraseAsync(string userId, CancellationToken cancellationToken)
    {
        await notifications.Notifications.Where(notification => notification.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await notifications.Preferences.Where(preference => preference.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await notifications.Devices.Where(device => device.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await notifications.Contacts.Where(contact => contact.UserId == userId).ExecuteDeleteAsync(cancellationToken);
    }
}

public sealed record ExportedNotification(string Type, string Title, string Body, string? Link, DateTimeOffset CreatedAt, DateTimeOffset? ReadAt);

public sealed record ExportedPreference(string Type, string Channel, bool Enabled);

/// <summary>A device's platform and dates; never its push token.</summary>
public sealed record ExportedDevice(string Platform, DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt);

/// <summary><c>notifications.json</c> in a personal export.</summary>
public sealed record NotificationsExport(
    IReadOnlyList<ExportedNotification> Notifications,
    IReadOnlyList<ExportedPreference> Preferences,
    IReadOnlyList<ExportedDevice> Devices,
    string? PhoneNumber);
#endif
