using System.Collections.Concurrent;
using System.Net;
using System.Text;

namespace Acme.Notes.Api.IntegrationTests.Billing;

/// <summary>A request the app sent to the payment provider.</summary>
public sealed record ProviderRequest(HttpMethod Method, string Path, string Body, string? Authorization, string? RandomKey);

/// <summary>
/// Plays the payment provider's API: the app's provider client calls this instead of the network.
/// Tests set the JSON each call answers with <see cref="Respond"/> and read what was sent from
/// <see cref="Requests"/>. A call nobody set up answers 404.
/// </summary>
public sealed class FakeProviderApi
{
    private readonly ConcurrentDictionary<string, string> _responses = new(StringComparer.Ordinal);

    public ConcurrentQueue<ProviderRequest> Requests { get; } = new();

    /// <summary>Answers <paramref name="method"/> <paramref name="path"/> (no query) with <paramref name="json"/> from now on.</summary>
    public void Respond(HttpMethod method, string path, string json) => _responses[$"{method} {path}"] = json;

    public IEnumerable<ProviderRequest> To(HttpMethod method, string path) =>
        Requests.Where(request => request.Method == method && request.Path == path);

    internal sealed class Handler(FakeProviderApi api) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            api.Requests.Enqueue(new ProviderRequest(
                request.Method,
                path,
                body,
                request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues("x-iyzi-rnd", out var random) ? random.Single() : null));

            return api._responses.TryGetValue($"{request.Method} {path}", out var json)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.NotFound)
                {
                    Content = new StringContent("""{"status":"failure","errorMessage":"Not found","error":{"message":"No such resource"}}""", Encoding.UTF8, "application/json"),
                };
        }
    }
}
