using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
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
    private const string PostgresImage = "postgres:18-alpine";
    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder(PostgresImage).Build();

    public CapturedEmails Emails { get; } = new();

    /// <summary>Plays the payment provider's API.</summary>
    public FakeProviderApi BillingApi { get; } = new();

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
        builder.UseSetting($"Billing:Plans:{BillingTests.TinyPlan}:Name", "Tiny");
        builder.UseSetting($"Billing:Plans:{BillingTests.TinyPlan}:Limits:{Meters.Notes}", "2");
        builder.UseSetting($"Billing:Plans:{BillingTests.TinyPlan}:Limits:{Meters.Members}", "2");
        builder.UseSetting("Billing:Stripe:SecretKey", "sk_test_fake");
        builder.UseSetting("Billing:Stripe:WebhookSecrets:0", StripeBillingTests.WebhookSecret);
        builder.UseSetting("Billing:Plans:pro:StripePriceId", StripeBillingTests.ProPrice);
        builder.ConfigureLogging(logging => logging.AddFakeLogging());
        builder.ConfigureTestServices(services =>
        {
            services.AddScoped<FlakyJob>();
            services.AddScoped<CountingRecurringJob>();
            services.AddSingleton<IEmailSender<AppUser>>(Emails);
            // The breached-password list, without the network (FakePwnedPasswords.Breached is on it).
            services.AddHttpClient(PwnedPasswords.ClientName).ConfigurePrimaryHttpMessageHandler(() => new FakePwnedPasswords());
            services.AddHttpClient(StripeBilling.ClientName).ConfigurePrimaryHttpMessageHandler(() => new FakeProviderApi.Handler(BillingApi));
        });
    }
}
