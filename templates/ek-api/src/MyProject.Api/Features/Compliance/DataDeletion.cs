using System.Reflection;
#if (UseIdentity)
using Microsoft.AspNetCore.Identity;
#endif
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Options;

namespace MyProject.Api.Features.Compliance;

/// <summary>
/// A feature's part in an organization's export and deletion, for data that is not a tenant-owned
/// table of <see cref="AppDbContext"/> (those are handled by themselves): stored objects, another
/// context's rows. Runs in a scope that entered the organization.
/// </summary>
internal interface IOrganizationData
{
    /// <summary>Why the organization cannot be deleted yet, such as a subscription still being billed; null when it can.</summary>
    Task<string?> DeletionBlockerAsync(Guid organizationId, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    Task ExportAsync(Guid organizationId, ExportArchive archive, CancellationToken cancellationToken);

    /// <summary>Removes the feature's data for good. Runs before the tables are emptied, and must be safe to repeat.</summary>
    Task EraseAsync(Guid organizationId, CancellationToken cancellationToken);
}

/// <summary>A feature's part in an account's export and deletion, for data kept by user id outside the organizations.</summary>
internal interface IAccountData
{
    Task ExportAsync(string userId, ExportArchive archive, CancellationToken cancellationToken);

    /// <summary>Removes the feature's data for good. Must be safe to repeat.</summary>
    Task EraseAsync(string userId, CancellationToken cancellationToken);
}

/// <summary>
/// Deletion with a grace period. Asking to delete an organization or an account only schedules it
/// (<see cref="ComplianceOptions.DeletionGraceDays"/>); <see cref="ComplianceLoop"/> erases what is due.
/// Erasing is safe to repeat, so an instance that stops halfway, or two instances at once, leave
/// nothing behind. What stays is pseudonymous: audit entries name user ids of accounts that no longer
/// exist, and notes an account wrote in a shared organization belong to the organization.
/// See docs/compliance.md.
/// </summary>
#if (UseTenantDatabases && UseIdentity)
internal sealed partial class DataDeletion(
    AppDbContext db,
    IServiceScopeFactory scopes,
    TenantDatabases databases,
    UserManager<AppUser> users,
    IOptions<ComplianceOptions> options,
    TimeProvider time,
    ILogger<DataDeletion> logger)
#elif (UseTenantDatabases)
internal sealed partial class DataDeletion(
    AppDbContext db,
    IServiceScopeFactory scopes,
    TenantDatabases databases,
    IOptions<ComplianceOptions> options,
    TimeProvider time,
    ILogger<DataDeletion> logger)
#elif (UseIdentity)
internal sealed partial class DataDeletion(
    AppDbContext db,
    IServiceScopeFactory scopes,
    UserManager<AppUser> users,
    IOptions<ComplianceOptions> options,
    TimeProvider time,
    ILogger<DataDeletion> logger)
#else
internal sealed partial class DataDeletion(
    AppDbContext db,
    IServiceScopeFactory scopes,
    IOptions<ComplianceOptions> options,
    TimeProvider time,
    ILogger<DataDeletion> logger)
#endif
{
    private static readonly MethodInfo _eraseTable =
        typeof(DataDeletion).GetMethod(nameof(EraseTableAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>When something asked for now is erased.</summary>
    public DateTimeOffset ScheduledFor => time.GetUtcNow().AddDays(options.Value.DeletionGraceDays);

    /// <summary>Marks the organization for deletion at <see cref="ScheduledFor"/>. The caller saves.</summary>
    public DateTimeOffset Schedule(Organization organization, string requestedBy)
    {
        organization.DeletionScheduledFor = ScheduledFor;
        organization.DeletionRequestedBy = requestedBy;
        return organization.DeletionScheduledFor.Value;
    }

    /// <summary>What stops the organization from being deleted now, or null. Call it on a scope that has not entered an organization.</summary>
    public async Task<string?> DeletionBlockerAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Enter(organizationId);
        foreach (var data in scope.ServiceProvider.GetServices<IOrganizationData>())
        {
            if (await data.DeletionBlockerAsync(organizationId, cancellationToken) is { } blocker)
            {
                return blocker;
            }
        }

        return null;
    }

    /// <summary>One run at a time in this process: the cleanup loop and a run started by hand would otherwise erase the same rows side by side.</summary>
    private static readonly SemaphoreSlim _oneRun = new(1, 1);

    /// <summary>
    /// Erases every organization and account whose time has come by <paramref name="now"/>. One that
    /// fails is logged and tried again next run. A run started while another is going waits for it.
    /// </summary>
    public async Task<(int Organizations, int Accounts)> RunDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await _oneRun.WaitAsync(cancellationToken);
        try
        {
            return await RunDueOnceAsync(now, cancellationToken);
        }
        finally
        {
            _oneRun.Release();
        }
    }

    private async Task<(int Organizations, int Accounts)> RunDueOnceAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var organizations = await db.Organizations.AsNoTracking()
            .Where(organization => organization.DeletionScheduledFor != null && organization.DeletionScheduledFor <= now)
            .Select(organization => organization.Id)
            .ToListAsync(cancellationToken);
        var erasedOrganizations = 0;
        foreach (var organizationId in organizations)
        {
            try
            {
                await EraseOrganizationAsync(organizationId, cancellationToken);
                erasedOrganizations++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogOrganizationFailed(logger, organizationId, exception);
            }
        }

        var accounts = await db.AccountDeletions.AsNoTracking()
            .Where(deletion => deletion.ScheduledFor <= now)
            .Select(deletion => deletion.UserId)
            .ToListAsync(cancellationToken);
        var erasedAccounts = 0;
        foreach (var userId in accounts)
        {
            try
            {
                await EraseAccountAsync(userId, cancellationToken);
                erasedAccounts++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogAccountFailed(logger, userId, exception);
            }
        }

        return (erasedOrganizations, erasedAccounts);
    }

    /// <summary>
    /// Removes the organization and everything it owns: each feature's data, every tenant-owned row,
    /// its history, its members and invitations. What remains is one audit entry saying it was deleted.
    /// </summary>
    public async Task EraseOrganizationAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var found = await db.Organizations.AsNoTracking()
            .Where(organization => organization.Id == organizationId)
            .Select(organization => new { organization.DatabaseName })
            .FirstOrDefaultAsync(cancellationToken);
        if (found is null)
        {
            return;
        }

        await using (var scope = scopes.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().Enter(organizationId);
            foreach (var data in scope.ServiceProvider.GetServices<IOrganizationData>())
            {
                await data.EraseAsync(organizationId, cancellationToken);
            }
#if (UseTenantDatabases)

            if (found.DatabaseName is null)
            {
                await EraseTablesAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), organizationId, cancellationToken);
            }
#else

            await EraseTablesAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), organizationId, cancellationToken);
#endif
        }
#if (UseTenantDatabases)

        if (found.DatabaseName is { } name)
        {
            // Its own database holds nothing else: drop it whole.
            await databases.DropAsync(organizationId, new TenantDatabase(name), cancellationToken);
        }
#endif

        // The organization's own history, in the main database: renames, settings, members.
        await db.AuditEntries.Where(entry => entry.OrganizationId == organizationId).ExecuteDeleteAsync(cancellationToken);
        var organization = await db.Organizations.FirstOrDefaultAsync(organization => organization.Id == organizationId, cancellationToken);
        if (organization is null)
        {
            return;
        }

        // Settings, memberships and invitations go with it (cascade). The audit entry this writes has no values.
        db.Organizations.Remove(organization);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another instance erased it at the same time.
            return;
        }

        LogOrganizationErased(logger, organizationId);
    }

    /// <summary>
    /// Removes the account and what it alone owns: its personal organization, organizations where it
    /// is the only member, its profile, API keys and memberships, and each feature's data. Where it was
    /// the last owner of an organization others still use, the longest-standing admin (or member)
    /// becomes owner, so no organization is left without one.
    /// </summary>
    public async Task EraseAccountAsync(string userId, CancellationToken cancellationToken)
    {
        var memberships = await db.Memberships.AsNoTracking().Where(membership => membership.UserId == userId).ToListAsync(cancellationToken);
        foreach (var membership in memberships)
        {
            var personal = await db.Organizations.AnyAsync(organization => organization.Id == membership.OrganizationId && organization.PersonalOwnerId == userId, cancellationToken);
            var others = await db.Memberships
                .Where(other => other.OrganizationId == membership.OrganizationId && other.UserId != userId)
                .OrderBy(other => other.JoinedAt).ThenBy(other => other.UserId)
                .ToListAsync(cancellationToken);
            if (personal || others.Count == 0)
            {
                await EraseOrganizationAsync(membership.OrganizationId, cancellationToken);
                continue;
            }

            if (membership.Role == OrganizationRoles.Owner && !others.Any(other => other.Role == OrganizationRoles.Owner))
            {
                var heir = others.FirstOrDefault(other => other.Role == OrganizationRoles.Admin) ?? others[0];
                heir.Role = OrganizationRoles.Owner;
                await db.SaveChangesAsync(cancellationToken);
                LogOwnershipPassed(logger, membership.OrganizationId, heir.UserId);
            }
        }

        await using (var scope = scopes.CreateAsyncScope())
        {
            foreach (var data in scope.ServiceProvider.GetServices<IAccountData>())
            {
                await data.EraseAsync(userId, cancellationToken);
            }
        }

        await db.Memberships.Where(membership => membership.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await db.ApiKeys.Where(key => key.OwnerId == userId).ExecuteDeleteAsync(cancellationToken);
        await db.UserProfiles.Where(profile => profile.UserId == userId).ExecuteDeleteAsync(cancellationToken);
#if (UseIdentity)
        if (await users.FindByIdAsync(userId) is { } user)
        {
            var result = await users.DeleteAsync(user);
            if (!result.Succeeded)
            {
                throw new InvalidOperationException($"The account could not be deleted: {string.Join(" ", result.Errors.Select(error => error.Description))}");
            }
        }
#endif

        await db.AccountDeletions.Where(deletion => deletion.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        LogAccountErased(logger, userId);
    }

    /// <summary>Removes audit entries older than <see cref="ComplianceOptions.AuditRetentionDays"/>, when it is set.</summary>
    public async Task<int> TrimAuditAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (options.Value.AuditRetentionDays == 0)
        {
            return 0;
        }

        var before = now.AddDays(-options.Value.AuditRetentionDays);
#if (UseTenantDatabases)
        return (await databases.ForEachDatabaseAsync(
            (services, token) => services.GetRequiredService<AppDbContext>().AuditEntries.Where(entry => entry.OccurredAt < before).ExecuteDeleteAsync(token),
            cancellationToken)).Sum();
#else
        return await db.AuditEntries.Where(entry => entry.OccurredAt < before).ExecuteDeleteAsync(cancellationToken);
#endif
    }

    /// <summary>
    /// Every tenant-owned row of the organization, deleted ones too, and its history, in
    /// <paramref name="context"/>'s database. One transaction: a failure leaves every table as it was,
    /// and the next run starts again from the top.
    /// </summary>
    private static async Task EraseTablesAsync(AppDbContext context, Guid organizationId, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        foreach (var entity in ErasureOrder(DataExport.TenantOwnedTypes(context)))
        {
            await (Task<int>)_eraseTable.MakeGenericMethod(entity.ClrType).Invoke(null, [context, organizationId, cancellationToken])!;
        }

        await context.AuditEntries.Where(entry => entry.OrganizationId == organizationId).ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// The tenant-owned tables in an order the database accepts: a table whose foreign key points at
    /// another tenant-owned table is emptied before that table, whatever the delete behaviour of the
    /// key (EF Core makes optional relationships NoAction, which refuses the principal's delete).
    /// Tables that do not depend on each other keep name order. A cycle of required keys between
    /// tables cannot be emptied one table at a time; those tables come last in name order, and the
    /// database decides (set one of the keys to Cascade or SetNull).
    /// </summary>
    internal static IReadOnlyList<IEntityType> ErasureOrder(IEnumerable<IEntityType> tenantOwned)
    {
        var tables = tenantOwned.ToList();
        var remaining = new HashSet<IEntityType>(tables);
        var order = new List<IEntityType>(tables.Count);
        while (remaining.Count > 0)
        {
            // A table is ready once no other table still waiting points at it.
            var ready = remaining
                .Where(principal => !remaining.Any(dependent => dependent != principal && PointsAt(dependent, principal)))
                .OrderBy(entity => entity.ClrType.Name, StringComparer.Ordinal)
                .ToList();
            if (ready.Count == 0)
            {
                order.AddRange(remaining.OrderBy(entity => entity.ClrType.Name, StringComparer.Ordinal));
                break;
            }

            order.AddRange(ready);
            remaining.ExceptWith(ready);
        }

        return order;
    }

    private static bool PointsAt(IEntityType dependent, IEntityType principal) =>
        dependent.GetForeignKeys().Any(key => key.PrincipalEntityType.GetRootType() == principal.GetRootType());

    /// <summary>
    /// A bulk delete, past every query filter so soft-deleted rows go too, and with the organization
    /// named by hand: without the filters nothing else would keep other organizations' rows out.
    /// </summary>
    private static Task<int> EraseTableAsync<TEntity>(AppDbContext context, Guid organizationId, CancellationToken cancellationToken)
        where TEntity : class, ITenantOwned =>
        context.Set<TEntity>().IgnoreQueryFilters().Where(row => row.OrganizationId == organizationId).ExecuteDeleteAsync(cancellationToken);

    [LoggerMessage(Level = LogLevel.Information, Message = "Erased organization {OrganizationId} and its data")]
    private static partial void LogOrganizationErased(ILogger logger, Guid organizationId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Erased account {UserId} and its data")]
    private static partial void LogAccountErased(ILogger logger, string userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Organization {OrganizationId} lost its last owner to an account deletion; {UserId} is its owner now")]
    private static partial void LogOwnershipPassed(ILogger logger, Guid organizationId, string userId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not erase organization {OrganizationId}; the next cleanup run tries again")]
    private static partial void LogOrganizationFailed(ILogger logger, Guid organizationId, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not erase account {UserId}; the next cleanup run tries again")]
    private static partial void LogAccountFailed(ILogger logger, string userId, Exception exception);
}

/// <summary>
/// Runs every <see cref="ComplianceOptions.CleanupIntervalMinutes"/>: erases deletions that are due,
/// expires approval requests nobody decided and trims the audit history. Each step is safe to repeat,
/// so every instance may run it.
/// </summary>
internal sealed partial class ComplianceLoop(IServiceScopeFactory scopes, IOptions<ComplianceOptions> options, TimeProvider time, ILogger<ComplianceLoop> logger)
    : ScopedBackgroundLoop(scopes, time, logger)
{
    protected override string Name => "compliance cleanup";

    protected override TimeSpan Interval => TimeSpan.FromMinutes(options.Value.CleanupIntervalMinutes);

    protected override async Task RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        var deletion = services.GetRequiredService<DataDeletion>();
        var (organizations, accounts) = await deletion.RunDueAsync(now, cancellationToken);
        var approvals = await services.GetRequiredService<ApprovalWorkflow>().ExpireAsync(now, cancellationToken);
        var audit = await deletion.TrimAuditAsync(now, cancellationToken);
        if (organizations + accounts + approvals + audit > 0)
        {
            LogCleaned(logger, organizations, accounts, approvals, audit);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Compliance cleanup erased {Organizations} organizations and {Accounts} accounts, expired {Approvals} approval requests and removed {AuditEntries} old audit entries")]
    private static partial void LogCleaned(ILogger logger, int organizations, int accounts, int approvals, int auditEntries);
}
