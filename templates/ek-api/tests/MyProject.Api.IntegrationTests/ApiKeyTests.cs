using System.Net;
using System.Net.Http.Json;
#if (UseIdentity && UseNotes)
using System.Security.Claims;
#endif
using System.Security.Cryptography;
using System.Text;
#if (UseIdentity && UseNotes)
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
#elif (!UseNotes)
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
#endif
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MyProject.Api.IntegrationTests;

/// <summary>API keys act for their owner, only within their scopes, and never on account or admin endpoints.</summary>
public sealed class ApiKeyTests(ApiFactory api)
{
    private static readonly string[] _unknownScopes = ["admin:all"];
#if (UseNotes)
    private static readonly string[] _readScopes = [ApiKeyScopes.NotesRead];
#else

    // Keys get their scopes from the features that take them; these tests need at most one.
    private static readonly string[] _readScopes = [.. ApiKeyScopes.All.Take(1)];
#endif

#if (UseNotes)
    [Fact]
    public async Task A_key_reads_its_owners_notes()
    {
        var owner = await TestUsers.SignInNewUserAsync(api);
        await owner.Client.PostAsJsonAsync("/v1/notes", new { title = "Visible to my key" }, TestContext.Current.CancellationToken);
        using var key = KeyClient(await CreateKeyAsync(owner.Client, _readScopes));

        var page = await key.GetFromJsonAsync<PagedResult<NoteResponse>>("/v1/notes", TestContext.Current.CancellationToken);

        Assert.Equal(["Visible to my key"], page!.Items.Select(note => note.Title));
        owner.Client.Dispose();
    }

#endif
#if (UseNotes)
    [Fact]
    public async Task A_key_needs_the_write_scope_to_create_notes()
    {
        var owner = await TestUsers.SignInNewUserAsync(api);
        using var reader = KeyClient(await CreateKeyAsync(owner.Client, _readScopes));
        using var writer = KeyClient(await CreateKeyAsync(owner.Client, ApiKeyScopes.NotesWrite));

        var refused = await reader.PostAsJsonAsync("/v1/notes", new { title = "From the reader" }, TestContext.Current.CancellationToken);
        var created = await writer.PostAsJsonAsync("/v1/notes", new { title = "From the writer" }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var mine = await owner.Client.GetFromJsonAsync<PagedResult<NoteResponse>>("/v1/notes", TestContext.Current.CancellationToken);
        Assert.Equal(["From the writer"], mine!.Items.Select(note => note.Title));
        owner.Client.Dispose();
    }

#endif
    [Fact]
    public async Task A_key_cannot_manage_keys_or_reach_admin_endpoints()
    {
        var admin = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        using var key = KeyClient(await CreateKeyAsync(admin.Client, ApiKeyScopes.All));

        var minted = await key.PostAsJsonAsync("/v1/api-keys", new { name = "Escalation", scopes = ApiKeyScopes.All }, TestContext.Current.CancellationToken);
        var listed = await key.GetAsync("/v1/api-keys", TestContext.Current.CancellationToken);
#if (UseNotes)
        var adminNotes = await key.GetAsync("/v1/admin/notes", TestContext.Current.CancellationToken);
#else
        var adminNotes = await key.GetAsync("/v1/admin/audit", TestContext.Current.CancellationToken);
#endif

        Assert.Equal(HttpStatusCode.Unauthorized, minted.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, listed.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, adminNotes.StatusCode);
        admin.Client.Dispose();
    }

    [Theory]
    [InlineData("tampered")]
    [InlineData("unknown")]
    [InlineData("malformed")]
    public async Task Bad_keys_are_refused(string problem)
    {
        var owner = await TestUsers.SignInNewUserAsync(api);
        var real = await CreateKeyAsync(owner.Client, _readScopes);
        var key = problem switch
        {
            "tampered" => real[..^1] + (real[^1] == 'A' ? 'B' : 'A'),
            "unknown" => ApiKeyFormat.Generate().Key,
            _ => "not-an-api-key",
        };
        using var client = KeyClient(key);

        var response = await StatusAsync(client);

        Assert.Equal(HttpStatusCode.Unauthorized, response);
        owner.Client.Dispose();
    }

    [Fact]
    public async Task A_revoked_key_is_refused()
    {
        var owner = await TestUsers.SignInNewUserAsync(api);
        var created = await CreateAsync(owner.Client, _readScopes);
        using var key = KeyClient(created.Key);

        var revoked = await owner.Client.DeleteAsync($"/v1/api-keys/{created.ApiKey.Id}", TestContext.Current.CancellationToken);
        var response = await StatusAsync(key);

        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, response);
        owner.Client.Dispose();
    }

    [Fact]
    public async Task An_expired_key_is_refused()
    {
        var owner = await TestUsers.SignInNewUserAsync(api);
        var created = await CreateAsync(owner.Client, _readScopes);
        await using (var scope = api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().ApiKeys
                .Where(key => key.Id == created.ApiKey.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(key => key.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)), TestContext.Current.CancellationToken);
        }

        using var client = KeyClient(created.Key);
        var response = await StatusAsync(client);

        Assert.Equal(HttpStatusCode.Unauthorized, response);
        owner.Client.Dispose();
    }

    [Theory]
    [InlineData(0, HttpStatusCode.Unauthorized)]
    [InlineData(24, HttpStatusCode.OK)]
    public async Task Rotating_gives_a_new_key_and_retires_the_old_one_after_the_overlap(int overlapHours, HttpStatusCode oldKeyAfterwards)
    {
        var owner = await TestUsers.SignInNewUserAsync(api);
        var created = await CreateAsync(owner.Client, _readScopes);

        var rotation = await owner.Client.PostAsJsonAsync($"/v1/api-keys/{created.ApiKey.Id}/rotate", new { overlapHours }, TestContext.Current.CancellationToken);
        var rotated = await rotation.Content.ReadFromJsonAsync<CreatedApiKeyResponse>(TestContext.Current.CancellationToken);
        using var oldKey = KeyClient(created.Key);
        using var newKey = KeyClient(rotated!.Key);

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(newKey));
        Assert.Equal(oldKeyAfterwards, await StatusAsync(oldKey));
        Assert.Equal(created.ApiKey.Scopes, rotated.ApiKey.Scopes);
        owner.Client.Dispose();
    }

    [Fact]
    public async Task Only_a_hash_of_the_key_is_stored_and_lists_never_show_it()
    {
        var owner = await TestUsers.SignInNewUserAsync(api);
        var created = await CreateAsync(owner.Client, _readScopes);
        Assert.True(ApiKeyFormat.TryParse(created.Key, out _, out var secret));

        var listed = await owner.Client.GetStringAsync("/v1/api-keys", TestContext.Current.CancellationToken);
        await using var scope = api.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<AppDbContext>().ApiKeys
            .SingleAsync(key => key.Id == created.ApiKey.Id, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(secret, listed, StringComparison.Ordinal);
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(secret)), stored.SecretHash);
        Assert.DoesNotContain(secret, stored.LookupId + stored.Name, StringComparison.Ordinal);
        owner.Client.Dispose();
    }

    [Fact]
    public async Task Nobody_can_revoke_or_rotate_another_users_key()
    {
        var owner = await TestUsers.SignInNewUserAsync(api);
        var other = await TestUsers.SignInNewUserAsync(api);
        var created = await CreateAsync(owner.Client, _readScopes);

        var revoked = await other.Client.DeleteAsync($"/v1/api-keys/{created.ApiKey.Id}", TestContext.Current.CancellationToken);
        var rotated = await other.Client.PostAsJsonAsync($"/v1/api-keys/{created.ApiKey.Id}/rotate", new { }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, revoked.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, rotated.StatusCode);
        owner.Client.Dispose();
        other.Client.Dispose();
    }

    [Fact]
    public async Task Unknown_scopes_are_rejected()
    {
        var owner = await TestUsers.SignInNewUserAsync(api);

        var response = await owner.Client.PostAsJsonAsync("/v1/api-keys", new { name = "Too much", scopes = _unknownScopes }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        owner.Client.Dispose();
    }

#if (UseIdentity && UseNotes)
    [Fact]
    public async Task A_key_carries_its_owners_permissions_and_never_more()
    {
        // A policy that takes keys can ask for a permission as well as a scope. The key passes only
        // when its owner would: a user with no role cannot mint a key that reads what they may not.
        var admin = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        var plain = await TestUsers.SignInNewUserAsync(api);
        var adminKey = await AuthenticateKeyAsync(await CreateKeyAsync(admin.Client, ApiKeyScopes.NotesRead));
        var plainKey = await AuthenticateKeyAsync(await CreateKeyAsync(plain.Client, ApiKeyScopes.NotesRead));
        var writeOnly = await AuthenticateKeyAsync(await CreateKeyAsync(admin.Client, ApiKeyScopes.NotesWrite));

        var services = new ServiceCollection().AddLogging().AddAuthorization()
            .Configure<AuthenticationOptions>(options => options.DefaultScheme = "Bearer")
            .AddUserOrKeyPolicy("everyones-notes", ApiKeyScopes.NotesRead, Permissions.NotesReadAll)
            .BuildServiceProvider();
        var authorization = services.GetRequiredService<IAuthorizationService>();

        Assert.True((await authorization.AuthorizeAsync(adminKey, "everyones-notes")).Succeeded);
        Assert.False((await authorization.AuthorizeAsync(plainKey, "everyones-notes")).Succeeded);
        Assert.False((await authorization.AuthorizeAsync(writeOnly, "everyones-notes")).Succeeded);
        admin.Client.Dispose();
        plain.Client.Dispose();
    }

    /// <summary>What the <c>ApiKey</c> scheme makes of a key, with the claims transformation every request gets.</summary>
    private async Task<ClaimsPrincipal> AuthenticateKeyAsync(string key)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers[ApiKeyAuthenticationHandler.HeaderName] = key;
        var result = await http.AuthenticateAsync(ApiKeyAuthenticationHandler.SchemeName);
        Assert.True(result.Succeeded);
        return result.Principal!;
    }
#endif

#if (UseNotes)
    /// <summary>What an endpoint that takes keys answers <paramref name="client"/>.</summary>
    private static async Task<HttpStatusCode> StatusAsync(HttpClient client) =>
        (await client.GetAsync("/v1/notes", TestContext.Current.CancellationToken)).StatusCode;
#else
    /// <summary>
    /// What an endpoint that takes keys would answer <paramref name="client"/>: the <c>ApiKey</c>
    /// scheme signs its key in or refuses it. Once a feature of yours takes keys, call it instead.
    /// </summary>
    private async Task<HttpStatusCode> StatusAsync(HttpClient client)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers[ApiKeyAuthenticationHandler.HeaderName] = client.DefaultRequestHeaders.GetValues(ApiKeyAuthenticationHandler.HeaderName).Single();
        var result = await http.AuthenticateAsync(ApiKeyAuthenticationHandler.SchemeName);
        return result.Succeeded ? HttpStatusCode.OK : HttpStatusCode.Unauthorized;
    }
#endif

#if (UseNotes)
    [Fact]
    public async Task Each_key_has_a_rate_limit_of_its_own()
    {
        var owner = await TestUsers.SignInNewUserAsync(api);
        var busy = await CreateKeyAsync(owner.Client, _readScopes);
        var quiet = await CreateKeyAsync(owner.Client, _readScopes);
        using var limited = api.WithWebHostBuilder(builder => builder
            .UseSetting("RateLimiting:Enabled", "true")
            .UseSetting("RateLimiting:PermitLimit", "2")
            .UseSetting("RateLimiting:WindowSeconds", "60"));

        using var busyClient = limited.CreateClient();
        busyClient.DefaultRequestHeaders.Add(ApiKeyAuthenticationHandler.HeaderName, busy);
        HttpResponseMessage? last = null;
        for (var i = 0; i < 3; i++)
        {
            last = await busyClient.GetAsync("/v1/notes", TestContext.Current.CancellationToken);
        }

        using var quietClient = limited.CreateClient();
        quietClient.DefaultRequestHeaders.Add(ApiKeyAuthenticationHandler.HeaderName, quiet);
        var other = await quietClient.GetAsync("/v1/notes", TestContext.Current.CancellationToken);

        // Before 1.10.0 a key shared its owner's budget, so one busy device throttled all of them.
        Assert.Equal(HttpStatusCode.TooManyRequests, last!.StatusCode);
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        owner.Client.Dispose();
    }

#endif

    private HttpClient KeyClient(string key)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Add(ApiKeyAuthenticationHandler.HeaderName, key);
        return client;
    }

    private static async Task<string> CreateKeyAsync(HttpClient owner, params string[] scopes) =>
        (await CreateAsync(owner, scopes)).Key;

    private static async Task<CreatedApiKeyResponse> CreateAsync(HttpClient owner, params string[] scopes)
    {
        var response = await owner.PostAsJsonAsync("/v1/api-keys", new { name = "CI", scopes }, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<CreatedApiKeyResponse>(TestContext.Current.CancellationToken))!;
    }
}
