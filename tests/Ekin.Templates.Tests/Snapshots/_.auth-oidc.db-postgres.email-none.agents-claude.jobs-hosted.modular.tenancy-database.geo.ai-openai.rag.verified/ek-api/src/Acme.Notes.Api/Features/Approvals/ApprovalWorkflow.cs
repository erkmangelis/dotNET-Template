using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Options;

namespace Acme.Notes.Api.Features.Approvals;

internal enum ApprovalStatus
{
    /// <summary>Waiting for a second admin.</summary>
    Pending,

    /// <summary>Another admin approved it, and its action ran.</summary>
    Approved,

    /// <summary>Another admin turned it down. Nothing happened.</summary>
    Rejected,

    /// <summary>Nobody decided in time (<see cref="ComplianceOptions.ApprovalLifetimeDays"/>). Nothing happened.</summary>
    Expired,
}

/// <summary>
/// An action one admin asked for that only runs once a second admin approves it (the four-eyes
/// principle): what, on which record, why, and who decided. Approved or not, the row stays as a record.
/// </summary>
internal sealed class ApprovalRequest : IAudited
{
    public const int ActionMaxLength = 100;
    public const int TargetIdMaxLength = 100;
    public const int ReasonMaxLength = 500;

    public Guid Id { get; init; }

    /// <summary>The <see cref="IApprovalAction.Name"/> that runs when it is approved.</summary>
    public required string Action { get; init; }

    /// <summary>The record the action is about, such as an organization's id.</summary>
    public required string TargetId { get; init; }

    public required string Reason { get; init; }

    public required string RequestedBy { get; init; }

    public DateTimeOffset RequestedAt { get; init; }

    public DateTimeOffset ExpiresAt { get; init; }

    public ApprovalStatus Status { get; set; }

    public string? DecidedBy { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }

    public string? DecisionNote { get; set; }

    /// <summary>Changes on every decision, so two admins deciding at once cannot both win.</summary>
    public Guid Version { get; set; }
}

internal sealed class ApprovalRequestConfiguration : IEntityTypeConfiguration<ApprovalRequest>
{
    public void Configure(EntityTypeBuilder<ApprovalRequest> builder)
    {
        builder.HasKey(request => request.Id);
        builder.Property(request => request.Id).ValueGeneratedNever();
        builder.Property(request => request.Action).HasMaxLength(ApprovalRequest.ActionMaxLength);
        builder.Property(request => request.TargetId).HasMaxLength(ApprovalRequest.TargetIdMaxLength);
        builder.Property(request => request.Reason).HasMaxLength(ApprovalRequest.ReasonMaxLength);
        builder.Property(request => request.RequestedBy).HasMaxLength(450);
        builder.Property(request => request.DecidedBy).HasMaxLength(450);
        builder.Property(request => request.DecisionNote).HasMaxLength(ApprovalRequest.ReasonMaxLength);
        builder.Property(request => request.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(request => request.Version).IsConcurrencyToken();
        builder.HasIndex(request => new { request.Status, request.RequestedAt });
        builder.HasIndex(request => new { request.Action, request.TargetId });
    }
}

/// <summary>Why an action cannot happen, as the problem response the endpoint answers with.</summary>
internal sealed record ApprovalProblem(int Status, string Title, string Detail)
{
    public ProblemHttpResult ToResult() => TypedResults.Problem(statusCode: Status, title: Title, detail: Detail);
}

/// <summary>
/// Something that needs a second admin. Register one with <c>services.AddScoped&lt;IApprovalAction, T&gt;()</c>
/// and ask for it through <see cref="ApprovalWorkflow.RequestAsync"/>; the action runs only when another admin
/// approves. Deleting an organization is the example (see <see cref="OrganizationDeletionApproval"/>).
/// </summary>
internal interface IApprovalAction
{
    /// <summary>A stable name, such as <c>organization.delete</c>. Stored with each request: never rename one.</summary>
    string Name { get; }

    /// <summary>Why the action cannot happen to <paramref name="targetId"/> now, or null. Checked when asked for and again when approved.</summary>
    Task<ApprovalProblem?> CheckAsync(string targetId, CancellationToken cancellationToken);

    /// <summary>
    /// Makes the change on the scope's <see cref="AppDbContext"/> without saving it: it is saved
    /// together with the decision, so the action and its approval happen together or not at all.
    /// </summary>
    Task ApplyAsync(ApprovalRequest request, CancellationToken cancellationToken);
}

/// <summary>Asks for, decides and expires approval requests.</summary>
internal sealed class ApprovalWorkflow(AppDbContext db, IEnumerable<IApprovalAction> actions, IOptions<ComplianceOptions> options, TimeProvider time)
{
    /// <summary>
    /// Asks for <paramref name="action"/> on <paramref name="targetId"/>. While one such request is
    /// pending, asking again returns it instead of making another.
    /// </summary>
    public async Task<(ApprovalRequest? Request, ApprovalProblem? Problem)> RequestAsync(
        string action,
        string targetId,
        string reason,
        string requestedBy,
        CancellationToken cancellationToken)
    {
        var handler = Find(action);
        if (await handler.CheckAsync(targetId, cancellationToken) is { } problem)
        {
            return (null, problem);
        }

        var now = time.GetUtcNow();
        var pending = await db.ApprovalRequests.AsNoTracking()
            .FirstOrDefaultAsync(request => request.Action == action && request.TargetId == targetId && request.Status == ApprovalStatus.Pending && request.ExpiresAt > now, cancellationToken);
        if (pending is not null)
        {
            return (pending, null);
        }

        var created = new ApprovalRequest
        {
            Id = Guid.CreateVersion7(now),
            Action = action,
            TargetId = targetId,
            Reason = reason.Trim(),
            RequestedBy = requestedBy,
            RequestedAt = now,
            ExpiresAt = now.AddDays(options.Value.ApprovalLifetimeDays),
            Status = ApprovalStatus.Pending,
            Version = Guid.NewGuid(),
        };
        db.ApprovalRequests.Add(created);
        await db.SaveChangesAsync(cancellationToken);
        return (created, null);
    }

    /// <summary>
    /// Approves (running the action) or rejects a pending request. Nobody decides their own request,
    /// and of two admins deciding at once only the first counts.
    /// </summary>
    public async Task<(ApprovalRequest? Request, ApprovalProblem? Problem)> DecideAsync(
        Guid id,
        string decidedBy,
        bool approve,
        string? note,
        CancellationToken cancellationToken)
    {
        var request = await db.ApprovalRequests.FirstOrDefaultAsync(request => request.Id == id, cancellationToken);
        if (request is null)
        {
            return (null, new ApprovalProblem(StatusCodes.Status404NotFound, "Approval request not found", "There is no approval request with this id."));
        }

        var now = time.GetUtcNow();
        if (request.Status != ApprovalStatus.Pending || request.ExpiresAt <= now)
        {
            return (null, new ApprovalProblem(StatusCodes.Status409Conflict, "Already decided", "This approval request was decided or has expired."));
        }

        if (string.Equals(request.RequestedBy, decidedBy, StringComparison.Ordinal))
        {
            return (null, new ApprovalProblem(StatusCodes.Status403Forbidden, "Not your own request", "Another admin must decide on a request you made."));
        }

        if (approve)
        {
            var handler = Find(request.Action);
            if (await handler.CheckAsync(request.TargetId, cancellationToken) is { } problem)
            {
                return (null, problem);
            }

            await handler.ApplyAsync(request, cancellationToken);
        }

        request.Status = approve ? ApprovalStatus.Approved : ApprovalStatus.Rejected;
        request.DecidedBy = decidedBy;
        request.DecidedAt = now;
        request.DecisionNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        request.Version = Guid.NewGuid();
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return (null, new ApprovalProblem(StatusCodes.Status409Conflict, "Already decided", "This approval request was decided or has expired."));
        }

        return (request, null);
    }

    /// <summary>Marks pending requests past their time as expired.</summary>
    public Task<int> ExpireAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        db.ApprovalRequests
            .Where(request => request.Status == ApprovalStatus.Pending && request.ExpiresAt <= now)
            .ExecuteUpdateAsync(setters => setters.SetProperty(request => request.Status, ApprovalStatus.Expired), cancellationToken);

    private IApprovalAction Find(string action) =>
        actions.FirstOrDefault(handler => string.Equals(handler.Name, action, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"No approval action named {action} is registered.");
}
