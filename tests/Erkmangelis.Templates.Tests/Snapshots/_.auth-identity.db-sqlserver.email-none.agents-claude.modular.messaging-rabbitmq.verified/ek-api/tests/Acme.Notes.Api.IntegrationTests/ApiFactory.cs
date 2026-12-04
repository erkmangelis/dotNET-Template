using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Testcontainers.MsSql;
using Testcontainers.RabbitMq;
using Wolverine;
using Wolverine.Runtime;

[assembly: AssemblyFixture(typeof(Acme.Notes.Api.IntegrationTests.ApiFactory))]

namespace Acme.Notes.Api.IntegrationTests;

/// <summary>
/// One running API for the whole test assembly, in the Testing environment.
/// It owns a throwaway SQL Server container and applies the migrations once before the first test.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly MsSqlContainer _database = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-CU21-ubuntu-22.04").Build();

    // RabbitMQ, on a host port that stays the same when a test stops and starts it again.
    private readonly int _brokerPort = FreePort();
    private readonly RabbitMqContainer _broker;

    internal RabbitMqContainer Broker => _broker;

    public CapturedEmails Emails { get; } = new();

    // Set once this app is up. Apps that tests start from it (WithWebHostBuilder) then run no
    // background workers of their own (see WithoutDeliveryLoops and Jobs:RunServer), so they never
    // claim this app's work and stop in the middle of it, leaving it leased until the claim expires.
    private bool _started;

    public ApiFactory() =>
        _broker = new RabbitMqBuilder("rabbitmq:4.2-management-alpine").WithPortBinding(_brokerPort, RabbitMqBuilder.RabbitMqPort).Build();

    public FakeLogCollector Logs => Services.GetFakeLogCollector();

    public async ValueTask InitializeAsync()
    {
        await _database.StartAsync();
        await _broker.StartAsync();

        // Starts the host, which applies the migrations.
        _ = Server;
        _started = true;
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _database.DisposeAsync();
        await _broker.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("RateLimiting:Enabled", "false");
        builder.UseSetting("Api:UseHttpsRedirection", "false");
        builder.UseSetting("ConnectionStrings:Default", _database.GetConnectionString());
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("ConnectionStrings:Messaging", $"amqp://{RabbitMqBuilder.DefaultUsername}:{RabbitMqBuilder.DefaultPassword}@127.0.0.1:{_brokerPort}");
        builder.UseSetting("Messaging:FollowUpAfterSeconds", MessagingTests.FollowUpAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.ConfigureLogging(logging => logging.AddFakeLogging());
        builder.ConfigureTestServices(services =>
        {
            // One node: no leader election between test apps, so the app starts quickly.
            services.RunWolverineInSoloMode();
            if (_started)
            {
                // Apps a test starts next to the shared one leave the broker's messages, and the inbox,
                // outbox and scheduled messages in the shared database, to it. Otherwise both apps would
                // recover and handle the same stored messages.
                services.DisableAllExternalWolverineTransports();
                services.ConfigureWolverine(options => options.Durability.DurabilityAgentEnabled = false);
                // In solo mode every app is node 1, so on the way out an app would hand back "its" stored
                // messages and delete "its" node: the shared app's, from under it. Stop without either.
                services.AddHostedService<QuickWolverineStop>();
            }
            services.AddSingleton<IEmailSender<AppUser>>(Emails);
        });
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>Makes Wolverine stop without draining, releasing messages or deregistering its node.</summary>
    private sealed class QuickWolverineStop(IWolverineRuntime runtime) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            ((WolverineRuntime)runtime).StopMode = StopMode.Quick;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
