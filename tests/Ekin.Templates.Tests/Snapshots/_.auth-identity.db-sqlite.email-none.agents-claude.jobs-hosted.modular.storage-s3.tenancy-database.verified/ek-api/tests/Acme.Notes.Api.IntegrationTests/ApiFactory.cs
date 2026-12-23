using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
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

    internal const string StorageAccessKey = "test-access-key";
    internal const string StorageSecretKey = "test-secret-key";

    // RustFS, the same S3-compatible storage compose runs.
    private readonly IContainer _storage = new ContainerBuilder("rustfs/rustfs:1.0.5")
        .WithEnvironment("RUSTFS_ACCESS_KEY", StorageAccessKey)
        .WithEnvironment("RUSTFS_SECRET_KEY", StorageSecretKey)
        .WithPortBinding(9000, assignRandomHostPort: true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(9000).ForPath("/health")))
        .Build();

    private readonly string _uploadDirectory = Path.Combine(Path.GetTempPath(), $"Acme.Notes-tests-uploads-{Guid.NewGuid():N}");

    /// <summary>The storage's address from the tests, which is also the address signed links use.</summary>
    internal string StorageUrl => $"http://{_storage.Hostname}:{_storage.GetMappedPublicPort(9000)}";

    public CapturedEmails Emails { get; } = new();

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
        await _storage.StartAsync();

        // Starts the host, which creates the file and applies the migrations.
        _ = Server;
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _storage.DisposeAsync();
        if (Directory.Exists(_uploadDirectory))
        {
            Directory.Delete(_uploadDirectory, recursive: true);
        }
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
        builder.UseSetting("Storage:ServiceUrl", StorageUrl);
        builder.UseSetting("Storage:AccessKey", StorageAccessKey);
        builder.UseSetting("Storage:SecretKey", StorageSecretKey);
        builder.UseSetting("Storage:CreateBucket", "true");
        builder.UseSetting("Files:Tus:Directory", _uploadDirectory);
        builder.UseSetting("Jobs:MaxAttempts", "2");
        builder.UseSetting("Jobs:RetryDelaySeconds", "0");
        builder.ConfigureLogging(logging => logging.AddFakeLogging());
        builder.ConfigureTestServices(services =>
        {
            services.AddScoped<FlakyJob>();
            services.AddScoped<CountingRecurringJob>();
            services.AddSingleton<IEmailSender<AppUser>>(Emails);
            // The breached-password list, without the network (FakePwnedPasswords.Breached is on it).
            services.AddHttpClient(PwnedPasswords.ClientName).ConfigurePrimaryHttpMessageHandler(() => new FakePwnedPasswords());
        });
    }
}
