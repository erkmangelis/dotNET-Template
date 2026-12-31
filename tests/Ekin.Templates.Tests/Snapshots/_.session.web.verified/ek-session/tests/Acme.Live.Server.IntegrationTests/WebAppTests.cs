using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Acme.Live.Server.IntegrationTests;

/// <summary>The web app from web/, as the server serves it once built into wwwroot (docs/web.md).</summary>
public sealed class WebAppTests(ServerFactory factory) : IDisposable
{
    private const string Page = "<!doctype html><title>app</title><script type=\"module\" src=\"/assets/app-1a2b3c.js\"></script>";

    private readonly string _webRoot = Directory.CreateTempSubdirectory("web-root-").FullName;
    private WebApplicationFactory<Program>? _app;

    public void Dispose()
    {
        _app?.Dispose();
        Directory.Delete(_webRoot, recursive: true);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/play/abc")]
    public async Task Paths_that_are_not_the_servers_get_the_page(string path)
    {
        using var client = CreateClient();

        var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Page, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var policy = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("script-src 'self'", policy, StringComparison.Ordinal);
        Assert.Contains("connect-src 'self'", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe-inline", policy, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/assets/app-0ld0ld.js")]
    [InlineData("/assets/nested/missing")]
    [InlineData("/missing.png")]
    public async Task A_missing_file_answers_404_not_the_page(string path)
    {
        // A tab still open from an earlier build asks for its old hashed files after a deploy.
        using var client = CreateClient();

        var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.NotEqual("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Hashed_assets_are_cached_for_good()
    {
        using var client = CreateClient();

        var response = await client.GetAsync("/assets/app-1a2b3c.js", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("immutable", response.Headers.CacheControl?.ToString() ?? "", StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/health/unknown")]
    [InlineData("/presence/unknown")]
    [InlineData("/ws/unknown")]
    public async Task Server_paths_never_get_the_page(string path)
    {
        using var client = CreateClient();

        var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.NotEqual("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Without_a_built_app_other_paths_answer_404()
    {
        // As in a fresh clone, before web/ is built into wwwroot (npm run build).
        var empty = Directory.CreateTempSubdirectory("web-root-empty-").FullName;
        try
        {
            using var app = factory.WithWebHostBuilder(builder => builder.UseWebRoot(empty));
            using var client = app.CreateClient();

            var response = await client.GetAsync("/play/abc", TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        finally
        {
            Directory.Delete(empty, recursive: true);
        }
    }

    /// <summary>The server serving a built app from a folder of its own, as wwwroot after <c>npm run build</c>.</summary>
    private HttpClient CreateClient()
    {
        File.WriteAllText(Path.Combine(_webRoot, "index.html"), Page);
        Directory.CreateDirectory(Path.Combine(_webRoot, "assets"));
        File.WriteAllText(Path.Combine(_webRoot, "assets", "app-1a2b3c.js"), "console.log('app');");
        _app ??= factory.WithWebHostBuilder(builder => builder.UseWebRoot(_webRoot));
        return _app.CreateClient();
    }
}
