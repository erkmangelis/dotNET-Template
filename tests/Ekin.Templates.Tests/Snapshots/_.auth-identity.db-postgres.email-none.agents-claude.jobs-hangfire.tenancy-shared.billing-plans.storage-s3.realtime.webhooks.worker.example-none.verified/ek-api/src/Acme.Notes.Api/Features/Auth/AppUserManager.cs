using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Acme.Notes.Api.Features.Auth;

/// <summary>
/// Identity's user manager, plus the security log. Every change to how an account signs in passes
/// through here, whichever endpoint makes it, so each one is logged once, after it succeeded. A new
/// or reset password also ends the account's other sessions at once, instead of at their next refresh.
/// </summary>
internal sealed class AppUserManager(
    IUserStore<AppUser> store,
    IOptions<IdentityOptions> optionsAccessor,
    IPasswordHasher<AppUser> passwordHasher,
    IEnumerable<IUserValidator<AppUser>> userValidators,
    IEnumerable<IPasswordValidator<AppUser>> passwordValidators,
    ILookupNormalizer keyNormalizer,
    IdentityErrorDescriber errors,
    IServiceProvider services,
    ILogger<UserManager<AppUser>> logger,
    SecurityLog securityLog,
    IHttpContextAccessor http)
    : UserManager<AppUser>(store, optionsAccessor, passwordHasher, userValidators, passwordValidators, keyNormalizer, errors, services, logger)
{
    public override async Task<IdentityResult> ChangePasswordAsync(AppUser user, string currentPassword, string newPassword) =>
        await PasswordChangedAsync(user, await base.ChangePasswordAsync(user, currentPassword, newPassword), "changed");

    public override async Task<IdentityResult> ResetPasswordAsync(AppUser user, string token, string newPassword) =>
        await PasswordChangedAsync(user, await base.ResetPasswordAsync(user, token, newPassword), "reset");

    public override async Task<IdentityResult> AddPasswordAsync(AppUser user, string password) =>
        Logged(await base.AddPasswordAsync(user, password), () => securityLog.PasswordChanged(user.Id, "added"));

    public override async Task<IdentityResult> RemovePasswordAsync(AppUser user) =>
        Logged(await base.RemovePasswordAsync(user), () => securityLog.PasswordChanged(user.Id, "removed"));

    public override async Task<IdentityResult> ChangeEmailAsync(AppUser user, string newEmail, string token) =>
        Logged(await base.ChangeEmailAsync(user, newEmail, token), () => securityLog.EmailChanged(user.Id));

    public override async Task<IdentityResult> SetTwoFactorEnabledAsync(AppUser user, bool enabled)
    {
        var wasEnabled = await GetTwoFactorEnabledAsync(user);
        var result = await base.SetTwoFactorEnabledAsync(user, enabled);
        return wasEnabled == enabled ? result : Logged(result, () => securityLog.TwoFactorChanged(user.Id, enabled ? "enabled" : "disabled"));
    }

    public override async Task<IdentityResult> ResetAuthenticatorKeyAsync(AppUser user) =>
        Logged(await base.ResetAuthenticatorKeyAsync(user), () => securityLog.TwoFactorChanged(user.Id, "authenticator key reset"));

    public override async Task<IEnumerable<string>?> GenerateNewTwoFactorRecoveryCodesAsync(AppUser user, int number)
    {
        var codes = await base.GenerateNewTwoFactorRecoveryCodesAsync(user, number);
        if (codes is not null)
        {
            securityLog.TwoFactorChanged(user.Id, "recovery codes replaced");
        }

        return codes;
    }

    public override async Task<IdentityResult> RedeemTwoFactorRecoveryCodeAsync(AppUser user, string code) =>
        Logged(await base.RedeemTwoFactorRecoveryCodeAsync(user, code), () => securityLog.TwoFactorChanged(user.Id, "recovery code used"));

    public override async Task<IdentityResult> AddOrUpdatePasskeyAsync(AppUser user, UserPasskeyInfo passkey) =>
        Logged(await base.AddOrUpdatePasskeyAsync(user, passkey), () => securityLog.PasskeyChanged(user.Id, "added or updated"));

    public override async Task<IdentityResult> RemovePasskeyAsync(AppUser user, byte[] credentialId) =>
        Logged(await base.RemovePasskeyAsync(user, credentialId), () => securityLog.PasskeyChanged(user.Id, "removed"));

    public override async Task<IdentityResult> AddLoginAsync(AppUser user, UserLoginInfo login) =>
        Logged(await base.AddLoginAsync(user, login), () => securityLog.LoginChanged(user.Id, login.LoginProvider, "linked"));

    public override async Task<IdentityResult> RemoveLoginAsync(AppUser user, string loginProvider, string providerKey) =>
        Logged(await base.RemoveLoginAsync(user, loginProvider, providerKey), () => securityLog.LoginChanged(user.Id, loginProvider, "unlinked"));

    public override async Task<IdentityResult> DeleteAsync(AppUser user) =>
        Logged(await base.DeleteAsync(user), () => securityLog.AccountDeleted(user.Id));

    private async Task<IdentityResult> PasswordChangedAsync(AppUser user, IdentityResult result, string how)
    {
        if (!result.Succeeded)
        {
            return result;
        }

        securityLog.PasswordChanged(user.Id, how);

        // Whoever knew the old password is signed out everywhere now. The session that made the
        // change keeps working until its access token expires, as Identity has always done.
        var principal = http.HttpContext?.User;
        var keep = principal is not null && GetUserId(principal) == user.Id ? UserSessions.IdOf(principal) : null;
        var sessions = http.HttpContext?.RequestServices.GetService<UserSessions>();
        if (sessions is not null)
        {
            foreach (var id in await sessions.RevokeAllAsync(user.Id, keep))
            {
                securityLog.SessionRevoked(user.Id, id, $"password {how}");
            }
        }

        return result;
    }

    private static IdentityResult Logged(IdentityResult result, Action log)
    {
        if (result.Succeeded)
        {
            log();
        }

        return result;
    }
}
