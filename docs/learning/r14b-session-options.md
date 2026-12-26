# R14b (1.3.0), session server options: encodings, sign-in, a database, shared presence and UDP

R14a gave `ek-session` its core: WebSocket sessions that survive drops, rooms that run on a tick,
and limits on everything a client can grow. Every project got the same server. Real products ask
for more, and not all of them for the same things. A fast action game wants UDP and small binary
packets. A shared whiteboard or a virtual office wants signed-in users, chat that is still there
tomorrow, and several servers that know who is online. A quiz night needs none of that.

This release adds those as options, and the `game` and `collab` presets that put them together:

| Option | Values | In one line |
| --- | --- | --- |
| `--codec` | `json`, `messagepack` | Binary frames for clients that ask for them |
| `--auth` | `none`, `token` | A JWT in every `hello` |
| `--db` | `none`, `postgres` | Chat history and round results, written in the background |
| `--presence` | `none`, `redis` | Who is online, across every server |
| `--transport` | `websocket`, `udp` | A LiteNetLib listener beside WebSocket |
| `--aspire` | `false`, `true` | One command starts the server and its services |

The idea that runs through it: **an option adds a path, it never takes one away.** JSON still works
when MessagePack is on. WebSocket still works when UDP is on. A room still runs when the database is
slow. The browser test page works in every combination. So one client can talk to every server
built from the template, and turning an option on is never a breaking change for the clients you
already have.

## Contents

1. [The defaults stay the 1.2.0 server](#1-the-defaults-stay-the-120-server)
2. [Choosing the encoding per connection, with a subprotocol](#2-choosing-the-encoding-per-connection-with-a-subprotocol)
3. [MessagePack with the JSON shapes, not a second schema](#3-messagepack-with-the-json-shapes-not-a-second-schema)
4. [Encode once per codec, not once per member](#4-encode-once-per-codec-not-once-per-member)
5. [The access token goes in hello, not in the URL](#5-the-access-token-goes-in-hello-not-in-the-url)
6. [Checking JWTs ourselves, against an authority or a shared key](#6-checking-jwts-ourselves-against-an-authority-or-a-shared-key)
7. [Development tokens with a key that never touches a file](#7-development-tokens-with-a-key-that-never-touches-a-file)
8. [A database the room never waits for](#8-a-database-the-room-never-waits-for)
9. [Results through a default interface method](#9-results-through-a-default-interface-method)
10. [Presence as heartbeats that expire](#10-presence-as-heartbeats-that-expire)
11. [UDP with LiteNetLib, and what it does not protect](#11-udp-with-litenetlib-and-what-it-does-not-protect)
12. [One connection interface for two transports](#12-one-connection-interface-for-two-transports)
13. [Presets: game and collab](#13-presets-game-and-collab)
14. [Testing with real services](#14-testing-with-real-services)
15. [Gotchas worth remembering](#15-gotchas-worth-remembering)

---

## 1. The defaults stay the 1.2.0 server

**The choice.** Every new option defaults to "off": `json`, `none`, `websocket`, `false`. Generating
with no options gives the same server as 1.2.0, plus a `/presence` endpoint and two small fixes.

**Why.** People who generated a 1.2.0 project and run `ek update` get the new options at their
defaults (that is how `ek update` treats options it has not seen). If a default changed behaviour,
an update would change their server without anyone asking. Off by default also keeps the smallest
project small: no database, no Redis, no extra port to open.

**Alternatives.** Make the "best" choice the default (MessagePack, say, or tokens). That would break
every client written against 1.2.0, and force everyone to set up an identity provider before they
can try the template.

**Trade-offs.** The `minimal` project is not what most production games or collaboration apps
should run. The `game` and `collab` presets are the answer: they name a sensible set for a kind of
product, without making it everyone's default.

## 2. Choosing the encoding per connection, with a subprotocol

**The choice.** A client asks for `ek-msgpack` in the WebSocket handshake
(`Sec-WebSocket-Protocol`) to get MessagePack; no subprotocol, or `ek-json`, means JSON. The choice
is fixed for that connection. An unknown subprotocol gets a 400 before the upgrade.

```csharp
// Transport/SessionEndpoint.cs
if (codecs.Negotiate(context.WebSockets.WebSocketRequestedProtocols) is not { } codec)
{
    context.Response.StatusCode = StatusCodes.Status400BadRequest;
    ...
}
using var socket = await context.WebSockets.AcceptWebSocketAsync(new WebSocketAcceptContext
{
    SubProtocol = context.WebSockets.WebSocketRequestedProtocols.Count == 0 ? null : codec.Subprotocol,
    ...
});
```

**Why.** Subprotocols are what the WebSocket standard (RFC 6455) has for exactly this: agreeing on
what the frames mean before the first one is sent. Every client library supports them, browsers
included. Deciding per connection, not per server, is what lets a browser on JSON and a Unity client
on MessagePack sit in the same room.

**Alternatives.** A field in `hello` (`"encoding": "msgpack"`): but `hello` itself must then be in
some agreed encoding first. A query string (`/ws?format=msgpack`): works, but it is not the standard
place, and proxies log URLs. Sniffing the first frame (text or binary): clever and fragile.

**Trade-offs.** A resumed session can come back on the other encoding (a player switches from the
browser to the desktop app). Its replay buffer holds bytes in the old encoding, so they cannot be
replayed: the server treats it like a gap and sends each room again from fresh state. Correct, and
rare enough not to optimise.

## 3. MessagePack with the JSON shapes, not a second schema

**The choice.** `MessagePackMessageCodec` writes each message as JSON with the same source-generated
serializers, then converts the bytes to MessagePack (`MessagePackSerializer.ConvertFromJson`), and
the other way round when reading.

```csharp
public ReadOnlyMemory<byte> Encode(ServerMessage message) =>
    MessagePackSerializer.ConvertFromJson(json.Encode(message).Span);

public ClientMessage Decode(ReadOnlySpan<byte> bytes) =>
    json.Decode(Encoding.UTF8.GetBytes(MessagePackSerializer.ConvertToJson(bytes)));
```

**Why.** The protocol has one definition: the C# records with their `type` discriminator, and the
strict JSON rules from R14a (unknown fields refused, required fields required). A client sending a
MessagePack map with an extra field is refused exactly like a JSON client would be. There is one
place to add a message, and `docs/protocol.md` stays true for both encodings. MessagePack maps keyed
by the same names are about a third smaller than the JSON and much cheaper for an engine to parse.

**Alternatives.** Typed MessagePack contracts (`[MessagePackObject]` with integer keys): smaller
still and faster, but a second schema to keep in step with the JSON one, by hand. Protocol Buffers
or FlatBuffers: excellent for fixed schemas, but they need generated code in every client and a
`.proto` file per change; the rooms' `state` and `input` are free-form JSON owned by each game.
CBOR: similar to MessagePack, with fewer libraries in game engines.

**Trade-offs.** Transcoding costs CPU: each message is built twice. For events (chat, joins) it does
not matter. For room state it is paid once per tick per codec (next section), not per member. If a
game's state becomes large and hot, the place to optimise is that game's own encoding of `state`,
not the protocol.

MessagePack-CSharp is MIT licensed, like everything else this release adds.

## 4. Encode once per codec, not once per member

**The choice.** A room's tick encodes the state message the first time a member with a given codec
needs it, and reuses those bytes for every other member with the same codec.

```csharp
var encoded = new Dictionary<IMessageCodec, ReadOnlyMemory<byte>>(capacity: 2);
foreach (var (session, _) in _members.Values)
{
    var codec = session.Codec;
    if (!encoded.TryGetValue(codec, out var bytes))
    {
        encoded[codec] = bytes = codec.Encode(message);
    }

    session.SendDroppable(bytes);
}
```

**Why.** In R14a, the state was encoded once for everyone, because everyone spoke JSON. With two
codecs, "once per member" would turn a 16-player room into 16 encodes per tick, 320 a second at
20 ticks. At most two encodes keep the hot path as cheap as it was.

**Trade-offs.** A small dictionary per tick. A pooled one would save that allocation; the profiler
did not ask for it yet.

## 5. The access token goes in hello, not in the URL

**The choice.** With `--auth token`, the client puts its JWT in `hello.accessToken`. The upgrade
request itself carries no credentials.

**Why.** Browsers cannot set headers on a WebSocket, so the usual `Authorization: Bearer` header is
not available to the test page or any web client. The common workaround, `?access_token=...` in the
URL, puts the token where proxies, load balancers and server logs write it down. Cookies would work
for a browser, but they are sent automatically, which is the root of cross-site WebSocket hijacking
(R14a, section 11), and game engines do not have a cookie jar. A field in the first message works for
every client, travels inside TLS, and is never logged: the server logs that a token was refused,
never the token.

**Alternatives.** ASP.NET Core's `JwtBearer` handler on the upgrade request (header or query string,
with the trade-offs above). A short-lived "ticket" fetched over HTTPS and passed in the URL (one more
endpoint and round trip; still in the URL, but useless after a few seconds). Opaque tokens checked
by calling the provider's introspection endpoint on every connect: no key handling, but every
connection waits on another service.

**Trade-offs.** The token is checked at `hello`, not on every message. A session keeps running after
its token expires, until the client reconnects. That is the usual choice for long-lived connections
(the alternative is closing everyone's connection mid-game when the token ticks over), but it means
revoking a user takes effect on their next connect. Every `hello` is checked, a resume too, and a
session can only be resumed by the same user (`sub`), so a stolen resume token alone is no longer
enough.

## 6. Checking JWTs ourselves, against an authority or a shared key

**The choice.** `TokenValidator` uses `JsonWebTokenHandler` from Microsoft.IdentityModel directly.
With `Auth:Authority`, it reads the provider's OpenID Connect discovery document and signing keys
through a `ConfigurationManager`, which refreshes them as the provider rotates them. With
`Auth:SigningKey` and `Auth:Issuer`, it accepts HS256 tokens signed with that shared key. Signature,
issuer, audience and expiry are all required; the settings fail validation at start if neither or
both modes are set.

```csharp
_parameters.ConfigurationManager = new ConfigurationManager<OpenIdConnectConfiguration>(
    $"{authority}/.well-known/openid-configuration",
    new OpenIdConnectConfigurationRetriever(),
    new HttpDocumentRetriever { RequireHttps = true });
```

**Why.** The ASP.NET Core authentication middleware is built around HTTP requests and
`HttpContext.User`. Our check happens in the middle of a WebSocket conversation, after the upgrade.
Calling the same library the middleware uses, with the same parameters, gives the same checks
without pretending a WebSocket message is an HTTP request. The authority mode works with any
standard provider (Keycloak, Auth0, Entra ID, an `ek-api` with `--auth oidc`); the shared-key mode
is for a service you run yourself, such as a game backend that hands out match tokens.

**Alternatives.** Writing the JWT checks by hand: a well-known way to get `alg: none` or key
confusion wrong. Only supporting an authority: simplest to explain, but forces an identity provider
on small projects.

**Trade-offs.** A shared HS256 key must be kept secret by both the issuer and this server. The
authority mode is better whenever there is a real provider: the server only ever holds public keys.
`ValidAlgorithms` is pinned to HS256 in shared-key mode so a token cannot pick another algorithm.

## 7. Development tokens with a key that never touches a file

**The choice.** In Development, when no authority and no key are set, the server makes up a random
key at start, and `POST /dev/token?name=Ana` signs tokens with it. The endpoint is only mapped in
Development. The test page calls it before every connect.

**Why.** The test page should work right after `ek new`, with no identity provider. A fixed
development key committed to `appsettings.Development.json` would work too, until someone copies
that file to production; it also makes the secret scanner (gitleaks, which every project runs) flag
the repository. A key that lives only in memory for one run cannot leak through a file.

**Trade-offs.** Tokens from one run stop working after a restart. In Development that is a feature.

## 8. A database the room never waits for

**The choice.** With `--db postgres`, rooms hand chat lines and results to `RoomArchive`, a
background service with a bounded queue. It writes them in batches of up to 500 with EF Core. If the
queue is full (the database is down or far behind), new records are dropped and counted in the
`dropped{reason="database"}` metric. The last `Database:ChatHistoryLength` lines of each room are
loaded once when the room starts and then kept in the room's memory, so a member who joins gets a
`history` message without a query.

**Why.** R14a's rule: nobody waits for a stranger. A room's loop runs everyone's tick; if it awaited
an `INSERT`, one slow disk would freeze every room on the server. Writing behind keeps the tick's
timing independent of the database. Batching turns 50 chat lines a second into one round trip.
Dropping on overflow keeps memory bounded when the database is gone for an hour; the metric makes
it visible.

**Alternatives.** Writing inside the room loop: simplest, and wrong for the reason above. An outbox
table and a relay (as `ek-api` does for webhooks): exactly-once delivery, but chat history does not
need it and it doubles the writes. Event sourcing every room: powerful for replays, a lot of
machinery for a chat log.

**Trade-offs.** Writes are at most once: a crash loses what was still queued (a fraction of a second
in normal operation), and a failed batch is not retried. Shutdown waits for the queue to empty, so a
normal restart loses nothing. Chat is personal data, so it is deleted after
`Database:ChatRetentionDays` (30) by an hourly job; set it to what you tell your users.

## 9. Results through a default interface method

**The choice.** `IRoomGame` gains `JsonElement? TakeResult() => null;`. The room calls it after
every tick; a game returns a result (scores, a winner) when a round has just ended, and the archive
stores it in `round_results` as `jsonb`.

**Why.** A default interface method lets existing games compile unchanged (the dots sample has no
rounds and does not implement it). Polling after the tick keeps the game free of any reference to
the database: it stays a plain object that the unit tests drive by hand. `jsonb` because every game
has its own idea of a result.

**Alternatives.** An event or callback the game raises: the game would then need to know about
threading. A typed result table per game: better queries, but a migration for every new game.

## 10. Presence as heartbeats that expire

**The choice.** Every project has `GET /presence`: people online and members per room. By default
it counts this server. With `--presence redis`, each server writes its own counts to a Redis hash
every `Presence:HeartbeatSeconds` (5), with an expiry of three heartbeats, and lists itself in a
sorted set scored by time. A reader adds up the servers seen recently.

```csharp
var batch = redis.GetDatabase().CreateTransaction();
_ = batch.KeyDeleteAsync(Key(_instance));
_ = batch.HashSetAsync(Key(_instance), fields);
_ = batch.KeyExpireAsync(Key(_instance), Expiry);
_ = batch.SortedSetAddAsync(Servers, _instance, now);
await batch.ExecuteAsync();
```

**Why.** Each server only writes its own key, so there is nothing to coordinate and no counter that
drifts when a server crashes without saying goodbye: its key simply expires. A clean stop deletes
it at once. Presence is a lobby feature, not a correctness feature, so a Redis outage only logs a
warning; the server keeps running its rooms.

**Alternatives.** Increment and decrement shared counters on every join and leave: exact while
everything works, wrong forever after one crash. Pub/sub of every join and leave to every server:
more traffic, and a server that starts late has missed the history. A cluster framework (Orleans,
Akka): the right tool when rooms must move between servers, far more than a lobby count needs.

**Trade-offs.** Counts are up to one heartbeat old. Rooms still live on one server each; presence
tells you where people are, it does not route them there (that is sticky routing, still your load
balancer's job, as `docs/deployment.md` says).

compose runs **Valkey**, the BSD-licensed fork of Redis that the Linux Foundation hosts, because
Redis itself moved to licences this project's "no commercial licence by default" rule does not
accept. StackExchange.Redis talks to both.

## 11. UDP with LiteNetLib, and what it does not protect

**The choice.** With `--transport udp`, a LiteNetLib listener runs beside the WebSocket endpoint on
`Udp:Port` (5091). After connecting with the connection key (and optionally a codec name), a client
speaks the same protocol: reliable ordered messages for events, unreliable packets for room state.
Packets are not encrypted, and the docs say so plainly.

**Why.** TCP (and so WebSocket) delivers in order: one lost packet holds back everything after it
until it is resent. For room state that will be replaced 50 ms later anyway, that wait is pure lag.
UDP lets the newest state overtake a lost one. LiteNetLib (MIT) is a mature .NET library that runs
in Unity and Godot's .NET build, with reliable and unreliable channels, fragmentation and connection
timeouts built in.

**Alternatives.** Raw `UdpClient`: we would be writing LiteNetLib. ENet: a C library with C# bindings
of varying quality. KCP: reliable-only. QUIC and WebTransport: encrypted and the future for browsers,
but server support in .NET and client support in engines are not there yet. DTLS on top of
LiteNetLib: possible, but no maintained, licence-friendly .NET implementation fits.

**Trade-offs.** No encryption means anyone on the network path can read the packets and, while a
session lives, could send packets as that client. Game state on the public internet usually
tolerates that; secrets do not. With `--auth token`, the access token in a UDP `hello` travels in
the clear, so `docs/clients.md` says to give UDP clients short-lived tokens meant only for this
server. The Cloudflare Tunnel in compose carries HTTP and WebSocket only, so a UDP server needs a
real open port. And WebSocket stays on: browsers cannot use raw UDP at all.

## 12. One connection interface for two transports

**The choice.** `IClientConnection` grew the receive side (`ReceiveAsync`, `ClientSaidGoodbye`,
`CompleteAsync`) and its codec. `SessionHost` runs a session over any implementation;
`WebSocketConnection` and `UdpConnection` are the two.

**Why.** The handshake, resume, rate limit and dispatch are the same whatever carries the bytes.
R14a already had sessions and rooms talking only to `IClientConnection` for sending; this finishes
the job for receiving. The UDP code is two files and knows nothing about rooms.

**Trade-offs.** The interface describes the common ground, so transport-specific behaviour hides in
the implementations: a WebSocket connection has a send queue and a writer task, a UDP connection
hands packets to LiteNetLib's own queues. LiteNetLib events arrive on its own thread
(`UnsyncedEvents`), so each handler only copies the packet into the connection's bounded inbox and
returns; the session reads from there on the thread pool.

## 13. Presets: game and collab

**The choice.** `game`: UDP, MessagePack, tokens. `collab`: tokens, PostgreSQL, Redis presence,
Aspire.

**Why.** They describe two shapes of product. A game has fast state and short matches; chat history
rarely matters, latency always does. Collaboration (boards, virtual offices, live quizzes) has
signed-in people, slower state, and chat and presence that must survive a restart or a second
server. Between them the two presets turn every option on, so the snapshot tests pin every new file.

## 14. Testing with real services

- **Testcontainers** start PostgreSQL 18 and Valkey 9 for the integration tests, the same images
  compose runs. The server applies its migrations as it starts, as in production.
- **A second server in a test.** `factory.WithWebHostBuilder(_ => { })` starts another server on the
  same Redis; the presence test joins a room there and reads `/presence` from the first one.
- **UDP on port 0.** Every test server asks for a free UDP port and the tests read
  `UdpTransport.LocalPort`, so parallel servers never clash.
- **The acceptance script signs its own tokens.** In compose, a 10-line Node script makes HS256 JWTs
  with the same key the server was given, so the real session check, the k6 load test and the drain
  check all run with `--auth token` too.

## 15. Gotchas worth remembering

- **An empty environment variable is still a value.** compose's `${ALLOWED_ORIGIN:-}` set
  `Server__AllowedOrigins__0` to an empty string, which the binder turned into an origin `""`, which
  failed validation and stopped the server. `AllowedOrigins` now drops blank entries.
- **LiteNetLib fires "connected" inside `Accept()`.** With `UnsyncedEvents`, the connected event runs
  on the same thread before `Accept` returns, so anything the handler needs must be stored before
  calling `Accept`.
- **Anything sent before LiteNetLib says connected is lost.** Clients must wait for the event before
  sending `hello`. The test passed alone and failed in the full suite until the test client waited.
- **The browser cannot set a WebSocket header.** That one fact decides where the token goes.
- **Unknown fields are refused in every encoding**, because MessagePack goes through the same strict
  JSON reader. A client that adds a debug field gets `bad-message`, in MessagePack too.

## Try it

```bash
ek new Arena --template session --preset game
cd Arena && dotnet run --project src/Arena.Server
# open http://localhost:5090 in two windows; the page gets tokens from /dev/token

ek new Boards --template session --preset collab
cd Boards && dotnet run --project src/Boards.AppHost   # PostgreSQL, Valkey and the dashboard
curl http://localhost:5090/presence
```

## Further reading

- RFC 6455, section 1.9 and 11.3.4: [WebSocket subprotocols](https://www.rfc-editor.org/rfc/rfc6455#section-1.9)
- [MessagePack specification](https://github.com/msgpack/msgpack/blob/master/spec.md) and
  [MessagePack-CSharp](https://github.com/MessagePack-CSharp/MessagePack-CSharp)
- [RFC 8725, JSON Web Token Best Current Practices](https://www.rfc-editor.org/rfc/rfc8725)
- [OpenID Connect Discovery](https://openid.net/specs/openid-connect-discovery-1_0.html)
- [LiteNetLib](https://github.com/RevenantX/LiteNetLib)
- Glenn Fiedler, [UDP vs. TCP](https://gafferongames.com/post/udp_vs_tcp/)
- [Valkey](https://valkey.io/) and [StackExchange.Redis](https://stackexchange.github.io/StackExchange.Redis/)
- [Testcontainers for .NET](https://dotnet.testcontainers.org/)
