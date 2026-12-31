namespace Acme.Notes.Api.Features.Auth;

/// <summary>
/// Security events, all in one log category (<see cref="Category"/>), so they can be sent to a sink
/// of their own, kept longer and alerted on. Each event has a fixed event id and the same fields:
/// who (a user id, never an email or a secret), which session, and the caller's IP address.
/// See docs/account-security.md.
/// </summary>
internal sealed partial class SecurityLog(ILoggerFactory loggers, IHttpContextAccessor http)
{
    /// <summary>The log category every security event is written under.</summary>
    public const string Category = "Acme.Notes.Security";

    private readonly ILogger _logger = loggers.CreateLogger(Category);

    private string Ip => http.HttpContext?.Connection.RemoteIpAddress?.ToString() ?? "-";

    public void SignedIn(string userId, Guid sessionId, string method) => LogSignedIn(_logger, userId, sessionId, method, Ip);

    public void SignInFailed(string? userId, string reason) => LogSignInFailed(_logger, userId ?? "-", reason, Ip);

    public void SignedOut(string userId, Guid sessionId) => LogSignedOut(_logger, userId, sessionId, Ip);

    public void SessionRevoked(string userId, Guid sessionId, string by) => LogSessionRevoked(_logger, userId, sessionId, by, Ip);

    public void Reauthenticated(string userId, Guid sessionId, string method) => LogReauthenticated(_logger, userId, sessionId, method, Ip);

    public void ReauthenticationFailed(string userId, Guid? sessionId, string reason) => LogReauthenticationFailed(_logger, userId, sessionId, reason, Ip);

    public void PasswordChanged(string userId, string how) => LogPasswordChanged(_logger, userId, how, Ip);

    public void BreachedPasswordRefused(string? userId) => LogBreachedPasswordRefused(_logger, userId ?? "-", Ip);

    public void EmailChanged(string userId) => LogEmailChanged(_logger, userId, Ip);

    public void TwoFactorChanged(string userId, string change) => LogTwoFactorChanged(_logger, userId, change, Ip);

    public void PasskeyChanged(string userId, string change) => LogPasskeyChanged(_logger, userId, change, Ip);

    public void LoginChanged(string userId, string provider, string change) => LogLoginChanged(_logger, userId, provider, change, Ip);

    public void AccountDeleted(string userId) => LogAccountDeleted(_logger, userId, Ip);

    [LoggerMessage(EventId = 1000, EventName = "SignedIn", Level = LogLevel.Information,
        Message = "Sign-in: user {UserId} started session {SessionId} with {Method} from {IpAddress}")]
    private static partial void LogSignedIn(ILogger logger, string userId, Guid sessionId, string method, string ipAddress);

    [LoggerMessage(EventId = 1001, EventName = "SignInFailed", Level = LogLevel.Warning,
        Message = "Sign-in failed: user {UserId}, {Reason}, from {IpAddress}")]
    private static partial void LogSignInFailed(ILogger logger, string userId, string reason, string ipAddress);

    [LoggerMessage(EventId = 1002, EventName = "SignedOut", Level = LogLevel.Information,
        Message = "Sign-out: user {UserId} ended session {SessionId} from {IpAddress}")]
    private static partial void LogSignedOut(ILogger logger, string userId, Guid sessionId, string ipAddress);

    [LoggerMessage(EventId = 1003, EventName = "SessionRevoked", Level = LogLevel.Information,
        Message = "Session revoked: session {SessionId} of user {UserId}, by {RevokedBy}, from {IpAddress}")]
    private static partial void LogSessionRevoked(ILogger logger, string userId, Guid sessionId, string revokedBy, string ipAddress);

    [LoggerMessage(EventId = 1004, EventName = "Reauthenticated", Level = LogLevel.Information,
        Message = "Re-authentication: user {UserId} confirmed session {SessionId} with {Method} from {IpAddress}")]
    private static partial void LogReauthenticated(ILogger logger, string userId, Guid sessionId, string method, string ipAddress);

    [LoggerMessage(EventId = 1005, EventName = "ReauthenticationFailed", Level = LogLevel.Warning,
        Message = "Re-authentication failed: user {UserId}, session {SessionId}, {Reason}, from {IpAddress}")]
    private static partial void LogReauthenticationFailed(ILogger logger, string userId, Guid? sessionId, string reason, string ipAddress);

    [LoggerMessage(EventId = 1010, EventName = "PasswordChanged", Level = LogLevel.Information,
        Message = "Password {Change}: user {UserId} from {IpAddress}")]
    private static partial void LogPasswordChanged(ILogger logger, string userId, string change, string ipAddress);

    [LoggerMessage(EventId = 1011, EventName = "BreachedPasswordRefused", Level = LogLevel.Information,
        Message = "Breached password refused: user {UserId} from {IpAddress}")]
    private static partial void LogBreachedPasswordRefused(ILogger logger, string userId, string ipAddress);

    [LoggerMessage(EventId = 1012, EventName = "EmailChanged", Level = LogLevel.Information,
        Message = "Email changed: user {UserId} from {IpAddress}")]
    private static partial void LogEmailChanged(ILogger logger, string userId, string ipAddress);

    [LoggerMessage(EventId = 1013, EventName = "TwoFactorChanged", Level = LogLevel.Information,
        Message = "Two-factor {Change}: user {UserId} from {IpAddress}")]
    private static partial void LogTwoFactorChanged(ILogger logger, string userId, string change, string ipAddress);

    [LoggerMessage(EventId = 1014, EventName = "PasskeyChanged", Level = LogLevel.Information,
        Message = "Passkey {Change}: user {UserId} from {IpAddress}")]
    private static partial void LogPasskeyChanged(ILogger logger, string userId, string change, string ipAddress);

    [LoggerMessage(EventId = 1015, EventName = "LoginChanged", Level = LogLevel.Information,
        Message = "External login {Provider} {Change}: user {UserId} from {IpAddress}")]
    private static partial void LogLoginChanged(ILogger logger, string userId, string provider, string change, string ipAddress);

    [LoggerMessage(EventId = 1016, EventName = "AccountDeleted", Level = LogLevel.Information,
        Message = "Account deleted: user {UserId} from {IpAddress}")]
    private static partial void LogAccountDeleted(ILogger logger, string userId, string ipAddress);
}
