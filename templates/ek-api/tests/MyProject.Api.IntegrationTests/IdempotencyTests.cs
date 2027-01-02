using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;

namespace MyProject.Api.IntegrationTests;

public sealed class IdempotencyTests(ApiFactory api) : IAsyncLifetime
{
    private HttpClient _client = null!;

#if (UseAuth)
    public async ValueTask InitializeAsync() => _client = (await TestUsers.SignInNewUserAsync(api)).Client;
#else
    public ValueTask InitializeAsync()
    {
        _client = api.CreateClient();
        return ValueTask.CompletedTask;
    }
#endif

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_retry_with_the_same_key_replays_the_first_response_and_creates_nothing()
    {
        var key = Guid.NewGuid().ToString();
        var title = UniqueTitle();

        var first = await PostAsync(key, new { title });
        var retry = await PostAsync(key, new { title });

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.Equal("true", retry.Headers.GetValues(IdempotencyMiddleware.ReplayedHeaderName).Single());
        Assert.False(first.Headers.Contains(IdempotencyMiddleware.ReplayedHeaderName));
        Assert.Equal(first.Headers.Location, retry.Headers.Location);
        Assert.Equal(
            await first.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            await retry.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var page = await _client.GetFromJsonAsync<PagedResult<NoteResponse>>($"/v1/notes?search={Uri.EscapeDataString(title)}", TestContext.Current.CancellationToken);
        Assert.Single(page!.Items);
    }

    [Fact]
    public async Task Reusing_a_key_for_a_different_request_answers_422()
    {
        var key = Guid.NewGuid().ToString();
        await PostAsync(key, new { title = UniqueTitle() });

        var response = await PostAsync(key, new { title = UniqueTitle() });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task A_retry_while_the_first_request_runs_answers_409()
    {
        var key = Guid.NewGuid().ToString();
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var now = DateTimeOffset.UtcNow;
            await scope.ServiceProvider.GetRequiredService<IIdempotencyStore>().TryReserveAsync(
                new IdempotencyRecord { Scope = await ScopeAsync(), Key = key, RequestHash = "running", CreatedAt = now, ExpiresAt = now.AddHours(1) },
                TestContext.Current.CancellationToken);
        }

        var response = await PostAsync(key, new { title = UniqueTitle() });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Theory]
    [InlineData("has space")]
    [InlineData("too-long")]
    public async Task An_invalid_key_answers_400(string key)
    {
        if (key == "too-long")
        {
            key = new string('k', IdempotencyRecord.KeyMaxLength + 1);
        }

        var response = await PostAsync(key, new { title = UniqueTitle() });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
#if (UseAuth)

    [Fact]
    public async Task Keys_belong_to_the_caller_who_sent_them()
    {
        var key = Guid.NewGuid().ToString();
        var other = await TestUsers.SignInNewUserAsync(api);
        await PostAsync(key, new { title = UniqueTitle() });

        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/notes") { Content = JsonContent.Create(new { title = UniqueTitle() }) };
        request.Headers.Add(IdempotencyMiddleware.HeaderName, key);
        var response = await other.Client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.False(response.Headers.Contains(IdempotencyMiddleware.ReplayedHeaderName));
    }

#if (UseTenancy)
    [Fact]
    public async Task Keys_belong_to_one_organization()
    {
        var key = Guid.NewGuid().ToString();
        var organization = await _client.CreateOrganizationAsync();
        await PostAsync(key, new { title = UniqueTitle() });

        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/notes") { Content = JsonContent.Create(new { title = UniqueTitle() }) };
        request.Headers.Add(IdempotencyMiddleware.HeaderName, key);
        request.Headers.Add(TenantResolution.HeaderName, organization.Id.ToString());
        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.False(response.Headers.Contains(IdempotencyMiddleware.ReplayedHeaderName));
    }

    // Requests that name no organization work in the personal one.
    private async Task<string> ScopeAsync() =>
        $"{(await _client.GetFromJsonAsync<MeResponse>("/v1/me", TestContext.Current.CancellationToken))!.Id}@{await _client.PersonalOrganizationIdAsync():N}";
#else
    private async Task<string> ScopeAsync() =>
        (await _client.GetFromJsonAsync<MeResponse>("/v1/me", TestContext.Current.CancellationToken))!.Id;
#endif
#else

    [Fact]
    public async Task Callers_who_are_not_signed_in_need_a_key_nobody_can_guess()
    {
        // Strangers share one scope: a short key could be taken first, or replay someone else's answer.
        var response = await PostAsync("order-1", new { title = UniqueTitle() });
        var uuid = await PostAsync(Guid.NewGuid().ToString("N"), new { title = UniqueTitle() });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(HttpStatusCode.Created, uuid.StatusCode);
    }

    private static Task<string> ScopeAsync() => Task.FromResult(IdempotencyMiddleware.AnonymousScope);
#endif

    private async Task<HttpResponseMessage> PostAsync(string key, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/notes") { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation(IdempotencyMiddleware.HeaderName, key);
        return await _client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static string UniqueTitle() => $"Note {Guid.NewGuid():N}";
}
