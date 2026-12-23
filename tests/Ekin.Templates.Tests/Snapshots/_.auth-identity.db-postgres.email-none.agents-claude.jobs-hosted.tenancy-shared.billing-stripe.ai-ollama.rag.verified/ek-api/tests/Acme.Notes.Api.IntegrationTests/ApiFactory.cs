using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(Acme.Notes.Api.IntegrationTests.ApiFactory))]

namespace Acme.Notes.Api.IntegrationTests;

/// <summary>
/// One running API for the whole test assembly, in the Testing environment.
/// It owns a throwaway PostgreSQL container and applies the migrations once before the first test.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    // The same image compose runs: PostgreSQL with pgvector.
    private const string PostgresImage = "pgvector/pgvector:1.0.0-pg18";
    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder(PostgresImage).Build();

    public CapturedEmails Emails { get; } = new();

    /// <summary>Plays the payment provider's API.</summary>
    public FakeProviderApi BillingApi { get; } = new();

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
        // Other tests never meet a plan's limits: the default plan in tests allows everything.
        builder.UseSetting("Billing:DefaultPlan", BillingTests.UnlimitedPlan);
        builder.UseSetting($"Billing:Plans:{BillingTests.UnlimitedPlan}:Name", "Unlimited");
        builder.UseSetting($"Billing:Plans:{BillingTests.UnlimitedPlan}:Features:0", PlanFeatures.NoteExport);
        builder.UseSetting($"Billing:Plans:{BillingTests.UnlimitedPlan}:Features:1", PlanFeatures.Ai);
        builder.UseSetting($"Billing:Plans:{BillingTests.TinyPlan}:Name", "Tiny");
        builder.UseSetting($"Billing:Plans:{BillingTests.TinyPlan}:Limits:{Meters.Notes}", "2");
        builder.UseSetting($"Billing:Plans:{BillingTests.TinyPlan}:Limits:{Meters.Members}", "2");
        builder.UseSetting("Billing:Stripe:SecretKey", "sk_test_fake");
        builder.UseSetting("Billing:Stripe:WebhookSecrets:0", StripeBillingTests.WebhookSecret);
        builder.UseSetting("Billing:Plans:pro:StripePriceId", StripeBillingTests.ProPrice);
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
            services.AddSingleton<IEmailSender<AppUser>>(Emails);
            // The breached-password list, without the network (FakePwnedPasswords.Breached is on it).
            services.AddHttpClient(PwnedPasswords.ClientName).ConfigurePrimaryHttpMessageHandler(() => new FakePwnedPasswords());
            services.AddHttpClient(StripeBilling.ClientName).ConfigurePrimaryHttpMessageHandler(() => new FakeProviderApi.Handler(BillingApi));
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
