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
    /// <summary>
    /// <c>GET /notes/export</c>, which streams every matching note. On by default; an operations
    /// switch to turn off without a deploy if exports ever slow the database down.
    /// </summary>
    public const string NoteExport = "NoteExport";

    /// <summary>
    /// Every endpoint that calls a model. On by default; the switch that stops AI spending at once,
    /// and with targeting the way to give AI to some users, organizations or plans first.
    /// </summary>
    public const string Ai = "Ai";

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
