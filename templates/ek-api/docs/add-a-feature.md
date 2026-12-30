# Add a feature, step by step

This guide builds one small feature from start to finish: notes, a short title and some text.
Each step shows the code and says why it is written that way, so you can do the same for your
own feature (orders, invoices, bookings). It shows only the parts this project uses.

<!--#if (UseNotes) -->
The code is the notes sample that this project started with, in `src/MyProject.Api/Features/Notes`.
The snippets here are shortened; the files there are the whole thing, and its tests prove it works.
Read the guide beside them, then copy the shape for your feature.
<!--#else -->
The code is Ekin's notes sample (`ek new --example notes` makes a project that has it), shortened.
This project started without it, so nothing here compiles until you write it. The sample's tests
prove the full version works; the guide keeps to the parts a first feature needs.
<!--#endif -->
<!--#if (UseLayered || UseModular) -->

This project is not a single project: the same parts go into the projects that
`docs/architecture.md` names (the entity in the core, the endpoints in the API). The code is the
same; only the folder changes. The paths below are the compact layout's.
<!--#endif -->

## 1. Decide the behaviour first

Write down the endpoints before any code: method, route, what a client sends, what it gets back,
and the errors. For notes:

| Endpoint | Answers |
| --- | --- |
| `POST /v1/notes` | 201 with the note, 400 for a bad title, 409 for a title already used |
| `GET /v1/notes/{id}` | 200 with the note, 404 when it does not exist |
<!--#if (UseAuth) -->

Who may call them matters as much: here, any signed-in user, and each user sees only their own
notes. Another user's note answers 404, not 403, so ids cannot be probed.
<!--#endif -->

Why: the table is what clients and tests are written against. Changing it later breaks clients.

## 2. The entity

`src/MyProject.Api/Features/Notes/Note.cs`. A feature keeps its files in one folder, so you can
find, change or delete it as a whole. Every file in it starts with
`namespace MyProject.Api.Features.Notes;`, and `src/MyProject.Api/GlobalUsings.cs` gets
<!--#if (UseNotes || UseDatabase) -->
`global using MyProject.Api.Features.Notes;`, so the rest of the project sees the feature. The
<!--#else -->
`global using MyProject.Api.Features.Notes;` and `global using MyProject.Api.Common;` (where
`IRecordMetadata` lives), so the rest of the project sees them. The
<!--#endif -->
project's own namespaces are imported there rather than in each file; other usings (such as
`System.ComponentModel.DataAnnotations`) go at the top of the file that needs them.

```csharp
<!--#if (UseTenancy) -->
internal sealed class Note : IRecordMetadata, ISoftDeletable, IAudited, ITenantOwned
<!--#elif (UseDatabase) -->
internal sealed class Note : IRecordMetadata, ISoftDeletable, IAudited
<!--#else -->
internal sealed class Note : IRecordMetadata, ISoftDeletable
<!--#endif -->
{
    public const int TitleMaxLength = 200;

    public Guid Id { get; init; }
<!--#if (UseTenancy) -->

    public Guid OrganizationId { get; set; }
<!--#endif -->
<!--#if (UseAuth) -->

    public required string OwnerId { get; init; }
<!--#endif -->

    public required string Title { get; set; }

    public string? Content { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
<!--#if (UseAuth) -->

    public string? CreatedBy { get; set; }

    public string? UpdatedBy { get; set; }
<!--#endif -->

    public DateTimeOffset? DeletedAt { get; set; }
<!--#if (UseAuth) -->

    public string? DeletedBy { get; set; }
<!--#endif -->
}
```

Why each part:

- `internal`: nothing outside the API uses the entity. Clients get response records (step 4).
<!--#if (UseDatabase) -->
<!--#if (UseAuth) -->
- `IRecordMetadata` and `ISoftDeletable`: the project fills in `CreatedAt`, `UpdatedAt` and who made
  each change (`CreatedBy`, `UpdatedBy`), and turns a delete into `DeletedAt` and `DeletedBy`, on
  save, so no feature writes them by hand or forgets to.
<!--#else -->
- `IRecordMetadata` and `ISoftDeletable`: the project fills in `CreatedAt` and `UpdatedAt` and turns a
  delete into `DeletedAt` on save, so no feature writes them by hand or forgets to.
<!--#endif -->
<!--#else -->
- `IRecordMetadata` and `ISoftDeletable`: every entity carries the same times and is deleted the same
  way. Without a database the store fills them in (the sample's `InMemoryNoteStore` does); with one,
  the project does it on save.
<!--#endif -->
<!--#if (UseDatabase) -->
- `IAudited`: every change is kept with who made it, for history and support questions.
<!--#endif -->
<!--#if (UseTenancy) -->
- `ITenantOwned`: the note belongs to an organization. The project fills in `OrganizationId` on save
  and filters every query by it, so one organization never sees another's notes. Never set or
  filter it yourself.
<!--#endif -->
<!--#if (UseAuth) -->
- `OwnerId`: the user who made it, for the ownership check in step 6.
<!--#endif -->
- `TitleMaxLength`: one number used by the database column and the request check, so they agree.
<!--#if (UseDatabase) -->

## 3. The table

`src/MyProject.Api/Data/NoteConfiguration.cs` says how the entity maps to a table:

```csharp
internal sealed class NoteConfiguration : IEntityTypeConfiguration<Note>
{
    public void Configure(EntityTypeBuilder<Note> builder)
    {
        builder.HasQueryFilter(SoftDelete.Filter, note => note.DeletedAt == null);
        builder.HasKey(note => note.Id);
        builder.Property(note => note.Id).ValueGeneratedNever();
        builder.Property(note => note.Title).HasMaxLength(Note.TitleMaxLength);
<!--#if (UseTenancy) -->
        builder.Property(note => note.OwnerId).HasMaxLength(450);

        // The organization comes first in each index: every query filters by it.
        builder.HasIndex(note => new { note.OrganizationId, note.OwnerId, note.CreatedAt });
<!--#elif (UseAuth) -->
        builder.Property(note => note.OwnerId).HasMaxLength(450);
        builder.HasIndex(note => new { note.OwnerId, note.CreatedAt });
<!--#else -->
        builder.HasIndex(note => note.CreatedAt);
<!--#endif -->
    }
}
```

Add the set to `src/MyProject.Api/Data/AppDbContext.cs`:

```csharp
public DbSet<Note> Notes => Set<Note>();
```

Then make the migration, which is the change to the database schema:

```bash
dotnet ef migrations add AddNotes --project src/MyProject.Api --context AppDbContext --output-dir Data/Migrations
```

Why:

- The query filter hides deleted notes from every query, so no endpoint can forget it.
- `ValueGeneratedNever`: the code makes the id (`Guid.CreateVersion7`), so it is known before the
  save and ids sort by time.
- The index matches how the notes are read (one owner's, newest first), so lists stay fast as the
  table grows.
- The configuration is found by itself (`ApplyConfigurationsFromAssembly`), so nothing else needs
  registering. A migration that changes existing data needs more care: see `docs/database.md`.
<!--#else -->

## 3. Where the notes are kept

This project has no database, so the notes live behind an interface with an in-memory store:

```csharp
internal interface INoteStore
{
    Task<bool> TryAddAsync(Note note, CancellationToken cancellationToken);

    Task<Note?> FindAsync(Guid id, CancellationToken cancellationToken);
}
```

And the store, in `InMemoryNoteStore.cs`:

```csharp
internal sealed class InMemoryNoteStore(TimeProvider time) : INoteStore
{
    private readonly Lock _lock = new();
    private readonly List<Note> _notes = [];

    public Task<bool> TryAddAsync(Note note, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_notes.Exists(other => other.DeletedAt is null && string.Equals(other.Title, note.Title, StringComparison.Ordinal)))
            {
                return Task.FromResult(false);
            }

            RecordMetadata.Stamp(note, added: true, RecordMetadata.Now(time));
            _notes.Add(note);
            return Task.FromResult(true);
        }
    }

    public Task<Note?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return Task.FromResult(_notes.Find(note => note.Id == id && note.DeletedAt is null));
        }
    }
}
```

Why: the endpoints talk only to `INoteStore`, so adding a database later means writing one new
class, not changing every endpoint. The store is one instance for the whole app, so the lock keeps
two requests from changing the list at once. An in-memory store loses everything on restart; it is
for trying the API, not for data you need to keep. (The sample also stores copies, so a caller
cannot change a stored note without saving it.)
<!--#endif -->

## 4. What a client sends and gets back

`src/MyProject.Api/Features/Notes/NoteContracts.cs`:

```csharp
public sealed record CreateNoteRequest
{
    [Required]
    [StringLength(Note.TitleMaxLength)]
    public string Title { get; init; } = string.Empty;

    [StringLength(10_000)]
    public string? Content { get; init; }
}

public sealed record NoteResponse(Guid Id, string Title, string? Content, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    internal static NoteResponse From(Note note) => new(note.Id, note.Title, note.Content, note.CreatedAt, note.UpdatedAt);
}
```

Why:

- The request lists only what a client may set. Binding the entity directly would let a client set
<!--#if (UseAuth) -->
  its id, its dates or its owner.
<!--#else -->
  its id or its dates.
<!--#endif -->
- The attributes are checked before your code runs, and a bad request answers 400 with every
  problem listed. They are only checked on `public` records, so contracts are public.
- The response is a separate record, so a new column in the table never leaks to clients by itself.

## 5. The endpoints

`src/MyProject.Api/Features/Notes/NoteEndpoints.cs` registers the feature's services and maps its
routes:

```csharp
internal static class NoteEndpoints
{
    public static IServiceCollection AddNotes(this IServiceCollection services)
    {
<!--#if (UseDatabase) -->
        services.AddScoped<NoteService>();
<!--#else -->
        services.AddSingleton<INoteStore, InMemoryNoteStore>();
        services.AddScoped<NoteService>();
<!--#endif -->
<!--#if (UseAuth) -->
        services.AddSingleton<IAuthorizationHandler, NoteOwnerHandler>();
        services.AddAuthorizationBuilder()
            .AddPolicy(NotePolicies.Owner, policy => policy
                .RequireAuthenticatedUser()
                .AddRequirements(new NoteOwnerRequirement()));
<!--#endif -->
        return services;
    }

    public static RouteGroupBuilder MapNoteEndpoints(this IEndpointRouteBuilder routes)
    {
<!--#if (UseTenancy) -->
        var notes = routes.MapGroup("/notes").WithTags("Notes").RequireOrganization();
<!--#else -->
        var notes = routes.MapGroup("/notes").WithTags("Notes");
<!--#endif -->
<!--#if (UseAuth) -->
        notes.RequireAuthorization();
<!--#endif -->
        notes.MapPost("/", CreateAsync).WithName("CreateNote").WithSummary("Create a note");
        notes.MapGet("/{id:guid}", GetAsync).WithName("GetNote").WithSummary("Get a note");
        return notes;
    }

    private static async Task<Results<Created<NoteResponse>, ProblemHttpResult>> CreateAsync(
<!--#if (UseAuth) -->
        CreateNoteRequest request, NoteService notes, HttpContext http, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var note = await notes.CreateAsync(user, request.Title, request.Content, cancellationToken);
<!--#else -->
        CreateNoteRequest request, NoteService notes, HttpContext http, CancellationToken cancellationToken)
    {
        var note = await notes.CreateAsync(request.Title, request.Content, cancellationToken);
<!--#endif -->
        if (note is null)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "Duplicate title",
                detail: "A note with this title already exists.");
        }

        return TypedResults.Created(ApiVersions.PathFor(http, $"notes/{note.Id}"), NoteResponse.From(note));
    }

    private static async Task<Results<Ok<NoteResponse>, NotFound>> GetAsync(
<!--#if (UseAuth) -->
        Guid id, NoteService notes, ClaimsPrincipal user, CancellationToken cancellationToken) =>
        await notes.FindAsync(user, id, cancellationToken) is { } note
<!--#else -->
        Guid id, NoteService notes, CancellationToken cancellationToken) =>
        await notes.FindAsync(id, cancellationToken) is { } note
<!--#endif -->
            ? TypedResults.Ok(NoteResponse.From(note))
            : TypedResults.NotFound();
}
```

<!--#if (UseNotes) -->
`src/MyProject.Api/Program.cs` registers both (for your feature, add the same two lines):
<!--#else -->
Then register both in `src/MyProject.Api/Program.cs`, where the comment about features is:
<!--#endif -->

```csharp
builder.Services.AddNotes();
// ...
v1.MapNoteEndpoints();
```

Why:

- `Results<...>` lists every answer an endpoint can give, so the OpenAPI document shows them all and
  the compiler stops you returning one you did not list.
- Errors are ProblemDetails, the standard JSON shape for HTTP errors, so clients handle every error
  the same way. Give the English title and detail an entry in `src/MyProject.Api/Resources/Messages.resx`
  (and its translations): the project swaps in the caller's language (`docs/localization.md`).
- Routes go on the versioned group (`v1`), so a breaking change can live beside the old one
  (`docs/api.md`).
<!--#if (UseTenancy) -->
- `RequireOrganization()` makes every request name its organization (or use the caller's personal
  one) before the endpoint runs; that is what fills in and filters `OrganizationId`.
<!--#endif -->
- The endpoint only turns HTTP into a call and the result back into HTTP. The rules sit in a
  service (step 6), so a job or another API style can use them too.

## 6. The rules, in one place

`src/MyProject.Api/Features/Notes/NoteService.cs` holds what a note may do:

```csharp
<!--#if (UseAuth && UseDatabase) -->
internal sealed class NoteService(AppDbContext db, IAuthorizationService authorization, TimeProvider time)
<!--#elif (UseAuth) -->
internal sealed class NoteService(INoteStore store, IAuthorizationService authorization, TimeProvider time)
<!--#elif (UseDatabase) -->
internal sealed class NoteService(AppDbContext db, TimeProvider time)
<!--#else -->
internal sealed class NoteService(INoteStore store, TimeProvider time)
<!--#endif -->
{
<!--#if (UseAuth) -->
    public async Task<Note?> CreateAsync(ClaimsPrincipal user, string title, string? content, CancellationToken cancellationToken)
<!--#else -->
    public async Task<Note?> CreateAsync(string title, string? content, CancellationToken cancellationToken)
<!--#endif -->
    {
        var note = new Note
        {
            Id = Guid.CreateVersion7(time.GetUtcNow()),
<!--#if (UseAuth) -->
            OwnerId = user.GetUserId(),
<!--#endif -->
            Title = title.Trim(),
            Content = content,
        };
<!--#if (UseDatabase) -->

<!--#if (UseAuth) -->
        if (await db.Notes.AnyAsync(other => other.OwnerId == note.OwnerId && other.Title == note.Title, cancellationToken))
<!--#else -->
        if (await db.Notes.AnyAsync(other => other.Title == note.Title, cancellationToken))
<!--#endif -->
        {
            return null;
        }

        db.Notes.Add(note);
        await db.SaveChangesAsync(cancellationToken);
        return note;
<!--#else -->

        return await store.TryAddAsync(note, cancellationToken) ? note : null;
<!--#endif -->
    }
<!--#if (UseAuth) -->

    public async Task<Note?> FindAsync(ClaimsPrincipal user, Guid id, CancellationToken cancellationToken)
    {
<!--#if (UseDatabase) -->
        var note = await db.Notes.AsNoTracking().FirstOrDefaultAsync(note => note.Id == id, cancellationToken);
<!--#else -->
        var note = await store.FindAsync(id, cancellationToken);
<!--#endif -->

        // Another user's note is "not found", like one that does not exist.
        return note is not null && (await authorization.AuthorizeAsync(user, note, NotePolicies.Owner)).Succeeded
            ? note
            : null;
    }
<!--#else -->

<!--#if (UseDatabase) -->
    public Task<Note?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.Notes.AsNoTracking().FirstOrDefaultAsync(note => note.Id == id, cancellationToken);
<!--#else -->
    public Task<Note?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        store.FindAsync(id, cancellationToken);
<!--#endif -->
<!--#endif -->
}
```
<!--#if (UseAuth) -->

The ownership check is an authorization handler, in `NoteAuthorization.cs`:

```csharp
internal static class NotePolicies
{
    public const string Owner = "notes.owner";
}

internal sealed class NoteOwnerRequirement : IAuthorizationRequirement;

internal sealed class NoteOwnerHandler : AuthorizationHandler<NoteOwnerRequirement, Note>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, NoteOwnerRequirement requirement, Note resource)
    {
        if (string.Equals(context.User.GetUserId(), resource.OwnerId, StringComparison.Ordinal))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
```
<!--#endif -->

Why:

- `TimeProvider` instead of `DateTime.Now`: tests can set the clock (analyzer EK0001 enforces it).
- Version 7 ids start with the time, so new rows go at the end of the index instead of all over it.
<!--#if (UseDatabase) -->
- The duplicate check gives a clear 409. The sample also puts a unique index on the title, because
  two requests at the same moment can both pass the check; the index decides between them.
<!--#endif -->
<!--#if (UseAuth) -->
- Ownership is a policy, not an `if` in each endpoint, so every read and change asks the same
  question. Admin actions use a permission from `Features/Auth/Permissions.cs` with
  `.RequirePermission(...)`, never a role name.
<!--#endif -->
<!--#if (UseDatabase) -->

The sample keeps its queries in a store class (`EfNoteStore`, behind `INoteStore`) instead of in the
service; for a first feature, the service can use `AppDbContext` directly as above.
<!--#endif -->
<!--#if (UseNotes) -->

The sample's service does more than this, each piece only where the project has it: a version
check so two edits cannot overwrite each other, and, where the project has them, the plan's quota,
the cache, events for real-time clients and webhooks, and messages. Read `NoteService.cs` for those.
<!--#endif -->
<!--#if (!UseNotes) -->
<!--#if (UseCache || UseAppEvents || UseJobs || UseBilling) -->

The sample's service also uses the parts of this project that the guide leaves out:
<!--#if (UseCache) -->
reads through the cache (`docs/caching.md`),
<!--#endif -->
<!--#if (UseAppEvents) -->
events after each save for real-time clients and webhooks (`AppEvents.PublishAsync`),
<!--#endif -->
<!--#if (UseJobs) -->
an import that runs as a background job (`docs/background-work.md`),
<!--#endif -->
<!--#if (UseBilling) -->
a plan quota taken before a note is made (`docs/billing.md`),
<!--#endif -->
each with its doc.
<!--#endif -->
<!--#endif -->

## 7. Tests

<!--#if (UsePostgres || UseSqlServer) -->
Tests start the whole API in memory against a real database in a container, and call it over
HTTP the way a client does.
<!--#else -->
Tests start the whole API in memory and call it over HTTP the way a client does.
<!--#endif -->

In `tests/MyProject.Api.IntegrationTests/NoteTests.cs` (add `global using MyProject.Api.Features.Notes;`
to the tests' `GlobalUsings.cs` too, so they can read `NoteResponse`):

```csharp
public sealed class NoteTests(ApiFactory api)
{
    [Fact]
    public async Task A_created_note_can_be_read_back()
    {
<!--#if (UseAuth) -->
        var alice = await TestUsers.SignInNewUserAsync(api);
        var client = alice.Client;
<!--#else -->
        using var client = api.CreateClient();
<!--#endif -->

        var created = await client.PostAsJsonAsync("/v1/notes", new { title = "Shopping" }, TestContext.Current.CancellationToken);
        var read = await client.GetFromJsonAsync<NoteResponse>(created.Headers.Location, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("Shopping", read!.Title);
    }

    [Fact]
    public async Task A_title_that_is_too_long_answers_400()
    {
<!--#if (UseAuth) -->
        var client = (await TestUsers.SignInNewUserAsync(api)).Client;
<!--#else -->
        using var client = api.CreateClient();
<!--#endif -->

        var response = await client.PostAsJsonAsync("/v1/notes", new { title = new string('x', 201) }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
<!--#if (UseAuth) -->

    [Fact]
    public async Task Another_users_note_answers_404()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var bob = await TestUsers.SignInNewUserAsync(api);
        var created = await alice.Client.PostAsJsonAsync("/v1/notes", new { title = "Alice's secret" }, TestContext.Current.CancellationToken);

        var response = await bob.Client.GetAsync(created.Headers.Location, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
<!--#endif -->
}
```
<!--#if (UseTenancy) -->

And one that proves one organization cannot see another's notes, with the same user in both (in
`Tenancy/TenantIsolationTests.cs`). The same user is the hard case: an owner check alone would let
it through.

```csharp
[Fact]
public async Task A_note_in_one_organization_is_invisible_from_another()
{
    var alice = await TestUsers.SignInNewUserAsync(api);
    var first = await alice.Client.CreateOrganizationAsync();
    var second = await alice.Client.CreateOrganizationAsync();
    var created = await alice.Client.PostInAsync(first.Id, "/v1/notes", new { title = "Plans" });
    var note = (await created.Content.ReadFromJsonAsync<NoteResponse>(TestContext.Current.CancellationToken))!;

    var fromSecond = await alice.Client.GetInAsync(second.Id, $"/v1/notes/{note.Id}");

    Assert.Equal(HttpStatusCode.NotFound, fromSecond.StatusCode);
}
```
<!--#endif -->

Why:

- Through HTTP, the tests check what clients rely on: routing, validation, the status codes and the
  JSON, not only the service.
- Test the refusals, not only the happy path: the 400, the 404 for someone else's data. Those are
  the bugs that leak data.
- Test names say the behaviour in a sentence, so a failing test reads as the broken promise.

Run them, with the build and the format check:

```bash
dotnet build -warnaserror
dotnet format --verify-no-changes
dotnet test
```

## 8. Docs

Say what the feature does where the API's users look: `README.md` or a page in `docs/`. If the
feature brings a rule others must follow (for example "every change of an order goes through
`OrderService`"), write it down too, so the next person, or coding agent, keeps it.
