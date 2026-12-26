using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Acme.Notes.Api.Features.Auth;

/// <summary>One signed-in device or browser, as <c>GET /v1/auth/sessions</c> lists it.</summary>
public sealed record SessionResponse(
    Guid Id,
    string Method,
    string? UserAgent,
    string? IpAddress,
    DateTimeOffset SignedInAt,
    DateTimeOffset LastSeenAt,
    bool Current);

/// <summary>
/// Proof that the person at this session is still the account's owner: the password (plus a code
/// when two-factor sign-in is on), a code alone for an account without a password, or a passkey
/// assertion from <c>/v1/auth/passkeys/request-options</c>.
/// </summary>
public sealed record ReauthenticateRequest
{
    [StringLength(1024)]
    public string? Password { get; init; }

    [StringLength(16)]
    public string? TwoFactorCode { get; init; }

    [StringLength(32)]
    public string? TwoFactorRecoveryCode { get; init; }

    /// <summary>The JSON of <c>navigator.credentials.get()</c>, as for a passkey sign-in.</summary>
    public JsonElement? PasskeyCredential { get; init; }
}

/// <summary>
/// A sign-in, kept on the server so the user can see it and end it. Every bearer token, refresh
/// token and cookie carries its id (<see cref="UserSessions.ClaimType"/>); once it is revoked, they
/// all stop working on their next request. It also remembers when the user last proved who they
/// are, for the changes that ask again (<see cref="RecentSignIn.RequireRecentSignIn"/>).
/// </summary>
internal sealed class UserSession
{
    public const int UserAgentMaxLength = 256;

    public Guid Id { get; init; }

    public required string UserId { get; init; }

    /// <summary>How the user signed in: pwd, mfa, passkey or an external provider's name.</summary>
    public required string Method { get; init; }

    public string? UserAgent { get; init; }

    public string? IpAddress { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>When the user last proved who they are: the sign-in, or a later re-authentication.</summary>
    public DateTimeOffset AuthenticatedAt { get; set; }

    /// <summary>The last request or refresh, to a few minutes.</summary>
    public DateTimeOffset LastSeenAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }
}

internal sealed class UserSessionConfiguration : IEntityTypeConfiguration<UserSession>
{
    public void Configure(EntityTypeBuilder<UserSession> builder)
    {
        builder.HasKey(session => session.Id);
        builder.Property(session => session.Id).ValueGeneratedNever();
        builder.Property(session => session.UserId).HasMaxLength(450);
        builder.Property(session => session.Method).HasMaxLength(64);
        builder.Property(session => session.UserAgent).HasMaxLength(UserSession.UserAgentMaxLength);
        builder.Property(session => session.IpAddress).HasMaxLength(45);
        builder.HasIndex(session => session.UserId);

        // Deleting the account deletes its sessions.
        builder.HasOne<AppUser>().WithMany().HasForeignKey(session => session.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>Starts, checks and ends <see cref="UserSession"/>s.</summary>
internal sealed class UserSessions(AppDbContext db, TimeProvider time, IHttpContextAccessor http)
{
    /// <summary>The claim that carries the session id in every token and cookie.</summary>
    public const string ClaimType = "user_session";

    /// <summary>As long as a refresh token or a sliding cookie lasts: a session unseen for longer is over.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(14);

    /// <summary>How long after proving who they are a user may make a sensitive change.</summary>
    public static readonly TimeSpan RecentFor = TimeSpan.FromMinutes(5);

    // Requests within this long of the last one do not write LastSeenAt again.
    private static readonly TimeSpan _seenResolution = TimeSpan.FromMinutes(1);

    private const string CheckedKey = "UserSessions.Checked";

    public static Guid? IdOf(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(ClaimType), out var id) ? id : null;

    /// <summary>Records a new sign-in and drops the user's ended ones.</summary>
    public async Task<UserSession> StartAsync(string userId, string method)
    {
        var now = time.GetUtcNow();
        var cutoff = now - Lifetime;
        await db.UserSessions
            .Where(session => session.UserId == userId && (session.RevokedAt != null || session.LastSeenAt < cutoff))
            .ExecuteDeleteAsync();

        var request = http.HttpContext?.Request;
        var userAgent = request?.Headers.UserAgent.ToString();
        var session = new UserSession
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            Method = method.Length > 64 ? method[..64] : method,
            UserAgent = string.IsNullOrEmpty(userAgent) ? null : userAgent[..Math.Min(userAgent.Length, UserSession.UserAgentMaxLength)],
            IpAddress = http.HttpContext?.Connection.RemoteIpAddress?.ToString(),
            CreatedAt = now,
            AuthenticatedAt = now,
            LastSeenAt = now,
        };
        db.UserSessions.Add(session);
        await db.SaveChangesAsync();
        return session;
    }

    /// <summary>The user's session <paramref name="id"/> while it is neither revoked nor expired.</summary>
    public Task<UserSession?> FindActiveAsync(Guid id, string userId)
    {
        var cutoff = time.GetUtcNow() - Lifetime;
        return db.UserSessions.AsNoTracking().SingleOrDefaultAsync(session =>
            session.Id == id && session.UserId == userId && session.RevokedAt == null && session.LastSeenAt >= cutoff);
    }

    /// <summary>
    /// False when <paramref name="principal"/> carries a session that was revoked or has expired.
    /// Principals without one (API keys, support sessions, tokens from before sessions) pass.
    /// Checked once per request, and the session's LastSeenAt moves on.
    /// </summary>
    public async Task<bool> IsActiveAsync(ClaimsPrincipal principal)
    {
        if (IdOf(principal) is not { } id)
        {
            return true;
        }

        var items = http.HttpContext?.Items;
        if (items?[CheckedKey] is bool checkedBefore)
        {
            return checkedBefore;
        }

        var session = await FindActiveAsync(id, principal.GetUserId());
        if (session is not null)
        {
            await SeenAsync(session.Id, session.LastSeenAt, force: false);
        }

        items?[CheckedKey] = session is not null;
        return session is not null;
    }

    /// <summary>True when this request came with a token or cookie of a revoked or expired session.</summary>
    public static bool CameWithEndedSession(HttpContext context) => context.Items[CheckedKey] is false;

    /// <summary>Moves LastSeenAt to now, at most once a minute unless <paramref name="force"/>.</summary>
    public async Task SeenAsync(Guid id, DateTimeOffset lastSeenAt, bool force)
    {
        var now = time.GetUtcNow();
        if (force || now - lastSeenAt >= _seenResolution)
        {
            await db.UserSessions.Where(session => session.Id == id).ExecuteUpdateAsync(set => set.SetProperty(session => session.LastSeenAt, now));
        }
    }

    /// <summary>True when the caller's session proved who they are within <see cref="RecentFor"/>.</summary>
    public async Task<bool> IsRecentAsync(ClaimsPrincipal principal)
    {
        if (IdOf(principal) is not { } id || await FindActiveAsync(id, principal.GetUserId()) is not { } session)
        {
            return false;
        }

        return time.GetUtcNow() - session.AuthenticatedAt <= RecentFor;
    }

    public async Task MarkAuthenticatedAsync(Guid id) =>
        await db.UserSessions.Where(session => session.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(session => session.AuthenticatedAt, time.GetUtcNow()));

    public async Task<IReadOnlyList<UserSession>> ListActiveAsync(string userId)
    {
        var cutoff = time.GetUtcNow() - Lifetime;
        return await db.UserSessions.AsNoTracking()
            .Where(session => session.UserId == userId && session.RevokedAt == null && session.LastSeenAt >= cutoff)
            .OrderByDescending(session => session.LastSeenAt)
            .ToListAsync();
    }

    /// <summary>Ends one of the user's sessions. False when it is not theirs or already over.</summary>
    public async Task<bool> RevokeAsync(string userId, Guid id)
    {
        var now = time.GetUtcNow();
        return await db.UserSessions
            .Where(session => session.Id == id && session.UserId == userId && session.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(session => session.RevokedAt, now)) > 0;
    }

    /// <summary>Ends every session of the user except <paramref name="keep"/>. Returns the ones it ended.</summary>
    public async Task<IReadOnlyList<Guid>> RevokeAllAsync(string userId, Guid? keep)
    {
        var now = time.GetUtcNow();
        var ended = await db.UserSessions
            .Where(session => session.UserId == userId && session.RevokedAt == null && session.Id != keep)
            .Select(session => session.Id)
            .ToListAsync();
        if (ended.Count > 0)
        {
            await db.UserSessions
                .Where(session => ended.Contains(session.Id))
                .ExecuteUpdateAsync(set => set.SetProperty(session => session.RevokedAt, now));
        }

        return ended;
    }
}

/// <summary>Sensitive changes ask for a recent sign-in: within <see cref="UserSessions.RecentFor"/> of proving who the user is.</summary>
internal static class RecentSignIn
{
    /// <summary>
    /// Lets the endpoint through only when the caller proved who they are within
    /// <see cref="UserSessions.RecentFor"/>, by signing in or with <c>POST /v1/auth/reauthenticate</c>. Others get 403.
    /// </summary>
    public static TBuilder RequireRecentSignIn<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
            await context.HttpContext.RequestServices.GetRequiredService<UserSessions>().IsRecentAsync(context.HttpContext.User)
                ? await next(context)
                : ReauthenticationRequired());

    /// <summary>
    /// The same check for Identity's own endpoints, but only for the requests that change how the
    /// account signs in: a new email, and turning two-factor sign-in on or off or resetting its keys.
    /// </summary>
    public static TBuilder RequireRecentSignInForSensitiveChanges<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
            !context.Arguments.Any(IsSensitiveChange)
            || await context.HttpContext.RequestServices.GetRequiredService<UserSessions>().IsRecentAsync(context.HttpContext.User)
                ? await next(context)
                : ReauthenticationRequired());

    private static bool IsSensitiveChange(object? argument) => argument switch
    {
        InfoRequest info => !string.IsNullOrEmpty(info.NewEmail),
        TwoFactorRequest twoFactor => twoFactor.Enable.HasValue || twoFactor.ResetSharedKey || twoFactor.ResetRecoveryCodes,
        _ => false,
    };

    public static ProblemHttpResult ReauthenticationRequired() =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status403Forbidden,
            title: "Confirm it is you",
            detail: "This change needs a recent sign-in. Confirm your password or passkey with POST /v1/auth/reauthenticate, then try again.",
            extensions: new Dictionary<string, object?> { ["code"] = "reauthentication_required" });
}

/// <summary>Listing and ending sessions, signing out and re-authenticating, under <c>/v1/auth</c>.</summary>
internal static class UserSessionEndpoints
{
    public static IEndpointRouteBuilder MapUserSessionEndpoints(this IEndpointRouteBuilder auth)
    {
        var sessions = auth.MapGroup("/sessions").RequireAuthorization();
        sessions.MapGet("/", ListAsync).WithSummary("List your active sessions: devices and browsers that are signed in");
        sessions.MapDelete("/{id:guid}", RevokeAsync).WithSummary("End one of your sessions; its tokens and cookie stop working");
        sessions.MapDelete("/", RevokeOthersAsync).WithSummary("End every session but this one");

        auth.MapPost("/logout", LogoutAsync)
            .RequireAuthorization()
            .WithSummary("End this session: the cookie, or the bearer and refresh tokens");
        auth.MapPost("/reauthenticate", ReauthenticateAsync)
            .RequireAuthorization()
            .WithSummary("Confirm it is you before a sensitive change (new email, two-factor, passkeys, deleting the account)");

        return auth;
    }

    private static async Task<Ok<SessionResponse[]>> ListAsync(ClaimsPrincipal user, UserSessions sessions)
    {
        var current = UserSessions.IdOf(user);
        var active = await sessions.ListActiveAsync(user.GetUserId());
        return TypedResults.Ok(active
            .Select(session => new SessionResponse(session.Id, session.Method, session.UserAgent, session.IpAddress, session.CreatedAt, session.LastSeenAt, session.Id == current))
            .ToArray());
    }

    private static async Task<Results<NoContent, NotFound>> RevokeAsync(Guid id, ClaimsPrincipal user, UserSessions sessions, SecurityLog log)
    {
        var userId = user.GetUserId();
        if (!await sessions.RevokeAsync(userId, id))
        {
            return TypedResults.NotFound();
        }

        log.SessionRevoked(userId, id, "user");
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> RevokeOthersAsync(ClaimsPrincipal user, UserSessions sessions, SecurityLog log)
    {
        var userId = user.GetUserId();
        foreach (var id in await sessions.RevokeAllAsync(userId, keep: UserSessions.IdOf(user)))
        {
            log.SessionRevoked(userId, id, "user");
        }

        return TypedResults.NoContent();
    }

    private static async Task<NoContent> LogoutAsync(HttpContext context, ClaimsPrincipal user, UserSessions sessions, SecurityLog log)
    {
        if (UserSessions.IdOf(user) is { } id && await sessions.RevokeAsync(user.GetUserId(), id))
        {
            log.SignedOut(user.GetUserId(), id);
        }

        // Removes the cookie, if this session has one; a bearer token simply stops working.
        await context.SignOutAsync(IdentityConstants.ApplicationScheme);
        return TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> ReauthenticateAsync(
        ReauthenticateRequest request,
        ClaimsPrincipal principal,
        UserManager<AppUser> users,
        SignInManager<AppUser> signIn,
        UserSessions sessions,
        SecurityLog log)
    {
        if (await users.GetUserAsync(principal) is not { } user)
        {
            return TypedResults.NotFound();
        }

        if (UserSessions.IdOf(principal) is not { } sessionId)
        {
            // A token from before sessions, or a support session: only a new sign-in will do.
            log.ReauthenticationFailed(user.Id, null, "no session");
            return SignInAgain();
        }

        var (method, failure) = await VerifyAsync(request, user, users, signIn);
        if (failure is not null)
        {
            log.ReauthenticationFailed(user.Id, sessionId, failure);
            return failure == "sign in again"
                ? SignInAgain()
                : TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Not confirmed", detail: "That did not match. Try again.");
        }

        await sessions.MarkAuthenticatedAsync(sessionId);
        log.Reauthenticated(user.Id, sessionId, method);
        return TypedResults.NoContent();
    }

    /// <summary>The method that proved it, or why it failed.</summary>
    private static async Task<(string Method, string? Failure)> VerifyAsync(
        ReauthenticateRequest request,
        AppUser user,
        UserManager<AppUser> users,
        SignInManager<AppUser> signIn)
    {
        if (request.PasskeyCredential is { } credential)
        {
            PasskeyAssertionResult<AppUser> assertion;
            try
            {
                assertion = await signIn.PerformPasskeyAssertionAsync(credential.GetRawText());
            }
            catch (InvalidOperationException)
            {
                return ("passkey", "no passkey request under way");
            }

            return assertion.Succeeded && assertion.User.Id == user.Id ? ("passkey", null) : ("passkey", "wrong passkey");
        }

        var hasPassword = await users.HasPasswordAsync(user);
        var hasTwoFactor = await users.GetTwoFactorEnabledAsync(user);
        if (!hasPassword && !hasTwoFactor)
        {
            // Nothing to ask for here: a passkey-only or provider-only account signs in again.
            return ("none", "sign in again");
        }

        if (hasPassword)
        {
            // Counts towards lockout like a sign-in, so this cannot be used to guess the password.
            var checkedPassword = await signIn.CheckPasswordSignInAsync(user, request.Password ?? string.Empty, lockoutOnFailure: true);
            if (!checkedPassword.Succeeded)
            {
                return ("pwd", checkedPassword.IsLockedOut ? "locked out" : "wrong password");
            }
        }

        if (hasTwoFactor)
        {
            var codeIsRight = !string.IsNullOrEmpty(request.TwoFactorCode)
                ? await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, request.TwoFactorCode)
                : !string.IsNullOrEmpty(request.TwoFactorRecoveryCode) && (await users.RedeemTwoFactorRecoveryCodeAsync(user, request.TwoFactorRecoveryCode)).Succeeded;
            if (!codeIsRight)
            {
                return ("mfa", "wrong two-factor code");
            }

            return ("mfa", null);
        }

        return ("pwd", null);
    }

    private static ProblemHttpResult SignInAgain() =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status403Forbidden,
            title: "Sign in again",
            detail: "This account has no password or authenticator to confirm. Sign in again, then make the change within five minutes.");
}

/// <summary>
/// A caller whose session ended is not signed in, so it gets 401 like any other caller without
/// credentials, never 403: clients then sign in again instead of showing "not allowed".
/// </summary>
internal sealed class EndedSessionResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult) =>
        _default.HandleAsync(
            next,
            context,
            policy,
            authorizeResult.Forbidden && UserSessions.CameWithEndedSession(context) ? PolicyAuthorizationResult.Challenge() : authorizeResult);
}

/// <summary>
/// Runs before every authorization decision: a token or cookie whose session was revoked becomes an
/// anonymous caller, so protected endpoints answer 401 and anonymous ones (such as sign-in) still work.
/// Then the role-to-permission mapping (<see cref="PermissionClaims"/>).
/// </summary>
internal sealed class ActiveSessionClaims(UserSessions sessions, PermissionClaims permissions) : IClaimsTransformation
{
    public async Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        if (principal.Identity is { IsAuthenticated: true } && !await sessions.IsActiveAsync(principal))
        {
            return new ClaimsPrincipal(new ClaimsIdentity());
        }

        return await permissions.TransformAsync(principal);
    }
}
