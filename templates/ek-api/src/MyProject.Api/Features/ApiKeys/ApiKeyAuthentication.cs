using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MyProject.Api.Features.ApiKeys;

/// <summary>
/// The <c>ApiKey</c> authentication scheme, reading the <c>X-Api-Key</c> header. It is not the default
/// scheme: only endpoints whose policy names it accept keys, so a key can never manage keys, change the
/// account or reach admin endpoints.
/// </summary>
internal sealed partial class ApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory loggers,
    UrlEncoder encoder,
    AppDbContext db,
    TimeProvider time)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, loggers, encoder)
{
    public const string SchemeName = "ApiKey";
    public const string HeaderName = "X-Api-Key";
    public const string KeyIdClaimType = "api_key_id";

    private static readonly TimeSpan _lastUsedResolution = TimeSpan.FromMinutes(5);

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(HeaderName, out var header))
        {
            return AuthenticateResult.NoResult();
        }

        if (header.Count != 1 || !ApiKeyFormat.TryParse(header[0]!, out var lookupId, out var secret))
        {
            return AuthenticateResult.Fail("Malformed API key.");
        }

        var now = time.GetUtcNow();
        var key = await db.ApiKeys.AsNoTracking().FirstOrDefaultAsync(candidate => candidate.LookupId == lookupId, Context.RequestAborted);
        if (key is null || !ApiKeyFormat.Matches(secret, key.SecretHash) || !key.IsActive(now))
        {
            LogRejected(Logger, lookupId);
            return AuthenticateResult.Fail("Invalid API key.");
        }
#if (UseIdentity)

        // A locked-out owner's keys stop working too.
        if (await db.Users.AnyAsync(user => user.Id == key.OwnerId && user.LockoutEnd > now, Context.RequestAborted))
        {
            return AuthenticateResult.Fail("Invalid API key.");
        }
#endif

        if (key.LastUsedAt is null || now - key.LastUsedAt > _lastUsedResolution)
        {
            await db.ApiKeys.Where(candidate => candidate.Id == key.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(candidate => candidate.LastUsedAt, now), Context.RequestAborted);
        }

#if (UseIdentity)
        // The owner's roles come along (and with them the owner's permissions, which PermissionClaims
        // adds), so a key never does more than its owner may: a policy that takes keys can ask for a
        // permission as well as a scope. A role taken from the owner stops working for the key at once.
        var roles = await db.UserRoles.Where(userRole => userRole.UserId == key.OwnerId)
            .Join(db.Roles, userRole => userRole.RoleId, role => role.Id, (_, role) => role.Name!)
            .ToListAsync(Context.RequestAborted);
#endif
        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, key.OwnerId),
                new Claim(KeyIdClaimType, key.Id.ToString()),
                // Each key has a rate limit of its own, apart from its owner's and other keys'.
                new Claim(CallerCredential.ClaimType, $"key:{key.Id}"),
                .. key.Scopes.Select(scope => new Claim(ApiKeyScopes.ClaimType, scope)),
#if (UseIdentity)
                .. roles.Select(role => new Claim(ClaimTypes.Role, role)),
#endif
            ],
            SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "API key {LookupId} was refused")]
    private static partial void LogRejected(ILogger logger, string lookupId);
}

internal static class ApiKeyPolicies
{
    /// <summary>
    /// Adds a policy for endpoints that accept both signed-in users and API keys. Users pass as they are;
    /// keys pass only with <paramref name="scope"/>. With <paramref name="permission"/>, users and keys
    /// both need it too: a key carries its owner's roles, so it passes only when its owner would.
    /// Never write "the user needs the permission, or a key needs the scope": anyone can make a key.
    /// </summary>
    public static IServiceCollection AddUserOrKeyPolicy(this IServiceCollection services, string policyName, string scope, string? permission = null)
    {
        services.AddOptions<AuthorizationOptions>()
            .Configure<IOptions<AuthenticationOptions>>((authorization, authentication) =>
                authorization.AddPolicy(policyName, policy =>
                {
                    policy
                        .AddAuthenticationSchemes(authentication.Value.DefaultScheme!, ApiKeyAuthenticationHandler.SchemeName)
                        .RequireAuthenticatedUser()
                        .RequireAssertion(context => !IsApiKey(context.User) || context.User.HasClaim(ApiKeyScopes.ClaimType, scope));
                    if (permission is not null)
                    {
                        policy.RequireClaim(Permissions.ClaimType, permission);
                    }
                }));

        return services;
    }

    public static bool IsApiKey(ClaimsPrincipal user) => user.HasClaim(claim => claim.Type == ApiKeyAuthenticationHandler.KeyIdClaimType);
}
