using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
#if (!UseExample)
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
#endif
using Microsoft.Extensions.Logging;
#if (UsePostgres)
using Testcontainers.PostgreSql;
#endif
#if (UseRedisPresence)
using Testcontainers.Redis;
#endif

[assembly: AssemblyFixture(typeof(MyProject.Server.IntegrationTests.ServerFactory))]

namespace MyProject.Server.IntegrationTests;

#if (UsePostgres)
/// <summary>
/// One running server for the whole test assembly, in the Testing environment, with a throwaway
/// PostgreSQL container; the server applies the migrations as it starts.
/// </summary>
#else
/// <summary>One running server for the whole test assembly, in the Testing environment.</summary>
#endif
public sealed class ServerFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
#if (UsePostgres)
    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder("postgres:18-alpine").Build();

#endif
#if (UseRedisPresence)
    // The same image compose runs.
    private readonly RedisContainer _presence = new RedisBuilder("valkey/valkey:9.1.3-alpine").Build();

#endif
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

#if (UsePostgres || UseRedisPresence)
#if (UsePostgres)
    public string DatabaseConnectionString => _database.GetConnectionString();

#endif
    public async ValueTask InitializeAsync()
    {
#if (UsePostgres)
        await _database.StartAsync(TestContext.Current.CancellationToken);
#endif
#if (UseRedisPresence)
        await _presence.StartAsync(TestContext.Current.CancellationToken);
#endif
        _ = Server;
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
#if (UsePostgres)
        await _database.DisposeAsync();
#endif
#if (UseRedisPresence)
        await _presence.DisposeAsync();
#endif
    }
#else
    public ValueTask InitializeAsync()
    {
        _ = Server;
        return ValueTask.CompletedTask;
    }
#endif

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
#if (UseTokenAuth)
        // One user per name, so a client made again with the same name may resume the session.
        var test = new TestClient(socket, binary: subprotocol == "ek-msgpack", accessToken: TestTokens.For($"user-{name}", name));
#else
        var test = new TestClient(socket, binary: subprotocol == "ek-msgpack");
#endif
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
#if (UsePostgres)
        builder.UseSetting("ConnectionStrings:Database", _database.GetConnectionString());
#endif
#if (UseUdp)
        // A free port for each test server, so parallel runs and derived servers never clash.
        builder.UseSetting("Udp:Port", "0");
#endif
#if (UseRedisPresence)
        builder.UseSetting("ConnectionStrings:Presence", _presence.GetConnectionString());
        builder.UseSetting("Presence:HeartbeatSeconds", "1");
#endif
#if (UseTokenAuth)
        builder.UseSetting("Auth:SigningKey", TestTokens.Options.SigningKey);
        builder.UseSetting("Auth:Issuer", TestTokens.Options.Issuer);
        builder.UseSetting("Auth:Audience", TestTokens.Options.Audience);
#endif
#if (!UseExample)
        // The server's blank game takes no input; the tests play EchoGame instead.
        builder.ConfigureServices(services => services.Replace(ServiceDescriptor.Singleton<IRoomGameFactory, EchoGameFactory>()));
#endif
        builder.ConfigureLogging(logging => logging.ClearProviders().AddFakeLogging());
    }
}
