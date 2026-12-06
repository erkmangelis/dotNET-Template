using System.Net;
using System.Net.Http.Json;
#if (UseAuth)
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
#endif

namespace MyProject.Api.IntegrationTests.Search;

/// <summary>
#if (UsePostgresSearch)
/// Search through the HTTP API. PostgreSQL search reads the search table as soon as a note is
/// saved; the tests still wait (<see cref="SearchAsync"/>), so they read the same for every engine.
#else
/// Search through the HTTP API. Meilisearch gets changes from the sync loop a moment after a note is
/// saved, so the tests wait for what they expect (<see cref="SearchAsync"/>).
#endif
/// Every test searches for words of its own, because tests share the database.
/// </summary>
public sealed class SearchTests(ApiFactory api)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A word no other test uses: letters only, which every tokenizer keeps as one word.</summary>
    internal static string Word() => string.Concat(Guid.NewGuid().ToString("N").Take(12).Select(digit => (char)('a' + Convert.ToInt32(digit.ToString(), 16))));

    [Fact]
    public async Task A_note_is_found_by_a_word_in_its_content()
    {
        using var client = await ClientAsync();
        var word = Word();
        var note = await CreateAsync(client, $"Meeting {Word()}", $"Talked about the {word} budget for next year.");

        var page = await SearchAsync(client, word, hits => hits.Count == 1);

        var hit = Assert.Single(page.Items);
        Assert.Equal(note.Id, hit.Id);
        Assert.Equal(note.Title, hit.Title);
        Assert.Contains($"<mark>{word}</mark>", hit.Snippet, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_snippet_escapes_html_in_the_content()
    {
        using var client = await ClientAsync();
        var word = Word();
        await CreateAsync(client, $"Html {Word()}", $"if a < b && c > d then {word}");

        var hit = Assert.Single((await SearchAsync(client, word, hits => hits.Count == 1)).Items);

        Assert.Contains("a &lt; b &amp;&amp; c &gt; d", hit.Snippet, StringComparison.Ordinal);
        Assert.Contains($"<mark>{word}</mark>", hit.Snippet, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_match_in_the_title_ranks_above_a_match_in_the_content()
    {
        using var client = await ClientAsync();
        var word = Word();
        var inContent = await CreateAsync(client, $"Other {Word()}", $"Mentions {word} once, in passing.");
        var inTitle = await CreateAsync(client, $"About {word}", "Nothing else to say.");

        var page = await SearchAsync(client, word, hits => hits.Count == 2);

        Assert.Equal([inTitle.Id, inContent.Id], page.Items.Select(hit => hit.Id));
    }

    [Fact]
    public async Task Changes_and_deletions_reach_search()
    {
        using var client = await ClientAsync();
        var before = Word();
        var after = Word();
        var note = await CreateAsync(client, $"Draft {Word()}", before);
        await SearchAsync(client, before, hits => hits.Count == 1);

        var updated = await client.PutAsJsonAsync($"/v1/notes/{note.Id}", new { title = note.Title, content = after, version = note.Version }, Token);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        await SearchAsync(client, after, hits => hits.Count == 1);
        await SearchAsync(client, before, hits => hits.Count == 0);

        var deleted = await client.DeleteAsync($"/v1/notes/{note.Id}", Token);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        await SearchAsync(client, after, hits => hits.Count == 0);
    }

    [Fact]
    public async Task An_empty_query_is_refused()
    {
        using var client = await ClientAsync();

        var response = await client.GetAsync("/v1/notes/search?q=", Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
#if (UseAuth)

    [Fact]
    public async Task Another_users_notes_are_never_found()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var bob = await TestUsers.SignInNewUserAsync(api);
        var word = Word();
        await CreateAsync(alice.Client, $"Alice {Word()}", word);
        var bobs = await CreateAsync(bob.Client, $"Bob {Word()}", word);

        var page = await SearchAsync(bob.Client, word, hits => hits.Count >= 1);

        Assert.Equal([bobs.Id], page.Items.Select(hit => hit.Id));
        alice.Client.Dispose();
        bob.Client.Dispose();
    }

    [Fact]
    public async Task A_rebuild_restores_rows_the_search_table_lost()
    {
        var admin = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        var word = Word();
        var note = await CreateAsync(admin.Client, $"Lost {Word()}", word);
        await SearchAsync(admin.Client, word, hits => hits.Count == 1);
        await using (var scope = api.Services.CreateAsyncScope())
        {
            // As if the indexer had failed after the note was saved.
            await scope.ServiceProvider.GetRequiredService<SearchDbContext>().Documents.Where(document => document.Id == note.Id).ExecuteDeleteAsync(Token);
        }
#if (UsePostgresSearch)

        Assert.Empty((await SearchAsync(admin.Client, word, _ => true)).Items);
#endif

        var rebuilt = await admin.Client.PostAsync("/v1/admin/search/rebuild", null, Token);

        Assert.Equal(HttpStatusCode.OK, rebuilt.StatusCode);
        Assert.True((await rebuilt.Content.ReadFromJsonAsync<SearchRebuildResult>(Token))!.Indexed >= 1);
        Assert.Equal(note.Id, Assert.Single((await SearchAsync(admin.Client, word, hits => hits.Count == 1)).Items).Id);
        admin.Client.Dispose();
    }

    [Fact]
    public async Task Only_admins_rebuild()
    {
        var user = await TestUsers.SignInNewUserAsync(api);

        var response = await user.Client.PostAsync("/v1/admin/search/rebuild", null, Token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        user.Client.Dispose();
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
            async () => (await (await alice.Client.GetInAsync(first.Id, $"/v1/notes/search?q={word}")).Content.ReadFromJsonAsync<PageSlice<NoteSearchHit>>(Token))!,
            page => page.Items.Count >= 1);

        Assert.Single(inFirst.Items);
        Assert.StartsWith("First", inFirst.Items[0].Title, StringComparison.Ordinal);
        alice.Client.Dispose();
    }
#endif

    internal static async Task<NoteResponse> CreateAsync(HttpClient client, string title, string content)
    {
        var response = await client.PostAsJsonAsync("/v1/notes", new { title, content }, Token);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<NoteResponse>(Token))!;
    }

    /// <summary>Searches until the hits satisfy <paramref name="done"/>.</summary>
    internal static Task<PageSlice<NoteSearchHit>> SearchAsync(HttpClient client, string query, Func<IReadOnlyList<NoteSearchHit>, bool> done) =>
        Eventually.HoldsAsync(
            async () =>
            {
                var response = await client.GetAsync($"/v1/notes/search?q={Uri.EscapeDataString(query)}", Token);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                return (await response.Content.ReadFromJsonAsync<PageSlice<NoteSearchHit>>(Token))!;
            },
            page => done(page.Items));

#if (UseAuth)
    private async Task<HttpClient> ClientAsync() => (await TestUsers.SignInNewUserAsync(api)).Client;
#else
    private Task<HttpClient> ClientAsync() => Task.FromResult(api.CreateClient());
#endif
}
