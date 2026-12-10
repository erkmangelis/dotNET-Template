using System.Net.Http.Json;
using System.Text.Json;

namespace MyProject.Api.IntegrationTests.GraphQL;

/// <summary>GraphQL reads and writes notes by the same rules as /v1/notes.</summary>
public sealed class GraphQLTests(ApiFactory api) : IAsyncLifetime
{
    private const string Create = "mutation($title: String!) { createNote(input: { title: $title, content: \"Milk\" }) { id title version } }";

    private HttpClient _client = null!;

#if (UseAuth)
    public async ValueTask InitializeAsync() => _client = (await TestUsers.SignInNewUserAsync(api)).Client;
#else
    public ValueTask InitializeAsync()
    {
        _client = api.CreateClient();
        return ValueTask.CompletedTask;
    }
#endif

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_created_note_can_be_read_and_found_by_a_filter()
    {
        var title = UniqueTitle();

        var created = Data(await PostAsync(_client, Create, new { title })).GetProperty("createNote");
        var id = created.GetProperty("id").GetString();
        var one = Data(await PostAsync(_client, "query($id: UUID!) { note(id: $id) { title content } }", new { id }));
        var page = Data(await PostAsync(
            _client,
            "query($title: String!) { notes(where: { title: { eq: $title } }, order: [{ createdAt: DESC }]) { totalCount nodes { id } } }",
            new { title }));

        Assert.Equal(title, created.GetProperty("title").GetString());
        Assert.Equal("Milk", one.GetProperty("note").GetProperty("content").GetString());
        Assert.Equal(1, page.GetProperty("notes").GetProperty("totalCount").GetInt32());
        Assert.Equal(id, page.GetProperty("notes").GetProperty("nodes")[0].GetProperty("id").GetString());
    }

    [Fact]
    public async Task A_duplicate_title_answers_an_error_with_its_code()
    {
        var title = UniqueTitle();
        await PostAsync(_client, Create, new { title });

        var response = await PostAsync(_client, Create, new { title });

        Assert.Equal("NOTE_DUPLICATE_TITLE", ErrorCode(response));
    }

    [Fact]
    public async Task Invalid_input_answers_an_error_with_its_code()
    {
        var response = await PostAsync(_client, Create, new { title = "" });

        Assert.Equal("NOTE_INVALID", ErrorCode(response));
    }

    [Fact]
    public async Task An_update_from_an_old_version_answers_stale()
    {
        var created = Data(await PostAsync(_client, Create, new { title = UniqueTitle() })).GetProperty("createNote");
        const string Update = "mutation($id: UUID!, $title: String!, $version: Long) { updateNote(input: { id: $id, title: $title, version: $version }) { version } }";
        var id = created.GetProperty("id").GetString();
        var version = created.GetProperty("version").GetInt64();
        Data(await PostAsync(_client, Update, new { id, title = UniqueTitle(), version }));

        var response = await PostAsync(_client, Update, new { id, title = UniqueTitle(), version });

        Assert.Equal("NOTE_STALE", ErrorCode(response));
    }

    [Fact]
    public async Task Owner_and_organization_columns_are_not_in_the_schema()
    {
#if (UseAuth)
        var response = await PostAsync(_client, "{ notes { nodes { ownerId deletedAt } } }", new { });
#else
        var response = await PostAsync(_client, "{ notes { nodes { deletedAt } } }", new { });
#endif

        Assert.False(response.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object);
        Assert.NotEqual(0, response.GetProperty("errors").GetArrayLength());
    }

    [Fact]
    public async Task Introspection_is_refused_outside_development()
    {
        var response = await PostAsync(_client, "{ __schema { types { name } } }", new { });

        Assert.True(response.TryGetProperty("errors", out _));
    }
#if (UseAuth)

    [Fact]
    public async Task Another_users_note_is_null_and_not_listed()
    {
        var title = UniqueTitle();
        var id = Data(await PostAsync(_client, Create, new { title })).GetProperty("createNote").GetProperty("id").GetString();
        var bob = (await TestUsers.SignInNewUserAsync(api)).Client;

        var one = Data(await PostAsync(bob, "query($id: UUID!) { note(id: $id) { id } }", new { id }));
        var page = Data(await PostAsync(bob, "query($title: String!) { notes(where: { title: { eq: $title } }) { totalCount } }", new { title }));

        Assert.Equal(JsonValueKind.Null, one.GetProperty("note").ValueKind);
        Assert.Equal(0, page.GetProperty("notes").GetProperty("totalCount").GetInt32());
        bob.Dispose();
    }

    [Fact]
    public async Task A_query_without_a_token_is_not_authorized()
    {
        using var anonymous = api.CreateClient();

        var response = await PostAsync(anonymous, "{ notes { totalCount } }", new { });

        Assert.StartsWith("AUTH_", ErrorCode(response), StringComparison.Ordinal);
    }
#endif

    private static async Task<JsonElement> PostAsync(HttpClient client, string query, object variables)
    {
        using var response = await client.PostAsJsonAsync("/graphql", new { query, variables }, TestContext.Current.CancellationToken);
        return await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
    }

    private static JsonElement Data(JsonElement response) =>
        response.TryGetProperty("errors", out var errors)
            ? throw new InvalidOperationException($"GraphQL errors: {errors}")
            : response.GetProperty("data");

    private static string? ErrorCode(JsonElement response) =>
        response.GetProperty("errors")[0].GetProperty("extensions").GetProperty("code").GetString();

    private static string UniqueTitle() => $"GraphQL {Guid.NewGuid():N}";
}
