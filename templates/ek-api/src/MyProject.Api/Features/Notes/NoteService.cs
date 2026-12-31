#if (UseAuth)
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
#endif
#if (UseMessaging)
using Wolverine.EntityFrameworkCore;
#endif

namespace MyProject.Api.Features.Notes;

internal enum NoteOutcome
{
    Done,
    NotFound,

    /// <summary>The owner already has another note with that title.</summary>
    DuplicateTitle,

    /// <summary>The note changed since it was read.</summary>
    Stale,
#if (UseBilling)

    /// <summary>The organization's plan allows no more notes.</summary>
    LimitReached,
#endif
}

/// <summary>What a note operation did, and the note it did it to.</summary>
internal sealed record NoteResult(NoteOutcome Outcome, Note? Note = null)
{
    public static readonly NoteResult NotFound = new(NoteOutcome.NotFound);

    public static readonly NoteResult DuplicateTitle = new(NoteOutcome.DuplicateTitle);

    public static readonly NoteResult Stale = new(NoteOutcome.Stale);
#if (UseBilling)

    /// <summary>The plan's limit, when <see cref="Outcome"/> is <see cref="NoteOutcome.LimitReached"/>.</summary>
    public long? Limit { get; init; }
#endif
}

/// <summary>
/// Every read and write of a note that more than one API style needs: each style calls the same
/// methods, so plan limits, cache removal, events and messages happen however the note was
/// changed. Protocol details such as ETags and status codes stay with each endpoint.
/// </summary>
internal sealed class NoteService(
    INoteStore store,
#if (UseAuth)
    IAuthorizationService authorization,
#endif
#if (UseAppEvents)
    AppEvents events,
#endif
#if (UseCache)
    NoteCache cache,
#endif
#if (UseMessaging)
    IDbContextOutbox<AppDbContext> outbox,
#endif
#if (UseBilling)
    Entitlements entitlements,
#endif
    TimeProvider time)
{
#if (UseAuth)
    public async Task<NoteResult> CreateAsync(ClaimsPrincipal user, string title, string? content, CancellationToken cancellationToken)
#else
    public async Task<NoteResult> CreateAsync(string title, string? content, CancellationToken cancellationToken)
#endif
    {
#if (UseBilling)
        // Counted before the note exists, so two requests at once cannot both take the plan's last note.
        if (!await entitlements.TryUseAsync(Meters.Notes, 1, cancellationToken))
        {
            var plan = await entitlements.PlanAsync(cancellationToken);
            return new NoteResult(NoteOutcome.LimitReached) { Limit = plan.LimitFor(Meters.Notes) };
        }

#endif
        // The store fills in the record metadata when it saves.
        var note = new Note
        {
            Id = Guid.CreateVersion7(time.GetUtcNow()),
#if (UseAuth)
            OwnerId = user.GetUserId(),
#endif
            Title = title.Trim(),
            Content = content,
        };

#if (UseMessaging)
        // The change and its event commit in one transaction, and the event is sent once it has (see docs/messaging.md).
        await using var transaction = await outbox.DbContext.Database.BeginTransactionAsync(cancellationToken);
#endif
        if (!await store.TryAddAsync(note, cancellationToken))
        {
#if (UseBilling)
#if (UseMessaging)
            // End the transaction first: where the database allows one writer at a time, the release would wait for it.
            await transaction.RollbackAsync(cancellationToken);
#endif
            await entitlements.ReleaseAsync(Meters.Notes, 1, cancellationToken);
#endif
            return NoteResult.DuplicateTitle;
        }

#if (UseMessaging)
        await outbox.PublishAsync(Created(note));
#if (UseAppEvents)
        // The app's own listeners (real-time, webhooks, search) get it from the outbox too, after the commit.
        await events.PublishAsync(outbox, NoteEvent(AppEventTypes.NoteCreated, note));
#endif
        await outbox.SaveChangesAndFlushMessagesAsync(cancellationToken);

#endif
#if (UseCache)
        // A read of this id before it existed may have cached "not found".
        await cache.ForgetAsync(note.Id, cancellationToken);
#endif
#if (UseAppEvents && !UseMessaging)
        await events.PublishAsync(NoteEvent(AppEventTypes.NoteCreated, note), cancellationToken);
#endif
        return new NoteResult(NoteOutcome.Done, note);
    }

    /// <summary>
    /// The note for reading, through the cache when there is one. Another user's note is not
    /// found, so ids cannot be probed.
    /// </summary>
#if (UseAuth)
    public async Task<Note?> FindAsync(ClaimsPrincipal user, Guid id, CancellationToken cancellationToken)
#else
    public async Task<Note?> FindAsync(Guid id, CancellationToken cancellationToken)
#endif
    {
#if (UseCache)
        // Through the cache: see NoteCache and docs/caching.md for how fresh it is.
        var note = await cache.FindAsync(id, store, cancellationToken);
#else
        var note = await store.FindAsync(id, cancellationToken);
#endif
#if (UseAuth)
        return await OwnedOrNullAsync(note, user);
#else
        return note;
#endif
    }

    /// <summary>
    /// A fresh copy of the note to change and pass to <see cref="UpdateAsync"/> or
    /// <see cref="DeleteAsync"/>; never from the cache.
    /// </summary>
#if (UseAuth)
    public async Task<Note?> FindForChangeAsync(ClaimsPrincipal user, Guid id, CancellationToken cancellationToken) =>
        await OwnedOrNullAsync(await store.FindAsync(id, cancellationToken), user);
#else
    public Task<Note?> FindForChangeAsync(Guid id, CancellationToken cancellationToken) =>
        store.FindAsync(id, cancellationToken);
#endif

    /// <summary>Saves a note read with <see cref="FindForChangeAsync"/> and changed by the caller, if its version is still current.</summary>
    public async Task<NoteResult> UpdateAsync(Note note, CancellationToken cancellationToken)
    {
#if (UseMessaging)
        // The change and its event commit in one transaction, and the event is sent once it has (see docs/messaging.md).
        await using var transaction = await outbox.DbContext.Database.BeginTransactionAsync(cancellationToken);
#endif
        var result = await store.TryUpdateAsync(note, cancellationToken);
        if (result != NoteSaveResult.Saved)
        {
            return result == NoteSaveResult.Stale ? NoteResult.Stale : NoteResult.DuplicateTitle;
        }

#if (UseMessaging)
        await outbox.PublishAsync(Updated(note));
#if (UseAppEvents)
        await events.PublishAsync(outbox, NoteEvent(AppEventTypes.NoteUpdated, note));
#endif
        await outbox.SaveChangesAndFlushMessagesAsync(cancellationToken);
#endif
#if (UseCache)
        await cache.ForgetAsync(note.Id, cancellationToken);
#endif
#if (UseAppEvents && !UseMessaging)
        await events.PublishAsync(NoteEvent(AppEventTypes.NoteUpdated, note), cancellationToken);
#endif
        return new NoteResult(NoteOutcome.Done, note);
    }

    /// <summary>Deletes a note read with <see cref="FindForChangeAsync"/>, if its version is still current.</summary>
    public async Task<NoteResult> DeleteAsync(Note note, CancellationToken cancellationToken)
    {
#if (UseMessaging)
        // The change and its event commit in one transaction, and the event is sent once it has (see docs/messaging.md).
        await using var transaction = await outbox.DbContext.Database.BeginTransactionAsync(cancellationToken);
#endif
        if (await store.TryDeleteAsync(note, cancellationToken) != NoteSaveResult.Saved)
        {
            return NoteResult.Stale;
        }

#if (UseMessaging)
        await outbox.PublishAsync(Deleted(note));
#if (UseAppEvents)
        await events.PublishAsync(outbox, DeletedEvent(note));
#endif
        await outbox.SaveChangesAndFlushMessagesAsync(cancellationToken);
#endif
#if (UseCache)
        await cache.ForgetAsync(note.Id, cancellationToken);
#endif
#if (UseAppEvents && !UseMessaging)
        await events.PublishAsync(DeletedEvent(note), cancellationToken);
#endif
        return new NoteResult(NoteOutcome.Done, note);
    }
#if (UseAuth)

    /// <summary><paramref name="note"/> when <paramref name="user"/> owns it, otherwise null.</summary>
    private async Task<Note?> OwnedOrNullAsync(Note? note, ClaimsPrincipal user) =>
        note is not null && (await authorization.AuthorizeAsync(user, note, NotePolicies.Owner)).Succeeded ? note : null;
#endif
#if (UseMessaging)

#if (UseAuth)
    private static NoteCreated Created(Note note) => new(note.Id, note.OwnerId, note.Title, note.CreatedAt);

    private static NoteUpdated Updated(Note note) => new(note.Id, note.OwnerId, note.Title, note.UpdatedAt);

    private static NoteDeleted Deleted(Note note) => new(note.Id, note.OwnerId);
#else
    private static NoteCreated Created(Note note) => new(note.Id, note.Title, note.CreatedAt);

    private static NoteUpdated Updated(Note note) => new(note.Id, note.Title, note.UpdatedAt);

    private static NoteDeleted Deleted(Note note) => new(note.Id);
#endif
#endif
#if (UseAppEvents)

#if (UseAuth)
    private static AppEvent NoteEvent(string type, Note note) => new(type, note.OwnerId, NoteResponse.From(note));

    private static AppEvent DeletedEvent(Note note) => new(AppEventTypes.NoteDeleted, note.OwnerId, new NoteDeletedEvent(note.Id));
#else
    private static AppEvent NoteEvent(string type, Note note) => new(type, UserId: null, NoteResponse.From(note));

    private static AppEvent DeletedEvent(Note note) => new(AppEventTypes.NoteDeleted, UserId: null, new NoteDeletedEvent(note.Id));
#endif
#endif
}
