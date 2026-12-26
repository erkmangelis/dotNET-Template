namespace MyProject.Server.Sessions;

/// <summary>
/// A token bucket: holds up to <c>burst</c> tokens and refills <c>perSecond</c> a second. Each
/// message takes one, so short bursts pass and a steady flood is cut to the average rate.
/// Not thread-safe; a session's messages are read by one loop.
/// </summary>
internal sealed class TokenBucket(int perSecond, int burst, TimeProvider time)
{
    private double _tokens = burst;
    private long _last = time.GetTimestamp();

    public bool TryTake()
    {
        var now = time.GetTimestamp();
        _tokens = Math.Min(burst, _tokens + (time.GetElapsedTime(_last, now).TotalSeconds * perSecond));
        _last = now;
        if (_tokens < 1)
        {
            return false;
        }

        _tokens--;
        return true;
    }
}
