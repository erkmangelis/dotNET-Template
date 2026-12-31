namespace MyProject.Api.IntegrationTests.Search;

/// <summary>What PostgreSQL's websearch_to_tsquery reads from a search box.</summary>
public sealed class PostgresSearchTests(ApiFactory api)
{
#if (UseAuth)
    private async Task<HttpClient> ClientAsync() => (await TestUsers.SignInNewUserAsync(api)).Client;
#else
    private Task<HttpClient> ClientAsync() => Task.FromResult(api.CreateClient());
#endif

    [Fact]
    public async Task A_minus_leaves_out_notes_with_that_word()
    {
        using var client = await ClientAsync();
        var shared = SearchTests.Word();
        var unwanted = SearchTests.Word();
        var kept = await SearchTests.CreateAsync(client, $"Kept {SearchTests.Word()}", shared);
        await SearchTests.CreateAsync(client, $"Dropped {SearchTests.Word()}", $"{shared} {unwanted}");
        // Both notes are in the index first: with messaging it is filled after the commit, not in the request.
        await SearchTests.SearchAsync(client, shared, hits => hits.Count == 2);

        var page = await SearchTests.SearchAsync(client, $"{shared} -{unwanted}", _ => true);

        Assert.Equal([kept.Id], page.Items.Select(hit => hit.Id));
    }

    [Fact]
    public async Task A_quoted_phrase_matches_the_words_together()
    {
        using var client = await ClientAsync();
        var (first, second) = (SearchTests.Word(), SearchTests.Word());
        var together = await SearchTests.CreateAsync(client, $"Together {SearchTests.Word()}", $"{first} {second}");
        await SearchTests.CreateAsync(client, $"Apart {SearchTests.Word()}", $"{second} and then {first}");
        await SearchTests.SearchAsync(client, first, hits => hits.Count == 2);

        var page = await SearchTests.SearchAsync(client, $"\"{first} {second}\"", _ => true);

        Assert.Equal([together.Id], page.Items.Select(hit => hit.Id));
    }

    [Fact]
    public async Task Odd_input_finds_nothing_instead_of_failing()
    {
        using var client = await ClientAsync();

        var page = await SearchTests.SearchAsync(client, "& | ! ( ) :*", _ => true);

        Assert.Empty(page.Items);
    }
}
