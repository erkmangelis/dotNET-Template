using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(Acme.Notes.Api.IntegrationTests.ApiFactory))]

namespace Acme.Notes.Api.IntegrationTests;

/// <summary>
/// One running API for the whole test assembly, in the Testing environment.
/// It owns a throwaway PostgreSQL container and applies the migrations once before the first test.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    // The same image compose runs: PostgreSQL with PostGIS and pgvector.
    private const string PostgresImage = "timescale/timescaledb-ha:pg18-ts2.26";
    // Every organization's database has its own connection pool, in the shared app and in each app a
    // test starts next to it: a full run peaks above 80 connections, close to PostgreSQL's default 100.
    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder(PostgresImage).WithCommand("-c", "max_connections=300").Build();

    // Set once this app is up. Apps that tests start from it (WithWebHostBuilder) then run no
    // background workers of their own (see WithoutDeliveryLoops and Jobs:RunServer), so they never
    // claim this app's work and stop in the middle of it, leaving it leased until the claim expires.
    private bool _started;

    private readonly Lock _deriving = new();

    // WebApplicationFactory keeps the apps started from it in a plain List, which test classes running
    // in parallel can corrupt by adding at once; a null left in it then fails DisposeAsync at the end.
    public new WebApplicationFactory<Program> WithWebHostBuilder(Action<IWebHostBuilder> configuration)
    {
        lock (_deriving)
        {
            return base.WithWebHostBuilder(configuration);
        }
    }

    public FakeLogCollector Logs => Services.GetFakeLogCollector();

    public async ValueTask InitializeAsync()
    {
        await _database.StartAsync();

        // Starts the host, which applies the migrations.
        _ = Server;
        _started = true;
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _database.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("RateLimiting:Enabled", "false");
        builder.UseSetting("Api:UseHttpsRedirection", "false");
        builder.UseSetting("ConnectionStrings:Default", _database.GetConnectionString());
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Jobs:MaxAttempts", "2");
        builder.UseSetting("Jobs:RetryDelaySeconds", "0");
        builder.UseSetting("Oidc:Authority", TestTokens.Issuer);
        builder.UseSetting("Oidc:Audience", TestTokens.Audience);
        builder.UseSetting("Ai:Key", "test-key");
        // The fake model's price, so tests see costs: a millionth of the currency per input token, two per output token.
        builder.UseSetting($"Ai:Prices:{FakeChatClient.Model}:InputPerMillion", "1");
        builder.UseSetting($"Ai:Prices:{FakeChatClient.Model}:OutputPerMillion", "2");
        builder.UseSetting($"Ai:Prices:{FakeEmbeddingGenerator.Model}:InputPerMillion", "1");
        builder.UseSetting("Ai:Retrieval:IndexIntervalSeconds", "1");
        builder.ConfigureLogging(logging => logging.AddFakeLogging());
        builder.ConfigureTestServices(services =>
        {
            // The model: a fake that answers at once and knows what it says (Ai/FakeAi.cs).
            services.AddKeyedSingleton<IChatClient>(AiSetup.ProviderKey, new FakeChatClient());
            services.AddKeyedSingleton<IEmbeddingGenerator<string, Embedding<float>>>(AiSetup.ProviderKey, new FakeEmbeddingGenerator());
            services.AddScoped<FlakyJob>();
            services.AddScoped<CountingRecurringJob>();
            if (_started)
            {
                WithoutDeliveryLoops(services);
            }
            // Trust the test signing key instead of fetching the provider's metadata.
            services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                options.Configuration = new OpenIdConnectConfiguration { Issuer = TestTokens.Issuer };
                options.Configuration.SigningKeys.Add(TestTokens.SigningKey);
            });
        });
    }

    /// <summary>Removes the loops that claim outbox rows, for apps a test starts next to the shared one.</summary>
    private static void WithoutDeliveryLoops(IServiceCollection services)
    {
        Type[] loops =
        [
            typeof(RetrievalIndexLoop),
            typeof(RetrievalStartup),
        ];
        foreach (var loop in services.Where(service => service.ServiceType == typeof(IHostedService) && loops.Contains(service.ImplementationType)).ToList())
        {
            services.Remove(loop);
        }
    }
}
