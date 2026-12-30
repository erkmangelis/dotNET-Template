#if (UseAuth)
using System.Security.Claims;
#endif
using Microsoft.FeatureManagement;
#if (UseAuth)
using Microsoft.FeatureManagement.FeatureFilters;
#endif

namespace MyProject.Api.Infrastructure;

/// <summary>
/// Flag names, read from the <c>FeatureManagement</c> section. Gate an endpoint with
/// <c>.WithFeatureGate(FeatureFlags.X)</c> (it answers 404 while the flag is off), or ask
/// <see cref="IFeatureManager"/> inside a handler. See docs/feature-flags.md.
/// </summary>
internal static class FeatureFlags
{
#if (UseNotes)
    /// <summary>
    /// <c>GET /notes/export</c>, which streams every matching note. On by default; an operations
    /// switch to turn off without a deploy if exports ever slow the database down.
    /// </summary>
    public const string NoteExport = "NoteExport";
#else
    // Name your flags here, for example: public const string NewCheckout = "NewCheckout";
#endif
#if (UseAi)

    /// <summary>
    /// Every endpoint that calls a model. On by default; the switch that stops AI spending at once,
    /// and with targeting the way to give AI to some users, organizations or plans first.
    /// </summary>
    public const string Ai = "Ai";
#endif

    /// <summary>Flags from configuration, so environment variables and user secrets can switch them.</summary>
    public static WebApplicationBuilder AddFeatureFlags(this WebApplicationBuilder builder)
    {
#if (UseAuth)
        // Targeting turns a flag on for named users or roles, or a stable percentage of users.
        builder.Services.AddFeatureManagement().WithTargeting<UserTargetingContextAccessor>();
#else
        builder.Services.AddFeatureManagement();
#endif
        return builder;
    }
#if (UseAuth)

#if (UseBilling)
    /// <summary>
    /// Targeting by the signed-in user's id and roles, the organization the request works in as the
    /// group <c>organization:&lt;id&gt;</c>, and its plan as the group <c>plan:&lt;id&gt;</c>, so a flag can be
    /// on for named organizations or a plan's customers first. Anonymous callers have no id or groups.
    /// </summary>
    private sealed class UserTargetingContextAccessor(IHttpContextAccessor http) : ITargetingContextAccessor
    {
        public const string OrganizationGroupPrefix = "organization:";
        public const string PlanGroupPrefix = "plan:";

        public async ValueTask<TargetingContext> GetContextAsync()
        {
            var context = http.HttpContext;
            var user = context?.User;
            var organizationId = context?.RequestServices.GetService<ITenantContext>()?.OrganizationId;
            List<string> groups = [.. user?.FindAll(ClaimTypes.Role).Select(role => role.Value) ?? []];
            if (organizationId is { } id)
            {
                var plan = await context!.RequestServices.GetRequiredService<Entitlements>().PlanAsync(context.RequestAborted, id);
                groups.Add($"{OrganizationGroupPrefix}{id}");
                groups.Add($"{PlanGroupPrefix}{plan.Id}");
            }

            return new TargetingContext { UserId = user?.FindFirstValue(ClaimTypes.NameIdentifier), Groups = groups };
        }
    }
#elif (UseTenancy)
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
#else
    /// <summary>Targeting by the signed-in user's id and roles. Anonymous callers have no id or groups.</summary>
    private sealed class UserTargetingContextAccessor(IHttpContextAccessor http) : ITargetingContextAccessor
    {
        public ValueTask<TargetingContext> GetContextAsync()
        {
            var user = http.HttpContext?.User;
            return ValueTask.FromResult(new TargetingContext
            {
                UserId = user?.FindFirstValue(ClaimTypes.NameIdentifier),
                Groups = user?.FindAll(ClaimTypes.Role).Select(role => role.Value).ToArray() ?? [],
            });
        }
    }
#endif
#endif
}
