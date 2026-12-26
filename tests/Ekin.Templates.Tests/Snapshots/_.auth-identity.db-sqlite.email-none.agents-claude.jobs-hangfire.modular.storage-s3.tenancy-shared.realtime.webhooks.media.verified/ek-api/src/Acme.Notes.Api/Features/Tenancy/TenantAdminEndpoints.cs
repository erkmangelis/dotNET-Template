using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Acme.Notes.Api.Features.Tenancy;

public sealed record SuspendOrganizationRequest
{
    /// <summary>Why, in words the organization's members will read.</summary>
    [Required]
    [StringLength(Organization.SuspendedReasonMaxLength, MinimumLength = 1)]
    public string Reason { get; init; } = string.Empty;
}

public sealed record OrganizationDeletionRequest
{
    /// <summary>Why the organization should go, for the admin who approves it.</summary>
    [Required]
    [StringLength(ApprovalRequest.ReasonMaxLength, MinimumLength = 1)]
    public string Reason { get; init; } = string.Empty;
}

/// <summary>An organization as a platform admin sees it.</summary>
/// <param name="Id">The organization.</param>
/// <param name="Name">Its name.</param>
/// <param name="Personal">Whether it is a user's personal organization.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="SuspendedAt">When an admin suspended it, or null.</param>
/// <param name="SuspendedReason">Why, or null.</param>
/// <param name="DeletionScheduledFor">When it is erased, or null when no deletion is pending.</param>
/// <param name="Members">Its members, oldest first.</param>
/// <param name="PendingInvitations">Invitations not yet accepted or expired.</param>
public sealed record OrganizationDetail(
    Guid Id,
    string Name,
    bool Personal,
    DateTimeOffset CreatedAt,
    DateTimeOffset? SuspendedAt,
    string? SuspendedReason,
    DateTimeOffset? DeletionScheduledFor,
    IReadOnlyList<MemberResponse> Members,
    int PendingInvitations);

/// <summary>
/// Running organizations: their history for owners and admins, and for platform admins a closer
/// look, suspension, and deletion that a second admin approves.
/// </summary>
internal static class TenantAdminEndpoints
{
    /// <summary>The organization's history, for its owners and admins. Maps on the <c>/organizations</c> group.</summary>
    public static void MapOrganizationAuditEndpoint(this RouteGroupBuilder organizations) =>
        organizations.MapGet("/{id:guid}/audit", ListAuditAsync)
            .WithName("ListOrganizationAudit")
            .WithSummary("List the organization's audit history, newest first (owners and admins)");

    /// <summary>Maps on the admin <c>/organizations</c> group.</summary>
    public static void MapTenantAdminEndpoints(this RouteGroupBuilder organizations)
    {
        organizations.MapGet("/{id:guid}", GetAsync)
            .RequirePermission(Permissions.OrganizationsRead)
            .WithName("GetOrganizationForAdmin")
            .WithSummary("Get any organization with its members and state");
        organizations.MapGet("/{id:guid}/audit", ListAuditForAdminAsync)
            .RequirePermission(Permissions.AuditRead)
            .WithName("ListOrganizationAuditForAdmin")
            .WithSummary("List any organization's audit history, newest first");
        organizations.MapPut("/{id:guid}/suspension", SuspendAsync)
            .RequirePermission(Permissions.OrganizationsManage)
            .WithName("SuspendOrganization")
            .WithSummary("Suspend an organization: its data is out of reach until the suspension is lifted");
        organizations.MapDelete("/{id:guid}/suspension", ResumeAsync)
            .RequirePermission(Permissions.OrganizationsManage)
            .WithName("LiftOrganizationSuspension")
            .WithSummary("Lift an organization's suspension");
        organizations.MapPost("/{id:guid}/deletion", RequestDeletionAsync)
            .RequirePermission(Permissions.OrganizationsManage)
            .WithName("RequestOrganizationDeletion")
            .WithSummary("Ask for an organization's deletion; another admin approves it under /admin/approvals");
    }

    private static async Task<Results<Ok<PagedResult<AdminAuditEntryResponse>>, NotFound, ProblemHttpResult, ValidationProblem>> ListAuditAsync(
        Guid id,
        ClaimsPrincipal user,
        OrganizationDirectory directory,
        OrganizationAuditLog audit,
        CancellationToken cancellationToken,
        DateTimeOffset? from = null,
        DateTimeOffset? to = null,
        [Range(1, Paging.MaxPage)] int page = 1,
        [Range(1, Paging.MaxPageSize)] int pageSize = Paging.DefaultPageSize)
    {
        var membership = await directory.FindMembershipAsync(id, user.GetUserId(), cancellationToken);
        if (membership is null)
        {
            return TypedResults.NotFound();
        }

        if (!OrganizationRoles.CanManage(membership.Role))
        {
            return OrganizationEndpoints.OwnersAndAdminsOnly();
        }

        if (TooDeep(page, pageSize) is { } tooDeep)
        {
            return tooDeep;
        }

        var entries = await audit.ListAsync(id, from, to, page, pageSize, cancellationToken);
        return TypedResults.Ok(entries.Map(AdminAuditEntryResponse.From));
    }

    private static async Task<Results<Ok<PagedResult<AdminAuditEntryResponse>>, NotFound, ValidationProblem>> ListAuditForAdminAsync(
        Guid id,
        AppDbContext db,
        OrganizationAuditLog audit,
        CancellationToken cancellationToken,
        DateTimeOffset? from = null,
        DateTimeOffset? to = null,
        [Range(1, Paging.MaxPage)] int page = 1,
        [Range(1, Paging.MaxPageSize)] int pageSize = Paging.DefaultPageSize)
    {
        if (!await db.Organizations.AnyAsync(organization => organization.Id == id, cancellationToken))
        {
            return TypedResults.NotFound();
        }

        if (TooDeep(page, pageSize) is { } tooDeep)
        {
            return tooDeep;
        }

        var entries = await audit.ListAsync(id, from, to, page, pageSize, cancellationToken);
        return TypedResults.Ok(entries.Map(AdminAuditEntryResponse.From));
    }

    private static async Task<Results<Ok<OrganizationDetail>, NotFound>> GetAsync(Guid id, AppDbContext db, TimeProvider time, CancellationToken cancellationToken) =>
        await DetailAsync(db, id, time.GetUtcNow(), cancellationToken) is { } detail ? TypedResults.Ok(detail) : TypedResults.NotFound();

    private static async Task<Results<Ok<OrganizationDetail>, NotFound>> SuspendAsync(
        Guid id,
        SuspendOrganizationRequest request,
        AppDbContext db,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var organization = await db.Organizations.FirstOrDefaultAsync(organization => organization.Id == id, cancellationToken);
        if (organization is null)
        {
            return TypedResults.NotFound();
        }

        var now = time.GetUtcNow();
        organization.SuspendedAt ??= now;
        organization.SuspendedReason = request.Reason.Trim();
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok((await DetailAsync(db, id, now, cancellationToken))!);
    }

    private static async Task<Results<Ok<OrganizationDetail>, NotFound>> ResumeAsync(Guid id, AppDbContext db, TimeProvider time, CancellationToken cancellationToken)
    {
        var organization = await db.Organizations.FirstOrDefaultAsync(organization => organization.Id == id, cancellationToken);
        if (organization is null)
        {
            return TypedResults.NotFound();
        }

        organization.SuspendedAt = null;
        organization.SuspendedReason = null;
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok((await DetailAsync(db, id, time.GetUtcNow(), cancellationToken))!);
    }

    /// <summary>Deleting a whole organization cannot be undone once it is erased, so it takes two admins.</summary>
    private static async Task<Results<Accepted<ApprovalResponse>, ProblemHttpResult>> RequestDeletionAsync(
        Guid id,
        OrganizationDeletionRequest request,
        ClaimsPrincipal user,
        ApprovalWorkflow approvals,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var (created, problem) = await approvals.RequestAsync(OrganizationDeletionApproval.ActionName, id.ToString(), request.Reason, user.GetUserId(), cancellationToken);
        return created is not null
            ? TypedResults.Accepted(ApiVersions.PathFor(http, $"admin/approvals/{created.Id}"), ApprovalResponse.From(created))
            : problem!.ToResult();
    }

    private static async Task<OrganizationDetail?> DetailAsync(AppDbContext db, Guid id, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var organization = await db.Organizations.AsNoTracking().FirstOrDefaultAsync(organization => organization.Id == id, cancellationToken);
        if (organization is null)
        {
            return null;
        }

        var members = await db.Memberships.AsNoTracking()
            .Where(membership => membership.OrganizationId == id)
            .OrderBy(membership => membership.JoinedAt).ThenBy(membership => membership.UserId)
            .Select(membership => new MemberResponse(membership.UserId, membership.Role, membership.JoinedAt))
            .ToListAsync(cancellationToken);
        var invitations = await db.Invitations.CountAsync(invitation => invitation.OrganizationId == id && invitation.AcceptedAt == null && invitation.ExpiresAt > now, cancellationToken);
        return new OrganizationDetail(
            organization.Id,
            organization.Name,
            organization.PersonalOwnerId is not null,
            organization.CreatedAt,
            organization.SuspendedAt,
            organization.SuspendedReason,
            organization.DeletionScheduledFor,
            members,
            invitations);
    }

    private static ValidationProblem? TooDeep(int page, int pageSize) =>
        page * (long)pageSize <= OrganizationAuditLog.MaxDepth
            ? null
            : TypedResults.ValidationProblem(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                [nameof(page)] = [$"Paging reaches {OrganizationAuditLog.MaxDepth} entries at most. Narrow the history with from and to instead."],
            });
}
