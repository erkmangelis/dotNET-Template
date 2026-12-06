using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Acme.Notes.Api.Features.Approvals;

/// <summary>A decision on an approval request, with an optional note for the record.</summary>
public sealed record ApprovalDecisionRequest
{
    [StringLength(ApprovalRequest.ReasonMaxLength)]
    public string? Note { get; init; }
}

/// <param name="Id">The request's id.</param>
/// <param name="Action">What runs when it is approved, such as organization.delete.</param>
/// <param name="TargetId">The record it is about.</param>
/// <param name="Reason">Why the requester asked for it.</param>
/// <param name="RequestedBy">The admin who asked.</param>
/// <param name="RequestedAt">When they asked.</param>
/// <param name="ExpiresAt">When it expires if nobody decides.</param>
/// <param name="Status">Pending, Approved, Rejected or Expired.</param>
/// <param name="DecidedBy">The admin who decided, or null.</param>
/// <param name="DecidedAt">When they decided, or null.</param>
/// <param name="DecisionNote">Their note, or null.</param>
public sealed record ApprovalResponse(
    Guid Id,
    string Action,
    string TargetId,
    string Reason,
    string RequestedBy,
    DateTimeOffset RequestedAt,
    DateTimeOffset ExpiresAt,
    string Status,
    string? DecidedBy,
    DateTimeOffset? DecidedAt,
    string? DecisionNote)
{
    internal static ApprovalResponse From(ApprovalRequest request) => new(
        request.Id,
        request.Action,
        request.TargetId,
        request.Reason,
        request.RequestedBy,
        request.RequestedAt,
        request.ExpiresAt,
        request.Status.ToString(),
        request.DecidedBy,
        request.DecidedAt,
        request.DecisionNote);
}

/// <summary>Approval requests under <c>/v1/admin/approvals</c>, for admins with <see cref="Permissions.ApprovalsDecide"/>.</summary>
internal static class ApprovalEndpoints
{
    public static IServiceCollection AddApprovals(this IServiceCollection services)
    {
        services.AddScoped<ApprovalWorkflow>();
        return services;
    }

    public static RouteGroupBuilder MapApprovalAdminEndpoints(this IEndpointRouteBuilder admin)
    {
        var approvals = admin.MapGroup("/approvals").RequirePermission(Permissions.ApprovalsDecide);
        approvals.MapGet("/", ListAsync).WithName("ListApprovalRequests").WithSummary("List approval requests, newest first");
        approvals.MapGet("/{id:guid}", GetAsync).WithName("GetApprovalRequest").WithSummary("Get an approval request");
        approvals.MapPost("/{id:guid}/approve", ApproveAsync).WithName("ApproveRequest").WithSummary("Approve another admin's request, which runs its action");
        approvals.MapPost("/{id:guid}/reject", RejectAsync).WithName("RejectRequest").WithSummary("Turn down another admin's request");
        return approvals;
    }

    private static async Task<Results<Ok<PagedResult<ApprovalResponse>>, ValidationProblem>> ListAsync(
        AppDbContext db,
        CancellationToken cancellationToken,
        string? status = null,
        [Range(1, Paging.MaxPage)] int page = 1,
        [Range(1, Paging.MaxPageSize)] int pageSize = Paging.DefaultPageSize)
    {
        var requests = db.ApprovalRequests.AsNoTracking();
        if (status is not null)
        {
            if (!Enum.TryParse<ApprovalStatus>(status, ignoreCase: true, out var wanted) || !Enum.IsDefined(wanted))
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    [nameof(status)] = [$"Status must be one of: {string.Join(", ", Enum.GetNames<ApprovalStatus>())}."],
                });
            }

            requests = requests.Where(request => request.Status == wanted);
        }

        var total = await requests.LongCountAsync(cancellationToken);
        var items = await requests
            .OrderByDescending(request => request.RequestedAt).ThenByDescending(request => request.Id)
            .Skip(Paging.Skip(page, pageSize))
            .Take(pageSize)
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(new PagedResult<ApprovalResponse>([.. items.Select(ApprovalResponse.From)], page, pageSize, total));
    }

    private static async Task<Results<Ok<ApprovalResponse>, NotFound>> GetAsync(Guid id, AppDbContext db, CancellationToken cancellationToken) =>
        await db.ApprovalRequests.AsNoTracking().FirstOrDefaultAsync(request => request.Id == id, cancellationToken) is { } request
            ? TypedResults.Ok(ApprovalResponse.From(request))
            : TypedResults.NotFound();

    private static Task<Results<Ok<ApprovalResponse>, ProblemHttpResult>> ApproveAsync(
        Guid id,
        ApprovalDecisionRequest request,
        ClaimsPrincipal user,
        ApprovalWorkflow approvals,
        CancellationToken cancellationToken) =>
        DecideAsync(id, request, user, approvals, approve: true, cancellationToken);

    private static Task<Results<Ok<ApprovalResponse>, ProblemHttpResult>> RejectAsync(
        Guid id,
        ApprovalDecisionRequest request,
        ClaimsPrincipal user,
        ApprovalWorkflow approvals,
        CancellationToken cancellationToken) =>
        DecideAsync(id, request, user, approvals, approve: false, cancellationToken);

    private static async Task<Results<Ok<ApprovalResponse>, ProblemHttpResult>> DecideAsync(
        Guid id,
        ApprovalDecisionRequest request,
        ClaimsPrincipal user,
        ApprovalWorkflow approvals,
        bool approve,
        CancellationToken cancellationToken)
    {
        var (decided, problem) = await approvals.DecideAsync(id, user.GetUserId(), approve, request.Note, cancellationToken);
        return decided is not null ? TypedResults.Ok(ApprovalResponse.From(decided)) : problem!.ToResult();
    }
}
