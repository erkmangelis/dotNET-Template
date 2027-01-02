# Rooms

A room is a group of sessions that see the same thing: players in a match, people on a whiteboard,
a quiz round, a floor of a virtual office. Each room runs on its own, and what happens in it is an
<!--#if (UseExample) -->
`IRoomGame`. The sample game, dots, moves a dot per member around a 100 by 100 field.
<!--#else -->
`IRoomGame`. The project starts with `BlankGame`, which lets members in and takes no input: write
your own game and make `BlankGameFactory` (or your own factory) create it.
<!--#endif -->

## How a room runs

A room is an actor (`Rooms/Room.cs`). It has an inbox (a bounded `Channel`) and one loop that takes
work from it one item at a time: a join, a leave, an input, a chat line, a tick. Only that loop
touches the room's members and game, so none of it needs locks, and a slow room never slows
another. Clients never call into a room; the dispatcher posts work into its inbox and returns.

A timer (`PeriodicTimer` on the injected `TimeProvider`) posts a tick `Rooms:TickRate` times a second
(20). On a tick the room calls `IRoomGame.Tick` with the time since the last tick, and if the game
returns state, encodes it once and sends the same bytes to every member as a droppable message. If
the loop is still busy when the next tick is due, that tick is skipped rather than queued, and the
`server.room.tick.skipped` counter goes up: a game that is too slow for its tick rate shows there
and in `server.room.tick.duration`.

Rooms are made on the first join and closed after `Rooms:IdleSeconds` (60) with no members, up to
`Rooms:MaxRooms` (1000) at once and `Rooms:Capacity` (16) members each.

## Who may open and join a room

Out of the box any client may open a room by joining a name nobody uses yet, which suits a sample
or an open lobby. Most real servers do not: a quiz game, a meeting or a match is made on purpose, and
its name (a PIN, an invite code) is how people get in. Left open, a stranger can try to fill
`Rooms:MaxRooms` with rooms of their own so that every real room after that answers `server-full`.
`Rooms:MaxOpenedPerAddress` (10 by default) limits that: rooms opened from one address and still
running count against it, and past the limit a join that would open a room answers `too-many-rooms`
(joining a running room still works). Filling 1000 rooms then takes a hundred addresses, not a
handful. That is a limit, not a fix: a server whose rooms are made on purpose closes the gap with
the first hook below.

Two hooks close it:

- **`IRoomGate.CanOpen(room)`** decides whether a client may open a room that is not running. Register
  your own (`services.AddSingleton<IRoomGate, YourGate>()`) that answers true only for names your
  server made, from a directory of games or meetings; others get `no-such-room`. The default,
  `OpenRoomGate`, lets every valid name through.
- **`IRoomGame.CanJoin(member)`** decides, inside the room, whether a member may join: players chosen
  beforehand, no late joiners once a round started. A refused member gets `join-refused`, or the
  game's own reason (below). It lets everyone in unless the game says otherwise.

### Opening a room from server code

When the server makes rooms on purpose, its own code usually knows what goes in them (a quiz and its
questions, a match and its players), which `IRoomGameFactory.Create(name)` cannot be told. Open the
room yourself with the game you made:

```csharp
var pin = NewPin();
switch (rooms.Open(pin, new QuizGame(quiz, hostUserId)))
{
    case RoomOpening.Opened:
        return pin;
    case RoomOpening.AlreadyRunning:
        // That PIN is in use: pick another.
    case RoomOpening.ServerFull:
        // Tell the caller to try later.
}
```

`RoomRegistry.Open` asks no gate and charges no address, because the server decided. Members join by
name as usual; pair it with a gate that answers false for every name, so only rooms the server
opened exist. Until the first member joins, an opened room closes after `Rooms:IdleSeconds` like any
empty one, so open it when someone is about to join.

### Saying why

A game that says no can say why. Set a `GameRefusal` just before `CanJoin` or `Input` returns false,
and hand it over in `TakeRefusal()`; the member gets an `error` with its code and message instead of
the plain `join-refused` or `bad-input`:

```csharp
private GameRefusal? _refusal;

public bool Input(RoomMember member, JsonElement data)
{
    if (_locked)
    {
        _refusal = new GameRefusal("game-locked", "The host locked the game.");
        return false;
    }
    ...
}

public GameRefusal? TakeRefusal()
{
    var refusal = _refusal;
    _refusal = null;
    return refusal;
}
```

The code is 1 to 32 lower-case letters, digits and dashes (clients may switch on it, so never rename
one), and the message at most 200 characters without control characters. A refusal that breaks those
rules is dropped with a warning and the member gets the plain error, so a bug in a game never sends
a client something it cannot show.

### Roles from a join ticket

Every member is the same until the server says otherwise. A member gets a role (the quiz's `host`, a
board's `owner`, a match's `referee`) from a **join ticket**: server code that decided the role
issues one, and the client sends it in `join`:

```csharp
// In the code that started the game, or the lobby that put a player in a match:
var ticket = tickets.Issue(pin, "host", TimeSpan.FromMinutes(5), userId: hostUserId);
```

```json
{ "type": "join", "room": "482913", "ticket": "eyJyb29tIjoi…" }
```

The game then sees `member.Role == "host"` and trusts it: a role is never taken from a client's own
input. A ticket is an HMAC-SHA256 over its room, role, expiry and optional user with
`RoomTickets:Key` (base64, 32 bytes or more: `openssl rand -base64 32`), so nobody without the key can
make one or change its role. A ticket for another room, an expired one, one for another user, or any
ticket while the key is unset answers `bad-ticket`. Set the key as a secret (`RoomTickets__Key`, in
`.env` as `ROOM_TICKETS_KEY`); when another service issues the tickets (the API that runs your lobby),
give it the same key and copy `RoomTickets.Issue`, which is twenty lines with no dependencies.

A ticket works for anyone holding it until it expires: keep lifetimes to minutes, and bind it to the
user (`userId`) wherever members sign in. A member who joined without a ticket has a null role.

`/presence` is open to anyone who can reach the server. It shows how many are online and how many
rooms are busy (`roomCount`), and lists room names with their member counts only with
`Rooms:ListNames` on. Leave that off wherever a room name lets someone in. Chat is on by default; turn
it off with `Rooms:AllowChat` where a room is not meant to be a channel between members (a quiz
shown on a projector): `chat` is then refused with `chat-off`, and no history is replayed.

## Writing a game

`IRoomGame` has five methods, and three more with defaults, all called from the room's loop:

| method | does |
| --- | --- |
| `CanJoin(member)` | Whether the member may join (`join-refused` when not). True by default. |
| `Join(member)` | Adds the member's part of the state. |
| `Leave(member)` | Removes it. |
| `Input(member, data)` | Checks and stores a member's input; false refuses it (`bad-input`). |
| `TakeRefusal()` | Why the last `CanJoin` or `Input` said no, sent to that member. None by default. |
| `Tick(elapsed)` | Advances the state; returns state to send, or null when nothing changed. |
| `Snapshot()` | The whole state, sent in `joined`. |
| `TakeDirectMessages()` | Messages for one member each, sent as `direct` after every join, leave, input and tick. None by default. |

Keep a game free of I/O, awaits, locks and the clock: it gets the elapsed time as
an argument, so a unit test can play a whole match in a few lines.

**When an input counts.** `Input` runs as soon as the input reaches the room, between ticks, but the
game learns the time only in `Tick`. So an input is timed to the tick it arrived before (at 10 ticks
a second, within 100 ms), and what it changes reaches the other members with the next tick's state.
That is fair, because the server's clock decides for everyone, and right for most games; when a
game needs finer timing (who answered first by a few milliseconds), raise `Rooms:TickRate` or count
the inputs in the order they arrived. A member's own answer can go back at once through
`TakeDirectMessages`, which runs after every input.

The state is the same bytes for everyone in the room, so it must never hold what only one member may
see: a player's hand, their own score before the reveal, why their answer was wrong. Queue those as
`DirectMessage(member.Id, data)` and hand them over in `TakeDirectMessages`; the room sends each to
its member alone, and drops it when the member has left. The step by step recipe is
`.ai/workflows/add-room-game.md`.

Some shapes this core fits:

- **Fast action game**: inputs are directions or buttons, `Tick` moves everything, 20 to 30 ticks a
  second. The server owns the positions, so a client cannot teleport.
- **Turn-based game or quiz**: `Input` takes a move or an answer and checks it is that member's turn;
  `Tick` returns state only when a timer runs out or a move was made. 2 to 5 ticks a second is plenty.
- **Collaboration (whiteboard, shared document, virtual office)**: inputs are edits or positions,
  `Tick` sends what changed since the last tick, so a hundred quick strokes become a few messages.

## Picking a game per room

`IRoomGameFactory.Create(room)` makes the game for a new room. The starting factory always makes one game;
a server with several kinds of room can pick by name, for example `quiz-…` rooms get a quiz.

## Limits

Every number a client can grow has a limit in `appsettings.json`:

| setting | default | stops |
| --- | --- | --- |
| `Rooms:Capacity` | 16 | rooms that grow without end |
| `Rooms:MaxRooms` | 1000 | one client making rooms until memory runs out |
| `Rooms:InboxLength` | 4096 | a flood of work for one room (`busy`) |
| `Rooms:MaxChatLength` | 500 | long chat lines |
| `Rooms:MaxOpenedPerAddress` | 10 | a few addresses filling `MaxRooms` (`too-many-rooms`); raise it where many share one address, 0 for no limit |
| `Rooms:AllowChat` | true | chat where rooms should have none (`chat-off`) |
| `Rooms:ListNames` | false | room names on `/presence` for anyone to read |
| `Rooms:AnnounceMembers` | true | `member-joined` and `member-left` going to every member; turn it off in big rooms where the game's state already says who is there |
| `Server:MaxRoomsPerSession` | 4 | one session in every room |

### Numbers for your kind of server

The defaults suit a small game: a few players a room, a few rooms an address. Other kinds of server
need other numbers, and each is one line in `appsettings.json` (or an environment variable):

| setting | small game (default) | collaboration | live audience (a quiz, a poll, a class) |
| --- | --- | --- | --- |
| `Rooms:Capacity` | 16 | 50 | 500 |
| `Rooms:TickRate` | 20 | 10 | 5 |
| `Rooms:AnnounceMembers` | true | true | false |
| `Rooms:AllowChat` | true | true | false |
| `Rooms:MaxOpenedPerAddress` | 10 | 10 | 0 with a gate (rooms opened by server code only) |
| `Server:MaxConnectionsPerAddress` | 20 | 50 | 500: a classroom or a venue is one address behind its Wi-Fi |
| `Server:ResumeSeconds` | 30 | 60 | 300: phones sleep between questions |

A live audience is many people on one address who stay quiet for minutes, so the per-address limits
that protect a game server would turn away the 21st phone, and a short resume window would drop
everyone whose screen went dark. Raise `Server:MaxSessions` with them, and load-test the room size
you expect (`loadtest/`) before an event.
