using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Acme.Notes.Api.IntegrationTests;

public sealed class ApiVersionTests(ApiFactory api) : IAsyncLifetime
{
    private HttpClient _client = null!;

    public async ValueTask InitializeAsync() => _client = (await TestUsers.SignInNewUserAsync(api)).Client;

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Responses_list_the_versions_an_endpoint_supports()
    {
        var response = await _client.GetAsync("/v1/me", TestContext.Current.CancellationToken);

        Assert.Equal("1", string.Join(", ", response.Headers.GetValues("api-supported-versions")));
    }

    [Fact]
    public async Task A_version_the_API_does_not_serve_is_not_found()
    {
        var response = await _client.GetAsync("/v2/me", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task There_is_one_OpenAPI_document_per_version()
    {
        using var factory = api.WithWebHostBuilder(builder => builder.UseSetting("Api:ExposeOpenApi", "true"));
        using var client = factory.CreateClient();

        var v1 = await client.GetFromJsonAsync<JsonElement>("/openapi/v1.json", TestContext.Current.CancellationToken);
        var v2 = await client.GetAsync("/openapi/v2.json", TestContext.Current.CancellationToken);

        Assert.True(v1.GetProperty("paths").TryGetProperty("/v1/me", out _));
        Assert.Equal(HttpStatusCode.NotFound, v2.StatusCode);
    }
}
