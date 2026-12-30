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

Why: the table is what clients and tests are written against. Changing it later breaks clients.

## 2. The entity

`src/Acme.Notes.Api/Features/Notes/Note.cs`. A feature keeps its files in one folder, so you can
find, change or delete it as a whole. Every file in it starts with
`namespace Acme.Notes.Api.Features.Notes;`, and `src/Acme.Notes.Api/GlobalUsings.cs` gets
`global using Acme.Notes.Api.Features.Notes;`, so the rest of the project sees the feature. The
project's own namespaces are imported there rather than in each file; other usings (such as
`System.ComponentModel.DataAnnotations`) go at the top of the file that needs them.

```csharp
internal sealed class Note : IRecordMetadata, ISoftDeletable
{
    public const int TitleMaxLength = 200;

    public Guid Id { get; init; }

    public required string Title { get; set; }

    public string? Content { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }
}
```

Why each part:

- `internal`: nothing outside the API uses the entity. Clients get response records (step 4).
- `IRecordMetadata` and `ISoftDeletable`: every entity carries the same times and is deleted the same
  way. Without a database the store fills them in (the sample's `InMemoryNoteStore` does); with one,
  the project does it on save.
- `TitleMaxLength`: one number used by the database column and the request check, so they agree.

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
  its id or its dates.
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
        services.AddSingleton<INoteStore, InMemoryNoteStore>();
        services.AddScoped<NoteService>();
        return services;
    }

    public static RouteGroupBuilder MapNoteEndpoints(this IEndpointRouteBuilder routes)
    {
        var notes = routes.MapGroup("/notes").WithTags("Notes");
        notes.MapPost("/", CreateAsync).WithName("CreateNote").WithSummary("Create a note");
        notes.MapGet("/{id:guid}", GetAsync).WithName("GetNote").WithSummary("Get a note");
        return notes;
    }

    private static async Task<Results<Created<NoteResponse>, ProblemHttpResult>> CreateAsync(
        CreateNoteRequest request, NoteService notes, HttpContext http, CancellationToken cancellationToken)
    {
        var note = await notes.CreateAsync(request.Title, request.Content, cancellationToken);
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
        Guid id, NoteService notes, CancellationToken cancellationToken) =>
        await notes.FindAsync(id, cancellationToken) is { } note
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
- The endpoint only turns HTTP into a call and the result back into HTTP. The rules sit in a
  service (step 6), so a job or another API style can use them too.

## 6. The rules, in one place

`src/Acme.Notes.Api/Features/Notes/NoteService.cs` holds what a note may do:

```csharp
internal sealed class NoteService(INoteStore store, TimeProvider time)
{
    public async Task<Note?> CreateAsync(string title, string? content, CancellationToken cancellationToken)
    {
        var note = new Note
        {
            Id = Guid.CreateVersion7(time.GetUtcNow()),
            Title = title.Trim(),
            Content = content,
        };

        return await store.TryAddAsync(note, cancellationToken) ? note : null;
    }

    public Task<Note?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        store.FindAsync(id, cancellationToken);
}
```

Why:

- `TimeProvider` instead of `DateTime.Now`: tests can set the clock (analyzer EK0001 enforces it).
- Version 7 ids start with the time, so new rows go at the end of the index instead of all over it.

The sample's service does more than this, each piece only where the project has it: a version
check so two edits cannot overwrite each other, and, where the project has them, the plan's quota,
the cache, events for real-time clients and webhooks, and messages. Read `NoteService.cs` for those.

## 7. Tests

Tests start the whole API in memory and call it over HTTP the way a client does.

In `tests/Acme.Notes.Api.IntegrationTests/NoteTests.cs` (add `global using Acme.Notes.Api.Features.Notes;`
to the tests' `GlobalUsings.cs` too, so they can read `NoteResponse`):

```csharp
public sealed class NoteTests(ApiFactory api)
{
    [Fact]
    public async Task A_created_note_can_be_read_back()
    {
        using var client = api.CreateClient();

        var created = await client.PostAsJsonAsync("/v1/notes", new { title = "Shopping" }, TestContext.Current.CancellationToken);
        var read = await client.GetFromJsonAsync<NoteResponse>(created.Headers.Location, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("Shopping", read!.Title);
    }

    [Fact]
    public async Task A_title_that_is_too_long_answers_400()
    {
        using var client = api.CreateClient();

        var response = await client.PostAsJsonAsync("/v1/notes", new { title = new string('x', 201) }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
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
