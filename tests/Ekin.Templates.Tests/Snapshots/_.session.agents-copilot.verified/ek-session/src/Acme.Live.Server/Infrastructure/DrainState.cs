using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Acme.Live.Server.Infrastructure;

/// <summary>Whether the server is stopping. While it is, new connections get 503 and /health/ready fails, so load balancers move on.</summary>
internal sealed class DrainState : IHealthCheck
{
    private volatile bool _draining;

    public bool IsDraining => _draining;

    public void Start() => _draining = true;

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(_draining ? HealthCheckResult.Unhealthy("The server is stopping.") : HealthCheckResult.Healthy());
}

/// <summary>
/// Stops the server gently: before ASP.NET Core stops, tell every client the server is closing and
/// when to come back, close their connections, then let every room finish what it was doing.
/// Clients resume with their token on the next server (or this one after a restart, if it is quick).
/// </summary>
internal sealed partial class GracefulShutdown(
    DrainState drain,
    SessionRegistry sessions,
    RoomRegistry rooms,
    IMessageCodec codec,
    IOptions<ServerOptions> options,
    TimeProvider time,
    ILogger<GracefulShutdown> logger) : IHostedLifecycleService
{
    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Runs before any service stops, so connections are still open to say goodbye on.</summary>
    public async Task StoppingAsync(CancellationToken cancellationToken)
    {
        drain.Start();
        var closing = codec.Encode(new ServerClosing(options.Value.RetryAfterSeconds));
        var connected = sessions.All.Select(session => session.Connection).OfType<IClientConnection>().ToList();
        LogDraining(logger, connected.Count);
        foreach (var connection in connected)
        {
            connection.TrySend(new OutboundMessage(closing, Reliable: true));
            connection.Close(CloseCodes.ServerRestart, "server restart");
        }

        // Give the goodbyes a moment to go out; the clients close their side and the loops end.
        var deadline = time.GetTimestamp();
        while (sessions.All.Any(session => session.IsConnected)
            && time.GetElapsedTime(deadline) < TimeSpan.FromSeconds(Math.Min(5, options.Value.ShutdownTimeoutSeconds))
            && !cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), time, cancellationToken);
        }

        await rooms.StopAllAsync();
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information, Message = "Stopping: telling {Count} connected clients to come back later")]
    private static partial void LogDraining(ILogger logger, int count);
}
