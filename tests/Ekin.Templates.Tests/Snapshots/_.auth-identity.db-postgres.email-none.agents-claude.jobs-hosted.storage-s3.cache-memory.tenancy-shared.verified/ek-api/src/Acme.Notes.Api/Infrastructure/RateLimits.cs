using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace Acme.Notes.Api.Infrastructure;

/// <summary>Named rate limits for endpoints that need a tighter one than every caller's.</summary>
internal static class RateLimitPolicies
{
    /// <summary>
    /// For anonymous writes: a public form, a payment page, a secret link's reply. Per address and
    /// much tighter than the global limit (<c>RateLimiting:PublicForm</c>), on top of it. Add it with
    /// <c>.RequireRateLimiting(RateLimitPolicies.PublicForm)</c>; docs/public-access.md has the recipe.
    /// </summary>
    public const string PublicForm = "public-form";
}

/// <summary>
/// Who a request's rate limit belongs to. Each credential has a budget of its own: an API key or an
/// app's own key (a device's, a kiosk's) by its id, else a signed-in user, else the address. So fifty
/// devices behind one router, each with its own key, never share one budget, and a user's keys do not
/// use up the user's.
/// </summary>
internal static class CallerCredential
{
    /// <summary>
    /// A claim that names the credential a request came with, such as <c>key:{id}</c>. Add it in the
    /// authentication handler of any credential that is not a person (see the API key handler).
    /// </summary>
    public const string ClaimType = "ek:credential";

    /// <summary>The partition key for <paramref name="context"/>'s caller.</summary>
    public static string PartitionKey(HttpContext context)
    {
        if (context.User.FindFirstValue(ClaimType) is { Length: > 0 } credential)
        {
            return $"credential:{credential}";
        }

        return context.User.FindFirstValue(ClaimTypes.NameIdentifier) is { } userId
            ? $"user:{userId}"
            : $"ip:{context.Connection.RemoteIpAddress}";
    }

    internal static RateLimitPartition<string> GlobalPartition(HttpContext context)
    {
        var options = context.RequestServices.GetRequiredService<IOptionsMonitor<RateLimitingOptions>>().CurrentValue;
        if (!options.Enabled)
        {
            return RateLimitPartition.GetNoLimiter("disabled");
        }

        return RateLimitPartition.GetFixedWindowLimiter(PartitionKey(context), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = options.PermitLimit,
            Window = TimeSpan.FromSeconds(options.WindowSeconds),
            QueueLimit = 0,
        });
    }

    /// <summary>
    /// <see cref="RateLimitPolicies.PublicForm"/>: by address, whoever is signed in, because the forms
    /// it guards are the ones strangers can reach.
    /// </summary>
    internal static RateLimitPartition<string> PublicFormPartition(HttpContext context)
    {
        var options = context.RequestServices.GetRequiredService<IOptionsMonitor<RateLimitingOptions>>().CurrentValue;
        if (!options.Enabled)
        {
            return RateLimitPartition.GetNoLimiter("disabled");
        }

        return RateLimitPartition.GetFixedWindowLimiter($"ip:{context.Connection.RemoteIpAddress}", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = options.PublicForm.PermitLimit,
            Window = TimeSpan.FromSeconds(options.PublicForm.WindowSeconds),
            QueueLimit = 0,
        });
    }
}
