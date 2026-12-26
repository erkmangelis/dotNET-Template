namespace MyProject.Server.Sessions;

/// <summary>Once a second, ends the sessions nobody resumed in time and takes them out of their rooms.</summary>
internal sealed partial class SessionReaper(SessionRegistry sessions, RoomRegistry rooms, TimeProvider time, ILogger<SessionReaper> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                foreach (var session in sessions.RemoveExpired())
                {
                    rooms.LeaveAll(session);
                    LogExpired(logger, session.Id);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Session {SessionId} expired without resuming")]
    private static partial void LogExpired(ILogger logger, string sessionId);
}
