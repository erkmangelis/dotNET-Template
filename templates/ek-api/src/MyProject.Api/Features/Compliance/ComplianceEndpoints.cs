using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
#if (UseIdentity)
using Microsoft.AspNetCore.Identity;
#endif
using Microsoft.EntityFrameworkCore;

namespace MyProject.Api.Features.Compliance;

/// <param name="ScheduledFor">When it is erased for good. Until then it can be cancelled.</param>
public sealed record DeletionResponse(DateTimeOffset ScheduledFor);

/// <summary>
/// Data export and deletion: organization owners export or delete their organization, and every
/// user exports or deletes their own account. Deletions wait <c>Compliance:DeletionGraceDays</c>
/// before <see cref="DataDeletion"/> erases them. See docs/compliance.md.
/// </summary>
internal static class ComplianceEndpoints
{
    public static IServiceCollection AddCompliance(this IServiceCollection services)
    {
        services.AddOptions<ComplianceOptions>()
            .BindConfiguration(ComplianceOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddScoped<OrganizationAuditLog>();
        services.AddScoped<DataExport>();
        services.AddScoped<DataDeletion>();
        services.AddHostedService<ComplianceLoop>();
        services.AddApprovals();
        services.AddScoped<IApprovalAction, OrganizationDeletionApproval>();
#if (UseStorage)
        services.AddScoped<IOrganizationData, StoredFileData>();
#endif
#if (UseBilling)
        services.AddScoped<IOrganizationData, BillingData>();
#endif
#if (UseNotifications)
        services.AddScoped<IAccountData, NotificationData>();
#endif
        return services;
    }

    public static void MapComplianceEndpoints(this IEndpointRouteBuilder routes)
    {
        var organizations = routes.MapGroup("/organizations").WithTags("Organizations").RequireAuthorization();
        var me = routes.MapGroup("/me").WithTags("Me").RequireAuthorization();
#if (UseImpersonation)
        // Support works in an organization; it never takes its data away or deletes it or the account.
        organizations = organizations.MapGroup("").NotWhileImpersonating();
        me = me.MapGroup("").NotWhileImpersonating();
#endif

        organizations.MapGet("/{id:guid}/export", ExportOrganizationAsync)
            .WithName("ExportOrganization").WithSummary("Download the organization's data, members and history as a ZIP archive (owners)");
#if (UseIdentity)
        organizations.MapDelete("/{id:guid}", DeleteOrganizationAsync).RequireRecentSignIn()
#else
        organizations.MapDelete("/{id:guid}", DeleteOrganizationAsync)
#endif
            .WithName("DeleteOrganization").WithSummary("Schedule the organization's deletion after the grace period (owners)");
        organizations.MapDelete("/{id:guid}/deletion", CancelOrganizationDeletionAsync)
            .WithName("CancelOrganizationDeletion").WithSummary("Cancel the organization's pending deletion (owners)");

        me.MapGet("/export", ExportAccountAsync)
            .WithName("ExportAccount").WithSummary("Download your account's data as a ZIP archive");
#if (UseIdentity)
        me.MapDelete("/", DeleteAccountAsync).RequireRecentSignIn()
#else
        me.MapDelete("/", DeleteAccountAsync)
#endif
            .WithName("DeleteAccount").WithSummary("Schedule your account's deletion after the grace period");
        me.MapGet("/deletion", GetAccountDeletionAsync)
            .WithName("GetAccountDeletion").WithSummary("When your account is deleted, if you asked for it");
        me.MapDelete("/deletion", CancelAccountDeletionAsync)
            .WithName("CancelAccountDeletion").WithSummary("Cancel your account's pending deletion");
    }

    private static async Task<Results<PushStreamHttpResult, NotFound, ProblemHttpResult>> ExportOrganizationAsync(
        Guid id,
        ClaimsPrincipal user,
        OrganizationDirectory directory,
        DataExport export,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var userId = user.GetUserId();
        var membership = await directory.FindMembershipAsync(id, userId, cancellationToken);
        if (membership is null)
        {
            return TypedResults.NotFound();
        }

        if (membership.Role != OrganizationRoles.Owner)
        {
            return OwnersOnly();
        }

        var fileName = string.Create(CultureInfo.InvariantCulture, $"organization-{id:N}-{time.GetUtcNow():yyyyMMdd}.zip");
        return TypedResults.Stream(stream => export.WriteOrganizationAsync(id, userId, stream, cancellationToken), "application/zip", fileName);
    }

    private static async Task<Results<Accepted<DeletionResponse>, NotFound, ProblemHttpResult>> DeleteOrganizationAsync(
        Guid id,
        ClaimsPrincipal user,
        AppDbContext db,
        OrganizationDirectory directory,
        DataDeletion deletion,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var userId = user.GetUserId();
        var membership = await directory.FindMembershipAsync(id, userId, cancellationToken);
        if (membership is null)
        {
            return TypedResults.NotFound();
        }

        if (membership.Role != OrganizationRoles.Owner)
        {
            return OwnersOnly();
        }

        var organization = await db.Organizations.SingleAsync(organization => organization.Id == id, cancellationToken);
        var location = ApiVersions.PathFor(http, $"organizations/{id}");
        if (organization.PersonalOwnerId is not null)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Personal organization", detail: "A personal organization is deleted with its account. Delete your account instead.");
        }

        if (organization.DeletionScheduledFor is { } pending)
        {
            return TypedResults.Accepted(location, new DeletionResponse(pending));
        }

        if (await deletion.DeletionBlockerAsync(id, cancellationToken) is { } blocker)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Cannot delete yet", detail: blocker);
        }

        var scheduledFor = deletion.Schedule(organization, userId);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Accepted(location, new DeletionResponse(scheduledFor));
    }

    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> CancelOrganizationDeletionAsync(
        Guid id,
        ClaimsPrincipal user,
        AppDbContext db,
        OrganizationDirectory directory,
        CancellationToken cancellationToken)
    {
        var membership = await directory.FindMembershipAsync(id, user.GetUserId(), cancellationToken);
        if (membership is null)
        {
            return TypedResults.NotFound();
        }

        if (membership.Role != OrganizationRoles.Owner)
        {
            return OwnersOnly();
        }

        var organization = await db.Organizations.SingleAsync(organization => organization.Id == id, cancellationToken);
        organization.DeletionScheduledFor = null;
        organization.DeletionRequestedBy = null;
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    private static PushStreamHttpResult ExportAccountAsync(ClaimsPrincipal user, DataExport export, TimeProvider time, CancellationToken cancellationToken)
    {
        var fileName = string.Create(CultureInfo.InvariantCulture, $"account-{time.GetUtcNow():yyyyMMdd}.zip");
        return TypedResults.Stream(stream => export.WritePersonalAsync(user, stream, cancellationToken), "application/zip", fileName);
    }

    /// <summary>
    /// Schedules the account's deletion. Refused while the user is the only owner of an organization
    /// others use, so nobody loses an organization without being asked: they hand it over first.
    /// </summary>
    private static async Task<Results<Accepted<DeletionResponse>, ProblemHttpResult>> DeleteAccountAsync(
        ClaimsPrincipal user,
        AppDbContext db,
        DataDeletion deletion,
#if (UseIdentity)
        UserManager<AppUser> users,
#endif
        TimeProvider time,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var userId = user.GetUserId();
        var location = ApiVersions.PathFor(http, "me/deletion");
        if (await db.AccountDeletions.AsNoTracking().FirstOrDefaultAsync(pending => pending.UserId == userId, cancellationToken) is { } pending)
        {
            return TypedResults.Accepted(location, new DeletionResponse(pending.ScheduledFor));
        }

        var handOver = await db.Memberships.AsNoTracking()
            .Where(membership => membership.UserId == userId && membership.Role == OrganizationRoles.Owner
                && !db.Organizations.Any(organization => organization.Id == membership.OrganizationId && organization.PersonalOwnerId == userId)
                && !db.Memberships.Any(other => other.OrganizationId == membership.OrganizationId && other.UserId != userId && other.Role == OrganizationRoles.Owner)
                && db.Memberships.Any(other => other.OrganizationId == membership.OrganizationId && other.UserId != userId))
            .Select(membership => membership.OrganizationId)
            .ToListAsync(cancellationToken);
        if (handOver.Count > 0)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Hand over your organizations",
                detail: "You are the only owner of organizations other people use. Make someone else an owner of each one first.",
                extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["organizations"] = handOver });
        }

        var request = new AccountDeletion { UserId = userId, RequestedAt = time.GetUtcNow(), ScheduledFor = deletion.ScheduledFor };
        db.AccountDeletions.Add(request);
        await db.SaveChangesAsync(cancellationToken);
#if (UseIdentity)

        // Signs out every other session: refresh tokens issued before stop working. Signing in again
        // still works until the account is erased, so its owner can cancel.
        if (await users.FindByIdAsync(userId) is { } account)
        {
            await users.UpdateSecurityStampAsync(account);
        }
#endif

        return TypedResults.Accepted(location, new DeletionResponse(request.ScheduledFor));
    }

    private static async Task<Results<Ok<DeletionResponse>, NotFound>> GetAccountDeletionAsync(ClaimsPrincipal user, AppDbContext db, CancellationToken cancellationToken)
    {
        var userId = user.GetUserId();
        return await db.AccountDeletions.AsNoTracking().FirstOrDefaultAsync(pending => pending.UserId == userId, cancellationToken) is { } pending
            ? TypedResults.Ok(new DeletionResponse(pending.ScheduledFor))
            : TypedResults.NotFound();
    }

    private static async Task<NoContent> CancelAccountDeletionAsync(ClaimsPrincipal user, AppDbContext db, CancellationToken cancellationToken)
    {
        var userId = user.GetUserId();
        var pending = await db.AccountDeletions.FirstOrDefaultAsync(pending => pending.UserId == userId, cancellationToken);
        if (pending is not null)
        {
            db.AccountDeletions.Remove(pending);
            await db.SaveChangesAsync(cancellationToken);
        }

        return TypedResults.NoContent();
    }

    private static ProblemHttpResult OwnersOnly() =>
        TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Owners only", detail: "Only the organization's owners may export or delete it.");
}

/// <summary>
/// The example approval action: a platform admin asks to delete an organization, and another admin
/// approves. Approval schedules the deletion like an owner's would, with the same grace period.
/// </summary>
internal sealed class OrganizationDeletionApproval(AppDbContext db, DataDeletion deletion) : IApprovalAction
{
    public const string ActionName = "organization.delete";

    public string Name => ActionName;

    public async Task<ApprovalProblem?> CheckAsync(string targetId, CancellationToken cancellationToken)
    {
        var id = Guid.Parse(targetId, CultureInfo.InvariantCulture);
        var organization = await db.Organizations.AsNoTracking()
            .Where(organization => organization.Id == id)
            .Select(organization => new { organization.PersonalOwnerId, organization.DeletionScheduledFor })
            .FirstOrDefaultAsync(cancellationToken);
        if (organization is null)
        {
            return new ApprovalProblem(StatusCodes.Status404NotFound, "Organization not found", "There is no organization with this id.");
        }

        if (organization.PersonalOwnerId is not null)
        {
            return new ApprovalProblem(StatusCodes.Status409Conflict, "Personal organization", "A personal organization is deleted with its account.");
        }

        if (organization.DeletionScheduledFor is not null)
        {
            return new ApprovalProblem(StatusCodes.Status409Conflict, "Deletion already scheduled", "This organization is already scheduled for deletion.");
        }

        return await deletion.DeletionBlockerAsync(id, cancellationToken) is { } blocker
            ? new ApprovalProblem(StatusCodes.Status409Conflict, "Cannot delete yet", blocker)
            : null;
    }

    public async Task ApplyAsync(ApprovalRequest request, CancellationToken cancellationToken)
    {
        var id = Guid.Parse(request.TargetId, CultureInfo.InvariantCulture);
        var organization = await db.Organizations.SingleAsync(organization => organization.Id == id, cancellationToken);
        deletion.Schedule(organization, request.RequestedBy);
    }
}
