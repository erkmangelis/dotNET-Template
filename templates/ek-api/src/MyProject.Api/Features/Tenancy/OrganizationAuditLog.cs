using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace MyProject.Api.Features.Tenancy;

/// <summary>
/// One organization's history: every audit entry whose record belongs to it, newest first.
#if (UseTenantDatabases)
/// Changes to the organization itself, its settings and members are written in the main database,
/// and changes to its data in its own database, so a page is read from both and merged.
#endif
/// </summary>
#if (UseTenantDatabases)
internal sealed class OrganizationAuditLog(AppDbContext db, TenantDatabases databases, IServiceScopeFactory scopes)
#else
internal sealed class OrganizationAuditLog(AppDbContext db)
#endif
{
    /// <summary>
    /// How deep paging may go. Deeper history is read by narrowing <c>from</c> and <c>to</c>: each page
    /// reads every entry before it, which is cheap near the top and slow deep down.
    /// </summary>
    public const int MaxDepth = 10_000;

    /// <summary>
    /// A page of the organization's entries between <paramref name="from"/> and <paramref name="to"/>.
    /// Call it on a scope that has not entered an organization.
    /// </summary>
    public async Task<PagedResult<AuditEntry>> ListAsync(
        Guid organizationId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
#if (UseTenantDatabases)
        if (await databases.ForOrganizationAsync(organizationId, cancellationToken) is not { Name: not null })
        {
            return await PageAsync(db, organizationId, from, to, page, pageSize, cancellationToken);
        }

        // The newest page × size entries of each database hold the page, whichever way they interleave.
        var depth = page * pageSize;
        var main = await PageAsync(db, organizationId, from, to, 1, depth, cancellationToken);
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Enter(organizationId);
        var own = await PageAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), organizationId, from, to, 1, depth, cancellationToken);
        var items = main.Items.Concat(own.Items)
            .OrderByDescending(entry => entry.OccurredAt).ThenByDescending(entry => entry.Id)
            .Skip(Paging.Skip(page, pageSize))
            .Take(pageSize)
            .ToList();
        return new PagedResult<AuditEntry>(items, page, pageSize, main.TotalCount + own.TotalCount);
#else
        return await PageAsync(db, organizationId, from, to, page, pageSize, cancellationToken);
#endif
    }

    /// <summary>Every entry of the organization, oldest first, read as it is written out (an export).</summary>
    public async IAsyncEnumerable<AuditEntry> AllAsync(Guid organizationId, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var entry in Oldest(db, organizationId).AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            yield return entry;
        }
#if (UseTenantDatabases)

        if (await databases.ForOrganizationAsync(organizationId, cancellationToken) is { Name: not null })
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<TenantContext>().Enter(organizationId);
            await foreach (var entry in Oldest(scope.ServiceProvider.GetRequiredService<AppDbContext>(), organizationId).AsAsyncEnumerable().WithCancellation(cancellationToken))
            {
                yield return entry;
            }
        }
#endif
    }

    private static IQueryable<AuditEntry> Oldest(AppDbContext context, Guid organizationId) =>
        context.AuditEntries.AsNoTracking()
            .Where(entry => entry.OrganizationId == organizationId)
            .OrderBy(entry => entry.OccurredAt).ThenBy(entry => entry.Id);

    private static async Task<PagedResult<AuditEntry>> PageAsync(
        AppDbContext context,
        Guid organizationId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var entries = context.AuditEntries.AsNoTracking().Where(entry => entry.OrganizationId == organizationId);
        if (from is { } start)
        {
            entries = entries.Where(entry => entry.OccurredAt >= start);
        }

        if (to is { } end)
        {
            entries = entries.Where(entry => entry.OccurredAt < end);
        }

        var total = await entries.LongCountAsync(cancellationToken);
        var items = await entries
            .OrderByDescending(entry => entry.OccurredAt).ThenByDescending(entry => entry.Id)
            .Skip(Paging.Skip(page, pageSize))
            .Take(pageSize)
            .ToListAsync(cancellationToken);
        return new PagedResult<AuditEntry>(items, page, pageSize, total);
    }
}
