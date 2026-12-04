using System.Globalization;
using System.Security.Claims;
using Microsoft.Net.Http.Headers;

namespace MyProject.Api.Features.Tenancy;

/// <summary>The organization the current request or job works for.</summary>
internal interface ITenantContext
{
    /// <summary>
    /// Null until a request or job names its organization. While it is null the tenant query filter
    /// matches nothing, so code that forgot to name one reads no one's data instead of everyone's.
    /// </summary>
    Guid? OrganizationId { get; }

    /// <summary>The caller's role in the organization, or null in a job.</summary>
    string? Role { get; }

    /// <summary>
    /// The organization's settings, as a request found them. Work outside a request (a job) gets the
    /// defaults: read them with <see cref="OrganizationDirectory.SettingsAsync"/> when a job needs them.
    /// </summary>
    TenantSettings Settings { get; }
#if (UseTenantDatabases)

    /// <summary>
    /// A database this scope was pointed at directly, for work that serves every organization in
    /// it (see <see cref="TenantDatabases.ForEachDatabaseAsync"/>). Null otherwise: the organization
    /// decides the database.
    /// </summary>
    TenantDatabase? Database { get; }
#endif
}

/// <summary>An organization's settings, with the defaults filled in for those it never set.</summary>
#if (UseImpersonation)
internal sealed record TenantSettings(string? Language, string? TimeZone, bool AllowSupportAccess)
{
    public static readonly TenantSettings Default = new(null, null, AllowSupportAccess: true);

    public static TenantSettings From(OrganizationSettings? settings) =>
        settings is null ? Default : new(settings.Language, settings.TimeZone, settings.AllowSupportAccess);
}
#else
internal sealed record TenantSettings(string? Language, string? TimeZone)
{
    public static readonly TenantSettings Default = new(null, null);

    public static TenantSettings From(OrganizationSettings? settings) =>
        settings is null ? Default : new(settings.Language, settings.TimeZone);
}
#endif

/// <summary>One per scope: <see cref="TenantResolution"/> fills it for a request, a job fills it from its arguments.</summary>
internal sealed class TenantContext : ITenantContext
{
    public Guid? OrganizationId { get; private set; }

    public string? Role { get; private set; }

    public TenantSettings Settings { get; private set; } = TenantSettings.Default;
#if (UseTenantDatabases)

    public TenantDatabase? Database { get; private set; }
#endif

    /// <summary>Names the organization this scope works for. A scope works for one organization only.</summary>
    public void Enter(Guid organizationId, string? role = null, TenantSettings? settings = null)
    {
        if (OrganizationId is { } current && current != organizationId)
        {
            throw new InvalidOperationException("This scope already works for another organization. Start a new scope for each organization.");
        }
#if (UseTenantDatabases)

        if (Database is not null)
        {
            throw new InvalidOperationException("This scope works on one database for every organization in it. Start a new scope for one organization.");
        }
#endif

        OrganizationId = organizationId;
        Role = role;
        Settings = settings ?? Settings;
    }
#if (UseTenantDatabases)

    /// <summary>
    /// Points this scope at one database, for work that serves every organization in it. The tenant
    /// filter still matches no organization, so such work turns it off by name, as it would with one
    /// shared database. Call it before the scope's first query.
    /// </summary>
    public void UseDatabase(TenantDatabase database)
    {
        if (OrganizationId is not null || (Database is not null && Database != database))
        {
            throw new InvalidOperationException("This scope already works for an organization or another database. Start a new scope for each database.");
        }

        Database = database;
    }
#endif
}

/// <summary>Marks endpoints that work on one organization's data. Add it with <see cref="TenantResolution.RequireOrganization{TBuilder}"/>.</summary>
internal sealed class OrganizationScopedMetadata
{
    public static readonly OrganizationScopedMetadata Instance = new();
}

/// <summary>
/// Picks the organization for endpoints marked with <see cref="OrganizationScopedMetadata"/>, after
/// authorization: the one named in <see cref="HeaderName"/>, if the caller is a member, or else the
/// caller's personal organization. It is middleware rather than an endpoint filter, so it also covers
/// endpoints that are not route handlers, such as resumable uploads.
/// </summary>
internal static class TenantResolution
{
    public const string HeaderName = "X-Organization-Id";

    /// <summary>Makes the endpoints work on the caller's organization's data only. See <see cref="TenantResolution"/>.</summary>
    public static TBuilder RequireOrganization<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(OrganizationScopedMetadata.Instance);

    public static IApplicationBuilder UseTenantResolution(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<OrganizationScopedMetadata>() is null
            || context.User.FindFirstValue(ClaimTypes.NameIdentifier) is not { } userId)
        {
            await next(context);
            return;
        }

        var organizations = context.RequestServices.GetRequiredService<OrganizationDirectory>();
        Membership? membership;
#if (UseImpersonation)
        var impersonating = Impersonation.IsImpersonating(context.User);
#endif
        if (context.Request.Headers.TryGetValue(HeaderName, out var header))
        {
            if (header.Count != 1 || !Guid.TryParse(header[0], out var organizationId))
            {
                await WriteProblemAsync(context, StatusCodes.Status400BadRequest, "Invalid organization", $"{HeaderName} must be one organization id.");
                return;
            }

            membership = await organizations.FindMembershipAsync(organizationId, userId, context.RequestAborted);
            if (membership is null)
            {
                await WriteProblemAsync(context, StatusCodes.Status403Forbidden, "Not a member", "You are not a member of this organization.");
                return;
            }
        }
        else
        {
            membership = await organizations.PersonalMembershipAsync(userId, context.RequestAborted);
        }

        // Read before the organization is entered: with a database per organization, this scope's
        // context talks to the organization's database from then on, and settings live in the main one.
        var state = await organizations.StateAsync(membership.OrganizationId, context.RequestAborted);
        var settings = state.Settings;
        if (state.Suspended)
        {
            await WriteProblemAsync(context, StatusCodes.Status403Forbidden, "Organization suspended", "This organization is suspended. Its owners can still export its data.");
            return;
        }

        if (state.DeletionPending)
        {
            await WriteProblemAsync(context, StatusCodes.Status409Conflict, "Organization being deleted", "This organization is scheduled for deletion. An owner can cancel the deletion to work in it again.");
            return;
        }

#if (UseImpersonation)
        if (impersonating && !settings.AllowSupportAccess)
        {
            await WriteProblemAsync(context, StatusCodes.Status403Forbidden, "No support access", "This organization does not allow support access.");
            return;
        }

#endif
        context.RequestServices.GetRequiredService<TenantContext>().Enter(membership.OrganizationId, membership.Role, settings);
        UseLanguage(context, settings);
        await next(context);
    });

    /// <summary>
    /// Answers in the organization's language when the caller did not ask for one. A language the
    /// caller asks for in <c>Accept-Language</c> always wins.
    /// </summary>
    private static void UseLanguage(HttpContext context, TenantSettings settings)
    {
        if (settings.Language is not { } language || context.Request.Headers.ContainsKey(HeaderNames.AcceptLanguage))
        {
            return;
        }

        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
        context.Response.Headers.ContentLanguage = language;
    }

    private static Task WriteProblemAsync(HttpContext context, int status, string title, string detail)
    {
        context.Response.StatusCode = status;
        return context.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = { Status = status, Title = title, Detail = detail },
        }).AsTask();
    }
}
