using System.Globalization;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace MyProject.Server.Presence;

/// <summary>Presence settings, bound from the <c>Presence</c> section. The Redis connection string is <c>ConnectionStrings:Presence</c>.</summary>
internal sealed class PresenceOptions
{
    public const string SectionName = "Presence";

    /// <summary>Prefix of every key, so several apps can share one Redis.</summary>
    public string KeyPrefix { get; set; } = "ek-app-slug:presence";

    /// <summary>How often each server writes its counts.</summary>
    [System.ComponentModel.DataAnnotations.Range(1, 300)]
    public int HeartbeatSeconds { get; set; } = 5;
}

/// <summary>
/// Presence shared by every server instance. Each server writes its own counts to a hash every
/// heartbeat, with an expiry of three heartbeats, and lists itself in a sorted set scored by time;
/// readers add up the servers seen recently. A server that dies drops out within three heartbeats.
/// </summary>
internal sealed partial class RedisPresence(
    IConnectionMultiplexer redis,
    LocalPresence local,
    IOptions<PresenceOptions> options,
    TimeProvider time,
    ILogger<RedisPresence> logger) : BackgroundService, IPresence
{
    private readonly string _instance = $"{Environment.MachineName}-{Guid.NewGuid().ToString("N")[..8]}";
    private int _stopped;

    private string Servers => $"{options.Value.KeyPrefix}:servers";

    private TimeSpan Expiry => TimeSpan.FromSeconds(options.Value.HeartbeatSeconds * 3);

    public async Task<PresenceSnapshot> GetAsync(CancellationToken cancellationToken)
    {
        var db = redis.GetDatabase();
        var now = time.GetUtcNow().ToUnixTimeSeconds();
        var alive = await db.SortedSetRangeByScoreAsync(Servers, now - Expiry.TotalSeconds, double.PositiveInfinity);
        var online = 0;
        var rooms = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var server in alive)
        {
            foreach (var entry in await db.HashGetAllAsync(Key(server!)))
            {
                var count = (int)entry.Value;
                if (entry.Name == "*")
                {
                    online += count;
                }
                else
                {
                    rooms[entry.Name!] = rooms.GetValueOrDefault(entry.Name!) + count;
                }
            }
        }

        return new PresenceSnapshot(online, rooms, alive.Length);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.HeartbeatSeconds), time);
        try
        {
            do
            {
                try
                {
                    await PublishAsync();
                }
                catch (Exception exception) when (exception is RedisException or TimeoutException)
                {
                    // Presence is a nice-to-have: keep serving and try again on the next beat.
                    LogPublishFailed(logger, exception);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        // A host can be stopped twice (a stop overlapping disposal); the second must not touch a
        // connection that may already be closed.
        if (Interlocked.Exchange(ref _stopped, 1) == 1)
        {
            return;
        }

        try
        {
            // Gone at once instead of after the expiry, so counts drop as soon as a server stops.
            var db = redis.GetDatabase();
            await db.SortedSetRemoveAsync(Servers, _instance);
            await db.KeyDeleteAsync(Key(_instance));
        }
        // Best effort: the keys expire by themselves, and while the host is disposed the connection can
        // close under this cleanup.
        catch (Exception exception) when (exception is RedisException or TimeoutException or ObjectDisposedException)
        {
            LogPublishFailed(logger, exception);
        }
    }

    private async Task PublishAsync()
    {
        var snapshot = local.Now();
        var fields = snapshot.Rooms.Select(room => new HashEntry(room.Key, room.Value)).Append(new HashEntry("*", snapshot.Online)).ToArray();
        var now = time.GetUtcNow().ToUnixTimeSeconds();
        var batch = redis.GetDatabase().CreateTransaction();
        _ = batch.KeyDeleteAsync(Key(_instance));
        _ = batch.HashSetAsync(Key(_instance), fields);
        _ = batch.KeyExpireAsync(Key(_instance), Expiry);
        _ = batch.SortedSetAddAsync(Servers, _instance, now);
        _ = batch.SortedSetRemoveRangeByScoreAsync(Servers, double.NegativeInfinity, now - (Expiry.TotalSeconds * 10));
        await batch.ExecuteAsync();
    }

    private string Key(string server) => string.Create(CultureInfo.InvariantCulture, $"{options.Value.KeyPrefix}:server:{server}");

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not publish presence to Redis")]
    private static partial void LogPublishFailed(ILogger logger, Exception exception);
}
