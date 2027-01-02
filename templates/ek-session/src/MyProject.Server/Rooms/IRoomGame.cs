using System.Text.Json;

namespace MyProject.Server.Rooms;

/// <summary>Someone in a room, as the game sees them.</summary>
/// <param name="Id">The member's session id.</param>
/// <param name="Name">The name they gave, or the one from their token.</param>
/// <param name="Role">
/// The role a signed join ticket gave them (<see cref="RoomTickets"/>), such as <c>host</c>; null for
/// a member who joined without one. Trust this, never a role a client claims in its input.
/// </param>
internal sealed record RoomMember(string Id, string Name, string? Role = null);

/// <summary>
/// Why a game refused a join or an input, sent to that member as an <c>error</c> with this code and
/// message instead of <c>join-refused</c> or <c>bad-input</c>: "that name is taken", "the game has
/// started", "too late". The code is 1 to 32 lower-case letters, digits and dashes, and clients may
/// switch on it; the message is at most 200 characters, shown to people.
/// </summary>
internal sealed record GameRefusal(string Code, string Message);

/// <summary>A message for one member only (their own score, a private hint, why an answer was wrong), sent as <c>direct</c>.</summary>
internal sealed record DirectMessage(string MemberId, JsonElement Data);

/// <summary>
/// The rules of one room. A room calls these from its own loop, one at a time, so a game keeps
/// plain fields and needs no locks. Never block or await in them: the whole room waits.
/// Write your own game or collaboration logic as one; docs/rooms.md shows how.
/// </summary>
internal interface IRoomGame
{
    /// <summary>
    /// Whether <paramref name="member"/> may join, asked before <see cref="Join"/>. A refused member
    /// gets <c>join-refused</c>. Lets everyone in by default; a game with players chosen beforehand,
    /// or a room closed once it started, says no here.
    /// </summary>
    bool CanJoin(RoomMember member) => true;

    void Join(RoomMember member);

    void Leave(RoomMember member);

    /// <summary>Stores a member's input for the next tick. False when it is not valid input for this game.</summary>
    bool Input(RoomMember member, JsonElement data);

    /// <summary>
    /// Why the last <see cref="CanJoin"/> or <see cref="Input"/> said no, or null to send the plain
    /// <c>join-refused</c> or <c>bad-input</c>. The room asks after every one of those calls and sends
    /// it only when the answer was no, so set it just before returning false.
    /// </summary>
    GameRefusal? TakeRefusal() => null;

    /// <summary>Advances the game by one tick. Returns the state to send everyone, or null when nothing changed.</summary>
    JsonElement? Tick(TimeSpan elapsed);

    /// <summary>The whole current state, for a member who just joined.</summary>
    JsonElement? Snapshot();

    /// <summary>
    /// Messages for one member each, collected since the last call: the room asks after every join,
    /// leave, input and tick, and sends each as a reliable <c>direct</c> message to that member alone.
    /// Room state is the same bytes for everyone; put what only one member may see here instead.
    /// A message for someone who already left is dropped. None by default.
    /// </summary>
    IReadOnlyList<DirectMessage> TakeDirectMessages() => [];
#if (UsePostgres)

    /// <summary>
    /// Called after each tick: when a round has just ended, its result (scores, winner, anything
    /// worth keeping) to store in the round_results table, else null. A game without rounds keeps the default.
    /// </summary>
    JsonElement? TakeResult() => null;
#endif
}

/// <summary>
/// Decides whether a client may open a room that is not running yet. The default lets any valid name
/// through, which suits a sample or an open lobby. A server whose rooms are made on purpose (a game started by a
/// host, a meeting by its invite code) answers false for names it did not make, so nobody can fill the
/// server with rooms of their own: register your own with <c>services.AddSingleton&lt;IRoomGate, YourGate&gt;()</c>.
/// A room already running is joined without asking the gate; its game decides with
/// <see cref="IRoomGame.CanJoin"/>.
/// </summary>
internal interface IRoomGate
{
    bool CanOpen(string room);
}

/// <summary>Lets clients open any room with a valid name.</summary>
internal sealed class OpenRoomGate : IRoomGate
{
    public bool CanOpen(string room) => true;
}

/// <summary>Makes the game for a new room. The room name can pick between several games.</summary>
internal interface IRoomGameFactory
{
    IRoomGame Create(string room);
}
