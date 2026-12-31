using System.Collections.Concurrent;

namespace MyProject.Api.IntegrationTests.Messaging;

/// <summary>A listener that keeps what it hears, for tests of how app events arrive.</summary>
internal sealed class RecordingSink : IAppEventSink
{
    private readonly ConcurrentQueue<AppEvent> _events = new();

    public IReadOnlyList<AppEvent> Events => [.. _events];

    public Task HandleAsync(AppEvent appEvent, DateTimeOffset occurredAt, CancellationToken cancellationToken)
    {
        _events.Enqueue(appEvent);
        return Task.CompletedTask;
    }
}
