using System.Text.Json;

namespace MyProject.Server.Rooms;

/// <summary>Something for a room's loop to do. Everything that touches a room goes through its inbox as one of these.</summary>
internal abstract record RoomWork
{
    /// <summary><c>Role</c> comes from a join ticket the server signed; null without one.</summary>
    public sealed record JoinRoom(Session Session, string? Role = null) : RoomWork;

    /// <summary><c>Notify</c> is false when the session expired: there is nobody to tell.</summary>
    public sealed record LeaveRoom(Session Session, bool Notify) : RoomWork;

    public sealed record GameInput(Session Session, JsonElement Data, int? ReplyTo) : RoomWork;

    public sealed record SendChat(Session Session, string Text) : RoomWork;

    public sealed record RunTick : RoomWork
    {
        public static readonly RunTick Instance = new();
    }
}
