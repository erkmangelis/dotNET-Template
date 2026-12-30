using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
#if (UseOidc)
using Microsoft.Extensions.Options;
#endif

namespace MyProject.Api.Features.Auth;

/// <summary>Roles a user can hold. Identity seeds them in the database; an OpenID Connect provider puts them in tokens.</summary>
internal static class Roles
{
    public const string Admin = "admin";

    /// <summary>Read-only access to everyone's data, for support and audits.</summary>
    public const string Auditor = "auditor";

    public static readonly string[] All = [Admin, Auditor];
}

/// <summary>
/// What a role may do. Endpoints check permissions, never role names, so changing who can do what is
/// an edit to <see cref="ByRole"/> alone. Add a permission here when you add an endpoint that needs one.
/// </summary>
internal static class Permissions
{
    public const string ClaimType = "permission";

#if (UseNotes)
    public const string NotesReadAll = "notes.read.all";
#endif
    public const string AuditRead = "audit.read";
#if (UseTenancy)
    public const string OrganizationsRead = "organizations.read";

    /// <summary>Suspend organizations, lift suspensions and ask for an organization's deletion. Admins only.</summary>
    public const string OrganizationsManage = "organizations.manage";

    /// <summary>
    /// Approve or reject what another admin asked for (see <see cref="ApprovalWorkflow"/>). Admins only, and
    /// never their own request.
    /// </summary>
    public const string ApprovalsDecide = "approvals.decide";
#endif
#if (UseTenantDatabases)
    public const string OrganizationDatabasesManage = "organizations.databases.manage";
#endif
#if (UseBilling)

    /// <summary>Put an organization on a plan by hand. Admins only.</summary>
    public const string BillingManage = "billing.manage";
#endif
#if (UseImpersonation)

    /// <summary>Sign in as another user for support. Admins only: an auditor reads, and never acts as someone.</summary>
    public const string UsersImpersonate = "users.impersonate";
#endif
#if (UseIdentity)
    public const string UsersRead = "users.read";
    public const string UsersManageRoles = "users.roles.manage";

    /// <summary>Add a person by email: the account is made and they get a code to choose a password.</summary>
    public const string UsersCreate = "users.create";
#endif
#if (UseJobs)
    public const string JobsManage = "jobs.manage";
#endif
#if (UseWebhooks)
    public const string WebhooksManage = "webhooks.manage";
#endif
#if (UseNotifications)
    public const string NotificationsSend = "notifications.send";
#endif
#if (UseSearch)
    /// <summary>Rebuild the search table and index from the notes. Admins only.</summary>
    public const string SearchManage = "search.manage";
#endif
#if (UseAi)

    /// <summary>Read what AI used and cost, and rebuild the retrieval index. Admins only.</summary>
    public const string AiManage = "ai.manage";
#endif

    public static readonly IReadOnlyDictionary<string, string[]> ByRole = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [Roles.Admin] =
        [
#if (UseNotes)
            NotesReadAll,
#endif
            AuditRead,
#if (UseTenancy)
            OrganizationsRead,
            OrganizationsManage,
            ApprovalsDecide,
#endif
#if (UseTenantDatabases)
            OrganizationDatabasesManage,
#endif
#if (UseBilling)
            BillingManage,
#endif
#if (UseImpersonation)
            UsersImpersonate,
#endif
#if (UseIdentity)
            UsersRead,
            UsersManageRoles,
            UsersCreate,
#endif
#if (UseJobs)
            JobsManage,
#endif
#if (UseWebhooks)
            WebhooksManage,
#endif
#if (UseNotifications)
            NotificationsSend,
#endif
#if (UseSearch)
            SearchManage,
#endif
#if (UseAi)
            AiManage,
#endif
        ],
#if (UseNotes)
#if (UseIdentity && UseTenancy)
        [Roles.Auditor] = [NotesReadAll, AuditRead, OrganizationsRead, UsersRead],
#elif (UseIdentity)
        [Roles.Auditor] = [NotesReadAll, AuditRead, UsersRead],
#elif (UseTenancy)
        [Roles.Auditor] = [NotesReadAll, AuditRead, OrganizationsRead],
#else
        [Roles.Auditor] = [NotesReadAll, AuditRead],
#endif
#else
#if (UseIdentity && UseTenancy)
        [Roles.Auditor] = [AuditRead, OrganizationsRead, UsersRead],
#elif (UseIdentity)
        [Roles.Auditor] = [AuditRead, UsersRead],
#elif (UseTenancy)
        [Roles.Auditor] = [AuditRead, OrganizationsRead],
#else
        [Roles.Auditor] = [AuditRead],
#endif
#endif
    };

    /// <summary>Lets only callers with <paramref name="permission"/> through; others get 403, or 401 when signed out.</summary>
    public static TBuilder RequirePermission<TBuilder>(this TBuilder builder, string permission)
        where TBuilder : IEndpointConventionBuilder =>
        builder.RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireClaim(ClaimType, permission));
}

#if (UseOidc)
/// <summary>Turns the provider's roles into role claims, then each role into its permission claims, once per request.</summary>
internal sealed class PermissionClaims(IOptions<OidcOptions> options) : IClaimsTransformation
#else
/// <summary>Turns each role claim into its permission claims, once per request.</summary>
internal sealed class PermissionClaims : IClaimsTransformation
#endif
{
    // Marks a principal as done, so one with no permissions is not transformed again.
    private const string MappedClaimType = "permissions_mapped";

    public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        if (principal.Identity is not ClaimsIdentity { IsAuthenticated: true } identity || identity.HasClaim(claim => claim.Type == MappedClaimType))
        {
            return Task.FromResult(principal);
        }

#if (UseOidc)
        OidcRoleClaims.AddRoles(identity, options.Value.RoleClaim);
#endif
        var permissions = identity.FindAll(identity.RoleClaimType)
            .SelectMany(role => Permissions.ByRole.TryGetValue(role.Value, out var granted) ? granted : [])
            .Distinct(StringComparer.Ordinal)
            .ToList();

        identity.AddClaim(new Claim(MappedClaimType, "true"));
        foreach (var permission in permissions)
        {
            identity.AddClaim(new Claim(Permissions.ClaimType, permission));
        }

        return Task.FromResult(principal);
    }
}
