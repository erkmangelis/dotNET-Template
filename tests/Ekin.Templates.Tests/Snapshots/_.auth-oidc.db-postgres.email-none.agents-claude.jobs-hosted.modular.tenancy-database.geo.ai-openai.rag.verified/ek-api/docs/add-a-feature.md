# Add a feature, step by step

This guide builds one small feature from start to finish: notes, a short title and some text.
Each step shows the code and says why it is written that way, so you can do the same for your
own feature (orders, invoices, bookings). It shows only the parts this project uses.

The code is the notes sample that this project started with, in `src/Acme.Notes.Api/Features/Notes`.
The snippets here are shortened; the files there are the whole thing, and its tests prove it works.
Read the guide beside them, then copy the shape for your feature.

This project is not a single project: the same parts go into the projects that
`docs/architecture.md` names (the entity in the core, the endpoints in the API). The code is the
same; only the folder changes. The paths below are the compact layout's.

## 1. Decide the behaviour first

Write down the endpoints before any code: method, route, what a client sends, what it gets back,
and the errors. For notes:

| Endpoint | Answers |
| --- | --- |
| `POST /v1/notes` | 201 with the note, 400 for a bad title, 409 for a title already used |
| `GET /v1/notes/{id}` | 200 with the note, 404 when it does not exist |

Who may call them matters as much: here, any signed-in user, and each user sees only their own
notes. Another user's note answers 404, not 403, so ids cannot be probed.

Why: the table is what clients and tests are written against. Changing it later breaks clients.

## 2. The entity

`src/Acme.Notes.Api/Features/Notes/Note.cs`. A feature keeps its files in one folder, so you can
find, change or delete it as a whole. Every file in it starts with
`namespace Acme.Notes.Api.Features.Notes;`, and `src/Acme.Notes.Api/GlobalUsings.cs` gets
`global using Acme.Notes.Api.Features.Notes;`, so the rest of the project sees the feature. The
project's own namespaces are imported there rather than in each file; other usings (such as
`System.ComponentModel.DataAnnotations`) go at the top of the file that needs them.

```csharp
internal sealed class Note : IRecordMetadata, ISoftDeletable, IAudited, ITenantOwned
{
    public const int TitleMaxLength = 200;

    public Guid Id { get; init; }

    public Guid OrganizationId { get; set; }

    public required string OwnerId { get; init; }

    public required string Title { get; set; }

    public string? Content { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public string? CreatedBy { get; set; }

    public string? UpdatedBy { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }

    public string? DeletedBy { get; set; }
}
```

Why each part:

- `internal`: nothing outside the API uses the entity. Clients get response records (step 4).
- `IRecordMetadata` and `ISoftDeletable`: the project fills in `CreatedAt`, `UpdatedAt` and who made
  each change (`CreatedBy`, `UpdatedBy`), and turns a delete into `DeletedAt` and `DeletedBy`, on
  save, so no feature writes them by hand or forgets to.
- `IAudited`: every change is kept with who made it, for history and support questions.
- `ITenantOwned`: the note belongs to an organization. The project fills in `OrganizationId` on save
  and filters every query by it, so one organization never sees another's notes. Never set or
  filter it yourself.
- `OwnerId`: the user who made it, for the ownership check in step 6.
- `TitleMaxLength`: one number used by the database column and the request check, so they agree.

## 3. The table

`src/Acme.Notes.Api/Data/NoteConfiguration.cs` says how the entity maps to a table:

```csharp
internal sealed class NoteConfiguration : IEntityTypeConfiguration<Note>
{
    public void Configure(EntityTypeBuilder<Note> builder)
    {
        builder.HasQueryFilter(SoftDelete.Filter, note => note.DeletedAt == null);
        builder.HasKey(note => note.Id);
        builder.Property(note => note.Id).ValueGeneratedNever();
        builder.Property(note => note.Title).HasMaxLength(Note.TitleMaxLength);
        builder.Property(note => note.OwnerId).HasMaxLength(450);

        // The organization comes first in each index: every query filters by it.
        builder.HasIndex(note => new { note.OrganizationId, note.OwnerId, note.CreatedAt });
    }
}
```

Add the set to `src/Acme.Notes.Api/Data/AppDbContext.cs`:

```csharp
public DbSet<Note> Notes => Set<Note>();
```

Then make the migration, which is the change to the database schema:

```bash
dotnet ef migrations add AddNotes --project src/Acme.Notes.Api --context AppDbContext --output-dir Data/Migrations
```

Why:

- The query filter hides deleted notes from every query, so no endpoint can forget it.
- `ValueGeneratedNever`: the code makes the id (`Guid.CreateVersion7`), so it is known before the
  save and ids sort by time.
- The index matches how the notes are read (one owner's, newest first), so lists stay fast as the
  table grows.
- The configuration is found by itself (`ApplyConfigurationsFromAssembly`), so nothing else needs
  registering. A migration that changes existing data needs more care: see `docs/database.md`.

## 4. What a client sends and gets back

`src/Acme.Notes.Api/Features/Notes/NoteContracts.cs`:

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
  its id, its dates or its owner.
- The attributes are checked before your code runs, and a bad request answers 400 with every
  problem listed. They are only checked on `public` records, so contracts are public.
- The response is a separate record, so a new column in the table never leaks to clients by itself.

## 5. The endpoints

`src/Acme.Notes.Api/Features/Notes/NoteEndpoints.cs` registers the feature's services and maps its
routes:

```csharp
internal static class NoteEndpoints
{
    public static IServiceCollection AddNotes(this IServiceCollection services)
    {
        services.AddScoped<NoteService>();
        services.AddSingleton<IAuthorizationHandler, NoteOwnerHandler>();
        services.AddAuthorizationBuilder()
            .AddPolicy(NotePolicies.Owner, policy => policy
                .RequireAuthenticatedUser()
                .AddRequirements(new NoteOwnerRequirement()));
        return services;
    }

    public static RouteGroupBuilder MapNoteEndpoints(this IEndpointRouteBuilder routes)
    {
        var notes = routes.MapGroup("/notes").WithTags("Notes").RequireOrganization();
        notes.RequireAuthorization();
        notes.MapPost("/", CreateAsync).WithName("CreateNote").WithSummary("Create a note");
        notes.MapGet("/{id:guid}", GetAsync).WithName("GetNote").WithSummary("Get a note");
        return notes;
    }

    private static async Task<Results<Created<NoteResponse>, ProblemHttpResult>> CreateAsync(
        CreateNoteRequest request, NoteService notes, HttpContext http, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var note = await notes.CreateAsync(user, request.Title, request.Content, cancellationToken);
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
        Guid id, NoteService notes, ClaimsPrincipal user, CancellationToken cancellationToken) =>
        await notes.FindAsync(user, id, cancellationToken) is { } note
            ? TypedResults.Ok(NoteResponse.From(note))
            : TypedResults.NotFound();
}
```

`src/Acme.Notes.Api/Program.cs` registers both (for your feature, add the same two lines):

```csharp
builder.Services.AddNotes();
// ...
v1.MapNoteEndpoints();
```

Why:

- `Results<...>` lists every answer an endpoint can give, so the OpenAPI document shows them all and
  the compiler stops you returning one you did not list.
- Errors are ProblemDetails, the standard JSON shape for HTTP errors, so clients handle every error
  the same way. Give the English title and detail an entry in `src/Acme.Notes.Api/Resources/Messages.resx`
  (and its translations): the project swaps in the caller's language (`docs/localization.md`).
- Routes go on the versioned group (`v1`), so a breaking change can live beside the old one
  (`docs/api.md`).
- `RequireOrganization()` makes every request name its organization (or use the caller's personal
  one) before the endpoint runs; that is what fills in and filters `OrganizationId`.
- The endpoint only turns HTTP into a call and the result back into HTTP. The rules sit in a
  service (step 6), so a job or another API style can use them too.

## 6. The rules, in one place

`src/Acme.Notes.Api/Features/Notes/NoteService.cs` holds what a note may do:

```csharp
internal sealed class NoteService(AppDbContext db, IAuthorizationService authorization, TimeProvider time)
{
    public async Task<Note?> CreateAsync(ClaimsPrincipal user, string title, string? content, CancellationToken cancellationToken)
    {
        var note = new Note
        {
            Id = Guid.CreateVersion7(time.GetUtcNow()),
            OwnerId = user.GetUserId(),
            Title = title.Trim(),
            Content = content,
        };

        if (await db.Notes.AnyAsync(other => other.OwnerId == note.OwnerId && other.Title == note.Title, cancellationToken))
        {
            return null;
        }

        db.Notes.Add(note);
        await db.SaveChangesAsync(cancellationToken);
        return note;
    }

    public async Task<Note?> FindAsync(ClaimsPrincipal user, Guid id, CancellationToken cancellationToken)
    {
        var note = await db.Notes.AsNoTracking().FirstOrDefaultAsync(note => note.Id == id, cancellationToken);

        // Another user's note is "not found", like one that does not exist.
        return note is not null && (await authorization.AuthorizeAsync(user, note, NotePolicies.Owner)).Succeeded
            ? note
            : null;
    }
}
```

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

Why:

- `TimeProvider` instead of `DateTime.Now`: tests can set the clock (analyzer EK0001 enforces it).
- Version 7 ids start with the time, so new rows go at the end of the index instead of all over it.
- The duplicate check gives a clear 409. The sample also puts a unique index on the title, because
  two requests at the same moment can both pass the check; the index decides between them.
- Ownership is a policy, not an `if` in each endpoint, so every read and change asks the same
  question. Admin actions use a permission from `Features/Auth/Permissions.cs` with
  `.RequirePermission(...)`, never a role name.

The sample keeps its queries in a store class (`EfNoteStore`, behind `INoteStore`) instead of in the
service; for a first feature, the service can use `AppDbContext` directly as above.

The sample's service does more than this, each piece only where the project has it: a version
check so two edits cannot overwrite each other, and, where the project has them, the plan's quota,
the cache, events for real-time clients and webhooks, and messages. Read `NoteService.cs` for those.

The sample's service also uses the parts of this project that the guide leaves out:
events after each save for real-time clients and webhooks (`AppEvents.PublishAsync`),
an import that runs as a background job (`docs/background-work.md`),
each with its doc.

## 7. Tests

Tests start the whole API in memory against a real database in a container, and call it over
HTTP the way a client does.

In `tests/Acme.Notes.Api.IntegrationTests/NoteTests.cs` (add `global using Acme.Notes.Api.Features.Notes;`
to the tests' `GlobalUsings.cs` too, so they can read `NoteResponse`):

```csharp
public sealed class NoteTests(ApiFactory api)
{
    [Fact]
    public async Task A_created_note_can_be_read_back()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var client = alice.Client;

        var created = await client.PostAsJsonAsync("/v1/notes", new { title = "Shopping" }, TestContext.Current.CancellationToken);
        var read = await client.GetFromJsonAsync<NoteResponse>(created.Headers.Location, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("Shopping", read!.Title);
    }

    [Fact]
    public async Task A_title_that_is_too_long_answers_400()
    {
        var client = (await TestUsers.SignInNewUserAsync(api)).Client;

        var response = await client.PostAsJsonAsync("/v1/notes", new { title = new string('x', 201) }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Another_users_note_answers_404()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var bob = await TestUsers.SignInNewUserAsync(api);
        var created = await alice.Client.PostAsJsonAsync("/v1/notes", new { title = "Alice's secret" }, TestContext.Current.CancellationToken);

        var response = await bob.Client.GetAsync(created.Headers.Location, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
```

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
