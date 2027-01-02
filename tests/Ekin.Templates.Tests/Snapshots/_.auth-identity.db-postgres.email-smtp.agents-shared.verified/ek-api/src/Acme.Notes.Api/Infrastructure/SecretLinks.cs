using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;

namespace Acme.Notes.Api.Infrastructure;

/// <summary>
/// A new secret link: <see cref="Token"/> goes in the link and nowhere else in the clear,
/// <see cref="Hash"/> is what you store and look the link up by, and <see cref="Sealed"/> is the
/// token encrypted with the app's data protection keys, for when the app must repeat the link later
/// (in a reminder email). Store <see cref="Sealed"/> only when you need that, and mark both stored
/// properties <c>[NotAudited]</c>.
/// </summary>
/// <param name="Token">The secret, 43 URL-safe characters (256 random bits).</param>
/// <param name="Hash">Its SHA-256, 32 bytes.</param>
/// <param name="Sealed">The token sealed for its purpose; <see cref="SecretLinks.Reveal"/> opens it.</param>
internal sealed record SecretLink(string Token, byte[] Hash, string Sealed);

/// <summary>
/// Links that let someone without an account reach one thing: a booking to change, a ticket to
/// answer, a form to finish. Whoever holds the link gets in, so the token is long and random, the
/// database keeps only its hash (a leaked backup opens nothing), and anything that is not a well-formed
/// token is turned away before a query. An unknown or malformed link answers 404, never a different
/// error, so a guess learns nothing. See docs/public-access.md.
/// </summary>
internal sealed class SecretLinks(IDataProtectionProvider protection)
{
    /// <summary>The length of a token: 32 random bytes in base64url without padding.</summary>
    public const int TokenLength = 43;

    /// <summary>The length of a stored hash, in bytes.</summary>
    public const int HashLength = 32;

    private const int TokenBytes = 32;

    /// <summary>
    /// A new link for <paramref name="purpose"/> (such as <c>"bookings.manage"</c>). The purpose seals
    /// the token, so a sealed token from one feature cannot be opened as another's.
    /// </summary>
    public SecretLink New(string purpose)
    {
        var token = Base64Url(RandomNumberGenerator.GetBytes(TokenBytes));
        return new SecretLink(token, HashOf(token), Protector(purpose).Protect(token));
    }

    /// <summary>The token <see cref="New"/> sealed for <paramref name="purpose"/>, to put in a link again.</summary>
    /// <exception cref="CryptographicException">The text was not sealed for this purpose with this app's keys.</exception>
    public string Reveal(string purpose, string sealedToken) => Protector(purpose).Unprotect(sealedToken);

    /// <summary>
    /// The hash to look a link up by, or false when <paramref name="token"/> cannot be a token: wrong
    /// length or a character outside base64url. Answer 404 then, as for a token nobody has.
    /// </summary>
    public static bool TryHash(string? token, out byte[] hash)
    {
        if (token is not { Length: TokenLength } || !token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            hash = [];
            return false;
        }

        hash = HashOf(token);
        return true;
    }

    /// <summary>
    /// Whether <paramref name="token"/> is the one whose hash is <paramref name="storedHash"/>, in
    /// constant time. For a link that names its row by id and carries the token beside it.
    /// </summary>
    public static bool Matches(string? token, byte[] storedHash) =>
        TryHash(token, out var hash) && CryptographicOperations.FixedTimeEquals(hash, storedHash);

    // One SHA-256 is enough: the token has 256 random bits, so there is nothing to guess and no
    // point in a slow password hash. What matters is that the stored value opens nothing.
    private static byte[] HashOf(string token) => SHA256.HashData(Encoding.ASCII.GetBytes(token));

    private IDataProtector Protector(string purpose) =>
        protection.CreateProtector("Acme.Notes.SecretLinks", purpose);

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
