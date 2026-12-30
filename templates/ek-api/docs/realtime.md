# Real-time

Connected clients hear about changes as they happen, on three channels. All three carry the same
events; pick the one that suits the client.

| Channel | Route | Use it for |
| --- | --- | --- |
| SignalR | `/v1/realtime/hub` | Apps with a SignalR client (JavaScript, .NET, Java, Swift); it reconnects and falls back for you |
| Server-sent events | `GET /v1/realtime/events` | Browsers and scripts that only listen: plain HTTP, `EventSource` in the browser |
| WebSocket | `/v1/realtime/ws` | Clients without SignalR that also want to send (a game, a device, another language) |

Every event has the same shape:

```json
<!--#if (UseNotes) -->
{ "id": "…", "type": "note.created", "occurredAt": "2026-10-31T09:00:00Z", "data": { … } }
<!--#else -->
{ "id": "…", "type": "order.created", "occurredAt": "2026-10-31T09:00:00Z", "data": { … } }
<!--#endif -->
```

<!--#if (UseAuth) -->
A user hears only about their own records. Events with no user (system-wide events) go to everyone
connected.
<!--#else -->
Every connected client hears every event: there are no users to tell apart.
<!--#endif -->

## Publishing an event

<!--#if (UseNotes) -->
Endpoints publish through `AppEvents` after the change is saved, as the notes endpoints do:

```csharp
await events.PublishAsync(new AppEvent(AppEventTypes.NoteCreated, userId, NoteResponse.From(note)), cancellationToken);
```
<!--#else -->
Endpoints publish through `AppEvents` after the change is saved. For an `orders` feature you might
add, with `OrderCreated = "order.created"` in `AppEventTypes`:

```csharp
await events.PublishAsync(new AppEvent(AppEventTypes.OrderCreated, userId, OrderResponse.From(order)), cancellationToken);
```
<!--#endif -->

Add the type to `AppEventTypes` first. `AppEvents` hands the event to every `IAppEventSink`; the
real-time publisher is one of them. To send to one user directly, inject `IRealtimePublisher`.
A failing sink is logged and never fails the request.

Events are best effort: a client that is offline misses them. Clients should load the current state
when they connect and use events to stay up to date, not as the only record of a change.

## SignalR

```js
const connection = new signalR.HubConnectionBuilder()
<!--#if (UseAuth) -->
  .withUrl("/v1/realtime/hub", { accessTokenFactory: () => accessToken })
<!--#else -->
  .withUrl("/v1/realtime/hub")
<!--#endif -->
  .withAutomaticReconnect()
  .build();
connection.on("event", message => console.log(message.type, message.data));
await connection.start();
```

## Server-sent events

```js
<!--#if (UseAuth) -->
const events = new EventSource(`/v1/realtime/events?access_token=${accessToken}`);
<!--#else -->
const events = new EventSource("/v1/realtime/events");
<!--#endif -->
<!--#if (UseNotes) -->
events.addEventListener("note.created", event => console.log(JSON.parse(event.data)));
<!--#else -->
events.addEventListener("order.created", event => console.log(JSON.parse(event.data)));
<!--#endif -->
```

The stream starts with a `connected` event and sends a `heartbeat` event when it has been quiet for
`Realtime:KeepAliveSeconds`, so proxies do not close it. The SSE event name is the event type.

## WebSocket protocol

Messages are JSON text frames with a `type`. The client speaks first and says which protocol
versions it understands; the server picks one:

```text
client: {"type":"hello","versions":[1]}
server: {"type":"welcome","version":1,"connectionId":"…"}
<!--#if (UseNotes) -->
server: {"type":"event","id":"…","event":"note.created","occurredAt":"…","data":{…}}
<!--#else -->
server: {"type":"event","id":"…","event":"order.created","occurredAt":"…","data":{…}}
<!--#endif -->
client: {"type":"ping"}        server: {"type":"pong","serverTime":"…"}
```

| Close code | Why |
| --- | --- |
| 1008 (policy violation) | No `hello` within `Realtime:HandshakeTimeoutSeconds`, no common version, or the client fell too far behind |
| 1007 (invalid payload) | A frame that is not JSON |
| 1009 (message too big) | A frame over `Realtime:MaxMessageBytes` |

When the protocol changes in a way old clients cannot read, add version 2 to
`WebSocketSession.SupportedVersions` and keep 1 until the old clients are gone.

## Safety

- Browsers send cookies with a WebSocket from any site, so the WebSocket refuses a page from
  another origin (403) unless the origin is in `Cors:AllowedOrigins`. Clients that are not browsers
  send no `Origin` and are not affected.
<!--#if (UseAuth) -->
- Browsers cannot set headers on a WebSocket or an `EventSource`, so on `/v1/realtime` routes only
  the access token may come in the `access_token` query parameter. Keep access tokens short-lived:
  query strings can end up in proxy logs. API keys cannot connect.
<!--#endif -->
- Each connection has a queue of `Realtime:MaxQueuedMessages` events. A client that cannot keep up
  is disconnected instead of growing the server's memory; it reconnects and reloads.

## Several instances

Each instance only reaches the clients connected to it. With more than one instance behind a load
balancer, add a backplane (for SignalR, the Redis backplane or Azure SignalR Service) and make
`RealtimePublisher` publish through it, or keep each user's connections on one instance with sticky
sessions. SignalR without WebSockets needs sticky sessions in any case.
