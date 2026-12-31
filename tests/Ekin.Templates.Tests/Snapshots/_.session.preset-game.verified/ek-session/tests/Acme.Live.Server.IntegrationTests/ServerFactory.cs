using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;

[assembly: AssemblyFixture(typeof(Acme.Live.Server.IntegrationTests.ServerFactory))]

namespace Acme.Live.Server.IntegrationTests;

/// <summary>One running server for the whole test assembly, in the Testing environment.</summary>
public sealed class ServerFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly Lock _deriving = new();

    // WebApplicationFactory keeps the apps started from it in a plain List, which test classes running
    // in parallel can corrupt by adding at once.
    public new WebApplicationFactory<Program> WithWebHostBuilder(Action<IWebHostBuilder> configuration)
    {
        lock (_deriving)
        {
            return base.WithWebHostBuilder(configuration);
        }
    }

    public ValueTask InitializeAsync()
    {
        _ = Server;
        return ValueTask.CompletedTask;
    }

    /// <summary>Opens a WebSocket to /ws and, unless <paramref name="hello"/> is false, says hello.</summary>
    public Task<TestClient> ConnectAsync(string name = "Guest", bool hello = true, string? origin = null, string? subprotocol = null) =>
        ConnectAsync(this, name, hello, origin, subprotocol);

    public static async Task<TestClient> ConnectAsync(WebApplicationFactory<Program> factory, string name = "Guest", bool hello = true, string? origin = null, string? subprotocol = null)
    {
        var client = factory.Server.CreateWebSocketClient();
        if (subprotocol is not null)
        {
            client.SubProtocols.Add(subprotocol);
        }

        if (origin is not null)
        {
            client.ConfigureRequest = request => request.Headers.Origin = origin;
        }

        var socket = await client.ConnectAsync(new Uri(factory.Server.BaseAddress, "/ws"), TestContext.Current.CancellationToken);
        // One user per name, so a client made again with the same name may resume the session.
        var test = new TestClient(socket, binary: subprotocol == "ek-msgpack", accessToken: TestTokens.For($"user-{name}", name));
        if (hello)
        {
            await test.HelloAsync(name);
        }

        return test;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        // Every test client comes from the same address, like people behind one NAT, and the tests
        // open many rooms at once; RoomGateTests turns the limit back on where it is the subject.
        builder.UseSetting("Rooms:MaxOpenedPerAddress", "0");
        // These tests watch members join, leave and chat. An app may turn those off in its own
        // appsettings.json (a big room, a game without chat); the platform tests keep them on, and
        // the tests about the switches turn them off where they are the subject.
        builder.UseSetting("Rooms:AnnounceMembers", "true");
        builder.UseSetting("Rooms:AllowChat", "true");
        // A free port for each test server, so parallel runs and derived servers never clash.
        builder.UseSetting("Udp:Port", "0");
        builder.UseSetting("Auth:SigningKey", TestTokens.Options.SigningKey);
        builder.UseSetting("Auth:Issuer", TestTokens.Options.Issuer);
        builder.UseSetting("Auth:Audience", TestTokens.Options.Audience);
        builder.ConfigureLogging(logging => logging.ClearProviders().AddFakeLogging());
    }
}
