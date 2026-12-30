using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Notes.Api.IntegrationTests;

/// <summary>Sessions: listing and ending them, re-authentication before sensitive changes, and the security log.</summary>
public sealed class SessionTests(ApiFactory api)
{
    [Fact]
    public async Task A_sign_in_shows_up_as_the_current_session()
    {
        var user = await TestUsers.SignInNewUserAsync(api);

        var sessions = await ListAsync(user.Client);

        var session = Assert.Single(sessions);
        Assert.True(session.Current);
        Assert.Equal("pwd", session.Method);
        user.Client.Dispose();
    }

    [Fact]
    public async Task An_ended_session_stops_its_access_and_refresh_tokens()
    {
        var user = await TestUsers.SignInNewUserAsync(api);
        using var laptop = api.CreateClient();
        var laptopTokens = await TestUsers.LoginAsync(laptop, user.Email, user.Password, TestContext.Current.CancellationToken);
        laptop.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", laptopTokens.AccessToken);
        var laptopSession = (await ListAsync(user.Client)).Single(session => !session.Current);

        var ended = await user.Client.DeleteAsync($"/v1/auth/sessions/{laptopSession.Id}", TestContext.Current.CancellationToken);
        var request = await laptop.GetAsync(TestEndpoints.SignedIn, TestContext.Current.CancellationToken);
        var refresh = await laptop.PostAsJsonAsync("/v1/auth/refresh", new RefreshRequest { RefreshToken = laptopTokens.RefreshToken }, TestContext.Current.CancellationToken);
        var stillIn = await user.Client.GetAsync(TestEndpoints.SignedIn, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, ended.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, request.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
        Assert.Equal(HttpStatusCode.OK, stillIn.StatusCode);
        user.Client.Dispose();
    }

    [Fact]
    public async Task A_refreshed_token_stays_in_the_same_session()
    {
        var user = await TestUsers.SignInNewUserAsync(api);
        using var client = api.CreateClient();
        var tokens = await TestUsers.LoginAsync(client, user.Email, user.Password, TestContext.Current.CancellationToken);

        var refresh = await client.PostAsJsonAsync("/v1/auth/refresh", new RefreshRequest { RefreshToken = tokens.RefreshToken }, TestContext.Current.CancellationToken);
        var refreshed = (await refresh.Content.ReadFromJsonAsync<AccessTokenResponse>(TestContext.Current.CancellationToken))!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", refreshed.AccessToken);

        Assert.Equal(2, (await ListAsync(client)).Length);
        user.Client.Dispose();
    }

    [Fact]
    public async Task Ending_the_other_sessions_keeps_this_one()
    {
        var user = await TestUsers.SignInNewUserAsync(api);
        using var other = api.CreateClient();
        var otherTokens = await TestUsers.LoginAsync(other, user.Email, user.Password, TestContext.Current.CancellationToken);
        other.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", otherTokens.AccessToken);

        var ended = await user.Client.DeleteAsync("/v1/auth/sessions", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, ended.StatusCode);
        Assert.Single(await ListAsync(user.Client));
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync(TestEndpoints.SignedIn, TestContext.Current.CancellationToken)).StatusCode);
        user.Client.Dispose();
    }

    [Fact]
    public async Task Signing_out_ends_a_bearer_session()
    {
        var user = await TestUsers.SignInNewUserAsync(api);

        var logout = await user.Client.PostAsync("/v1/auth/logout", null, TestContext.Current.CancellationToken);
        var after = await user.Client.GetAsync(TestEndpoints.SignedIn, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
        user.Client.Dispose();
    }

    [Fact]
    public async Task Another_users_session_cannot_be_ended()
    {
        var owner = await TestUsers.SignInNewUserAsync(api);
        var stranger = await TestUsers.SignInNewUserAsync(api);
        var ownerSession = Assert.Single(await ListAsync(owner.Client));

        var response = await stranger.Client.DeleteAsync($"/v1/auth/sessions/{ownerSession.Id}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.Client.GetAsync(TestEndpoints.SignedIn, TestContext.Current.CancellationToken)).StatusCode);
        owner.Client.Dispose();
        stranger.Client.Dispose();
    }

    [Fact]
    public async Task A_password_change_ends_the_other_sessions()
    {
        var user = await TestUsers.SignInNewUserAsync(api);
        using var other = api.CreateClient();
        var otherTokens = await TestUsers.LoginAsync(other, user.Email, user.Password, TestContext.Current.CancellationToken);
        other.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", otherTokens.AccessToken);

        var changed = await user.Client.PostAsJsonAsync(
            "/v1/auth/manage/info",
            new InfoRequest { OldPassword = user.Password, NewPassword = "Another-horse-battery-2" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync(TestEndpoints.SignedIn, TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await user.Client.GetAsync(TestEndpoints.SignedIn, TestContext.Current.CancellationToken)).StatusCode);
        user.Client.Dispose();
    }

    [Fact]
    public async Task A_sensitive_change_long_after_sign_in_needs_the_password_again()
    {
        var user = await TestUsers.SignInNewUserAsync(api);
        await SignedInLongAgoAsync(user);
        var change = new InfoRequest { NewEmail = $"new-{Guid.NewGuid():N}@example.com" };

        var refused = await user.Client.PostAsJsonAsync("/v1/auth/manage/info", change, TestContext.Current.CancellationToken);
        var wrong = await user.Client.PostAsJsonAsync("/v1/auth/reauthenticate", new ReauthenticateRequest { Password = "Wrong-password-123" }, TestContext.Current.CancellationToken);
        var stillRefused = await user.Client.PostAsJsonAsync("/v1/auth/manage/info", change, TestContext.Current.CancellationToken);
        var confirmed = await user.Client.PostAsJsonAsync("/v1/auth/reauthenticate", new ReauthenticateRequest { Password = user.Password }, TestContext.Current.CancellationToken);
        var allowed = await user.Client.PostAsJsonAsync("/v1/auth/manage/info", change, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("reauthentication_required", (await refused.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, stillRefused.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        user.Client.Dispose();
    }

    [Fact]
    public async Task Reading_two_factor_status_needs_no_password_but_changes_and_new_keys_do()
    {
        var user = await TestUsers.SignInNewUserAsync(api);
        await SignedInLongAgoAsync(user);

        var status = await user.Client.PostAsJsonAsync("/v1/auth/manage/2fa", new TwoFactorRequest(), TestContext.Current.CancellationToken);
        var disable = await user.Client.PostAsJsonAsync("/v1/auth/manage/2fa", new TwoFactorRequest { Enable = false }, TestContext.Current.CancellationToken);
        var newKey = await user.Client.PostAsJsonAsync(
            "/v1/api-keys",
            new CreateApiKeyRequest { Name = "ci", Scopes = [.. ApiKeyScopes.All.Take(1)] },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, disable.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, newKey.StatusCode);
        user.Client.Dispose();
    }

    [Fact]
    public async Task Sign_ins_and_session_changes_go_to_the_security_log()
    {
        var user = await TestUsers.SignInNewUserAsync(api);
        var session = Assert.Single(await ListAsync(user.Client));
        using var client = api.CreateClient();
        await client.PostAsJsonAsync("/v1/auth/login", new LoginRequest { Email = user.Email, Password = "Wrong-password-123" }, TestContext.Current.CancellationToken);

        await user.Client.PostAsync("/v1/auth/logout", null, TestContext.Current.CancellationToken);

        var events = api.Logs.GetSnapshot()
            .Where(record => record.Category == SecurityLog.Category && record.Message.Contains(session.Id.ToString(), StringComparison.Ordinal))
            .Select(record => record.Id.Name)
            .ToList();
        Assert.Contains("SignedIn", events);
        Assert.Contains("SignedOut", events);
        Assert.Contains(api.Logs.GetSnapshot(), record => record.Category == SecurityLog.Category && record.Id.Name == "SignInFailed");
        Assert.DoesNotContain(api.Logs.GetSnapshot(), record => record.Category == SecurityLog.Category && record.Message.Contains(user.Email, StringComparison.OrdinalIgnoreCase));
        user.Client.Dispose();
    }

    private static async Task<SessionResponse[]> ListAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<SessionResponse[]>("/v1/auth/sessions", TestContext.Current.CancellationToken))!;

    /// <summary>Moves the user's sign-in back past the window in which sensitive changes need no new proof.</summary>
    private async Task SignedInLongAgoAsync(TestUser user)
    {
        var session = Assert.Single(await ListAsync(user.Client));
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var longAgo = DateTimeOffset.UtcNow - UserSessions.RecentFor - TimeSpan.FromMinutes(1);
        await db.UserSessions.Where(row => row.Id == session.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.AuthenticatedAt, longAgo), TestContext.Current.CancellationToken);
    }
}
