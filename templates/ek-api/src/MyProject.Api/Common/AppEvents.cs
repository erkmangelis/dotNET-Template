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
internal sealed record AppEvent(string Type, string? UserId, object Data)
#if (UseRealtime && UseTenancy)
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
{
    /// <summary>Real-time only: everyone connected who holds this permission hears it, instead of <see cref="UserId"/> alone.</summary>
    public string? Permission { get; init; }
}
#else
;
#endif

/// <summary>One listener. Each feature that reacts to events registers one.</summary>
internal interface IAppEventSink
{
    Task HandleAsync(AppEvent appEvent, DateTimeOffset occurredAt, CancellationToken cancellationToken);
}

/// <summary>
/// Hands an event to every <see cref="IAppEventSink"/>. Publish after the change is saved: a listener
/// that fails is logged and the others still run, so a failed listener never undoes the change.
/// </summary>
internal sealed partial class AppEvents(IEnumerable<IAppEventSink> sinks, TimeProvider time, ILogger<AppEvents> logger)
{
    public async Task PublishAsync(AppEvent appEvent, CancellationToken cancellationToken)
    {
        var occurredAt = time.GetUtcNow();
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
