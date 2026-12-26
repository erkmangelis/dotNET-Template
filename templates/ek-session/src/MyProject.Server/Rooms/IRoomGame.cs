using System.Text.Json;

namespace MyProject.Server.Rooms;

/// <summary>Someone in a room, as the game sees them.</summary>
internal sealed record RoomMember(string Id, string Name);

/// <summary>
/// The rules of one room. A room calls these from its own loop, one at a time, so a game keeps
/// plain fields and needs no locks. Never block or await in them: the whole room waits.
/// Replace <c>Rooms/Dots</c> with your own game or collaboration logic; docs/rooms.md shows how.
/// </summary>
internal interface IRoomGame
{
    void Join(RoomMember member);

    void Leave(RoomMember member);

    /// <summary>Stores a member's input for the next tick. False when it is not valid input for this game.</summary>
    bool Input(RoomMember member, JsonElement data);

    /// <summary>Advances the game by one tick. Returns the state to send everyone, or null when nothing changed.</summary>
    JsonElement? Tick(TimeSpan elapsed);

    /// <summary>The whole current state, for a member who just joined.</summary>
    JsonElement? Snapshot();
#if (UsePostgres)

    /// <summary>
    /// Called after each tick: when a round has just ended, its result (scores, winner, anything
    /// worth keeping) to store in the round_results table, else null. The dots sample has no rounds.
    /// </summary>
    JsonElement? TakeResult() => null;
#endif
}

/// <summary>Makes the game for a new room. The room name can pick between several games.</summary>
internal interface IRoomGameFactory
{
    IRoomGame Create(string room);
}
