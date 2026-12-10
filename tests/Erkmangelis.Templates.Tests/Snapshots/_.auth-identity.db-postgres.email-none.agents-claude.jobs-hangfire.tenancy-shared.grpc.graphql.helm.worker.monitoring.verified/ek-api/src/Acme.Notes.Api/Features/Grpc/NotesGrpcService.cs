using System.ComponentModel.DataAnnotations;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.FeatureManagement;

namespace Acme.Notes.Api.Features.Grpc;

/// <summary>
/// The notes in <c>notes.proto</c>. It goes through <see cref="NoteService"/> like the REST
/// endpoints, and validates the same request contracts, so both answer by the same rules; only
/// the status codes differ (see docs/grpc.md).
/// </summary>
[Authorize(Policy = NotePolicies.Read)]
internal sealed class NotesGrpcService(
    NoteService notes,
    INoteStore store,
    IFeatureManager features) : V1.Notes.NotesBase
{
    [Authorize(Policy = NotePolicies.Write)]
    public override async Task<V1.Note> CreateNote(V1.CreateNoteRequest request, ServerCallContext context)
    {
        var create = new CreateNoteRequest { Title = request.Title, Content = request.HasContent ? request.Content : null };
        Validate(create);
        var result = await notes.CreateAsync(context.GetHttpContext().User, create.Title, create.Content, context.CancellationToken);
        return ToMessage(result);
    }

    public override async Task<V1.Note> GetNote(V1.GetNoteRequest request, ServerCallContext context)
    {
        var id = ParseId(request.Id);
        var note = await notes.FindAsync(context.GetHttpContext().User, id, context.CancellationToken);
        return note is null ? throw NotFound() : ToMessage(note);
    }

    [Authorize(Policy = NotePolicies.Write)]
    public override async Task<V1.Note> UpdateNote(V1.UpdateNoteRequest request, ServerCallContext context)
    {
        var id = ParseId(request.Id);
        var update = new UpdateNoteRequest { Title = request.Title, Content = request.HasContent ? request.Content : null };
        Validate(update);
        var note = await notes.FindForChangeAsync(context.GetHttpContext().User, id, context.CancellationToken) ?? throw NotFound();
        note.Title = update.Title.Trim();
        note.Content = update.Content;
        if (request.HasVersion)
        {
            note.Version = ToVersion(request.Version);
        }

        return ToMessage(await notes.UpdateAsync(note, context.CancellationToken));
    }

    [Authorize(Policy = NotePolicies.Write)]
    public override async Task<Empty> DeleteNote(V1.DeleteNoteRequest request, ServerCallContext context)
    {
        var id = ParseId(request.Id);
        var note = await notes.FindForChangeAsync(context.GetHttpContext().User, id, context.CancellationToken) ?? throw NotFound();
        if (request.HasVersion)
        {
            note.Version = ToVersion(request.Version);
        }

        ToMessage(await notes.DeleteAsync(note, context.CancellationToken));
        return new Empty();
    }

    public override async Task<V1.ListNotesResponse> ListNotes(V1.ListNotesRequest request, ServerCallContext context)
    {
        var query = ToQuery(request.Filter) with
        {
            Page = request.Page == 0 ? null : request.Page,
            PageSize = request.PageSize == 0 ? null : request.PageSize,
        };
        Validate(query);
        var page = await store.ListAsync(context.GetHttpContext().User.GetUserId(), query, context.CancellationToken);
        var response = new V1.ListNotesResponse { Page = page.Page, PageSize = page.PageSize, TotalCount = page.TotalCount };
        response.Notes.AddRange(page.Items.Select(ToMessage));
        return response;
    }

    public override async Task ExportNotes(V1.NoteFilter request, IServerStreamWriter<V1.Note> responseStream, ServerCallContext context)
    {
        // The same switches as GET /v1/notes/export.
        if (!await features.IsEnabledAsync(FeatureFlags.NoteExport, context.CancellationToken))
        {
            throw new RpcException(new Status(StatusCode.Unimplemented, "Exports are turned off."));
        }

        var filter = ToQuery(request);
        Validate(filter);
        var stream = store.StreamAsync(context.GetHttpContext().User.GetUserId(), filter);
        await foreach (var note in stream.WithCancellation(context.CancellationToken))
        {
            await responseStream.WriteAsync(ToMessage(note), context.CancellationToken);
        }
    }

    private static NoteListQuery ToQuery(V1.NoteFilter? filter) => new()
    {
        Search = filter?.HasSearch == true ? filter.Search : null,
        CreatedFrom = filter?.CreatedFrom?.ToDateTimeOffset(),
        CreatedBefore = filter?.CreatedBefore?.ToDateTimeOffset(),
        Sort = filter is { HasSort: true } ? filter.Sort : null,
    };

    /// <summary>Runs the request contract's DataAnnotations, as the REST endpoints' validation does.</summary>
    private static void Validate(object request)
    {
        var errors = new List<ValidationResult>();
        if (!Validator.TryValidateObject(request, new ValidationContext(request), errors, validateAllProperties: true))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, string.Join(" ", errors.Select(error => error.ErrorMessage))));
        }
    }

    private static Guid ParseId(string id) =>
        Guid.TryParse(id, out var parsed) ? parsed : throw new RpcException(new Status(StatusCode.InvalidArgument, "id must be a GUID."));

    private static uint ToVersion(ulong version) =>
        version <= uint.MaxValue ? (uint)version : throw new RpcException(new Status(StatusCode.InvalidArgument, "version is not a version this API gave out."));

    private static RpcException NotFound() => new(new Status(StatusCode.NotFound, "The note does not exist."));

    /// <summary>The note, or the status code that says why there is none.</summary>
    private static V1.Note ToMessage(NoteResult result) => result switch
    {
        { Note: { } note } => ToMessage(note),
        { Outcome: NoteOutcome.Stale } => throw new RpcException(new Status(StatusCode.Aborted, "The note changed since you read it. Read it again and reapply your change.")),
        { Outcome: NoteOutcome.DuplicateTitle } => throw new RpcException(new Status(StatusCode.AlreadyExists, "A note with this title already exists.")),
        _ => throw NotFound(),
    };

    private static V1.Note ToMessage(Note note)
    {
        var message = new V1.Note
        {
            Id = note.Id.ToString(),
            Title = note.Title,
            CreatedAt = Timestamp.FromDateTimeOffset(note.CreatedAt),
            UpdatedAt = Timestamp.FromDateTimeOffset(note.UpdatedAt),
            Version = note.Version,
        };
        if (note.Content is not null)
        {
            message.Content = note.Content;
        }

        return message;
    }
}
