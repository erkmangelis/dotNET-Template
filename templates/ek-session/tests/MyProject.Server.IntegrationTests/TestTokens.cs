using System.Security.Cryptography;

namespace MyProject.Server.IntegrationTests;

/// <summary>Signs access tokens the way an identity provider would, with a key made up for this test run.</summary>
internal static class TestTokens
{
    public static readonly AuthOptions Options = new()
    {
        SigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        Issuer = "https://id.example.com",
        Audience = "ek-app-slug",
    };

    public static string For(string userId, string name, DateTime? issuedAt = null) =>
        DevelopmentTokens.Issue(Options, userId, name, TimeSpan.FromMinutes(10), issuedAt ?? DateTime.UtcNow);
}
