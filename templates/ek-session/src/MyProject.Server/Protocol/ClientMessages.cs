using System.Text.Json;
using System.Text.Json.Serialization;

namespace MyProject.Server.Protocol;

/// <summary>
/// A message from a client. Every message is one JSON object with a <c>type</c>; <c>id</c> is
/// optional and comes back as <c>replyTo</c> on an error about that message. docs/protocol.md lists
/// them all. Add a version to <see cref="ProtocolVersions"/> before changing any of them.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type", UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization)]
[JsonDerivedType(typeof(Hello), "hello")]
[JsonDerivedType(typeof(Join), "join")]
[JsonDerivedType(typeof(Leave), "leave")]
[JsonDerivedType(typeof(Input), "input")]
[JsonDerivedType(typeof(Chat), "chat")]
[JsonDerivedType(typeof(Ping), "ping")]
internal abstract record ClientMessage
{
    public int? Id { get; init; }
}

#if (UseTokenAuth)
/// <summary>
/// The first message on a connection: the protocol versions the client speaks, its access token
/// (a JWT from the identity provider; the name comes from it), and how to resume.
/// </summary>
internal sealed record Hello(int[] Versions, string? Name = null, ResumeRequest? Resume = null, string? AccessToken = null) : ClientMessage;
#else
/// <summary>The first message on a connection: the protocol versions the client speaks, and how to resume.</summary>
internal sealed record Hello(int[] Versions, string? Name = null, ResumeRequest? Resume = null) : ClientMessage;
#endif

/// <summary>Picks up a session after a dropped connection: its token and the last reliable message the client saw.</summary>
internal sealed record ResumeRequest(string Token, long LastSeq);

/// <summary>
/// Joins a room. <c>ticket</c> is optional: a join ticket the server's own code issued
/// (<see cref="RoomTickets"/>), which gives the member a role in that room.
/// </summary>
internal sealed record Join(string Room, string? Ticket = null) : ClientMessage;

internal sealed record Leave(string Room) : ClientMessage;

/// <summary>Game input for a room. <c>data</c> belongs to the room's game, which reads it on its own loop.</summary>
internal sealed record Input(string Room, JsonElement Data) : ClientMessage;

/// <summary>Plain text for everyone in a room. Clients must show it as text, never as markup.</summary>
internal sealed record Chat(string Room, string Text) : ClientMessage;

internal sealed record Ping : ClientMessage;
