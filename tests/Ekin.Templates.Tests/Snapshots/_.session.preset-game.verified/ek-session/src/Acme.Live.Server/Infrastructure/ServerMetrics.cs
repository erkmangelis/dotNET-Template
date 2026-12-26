using System.Diagnostics.Metrics;

namespace Acme.Live.Server.Infrastructure;

/// <summary>
/// The server's own metrics, exported with the rest through OpenTelemetry. Watch the tick duration
/// against the tick period (50 ms at 20 Hz) and the dropped messages: those show overload first.
/// </summary>
internal sealed class ServerMetrics
{
    public const string MeterName = "Acme.Live.Server";

    private readonly UpDownCounter<int> _connections;
    private readonly Counter<long> _resumes;
    private readonly Counter<long> _received;
    private readonly Counter<long> _dropped;
    private readonly Counter<long> _bytesIn;
    private readonly Counter<long> _bytesOut;
    private readonly Histogram<double> _tickDuration;
    private readonly Counter<long> _tickOverruns;
    private readonly Counter<long> _ticksSkipped;

    public ServerMetrics(IMeterFactory meters)
    {
        var meter = meters.Create(MeterName);
        _connections = meter.CreateUpDownCounter<int>("server.connections", description: "Open client connections.");
        _resumes = meter.CreateCounter<long>("server.sessions.resumed", description: "Sessions picked up again after a dropped connection.");
        _received = meter.CreateCounter<long>("server.messages.received", description: "Messages from clients, by type.");
        _dropped = meter.CreateCounter<long>("server.messages.dropped", description: "Messages not delivered or not accepted, by reason.");
        _bytesIn = meter.CreateCounter<long>("server.bytes.received", unit: "By");
        _bytesOut = meter.CreateCounter<long>("server.bytes.sent", unit: "By");
        _tickDuration = meter.CreateHistogram<double>("server.room.tick.duration", unit: "ms", description: "Time one room tick took.");
        _tickOverruns = meter.CreateCounter<long>("server.room.tick.overruns", description: "Ticks that took longer than the tick period.");
        _ticksSkipped = meter.CreateCounter<long>("server.room.tick.skipped", description: "Ticks dropped because a room's inbox was full.");
    }

    public void ConnectionOpened() => _connections.Add(1);

    public void ConnectionClosed() => _connections.Add(-1);

    public void SessionResumed() => _resumes.Add(1);

    public void Received(string type) => _received.Add(1, new KeyValuePair<string, object?>("type", type));

    public void Dropped(string reason) => _dropped.Add(1, new KeyValuePair<string, object?>("reason", reason));

    public void BytesReceived(int count) => _bytesIn.Add(count);

    public void BytesSent(int count) => _bytesOut.Add(count);

    public void Tick(TimeSpan duration, TimeSpan period)
    {
        _tickDuration.Record(duration.TotalMilliseconds);
        if (duration > period)
        {
            _tickOverruns.Add(1);
        }
    }

    public void TickSkipped() => _ticksSkipped.Add(1);
}
