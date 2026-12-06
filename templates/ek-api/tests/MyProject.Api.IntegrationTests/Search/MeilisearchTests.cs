#if (UseAuth)
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
#endif

namespace MyProject.Api.IntegrationTests.Search;

/// <summary>What Meilisearch adds, and the sync loop that feeds it.</summary>
public sealed class MeilisearchTests(ApiFactory api)
{
#if (UseAuth)
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<HttpClient> ClientAsync() => (await TestUsers.SignInNewUserAsync(api)).Client;
#else
    private Task<HttpClient> ClientAsync() => Task.FromResult(api.CreateClient());
#endif

    [Fact]
    public async Task A_typo_still_finds_the_note()
    {
        using var client = await ClientAsync();
        var word = SearchTests.Word();
        var note = await SearchTests.CreateAsync(client, $"Typo {SearchTests.Word()}", word);
        var typo = word[..4] + (word[4] == 'a' ? 'b' : 'a') + word[5..];

        var page = await SearchTests.SearchAsync(client, typo, hits => hits.Count == 1);

        Assert.Equal(note.Id, page.Items[0].Id);
    }

    [Fact]
    public async Task A_word_is_found_while_it_is_still_being_typed()
    {
        using var client = await ClientAsync();
        var word = SearchTests.Word();
        var note = await SearchTests.CreateAsync(client, $"Prefix {SearchTests.Word()}", word);

        var page = await SearchTests.SearchAsync(client, word[..8], hits => hits.Count == 1);

        Assert.Equal(note.Id, page.Items[0].Id);
    }
#if (UseAuth)

    [Fact]
    public async Task Synced_rows_are_marked_done_and_deleted_rows_go()
    {
        using var client = await ClientAsync();
        var word = SearchTests.Word();
        var note = await SearchTests.CreateAsync(client, $"Synced {SearchTests.Word()}", word);
        await SearchTests.SearchAsync(client, word, hits => hits.Count == 1);

        await Eventually.HoldsAsync(() => StatusOfAsync(note.Id), status => status == "Succeeded");
        await client.DeleteAsync($"/v1/notes/{note.Id}", Token);
        await SearchTests.SearchAsync(client, word, hits => hits.Count == 0);
        await Eventually.HoldsAsync(() => StatusOfAsync(note.Id), status => status is null);
    }

    [Fact]
    public async Task A_reindex_swaps_in_an_index_with_every_row()
    {
        var admin = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        var word = SearchTests.Word();
        var note = await SearchTests.CreateAsync(admin.Client, $"Reindexed {SearchTests.Word()}", word);
        await SearchTests.SearchAsync(admin.Client, word, hits => hits.Count == 1);

        var reindexed = await admin.Client.PostAsync("/v1/admin/search/reindex", null, Token);

        Assert.Equal(HttpStatusCode.OK, reindexed.StatusCode);
        Assert.True(await reindexed.Content.ReadFromJsonAsync<int>(Token) >= 1);
        Assert.Equal(note.Id, (await SearchTests.SearchAsync(admin.Client, word, hits => hits.Count == 1)).Items[0].Id);
        var status = await admin.Client.GetFromJsonAsync<SearchStatus>("/v1/admin/search", Token);
        Assert.True(status!.IndexedDocuments >= 1);
        admin.Client.Dispose();
    }

    private async Task<string?> StatusOfAsync(Guid id)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var document = await scope.ServiceProvider.GetRequiredService<SearchDbContext>().Documents.AsNoTracking().FirstOrDefaultAsync(document => document.Id == id, Token);
        return document?.Status.ToString();
    }
#endif
}
