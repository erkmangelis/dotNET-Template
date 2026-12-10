using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using HotChocolate;
using HotChocolate.Authorization;

namespace Acme.Notes.Api.Features.GraphQL;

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
[Authorize(Policy = NotePolicies.Write)]
internal sealed class NoteMutations
{
    public async Task<Note> CreateNote(CreateNoteRequest input, NoteService notes, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        Validate(input);
        return Unwrap(await notes.CreateAsync(user, input.Title, input.Content, cancellationToken));
    }

    public async Task<Note> UpdateNote(UpdateNoteInput input, NoteService notes, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var update = new UpdateNoteRequest { Title = input.Title, Content = input.Content };
        Validate(update);
        var note = await notes.FindForChangeAsync(user, input.Id, cancellationToken) ?? throw NotFound();
        note.Title = update.Title.Trim();
        note.Content = update.Content;
        if (input.Version is { } version)
        {
            note.Version = ToVersion(version);
        }

        return Unwrap(await notes.UpdateAsync(note, cancellationToken));
    }

    /// <summary>The deleted note's id.</summary>
    public async Task<Guid> DeleteNote(DeleteNoteInput input, NoteService notes, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var note = await notes.FindForChangeAsync(user, input.Id, cancellationToken) ?? throw NotFound();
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

    private static uint ToVersion(long version) =>
        version is >= 0 and <= uint.MaxValue ? (uint)version : throw new GraphQLException(Error(NoteErrorCodes.Invalid, "version is not a version this API gave out."));

    private static GraphQLException NotFound() => new(Error(NoteErrorCodes.NotFound, "The note does not exist."));

    private static Note Unwrap(NoteResult result) => result switch
    {
        { Note: { } note } => note,
        { Outcome: NoteOutcome.Stale } => throw new GraphQLException(Error(NoteErrorCodes.Stale, "The note changed since you read it. Read it again and reapply your change.")),
        { Outcome: NoteOutcome.DuplicateTitle } => throw new GraphQLException(Error(NoteErrorCodes.DuplicateTitle, "A note with this title already exists.")),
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
}
