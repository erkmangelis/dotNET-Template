using System.Net;
using System.Net.Http.Json;
#if (UseAuth)
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
#endif

namespace MyProject.Api.IntegrationTests.Ai;

/// <summary>
/// Retrieval through the HTTP API, with <see cref="FakeEmbeddingGenerator"/> playing the embedding
/// model. Notes are embedded by the indexing loop a moment after they are saved, so the tests wait
/// for what they expect. Every test uses words of its own, because tests share the database.
/// </summary>
public sealed class RetrievalTests(ApiFactory api)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_note_is_found_by_a_text_like_it()
    {
        using var client = await ClientAsync();
        var word = Word();
        var note = await AiTests.CreateNoteAsync(client, $"Printers {Word()}", $"The office printer code is {word}. Ask facilities for toner.");
        await AiTests.CreateNoteAsync(client, $"Lunch {Word()}", "Pizza on Fridays.");

        var similar = await SimilarAsync(client, $"printer {word}", notes => notes.Count > 0 && notes[0].NoteId == note.Id);

        Assert.Equal(note.Title, similar[0].Title);
        Assert.Contains(word, similar[0].Text, StringComparison.Ordinal);
        Assert.True(similar[0].Similarity > 0);
    }

    [Fact]
    public async Task A_question_is_answered_from_the_notes_and_cites_them()
    {
        using var client = await ClientAsync();
        var word = Word();
        var note = await AiTests.CreateNoteAsync(client, $"Wifi {Word()}", $"The guest wifi password is {word}.");
        await SimilarAsync(client, word, notes => notes.Any(item => item.NoteId == note.Id));

        var response = await client.PostAsJsonAsync("/v1/ai/ask", new { question = $"What is the guest wifi password {word}?" }, Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var answer = (await response.Content.ReadFromJsonAsync<AiAskResponse>(Token))!;
        Assert.Equal(note.Id, answer.Sources[0].NoteId);
        Assert.Equal(1, answer.Sources[0].Number);
        // The fake repeats its prompt: the sources went to the model numbered and fenced as data.
        Assert.Contains($"<sources>\n[1] {note.Title}", answer.Answer, StringComparison.Ordinal);
        Assert.Equal(FakeChatClient.Model, answer.Usage.Model);
    }

    [Fact]
    public async Task Changes_and_deletions_reach_retrieval()
    {
        using var client = await ClientAsync();
        var before = Word();
        var after = Word();
        var note = await AiTests.CreateNoteAsync(client, $"Draft {Word()}", $"About {before}.");
        await SimilarAsync(client, before, notes => notes.Any(item => item.NoteId == note.Id && item.Text.Contains(before, StringComparison.Ordinal)));

        var updated = await client.PutAsJsonAsync($"/v1/notes/{note.Id}", new { title = note.Title, content = $"About {after}.", version = note.Version }, Token);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        await SimilarAsync(client, after, notes => notes.Any(item => item.NoteId == note.Id && item.Text.Contains(after, StringComparison.Ordinal)));

        var deleted = await client.DeleteAsync($"/v1/notes/{note.Id}", Token);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        await SimilarAsync(client, after, notes => notes.All(item => item.NoteId != note.Id));
    }

    [Fact]
    public async Task An_empty_query_is_refused()
    {
        using var client = await ClientAsync();

        var response = await client.GetAsync("/v1/notes/similar?q=", Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
#if (UseAuth)

    [Fact]
    public async Task Another_users_notes_are_never_found_or_used_in_answers()
    {
        using var alice = await ClientAsync();
        using var bob = await ClientAsync();
        var word = Word();
        var alices = await AiTests.CreateNoteAsync(alice, $"Alice {Word()}", $"Alice's secret is {word}.");
        await SimilarAsync(alice, word, notes => notes.Any(item => item.NoteId == alices.Id));

        var similar = (await bob.GetFromJsonAsync<List<SimilarNote>>($"/v1/notes/similar?q={word}", Token))!;
        var answer = (await (await bob.PostAsJsonAsync("/v1/ai/ask", new { question = $"What is the secret {word}?" }, Token)).Content.ReadFromJsonAsync<AiAskResponse>(Token))!;

        Assert.DoesNotContain(similar, item => item.NoteId == alices.Id);
        Assert.DoesNotContain(answer.Sources, source => source.NoteId == alices.Id);
    }

    [Fact]
    public async Task A_rebuild_restores_what_the_index_lost()
    {
        var admin = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        var word = Word();
        var note = await AiTests.CreateNoteAsync(admin.Client, $"Lost {Word()}", word);
        await SimilarAsync(admin.Client, word, notes => notes.Any(item => item.NoteId == note.Id));
        await using (var scope = api.Services.CreateAsyncScope())
        {
            // As if the indexer had failed after the note was saved.
            await scope.ServiceProvider.GetRequiredService<RetrievalDbContext>().Sources.Where(source => source.Id == note.Id).ExecuteDeleteAsync(Token);
        }

        var rebuilt = await admin.Client.PostAsync("/v1/admin/ai/index/rebuild", null, Token);

        Assert.Equal(HttpStatusCode.OK, rebuilt.StatusCode);
        await SimilarAsync(admin.Client, word, notes => notes.Any(item => item.NoteId == note.Id));
        var status = (await admin.Client.GetFromJsonAsync<RetrievalStatus>("/v1/admin/ai/index", Token))!;
        Assert.True(status.Notes >= 1 && status.Chunks >= 1);
        admin.Client.Dispose();
    }

    [Fact]
    public async Task Only_admins_rebuild_the_index()
    {
        using var client = await ClientAsync();

        var response = await client.PostAsync("/v1/admin/ai/index/rebuild", null, Token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
#endif
#if (UseTenancy)

    [Fact]
    public async Task Notes_of_another_organization_are_never_found()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var first = await alice.Client.CreateOrganizationAsync();
        var second = await alice.Client.CreateOrganizationAsync();
        var word = Word();
        await alice.Client.PostInAsync(first.Id, "/v1/notes", new { title = $"First {Word()}", content = word });
        await alice.Client.PostInAsync(second.Id, "/v1/notes", new { title = $"Second {Word()}", content = word });

        var inFirst = await Eventually.HoldsAsync(
            async () => (await (await alice.Client.GetInAsync(first.Id, $"/v1/notes/similar?q={word}")).Content.ReadFromJsonAsync<List<SimilarNote>>(Token))!,
            notes => notes.Count >= 1);

        Assert.All(inFirst, note => Assert.StartsWith("First", note.Title, StringComparison.Ordinal));
        alice.Client.Dispose();
    }
#endif

    /// <summary>A word no other test uses.</summary>
    private static string Word() => $"w{Guid.NewGuid():N}";

    /// <summary>Asks for similar notes until they satisfy <paramref name="done"/>.</summary>
    private static Task<List<SimilarNote>> SimilarAsync(HttpClient client, string text, Func<List<SimilarNote>, bool> done) =>
        Eventually.HoldsAsync(
            async () =>
            {
                var response = await client.GetAsync($"/v1/notes/similar?q={Uri.EscapeDataString(text)}", Token);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                return (await response.Content.ReadFromJsonAsync<List<SimilarNote>>(Token))!;
            },
            done);

#if (UseAuth)
    private async Task<HttpClient> ClientAsync() => (await TestUsers.SignInNewUserAsync(api)).Client;
#else
    private Task<HttpClient> ClientAsync() => Task.FromResult(api.CreateClient());
#endif
}
