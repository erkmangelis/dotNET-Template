using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace MyProject.Api.Features.Realtime;

/// <summary>
/// What every channel carries: a SignalR <c>event</c> call, an SSE event (named by <see cref="Type"/>,
/// with <see cref="Id"/> as its id) and a WebSocket <c>event</c> frame.
/// </summary>
public sealed record RealtimeMessage(string Id, string Type, DateTimeOffset OccurredAt, object Data);

/// <summary>Sends a message to connected clients, on every channel at once.</summary>
internal interface IRealtimePublisher
{
#if (UseAuth)
    /// <summary>Sends to <paramref name="userId"/>'s connections, or to everyone's when it is null.</summary>
#else
    /// <summary>Sends to every connected client. <paramref name="userId"/> is for apps with sign-in; leave it null.</summary>
#endif
    Task PublishAsync(string? userId, string type, object data, CancellationToken cancellationToken);

    /// <summary>Sends to <paramref name="audience"/>: one user, a group (see <see cref="RealtimeAudience"/>) or everyone.</summary>
    Task PublishAsync(RealtimeAudience audience, string type, object data, CancellationToken cancellationToken);
}

/// <summary>
/// The SignalR hub's clients, plus the server-sent event and WebSocket connections in
/// <see cref="RealtimeConnections"/>. Connections live in this process: with more than one instance,
/// a client only hears what its own instance publishes (see docs/realtime.md for a backplane).
/// </summary>
internal sealed class RealtimePublisher(IHubContext<RealtimeHub> hub, RealtimeConnections connections, TimeProvider time)
    : IRealtimePublisher, IAppEventSink
{
    public Task PublishAsync(string? userId, string type, object data, CancellationToken cancellationToken) =>
        SendAsync(userId is null ? RealtimeAudience.Everyone : RealtimeAudience.User(userId), type, data, time.GetUtcNow(), cancellationToken);

    public Task PublishAsync(RealtimeAudience audience, string type, object data, CancellationToken cancellationToken) =>
        SendAsync(audience, type, data, time.GetUtcNow(), cancellationToken);

    public Task HandleAsync(AppEvent appEvent, DateTimeOffset occurredAt, CancellationToken cancellationToken) =>
        SendAsync(AudienceOf(appEvent), appEvent.Type, appEvent.Data, occurredAt, cancellationToken);

    /// <summary>
    /// A group the event names wins over its user: the user says whose it is (webhooks deliver by
    /// it), the group who should hear it now.
    /// </summary>
    internal static RealtimeAudience AudienceOf(AppEvent appEvent)
    {
#if (UseTenancy)
        if (appEvent.OrganizationId is { } organization)
        {
            return RealtimeAudience.Organization(organization, appEvent.Permission);
        }

#endif
#if (UseAuth)
        if (appEvent.Permission is { } permission)
        {
            return RealtimeAudience.WithPermission(permission);
        }

#endif
        return appEvent.UserId is { } userId ? RealtimeAudience.User(userId) : RealtimeAudience.Everyone;
    }

    private async Task SendAsync(RealtimeAudience audience, string type, object data, DateTimeOffset occurredAt, CancellationToken cancellationToken)
    {
        var message = new RealtimeMessage(Guid.CreateVersion7(occurredAt).ToString(), type, occurredAt, data);
        connections.Publish(audience, message);
        var clients = audience.UserId is { } userId ? hub.Clients.User(userId)
            : audience.Group is { } group ? hub.Clients.Group(group)
            : hub.Clients.All;
        await clients.SendAsync(RealtimeHub.EventMethod, message, cancellationToken);
    }
}

/// <summary>The server-sent event and WebSocket connections open in this process, each with its own bounded queue.</summary>
internal sealed class RealtimeConnections(IOptions<RealtimeOptions> options)
{
    private readonly ConcurrentDictionary<Guid, Subscription> _subscriptions = new();

    public int Count => _subscriptions.Count;

    /// <summary>Starts queueing the messages <paramref name="listener"/> hears. Dispose it when the connection ends.</summary>
    public Subscription Subscribe(RealtimeListener listener)
    {
        var subscription = new Subscription(this, listener, options.Value.MaxQueuedMessages);
        _subscriptions[subscription.Id] = subscription;
        return subscription;
    }

    public void Publish(RealtimeAudience audience, RealtimeMessage message)
    {
        foreach (var subscription in _subscriptions.Values)
        {
            if (audience.Includes(subscription.Listener))
            {
                subscription.Offer(message);
            }
        }
    }

    internal sealed class Subscription : IDisposable
    {
        private readonly RealtimeConnections _owner;
        private readonly Channel<RealtimeMessage> _queue;

        public Subscription(RealtimeConnections owner, RealtimeListener listener, int capacity)
        {
            _owner = owner;
            Listener = listener;
            _queue = Channel.CreateBounded<RealtimeMessage>(new BoundedChannelOptions(capacity) { SingleReader = true });
        }

        public Guid Id { get; } = Guid.NewGuid();

        public RealtimeListener Listener { get; }

        /// <summary>Completes with an error when the client fell too far behind; the connection then ends.</summary>
        public ChannelReader<RealtimeMessage> Reader => _queue.Reader;

        public void Offer(RealtimeMessage message)
        {
            // A client that cannot keep up is cut off rather than slowing everyone down or using unbounded memory.
            if (!_queue.Writer.TryWrite(message))
            {
                _queue.Writer.TryComplete(new SlowClientException());
            }
        }

        public void Dispose()
        {
            _queue.Writer.TryComplete();
            _owner._subscriptions.TryRemove(Id, out _);
        }
    }
}

/// <summary>A client's queue overflowed.</summary>
internal sealed class SlowClientException() : Exception("The client fell too far behind and was disconnected.");
