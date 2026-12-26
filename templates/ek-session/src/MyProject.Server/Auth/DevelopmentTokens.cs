using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace MyProject.Server.Auth;

/// <summary>
/// Test tokens for Development: <c>POST /dev/token?name=Ada</c> returns a token the server
/// accepts, so the test page and local clients work before an identity provider is set up.
/// Mapped only in Development and only with a shared signing key; it never exists in Production.
/// </summary>
internal static class DevelopmentTokens
{
    /// <summary>In Development with no key and no authority, a random key for this run, so no secret sits in a file.</summary>
    public static void UseRandomKeyWhenUnset(AuthOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Authority) && string.IsNullOrWhiteSpace(options.SigningKey))
        {
            options.SigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            options.Issuer = string.IsNullOrWhiteSpace(options.Issuer) ? "ek-app-slug-development" : options.Issuer;
        }
    }

    public static string Issue(AuthOptions options, string userId, string name, TimeSpan lifetime, DateTime now) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = options.Issuer,
            Audience = options.Audience,
            IssuedAt = now,
            NotBefore = now,
            Expires = now + lifetime,
            Claims = new Dictionary<string, object> { ["sub"] = userId, ["name"] = name },
            SigningCredentials = new SigningCredentials(TokenValidator.SigningKeyOf(options), SecurityAlgorithms.HmacSha256),
        });

    public static IEndpointRouteBuilder MapDevelopmentTokens(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/dev/token", (string? name, IOptions<AuthOptions> options, TimeProvider time) =>
        {
            if (string.IsNullOrWhiteSpace(options.Value.SigningKey))
            {
                return Results.Problem("Development tokens need Auth:SigningKey; with Auth:Authority, get a token from your provider.", statusCode: StatusCodes.Status404NotFound);
            }

            var display = string.IsNullOrWhiteSpace(name) ? "Guest" : name.Trim();
            var token = Issue(options.Value, $"dev-{Guid.NewGuid():N}", display, TimeSpan.FromHours(1), time.GetUtcNow().UtcDateTime);
            return Results.Ok(new { token });
        });
        return endpoints;
    }
}
