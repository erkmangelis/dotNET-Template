# Workflow: add a protocol message

Most features need no new message: game input goes in `input` and game state in `state`. Add one
when the server itself must do something new (a ready check, a vote to kick, a typing notice).

1. **Define it.** A record in `Protocol/ClientMessages.cs` (from clients) or
   `Protocol/ServerMessages.cs` (from the server), and a `[JsonDerivedType]` line with a short
   lower-case `type` name on the base record. Required fields are constructor parameters; optional
   ones are nullable. `ProtocolJson` picks it up; it is source generated.
2. **Version it.** A new message that old clients can ignore is fine in the current version. A
   change to an existing message that old clients would misread needs a new protocol version: add
   it to `ProtocolVersions.Supported`, keep the old behaviour for the old version (the session has
   `Version`), and write down the difference in `docs/protocol.md`.
3. **Handle it.** Client messages are handled in `Sessions/MessageDispatcher.cs`. Check every field
   first and answer bad ones with an `ErrorMessage` and a code in `ErrorCodes` (add one if none fits).
   Work for a room goes to the room as a `RoomWork` record (`Rooms/RoomWork.cs`) and is handled in
   `Room.Handle`; never touch a room's state from the dispatcher.
4. **Reliable or droppable.** Messages a client must not miss (membership, chat, results) go out with
   `SendReliable`, are numbered and are replayed on resume. Messages the next one replaces (state
   ticks, cursors) go out with `SendDroppable`.
5. **Count it.** Add the type name in `SessionHost.TypeOf` so `server.messages.received` counts it.
6. **Test it.** A unit test in `ProtocolTests` that it decodes and that a bad shape is refused, and an
   integration test that a client sees the effect.
7. **Docs.** Add it to the message tables in `docs/protocol.md`, and to the test page's client if useful.
8. **Check.** Run the commands in the root `AGENTS.md`.
