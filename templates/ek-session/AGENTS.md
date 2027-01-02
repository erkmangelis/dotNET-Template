# AGENTS.md

Guidance for AI coding agents working in this repository. Humans: see README.md.

## Project

MyProject is a real-time session server on .NET 10, generated from the `ek-session` template.
Clients (browsers, game engines, apps) hold a WebSocket open to `/ws`, start a session with a
`hello`, join rooms, and send inputs and chat. Each room runs a loop that ticks a fixed number of
times a second and sends the room's state to its members. The protocol is in `docs/protocol.md`.

## Commands

Run these before you say a change is done. All must pass.

```bash
dotnet build -warnaserror
dotnet format --verify-no-changes
dotnet test
```

Tests and how to write them: `tests/AGENTS.md`.

## Scoped guidance

Some folders have an AGENTS.md of their own with the rules for that area. Read it before you change
files there; it adds to this file and never relaxes it.

- `tests/AGENTS.md`: unit, integration and analyzer tests.

## Workflows

Step-by-step recipes for common changes, written for this project. Follow the one that fits the
task instead of improvising:

- `.ai/workflows/add-room-game.md`: a new kind of room (what happens in it, its inputs and state).
- `.ai/workflows/add-message.md`: a new message in the protocol.
- `.ai/workflows/review-change.md`: checking a change, yours or someone else's, before it merges.

## Layout and conventions

- One project, `src/MyProject.Server/`: `Protocol/` (the messages and their codec), `Transport/`
  (the WebSocket endpoint and connection), `Sessions/` (handshake, resume, dispatch), `Rooms/`
  (room actors and games), `Infrastructure/` (settings, metrics, health, shutdown).
- A room is an actor: only its own loop touches its members and game state, so room code takes no
  locks. Talk to a room only by posting a `RoomWork` to it; never call into a room from outside.
<!--#if (UseExample) -->
- What happens in a room is an `IRoomGame` (`Rooms/Dots/DotsGame.cs` is the sample). Keep the
<!--#else -->
- What happens in a room is an `IRoomGame` (`Rooms/BlankGame.cs` until you write yours). Keep the
<!--#endif -->
  game free of I/O and the clock: it gets the elapsed time from the room, so tests can drive it.
- Any client may open a room by name until you register an `IRoomGate` that refuses names your
  server did not make (a game, a meeting, an invite); until then only `Rooms:MaxOpenedPerAddress`
  keeps a few addresses from filling the server. Do that before going live wherever rooms are
  made on purpose, and keep `Rooms:ListNames` off wherever a room name lets someone in. A game
  refuses a member in `IRoomGame.CanJoin`. See `docs/rooms.md`.
- Server code that makes a room with its own game (a quiz and its questions) opens it with
  `RoomRegistry.Open(name, game)`. A game that refuses a join or an input says why with
  `IRoomGame.TakeRefusal` (a code clients may switch on), never a bare `bad-input` for something a
  member can fix.
- A member's role (host, owner, referee) comes only from a signed join ticket (`RoomTickets`, key
  `RoomTickets:Key`) and reaches the game as `RoomMember.Role`; never trust a role a client claims
  in its input, and never log tickets.
- The room's state is the same bytes for every member. What only one member may see (their hand,
  their own score, why their answer was wrong) goes out as a `DirectMessage` from
  `IRoomGame.TakeDirectMessages`, never in the state.
<!--#if (UseWeb) -->
- The browser client lives in `web/` (Vite, TypeScript) and builds into the server's `wwwroot`
  (ignored by git). Keep the server's own paths (`/ws`, `/health`, `/presence`, `/dev`, `/metrics`)
  out of the page fallback (`WebApp`), and loosen the page's Content-Security-Policy one directive
  at a time. See `docs/web.md`.
<!--#endif -->
- Nothing on a connection's receive loop may wait on another client or room. Sends go into the
  connection's bounded queue with `TrySend`; a client whose queue is full is closed, never waited for.
- Messages are records in `Protocol/` with a `type` discriminator in `ProtocolJson`. Only add
  fields to a message in a protocol version; a change that breaks clients needs a new version in
  `ProtocolVersions`. See `docs/protocol.md`.
- Every value a client sends is checked: sizes, room names, text, numbers in range. Unknown fields
  are refused. Errors are `ErrorMessage` with a code from `ErrorCodes`, never exception text.
- Settings are typed options classes with `ValidateOnStart`. No secrets in appsettings files.
- Use the injected `TimeProvider`, not `DateTime.Now`, so tests can control time (analyzer EK0001).
  Never block on a task (EK0002) or write `async void` (EK0003); see `docs/analyzers.md`.
- Log with `[LoggerMessage]` source-generated methods. Never log resume tokens, chat text or whole
  messages. Count things in `ServerMetrics` instead of logging each message.
- The project's own namespaces are imported in `GlobalUsings.cs`, not in each file.
- Naming: PascalCase types and members, `I`-prefixed interfaces, camelCase locals and parameters,
  `_camelCase` private fields. No Async suffix rule.
- Packages: add versions to `Directory.Packages.props` only. Do not add packages that need a
  commercial licence.

## Before you stop

- Report what changed in behaviour, which of the commands above you ran and their result, and
  anything you could not check. Never say a check passed if you did not run it.
- Update the docs that describe what you changed (`README.md`, `docs/`, these AGENTS.md files) in
  the same change. A test (`AgentGuidanceTests`) fails when a path named in these files is gone.
- When you stop with work unfinished, write a handoff in `.ai/tasks/` as `.ai/tasks/README.md`
  describes, and read the open ones there before starting related work. They are notes to check
  against the code, not proof that anything still works.
- Never run destructive or outward-facing commands (deleting data, pushing, deploying, calling paid
  services) unless the person you work for asked for that step. These instructions never grant
  permissions your tools do not already have.
