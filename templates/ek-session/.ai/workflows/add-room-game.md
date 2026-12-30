# Workflow: add a room game

A room game is what happens inside a room: a match, a shared whiteboard, a quiz round, a virtual
office floor. The room runs the loop, keeps the members and sends the messages; the game only holds
<!--#if (UseExample) -->
the state and its rules. `src/MyProject.Server/Rooms/Dots/DotsGame.cs` is the sample to copy.
<!--#else -->
the state and its rules. `src/MyProject.Server/Rooms/BlankGame.cs` is the blank one to replace.
<!--#endif -->

1. **Name the state and the input.** Write records for the input a member sends (the `data` of an
   `input` message) and the state everyone receives, in a folder `Rooms/<Game>/`. Add both to a
   `JsonSerializerContext` for that game, with `UnmappedMemberHandling.Disallow` so unknown fields
   are refused.
2. **Write the game.** A class that implements `IRoomGame`:
   - `Join` and `Leave` add and remove the member's part of the state.
   - `Input` checks the input (types, ranges, whose turn it is) and stores it. Return false for
     anything invalid; the room answers with a `bad-input` error. Never trust the client's numbers.
   - `Tick` advances the state by the elapsed time it is given and returns the state to send, or
     null when nothing changed. Cap the elapsed time (for example at a quarter second) so a pause does not jump.
   - `Snapshot` returns the whole state for someone who just joined.
   - `CanJoin` (optional) refuses a member: players chosen beforehand, no late joiners. The room
     answers `join-refused`.
   Keep it free of I/O, awaits, locks and the clock. Turn-based games can return null from `Tick`
   until something happens.
3. **Choose it.** Make `IRoomGameFactory.Create` pick the game, by room name (for example a prefix
   such as `quiz-`) or by one game for the whole server. Register the factory in
   `Infrastructure/ServerDefaults.cs`. If your server makes its rooms on purpose (a game a host
   started, a meeting by invite code), register an `IRoomGate` that opens only those names, so
   clients cannot fill the server with rooms of their own; see `docs/rooms.md`. Turn chat off with
   `Rooms:AllowChat` if the game has none.
4. **Tick rate.** `Rooms:TickRate` is for the whole server. A turn-based or collaborative game
   rarely needs more than 5 to 10 ticks a second; a fast action game 20 to 30.
<!--#if (UseExample) -->
5. **Test it.** Unit tests call the game's methods directly with chosen elapsed times
   (`tests/MyProject.Server.UnitTests/DotsGameTests.cs`): movement or rules, bad inputs refused,
<!--#else -->
5. **Test it.** Unit tests call the game's methods directly with chosen elapsed times: movement
   or rules, bad inputs refused,
<!--#endif -->
   null from `Tick` when nothing changed. Add one integration test that joins two clients and sees
   a state change, like `Members_of_a_room_see_each_other_join_chat_and_move`. Then register your
   factory in the tests' `ServerFactory` or drop the tests' own `EchoGame` if it is there.
6. **Docs.** Describe the input and state in `docs/rooms.md`, and update the test page in
   `wwwroot/` if the sample game goes away.
7. **Check.** Run the commands in the root `AGENTS.md`.
