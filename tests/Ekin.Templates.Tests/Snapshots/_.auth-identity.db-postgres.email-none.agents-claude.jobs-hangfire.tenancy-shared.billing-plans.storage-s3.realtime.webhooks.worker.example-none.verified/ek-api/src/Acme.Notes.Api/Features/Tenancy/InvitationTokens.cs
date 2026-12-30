using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;

namespace Acme.Notes.Api.Features.Tenancy;

/// <summary>Invitation tokens: 256 random bits, of which only a SHA-256 hash is stored.</summary>
internal static class InvitationTokens
{
    public static (string Token, byte[] Hash) Generate()
    {
        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        return (token, Hash(token));
    }

    /// <summary>
    /// A plain hash is enough: the token is random and long, so it cannot be guessed from its hash,
    /// and looking it up by hash needs no stored id.
    /// </summary>
    public static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
