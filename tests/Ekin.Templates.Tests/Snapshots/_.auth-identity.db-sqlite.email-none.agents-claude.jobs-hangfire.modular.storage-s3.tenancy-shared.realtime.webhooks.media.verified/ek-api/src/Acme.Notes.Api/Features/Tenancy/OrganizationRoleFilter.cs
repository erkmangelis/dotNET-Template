namespace Acme.Notes.Api.Features.Tenancy;

/// <summary>
/// Endpoints that only some roles of an organization may use: settings of the app's own that owners
/// and admins change, a report only they see. The caller's role comes from the membership that
/// <see cref="TenantResolution"/> found for the request, so the organization is the one in
/// <c>X-Organization-Id</c> (or the caller's personal one, where they are the owner).
/// </summary>
internal static class OrganizationRoleFilter
{
    /// <summary>
    /// Lets only members with one of <paramref name="roles"/> (from <see cref="OrganizationRoles"/>)
    /// through, and makes the endpoints organization-scoped as <see cref="TenantResolution.RequireOrganization{TBuilder}"/>
    /// does. Others get 403, because they can see the organization but not do this in it.
    /// </summary>
    public static TBuilder RequireOrganizationRole<TBuilder>(this TBuilder builder, params string[] roles)
        where TBuilder : IEndpointConventionBuilder
    {
        if (roles.Length == 0 || !roles.All(OrganizationRoles.IsValid))
        {
            throw new ArgumentException($"Name one or more of: {string.Join(", ", OrganizationRoles.All)}.", nameof(roles));
        }

        builder.RequireOrganization();
        builder.AddEndpointFilter(async (context, next) =>
            Refusal(context.HttpContext.RequestServices.GetRequiredService<ITenantContext>(), roles) ?? await next(context));
        return builder;
    }

    /// <summary>The answer for a caller whose role is not one of <paramref name="roles"/>, or null to go on.</summary>
    internal static IResult? Refusal(ITenantContext tenant, IReadOnlyCollection<string> roles) =>
        tenant.Role is { } role && roles.Contains(role, StringComparer.Ordinal)
            ? null
            : TypedResults.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "Not allowed in this organization",
                detail: $"Only these roles of the organization may do this: {string.Join(", ", roles)}.");

    /// <summary>Owners and admins: the roles that manage an organization.</summary>
    public static TBuilder RequireOrganizationManager<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.RequireOrganizationRole(OrganizationRoles.Owner, OrganizationRoles.Admin);
}
