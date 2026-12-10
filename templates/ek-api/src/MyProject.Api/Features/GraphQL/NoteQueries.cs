#if (UseAuth)
using System.Security.Claims;
#endif
using GreenDonut;
#if (UseAuth)
using HotChocolate.Authorization;
#endif
using HotChocolate.Data;
using HotChocolate.Types;
using Microsoft.EntityFrameworkCore;

namespace MyProject.Api.Features.GraphQL;

// Hot Chocolate binds a type's public instance methods as fields, and only those.
#pragma warning disable CA1822

internal sealed class NoteQueries
{
    /// <summary>
    /// The caller's notes, paged with cursors, filtered, sorted and projected in the database: a
    /// query that asks for titles only reads titles. The tenant and soft-delete filters apply as
    /// for every EF Core query; the owner filter is here, before anything the client adds.
    /// </summary>
#if (UseAuth)
    [Authorize(Policy = NotePolicies.Read)]
#endif
    [UsePaging(MaxPageSize = Paging.MaxPageSize, DefaultPageSize = Paging.DefaultPageSize, IncludeTotalCount = true)]
    [UseProjection]
    [UseFiltering(typeof(NoteFilterType))]
    [UseSorting(typeof(NoteSortType))]
#if (UseAuth)
    public IQueryable<Note> GetNotes(INotesDbContext db, ClaimsPrincipal user)
    {
        var ownerId = user.GetUserId();
        return db.Notes.AsNoTracking()
            .Where(note => note.OwnerId == ownerId)
            .OrderByDescending(note => note.CreatedAt)
            .ThenByDescending(note => note.Id);
    }
#else
    public IQueryable<Note> GetNotes(INotesDbContext db) =>
        db.Notes.AsNoTracking()
            .OrderByDescending(note => note.CreatedAt)
            .ThenByDescending(note => note.Id);
#endif

    /// <summary>
    /// One note, or null for a missing note and for another user's. Several <c>note</c> fields in one
    /// query are read in one round trip by <see cref="NoteByIdDataLoader"/>.
    /// </summary>
#if (UseAuth)
    [Authorize(Policy = NotePolicies.Read)]
    public async Task<Note?> GetNote(
        Guid id,
        NoteByIdDataLoader notes,
        ClaimsPrincipal user,
        Microsoft.AspNetCore.Authorization.IAuthorizationService authorization,
        CancellationToken cancellationToken)
    {
        var note = await notes.LoadAsync(id, cancellationToken);
        return note is not null && (await authorization.AuthorizeAsync(user, note, NotePolicies.Owner)).Succeeded ? note : null;
    }
#else
    public Task<Note?> GetNote(Guid id, NoteByIdDataLoader notes, CancellationToken cancellationToken) =>
        notes.LoadAsync(id, cancellationToken);
#endif
}

/// <summary>Reads every note one request asks for by id in one query, instead of one query per field.</summary>
internal sealed class NoteByIdDataLoader(INotesDbContext db, IBatchScheduler batchScheduler, DataLoaderOptions options)
    : BatchDataLoader<Guid, Note>(batchScheduler, options)
{
    protected override async Task<IReadOnlyDictionary<Guid, Note>> LoadBatchAsync(IReadOnlyList<Guid> keys, CancellationToken cancellationToken) =>
        await db.Notes.AsNoTracking()
            .Where(note => keys.Contains(note.Id))
            .ToDictionaryAsync(note => note.Id, cancellationToken);
}
