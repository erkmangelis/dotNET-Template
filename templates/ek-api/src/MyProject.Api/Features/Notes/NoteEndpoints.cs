#if (UseDatabase)
using System.ComponentModel.DataAnnotations;
#endif
#if (UseAuth)
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
#endif
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.FeatureManagement.AspNetCore;

namespace MyProject.Api.Features.Notes;

internal static class NoteEndpoints
{
    public static IServiceCollection AddNotes(this IServiceCollection services)
    {
#if (UseDatabase)
        services.AddScoped<INotesDbContext>(provider => provider.GetRequiredService<AppDbContext>());
        services.AddScoped<INoteStore, EfNoteStore>();
#else
        services.AddSingleton<INoteStore, InMemoryNoteStore>();
#endif
#if (UseCache && UseTenancy)
        // Scoped, because its keys carry the request's organization.
        services.AddScoped<NoteCache>();
#elif (UseCache)
        services.AddSingleton<NoteCache>();
#endif
#if (UseAuth)
        services.AddSingleton<IAuthorizationHandler, NoteOwnerHandler>();
        services.AddAuthorizationBuilder()
            .AddPolicy(NotePolicies.Owner, policy => policy
                .RequireAuthenticatedUser()
                .AddRequirements(new NoteOwnerRequirement()));
        services.AddUserOrKeyPolicy(NotePolicies.Read, ApiKeyScopes.NotesRead);
        services.AddUserOrKeyPolicy(NotePolicies.Write, ApiKeyScopes.NotesWrite);
#endif
#if (UseJobs)
        services.AddScoped<ImportNotesJob>();
        services.AddRecurringJob<PurgeDeletedNotesJob>(PurgeDeletedNotesJob.Name, PurgeDeletedNotesJob.Cron);
#endif
        return services;
    }

    /// <summary>
    /// The note operations the API's endpoints share, whichever API style calls them.
    /// Only the API registers it: the worker changes notes in jobs, without a caller.
    /// </summary>
    public static IServiceCollection AddNoteApi(this IServiceCollection services) =>
        services.AddScoped<NoteService>();

    public static RouteGroupBuilder MapNoteEndpoints(this IEndpointRouteBuilder routes)
    {
#if (UseTenancy)
        // Every note belongs to an organization: the one the request names, or the caller's personal one.
        var notes = routes.MapGroup("/notes").WithTags("Notes").RequireOrganization();
#else
        var notes = routes.MapGroup("/notes").WithTags("Notes");
#endif

#if (UseAuth)
        // Signed-in users, and API keys with the matching scope.
        notes.MapPost("/", CreateAsync).RequireAuthorization(NotePolicies.Write).WithIdempotency().WithName("CreateNote").WithSummary("Create a note");
        notes.MapGet("/{id:guid}", GetAsync).RequireAuthorization(NotePolicies.Read).WithName("GetNote").WithSummary("Get a note");
        notes.MapPut("/{id:guid}", UpdateAsync).RequireAuthorization(NotePolicies.Write).WithName("UpdateNote").WithSummary("Replace a note's title and content");
        notes.MapDelete("/{id:guid}", DeleteAsync).RequireAuthorization(NotePolicies.Write).WithName("DeleteNote").WithSummary("Delete a note");
#if (UseDatabase)
        notes.MapGet("/{id:guid}/history", HistoryAsync).RequireAuthorization(NotePolicies.Read).WithName("GetNoteHistory").WithSummary("List a note's changes, newest first");
#endif
        notes.MapGet("/", ListAsync).RequireAuthorization(NotePolicies.Read).MapToApiVersion(ApiVersions.V1).WithName("ListNotes").WithSummary("List notes: filter by title or creation time, sort, page");
        notes.MapGet("/", ListV2Async).RequireAuthorization(NotePolicies.Read).MapToApiVersion(ApiVersions.V2).WithName("ListNotesV2").WithSummary("List notes: filter, sort, page, without the total count");
#if (UseBilling)
        // The flag is operations' switch for everyone; the entitlement is what the organization's plan pays for.
        notes.MapGet("/export", Export).RequireAuthorization(NotePolicies.Read).WithFeatureGate(FeatureFlags.NoteExport).RequireEntitlement(PlanFeatures.NoteExport)
            .WithName("ExportNotes").WithSummary("Stream every matching note as one JSON array");
#else
        notes.MapGet("/export", Export).RequireAuthorization(NotePolicies.Read).WithFeatureGate(FeatureFlags.NoteExport).WithName("ExportNotes").WithSummary("Stream every matching note as one JSON array");
#endif
#if (UseJobs)
        notes.MapPost("/imports", ImportAsync).RequireAuthorization(NotePolicies.Write).WithIdempotency().WithName("ImportNotes").WithSummary("Create up to 100 notes in a background job");
#endif
#else
        notes.MapPost("/", CreateAsync).WithIdempotency().WithName("CreateNote").WithSummary("Create a note");
        notes.MapGet("/{id:guid}", GetAsync).WithName("GetNote").WithSummary("Get a note");
        notes.MapPut("/{id:guid}", UpdateAsync).WithName("UpdateNote").WithSummary("Replace a note's title and content");
        notes.MapDelete("/{id:guid}", DeleteAsync).WithName("DeleteNote").WithSummary("Delete a note");
#if (UseDatabase)
        notes.MapGet("/{id:guid}/history", HistoryAsync).WithName("GetNoteHistory").WithSummary("List a note's changes, newest first");
#endif
        notes.MapGet("/", ListAsync).MapToApiVersion(ApiVersions.V1).WithName("ListNotes").WithSummary("List notes: filter by title or creation time, sort, page");
        notes.MapGet("/", ListV2Async).MapToApiVersion(ApiVersions.V2).WithName("ListNotesV2").WithSummary("List notes: filter, sort, page, without the total count");
        notes.MapGet("/export", Export).WithFeatureGate(FeatureFlags.NoteExport).WithName("ExportNotes").WithSummary("Stream every matching note as one JSON array");
#if (UseJobs)
        notes.MapPost("/imports", ImportAsync).WithIdempotency().WithName("ImportNotes").WithSummary("Create up to 100 notes in a background job");
#endif
#endif
#if (UseDocuments)
        notes.MapNoteDocumentEndpoints();
#endif
#if (UseSearch)
        notes.MapNoteSearchEndpoints();
#endif
#if (UseAi)
        notes.MapNoteAiEndpoints();
#endif

        return notes;
    }
#if (UseAuth)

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
#endif

    private static async Task<Results<Created<NoteResponse>, ProblemHttpResult>> CreateAsync(
        CreateNoteRequest request,
        NoteService notes,
        HttpContext http,
#if (UseAuth)
        ClaimsPrincipal user,
#endif
        CancellationToken cancellationToken)
    {
#if (UseAuth)
        var result = await notes.CreateAsync(user, request.Title, request.Content, cancellationToken);
#else
        var result = await notes.CreateAsync(request.Title, request.Content, cancellationToken);
#endif
        if (result.Note is not { } note)
        {
#if (UseBilling)
            return result.Outcome == NoteOutcome.LimitReached
                ? PlanProblems.LimitReached(Meters.Notes, result.Limit)
                : DuplicateTitle();
#else
            return DuplicateTitle();
#endif
        }

        http.Response.Headers.ETag = ETags.For(note.Version);
        return TypedResults.Created(ApiVersions.PathFor(http, $"notes/{note.Id}"), NoteResponse.From(note));
    }

#if (UseJobs && UseBilling)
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

#elif (UseJobs)
    private static async Task<Accepted<ImportNotesResponse>> ImportAsync(
        ImportNotesRequest request,
        IJobQueue jobs,
        TimeProvider time,
#if (UseAuth)
        ClaimsPrincipal user,
#endif
#if (UseTenancy)
        ITenantContext tenant,
#endif
        CancellationToken cancellationToken)
    {
#endif
#if (UseJobs)
#if (UseTenancy)
        // The job runs outside this request, so it carries the organization along.
        var import = new NoteImport(Guid.CreateVersion7(time.GetUtcNow()), tenant.OrganizationId!.Value, user.GetUserId(), [.. request.Notes]);
#elif (UseAuth)
        var import = new NoteImport(Guid.CreateVersion7(time.GetUtcNow()), user.GetUserId(), [.. request.Notes]);
#else
        var import = new NoteImport(Guid.CreateVersion7(time.GetUtcNow()), [.. request.Notes]);
#endif
        var jobId = await jobs.EnqueueAsync<ImportNotesJob, NoteImport>(import, cancellationToken);
        return TypedResults.Accepted((string?)null, new ImportNotesResponse(import.ImportId, jobId));
    }

#endif
    private static async Task<Results<Ok<NoteResponse>, NotFound, StatusCodeHttpResult>> GetAsync(
        Guid id,
        NoteService notes,
        HttpContext http,
#if (UseAuth)
        ClaimsPrincipal user,
#endif
        CancellationToken cancellationToken)
    {
#if (UseAuth)
        var note = await notes.FindAsync(user, id, cancellationToken);
#else
        var note = await notes.FindAsync(id, cancellationToken);
#endif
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
        NoteService notes,
        HttpContext http,
#if (UseAuth)
        ClaimsPrincipal user,
#endif
        CancellationToken cancellationToken)
    {
#if (UseAuth)
        var note = await notes.FindForChangeAsync(user, id, cancellationToken);
#else
        var note = await notes.FindForChangeAsync(id, cancellationToken);
#endif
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

        var result = await notes.UpdateAsync(note, cancellationToken);
        if (result.Outcome == NoteOutcome.Done)
        {
            http.Response.Headers.ETag = ETags.For(note.Version);
        }

        return result.Outcome switch
        {
            NoteOutcome.Done => TypedResults.Ok(NoteResponse.From(note)),
            NoteOutcome.Stale when ifMatch == IfMatch.Matches => PreconditionFailed(),
            NoteOutcome.Stale => EditConflict(),
            _ => DuplicateTitle(),
        };
    }

    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> DeleteAsync(
        Guid id,
        NoteService notes,
        HttpRequest request,
#if (UseAuth)
        ClaimsPrincipal user,
#endif
        CancellationToken cancellationToken)
    {
#if (UseAuth)
        var note = await notes.FindForChangeAsync(user, id, cancellationToken);
#else
        var note = await notes.FindForChangeAsync(id, cancellationToken);
#endif
        if (note is null)
        {
            return TypedResults.NotFound();
        }

        var ifMatch = ETags.CheckIfMatch(request, note.Version);
        if (ifMatch == IfMatch.Fails)
        {
            return PreconditionFailed();
        }

        return (await notes.DeleteAsync(note, cancellationToken)).Outcome switch
        {
            NoteOutcome.Done => TypedResults.NoContent(),
            _ when ifMatch == IfMatch.Matches => PreconditionFailed(),
            _ => EditConflict(),
        };
    }
#if (UseDatabase)

    private static async Task<Results<Ok<PagedResult<AuditEntryResponse>>, NotFound>> HistoryAsync(
        Guid id,
        NoteService notes,
        AuditLog log,
#if (UseAuth)
        ClaimsPrincipal user,
#endif
        CancellationToken cancellationToken,
        [Range(1, Paging.MaxPage)] int page = 1,
        [Range(1, Paging.MaxPageSize)] int pageSize = Paging.DefaultPageSize)
    {
#if (UseAuth)
        var note = await notes.FindForChangeAsync(user, id, cancellationToken);
#else
        var note = await notes.FindForChangeAsync(id, cancellationToken);
#endif
        if (note is null)
        {
            return TypedResults.NotFound();
        }

#if (UseAuth)
        var entries = await log.ListAsync(nameof(Note), note.Id.ToString(), actorId: null, page, pageSize, cancellationToken);
#else
        var entries = await log.ListAsync(nameof(Note), note.Id.ToString(), page, pageSize, cancellationToken);
#endif
        return TypedResults.Ok(entries.Map(AuditEntryResponse.From));
    }
#endif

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
#if (UseAuth)
    private static Ok<IAsyncEnumerable<NoteResponse>> Export([AsParameters] NoteFilter filter, INoteStore store, ClaimsPrincipal user) =>
        TypedResults.Ok(store.StreamAsync(user.GetUserId(), filter).Select(NoteResponse.From));
#else
    private static Ok<IAsyncEnumerable<NoteResponse>> Export([AsParameters] NoteFilter filter, INoteStore store) =>
        TypedResults.Ok(store.StreamAsync(filter).Select(NoteResponse.From));
#endif

    /// <summary>Version 2 of the list: the same filters and page, but no total count, which costs a full scan on a large table.</summary>
    private static async Task<Ok<PageSlice<NoteResponse>>> ListV2Async(
        [AsParameters] NoteListQuery query,
        INoteStore store,
#if (UseAuth)
        ClaimsPrincipal user,
#endif
        CancellationToken cancellationToken)
    {
#if (UseAuth)
        var notes = await store.ListSliceAsync(user.GetUserId(), query, cancellationToken);
#else
        var notes = await store.ListSliceAsync(query, cancellationToken);
#endif
        return TypedResults.Ok(notes.Map(NoteResponse.From));
    }

    private static async Task<Ok<PagedResult<NoteResponse>>> ListAsync(
        [AsParameters] NoteListQuery query,
        INoteStore store,
#if (UseAuth)
        ClaimsPrincipal user,
#endif
        CancellationToken cancellationToken)
    {
#if (UseAuth)
        var notes = await store.ListAsync(user.GetUserId(), query, cancellationToken);
#else
        var notes = await store.ListAsync(query, cancellationToken);
#endif
        return TypedResults.Ok(notes.Map(NoteResponse.From));
    }
#if (UseAuth)

#if (UseTenantDatabases)
    /// <summary>
    /// One database's notes: those of every organization in the main database, or with
    /// <paramref name="organizationId"/>, those in that organization's own database. Paging across
    /// databases would mean reading every one of them for each page.
    /// </summary>
    private static async Task<Ok<PagedResult<AdminNoteResponse>>> ListAllAsync(
        [AsParameters] NoteListQuery query,
        TenantContext tenant,
        TenantDatabases databases,
        IServiceProvider services,
        CancellationToken cancellationToken,
        Guid? organizationId = null)
    {
        // Before the store's context opens a connection, which then goes to that database.
        tenant.UseDatabase(organizationId is { } id ? await databases.ForOrganizationAsync(id, cancellationToken) : TenantDatabase.Main);
        var notes = await services.GetRequiredService<INoteStore>().ListAsync(ownerId: null, query, cancellationToken);
#else
    private static async Task<Ok<PagedResult<AdminNoteResponse>>> ListAllAsync(
        [AsParameters] NoteListQuery query,
        INoteStore store,
        CancellationToken cancellationToken)
    {
        var notes = await store.ListAsync(ownerId: null, query, cancellationToken);
#endif
        return TypedResults.Ok(notes.Map(AdminNoteResponse.From));
    }
#endif
}
