#if (UseLayered)
namespace MyProject.Application.Notes;
#elif (UseModular)
namespace MyProject.Modules.Notes.Contracts;
#else
namespace MyProject.Api.Features.Notes;
#endif

// Integration events: facts other services may react to, published through the outbox (see
// docs/messaging.md). They are a public contract, so change them like an API: add fields, never
// rename or remove one, and publish a new event type for a breaking change.

#if (UseAuth)
/// <summary>A note was created.</summary>
public sealed record NoteCreated(Guid NoteId, string OwnerId, string Title, DateTimeOffset CreatedAt);

/// <summary>A note's title or content changed.</summary>
public sealed record NoteUpdated(Guid NoteId, string OwnerId, string Title, DateTimeOffset UpdatedAt);

/// <summary>A note was deleted.</summary>
public sealed record NoteDeleted(Guid NoteId, string OwnerId);
#else
/// <summary>A note was created.</summary>
public sealed record NoteCreated(Guid NoteId, string Title, DateTimeOffset CreatedAt);

/// <summary>A note's title or content changed.</summary>
public sealed record NoteUpdated(Guid NoteId, string Title, DateTimeOffset UpdatedAt);

/// <summary>A note was deleted.</summary>
public sealed record NoteDeleted(Guid NoteId);
#endif
