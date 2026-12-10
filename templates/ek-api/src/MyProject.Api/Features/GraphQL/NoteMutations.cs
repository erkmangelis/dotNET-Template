using System.ComponentModel.DataAnnotations;
#if (UseAuth)
using System.Security.Claims;
#endif
using HotChocolate;
#if (UseAuth)
using HotChocolate.Authorization;
#endif

namespace MyProject.Api.Features.GraphQL;

// Hot Chocolate binds a type's public instance methods as fields, and only those.
#pragma warning disable CA1822

/// <summary>Input for <c>updateNote</c>; <c>version</c> is the one you read, or null to overwrite.</summary>
public sealed record UpdateNoteInput(Guid Id, string Title, string? Content, long? Version);

/// <summary>Input for <c>deleteNote</c>.</summary>
public sealed record DeleteNoteInput(Guid Id, long? Version);

/// <summary>
/// Writes go through <see cref="NoteService"/> like every other API style, so limits, cache removal,
/// events and messages are the same. Failures are GraphQL errors whose <c>extensions.code</c>
/// says what went wrong (see docs/graphql.md).
/// </summary>
#if (UseAuth)
[Authorize(Policy = NotePolicies.Write)]
#endif
internal sealed class NoteMutations
{
#if (UseAuth)
    public async Task<Note> CreateNote(CreateNoteRequest input, NoteService notes, ClaimsPrincipal user, CancellationToken cancellationToken)
#else
    public async Task<Note> CreateNote(CreateNoteRequest input, NoteService notes, CancellationToken cancellationToken)
#endif
    {
        Validate(input);
#if (UseAuth)
        return Unwrap(await notes.CreateAsync(user, input.Title, input.Content, cancellationToken));
#else
        return Unwrap(await notes.CreateAsync(input.Title, input.Content, cancellationToken));
#endif
    }

#if (UseAuth)
    public async Task<Note> UpdateNote(UpdateNoteInput input, NoteService notes, ClaimsPrincipal user, CancellationToken cancellationToken)
#else
    public async Task<Note> UpdateNote(UpdateNoteInput input, NoteService notes, CancellationToken cancellationToken)
#endif
    {
        var update = new UpdateNoteRequest { Title = input.Title, Content = input.Content };
        Validate(update);
#if (UseAuth)
        var note = await notes.FindForChangeAsync(user, input.Id, cancellationToken) ?? throw NotFound();
#else
        var note = await notes.FindForChangeAsync(input.Id, cancellationToken) ?? throw NotFound();
#endif
        note.Title = update.Title.Trim();
        note.Content = update.Content;
        if (input.Version is { } version)
        {
            note.Version = ToVersion(version);
        }

        return Unwrap(await notes.UpdateAsync(note, cancellationToken));
    }

    /// <summary>The deleted note's id.</summary>
#if (UseAuth)
    public async Task<Guid> DeleteNote(DeleteNoteInput input, NoteService notes, ClaimsPrincipal user, CancellationToken cancellationToken)
#else
    public async Task<Guid> DeleteNote(DeleteNoteInput input, NoteService notes, CancellationToken cancellationToken)
#endif
    {
#if (UseAuth)
        var note = await notes.FindForChangeAsync(user, input.Id, cancellationToken) ?? throw NotFound();
#else
        var note = await notes.FindForChangeAsync(input.Id, cancellationToken) ?? throw NotFound();
#endif
        if (input.Version is { } version)
        {
            note.Version = ToVersion(version);
        }

        return Unwrap(await notes.DeleteAsync(note, cancellationToken)).Id;
    }

    /// <summary>Runs the request contract's DataAnnotations, as the REST endpoints' validation does.</summary>
    private static void Validate(object input)
    {
        var errors = new List<ValidationResult>();
        if (!Validator.TryValidateObject(input, new ValidationContext(input), errors, validateAllProperties: true))
        {
            throw new GraphQLException([.. errors.Select(error => Error(NoteErrorCodes.Invalid, error.ErrorMessage ?? "The input is not valid."))]);
        }
    }

#if (UseSqlServer || UseSqlite)
    private static ulong ToVersion(long version) =>
        version >= 0 ? (ulong)version : throw new GraphQLException(Error(NoteErrorCodes.Invalid, "version is not a version this API gave out."));
#else
    private static uint ToVersion(long version) =>
        version is >= 0 and <= uint.MaxValue ? (uint)version : throw new GraphQLException(Error(NoteErrorCodes.Invalid, "version is not a version this API gave out."));
#endif

    private static GraphQLException NotFound() => new(Error(NoteErrorCodes.NotFound, "The note does not exist."));

    private static Note Unwrap(NoteResult result) => result switch
    {
        { Note: { } note } => note,
        { Outcome: NoteOutcome.Stale } => throw new GraphQLException(Error(NoteErrorCodes.Stale, "The note changed since you read it. Read it again and reapply your change.")),
        { Outcome: NoteOutcome.DuplicateTitle } => throw new GraphQLException(Error(NoteErrorCodes.DuplicateTitle, "A note with this title already exists.")),
#if (UseBilling)
        { Outcome: NoteOutcome.LimitReached } => throw new GraphQLException(Error(NoteErrorCodes.LimitReached, $"The organization's plan allows {result.Limit} notes a month.")),
#endif
        _ => throw NotFound(),
    };

    private static IError Error(string code, string message) => ErrorBuilder.New().SetMessage(message).SetCode(code).Build();
}

/// <summary>The <c>extensions.code</c> values note mutations answer with. Clients branch on these, so never rename one.</summary>
internal static class NoteErrorCodes
{
    public const string Invalid = "NOTE_INVALID";
    public const string NotFound = "NOTE_NOT_FOUND";
    public const string DuplicateTitle = "NOTE_DUPLICATE_TITLE";
    public const string Stale = "NOTE_STALE";
#if (UseBilling)
    public const string LimitReached = "NOTE_LIMIT_REACHED";
#endif
}
