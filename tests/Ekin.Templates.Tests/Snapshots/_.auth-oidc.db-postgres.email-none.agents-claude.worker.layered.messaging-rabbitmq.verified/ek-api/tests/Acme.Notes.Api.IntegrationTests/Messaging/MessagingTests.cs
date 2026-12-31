extern alias worker;

using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Wolverine.EntityFrameworkCore;

namespace Acme.Notes.Api.IntegrationTests.Messaging;

/// <summary>
/// Integration events through RabbitMQ, the transactional outbox and the follow-up saga. One class,
/// so its tests run one after another: one of them stops the broker.
/// </summary>
public sealed class MessagingTests(ApiFactory api) : IAsyncLifetime
{
    /// <summary>How long the tests' follow-up saga waits, set in <see cref="ApiFactory"/>.</summary>
    internal const int FollowUpAfterSeconds = 3;

    private HttpClient _client = null!;

    public async ValueTask InitializeAsync() => _client = (await TestUsers.SignInNewUserAsync(api)).Client;

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_note_nobody_comes_back_to_comes_due_for_a_follow_up()
    {
        var note = await CreateAsync();

        // NoteCreated went out through the broker and came back to start the saga, whose timer then ran out.
        await Eventually.HoldsAsync(() => Task.FromResult(IsDue(note.Id)), due => due);
    }

    [Fact]
    public async Task A_note_that_changes_in_time_needs_no_follow_up()
    {
        var note = await CreateAsync();
        var updated = await _client.PutAsJsonAsync($"/v1/notes/{note.Id}", new { title = $"Changed {Guid.NewGuid():N}", version = note.Version }, TestContext.Current.CancellationToken);
        updated.EnsureSuccessStatusCode();

        // A note created after it comes due first, so by then this one's timer has run out too.
        var later = await CreateAsync();
        await Eventually.HoldsAsync(() => Task.FromResult(IsDue(later.Id)), due => due);
        Assert.False(IsDue(note.Id));
    }

    [Fact]
    public async Task An_event_waits_in_the_outbox_while_the_broker_is_down()
    {
        await api.Broker.StopAsync(TestContext.Current.CancellationToken);
        NoteResponse note;
        try
        {
            // The API keeps working: the event is saved with the note and waits to be sent.
            note = await CreateAsync();
            await Task.Delay(TimeSpan.FromSeconds(FollowUpAfterSeconds + 1), TestContext.Current.CancellationToken);
            Assert.False(IsDue(note.Id));
        }
        finally
        {
            await api.Broker.StartAsync(TestContext.Current.CancellationToken);
        }

        // Once the broker is back, the outbox sends it and the saga runs as usual.
        await Eventually.HoldsAsync(() => Task.FromResult(IsDue(note.Id)), due => due);
    }

    [Fact]
    public async Task The_worker_sends_messages_through_the_outbox()
    {
        await using var workerApp = new WorkerTests.WorkerFactory(api, $"worker_{Guid.NewGuid():N}");
        await using var scope = workerApp.Services.CreateAsyncScope();
        var outbox = scope.ServiceProvider.GetRequiredService<IDbContextOutbox<AppDbContext>>();
        var id = Guid.NewGuid();

        await using (var transaction = await outbox.DbContext.Database.BeginTransactionAsync(TestContext.Current.CancellationToken))
        {
            await outbox.PublishAsync(new NoteCreated(id, Guid.NewGuid().ToString(), "From the worker", DateTimeOffset.UtcNow));
            await outbox.SaveChangesAndFlushMessagesAsync(TestContext.Current.CancellationToken);
        }

        // The worker only sends; the API received it and its saga ran as for its own notes.
        await Eventually.HoldsAsync(() => Task.FromResult(IsDue(id)), due => due);
    }

    private bool IsDue(Guid noteId) =>
        api.Logs.GetSnapshot().Any(record => record.Message == $"Note {noteId} is due a follow-up");

    private async Task<NoteResponse> CreateAsync()
    {
        var response = await _client.PostAsJsonAsync("/v1/notes", new { title = $"Messaging {Guid.NewGuid():N}" }, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<NoteResponse>(TestContext.Current.CancellationToken))!;
    }
}
