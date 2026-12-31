# Messaging

The API publishes **integration events** (facts other services may react to) over **RabbitMQ**,
with [Wolverine](https://wolverinefx.net) (MIT). Setup is in
`src/MyProject.Api/Infrastructure/Messaging/MessagingSetup.cs`.

| Piece | Where | What it does |
| --- | --- | --- |
| Events | `NoteEvents.cs` | `NoteCreated`, `NoteUpdated`, `NoteDeleted`: public records, a contract like the HTTP API |
| Outbox | app database, schema `wolverine` | events are saved with the change and sent after it commits |
| Inbox | app database | incoming messages are stored first, so a duplicate is handled once |
| Workflow | `Features/Notes/NoteFollowUp.cs` | a saga: a note nobody touches for a day is due a follow-up |
| Broker | `broker` in `compose.yaml` | RabbitMQ 4.2 with the management UI on http://localhost:15672 |

## Why an outbox

Saving a note and sending `NoteCreated` are two systems. Without an outbox one can happen without the
other: the save commits and the app dies before the send, or the send goes out and the save rolls back.
The note endpoints do both in one database transaction instead:

```csharp
await using var transaction = await outbox.DbContext.Database.BeginTransactionAsync(cancellationToken);
await store.TryAddAsync(note, cancellationToken);  // the change
await outbox.PublishAsync(Created(note));          // the event, stored in the same transaction
await outbox.SaveChangesAndFlushMessagesAsync(cancellationToken); // commit, then send
```

After the commit Wolverine sends the event. If RabbitMQ is down it stays in the outbox table and goes
out when the broker is back; `MessagingTests` stops the broker, creates a note, starts the broker and
checks the event still arrives. Delivery is **at least once**: a consumer can see an event twice, so
handlers must be idempotent (the inbox already drops exact duplicates).

<!--#if (UseAppEvents) -->
## App events through the outbox

App events (what real-time clients, webhook subscribers and the search index get) take the same
path. `NoteService` hands its event to the outbox before the commit:

```csharp
await events.PublishAsync(outbox, NoteEvent(AppEventTypes.NoteCreated, note)); // stored with the change
await outbox.SaveChangesAndFlushMessagesAsync(cancellationToken);
```

The event is saved as an `AppEventMessage` in the same transaction and, after the commit, goes to a
durable local queue in the API, where `AppEventMessageHandler` hands it to the listeners. A crash
between the commit and the delivery delays the event; it never loses it. Listeners can see an event
twice, so they must be safe to run twice. `AppEvents.PublishAsync(appEvent)` without an outbox still
delivers at once, in memory, for work that has no transaction of its own.

<!--#endif -->
<!--#if (UseWorker) -->
## The worker sends, the API handles

The worker registers a send-only bus (`builder.AddMessaging(listen: false)`): no handlers, no
listening. A job in the worker publishes through `IDbContextOutbox<AppDbContext>` exactly as an
endpoint does, and the message goes to the API's queue, so each message keeps one handler in one
process. `compose.yaml` and the AppHost give the worker the broker's connection string.

<!--#endif -->
## The follow-up workflow

`NoteFollowUp` is a saga, a small state machine kept in the database:

1. `NoteCreated` starts it and schedules `FollowUpDue` for `Messaging:FollowUpAfterSeconds` later
   (a day by default).
2. `NoteUpdated` or `NoteDeleted` for the same note completes it: no follow-up needed.
3. If `FollowUpDue` arrives first, it publishes `NoteFollowUpDue`, which `NoteFollowUpDueHandler` logs.
   Replace the log with the real action, such as an email or a notification.

The scheduled message and the saga's state survive restarts of the app and of the broker. With more
than one instance, Wolverine's database lock makes sure one of them runs scheduled work.

## Order

The service's queue is handled one message at a time (`.Sequential()` in `MessagingSetup`), so a
note's events arrive at the saga in the order they were published. In parallel, `NoteUpdated` could be
handled before `NoteCreated` had started the saga, and the note would wrongly come due. If you add
handlers that do not care about order and need more throughput, give them their own queue and raise
its parallelism there.

## Add an event or a consumer

- **Publish**: add a record next to the others, publish it through `IDbContextOutbox` in the same
  transaction as the change, and route it in `MessagingSetup` with `PublishMessage<T>().ToRabbitExchange(...)`.
- **Consume**: add a public class with a `Handle(TEvent message)` method. Wolverine finds it; there
  is no interface to implement. Take what you need as more parameters (services, `CancellationToken`).
  Three rules Wolverine applies without a word, each of which loses messages silently:
  - **The class name must end in `Handler` or `Consumer`.** Wolverine finds no other name; it logs a
    warning at most. (The analyzers forbid names ending in `EventHandler`, CA1711: write
    `NoteEventsHandler`.)
  - **Generated code sees only public types**, and Wolverine refuses `IServiceProvider` as a
    parameter. This app's services are internal, so take `IServiceScopeFactory` and resolve them in
    `MessageScope.RunAsync` (`Infrastructure/Messaging/MessageScope.cs`). Event records are public
    already, because other services read them.
  - **A saga takes the messages it handles alone.** A plain handler of the same message elsewhere
    is never called. Do that work from the saga's own handler instead. `MessagingSetup` calls
    `AssertNoCombinedHandlers()`, so two handlers of one message fail at startup.
- **Another service's events**: bind this service's queue to that service's exchange with another
  `BindExchange(...)`, or listen to another queue.

Change events like an HTTP API: add fields, never rename or remove one, and publish a new event type
for a breaking change, because other services deploy on their own schedule.

## Settings

| Setting | Default | Meaning |
| --- | --- | --- |
| `ConnectionStrings:Messaging` | none | `amqp://user:password@host:5672`; compose sets it from `RABBITMQ_PASSWORD` |
| `Messaging:AutoProvision` | `true` | create the exchange and queue at startup; turn off where operations owns the broker |
| `Messaging:FollowUpAfterSeconds` | `86400` | how long a note may sit untouched before it is due a follow-up |

## Generated code

Wolverine generates the glue code for each handler and compiles it at startup
(`WolverineFx.RuntimeCompilation`). That costs a second or two on a cold start. To skip it, generate the
code ahead of time: end `Program.cs` with `return await app.RunJasperFxCommands(args);`, run
`dotnet run --project src/MyProject.Api -- codegen write`, commit the `Internal/Generated` folder and set
`options.CodeGeneration.TypeLoadMode = TypeLoadMode.Static`. Regenerate whenever a handler changes.

## Tests

`tests/MyProject.Api.IntegrationTests/Messaging` starts a RabbitMQ container and runs a real flow:
a note comes due, a changed note does not, and an event waits out a broker restart in the outbox.
The tests shorten the follow-up to a few seconds.
