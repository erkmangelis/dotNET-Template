using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace Acme.Notes.Api.Features.Tenancy;

/// <summary>
/// One organization's history: every audit entry whose record belongs to it, newest first.
/// </summary>
internal sealed class OrganizationAuditLog(AppDbContext db)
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
        return await PageAsync(db, organizationId, from, to, page, pageSize, cancellationToken);
    }

    /// <summary>Every entry of the organization, oldest first, read as it is written out (an export).</summary>
    public async IAsyncEnumerable<AuditEntry> AllAsync(Guid organizationId, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var entry in Oldest(db, organizationId).AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            yield return entry;
        }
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
