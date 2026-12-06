using System.Net;
using System.Net.Http.Json;
#if (UseTenancy)
using Microsoft.Extensions.DependencyInjection;
#endif

namespace MyProject.Api.IntegrationTests.Checklists;

/// <summary>Checklists through the HTTP API, stored as Marten documents in PostgreSQL.</summary>
public sealed class ChecklistTests(ApiFactory api)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_checklist_keeps_its_nested_items_and_tags()
    {
        using var client = await ClientAsync();

        var created = await CreateAsync(client, "Trip", ["Passport", "Charger"], [" Travel ", "travel", "Summer"]);
        var read = await client.GetFromJsonAsync<ChecklistResponse>($"/v1/checklists/{created.Id}", Token);

        Assert.Equal(["Passport", "Charger"], read!.Items.Select(item => item.Text));
        Assert.All(read.Items, item => Assert.False(item.Done));
        Assert.Equal(["travel", "summer"], read.Tags);
        Assert.Equal(created.Version, read.Version);
    }

    [Fact]
    public async Task Checklists_are_found_by_tag_and_by_open_items()
    {
        using var client = await ClientAsync();
        var tag = $"tag{Guid.NewGuid():N}";
        var open = await CreateAsync(client, "Open", ["Still to do"], [tag]);
        var finished = await CreateAsync(client, "Finished", ["Done already"], [tag]);
        await client.PutAsJsonAsync(
            $"/v1/checklists/{finished.Id}",
            new { title = "Finished", items = new[] { new { text = "Done already", done = true } }, tags = new[] { tag }, version = finished.Version },
            Token);
        await CreateAsync(client, "Untagged", ["Something"], []);

        var tagged = await client.GetFromJsonAsync<List<ChecklistResponse>>($"/v1/checklists?tag={tag.ToUpperInvariant()}", Token);
        var stillOpen = await client.GetFromJsonAsync<List<ChecklistResponse>>($"/v1/checklists?tag={tag}&open=true", Token);

        Assert.Equal([finished.Id, open.Id], tagged!.Select(checklist => checklist.Id));
        Assert.Equal([open.Id], stillOpen!.Select(checklist => checklist.Id));
    }

    [Fact]
    public async Task A_change_with_an_old_version_answers_409()
    {
        using var client = await ClientAsync();
        var checklist = await CreateAsync(client, "Groceries", ["Milk"], []);
        var first = await client.PutAsJsonAsync(
            $"/v1/checklists/{checklist.Id}",
            new { title = "Groceries", items = new[] { new { text = "Milk", done = true } }, version = checklist.Version },
            Token);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var updated = (await first.Content.ReadFromJsonAsync<ChecklistResponse>(Token))!;
        Assert.NotEqual(checklist.Version, updated.Version);

        var stale = await client.PutAsJsonAsync(
            $"/v1/checklists/{checklist.Id}",
            new { title = "Groceries", items = new[] { new { text = "Bread", done = false } }, version = checklist.Version },
            Token);

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
    }

    [Fact]
    public async Task A_deleted_checklist_is_gone()
    {
        using var client = await ClientAsync();
        var checklist = await CreateAsync(client, "Old", [], []);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/v1/checklists/{checklist.Id}", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/v1/checklists/{checklist.Id}", Token)).StatusCode);
    }

    [Fact]
    public async Task A_checklist_without_a_title_is_refused()
    {
        using var client = await ClientAsync();

        var response = await client.PostAsJsonAsync("/v1/checklists", new { title = "" }, Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
#if (UseAuth)

    [Fact]
    public async Task Another_users_checklists_are_not_found()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var bob = await TestUsers.SignInNewUserAsync(api);
        var checklist = await CreateAsync(alice.Client, "Private", ["Secret"], []);

        Assert.Equal(HttpStatusCode.NotFound, (await bob.Client.GetAsync($"/v1/checklists/{checklist.Id}", Token)).StatusCode);
        Assert.DoesNotContain((await bob.Client.GetFromJsonAsync<List<ChecklistResponse>>("/v1/checklists", Token))!, item => item.Id == checklist.Id);
        alice.Client.Dispose();
        bob.Client.Dispose();
    }
#endif
#if (UseTenancy)

    [Fact]
    public async Task Checklists_of_another_organization_are_not_found()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var first = await alice.Client.CreateOrganizationAsync();
        var second = await alice.Client.CreateOrganizationAsync();
        var created = await alice.Client.PostInAsync(first.Id, "/v1/checklists", new { title = "First" });
        var checklist = (await created.Content.ReadFromJsonAsync<ChecklistResponse>(Token))!;

        var direct = await alice.Client.GetInAsync(second.Id, $"/v1/checklists/{checklist.Id}");
        var listed = await (await alice.Client.GetInAsync(second.Id, "/v1/checklists")).Content.ReadFromJsonAsync<List<ChecklistResponse>>(Token);

        Assert.Equal(HttpStatusCode.NotFound, direct.StatusCode);
        Assert.Empty(listed!);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task Erasing_an_organization_removes_its_checklists_and_no_others()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var doomed = await alice.Client.CreateOrganizationAsync();
        var kept = await alice.Client.CreateOrganizationAsync();
        await alice.Client.PostInAsync(doomed.Id, "/v1/checklists", new { title = "Doomed" });
        await alice.Client.PostInAsync(kept.Id, "/v1/checklists", new { title = "Kept" });

        await using (var scope = api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetServices<IOrganizationData>().OfType<ChecklistData>().Single().EraseAsync(doomed.Id, Token);
        }

        var inDoomed = await (await alice.Client.GetInAsync(doomed.Id, "/v1/checklists")).Content.ReadFromJsonAsync<List<ChecklistResponse>>(Token);
        var inKept = await (await alice.Client.GetInAsync(kept.Id, "/v1/checklists")).Content.ReadFromJsonAsync<List<ChecklistResponse>>(Token);
        Assert.Empty(inDoomed!);
        Assert.Equal(["Kept"], inKept!.Select(checklist => checklist.Title));
        alice.Client.Dispose();
    }
#endif

    private static async Task<ChecklistResponse> CreateAsync(HttpClient client, string title, string[] items, string[] tags)
    {
        var response = await client.PostAsJsonAsync("/v1/checklists", new { title, items = items.Select(text => new { text }), tags }, Token);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ChecklistResponse>(Token))!;
    }

#if (UseAuth)
    private async Task<HttpClient> ClientAsync() => (await TestUsers.SignInNewUserAsync(api)).Client;
#else
    private Task<HttpClient> ClientAsync() => Task.FromResult(api.CreateClient());
#endif
}
