#if (UseDatabase)
using System.ComponentModel.DataAnnotations;
#endif
#if (UseAuth)
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
#endif
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.FeatureManagement.AspNetCore;
#if (UseMessaging)
using Wolverine.EntityFrameworkCore;
#endif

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
        INoteStore store,
        TimeProvider time,
        HttpContext http,
#if (UseAuth)
        ClaimsPrincipal user,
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
        CancellationToken cancellationToken)
    {
#if (UseBilling)
        // Counted before the note exists, so two requests at once cannot both take the plan's last note.
        if (!await entitlements.TryUseAsync(Meters.Notes, 1, cancellationToken))
        {
            return PlanProblems.LimitReached(Meters.Notes, (await entitlements.PlanAsync(cancellationToken)).LimitFor(Meters.Notes));
        }

#endif
        // The store fills in the record metadata when it saves.
        var note = new Note
        {
            Id = Guid.CreateVersion7(time.GetUtcNow()),
#if (UseAuth)
            OwnerId = user.GetUserId(),
#endif
            Title = request.Title.Trim(),
            Content = request.Content,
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
            return DuplicateTitle();
        }

#if (UseMessaging)
        await outbox.PublishAsync(Created(note));
        await outbox.SaveChangesAndFlushMessagesAsync(cancellationToken);

#endif
#if (UseCache)
        // A read of this id before it existed may have cached "not found".
        await cache.ForgetAsync(note.Id, cancellationToken);
#endif

        http.Response.Headers.ETag = ETags.For(note.Version);
#if (UseAppEvents)
        await events.PublishAsync(NoteEvent(AppEventTypes.NoteCreated, note), cancellationToken);
#endif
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
        INoteStore store,
        HttpContext http,
#if (UseAuth)
        ClaimsPrincipal user,
        IAuthorizationService authorization,
#endif
#if (UseCache)
        NoteCache cache,
#endif
        CancellationToken cancellationToken)
    {
#if (UseCache)
        // Through the cache: see NoteCache and docs/caching.md for how fresh it is.
        var note = await cache.FindAsync(id, store, cancellationToken);
#if (UseAuth)
        note = await OwnedOrNullAsync(note, user, authorization);
#endif
#elif (UseAuth)
        var note = await FindOwnAsync(id, store, user, authorization, cancellationToken);
#else
        var note = await store.FindAsync(id, cancellationToken);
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
        INoteStore store,
        HttpContext http,
#if (UseAuth)
        ClaimsPrincipal user,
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
        CancellationToken cancellationToken)
    {
#if (UseAuth)
        var note = await FindOwnAsync(id, store, user, authorization, cancellationToken);
#else
        var note = await store.FindAsync(id, cancellationToken);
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

#if (UseMessaging)
        // The change and its event commit in one transaction, and the event is sent once it has (see docs/messaging.md).
        await using var transaction = await outbox.DbContext.Database.BeginTransactionAsync(cancellationToken);
#endif
        var result = await store.TryUpdateAsync(note, cancellationToken);
        if (result == NoteSaveResult.Saved)
        {
#if (UseMessaging)
            await outbox.PublishAsync(Updated(note));
            await outbox.SaveChangesAndFlushMessagesAsync(cancellationToken);
#endif
#if (UseCache)
            await cache.ForgetAsync(note.Id, cancellationToken);
#endif
            http.Response.Headers.ETag = ETags.For(note.Version);
#if (UseAppEvents)
            await events.PublishAsync(NoteEvent(AppEventTypes.NoteUpdated, note), cancellationToken);
#endif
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
#if (UseAuth)
        ClaimsPrincipal user,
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
        CancellationToken cancellationToken)
    {
#if (UseAuth)
        var note = await FindOwnAsync(id, store, user, authorization, cancellationToken);
#else
        var note = await store.FindAsync(id, cancellationToken);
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

#if (UseMessaging)
        // The change and its event commit in one transaction, and the event is sent once it has (see docs/messaging.md).
        await using var transaction = await outbox.DbContext.Database.BeginTransactionAsync(cancellationToken);
#endif
#if (UseAppEvents || UseCache || UseMessaging)
        var result = await store.TryDeleteAsync(note, cancellationToken);
        if (result == NoteSaveResult.Saved)
        {
#if (UseMessaging)
            await outbox.PublishAsync(Deleted(note));
            await outbox.SaveChangesAndFlushMessagesAsync(cancellationToken);
#endif
#if (UseCache)
            await cache.ForgetAsync(note.Id, cancellationToken);
#endif
#if (UseAppEvents && UseAuth)
            await events.PublishAsync(new AppEvent(AppEventTypes.NoteDeleted, note.OwnerId, new NoteDeletedEvent(note.Id)), cancellationToken);
#elif (UseAppEvents)
            await events.PublishAsync(new AppEvent(AppEventTypes.NoteDeleted, UserId: null, new NoteDeletedEvent(note.Id)), cancellationToken);
#endif
        }

        return result switch
#else
        return await store.TryDeleteAsync(note, cancellationToken) switch
#endif
        {
            NoteSaveResult.Saved => TypedResults.NoContent(),
            _ when ifMatch == IfMatch.Matches => PreconditionFailed(),
            _ => EditConflict(),
        };
    }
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
#else
    private static AppEvent NoteEvent(string type, Note note) => new(type, UserId: null, NoteResponse.From(note));
#endif
#endif
#if (UseDatabase)

    private static async Task<Results<Ok<PagedResult<AuditEntryResponse>>, NotFound>> HistoryAsync(
        Guid id,
        INoteStore store,
        AuditLog log,
#if (UseAuth)
        ClaimsPrincipal user,
        IAuthorizationService authorization,
#endif
        CancellationToken cancellationToken,
        [Range(1, Paging.MaxPage)] int page = 1,
        [Range(1, Paging.MaxPageSize)] int pageSize = Paging.DefaultPageSize)
    {
#if (UseAuth)
        var note = await FindOwnAsync(id, store, user, authorization, cancellationToken);
#else
        var note = await store.FindAsync(id, cancellationToken);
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
#if (UseAuth)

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
