using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Acme.Live.Server.Data;

/// <summary>
/// Writes chat lines and round results to the database in the background, in batches. A room
/// only queues them and carries on: a slow or missing database never holds up a tick. When the
/// queue is full, new records are dropped and counted (<c>dropped{reason="database"}</c>).
/// </summary>
internal sealed partial class RoomArchive(
    IDbContextFactory<ServerDbContext> contexts,
    IOptions<DatabaseOptions> options,
    ServerMetrics metrics,
    TimeProvider time,
    ILogger<RoomArchive> logger) : BackgroundService
{
    private const int BatchSize = 500;

    private readonly Channel<object> _queue = Channel.CreateBounded<object>(new BoundedChannelOptions(options.Value.WriteQueueLength)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait,
    });

    public int HistoryLength => options.Value.ChatHistoryLength;

    public void Chat(string room, Session from, string text, DateTimeOffset at) => Queue(new ChatRecord
    {
        Room = room,
        SenderId = from.Id,
        SenderName = from.Name,
        UserId = from.UserId,
        Text = text,
        SentAt = at,
    });

    public void Result(string room, JsonElement result) => Queue(new ResultRecord
    {
        Room = room,
        Result = JsonDocument.Parse(result.GetRawText()),
        EndedAt = time.GetUtcNow(),
    });

    /// <summary>The newest chat lines of a room, oldest first. Empty when the database cannot be reached.</summary>
    public async Task<IReadOnlyList<ChatEntry>> RecentChatAsync(string room, CancellationToken cancellationToken = default)
    {
        if (HistoryLength == 0)
        {
            return [];
        }

        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            var newest = await db.ChatMessages.AsNoTracking()
                .Where(chat => chat.Room == room)
                .OrderByDescending(chat => chat.SentAt)
                .Take(HistoryLength)
                .Select(chat => new ChatEntry(new MemberInfo(chat.SenderId, chat.SenderName), chat.Text, chat.SentAt))
                .ToListAsync(cancellationToken);
            newest.Reverse();
            return newest;
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not OutOfMemoryException)
        {
            LogReadFailed(logger, exception, room);
            return [];
        }
    }

    /// <summary>Takes no more records and waits (within the host's shutdown time) for the queued ones to be written.</summary>
    public override Task StopAsync(CancellationToken cancellationToken)
    {
        _queue.Writer.TryComplete();
        return base.StopAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var cleaning = CleanUpAsync(stoppingToken);
        var batch = new List<object>(BatchSize);

        // Not cancelled by stoppingToken: the loop ends when StopAsync completes the queue and it is empty.
        while (await _queue.Reader.WaitToReadAsync(CancellationToken.None))
        {
            while (batch.Count < BatchSize && _queue.Reader.TryRead(out var record))
            {
                batch.Add(record);
            }

            await WriteAsync(batch);
            batch.Clear();
        }

        await cleaning;
    }

    private void Queue(object record)
    {
        if (!_queue.Writer.TryWrite(record))
        {
            metrics.Dropped("database");
        }
    }

    private async Task WriteAsync(List<object> batch)
    {
        try
        {
            await using var db = await contexts.CreateDbContextAsync();
            db.AddRange(batch);
            await db.SaveChangesAsync();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Lost, not retried: a database that is down would otherwise fill memory. The log says how many.
            LogWriteFailed(logger, exception, batch.Count);
            for (var i = 0; i < batch.Count; i++)
            {
                metrics.Dropped("database");
            }
        }
    }

    private async Task CleanUpAsync(CancellationToken stoppingToken)
    {
        if (options.Value.ChatRetentionDays == 0)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), time);
        try
        {
            do
            {
                try
                {
                    var before = time.GetUtcNow().AddDays(-options.Value.ChatRetentionDays);
                    await using var db = await contexts.CreateDbContextAsync(stoppingToken);
                    var deleted = await db.ChatMessages.Where(chat => chat.SentAt < before).ExecuteDeleteAsync(stoppingToken);
                    LogCleanedUp(logger, deleted);
                }
                catch (Exception exception) when (exception is not OperationCanceledException and not OutOfMemoryException)
                {
                    LogCleanUpFailed(logger, exception);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read the chat history of room {Room}")]
    private static partial void LogReadFailed(ILogger logger, Exception exception, string room);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not write {Count} chat lines or results; they are lost")]
    private static partial void LogWriteFailed(ILogger logger, Exception exception, int count);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Deleted {Count} chat lines past their retention")]
    private static partial void LogCleanedUp(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not delete old chat lines")]
    private static partial void LogCleanUpFailed(ILogger logger, Exception exception);
}
