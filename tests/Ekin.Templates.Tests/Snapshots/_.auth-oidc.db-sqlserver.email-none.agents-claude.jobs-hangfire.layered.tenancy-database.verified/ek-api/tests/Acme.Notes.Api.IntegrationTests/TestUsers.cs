using System.Net.Http.Headers;

namespace Acme.Notes.Api.IntegrationTests;

/// <summary>Endpoints that tests about signing in call, whatever the features are.</summary>
internal static class TestEndpoints
{
    /// <summary>A read that needs a signed-in user and works in their organization.</summary>
    public const string SignedIn = "/v1/notes";
}

internal sealed record TestUser(string Id, string Email, string AccessToken, HttpClient Client);

internal static class TestUsers
{
    /// <summary>A new user at the provider: a fresh subject with a valid access token carrying <paramref name="roles"/>.</summary>
    public static Task<TestUser> SignInNewUserAsync(ApiFactory api, params string[] roles)
    {
        var id = Guid.NewGuid().ToString();
        var email = $"user-{Guid.NewGuid():N}@example.com";
        var token = TestTokens.Create(TestTokens.Issuer, TestTokens.Audience, new() { ["sub"] = id, ["email"] = email, ["email_verified"] = true, ["roles"] = roles });
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return Task.FromResult(new TestUser(id, email, token, client));
    }
}
