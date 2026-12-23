using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

[assembly: AssemblyFixture(typeof(Acme.Notes.Api.IntegrationTests.ApiFactory))]

namespace Acme.Notes.Api.IntegrationTests;

/// <summary>
/// One running API for the whole test assembly, in the Testing environment.
/// It owns a throwaway SQLite file and applies the migrations once before the first test.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    // Organizations' databases are files next to the main one, so the run gets a folder of its own.
    private readonly string _databasePath = Path.Combine(
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"Acme.Notes-tests-{Guid.NewGuid():N}")).FullName,
        "app.db");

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

    public ValueTask InitializeAsync()
    {
        // Starts the host, which creates the file and applies the migrations.
        _ = Server;
        return ValueTask.CompletedTask;
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(Path.GetDirectoryName(_databasePath)!, recursive: true);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("RateLimiting:Enabled", "false");
        builder.UseSetting("Api:UseHttpsRedirection", "false");
        builder.UseSetting("ConnectionStrings:Default", $"Data Source={_databasePath}");
        builder.UseSetting("Database:MigrateOnStartup", "true");
        // Other tests never meet a plan's limits: the default plan in tests allows everything.
        builder.UseSetting("Billing:DefaultPlan", BillingTests.UnlimitedPlan);
        builder.UseSetting($"Billing:Plans:{BillingTests.UnlimitedPlan}:Name", "Unlimited");
        builder.UseSetting($"Billing:Plans:{BillingTests.UnlimitedPlan}:Features:0", PlanFeatures.NoteExport);
        builder.UseSetting($"Billing:Plans:{BillingTests.TinyPlan}:Name", "Tiny");
        builder.UseSetting($"Billing:Plans:{BillingTests.TinyPlan}:Limits:{Meters.Notes}", "2");
        builder.UseSetting($"Billing:Plans:{BillingTests.TinyPlan}:Limits:{Meters.Members}", "2");
        builder.UseSetting("Billing:Iyzico:ApiKey", IyzicoBillingTests.ApiKey);
        builder.UseSetting("Billing:Iyzico:SecretKey", IyzicoBillingTests.SecretKey);
        builder.UseSetting("Billing:Iyzico:MerchantId", IyzicoBillingTests.MerchantId);
        builder.UseSetting("Billing:Iyzico:BaseUrl", "https://sandbox-api.iyzipay.com");
        builder.UseSetting("Billing:Plans:pro:IyzicoPricingPlanReferenceCode", IyzicoBillingTests.ProPlanReference);
        builder.ConfigureLogging(logging => logging.AddFakeLogging());
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IEmailSender<AppUser>>(Emails);
            // The breached-password list, without the network (FakePwnedPasswords.Breached is on it).
            services.AddHttpClient(PwnedPasswords.ClientName).ConfigurePrimaryHttpMessageHandler(() => new FakePwnedPasswords());
            services.AddHttpClient(IyzicoBilling.ClientName).ConfigurePrimaryHttpMessageHandler(() => new FakeProviderApi.Handler(BillingApi));
        });
    }
}
