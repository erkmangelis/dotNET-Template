using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Acme.Live.Server.Auth;

/// <summary>Who a valid access token says the client is.</summary>
internal sealed record ClientIdentity(string UserId, string? Name);

/// <summary>
/// Checks the access token in a hello: signature, issuer, audience and expiry. Runs on every
/// hello, so a resume after the token has run out is refused like a new connection would be.
/// </summary>
internal sealed partial class TokenValidator
{
    private readonly JsonWebTokenHandler _handler = new() { MapInboundClaims = false };
    private readonly TokenValidationParameters _parameters;
    private readonly ILogger<TokenValidator> _logger;

    public TokenValidator(IOptions<AuthOptions> options, ILogger<TokenValidator> logger)
    {
        var auth = options.Value;
        _logger = logger;
        _parameters = new TokenValidationParameters
        {
            ValidAudience = auth.Audience,
            ClockSkew = TimeSpan.FromSeconds(auth.ClockSkewSeconds),
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            NameClaimType = "name",
        };
        if (!string.IsNullOrWhiteSpace(auth.Authority))
        {
            var authority = auth.Authority.TrimEnd('/');
            _parameters.ValidIssuer = authority;
            _parameters.ConfigurationManager = new ConfigurationManager<OpenIdConnectConfiguration>(
                $"{authority}/.well-known/openid-configuration",
                new OpenIdConnectConfigurationRetriever(),
                new HttpDocumentRetriever { RequireHttps = true });
        }
        else
        {
            _parameters.ValidIssuer = auth.Issuer;
            _parameters.IssuerSigningKey = SigningKeyOf(auth);
            _parameters.ValidAlgorithms = [SecurityAlgorithms.HmacSha256];
        }
    }

    public static SymmetricSecurityKey SigningKeyOf(AuthOptions options) => new(Convert.FromBase64String(options.SigningKey!));

    /// <summary>The identity in <paramref name="token"/>, or null when it is missing or not valid here.</summary>
    public async Task<ClientIdentity?> ValidateAsync(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 8192)
        {
            return null;
        }

        var result = await _handler.ValidateTokenAsync(token, _parameters);
        if (!result.IsValid)
        {
            LogRefused(_logger, result.Exception);
            return null;
        }

        var claims = result.ClaimsIdentity;
        return claims.FindFirst("sub")?.Value is { Length: > 0 } subject
            ? new ClientIdentity(subject, claims.FindFirst("name")?.Value ?? claims.FindFirst("preferred_username")?.Value)
            : null;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Refused an access token")]
    private static partial void LogRefused(ILogger logger, Exception? exception);
}
