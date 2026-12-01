using System.Security.Claims;

namespace Acme.Notes.Api.Features.Tenancy;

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
}

/// <summary>One per scope: <see cref="TenantResolution"/> fills it for a request, a job fills it from its arguments.</summary>
internal sealed class TenantContext : ITenantContext
{
    public Guid? OrganizationId { get; private set; }

    public string? Role { get; private set; }

    /// <summary>Names the organization this scope works for. A scope works for one organization only.</summary>
    public void Enter(Guid organizationId, string? role = null)
    {
        if (OrganizationId is { } current && current != organizationId)
        {
            throw new InvalidOperationException("This scope already works for another organization. Start a new scope for each organization.");
        }

        OrganizationId = organizationId;
        Role = role;
    }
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

        context.RequestServices.GetRequiredService<TenantContext>().Enter(membership.OrganizationId, membership.Role);
        await next(context);
    });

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
