using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace MyProject.Api.Features.Auth;

/// <summary>
/// Identity's sign-in manager, plus sessions and the security log. Every way of signing in (password,
/// two-factor, passkey, external provider) ends in <see cref="SignInWithClaimsAsync(AppUser, AuthenticationProperties?, IEnumerable{Claim})"/>,
/// which records a <see cref="UserSession"/> and puts its id in the token or cookie. A refresh, and
/// the cookie's periodic security stamp check, go through <see cref="ValidateSecurityStampAsync(ClaimsPrincipal?)"/>
/// and <see cref="CreateUserPrincipalAsync"/>, which refuse a revoked session and carry its id over.
/// </summary>
internal sealed class AppSignInManager(
    UserManager<AppUser> userManager,
    IHttpContextAccessor contextAccessor,
    IUserClaimsPrincipalFactory<AppUser> claimsFactory,
    IOptions<IdentityOptions> optionsAccessor,
    ILogger<SignInManager<AppUser>> logger,
    IAuthenticationSchemeProvider schemes,
    IUserConfirmation<AppUser> confirmation,
    UserSessions sessions,
    SecurityLog securityLog)
    : SignInManager<AppUser>(userManager, contextAccessor, claimsFactory, optionsAccessor, logger, schemes, confirmation)
{
    // The session a refresh or stamp check is renewing, for the principal this request creates next.
    private (string UserId, Guid SessionId)? _renewing;

    public override async Task SignInWithClaimsAsync(AppUser user, AuthenticationProperties? authenticationProperties, IEnumerable<Claim> additionalClaims)
    {
        var claims = additionalClaims.ToList();
        var method = claims.FirstOrDefault(claim => claim.Type is "amr" or ClaimTypes.AuthenticationMethod)?.Value ?? "pwd";
        var session = await sessions.StartAsync(user.Id, method);
        claims.Add(new Claim(UserSessions.ClaimType, session.Id.ToString()));
        _renewing = null;

        await base.SignInWithClaimsAsync(user, authenticationProperties, claims);
        securityLog.SignedIn(user.Id, session.Id, method);
    }

    public override async Task<AppUser?> ValidateSecurityStampAsync(ClaimsPrincipal? principal)
    {
        var user = await base.ValidateSecurityStampAsync(principal);
        if (user is null || principal is null)
        {
            return user;
        }

        if (UserSessions.IdOf(principal) is { } sessionId)
        {
            var session = await sessions.FindActiveAsync(sessionId, user.Id);
            if (session is null)
            {
                return null;
            }

            await sessions.SeenAsync(session.Id, session.LastSeenAt, force: true);
            _renewing = (user.Id, session.Id);
        }
#if (UseImpersonation)
        else if (!Impersonating(principal))
#else
        else
#endif
        {
            // A token from before sessions: it becomes one now, so the user can see it and end it.
            var session = await sessions.StartAsync(user.Id, "refresh");
            _renewing = (user.Id, session.Id);
        }

        return user;
    }

    public override async Task<ClaimsPrincipal> CreateUserPrincipalAsync(AppUser user)
    {
        var principal = await base.CreateUserPrincipalAsync(user);
        if (_renewing is { } renewing && renewing.UserId == user.Id)
        {
            ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim(UserSessions.ClaimType, renewing.SessionId.ToString()));
            _renewing = null;
        }

        return principal;
    }

    public override async Task<SignInResult> PasswordSignInAsync(string userName, string password, bool isPersistent, bool lockoutOnFailure)
    {
        var result = await base.PasswordSignInAsync(userName, password, isPersistent, lockoutOnFailure);
        if (!result.Succeeded && !result.RequiresTwoFactor)
        {
            var user = await UserManager.FindByNameAsync(userName);
            securityLog.SignInFailed(user?.Id, user is null ? "unknown account" : Reason(result, "wrong password"));
        }

        return result;
    }

    public override async Task<SignInResult> TwoFactorAuthenticatorSignInAsync(string code, bool isPersistent, bool rememberClient)
    {
        var user = await GetTwoFactorAuthenticationUserAsync();
        var result = await base.TwoFactorAuthenticatorSignInAsync(code, isPersistent, rememberClient);
        if (!result.Succeeded)
        {
            securityLog.SignInFailed(user?.Id, Reason(result, "wrong two-factor code"));
        }

        return result;
    }

    public override async Task<SignInResult> TwoFactorRecoveryCodeSignInAsync(string recoveryCode)
    {
        var user = await GetTwoFactorAuthenticationUserAsync();
        var result = await base.TwoFactorRecoveryCodeSignInAsync(recoveryCode);
        if (!result.Succeeded)
        {
            securityLog.SignInFailed(user?.Id, Reason(result, "wrong recovery code"));
        }

        return result;
    }

    public override async Task<SignInResult> PasskeySignInAsync(string credentialJson)
    {
        var result = await base.PasskeySignInAsync(credentialJson);
        if (!result.Succeeded && !result.RequiresTwoFactor)
        {
            securityLog.SignInFailed(null, Reason(result, "passkey not accepted"));
        }

        return result;
    }

    public override async Task<SignInResult> ExternalLoginSignInAsync(string loginProvider, string providerKey, bool isPersistent, bool bypassTwoFactor)
    {
        var result = await base.ExternalLoginSignInAsync(loginProvider, providerKey, isPersistent, bypassTwoFactor);
        if (!result.Succeeded && !result.RequiresTwoFactor)
        {
            var user = await UserManager.FindByLoginAsync(loginProvider, providerKey);
            securityLog.SignInFailed(user?.Id, Reason(result, $"{loginProvider} sign-in refused"));
        }

        return result;
    }

    private static string Reason(SignInResult result, string otherwise) =>
        result.IsLockedOut ? "locked out" : result.IsNotAllowed ? "not allowed (email not confirmed)" : otherwise;
#if (UseImpersonation)

    // Support sessions carry their own session claim and are checked on every request (Impersonation.cs).
    private static bool Impersonating(ClaimsPrincipal principal) =>
        principal.HasClaim(claim => claim.Type == Impersonation.SessionClaim);
#endif
}
