#if (UseMessaging)
using System.Text.Json;
using System.Text.Json.Serialization;
using Wolverine.EntityFrameworkCore;

#endif
namespace MyProject.Api.Common;

/// <summary>Event types the app publishes. Clients and webhook subscribers see these names.</summary>
internal static class AppEventTypes
{
#if (UseNotes)
    public const string NoteCreated = "note.created";
    public const string NoteUpdated = "note.updated";
    public const string NoteDeleted = "note.deleted";
#else
    // Name your events here, for example: public const string OrderPlaced = "order.placed";
#endif
#if (UseMedia)
    public const string MediaReady = "media.ready";
    public const string MediaFailed = "media.failed";

    /// <summary>Real-time only, while a conversion runs: not stored for webhooks.</summary>
    public const string MediaProgress = "media.progress";

#if (UseNotes)
    public static readonly string[] All = [NoteCreated, NoteUpdated, NoteDeleted, MediaReady, MediaFailed];
#else
    public static readonly string[] All = [MediaReady, MediaFailed];
#endif
#elif (UseNotes)

    public static readonly string[] All = [NoteCreated, NoteUpdated, NoteDeleted];
#else

    public static readonly string[] All = [];
#endif
}

/// <summary>
#if (UseRealtime && UseWebhooks)
/// Something that happened, for connected clients (real-time channels) and webhook subscribers.
#elif (UseRealtime)
/// Something that happened, for connected clients (real-time channels).
#else
/// Something that happened, for webhook subscribers.
#endif
/// </summary>
/// <param name="Type">One of <see cref="AppEventTypes"/>.</param>
/// <param name="UserId">The user it belongs to, or null when it is for everyone.</param>
/// <param name="Data">The payload, serialized as JSON. Use a response record, never an entity.</param>
#if (UseRealtime && UseTenancy)
internal sealed record AppEvent(string Type, string? UserId, object Data)
{
    /// <summary>
    /// Real-time only: the organization whose connected members hear it, instead of <see cref="UserId"/> alone.
    /// Webhooks still deliver by <see cref="UserId"/>.
    /// </summary>
    public Guid? OrganizationId { get; init; }

    /// <summary>Real-time only: only listeners who hold this permission hear it (inside <see cref="OrganizationId"/>, when set).</summary>
    public string? Permission { get; init; }
}
#elif (UseRealtime && UseAuth)
internal sealed record AppEvent(string Type, string? UserId, object Data)
{
    /// <summary>Real-time only: everyone connected who holds this permission hears it, instead of <see cref="UserId"/> alone.</summary>
    public string? Permission { get; init; }
}
#else
internal sealed record AppEvent(string Type, string? UserId, object Data);
#endif

/// <summary>One listener. Each feature that reacts to events registers one.</summary>
internal interface IAppEventSink
{
    Task HandleAsync(AppEvent appEvent, DateTimeOffset occurredAt, CancellationToken cancellationToken);
}

/// <summary>
/// Hands an event to every <see cref="IAppEventSink"/>. Publish after the change is saved: a listener
/// that fails is logged and the others still run, so a failed listener never undoes the change.
#if (UseMessaging)
/// With messaging, publish through the outbox instead, in the transaction of the change
/// (<see cref="PublishAsync(IDbContextOutbox{AppDbContext}, AppEvent)"/>): the event is saved
/// with the change and handed to the listeners after the commit, also when the app stops in between.
#endif
/// </summary>
#if (UseMessaging && UseTenancy)
internal sealed partial class AppEvents(IEnumerable<IAppEventSink> sinks, TimeProvider time, TenantContext tenant, ILogger<AppEvents> logger)
#else
internal sealed partial class AppEvents(IEnumerable<IAppEventSink> sinks, TimeProvider time, ILogger<AppEvents> logger)
#endif
{
    public Task PublishAsync(AppEvent appEvent, CancellationToken cancellationToken) =>
        HandOutAsync(appEvent, time.GetUtcNow(), cancellationToken);
#if (UseMessaging)

    /// <summary>
    /// Stores the event in the outbox with the change the transaction saves. After the commit it reaches
    /// the listeners through <see cref="AppEventMessageHandler"/>, once the app is up again if it stopped
    /// in between. Delivery is at least once, so listeners must cope with an event twice. See docs/messaging.md.
    /// </summary>
    public ValueTask PublishAsync(IDbContextOutbox<AppDbContext> outbox, AppEvent appEvent)
    {
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(appEvent);
        var type = appEvent.Data.GetType();
        return outbox.PublishAsync(new AppEventMessage(
            appEvent.Type,
            appEvent.UserId,
            $"{type.FullName}, {type.Assembly.GetName().Name}",
            JsonSerializer.Serialize(appEvent.Data, type, AppEventMessage.Json),
#if (UseTenancy || (UseRealtime && UseAuth))
            time.GetUtcNow())
        {
#if (UseTenancy)
            TenantId = tenant.OrganizationId,
#endif
#if (UseRealtime && UseTenancy)
            OrganizationId = appEvent.OrganizationId,
#endif
#if (UseRealtime && UseAuth)
            Permission = appEvent.Permission,
#endif
        });
#else
            time.GetUtcNow()));
#endif
    }

    /// <summary>An event from the outbox, in a scope of its own: back to an <see cref="AppEvent"/>, then to the listeners.</summary>
    internal Task DeliverAsync(AppEventMessage message, CancellationToken cancellationToken)
    {
#if (UseTenancy)
        // As in the request that published it, so listeners that read tenant data see the same organization.
        if (message.TenantId is { } organizationId)
        {
            tenant.Enter(organizationId);
        }

#endif
        var data = JsonSerializer.Deserialize(message.Data, AppEventMessage.DataTypeOf(message.DataType), AppEventMessage.Json)
            ?? throw new InvalidOperationException($"Event {message.Type} has no data.");
#if ((UseRealtime && UseTenancy) || (UseRealtime && UseAuth))
        return HandOutAsync(new AppEvent(message.Type, message.UserId, data)
        {
#if (UseRealtime && UseTenancy)
            OrganizationId = message.OrganizationId,
#endif
#if (UseRealtime && UseAuth)
            Permission = message.Permission,
#endif
        }, message.OccurredAt, cancellationToken);
#else
        return HandOutAsync(new AppEvent(message.Type, message.UserId, data), message.OccurredAt, cancellationToken);
#endif
    }
#endif

    private async Task HandOutAsync(AppEvent appEvent, DateTimeOffset occurredAt, CancellationToken cancellationToken)
    {
        foreach (var sink in sinks)
        {
            try
            {
                await sink.HandleAsync(appEvent, occurredAt, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogSinkFailed(logger, appEvent.Type, sink.GetType().Name, exception);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Event {EventType} was not handed to {Sink}")]
    private static partial void LogSinkFailed(ILogger logger, string eventType, string sink, Exception exception);
}
#if (UseMessaging)

/// <summary>
/// An <see cref="AppEvent"/> on its way through the outbox to the API, which hands it to the listeners.
/// Public because Wolverine's generated code sees only public types. The data travels as JSON with
/// the name of its type, which must be one of the app's own.
/// </summary>
public sealed record AppEventMessage(string Type, string? UserId, string DataType, string Data, DateTimeOffset OccurredAt)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
#if (UseTenancy)

    /// <summary>The organization the publishing scope worked for, entered again before the listeners run.</summary>
    public Guid? TenantId { get; init; }
#endif
#if (UseRealtime && UseTenancy)

    public Guid? OrganizationId { get; init; }
#endif
#if (UseRealtime && UseAuth)

    public string? Permission { get; init; }
#endif

    /// <summary>The data's type, only from the app's own assemblies: a stored name never loads anything else.</summary>
    internal static Type DataTypeOf(string name)
    {
        var assembly = name[(name.LastIndexOf(',') + 1)..].Trim();
        var root = typeof(AppEventMessage).Assembly.GetName().Name!.Split('.')[0];
        if (assembly != root && !assembly.StartsWith(root + ".", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Event data type {name} is not one of the app's.");
        }

        return System.Type.GetType(name, throwOnError: true)!;
    }
}

/// <summary>Hands outbox events to the listeners. Wolverine finds handlers by the name ending in Handler.</summary>
public sealed class AppEventMessageHandler
{
    public static Task Handle(AppEventMessage message, IServiceScopeFactory scopes, CancellationToken cancellationToken) =>
        MessageScope.RunAsync(scopes, services => services.GetRequiredService<AppEvents>().DeliverAsync(message, cancellationToken));
}
#endif
