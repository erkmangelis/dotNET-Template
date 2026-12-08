using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.FeatureManagement.AspNetCore;

namespace Acme.Notes.Api.Features.Notes;

internal static class NoteEndpoints
{
    public static IServiceCollection AddNotes(this IServiceCollection services)
    {
        services.AddScoped<INotesDbContext>(provider => provider.GetRequiredService<AppDbContext>());
        services.AddScoped<INoteStore, EfNoteStore>();
        services.AddSingleton<IAuthorizationHandler, NoteOwnerHandler>();
        services.AddAuthorizationBuilder()
            .AddPolicy(NotePolicies.Owner, policy => policy
                .RequireAuthenticatedUser()
                .AddRequirements(new NoteOwnerRequirement()));
        services.AddUserOrKeyPolicy(NotePolicies.Read, ApiKeyScopes.NotesRead);
        services.AddUserOrKeyPolicy(NotePolicies.Write, ApiKeyScopes.NotesWrite);
        services.AddScoped<ImportNotesJob>();
        services.AddRecurringJob<PurgeDeletedNotesJob>(PurgeDeletedNotesJob.Name, PurgeDeletedNotesJob.Cron);
        return services;
    }

    public static RouteGroupBuilder MapNoteEndpoints(this IEndpointRouteBuilder routes)
    {
        // Every note belongs to an organization: the one the request names, or the caller's personal one.
        var notes = routes.MapGroup("/notes").WithTags("Notes").RequireOrganization();

        // Signed-in users, and API keys with the matching scope.
        notes.MapPost("/", CreateAsync).RequireAuthorization(NotePolicies.Write).WithIdempotency().WithName("CreateNote").WithSummary("Create a note");
        notes.MapGet("/{id:guid}", GetAsync).RequireAuthorization(NotePolicies.Read).WithName("GetNote").WithSummary("Get a note");
        notes.MapPut("/{id:guid}", UpdateAsync).RequireAuthorization(NotePolicies.Write).WithName("UpdateNote").WithSummary("Replace a note's title and content");
        notes.MapDelete("/{id:guid}", DeleteAsync).RequireAuthorization(NotePolicies.Write).WithName("DeleteNote").WithSummary("Delete a note");
        notes.MapGet("/{id:guid}/history", HistoryAsync).RequireAuthorization(NotePolicies.Read).WithName("GetNoteHistory").WithSummary("List a note's changes, newest first");
        notes.MapGet("/", ListAsync).RequireAuthorization(NotePolicies.Read).MapToApiVersion(ApiVersions.V1).WithName("ListNotes").WithSummary("List notes: filter by title or creation time, sort, page");
        notes.MapGet("/", ListV2Async).RequireAuthorization(NotePolicies.Read).MapToApiVersion(ApiVersions.V2).WithName("ListNotesV2").WithSummary("List notes: filter, sort, page, without the total count");
        // The flag is operations' switch for everyone; the entitlement is what the organization's plan pays for.
        notes.MapGet("/export", Export).RequireAuthorization(NotePolicies.Read).WithFeatureGate(FeatureFlags.NoteExport).RequireEntitlement(PlanFeatures.NoteExport)
            .WithName("ExportNotes").WithSummary("Stream every matching note as one JSON array");
        notes.MapPost("/imports", ImportAsync).RequireAuthorization(NotePolicies.Write).WithIdempotency().WithName("ImportNotes").WithSummary("Create up to 100 notes in a background job");
        notes.MapNoteAiEndpoints();

        return notes;
    }

    /// <summary>Every user's notes, for roles with <see cref="Permissions.NotesReadAll"/>.</summary>
    public static RouteGroupBuilder MapNoteAdminEndpoints(this IEndpointRouteBuilder admin)
    {
        var notes = admin.MapGroup("/notes");
        notes.MapGet("/", ListAllAsync)
            .RequirePermission(Permissions.NotesReadAll)
            .WithName("ListAllNotes")
            .WithSummary("List every user's notes: filter, sort, page");

        return notes;
    }

    private static async Task<Results<Created<NoteResponse>, ProblemHttpResult>> CreateAsync(
        CreateNoteRequest request,
        INoteStore store,
        TimeProvider time,
        HttpContext http,
        ClaimsPrincipal user,
        AppEvents events,
        Entitlements entitlements,
        CancellationToken cancellationToken)
    {
        // Counted before the note exists, so two requests at once cannot both take the plan's last note.
        if (!await entitlements.TryUseAsync(Meters.Notes, 1, cancellationToken))
        {
            return PlanProblems.LimitReached(Meters.Notes, (await entitlements.PlanAsync(cancellationToken)).LimitFor(Meters.Notes));
        }

        // The store fills in the record metadata when it saves.
        var note = new Note
        {
            Id = Guid.CreateVersion7(time.GetUtcNow()),
            OwnerId = user.GetUserId(),
            Title = request.Title.Trim(),
            Content = request.Content,
        };

        if (!await store.TryAddAsync(note, cancellationToken))
        {
            await entitlements.ReleaseAsync(Meters.Notes, 1, cancellationToken);
            return DuplicateTitle();
        }


        http.Response.Headers.ETag = ETags.For(note.Version);
        await events.PublishAsync(NoteEvent(AppEventTypes.NoteCreated, note), cancellationToken);
        return TypedResults.Created(ApiVersions.PathFor(http, $"notes/{note.Id}"), NoteResponse.From(note));
    }

    private static async Task<Results<Accepted<ImportNotesResponse>, ProblemHttpResult>> ImportAsync(
        ImportNotesRequest request,
        IJobQueue jobs,
        TimeProvider time,
        ClaimsPrincipal user,
        ITenantContext tenant,
        Entitlements entitlements,
        CancellationToken cancellationToken)
    {
        // The whole import counts at once: it is refused rather than cut off part way.
        if (!await entitlements.TryUseAsync(Meters.Notes, request.Notes.Count, cancellationToken))
        {
            return PlanProblems.LimitReached(Meters.Notes, (await entitlements.PlanAsync(cancellationToken)).LimitFor(Meters.Notes));
        }

        // The job runs outside this request, so it carries the organization along.
        var import = new NoteImport(Guid.CreateVersion7(time.GetUtcNow()), tenant.OrganizationId!.Value, user.GetUserId(), [.. request.Notes]);
        var jobId = await jobs.EnqueueAsync<ImportNotesJob, NoteImport>(import, cancellationToken);
        return TypedResults.Accepted((string?)null, new ImportNotesResponse(import.ImportId, jobId));
    }

    private static async Task<Results<Ok<NoteResponse>, NotFound, StatusCodeHttpResult>> GetAsync(
        Guid id,
        INoteStore store,
        HttpContext http,
        ClaimsPrincipal user,
        IAuthorizationService authorization,
        CancellationToken cancellationToken)
    {
        var note = await FindOwnAsync(id, store, user, authorization, cancellationToken);
        if (note is null)
        {
            return TypedResults.NotFound();
        }

        http.Response.Headers.ETag = ETags.For(note.Version);
        return ETags.IsNotModified(http.Request, note.Version)
            ? TypedResults.StatusCode(StatusCodes.Status304NotModified)
            : TypedResults.Ok(NoteResponse.From(note));
    }

    private static async Task<Results<Ok<NoteResponse>, NotFound, ProblemHttpResult>> UpdateAsync(
        Guid id,
        UpdateNoteRequest request,
        INoteStore store,
        HttpContext http,
        ClaimsPrincipal user,
        IAuthorizationService authorization,
        AppEvents events,
        CancellationToken cancellationToken)
    {
        var note = await FindOwnAsync(id, store, user, authorization, cancellationToken);
        if (note is null)
        {
            return TypedResults.NotFound();
        }

        // If-Match is checked against the version just read; the save checks it again against the row.
        var ifMatch = ETags.CheckIfMatch(http.Request, note.Version);
        if (ifMatch == IfMatch.Fails)
        {
            return PreconditionFailed();
        }

        note.Title = request.Title.Trim();
        note.Content = request.Content;
        if (ifMatch == IfMatch.Absent)
        {
            note.Version = request.Version ?? note.Version;
        }

        var result = await store.TryUpdateAsync(note, cancellationToken);
        if (result == NoteSaveResult.Saved)
        {
            http.Response.Headers.ETag = ETags.For(note.Version);
            await events.PublishAsync(NoteEvent(AppEventTypes.NoteUpdated, note), cancellationToken);
        }

        return result switch
        {
            NoteSaveResult.Saved => TypedResults.Ok(NoteResponse.From(note)),
            NoteSaveResult.Stale when ifMatch == IfMatch.Matches => PreconditionFailed(),
            NoteSaveResult.Stale => EditConflict(),
            _ => DuplicateTitle(),
        };
    }

    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> DeleteAsync(
        Guid id,
        INoteStore store,
        HttpRequest request,
        ClaimsPrincipal user,
        IAuthorizationService authorization,
        AppEvents events,
        CancellationToken cancellationToken)
    {
        var note = await FindOwnAsync(id, store, user, authorization, cancellationToken);
        if (note is null)
        {
            return TypedResults.NotFound();
        }

        var ifMatch = ETags.CheckIfMatch(request, note.Version);
        if (ifMatch == IfMatch.Fails)
        {
            return PreconditionFailed();
        }

        var result = await store.TryDeleteAsync(note, cancellationToken);
        if (result == NoteSaveResult.Saved)
        {
            await events.PublishAsync(new AppEvent(AppEventTypes.NoteDeleted, note.OwnerId, new NoteDeletedEvent(note.Id)), cancellationToken);
        }

        return result switch
        {
            NoteSaveResult.Saved => TypedResults.NoContent(),
            _ when ifMatch == IfMatch.Matches => PreconditionFailed(),
            _ => EditConflict(),
        };
    }

    private static AppEvent NoteEvent(string type, Note note) => new(type, note.OwnerId, NoteResponse.From(note));

    private static async Task<Results<Ok<PagedResult<AuditEntryResponse>>, NotFound>> HistoryAsync(
        Guid id,
        INoteStore store,
        AuditLog log,
        ClaimsPrincipal user,
        IAuthorizationService authorization,
        CancellationToken cancellationToken,
        [Range(1, Paging.MaxPage)] int page = 1,
        [Range(1, Paging.MaxPageSize)] int pageSize = Paging.DefaultPageSize)
    {
        var note = await FindOwnAsync(id, store, user, authorization, cancellationToken);
        if (note is null)
        {
            return TypedResults.NotFound();
        }

        var entries = await log.ListAsync(nameof(Note), note.Id.ToString(), actorId: null, page, pageSize, cancellationToken);
        return TypedResults.Ok(entries.Map(AuditEntryResponse.From));
    }

    /// <summary>The note, when it exists and <paramref name="user"/> owns it. Another user's note is not found, so ids cannot be probed.</summary>
    private static async Task<Note?> FindOwnAsync(
        Guid id,
        INoteStore store,
        ClaimsPrincipal user,
        IAuthorizationService authorization,
        CancellationToken cancellationToken) =>
        await OwnedOrNullAsync(await store.FindAsync(id, cancellationToken), user, authorization);

    /// <summary><paramref name="note"/> when <paramref name="user"/> owns it, otherwise null.</summary>
    private static async Task<Note?> OwnedOrNullAsync(Note? note, ClaimsPrincipal user, IAuthorizationService authorization) =>
        note is not null && (await authorization.AuthorizeAsync(user, note, NotePolicies.Owner)).Succeeded ? note : null;

    private static ProblemHttpResult PreconditionFailed() => TypedResults.Problem(
        statusCode: StatusCodes.Status412PreconditionFailed,
        title: "Precondition failed",
        detail: "If-Match does not name the note's current version. Read it again and reapply your change.");

    private static ProblemHttpResult EditConflict() => TypedResults.Problem(
        statusCode: StatusCodes.Status409Conflict,
        title: "Edit conflict",
        detail: "The note changed since you read it. Read it again and reapply your change.");

    private static ProblemHttpResult DuplicateTitle() => TypedResults.Problem(
        statusCode: StatusCodes.Status409Conflict,
        title: "Duplicate title",
        detail: "A note with this title already exists.");

    /// <summary>Streams the notes as they are read, so a large export never sits in memory whole.</summary>
    private static Ok<IAsyncEnumerable<NoteResponse>> Export([AsParameters] NoteFilter filter, INoteStore store, ClaimsPrincipal user) =>
        TypedResults.Ok(store.StreamAsync(user.GetUserId(), filter).Select(NoteResponse.From));

    /// <summary>Version 2 of the list: the same filters and page, but no total count, which costs a full scan on a large table.</summary>
    private static async Task<Ok<PageSlice<NoteResponse>>> ListV2Async(
        [AsParameters] NoteListQuery query,
        INoteStore store,
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        var notes = await store.ListSliceAsync(user.GetUserId(), query, cancellationToken);
        return TypedResults.Ok(notes.Map(NoteResponse.From));
    }

    private static async Task<Ok<PagedResult<NoteResponse>>> ListAsync(
        [AsParameters] NoteListQuery query,
        INoteStore store,
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        var notes = await store.ListAsync(user.GetUserId(), query, cancellationToken);
        return TypedResults.Ok(notes.Map(NoteResponse.From));
    }

    private static async Task<Ok<PagedResult<AdminNoteResponse>>> ListAllAsync(
        [AsParameters] NoteListQuery query,
        INoteStore store,
        CancellationToken cancellationToken)
    {
        var notes = await store.ListAsync(ownerId: null, query, cancellationToken);
        return TypedResults.Ok(notes.Map(AdminNoteResponse.From));
    }
}
