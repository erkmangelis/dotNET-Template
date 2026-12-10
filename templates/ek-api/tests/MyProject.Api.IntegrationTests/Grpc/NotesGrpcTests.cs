using Grpc.Core;
using Grpc.Health.V1;
using Grpc.Net.Client;
using V1 = MyProject.Api.Features.Grpc.V1;

namespace MyProject.Api.IntegrationTests.Grpc;

/// <summary>The gRPC service answers by the same rules as /v1/notes, with gRPC status codes.</summary>
public sealed class NotesGrpcTests(ApiFactory api) : IAsyncLifetime
{
    private GrpcChannel _channel = null!;
    private V1.Notes.NotesClient _notes = null!;
#if (UseAuth)
    private Metadata _caller = null!;

    public async ValueTask InitializeAsync()
    {
        _channel = OpenChannel();
        _notes = new V1.Notes.NotesClient(_channel);
        _caller = Bearer((await TestUsers.SignInNewUserAsync(api)).AccessToken);
    }
#else
    private readonly Metadata _caller = [];

    public ValueTask InitializeAsync()
    {
        _channel = OpenChannel();
        _notes = new V1.Notes.NotesClient(_channel);
        return ValueTask.CompletedTask;
    }
#endif

    public ValueTask DisposeAsync()
    {
        _channel.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_created_note_can_be_read_listed_and_exported()
    {
        var title = UniqueTitle();

        var created = await _notes.CreateNoteAsync(new V1.CreateNoteRequest { Title = title, Content = "Milk" }, _caller, cancellationToken: Token);
        var fetched = await _notes.GetNoteAsync(new V1.GetNoteRequest { Id = created.Id }, _caller, cancellationToken: Token);
        var page = await _notes.ListNotesAsync(new V1.ListNotesRequest { Filter = new V1.NoteFilter { Search = title } }, _caller, cancellationToken: Token);
        using var export = _notes.ExportNotes(new V1.NoteFilter { Search = title }, _caller, cancellationToken: Token);
        var exported = await export.ResponseStream.ReadAllAsync(Token).ToListAsync(Token);

        Assert.Equal(title, created.Title);
        Assert.Equal("Milk", created.Content);
        Assert.Equal(created, fetched);
        Assert.Equal([created.Id], page.Notes.Select(note => note.Id));
        Assert.Equal(1, page.TotalCount);
        Assert.Equal([created.Id], exported.Select(note => note.Id));
    }

    [Fact]
    public async Task Invalid_input_answers_invalid_argument()
    {
        var failure = await Assert.ThrowsAsync<RpcException>(async () =>
            await _notes.CreateNoteAsync(new V1.CreateNoteRequest { Title = "" }, _caller, cancellationToken: Token));

        Assert.Equal(StatusCode.InvalidArgument, failure.StatusCode);
    }

    [Fact]
    public async Task A_duplicate_title_answers_already_exists()
    {
        var title = UniqueTitle();
        await _notes.CreateNoteAsync(new V1.CreateNoteRequest { Title = title }, _caller, cancellationToken: Token);

        var failure = await Assert.ThrowsAsync<RpcException>(async () =>
            await _notes.CreateNoteAsync(new V1.CreateNoteRequest { Title = title }, _caller, cancellationToken: Token));

        Assert.Equal(StatusCode.AlreadyExists, failure.StatusCode);
    }

    [Fact]
    public async Task An_update_from_an_old_version_answers_aborted()
    {
        var created = await _notes.CreateNoteAsync(new V1.CreateNoteRequest { Title = UniqueTitle() }, _caller, cancellationToken: Token);
        await _notes.UpdateNoteAsync(new V1.UpdateNoteRequest { Id = created.Id, Title = UniqueTitle(), Version = created.Version }, _caller, cancellationToken: Token);

        var failure = await Assert.ThrowsAsync<RpcException>(async () =>
            await _notes.UpdateNoteAsync(new V1.UpdateNoteRequest { Id = created.Id, Title = UniqueTitle(), Version = created.Version }, _caller, cancellationToken: Token));

        Assert.Equal(StatusCode.Aborted, failure.StatusCode);
    }

    [Fact]
    public async Task A_deleted_note_is_not_found()
    {
        var created = await _notes.CreateNoteAsync(new V1.CreateNoteRequest { Title = UniqueTitle() }, _caller, cancellationToken: Token);

        await _notes.DeleteNoteAsync(new V1.DeleteNoteRequest { Id = created.Id, Version = created.Version }, _caller, cancellationToken: Token);
        var failure = await Assert.ThrowsAsync<RpcException>(async () =>
            await _notes.GetNoteAsync(new V1.GetNoteRequest { Id = created.Id }, _caller, cancellationToken: Token));

        Assert.Equal(StatusCode.NotFound, failure.StatusCode);
    }
#if (UseAuth)

    [Fact]
    public async Task Another_users_note_is_not_found()
    {
        var created = await _notes.CreateNoteAsync(new V1.CreateNoteRequest { Title = UniqueTitle() }, _caller, cancellationToken: Token);
        var bob = Bearer((await TestUsers.SignInNewUserAsync(api)).AccessToken);

        var failure = await Assert.ThrowsAsync<RpcException>(async () =>
            await _notes.GetNoteAsync(new V1.GetNoteRequest { Id = created.Id }, bob, cancellationToken: Token));

        Assert.Equal(StatusCode.NotFound, failure.StatusCode);
    }

    [Fact]
    public async Task A_call_without_a_token_answers_unauthenticated()
    {
        var failure = await Assert.ThrowsAsync<RpcException>(async () =>
            await _notes.ListNotesAsync(new V1.ListNotesRequest(), cancellationToken: Token));

        Assert.Equal(StatusCode.Unauthenticated, failure.StatusCode);
    }
#endif

    [Fact]
    public async Task The_health_service_answers_serving()
    {
        var health = new Health.HealthClient(_channel);

        var response = await health.CheckAsync(new HealthCheckRequest(), cancellationToken: Token);

        Assert.Equal(HealthCheckResponse.Types.ServingStatus.Serving, response.Status);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string UniqueTitle() => $"gRPC {Guid.NewGuid():N}";
#if (UseAuth)

    private static Metadata Bearer(string token) => new() { { "Authorization", $"Bearer {token}" } };
#endif

    /// <summary>A channel to the test server; its handler carries the calls in memory.</summary>
    private GrpcChannel OpenChannel() =>
        GrpcChannel.ForAddress(api.Server.BaseAddress, new GrpcChannelOptions { HttpHandler = api.Server.CreateHandler() });
}
