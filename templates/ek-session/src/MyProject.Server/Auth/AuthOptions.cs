using System.ComponentModel.DataAnnotations;

namespace MyProject.Server.Auth;

/// <summary>
/// Where access tokens come from, bound from the <c>Auth</c> section. Set <see cref="Authority"/>
/// for an OpenID Connect provider (Keycloak, Auth0, Entra ID, an ek-api with --auth oidc): its
/// signing keys are read from its discovery document and refreshed as it rotates them. Or set
/// <see cref="SigningKey"/> for tokens signed with a shared secret (HS256) by a service you run.
/// </summary>
internal sealed class AuthOptions
{
    public const string SectionName = "Auth";

    /// <summary>The token issuer's URL, such as https://id.example.com/realms/games. Tokens must name it as <c>iss</c>.</summary>
    public string? Authority { get; set; }

    /// <summary>A base64 secret of at least 32 bytes for HS256 tokens. In Development an empty one is made up at start.</summary>
    public string? SigningKey { get; set; }

    /// <summary>With <see cref="SigningKey"/>: the <c>iss</c> tokens must carry.</summary>
    public string? Issuer { get; set; }

    /// <summary>The <c>aud</c> tokens must carry, so a token for another service is no use here.</summary>
    [Required]
    public string Audience { get; set; } = "";

    /// <summary>Leeway for clocks that are slightly off, when checking expiry.</summary>
    [Range(0, 300)]
    public int ClockSkewSeconds { get; set; } = 30;

    public static bool AreValid(AuthOptions options) =>
        (string.IsNullOrWhiteSpace(options.Authority), string.IsNullOrWhiteSpace(options.SigningKey)) switch
        {
            (false, true) => Uri.TryCreate(options.Authority, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps,
            (true, false) => DecodesToEnough(options.SigningKey!) && !string.IsNullOrWhiteSpace(options.Issuer),
            _ => false,
        };

    private static bool DecodesToEnough(string key)
    {
        var bytes = new byte[key.Length];
        return Convert.TryFromBase64String(key, bytes, out var length) && length >= 32;
    }
}
