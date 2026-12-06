
namespace Acme.Notes.Api.IntegrationTests.Search;

/// <summary>What Meilisearch adds, and the sync loop that feeds it.</summary>
public sealed class MeilisearchTests(ApiFactory api)
{
    private Task<HttpClient> ClientAsync() => Task.FromResult(api.CreateClient());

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
}
