using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MyProject.Api.IntegrationTests.Tenancy;

/// <summary>
/// One organization's data must never reach another, through any path: queries, the cache, jobs,
/// files, or code that forgot to name an organization. The same user in two organizations is the
/// sharpest test, because owner checks alone would let it through.
/// </summary>
public sealed class TenantIsolationTests(ApiFactory api)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_note_in_one_organization_is_invisible_from_another()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var first = await alice.Client.CreateOrganizationAsync();
        var second = await alice.Client.CreateOrganizationAsync();
        var created = await alice.Client.PostInAsync(first.Id, "/v1/notes", new { title = "Plans" });
        var note = (await created.Content.ReadFromJsonAsync<NoteResponse>(Token))!;

        var fromSecond = await alice.Client.GetInAsync(second.Id, $"/v1/notes/{note.Id}");
        var listedInSecond = await (await alice.Client.GetInAsync(second.Id, "/v1/notes")).Content.ReadFromJsonAsync<PagedResult<NoteResponse>>(Token);
        var fromFirst = await alice.Client.GetInAsync(first.Id, $"/v1/notes/{note.Id}");

        Assert.Equal(HttpStatusCode.NotFound, fromSecond.StatusCode);
        Assert.Empty(listedInSecond!.Items);
        Assert.Equal(HttpStatusCode.OK, fromFirst.StatusCode);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task A_note_cannot_be_changed_or_deleted_from_another_organization()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var first = await alice.Client.CreateOrganizationAsync();
        var second = await alice.Client.CreateOrganizationAsync();
        var note = (await (await alice.Client.PostInAsync(first.Id, "/v1/notes", new { title = "Budget" })).Content.ReadFromJsonAsync<NoteResponse>(Token))!;

        var updated = await alice.Client.SendInAsync(second.Id, HttpMethod.Put, $"/v1/notes/{note.Id}", new { title = "Hijacked" });
        var deleted = await alice.Client.SendInAsync(second.Id, HttpMethod.Delete, $"/v1/notes/{note.Id}");

        Assert.Equal(HttpStatusCode.NotFound, updated.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, deleted.StatusCode);
        var kept = await alice.Client.GetInAsync(first.Id, $"/v1/notes/{note.Id}");
        Assert.Equal("Budget", (await kept.Content.ReadFromJsonAsync<NoteResponse>(Token))!.Title);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task Each_organization_has_its_own_titles()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var first = await alice.Client.CreateOrganizationAsync();
        var second = await alice.Client.CreateOrganizationAsync();

        var inFirst = await alice.Client.PostInAsync(first.Id, "/v1/notes", new { title = "Roadmap" });
        var inSecond = await alice.Client.PostInAsync(second.Id, "/v1/notes", new { title = "Roadmap" });

        Assert.Equal(HttpStatusCode.Created, inFirst.StatusCode);
        Assert.Equal(HttpStatusCode.Created, inSecond.StatusCode);
        alice.Client.Dispose();
    }
#if (UseCache)

    [Fact]
    public async Task A_cached_note_is_not_served_to_another_organization()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var first = await alice.Client.CreateOrganizationAsync();
        var second = await alice.Client.CreateOrganizationAsync();
        var note = (await (await alice.Client.PostInAsync(first.Id, "/v1/notes", new { title = "Cached" })).Content.ReadFromJsonAsync<NoteResponse>(Token))!;

        // The first read puts the note in the cache, which sits in front of the tenant filter.
        Assert.Equal(HttpStatusCode.OK, (await alice.Client.GetInAsync(first.Id, $"/v1/notes/{note.Id}")).StatusCode);
        var fromSecond = await alice.Client.GetInAsync(second.Id, $"/v1/notes/{note.Id}");

        Assert.Equal(HttpStatusCode.NotFound, fromSecond.StatusCode);
        alice.Client.Dispose();
    }
#endif
#if (UseJobs)

    [Fact]
    public async Task An_import_lands_in_the_organization_that_queued_it()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();
        var title = $"Imported {Guid.NewGuid():N}";

        var queued = await alice.Client.PostInAsync(organization.Id, "/v1/notes/imports", new { notes = new[] { new { title } } });

        Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        await Eventually.HoldsAsync(
            async () => (await (await alice.Client.GetInAsync(organization.Id, $"/v1/notes?search={title}")).Content.ReadFromJsonAsync<PagedResult<NoteResponse>>(Token))!.Items,
            notes => notes.Count == 1);
        var personal = await alice.Client.GetFromJsonAsync<PagedResult<NoteResponse>>($"/v1/notes?search={title}", Token);
        Assert.Empty(personal!.Items);
        alice.Client.Dispose();
    }
#endif
#if (UseStorage)

    [Fact]
    public async Task A_file_in_one_organization_is_invisible_from_another()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var other = await alice.Client.CreateOrganizationAsync();
        // Uploaded with no organization named: it goes to the personal one.
        var file = await TestFiles.UploadOkAsync(alice.Client, TestFiles.Png(), "private.png");

        var record = await alice.Client.GetInAsync(other.Id, $"/v1/files/{file.Id}");
        var content = await alice.Client.GetInAsync(other.Id, $"/v1/files/{file.Id}/content");
        var listed = await (await alice.Client.GetInAsync(other.Id, "/v1/files")).Content.ReadFromJsonAsync<PagedResult<FileResponse>>(Token);

        Assert.Equal(HttpStatusCode.NotFound, record.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, content.StatusCode);
        Assert.DoesNotContain(listed!.Items, item => item.Id == file.Id);
        Assert.Equal(HttpStatusCode.OK, (await alice.Client.GetAsync($"/v1/files/{file.Id}", Token)).StatusCode);
        alice.Client.Dispose();
    }
#endif

    [Fact]
    public async Task Work_that_names_no_organization_reads_nothing()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        (await alice.Client.PostAsJsonAsync("/v1/notes", new { title = "Somewhere" }, Token)).EnsureSuccessStatusCode();

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // Notes exist, but a scope with no organization sees none of them: forgetting fails closed.
        Assert.False(await db.Notes.AnyAsync(Token));
        Assert.True(await db.Notes.IgnoreQueryFilters([TenantFilter.Name]).AnyAsync(Token));
    }

    [Fact]
    public async Task A_row_of_another_organization_never_saves()
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.ForOrganization(Guid.NewGuid()).GetRequiredService<AppDbContext>();
        db.Notes.Add(new Note { Id = Guid.CreateVersion7(), OrganizationId = Guid.NewGuid(), OwnerId = "someone", Title = "Smuggled" });

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(Token));
    }

    [Fact]
    public async Task A_new_row_needs_an_organization()
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Notes.Add(new Note { Id = Guid.CreateVersion7(), OwnerId = "someone", Title = "Homeless" });

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(Token));
    }

    [Fact]
    public async Task Every_tenant_owned_entity_has_the_tenant_filter()
    {
        await using var scope = api.Services.CreateAsyncScope();
        var model = scope.ServiceProvider.GetRequiredService<AppDbContext>().Model;

        var owned = model.GetEntityTypes().Where(entity => typeof(ITenantOwned).IsAssignableFrom(entity.ClrType)).ToList();

        Assert.NotEmpty(owned);
        Assert.All(owned, entity => Assert.NotNull(entity.FindDeclaredQueryFilter(TenantFilter.Name)));
    }
}
