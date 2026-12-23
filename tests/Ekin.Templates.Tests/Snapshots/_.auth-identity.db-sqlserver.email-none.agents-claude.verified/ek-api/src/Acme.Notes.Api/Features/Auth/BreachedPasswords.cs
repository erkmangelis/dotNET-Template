using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Acme.Notes.Api.Features.Auth;

/// <summary>Settings for the breached-password check, bound from <c>BreachedPasswords</c>.</summary>
internal sealed class BreachedPasswordOptions
{
    public const string SectionName = "BreachedPasswords";

    /// <summary>Check new passwords against Have I Been Pwned. On unless turned off.</summary>
    public bool Enabled { get; set; } = true;
}

/// <summary>How many times a password appears in known breaches.</summary>
internal interface IBreachedPasswords
{
    /// <summary>The count, or null when the list could not be reached.</summary>
    Task<int?> CountAsync(string password, CancellationToken cancellationToken);
}

/// <summary>
/// The Have I Been Pwned "Pwned Passwords" range API, with k-anonymity: only the first five hex
/// characters of the password's SHA-1 leave the server, and the answer is padded, so neither the
/// service nor anyone watching learns the password or which of the ~800 matching hashes it was.
/// </summary>
internal sealed partial class PwnedPasswords(HttpClient client, ILogger<PwnedPasswords> logger) : IBreachedPasswords
{
    public const string ClientName = "PwnedPasswords";
    public const string Host = "api.pwnedpasswords.com";

    public async Task<int?> CountAsync(string password, CancellationToken cancellationToken)
    {
#pragma warning disable CA5350 // SHA-1 is what the range API indexes by; it protects nothing here.
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(password)));
#pragma warning restore CA5350
        var (prefix, suffix) = (hash[..5], hash[5..]);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"https://{Host}/range/{prefix}"));
            request.Headers.Add("Add-Padding", "true");
            using var response = await client.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            return Count(body, suffix);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or Polly.ExecutionRejectedException)
        {
            LogUnreachable(logger, exception.GetType().Name);
            return null;
        }
    }

    /// <summary>The count on the line for <paramref name="suffix"/> in a range answer ("SUFFIX:COUNT" lines), or 0.</summary>
    internal static int Count(string body, string suffix)
    {
        foreach (var line in body.AsSpan().EnumerateLines())
        {
            var colon = line.IndexOf(':');
            if (colon == suffix.Length && line[..colon].Equals(suffix, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(line[(colon + 1)..].Trim(), out var count))
            {
                return count;
            }
        }

        return 0;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The breached-password list could not be reached ({Error}); the password was accepted without the check")]
    private static partial void LogUnreachable(ILogger logger, string error);
}

/// <summary>
/// Refuses passwords that appear in known data breaches (ASVS 6.2.12), wherever a password is set:
/// registration, password change and reset. When the list cannot be reached the password is
/// accepted and a warning logged, so an outage elsewhere never stops people signing up.
/// </summary>
internal sealed class BreachedPasswordValidator(IBreachedPasswords breached, IOptionsMonitor<BreachedPasswordOptions> options, SecurityLog securityLog, IHttpContextAccessor http)
    : IPasswordValidator<AppUser>
{
    public const string ErrorCode = "BreachedPassword";

    public async Task<IdentityResult> ValidateAsync(UserManager<AppUser> manager, AppUser user, string? password)
    {
        if (!options.CurrentValue.Enabled || string.IsNullOrEmpty(password))
        {
            return IdentityResult.Success;
        }

        var count = await breached.CountAsync(password, http.HttpContext?.RequestAborted ?? CancellationToken.None);
        if (count is null or 0)
        {
            return IdentityResult.Success;
        }

        securityLog.BreachedPasswordRefused(string.IsNullOrEmpty(user.Id) ? null : user.Id);
        return IdentityResult.Failed(new IdentityError
        {
            Code = ErrorCode,
            Description = "This password has appeared in a data breach, so attackers try it first. Choose another one.",
        });
    }
}
