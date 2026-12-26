# R14a (1.2.0), the session server: a second template, WebSocket sessions that survive drops, rooms as actors on a tick

Until this release Ekin had one template, `ek-api`: request in, response out. Some products are not
shaped like that. In a multiplayer game, a virtual office, a shared whiteboard or a live quiz,
several people look at the same thing at once, and the server has to push changes to all of them
many times a second, whether anyone asked or not. This release adds a second template for that,
`ek-session`, and teaches the `ek` tool that there can be more than one template.

The idea that runs through it: **a real-time server is a scheduler, not a request handler.** An API
handles each request on its own and forgets it. A session server keeps state for every connected
person, runs every room's logic on a clock, and must keep going when one client is slow, one room is
busy, or the network drops for a few seconds. Almost every decision below is about who waits for
whom, and making sure the answer is "nobody waits for a stranger".

This is the core release of three. R14b (1.3.0) adds options to `ek-session` (sign-in, a database,
MessagePack, UDP, Redis presence, game and collaboration presets) and the website's support for it.
R14c (1.4.0) adds video and audio processing to `ek-api`.

## Contents

1. [A second template, not an option on ek-api](#1-a-second-template-not-an-option-on-ek-api)
2. [Raw WebSockets, not SignalR](#2-raw-websockets-not-signalr)
3. [A small JSON protocol with a type field and a versioned handshake](#3-a-small-json-protocol-with-a-type-field-and-a-versioned-handshake)
4. [Strict, source-generated JSON](#4-strict-source-generated-json)
5. [Sessions outlive connections: resume tokens and a replay buffer](#5-sessions-outlive-connections-resume-tokens-and-a-replay-buffer)
6. [Reliable and droppable messages](#6-reliable-and-droppable-messages)
7. [Rooms as actors on channels, not locks, not Orleans](#7-rooms-as-actors-on-channels-not-locks-not-orleans)
8. [A fixed tick on TimeProvider, and skipping ticks instead of queueing them](#8-a-fixed-tick-on-timeprovider-and-skipping-ticks-instead-of-queueing-them)
9. [Never wait for a slow client: one bounded queue and one writer per connection](#9-never-wait-for-a-slow-client-one-bounded-queue-and-one-writer-per-connection)
10. [Limits on everything a client can grow](#10-limits-on-everything-a-client-can-grow)
11. [Origins: cross-site WebSocket hijacking](#11-origins-cross-site-websocket-hijacking)
12. [Draining: saying goodbye before the process stops](#12-draining-saying-goodbye-before-the-process-stops)
13. [Metrics, not a log line per message](#13-metrics-not-a-log-line-per-message)
14. [Testing a WebSocket server](#14-testing-a-websocket-server)
15. [Teaching ek several templates](#15-teaching-ek-several-templates)
16. [Gotchas worth remembering](#16-gotchas-worth-remembering)

---

## 1. A second template, not an option on ek-api

**The choice.** `ek-session` is its own template (identity `Ekin.Templates.Session`) in the same
`Ekin.Templates` package, with its own catalog, presets, acceptance test and CI job.

**Why.** We asked whether a session server is "an API with a real-time option". `ek-api` already
has `--realtime`: SignalR channels that push notes and notifications to signed-in users. That fits
an app whose state lives in a database and changes when someone makes a request. A game or a
whiteboard is the other way round: the state lives in memory, in rooms, and changes on a clock.
Its Program.cs, folders, tests, load test and deployment notes have almost nothing in common with
the API's. Putting both behind options of one template would mean every file asks "which kind of
server am I?", and every one of the API's 28 options would need a rule against the session server.

**Alternatives.** An option `--kind api|session` on `ek-api` (the conditional maze above). A separate
package (`Ekin.Templates.Session`): another thing to install, publish and version, for no gain; one
package keeps one version number for everything Ekin generates.

**Trade-offs.** Code both templates need (the analyzers, the editorconfig, the security workflows,
the agent-guide tests) is copied, not shared. A fix to one must be made in the other. The snapshot
tests make that visible: a change to `templates/ek-api/src/MyProject.Analyzers` with no matching
change under `templates/ek-session` shows in review.

## 2. Raw WebSockets, not SignalR

**The choice.** The server accepts plain WebSockets at `/ws` (`app.UseWebSockets()`,
`AcceptWebSocketAsync`) and speaks its own small protocol over them.

**Why.** SignalR is excellent when both ends are .NET or JavaScript and you want remote procedure
calls: it adds a handshake, hubs, groups, reconnection and a choice of transports. But a session
server's clients are often game engines: Godot, Unity, Unreal, a mobile app. Each of them has a
WebSocket client built in; none has an official SignalR client, and the community ones lag behind.
A plain WebSocket with JSON messages can be spoken by any of them in an afternoon. We also want
control SignalR does not give: our own resume rules (section 5), our own back-pressure (section 9),
and a message format we could later swap for MessagePack or move to UDP.

**Alternatives.** SignalR (the reasons above; `ek-api --realtime` keeps using it, where it fits).
Server-Sent Events: one direction only, so inputs would need separate HTTP requests. gRPC streaming:
no browser support without a proxy, and heavy for an engine. WebTransport: promising (UDP-like
datagrams in the browser) but not in every browser and not in Kestrel without preview features.

**Trade-offs.** We own what SignalR would have given us for free: the handshake, reconnection, a
client library. The protocol doc (`docs/protocol.md`) and the test page's 150-line `client.js` are
that client library, and the price is real. R14b's `--transport udp` reuses the same sessions and
rooms because the transport is behind one interface:

```csharp
// templates/ek-session/src/MyProject.Server/Transport/IClientConnection.cs
internal interface IClientConnection
{
    IPAddress? RemoteAddress { get; }

    /// <summary>Queues a message without waiting. False when the queue is full.</summary>
    bool TrySend(OutboundMessage message);

    void Close(int code, string reason, bool flush = true);
}
```

Sessions and rooms only ever see `IClientConnection`. Nothing above the transport knows about
`System.Net.WebSockets`.

## 3. A small JSON protocol with a type field and a versioned handshake

**The choice.** Every message is one JSON object with a `type` (`hello`, `join`, `input`, `state`,
`error`…). The first message must be `hello`, listing the protocol versions the client speaks; the
server picks the highest it shares and says which in `welcome`.

```json
{"type":"hello","versions":[1],"name":"Ana"}
{"type":"welcome","version":1,"sessionId":"s_ckU0LX1F","token":"Cr6MTU4xtYH4lbRRdaFsxw","resumed":false,"resumeSeconds":30,"rooms":[]}
```

**Why.** A web page updates when you reload it. A game client on someone's phone does not: the
server must keep serving last month's client while the new one rolls out. Negotiating a version on
connect is how protocols such as TLS and HTTP/2 change without breaking old clients, and it costs
one array in the first message. We met the same idea in R07, where `ek-api`'s raw WebSocket
endpoint grew a version handshake; this is that endpoint grown into a server.

The flat `type` field (rather than an envelope like `{"type": ..., "payload": {...}}`) keeps every
message readable in a browser's network tab and easy to build in an engine's dictionary type.
Optional `id` on client messages comes back as `replyTo` on errors, so a client knows which of its
requests failed without the server answering every message.

**Alternatives.** A version in the URL (`/ws/v1`): simpler, but a client cannot offer several
versions, and every new version is a new endpoint. No version at all: fine until the first change.
JSON-RPC: a standard envelope, but its request/response shape does not fit a server that mostly
pushes.

**Trade-offs.** JSON is bigger and slower than a binary format; a state update for 16 players at 20
ticks a second is a few kilobytes a second per client. That is fine for most games and for every
collaboration app; R14b adds `--codec messagepack` for the rest, behind `IMessageCodec`.

## 4. Strict, source-generated JSON

**The choice.** The messages are records with `[JsonPolymorphic]` and `[JsonDerivedType]`, read and
written by a source-generated `JsonSerializerContext` that refuses unknown fields and missing
required ones, and allows the `type` field anywhere in the object.

```csharp
// templates/ek-session/src/MyProject.Server/Protocol/ProtocolJson.cs (trimmed)
[JsonSourceGenerationOptions(
    JsonSerializerDefaults.Web,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    AllowOutOfOrderMetadataProperties = true,
    RespectRequiredConstructorParameters = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    MaxDepth = 16)]
[JsonSerializable(typeof(ClientMessage))]
[JsonSerializable(typeof(ServerMessage))]
internal sealed partial class ProtocolJson : JsonSerializerContext;
```

**Why.** Source generation does the reflection work at build time, so the first message is as fast
as the millionth and the server could be trimmed or compiled ahead of time later. Strictness is a
security and debugging choice: `{"type":"join","room":"lobby","admin":true}` is refused, not
silently accepted, so a client bug (or a probe) shows up as `bad-message` immediately. System.Text.Json
normally wants the discriminator first; `AllowOutOfOrderMetadataProperties` (new in .NET 9) lifts
that, because engine JSON writers do not promise key order.

**Alternatives.** Reflection-based serialization (slower start, no trimming). Newtonsoft.Json
(slower, more allocation, a dependency). Hand-written `Utf8JsonReader` code (fastest, and a lot of
code to get wrong).

**Trade-offs.** Strict means a client that adds a field before the server knows it gets refused.
That is deliberate: new fields come with a new protocol version (section 3).

## 5. Sessions outlive connections: resume tokens and a replay buffer

**The choice.** A session (who you are, which rooms you are in, which messages you have been sent)
is separate from the connection that carries it. When a connection drops, the session waits
`Server:ResumeSeconds` (30). A client that reconnects with its 128-bit token and the last sequence
number it saw gets the same session back, with the messages it missed.

**Why.** Mobile networks drop for a second when a phone changes cell, laptops sleep, Wi-Fi hands over.
If a drop meant "you left the room", every one of those would kick a player out of a match and
announce it to everyone else. With a resume window the other members never notice.

The token is 16 random bytes from `RandomNumberGenerator`, so guessing a live one is hopeless, and
it is a bearer secret: it is never logged (the AGENTS.md says so, and the reviewer recipe checks
it). A client that closes on purpose sends close code 1000, and its session ends at once, so the
room sees it leave immediately rather than 30 seconds later.

Resuming is done under the session's lock, so nothing a room sends at the same moment can slip in
between the welcome and the replayed messages:

```csharp
// templates/ek-session/src/MyProject.Server/Sessions/Session.cs (trimmed)
lock (_lock)
{
    var previous = _connection;
    _connection = connection;
    connection.TrySend(new OutboundMessage(codec.Encode(welcome(this)), Reliable: true));
    var missed = _replay.After(last, _seq);          // null: some are gone
    foreach (var bytes in missed ?? [])
    {
        connection.TrySend(new OutboundMessage(bytes, Reliable: true));
    }

    return (previous, missed is not null);
}
```

If the client was away so long that the ring buffer (`Server:ReplayBufferLength`, 256) has
overwritten what it missed, the server sends a fresh `joined` for each room instead, with the full
state. Replaying is an optimisation; the full state is always correct.

**Alternatives.** No resume (simple; every drop is a leave). Resume by user id after sign-in
(needs accounts, which R14b adds as an option; a token works for guests too). Keeping sessions in
Redis so another server can resume them: R14b's `--presence redis` starts down that road.

**Trade-offs.** Sessions are in memory, so a restarted server forgets them: clients get a new session
and join again (section 12). A disconnected session holds a room seat for up to 30 seconds.

## 6. Reliable and droppable messages

**The choice.** Messages a client must not miss (someone joined, someone left, a chat line) are
numbered with a per-session `seq` and kept for replay. Room state is droppable: no number, not kept,
and the next tick replaces it.

**Why.** Not all messages are equal. If a client misses "Bo joined", its member list is wrong
forever. If it misses tick 1041's positions, tick 1042 has newer ones a twentieth of a second later.
Treating state as droppable keeps the replay buffer small (a few hundred messages cover minutes of
chat but only seconds of state) and lets a slow client skip ahead instead of falling further behind.

**Alternatives.** Everything reliable (the replay buffer fills with stale positions in seconds).
Everything droppable (the member list drifts). Delta compression with acknowledgements, as fast
shooters do (much more complex; a game that needs it can do it inside its `IRoomGame`).

**Trade-offs.** A client must treat `state` as "the latest", never as a stream of changes it can
add up. The dots sample sends full positions every changed tick for that reason.

## 7. Rooms as actors on channels, not locks, not Orleans

**The choice.** Each room is an actor: a bounded `Channel<RoomWork>` inbox and one loop that takes
one item at a time (a join, an input, a chat line, a tick). Only that loop touches the room's
members and game state. Everything else talks to a room by posting work into its inbox, which never
waits.

```csharp
// templates/ek-session/src/MyProject.Server/Rooms/Room.cs (trimmed)
private async Task RunAsync()
{
    await foreach (var work in _inbox.Reader.ReadAllAsync())
    {
        try
        {
            Handle(work);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A bug in one message must not kill the room for everyone in it.
            LogWorkFailed(_logger, exception, Name, work.GetType().Name);
        }
    }
}
```

**Why.** The alternative is locks: every receive loop that wants to move a player takes the room's
lock. With 16 players sending 30 messages a second plus a tick, the lock is contended all the time,
and a bug that holds it too long stalls every client in the room. An actor turns that into a queue:
receive loops drop work in and go back to reading, and the room works through it in order. The game
code (`IRoomGame`) has plain fields and no locks at all, which is what makes it easy to write and to
test (a unit test just calls `Input` and `Tick`). Rooms also run independently: a slow room never
slows another.

There is one lock left, and it is tiny: closing an idle room and posting a join to it are done under
a per-room lock, so a join cannot slip into a room that is closing.

**Alternatives.** Locks (above). Microsoft Orleans: virtual actors with placement across a cluster,
persistence and reminders. It is MIT and excellent, and for one process it is a large framework to
learn for what a `Channel` and a loop already do; if a project outgrows one server, Orleans grains
are a natural next step for rooms. Akka.NET: similar, also more than we need. A single global game
loop for all rooms (simple, but one slow room delays every other).

**Trade-offs.** Work is asynchronous: the dispatcher cannot ask a room "is this player in you?" and
get an answer back. Checks that need room state (capacity, membership) happen inside the room, which
then replies to the session itself.

## 8. A fixed tick on TimeProvider, and skipping ticks instead of queueing them

**The choice.** A `PeriodicTimer` built on the injected `TimeProvider` posts a tick into the room's
inbox `Rooms:TickRate` (20) times a second. If the inbox is full, the tick is skipped and counted;
it is never queued behind others.

```csharp
// templates/ek-session/src/MyProject.Server/Rooms/Room.cs (trimmed)
using var timer = new PeriodicTimer(_period, _time);
while (await timer.WaitForNextTickAsync(cancellationToken))
{
    if (!_inbox.Writer.TryWrite(RoomWork.RunTick.Instance))
    {
        _metrics.TickSkipped();
    }
}
```

**Why.** A fixed tick is how almost every authoritative game server works: the server collects
inputs, advances the world by the elapsed time, and sends the result, on a steady rhythm. It also
batches: a hundred whiteboard strokes in one tick become one state message. The game is given the
elapsed time and caps it (`DotsGame` uses at most a quarter second), so a hiccup does not teleport
anyone. `TimeProvider` (the analyzer EK0001 from R09 insists) means tests can control the clock.

Skipping a late tick instead of queueing it is the important part. If a tick takes longer than its
period, queueing would let the backlog grow without end, and the room would fall further and further
behind real time. Skipping keeps it current, and `server.room.tick.skipped` and
`server.room.tick.overruns` say clearly that the game is too slow for its tick rate.

**Alternatives.** Event-driven only (send state when an input arrives): fine for turn-based games,
and `Tick` returning null when nothing changed gives that behaviour on top of the tick. A dedicated
thread per room with `Thread.Sleep`: wastes a thread per room and drifts. A variable tick rate per
room: easy to add later, one setting for now.

**Trade-offs.** 20 Hz is a compromise: plenty for collaboration and casual games, low for fast
shooters (which use 30 to 128 and client-side prediction). It is one setting.

## 9. Never wait for a slow client: one bounded queue and one writer per connection

**The choice.** Each connection has a bounded queue (`Server:SendQueueLength`, 256) and one loop that
writes from it to the socket. Everything else calls `TrySend`, which never waits. A client whose
queue fills up is closed with 4002 ("too slow") and can resume.

**Why.** A WebSocket allows only one send at a time, and a send waits until the operating system
has room in the socket buffer, which depends on the client's network. If a room sent to each member
directly, one member on a bad connection would stall the room's loop, and with it every other member.
The queue moves that wait off the room: the room drops the bytes in and moves on, and only the
connection's own loop waits for its own client. Bounding the queue stops a client that never reads
from eating the server's memory. This is the back-pressure idea from R07, applied per connection.

State is encoded once per tick and the same bytes go into every member's queue, so 16 members cost
one serialization, not 16.

**Alternatives.** Awaiting each send in the room (the stall above). An unbounded queue (memory
grows without limit for a stuck client). Dropping old messages when full (fine for state, wrong for
reliable messages; the client would not know).

**Trade-offs.** A client on a very poor connection gets disconnected rather than served slowly. With
resume, that usually means a reconnect a few seconds later rather than a lost game.

## 10. Limits on everything a client can grow

**The choice.** Every number a client can push up has a limit, and every limit is a setting checked
at start:

| Limit | Default | Enforced by |
| --- | --- | --- |
| Message size | 4096 bytes | The receive buffer; bigger closes with 1009 |
| Messages per second | 30, bursts of 60 | A token bucket per session |
| Connections per IP | 20 | `ConnectionLimiter`, before the WebSocket is accepted |
| Sessions | 10,000 | `SessionRegistry` |
| Rooms per session, members per room, rooms | 4, 16, 1000 | The dispatcher and `RoomRegistry` |
| Handshake time | 10 s | A timeout on the first receive |

**Why.** A server that holds connections open is easier to exhaust than one that answers and
forgets. Each limit closes one way to do it: huge messages, floods, opening thousands of sockets,
creating rooms until memory runs out, connecting and saying nothing. The token bucket lets a burst
through (a player mashing a button) but cuts a steady flood to the average rate, and the client is
told at most once a second that messages were dropped, so the notice itself cannot become a flood.

```csharp
// templates/ek-session/src/MyProject.Server/Sessions/TokenBucket.cs (trimmed)
_tokens = Math.Min(burst, _tokens + (time.GetElapsedTime(_last, now).TotalSeconds * perSecond));
if (_tokens < 1)
{
    return false;
}

_tokens--;
return true;
```

**Alternatives.** ASP.NET Core's rate limiting middleware: it limits HTTP requests, and a WebSocket
is one long request, so it can only limit connection attempts, not messages. A fixed window counter
per second: simpler, but allows twice the rate across a window boundary.

**Trade-offs.** Players behind one NAT (a school, an office, a mobile carrier) share an IP, so the
per-IP limit may need raising. The deployment doc says so.

## 11. Origins: cross-site WebSocket hijacking

**The choice.** A request with an `Origin` header (a browser) must name a site in
`Server:AllowedOrigins`; with an empty list, Development allows any browser and Production none.
A request without `Origin` (an engine, an app, a server) always passes.

**Why.** Browsers do not apply CORS to WebSockets. Any web page can open a WebSocket to any server,
and the browser sends that server's cookies along. If the server trusted cookies, a malicious page
could act as the visitor: cross-site WebSocket hijacking. Checking `Origin` is the defence, and it
only matters for browsers, because only browsers carry someone else's credentials. Clients that send
no `Origin` are not acting for a visitor, so they pass. We covered this attack in R07 for `ek-api`'s
endpoint; here it is a setting the deployment checklist names first.

**Trade-offs.** A browser game must list its site. Forgetting gives a clear 403, not a silent hole.

## 12. Draining: saying goodbye before the process stops

**The choice.** A hosted service implements `IHostedLifecycleService.StoppingAsync`, which runs
before any other service stops. It marks the server as draining (new connections get 503,
`/health/ready` fails), sends every client `server-closing` with `retryAfterSeconds`, closes them
with 1012, then lets every room finish its inbox.

**Why.** Deploys restart servers. Without draining, every client sees a dropped connection, retries
at once, and a load balancer may send them back to the server that is stopping. With it, clients
learn the restart is planned and when to come back, the load balancer stops routing to the server
first, and nothing in a room's inbox is lost. `StoppingAsync` (new in .NET 8) is the right hook
because connections are still open then; in `StopAsync` the web server may already be closing them.

**Alternatives.** `IHostApplicationLifetime.ApplicationStopping` (fine, but harder to await and
order). Doing nothing and relying on resume (clients would reconnect to a server that is going away).

**Trade-offs.** Sessions are in memory, so after a restart clients get new sessions and rejoin. The
container's stop grace period (35 s in compose) must exceed `Server:ShutdownTimeoutSeconds` (30), or
the process is killed mid-goodbye.

## 13. Metrics, not a log line per message

**The choice.** The server has its own `Meter` ("MyProject.Server") with counters and histograms:
connections, resumes, messages by type, drops by reason, bytes, tick duration, overruns and skips.
Logs are for events (a session started, a room failed), never for each message.

**Why.** At 500 clients the server handles tens of thousands of messages a second. A log line for
each would cost more than the work itself and bury anything useful. A counter costs a few
nanoseconds and answers the questions that matter: is the tick keeping up, are messages being
dropped and why, how many people are connected. WebSocket requests are also left out of tracing:
a span that lasts as long as a connection says nothing.

## 14. Testing a WebSocket server

**The choice.** Three layers. Unit tests drive the game, the codec, the token bucket and the replay
buffer directly, with `FakeTimeProvider` where time matters. Integration tests start the real server
in memory with `WebApplicationFactory` and connect with `TestServer.CreateWebSocketClient()`. A k6
script (`k6/websockets`) loads the real container in CI, and the acceptance script plays a session,
including a resume, against it.

```csharp
// templates/ek-session/tests/MyProject.Server.IntegrationTests/SessionTests.cs (trimmed)
ana.Socket.Abort();
await bo.SendAsync(new { type = "chat", room, text = "while you were away" });

await using var again = await factory.ConnectAsync(hello: false);
await again.SendAsync(new { type = "hello", versions = TestClient.Versions, resume = new { token, lastSeq } });
Assert.True((await again.ReceiveAsync("welcome")).GetProperty("resumed").GetBoolean());
Assert.Equal("while you were away", (await again.ReceiveAsync("chat")).GetProperty("text").GetString());
```

**Why.** The in-memory WebSocket client needs no ports and runs in a second, so every rule (refused
handshake, oversized message, flood, origin, room limits, resume, draining) has a test. The test
client's `ReceiveAsync(type)` skips other messages, because state ticks arrive all the time and a
test that expects "the next message" would be flaky. The load test checks what unit tests cannot:
that under 20 (CI) or 500 (measured) concurrent sessions no reliable message goes missing and chat
round trips stay fast. Its thresholds fail the build.

The load test also found a real bug while this release was being written: k6 closes without a status
code by default, so finished sessions waited 30 seconds for a resume and rooms filled up
(`room-full`). That is why a normal close (1000) now ends a session at once (section 5).

**Trade-offs.** `WebApplicationFactory` tests share one server, so every test uses unique room names.
A test that stops the server makes a server of its own.

## 15. Teaching ek several templates

**The choice.** `catalog/templates.json` lists the templates, the first being the default. Each
entry points at that template's catalog files (`modules.json` and `presets.json` for `ek-api`, as
before; `session/modules.json` and `session/presets.json` for `ek-session`) and its spec schema.
`ek new`, `list`, `schema` and `matrix` take `--template` (`-t`), by short name, alias (`session`) or
identity. `ek update` and `ek new --spec` read the template from the project or spec.

**Why.** Each template has its own options and rules, so the catalog had to become per template.
Keeping `catalog/modules.json` where it was means everything that already reads it (the website's
configurator, its parity test) keeps working untouched until R14b teaches the website the second
template. The spec format did not need a new version: specs and `template-origin.json` have
carried a `template` field since R05, so the plan's "spec v2" turned out to be unnecessary, and old
specs stay valid. A spec without a template still means `ek-api`.

Choosing the template happens before the command line is parsed, because the options it accepts
depend on the template: `--auth` is an option for `ek-api` and an unknown option for `ek-session`.

**A matrix for a one-option template.** `ek matrix` covers every pair of option values (R05's
pairwise idea). `ek-session` has one option so far, so it has no pairs, and the pairwise matrix would
be just the presets. The matrix now adds a row for any value no row has yet, so every `--agents`
value is acceptance-tested. For `ek-api` this adds nothing: its pairwise rows already cover every
value, and its matrix came out identical to 1.1.0's when we compared them.

**Alternatives.** One big catalog with a `templates` field on each option (every rule would need to
say which template it is about). A separate tool per template (two things to install).

**Trade-offs.** Two acceptance scripts share some steps (style violation, analyzer rule, gitleaks).
They are copied for now; if a third template comes, the shared steps should move into a sourced file.

## 16. Gotchas worth remembering

- **k6's `ws.close()` sends no status code.** The server sees 1005, not 1000, and keeps the session for
  a resume. Close with `ws.close(1000)` when you mean goodbye.
- **A WebSocket allows one send at a time.** Two concurrent `SendAsync` calls throw. One writer loop
  per connection makes that impossible by construction.
- **`AllowOutOfOrderMetadataProperties` is opt-in.** Without it, `{"room":"lobby","type":"join"}`
  fails because the discriminator is not first.
- **Imports in renamed projects.** `using MyProject.Server.Rooms.Dots;` sorts after `Microsoft.*`,
  but `using Acme.Live.Server.Rooms.Dots;` sorts before it, so `dotnet format` fails only in a generated
  project. Project namespaces go in `GlobalUsings.cs`, as in `ek-api`.
- **`TestServer`'s WebSocket client sends no `Origin`.** So it counts as a non-browser client and
  always passes the origin check. The origin tests set the header with `ConfigureRequest`.
- **Docker builds behind a TLS-intercepting proxy fail at restore.** Not this template's problem, but
  it means the image is built and run in CI, not in every sandbox.

## Try it

```bash
ek new Acme.Arena --template session -y
cd Acme.Arena
dotnet run --project src/Acme.Arena.Server      # open http://localhost:5090 in two windows
dotnet test
```

- Join the same room in two windows and move with the arrow keys; chat between them.
- Kill the network for a few seconds (browser dev tools, Network, Offline) and turn it back on: the
  page resumes, and messages sent meanwhile arrive.
- Read `src/Acme.Arena.Server/Rooms/Dots/DotsGame.cs`, then follow `.ai/workflows/add-room-game.md`
  to make a room where the dots collect coins.
- Set `Rooms:TickRate` to 2 and watch movement turn choppy; set it to 60 and watch
  `server.room.tick.duration` in your telemetry.
- Run the load test (`docs/load-testing.md`) with `-e VUS=200`, then stop the container during the
  run and watch clients get `server-closing`.

## Further reading

- [RFC 6455, The WebSocket Protocol](https://www.rfc-editor.org/rfc/rfc6455), especially close codes (section 7.4).
- [WebSockets support in ASP.NET Core](https://learn.microsoft.com/aspnet/core/fundamentals/websockets).
- [System.Threading.Channels](https://learn.microsoft.com/dotnet/core/extensions/channels).
- [Polymorphic serialization in System.Text.Json](https://learn.microsoft.com/dotnet/standard/serialization/system-text-json/polymorphism).
- Gabriel Gambetta, [Fast-Paced Multiplayer](https://www.gabrielgambetta.com/client-server-game-architecture.html): authoritative servers, ticks and client-side prediction.
- Glenn Fiedler, [Fix Your Timestep!](https://gafferongames.com/post/fix_your_timestep/).
- [OWASP: Cross-Site WebSocket Hijacking](https://owasp.org/www-project-web-security-testing-guide/latest/4-Web_Application_Security_Testing/11-Client-side_Testing/10-Testing_WebSockets).
- [k6 WebSockets](https://grafana.com/docs/k6/latest/javascript-api/k6-websockets/).
