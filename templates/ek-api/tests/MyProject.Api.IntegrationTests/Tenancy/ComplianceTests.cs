using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MyProject.Api.IntegrationTests.Tenancy;

/// <summary>
/// Owners take their organization's data with them or delete it, and every user does the same with
/// their account. Deletion waits for the grace period, can be cancelled until then, and leaves nothing
/// of the organization or account behind once it runs.
/// </summary>
public sealed class ComplianceTests(ApiFactory api)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Owners_export_their_organization_and_members_cannot()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var bob = await TestUsers.SignInNewUserAsync(api);
        var carol = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();
        (await bob.Client.AcceptAsync(await alice.Client.InviteAsync(organization.Id, bob.Email, OrganizationRoles.Admin))).EnsureSuccessStatusCode();
#if (UseNotes)
        var note = (await (await alice.Client.PostInAsync(organization.Id, "/v1/notes", new { title = "Exported" })).Content.ReadFromJsonAsync<NoteResponse>(Token))!;
        var other = await alice.Client.CreateOrganizationAsync();
        (await alice.Client.PostInAsync(other.Id, "/v1/notes", new { title = "Not in this export" })).EnsureSuccessStatusCode();
#endif

        var exported = await alice.Client.GetAsync($"/v1/organizations/{organization.Id}/export", Token);
        var asAdmin = await bob.Client.GetAsync($"/v1/organizations/{organization.Id}/export", Token);
        var asOutsider = await carol.Client.GetAsync($"/v1/organizations/{organization.Id}/export", Token);

        Assert.Equal(HttpStatusCode.OK, exported.StatusCode);
        Assert.Equal("application/zip", exported.Content.Headers.ContentType?.MediaType);
        using var archive = await ReadArchiveAsync(exported);
        using var details = await JsonAsync(archive, "organization.json");
        Assert.Equal(organization.Id, details.RootElement.GetProperty("id").GetGuid());
        Assert.Equal(2, details.RootElement.GetProperty("members").GetArrayLength());
#if (UseNotes)
        using var notes = await JsonAsync(archive, "data/Note.json");
        var exportedNote = Assert.Single(notes.RootElement.EnumerateArray());
        Assert.Equal("Exported", exportedNote.GetProperty("title").GetString());
        using var audit = await JsonAsync(archive, "audit.json");
        Assert.Contains(audit.RootElement.EnumerateArray(), entry => entry.GetProperty("entityId").GetString() == note.Id.ToString());
#endif
        Assert.Equal(HttpStatusCode.Forbidden, asAdmin.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, asOutsider.StatusCode);
        alice.Client.Dispose();
        bob.Client.Dispose();
        carol.Client.Dispose();
    }
#if (UseStorage)

    [Fact]
    public async Task An_organization_export_carries_its_files()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organizationId = await alice.Client.PersonalOrganizationIdAsync();
        var file = await TestFiles.UploadOkAsync(alice.Client, TestFiles.Png(), "photo.png");

        var exported = await alice.Client.GetAsync($"/v1/organizations/{organizationId}/export", Token);

        using var archive = await ReadArchiveAsync(exported);
        Assert.NotNull(archive.GetEntry($"files/{file.Id:N}"));
        alice.Client.Dispose();
    }
#endif

    [Fact]
    public async Task A_deleted_organization_waits_for_the_grace_period_and_can_be_cancelled()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();

        var deleted = await alice.Client.DeleteAsync($"/v1/organizations/{organization.Id}", Token);
        var scheduled = (await deleted.Content.ReadFromJsonAsync<DeletionResponse>(Token))!;
#if (UseNotes)
        var whilePending = await alice.Client.GetInAsync(organization.Id, "/v1/notes");
#endif
        await RunDueDeletionsAsync();
        var beforeDue = await alice.Client.GetAsync($"/v1/organizations/{organization.Id}", Token);
        var cancelled = await alice.Client.DeleteAsync($"/v1/organizations/{organization.Id}/deletion", Token);
#if (UseNotes)
        var afterCancel = await alice.Client.GetInAsync(organization.Id, "/v1/notes");
#endif

        Assert.Equal(HttpStatusCode.Accepted, deleted.StatusCode);
        Assert.True(scheduled.ScheduledFor > DateTimeOffset.UtcNow.AddDays(29));
#if (UseNotes)
        Assert.Equal(HttpStatusCode.Conflict, whilePending.StatusCode);
#endif
        Assert.Equal(HttpStatusCode.OK, beforeDue.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
#if (UseNotes)
        Assert.Equal(HttpStatusCode.OK, afterCancel.StatusCode);
#endif
        alice.Client.Dispose();
    }

    [Fact]
    public async Task An_erased_organization_leaves_only_a_record_that_it_was_deleted()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();
#if (UseNotes)
        var note = (await (await alice.Client.PostInAsync(organization.Id, "/v1/notes", new { title = "Erased" })).Content.ReadFromJsonAsync<NoteResponse>(Token))!;
        (await alice.Client.SendInAsync(organization.Id, HttpMethod.Delete, $"/v1/notes/{note.Id}")).EnsureSuccessStatusCode();
#endif
        (await alice.Client.DeleteAsync($"/v1/organizations/{organization.Id}", Token)).EnsureSuccessStatusCode();

        await MakeDueAsync(organization.Id);
        await RunDueDeletionsAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await alice.Client.GetAsync($"/v1/organizations/{organization.Id}", Token)).StatusCode);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
#if (UseNotes)
        Assert.False(await db.Notes.IgnoreQueryFilters().AnyAsync(row => row.Id == note.Id, Token));
#endif
        var history = await db.AuditEntries.Where(entry => entry.OrganizationId == organization.Id).ToListAsync(Token);
        var tombstone = Assert.Single(history);
        Assert.Equal(("Organization", AuditAction.Deleted, "{}"), (tombstone.EntityType, tombstone.Action, tombstone.Changes));
        alice.Client.Dispose();
    }

    [Fact]
    public async Task Only_owners_delete_an_organization_and_never_a_personal_one()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var bob = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();
        (await bob.Client.AcceptAsync(await alice.Client.InviteAsync(organization.Id, bob.Email, OrganizationRoles.Admin))).EnsureSuccessStatusCode();

        var asAdmin = await bob.Client.DeleteAsync($"/v1/organizations/{organization.Id}", Token);
        var personal = await alice.Client.DeleteAsync($"/v1/organizations/{await alice.Client.PersonalOrganizationIdAsync()}", Token);

        Assert.Equal(HttpStatusCode.Forbidden, asAdmin.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, personal.StatusCode);
        alice.Client.Dispose();
        bob.Client.Dispose();
    }

    [Fact]
    public async Task A_user_exports_their_account_with_what_they_own_and_nothing_of_others()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var bob = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();
        (await bob.Client.AcceptAsync(await alice.Client.InviteAsync(organization.Id, bob.Email))).EnsureSuccessStatusCode();
#if (UseNotes)
        (await alice.Client.PostInAsync(organization.Id, "/v1/notes", new { title = "Alice's" })).EnsureSuccessStatusCode();
        (await bob.Client.PostInAsync(organization.Id, "/v1/notes", new { title = "Bob's" })).EnsureSuccessStatusCode();
#endif

        var exported = await alice.Client.GetAsync("/v1/me/export", Token);

        using var archive = await ReadArchiveAsync(exported);
        using var account = await JsonAsync(archive, "account.json");
        Assert.Equal(await UserIdAsync(alice.Client), account.RootElement.GetProperty("id").GetString());
        Assert.Contains(account.RootElement.GetProperty("organizations").EnumerateArray(), row => row.GetProperty("organizationId").GetGuid() == organization.Id);
#if (UseNotes)
        using var notes = await JsonAsync(archive, $"organizations/{organization.Id}/Note.json");
        var own = Assert.Single(notes.RootElement.EnumerateArray());
        Assert.Equal("Alice's", own.GetProperty("title").GetString());
#endif
        alice.Client.Dispose();
        bob.Client.Dispose();
    }

    [Fact]
    public async Task An_account_deletion_waits_while_its_organizations_need_an_owner()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var bob = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();
        (await bob.Client.AcceptAsync(await alice.Client.InviteAsync(organization.Id, bob.Email))).EnsureSuccessStatusCode();

        var refused = await alice.Client.DeleteAsync("/v1/me", Token);
        (await alice.Client.PutAsJsonAsync($"/v1/organizations/{organization.Id}/members/{await UserIdAsync(bob.Client)}", new { role = OrganizationRoles.Owner }, Token)).EnsureSuccessStatusCode();
        var accepted = await alice.Client.DeleteAsync("/v1/me", Token);
        var pending = await alice.Client.GetFromJsonAsync<DeletionResponse>("/v1/me/deletion", Token);
        var cancelled = await alice.Client.DeleteAsync("/v1/me/deletion", Token);
        var afterCancel = await alice.Client.GetAsync("/v1/me/deletion", Token);

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(Token);
        Assert.Equal(organization.Id, problem.GetProperty("organizations")[0].GetGuid());
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        Assert.NotNull(pending);
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, afterCancel.StatusCode);
        alice.Client.Dispose();
        bob.Client.Dispose();
    }

    [Fact]
    public async Task An_erased_account_takes_what_it_alone_owned_and_leaves_shared_organizations_with_an_owner()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var bob = await TestUsers.SignInNewUserAsync(api);
        var aliceId = await UserIdAsync(alice.Client);
        var personal = await alice.Client.PersonalOrganizationIdAsync();
        var alone = await alice.Client.CreateOrganizationAsync();
        var shared = await alice.Client.CreateOrganizationAsync();
        (await bob.Client.AcceptAsync(await alice.Client.InviteAsync(shared.Id, bob.Email))).EnsureSuccessStatusCode();
#if (UseNotes)
        (await alice.Client.PostInAsync(shared.Id, "/v1/notes", new { title = "Stays with the organization" })).EnsureSuccessStatusCode();
#endif
        (await alice.Client.PutAsJsonAsync($"/v1/organizations/{shared.Id}/members/{await UserIdAsync(bob.Client)}", new { role = OrganizationRoles.Owner }, Token)).EnsureSuccessStatusCode();
        (await alice.Client.DeleteAsync("/v1/me", Token)).EnsureSuccessStatusCode();

        await MakeDueAsync(aliceId);
        await RunDueDeletionsAsync();

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.Organizations.AnyAsync(organization => organization.Id == personal || organization.Id == alone.Id, Token));
        Assert.False(await db.Memberships.AnyAsync(membership => membership.UserId == aliceId, Token));
        Assert.False(await db.AccountDeletions.AnyAsync(deletion => deletion.UserId == aliceId, Token));
#if (UseIdentity)
        Assert.False(await db.Users.AnyAsync(user => user.Id == aliceId, Token));
#endif
#if (UseNotes)
        // Read through the export: with a database per organization, the note is not in the main database.
        using var archive = await ReadArchiveAsync(await bob.Client.GetAsync($"/v1/organizations/{shared.Id}/export", Token));
        using var notes = await JsonAsync(archive, "data/Note.json");
        Assert.Equal("Stays with the organization", Assert.Single(notes.RootElement.EnumerateArray()).GetProperty("title").GetString());
#endif
        var member = Assert.Single(await bob.Client.MembersAsync(shared.Id));
        Assert.Equal(OrganizationRoles.Owner, member.Role);
        alice.Client.Dispose();
        bob.Client.Dispose();
    }

    [Fact]
    public async Task When_the_last_owner_is_erased_the_longest_standing_member_takes_over()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var bob = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();
        // Alice asks first, then someone joins during the grace period: she is the only owner again.
        (await alice.Client.DeleteAsync("/v1/me", Token)).EnsureSuccessStatusCode();
        (await bob.Client.AcceptAsync(await alice.Client.InviteAsync(organization.Id, bob.Email))).EnsureSuccessStatusCode();

        await MakeDueAsync(await UserIdAsync(alice.Client));
        await RunDueDeletionsAsync();

        var members = await bob.Client.MembersAsync(organization.Id);
        var member = Assert.Single(members);
        Assert.Equal((await UserIdAsync(bob.Client), OrganizationRoles.Owner), (member.UserId, member.Role));
        alice.Client.Dispose();
        bob.Client.Dispose();
    }

    /// <summary>
    /// Runs what is due now, as the cleanup loop does. Tests share the database, so they make their
    /// own deletions due (<see cref="MakeDueAsync(Guid)"/>) rather than run the clock forward, which
    /// would erase other tests' organizations too.
    /// </summary>
    private async Task RunDueDeletionsAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<DataDeletion>().RunDueAsync(DateTimeOffset.UtcNow, Token);
    }

    /// <summary>Ends the grace period of the organization's pending deletion.</summary>
    private async Task MakeDueAsync(Guid organizationId)
    {
        await using var scope = api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Organizations
            .Where(organization => organization.Id == organizationId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(organization => organization.DeletionScheduledFor, DateTimeOffset.UtcNow.AddMinutes(-1)), Token);
    }

    /// <summary>Ends the grace period of the account's pending deletion.</summary>
    private async Task MakeDueAsync(string userId)
    {
        await using var scope = api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().AccountDeletions
            .Where(deletion => deletion.UserId == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(deletion => deletion.ScheduledFor, DateTimeOffset.UtcNow.AddMinutes(-1)), Token);
    }

    private static async Task<string> UserIdAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<MeResponse>("/v1/me", Token))!.Id;

    private static async Task<ZipArchive> ReadArchiveAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        var content = new MemoryStream(await response.Content.ReadAsByteArrayAsync(Token));
        return new ZipArchive(content, ZipArchiveMode.Read);
    }

    private static async Task<JsonDocument> JsonAsync(ZipArchive archive, string path)
    {
        var entry = archive.GetEntry(path);
        Assert.NotNull(entry);
        await using var stream = await entry.OpenAsync(Token);
        return await JsonDocument.ParseAsync(stream, cancellationToken: Token);
    }
}
