using System.Text.Json;

namespace MyProject.Server.Rooms;

/// <summary>
/// The starting point for your own room logic: it lets members in and out and takes no input, so
/// rooms already run (join, chat, presence, resume) before there is a game. Replace it with your
/// game or collaboration logic; docs/rooms.md and .ai/workflows/add-room-game.md show how.
/// </summary>
internal sealed class BlankGame : IRoomGame
{
    public void Join(RoomMember member)
    {
    }

    public void Leave(RoomMember member)
    {
    }

    /// <summary>No input is valid yet: every input answers <c>bad-input</c>.</summary>
    public bool Input(RoomMember member, JsonElement data) => false;

    public JsonElement? Tick(TimeSpan elapsed) => null;

    public JsonElement? Snapshot() => null;
}

/// <summary>Every room gets a <see cref="BlankGame"/>. Make yours here, by the room's name if there are several kinds.</summary>
internal sealed class BlankGameFactory : IRoomGameFactory
{
    public IRoomGame Create(string room) => new BlankGame();
}
