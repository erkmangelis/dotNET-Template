using System.Security.Claims;
using Microsoft.FeatureManagement;
using Microsoft.FeatureManagement.FeatureFilters;

namespace Acme.Notes.Api.Infrastructure;

/// <summary>
/// Flag names, read from the <c>FeatureManagement</c> section. Gate an endpoint with
/// <c>.WithFeatureGate(FeatureFlags.X)</c> (it answers 404 while the flag is off), or ask
/// <see cref="IFeatureManager"/> inside a handler. See docs/feature-flags.md.
/// </summary>
internal static class FeatureFlags
{
    // Name your flags here, for example: public const string NewCheckout = "NewCheckout";

    /// <summary>Flags from configuration, so environment variables and user secrets can switch them.</summary>
    public static WebApplicationBuilder AddFeatureFlags(this WebApplicationBuilder builder)
    {
        // Targeting turns a flag on for named users or roles, or a stable percentage of users.
        builder.Services.AddFeatureManagement().WithTargeting<UserTargetingContextAccessor>();
        return builder;
    }

    /// <summary>
    /// Targeting by the signed-in user's id and roles, and the organization the request works in as
    /// the group <c>organization:&lt;id&gt;</c>, so a flag can be on for named organizations.
    /// Anonymous callers have no id or groups.
    /// </summary>
    private sealed class UserTargetingContextAccessor(IHttpContextAccessor http) : ITargetingContextAccessor
    {
        public const string OrganizationGroupPrefix = "organization:";

        public ValueTask<TargetingContext> GetContextAsync()
        {
            var user = http.HttpContext?.User;
            var organizationId = http.HttpContext?.RequestServices.GetService<ITenantContext>()?.OrganizationId;
            string[] groups = [.. user?.FindAll(ClaimTypes.Role).Select(role => role.Value) ?? []];
            return ValueTask.FromResult(new TargetingContext
            {
                UserId = user?.FindFirstValue(ClaimTypes.NameIdentifier),
                Groups = organizationId is { } id ? [.. groups, $"{OrganizationGroupPrefix}{id}"] : groups,
            });
        }
    }
}
