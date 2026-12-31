using System.Text.Json;
using System.Text.Json.Serialization;

namespace MyProject.Server.Protocol;

/// <summary>
/// A message from the server. Reliable messages carry <c>seq</c>, numbered per session from 1, so a
/// client that reconnects can say which it already has; room state carries none, because the next
/// tick replaces it anyway.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(Welcome), "welcome")]
[JsonDerivedType(typeof(Joined), "joined")]
[JsonDerivedType(typeof(Left), "left")]
[JsonDerivedType(typeof(MemberJoined), "member-joined")]
[JsonDerivedType(typeof(MemberLeft), "member-left")]
[JsonDerivedType(typeof(RoomState), "state")]
[JsonDerivedType(typeof(ChatMessage), "chat")]
[JsonDerivedType(typeof(Direct), "direct")]
#if (UsePostgres)
[JsonDerivedType(typeof(ChatHistory), "history")]
#endif
[JsonDerivedType(typeof(Pong), "pong")]
[JsonDerivedType(typeof(ErrorMessage), "error")]
[JsonDerivedType(typeof(ServerClosing), "server-closing")]
internal abstract record ServerMessage
{
    public long? Seq { get; init; }
}

/// <summary>
/// The answer to <see cref="Hello"/>. Keep <c>token</c> secret: it is the only proof the session is
/// yours. <c>resumed</c> is false when the token was unknown or expired and a new session began.
/// </summary>
internal sealed record Welcome(int Version, string SessionId, string Token, bool Resumed, int ResumeSeconds, string[] Rooms) : ServerMessage;

/// <summary>Someone in a room: the public session id and display name. The token is never shared.</summary>
internal sealed record MemberInfo(string Id, string Name);

/// <summary>You are in the room now: who else is there and the game's current state.</summary>
internal sealed record Joined(string Room, MemberInfo[] Members, JsonElement? State) : ServerMessage;

internal sealed record Left(string Room) : ServerMessage;

internal sealed record MemberJoined(string Room, MemberInfo Member) : ServerMessage;

internal sealed record MemberLeft(string Room, string MemberId) : ServerMessage;

/// <summary>The game's state after a tick. Droppable: a slow client may miss some, never the latest for long.</summary>
internal sealed record RoomState(string Room, long Tick, JsonElement Data) : ServerMessage;

internal sealed record ChatMessage(string Room, MemberInfo From, string Text) : ServerMessage;

/// <summary>From the room's game to this member only (see <c>IRoomGame.TakeDirectMessages</c>). Reliable, so it is replayed on resume.</summary>
internal sealed record Direct(string Room, JsonElement Data) : ServerMessage;
#if (UsePostgres)

/// <summary>The room's latest chat lines, oldest first, sent after <see cref="Joined"/> when there are any.</summary>
internal sealed record ChatHistory(string Room, ChatEntry[] Messages) : ServerMessage;

internal sealed record ChatEntry(MemberInfo From, string Text, DateTimeOffset At);
#endif

internal sealed record Pong : ServerMessage;

/// <summary>Something went wrong with a message; <c>replyTo</c> is its <c>id</c> when it had one. Codes: <see cref="ErrorCodes"/>.</summary>
internal sealed record ErrorMessage(string Code, string Message, int? ReplyTo = null) : ServerMessage;

/// <summary>The server is stopping. Reconnect after <c>retryAfterSeconds</c>, with your token, to resume.</summary>
internal sealed record ServerClosing(int RetryAfterSeconds) : ServerMessage;
