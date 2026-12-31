using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;

namespace Acme.Notes.Api.Features.Notes;

internal enum NoteOutcome
{
    Done,
    NotFound,

    /// <summary>The owner already has another note with that title.</summary>
    DuplicateTitle,

    /// <summary>The note changed since it was read.</summary>
    Stale,

    /// <summary>The organization's plan allows no more notes.</summary>
    LimitReached,
}

/// <summary>What a note operation did, and the note it did it to.</summary>
internal sealed record NoteResult(NoteOutcome Outcome, Note? Note = null)
{
    public static readonly NoteResult NotFound = new(NoteOutcome.NotFound);

    public static readonly NoteResult DuplicateTitle = new(NoteOutcome.DuplicateTitle);

    public static readonly NoteResult Stale = new(NoteOutcome.Stale);

    /// <summary>The plan's limit, when <see cref="Outcome"/> is <see cref="NoteOutcome.LimitReached"/>.</summary>
    public long? Limit { get; init; }
}

/// <summary>
/// Every read and write of a note that more than one API style needs: each style calls the same
/// methods, so plan limits, cache removal, events and messages happen however the note was
/// changed. Protocol details such as ETags and status codes stay with each endpoint.
/// </summary>
internal sealed class NoteService(
    INoteStore store,
    IAuthorizationService authorization,
    AppEvents events,
    Entitlements entitlements,
    TimeProvider time)
{
    public async Task<NoteResult> CreateAsync(ClaimsPrincipal user, string title, string? content, CancellationToken cancellationToken)
    {
        // Counted before the note exists, so two requests at once cannot both take the plan's last note.
        if (!await entitlements.TryUseAsync(Meters.Notes, 1, cancellationToken))
        {
            var plan = await entitlements.PlanAsync(cancellationToken);
            return new NoteResult(NoteOutcome.LimitReached) { Limit = plan.LimitFor(Meters.Notes) };
        }

        // The store fills in the record metadata when it saves.
        var note = new Note
        {
            Id = Guid.CreateVersion7(time.GetUtcNow()),
            OwnerId = user.GetUserId(),
            Title = title.Trim(),
            Content = content,
        };

        if (!await store.TryAddAsync(note, cancellationToken))
        {
            await entitlements.ReleaseAsync(Meters.Notes, 1, cancellationToken);
            return NoteResult.DuplicateTitle;
        }

        await events.PublishAsync(NoteEvent(AppEventTypes.NoteCreated, note), cancellationToken);
        return new NoteResult(NoteOutcome.Done, note);
    }

    /// <summary>
    /// The note for reading, through the cache when there is one. Another user's note is not
    /// found, so ids cannot be probed.
    /// </summary>
    public async Task<Note?> FindAsync(ClaimsPrincipal user, Guid id, CancellationToken cancellationToken)
    {
        var note = await store.FindAsync(id, cancellationToken);
        return await OwnedOrNullAsync(note, user);
    }

    /// <summary>
    /// A fresh copy of the note to change and pass to <see cref="UpdateAsync"/> or
    /// <see cref="DeleteAsync"/>; never from the cache.
    /// </summary>
    public async Task<Note?> FindForChangeAsync(ClaimsPrincipal user, Guid id, CancellationToken cancellationToken) =>
        await OwnedOrNullAsync(await store.FindAsync(id, cancellationToken), user);

    /// <summary>Saves a note read with <see cref="FindForChangeAsync"/> and changed by the caller, if its version is still current.</summary>
    public async Task<NoteResult> UpdateAsync(Note note, CancellationToken cancellationToken)
    {
        var result = await store.TryUpdateAsync(note, cancellationToken);
        if (result != NoteSaveResult.Saved)
        {
            return result == NoteSaveResult.Stale ? NoteResult.Stale : NoteResult.DuplicateTitle;
        }

        await events.PublishAsync(NoteEvent(AppEventTypes.NoteUpdated, note), cancellationToken);
        return new NoteResult(NoteOutcome.Done, note);
    }

    /// <summary>Deletes a note read with <see cref="FindForChangeAsync"/>, if its version is still current.</summary>
    public async Task<NoteResult> DeleteAsync(Note note, CancellationToken cancellationToken)
    {
        if (await store.TryDeleteAsync(note, cancellationToken) != NoteSaveResult.Saved)
        {
            return NoteResult.Stale;
        }

        await events.PublishAsync(DeletedEvent(note), cancellationToken);
        return new NoteResult(NoteOutcome.Done, note);
    }

    /// <summary><paramref name="note"/> when <paramref name="user"/> owns it, otherwise null.</summary>
    private async Task<Note?> OwnedOrNullAsync(Note? note, ClaimsPrincipal user) =>
        note is not null && (await authorization.AuthorizeAsync(user, note, NotePolicies.Owner)).Succeeded ? note : null;

    private static AppEvent NoteEvent(string type, Note note) => new(type, note.OwnerId, NoteResponse.From(note));

    private static AppEvent DeletedEvent(Note note) => new(AppEventTypes.NoteDeleted, note.OwnerId, new NoteDeletedEvent(note.Id));
}
