# Protocol

Clients talk to the server over one WebSocket at `/ws`. Every message is a JSON object in a text
frame, with a `type` field that says what it is. This page is the contract for client authors: a
browser, a game engine (Godot, Unity, Unreal), a mobile app or another server.
<!--#if (UseMessagePack) -->
The same messages can also travel as MessagePack; see [Encodings](#encodings).
<!--#endif -->
<!--#if (UseUdp) -->
Native clients can also use UDP; see [docs/clients.md](clients.md#udp-with-litenetlib).
<!--#endif -->

## Connecting

1. Open `ws://host/ws` (or `wss://` behind TLS). A browser's `Origin` must be allowed; see
   [Origins](#origins). Clients that send no `Origin` (engines, apps, servers) always pass.
2. Send `hello` within `Server:HandshakeTimeoutSeconds` (10). Anything else first closes the
   connection with 1008.
3. The server answers `welcome` with your session id and a resume token. Keep the token; it is how
   you come back after a drop.

<!--#if (UseTokenAuth) -->
`hello` must carry `accessToken`: a JWT from your identity provider, for this server's audience
(`Auth:Audience`). The display name and the user come from the token (`name` or
`preferred_username`, and `sub`); a `name` in `hello` counts only when the token has none. Without a
valid token the server answers `unauthorized` and closes with 4004. Every `hello` is checked, a
resume too, and only the same user (`sub`) can resume a session. In Development,
`POST /dev/token?name=Ana` returns a test token.

```json
{"type":"hello","versions":[1],"accessToken":"<a JWT>"}
<!--#else -->
```json
{"type":"hello","versions":[1],"name":"Ana"}
<!--#endif -->
{"type":"welcome","version":1,"sessionId":"s_ckU0LX1F","token":"your-resume-token","resumed":false,"resumeSeconds":30,"rooms":[]}
```

`versions` lists every protocol version the client speaks; the server picks the highest one it also
speaks and says which in `welcome.version`. A client that speaks none of the server's versions gets
an `unsupported-version` error. This is how the protocol changes without breaking old clients.

## Messages from clients

| type | fields | what it does |
| --- | --- | --- |
<!--#if (UseTokenAuth) -->
| `hello` | `versions`, `accessToken`, `name`?, `resume`? | Starts or resumes a session. First message only. |
<!--#else -->
| `hello` | `versions`, `name`?, `resume`? | Starts or resumes a session. First message only. |
<!--#endif -->
| `join` | `room`, `ticket`? | Joins a room (1 to 32 of `a-z`, `0-9`, `-`, not starting or ending with `-`). `ticket` is a join ticket the server issued, which gives a role in that room ([rooms.md](rooms.md#roles-from-a-join-ticket)). |
| `leave` | `room` | Leaves a room. |
| `input` | `room`, `data` | Input for the room's game; `data` is whatever the game expects. |
| `chat` | `room`, `text` | Sends text to everyone in the room. |
| `ping` | | Answered with `pong`. WebSocket pings already keep the connection alive. |

Every client message may carry an `id` (a number). An error caused by that message has it in
`replyTo`, so a client can tell which request failed. Unknown fields are refused, so a typo is an
error, not a silently ignored field.

## Messages from the server

| type | fields | when |
| --- | --- | --- |
| `welcome` | `version`, `sessionId`, `token`, `resumed`, `resumeSeconds`, `rooms` | After `hello`. |
| `joined` | `room`, `members`, `state`? | You joined a room. `state` is the game's full snapshot. |
| `left` | `room` | You left a room. |
| `member-joined` | `room`, `member` | Someone else joined. Not sent with `Rooms:AnnounceMembers` off. |
| `member-left` | `room`, `memberId` | Someone else left, or their session ended. Not sent with `Rooms:AnnounceMembers` off. |
| `state` | `room`, `tick`, `data` | The room's game state, sent on ticks when something changed. |
| `direct` | `room`, `data` | For you alone, from the room's game (`TakeDirectMessages`): your own score, a private hint. |
| `chat` | `room`, `from`, `text` | Chat in a room, yours included. |
<!--#if (UsePostgres) -->
| `history` | `room`, `messages` | Right after `joined`: the room's latest chat lines (`from`, `text`, `at`), oldest first. |
<!--#endif -->
| `pong` | | Answer to `ping`. |
| `error` | `code`, `message`, `replyTo`? | A message was refused. See [Errors](#errors). |
| `server-closing` | `retryAfterSeconds` | The server is stopping. Reconnect after that long. |

### Reliable and droppable messages

Membership changes and chat are **reliable**: each has a `seq`, counting up from 1 per session, and
the server keeps the last `Server:ReplayBufferLength` (256) of them. `state` is **droppable**: it has
no `seq`, and when a client falls behind the next one replaces it. The server never waits for a slow
client: if its send queue (`Server:SendQueueLength`) fills, it is closed with 4002 and can resume.

## Resuming after a drop

Mobile networks drop, laptops sleep, Wi-Fi changes. A session outlives its connection for
`Server:ResumeSeconds` (30). To resume, reconnect and send the token and the last `seq` you saw:

```json
{"type":"hello","versions":[1],"resume":{"token":"your-resume-token","lastSeq":41}}
```

The `welcome` says `"resumed": true` and lists your rooms; then the reliable messages after 41 follow
in order. If some of them are no longer kept, you get a fresh `joined` for each room instead, with
the full state. An unknown or expired token starts a new session (`"resumed": false`).

A client that is done closes with code 1000: its session ends at once and its rooms see it leave.
Any other close keeps the session for a resume. A connection that resumes a session closes the
session's old connection with 4001.

## Errors

| code | meaning |
| --- | --- |
| `bad-message` | Not valid JSON, an unknown `type`, a missing or unknown field. The connection closes (1007). |
| `handshake-first` | The first message was not `hello`. Closes (1008). |
| `unsupported-version` | No protocol version in common. Closes (1008). |
| `invalid-name` | A name over 32 characters or with control characters. Closes (1008). |
| `server-full` | `Server:MaxSessions` reached. Closes (1013); try later. |
| `rate-limited` | Over `Server:MessagesPerSecond`. Messages are dropped; sent at most once a second. |
| `invalid-room` | A room name that breaks the rules above. |
| `room-full` | The room has `Rooms:Capacity` members. |
| `too-many-rooms` | The session is in `Server:MaxRoomsPerSession` rooms already, or its address has opened `Rooms:MaxOpenedPerAddress` rooms that are still running. |
| `not-in-room` | `leave`, `input` or `chat` for a room you are not in. |
| `bad-input` | The game refused the `input` data and gave no reason. |
| `no-such-room` | No room of that name is running, and the server does not let clients open it (`IRoomGate`). |
| `join-refused` | The room's game did not let you in (`IRoomGame.CanJoin`) and gave no reason. |
| `bad-ticket` | The `join` ticket is not for this room, has expired, is for another user, or the server takes none. |
| the game's own | A refused join or input with a reason (`IRoomGame.TakeRefusal`): a code the game names, such as `name-taken` or `too-late`, and a message for people. |
| `invalid-text` | Empty chat, over `Rooms:MaxChatLength`, or with control characters. |
| `chat-off` | Chat is turned off on this server (`Rooms:AllowChat`). |
| `busy` | The room's inbox is full. Send less, or try again shortly. |
<!--#if (UseTokenAuth) -->
| `unauthorized` | No access token, or one that is expired, badly signed or for another audience. Closes (4004). |
<!--#endif -->

## Close codes

| code | meaning |
| --- | --- |
| 1000 | Normal close. |
| 1003 | A frame of the wrong kind: text on a MessagePack connection, or binary on a JSON one. |
| 1007 | A message that is not the protocol. |
| 1008 | Handshake broken: no `hello`, unsupported version or bad name. |
| 1009 | A message over `Server:MaxMessageBytes` (4096). |
| 1012 | The server is restarting; resume after `retryAfterSeconds`. |
| 1013 | The server is full; try again later. |
| 4001 | The session was resumed on another connection. |
| 4002 | Too slow: the send queue filled up. Resume. |
| 4003 | No `hello` in time. |
<!--#if (UseTokenAuth) -->
| 4004 | No valid access token. Get a new one before reconnecting. |
<!--#endif -->

Reconnect after 1006 (dropped), 1012, 1013 and 4002 with a growing delay (1 s, 2 s, 4 s, up to 10 s)
and your resume token. Do not reconnect after 1008, 4001 or a 1000 you sent.

<!--#if (UseMessagePack) -->
## Encodings

A client picks the encoding with a WebSocket subprotocol when it connects:

| subprotocol | frames |
| --- | --- |
| none, or `ek-json` | JSON text frames, as on this page. |
| `ek-msgpack` | MessagePack binary frames: the same maps with the same keys, about a third smaller. |

A subprotocol the server does not speak gets 400 before the upgrade. Each connection keeps its own
encoding, so browsers on JSON and engines on MessagePack share rooms. Resuming on the other encoding
works, but the missed messages are not replayed: the server sends each room again from fresh state.

<!--#endif -->
## Origins

Browsers send an `Origin` header, and any web site can open a WebSocket to any server with your
users' browser. So a browser's origin must be listed in `Server:AllowedOrigins`. With an empty list,
any browser may connect in Development and none in Production. Clients without an `Origin` (game
engines, apps, servers) always pass; they are not a browser acting for someone else.

## Paths the server uses

Keep your own endpoints off these, so a later `ek update` never brings in one that clashes:

| Path | What it is |
| --- | --- |
| `/ws` | The WebSocket endpoint |
| `/health/live`, `/health/ready` | Health checks |
| `/presence` | How many are online (room names too only with `Rooms:ListNames`) |
<!--#if (UseTokenAuth) -->
| `/dev/token` | Test tokens, in Development only |
<!--#endif -->
<!--#if (!UseWeb) -->
| `/`, `/client.js`, `/client.css` | The test page, in Development only |
<!--#endif -->
<!--#if (UseWeb) -->
| everything else | The web app's pages and files from `wwwroot` (see docs/web.md) |
<!--#endif -->

## Clients

The Development test page (`src/MyProject.Server/wwwroot/client.js`) is a complete small client:
handshake, resume with back-off, rooms, chat and drawing state. [docs/clients.md](clients.md) has
Godot and Unity clients that follow the same steps.
