#if (UseMessaging)
using System.Net;
using System.Net.Sockets;
#endif
#if (UseStorage || UseMeilisearch)
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
#endif
#if (UseHangfire)
using Hangfire;
using Hangfire.AspNetCore;
#endif
#if (UseOidc)
using Microsoft.AspNetCore.Authentication.JwtBearer;
#endif
using Microsoft.AspNetCore.Hosting;
#if (UseIdentity && !UseSmtp)
using Microsoft.AspNetCore.Identity;
#endif
using Microsoft.AspNetCore.Mvc.Testing;
#if (UseAuth || UseJobs || UseWebhooks || UseMessaging || UseMeilisearch || UseAi)
using Microsoft.AspNetCore.TestHost;
#endif
#if (UseSqlite)
using Microsoft.Data.Sqlite;
#endif
#if (UseAi)
using Microsoft.Extensions.AI;
#endif
using Microsoft.Extensions.DependencyInjection;
#if (UseHangfire)
using Microsoft.Extensions.DependencyInjection.Extensions;
#endif
#if (UseWebhooks || UseNotifications || UseMeilisearch || UseRag)
using Microsoft.Extensions.Hosting;
#endif
using Microsoft.Extensions.Logging;
#if (UseHangfire)
using Microsoft.Extensions.Logging.Abstractions;
#endif
using Microsoft.Extensions.Logging.Testing;
#if (UseOidc)
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
#endif
#if (UsePostgres)
using Testcontainers.PostgreSql;
#elif (UseSqlServer)
using Testcontainers.MsSql;
#endif
#if (UseMessaging)
using Testcontainers.RabbitMq;
#endif
#if (UseRedis)
using Testcontainers.Redis;
#endif
#if (UseMessaging)
using Wolverine;
#endif

[assembly: AssemblyFixture(typeof(MyProject.Api.IntegrationTests.ApiFactory))]

namespace MyProject.Api.IntegrationTests;

/// <summary>
/// One running API for the whole test assembly, in the Testing environment.
#if (UsePostgres)
/// It owns a throwaway PostgreSQL container and applies the migrations once before the first test.
#elif (UseSqlServer)
/// It owns a throwaway SQL Server container and applies the migrations once before the first test.
#elif (UseSqlite)
/// It owns a throwaway SQLite file and applies the migrations once before the first test.
#endif
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
#if (UsePostgres)
#if ((UseGeo && UseTimeseries) || (UseRag && UseGeo) || (UseRag && UseTimeseries))
#if (UseGeo && UseTimeseries && UseRag)
    // The same image compose runs: PostgreSQL with TimescaleDB, PostGIS and pgvector.
#elif (UseGeo && UseTimeseries)
    // The same image compose runs: PostgreSQL with TimescaleDB and PostGIS.
#elif (UseTimeseries)
    // The same image compose runs: PostgreSQL with TimescaleDB and pgvector.
#else
    // The same image compose runs: PostgreSQL with PostGIS and pgvector.
#endif
    private const string PostgresImage = "timescale/timescaledb-ha:pg18-ts2.26";
#elif (UseTimeseries)
    // The same image compose runs: PostgreSQL with the Apache-2 edition of TimescaleDB.
    private const string PostgresImage = "timescale/timescaledb:2.26.0-pg18-oss";
#elif (UseGeo)
    // The same image compose runs: PostgreSQL with PostGIS.
    private const string PostgresImage = "postgis/postgis:18-3.7-alpine";
#elif (UseRag)
    // The same image compose runs: PostgreSQL with pgvector.
    private const string PostgresImage = "pgvector/pgvector:1.0.0-pg18";
#else
    private const string PostgresImage = "postgres:18-alpine";
#endif
#if (UseTenantDatabases)
    // Every organization's database has its own connection pool, in the shared app and in each app a
    // test starts next to it: a full run peaks above 80 connections, close to PostgreSQL's default 100.
    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder(PostgresImage).WithCommand("-c", "max_connections=300").Build();
#else
    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder(PostgresImage).Build();
#endif

#elif (UseSqlServer)
    private readonly MsSqlContainer _database = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-CU21-ubuntu-22.04").Build();

#elif (UseSqlite)
#if (UseTenantDatabases)
    // Organizations' databases are files next to the main one, so the run gets a folder of its own.
    private readonly string _databasePath = Path.Combine(
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"MyProject-tests-{Guid.NewGuid():N}")).FullName,
        "app.db");
#else
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"MyProject-tests-{Guid.NewGuid():N}.db");
#endif

#endif
#if (UseRedis)
    // Valkey, the same Redis-compatible cache compose runs.
    private readonly RedisContainer _cache = new RedisBuilder("valkey/valkey:9.1.3-alpine").Build();

    internal string CacheConnectionString => _cache.GetConnectionString();

#endif
#if (UseMessaging)
    // RabbitMQ, on a host port that stays the same when a test stops and starts it again.
    private readonly int _brokerPort = FreePort();
    private readonly RabbitMqContainer _broker;

    internal RabbitMqContainer Broker => _broker;

    internal string BrokerConnectionString => $"amqp://{RabbitMqBuilder.DefaultUsername}:{RabbitMqBuilder.DefaultPassword}@127.0.0.1:{_brokerPort}";

#endif
#if (UseStorage)
    internal const string StorageAccessKey = "test-access-key";
    internal const string StorageSecretKey = "test-secret-key";

    // RustFS, the same S3-compatible storage compose runs.
    private readonly IContainer _storage = new ContainerBuilder("rustfs/rustfs:1.0.5")
        .WithEnvironment("RUSTFS_ACCESS_KEY", StorageAccessKey)
        .WithEnvironment("RUSTFS_SECRET_KEY", StorageSecretKey)
        .WithPortBinding(9000, assignRandomHostPort: true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(9000).ForPath("/health")))
        .Build();

    private readonly string _uploadDirectory = Path.Combine(Path.GetTempPath(), $"MyProject-tests-uploads-{Guid.NewGuid():N}");

    /// <summary>The storage's address from the tests, which is also the address signed links use.</summary>
    internal string StorageUrl => $"http://{_storage.Hostname}:{_storage.GetMappedPublicPort(9000)}";

#endif
#if (UseMeilisearch)
    internal const string MeilisearchKey = "test-meilisearch-master-key";

    // Meilisearch, the same search engine compose runs.
    private readonly IContainer _search = new ContainerBuilder("getmeili/meilisearch:v1.59")
        .WithEnvironment("MEILI_MASTER_KEY", MeilisearchKey)
        .WithEnvironment("MEILI_NO_ANALYTICS", "true")
        .WithPortBinding(7700, assignRandomHostPort: true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(7700).ForPath("/health")))
        .Build();

    internal string MeilisearchUrl => $"http://{_search.Hostname}:{_search.GetMappedPublicPort(7700)}";

#endif
#if (UseWorker)
#if (UseSqlite)
    internal string ConnectionString => $"Data Source={_databasePath}";
#else
    internal string ConnectionString => _database.GetConnectionString();
#endif

#endif
#if (UseIdentity)
    public CapturedEmails Emails { get; } = new();

#endif
#if (UseWebhooks)
    /// <summary>Plays every webhook subscriber: outgoing deliveries land here instead of on the network.</summary>
    public WebhookReceiver Subscribers { get; } = new();

    /// <summary>What the test handler of incoming webhooks was given.</summary>
    public HandledWebhooks HandledWebhooks { get; } = new();

#endif
#if (UseBillingProvider)
    /// <summary>Plays the payment provider's API.</summary>
    public FakeProviderApi BillingApi { get; } = new();

#endif
#if (UseHangfire || UseWebhooks || UseNotifications || UseMessaging || UseMeilisearch || UseRag)
    // Set once this app is up. Apps that tests start from it (WithWebHostBuilder) then run no
    // background workers of their own (see WithoutDeliveryLoops and Jobs:RunServer), so they never
    // claim this app's work and stop in the middle of it, leaving it leased until the claim expires.
    private bool _started;

#endif
#if (UseMessaging)
    public ApiFactory() =>
        _broker = new RabbitMqBuilder("rabbitmq:4.2-management-alpine").WithPortBinding(_brokerPort, RabbitMqBuilder.RabbitMqPort).Build();

#endif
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

#if (UsePostgres || UseSqlServer)
    public async ValueTask InitializeAsync()
    {
        await _database.StartAsync();
#if (UseMeilisearch)
        await _search.StartAsync();
#endif
#if (UseMessaging)
        await _broker.StartAsync();
#endif
#if (UseStorage)
        await _storage.StartAsync();
#endif
#if (UseRedis)
        await _cache.StartAsync();
#endif

        // Starts the host, which applies the migrations.
        _ = Server;
#if (UseHangfire || UseWebhooks || UseNotifications || UseMessaging || UseMeilisearch || UseRag)
        _started = true;
#endif
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _database.DisposeAsync();
#if (UseMeilisearch)
        await _search.DisposeAsync();
#endif
#if (UseMessaging)
        await _broker.DisposeAsync();
#endif
#if (UseRedis)
        await _cache.DisposeAsync();
#endif
#if (UseStorage)
        await _storage.DisposeAsync();
        if (Directory.Exists(_uploadDirectory))
        {
            Directory.Delete(_uploadDirectory, recursive: true);
        }
#endif
    }
#elif (UseSqlite)
#if (UseStorage || UseRedis || UseMessaging || UseMeilisearch)
    public async ValueTask InitializeAsync()
    {
#if (UseMeilisearch)
        await _search.StartAsync();
#endif
#if (UseMessaging)
        await _broker.StartAsync();
#endif
#if (UseStorage)
        await _storage.StartAsync();
#endif
#if (UseRedis)
        await _cache.StartAsync();
#endif

        // Starts the host, which creates the file and applies the migrations.
        _ = Server;
#if (UseHangfire || UseWebhooks || UseNotifications || UseMessaging || UseMeilisearch || UseRag)
        _started = true;
#endif
    }
#else
    public ValueTask InitializeAsync()
    {
        // Starts the host, which creates the file and applies the migrations.
        _ = Server;
#if (UseHangfire || UseWebhooks || UseNotifications || UseMessaging || UseMeilisearch || UseRag)
        _started = true;
#endif
        return ValueTask.CompletedTask;
    }
#endif

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
#if (UseMeilisearch)
        await _search.DisposeAsync();
#endif
#if (UseMessaging)
        await _broker.DisposeAsync();
#endif
#if (UseRedis)
        await _cache.DisposeAsync();
#endif
#if (UseStorage)
        await _storage.DisposeAsync();
        if (Directory.Exists(_uploadDirectory))
        {
            Directory.Delete(_uploadDirectory, recursive: true);
        }
#endif
        SqliteConnection.ClearAllPools();
#if (UseTenantDatabases)
        Directory.Delete(Path.GetDirectoryName(_databasePath)!, recursive: true);
#elif (UseJobs)
        // The database, its journal files and the files jobs keep next to it (job storage, lock files).
        foreach (var file in Directory.EnumerateFiles(Path.GetTempPath(), $"{Path.GetFileNameWithoutExtension(_databasePath)}*"))
        {
            File.Delete(file);
        }
#else
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            File.Delete(_databasePath + suffix);
        }
#endif
    }
#elif (UseRedis)
    public async ValueTask InitializeAsync()
    {
        await _cache.StartAsync();
        _ = Server;
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _cache.DisposeAsync();
    }
#else
    public ValueTask InitializeAsync()
    {
        _ = Server;
        return ValueTask.CompletedTask;
    }
#endif

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("RateLimiting:Enabled", "false");
        builder.UseSetting("Api:UseHttpsRedirection", "false");
#if (UseDatabase)
#if (UseSqlite)
        builder.UseSetting("ConnectionStrings:Default", $"Data Source={_databasePath}");
#else
        builder.UseSetting("ConnectionStrings:Default", _database.GetConnectionString());
#endif
        builder.UseSetting("Database:MigrateOnStartup", "true");
#endif
#if (UseRedis)
        builder.UseSetting("ConnectionStrings:Cache", _cache.GetConnectionString());
#endif
#if (UseMeilisearch)
        builder.UseSetting("OutboundHttp:Meilisearch:BaseAddress", MeilisearchUrl);
        builder.UseSetting("OutboundHttp:Meilisearch:AllowHttp", "true");
        builder.UseSetting("Search:Meilisearch:Key", MeilisearchKey);
        builder.UseSetting("Search:Meilisearch:SyncIntervalSeconds", "1");
#endif
#if (UseMessaging)
        builder.UseSetting("ConnectionStrings:Messaging", BrokerConnectionString);
        builder.UseSetting("Messaging:FollowUpAfterSeconds", MessagingTests.FollowUpAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
#endif
#if (UseStorage)
        builder.UseSetting("Storage:ServiceUrl", StorageUrl);
        builder.UseSetting("Storage:AccessKey", StorageAccessKey);
        builder.UseSetting("Storage:SecretKey", StorageSecretKey);
        builder.UseSetting("Storage:CreateBucket", "true");
        builder.UseSetting("Files:Tus:Directory", _uploadDirectory);
#endif
#if (UseMedia)
        // Test clips play for a few seconds; MediaTests.LongClip plays for longer than this.
        builder.UseSetting("Media:MaxDurationSeconds", "10");
        builder.UseSetting("Media:Preset", "ultrafast");
#endif
#if (UseJobs)
        builder.UseSetting("Jobs:MaxAttempts", "2");
        builder.UseSetting("Jobs:RetryDelaySeconds", "0");
#endif
#if (UseHangfire)
        builder.UseSetting("Jobs:Dashboard", "true");
        builder.UseSetting("Jobs:PollIntervalSeconds", "1");
        builder.UseSetting("Jobs:RunServer", _started ? "false" : "true");
#endif
#if (UseExternal)
        builder.UseSetting("ExternalAuth:Providers:Google:ClientIds:0", TestTokens.GoogleClientId);
#endif
#if (UseOidc)
        builder.UseSetting("Oidc:Authority", TestTokens.Issuer);
        builder.UseSetting("Oidc:Audience", TestTokens.Audience);
#endif
#if (UseSmtp)
        builder.UseSetting("Email:Transport", "Log");
        builder.UseSetting("Email:FromAddress", "noreply@example.com");
#endif
#if (UseWebhooks)
        builder.UseSetting($"Webhooks:Incoming:Sources:{IncomingWebhookTests.Source}:Secrets:0", IncomingWebhookTests.Secret);
        builder.UseSetting($"Webhooks:Incoming:Sources:{IncomingWebhookTests.UnhandledSource}:Secrets:0", IncomingWebhookTests.Secret);
        builder.UseSetting("Webhooks:Incoming:ProcessIntervalSeconds", "1");
        builder.UseSetting("Webhooks:Outgoing:DispatchIntervalSeconds", "1");
        // Every retry after a second, so tests that fail on purpose finish quickly.
        for (var index = 0; index < 6; index++)
        {
            builder.UseSetting($"Webhooks:Incoming:RetryDelaysSeconds:{index}", "1");
            builder.UseSetting($"Webhooks:Outgoing:RetryDelaysSeconds:{index}", "1");
        }

#endif
#if (UseNotifications)
        builder.UseSetting("Notifications:DispatchIntervalSeconds", "1");
        builder.UseSetting("Notifications:Push:Transport", "Log");
        builder.UseSetting("Notifications:Sms:Transport", "Log");
        for (var index = 0; index < 4; index++)
        {
            builder.UseSetting($"Notifications:RetryDelaysSeconds:{index}", "1");
        }

#endif
#if (UseBilling)
        // Other tests never meet a plan's limits: the default plan in tests allows everything.
        builder.UseSetting("Billing:DefaultPlan", BillingTests.UnlimitedPlan);
        builder.UseSetting($"Billing:Plans:{BillingTests.UnlimitedPlan}:Name", "Unlimited");
#if (UseNotes)
        builder.UseSetting($"Billing:Plans:{BillingTests.UnlimitedPlan}:Features:0", PlanFeatures.NoteExport);
#endif
#if (UseAi)
        builder.UseSetting($"Billing:Plans:{BillingTests.UnlimitedPlan}:Features:1", PlanFeatures.Ai);
#endif
        builder.UseSetting($"Billing:Plans:{BillingTests.TinyPlan}:Name", "Tiny");
#if (UseNotes)
        builder.UseSetting($"Billing:Plans:{BillingTests.TinyPlan}:Limits:{Meters.Notes}", "2");
#endif
        builder.UseSetting($"Billing:Plans:{BillingTests.TinyPlan}:Limits:{Meters.Members}", "2");
#endif
#if (UseStripe)
        builder.UseSetting("Billing:Stripe:SecretKey", "sk_test_fake");
        builder.UseSetting("Billing:Stripe:WebhookSecrets:0", StripeBillingTests.WebhookSecret);
        builder.UseSetting("Billing:Plans:pro:StripePriceId", StripeBillingTests.ProPrice);
#elif (UseIyzico)
        builder.UseSetting("Billing:Iyzico:ApiKey", IyzicoBillingTests.ApiKey);
        builder.UseSetting("Billing:Iyzico:SecretKey", IyzicoBillingTests.SecretKey);
        builder.UseSetting("Billing:Iyzico:MerchantId", IyzicoBillingTests.MerchantId);
        builder.UseSetting("Billing:Iyzico:BaseUrl", "https://sandbox-api.iyzipay.com");
        builder.UseSetting("Billing:Plans:pro:IyzicoPricingPlanReferenceCode", IyzicoBillingTests.ProPlanReference);
#elif (UseSimulatedBilling)
        // Tests run the provider's cycle themselves, with the time they choose.
        builder.UseSetting("Billing:Simulated:CycleSeconds", "3600");
#endif
#if (UseOpenAi)
        builder.UseSetting("Ai:Key", "test-key");
#endif
#if (UseAi)
        // The fake model's price, so tests see costs: a millionth of the currency per input token, two per output token.
        builder.UseSetting($"Ai:Prices:{FakeChatClient.Model}:InputPerMillion", "1");
        builder.UseSetting($"Ai:Prices:{FakeChatClient.Model}:OutputPerMillion", "2");
#endif
#if (UseRag)
        builder.UseSetting($"Ai:Prices:{FakeEmbeddingGenerator.Model}:InputPerMillion", "1");
        builder.UseSetting("Ai:Retrieval:IndexIntervalSeconds", "1");
#endif
        builder.ConfigureLogging(logging => logging.AddFakeLogging());
#if (UseAuth || UseJobs || UseWebhooks || UseMessaging || UseMeilisearch || UseAi)
        builder.ConfigureTestServices(services =>
        {
#if (UseMessaging)
            // One node: no leader election between test apps, so the app starts quickly.
            services.RunWolverineInSoloMode();
            if (_started)
            {
                // Apps a test starts next to the shared one leave the broker's messages, and the inbox,
                // outbox and scheduled messages in the shared database, to it. Otherwise both apps would
                // recover and handle the same stored messages.
                // Not solo mode either: every solo app is node 1, and one starting or stopping hands back
                // every stored message node 1 owns, the shared app's included, which then runs twice.
                // This mode registers no node and keeps only the outbox; the shared app sends what it holds.
                services.DisableAllExternalWolverineTransports();
                services.ConfigureWolverine(options =>
                {
                    options.Durability.Mode = DurabilityMode.ServerlessWithOutbox;
                    options.Durability.DurabilityAgentEnabled = false;
                });
            }
#endif
#if (UseAi)
            // The model: a fake that answers at once and knows what it says (Ai/FakeAi.cs).
            services.AddKeyedSingleton<IChatClient>(AiSetup.ProviderKey, new FakeChatClient());
#endif
#if (UseRag)
            services.AddKeyedSingleton<IEmbeddingGenerator<string, Embedding<float>>>(AiSetup.ProviderKey, new FakeEmbeddingGenerator());
#endif
#if (UseJobs)
            services.AddScoped<FlakyJob>();
#endif
#if (UseMessaging && UseAppEvents)
            // Sees every app event the listeners get, for the outbox tests.
            services.AddSingleton<RecordingSink>();
            services.AddSingleton<IAppEventSink>(provider => provider.GetRequiredService<RecordingSink>());
#endif
#if (UseHostedJobs)
            services.AddScoped<CountingRecurringJob>();
#endif
#if (UseHangfire)
            WithoutHangfireLogs(services);
#endif
#if (UseWebhooks || UseNotifications || UseMeilisearch || UseRag)
            if (_started)
            {
                WithoutDeliveryLoops(services);
            }
#endif
#if (UseIdentity && UseSmtp)
            services.AddSingleton<IEmailTransport>(Emails);
#elif (UseIdentity)
            services.AddSingleton<IEmailSender<AppUser>>(Emails);
#endif
#if (UseIdentity)
            // The breached-password list, without the network (FakePwnedPasswords.Breached is on it).
            services.AddHttpClient(PwnedPasswords.ClientName).ConfigurePrimaryHttpMessageHandler(() => new FakePwnedPasswords());
#endif
#if (UseExternal)
            services.AddSingleton<IExternalProviderMetadata, TestProviderMetadata>();
#endif
#if (UseStripe)
            services.AddHttpClient(StripeBilling.ClientName).ConfigurePrimaryHttpMessageHandler(() => new FakeProviderApi.Handler(BillingApi));
#elif (UseIyzico)
            services.AddHttpClient(IyzicoBilling.ClientName).ConfigurePrimaryHttpMessageHandler(() => new FakeProviderApi.Handler(BillingApi));
#endif
#if (UseWebhooks)
            services.AddHttpClient(WebhookDispatcher.ClientName).ConfigurePrimaryHttpMessageHandler(() => new WebhookReceiver.Handler(Subscribers));
            services.AddSingleton(HandledWebhooks);
            services.AddIncomingWebhookHandler<RecordingWebhookHandler>(IncomingWebhookTests.Source);
#endif
#if (UseOidc)
            // Trust the test signing key instead of fetching the provider's metadata.
            services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                options.Configuration = new OpenIdConnectConfiguration { Issuer = TestTokens.Issuer };
                options.Configuration.SigningKeys.Add(TestTokens.SigningKey);
            });
#endif
        });
#endif
    }
#if (UseMessaging)

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
#endif
#if (UseWebhooks || UseNotifications || UseMeilisearch || UseRag)

    /// <summary>Removes the loops that claim outbox rows, for apps a test starts next to the shared one.</summary>
    private static void WithoutDeliveryLoops(IServiceCollection services)
    {
        Type[] loops =
        [
#if (UseWebhooks)
            typeof(WebhookDispatchLoop),
            typeof(IncomingWebhookLoop),
#endif
#if (UseNotifications)
            typeof(NotificationDispatchLoop),
#endif
#if (UseMeilisearch)
            typeof(MeilisearchSyncLoop),
#endif
#if (UseRag)
            typeof(RetrievalIndexLoop),
            typeof(RetrievalStartup),
#endif
        ];
        foreach (var loop in services.Where(service => service.ServiceType == typeof(IHostedService) && loops.Contains(service.ImplementationType)).ToList())
        {
            services.Remove(loop);
        }
    }
#endif
#if (UseHangfire)

    /// <summary>
    /// Hangfire logs through a static that every app it starts replaces. An app a test starts would
    /// leave it on a disposed logger when it stops, so tests leave Hangfire's logs out.
    /// </summary>
    internal static void WithoutHangfireLogs(IServiceCollection services)
    {
        var hangfire = services.Single(service => service.ServiceType == typeof(IGlobalConfiguration));
        services.Replace(ServiceDescriptor.Singleton<IGlobalConfiguration>(provider =>
        {
            var configuration = (IGlobalConfiguration)hangfire.ImplementationFactory!(provider);
            configuration.UseLogProvider(new AspNetCoreLogProvider(NullLoggerFactory.Instance));
            return configuration;
        }));
    }
#endif
}
