using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MyProject.Api.IntegrationTests.Tenancy;

/// <summary>
/// Organizations people create keep their data in a database of their own; personal organizations,
/// accounts and organizations themselves stay in the main one. Every path that reaches data must
/// find the right database: requests, jobs, cleanup and platform admins.
/// </summary>
public sealed class TenantDatabaseTests(ApiFactory api)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_new_organization_gets_a_migrated_database_of_its_own()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();

        await using var scope = api.Services.CreateAsyncScope();
        var database = await scope.ServiceProvider.GetRequiredService<TenantDatabases>().ForOrganizationAsync(organization.Id, Token);
        var db = scope.ServiceProvider.ForOrganization(organization.Id).GetRequiredService<AppDbContext>();

        Assert.NotNull(database.Name);
        Assert.Contains(organization.Id.ToString("N"), database.Name, StringComparison.Ordinal);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(Token));
        alice.Client.Dispose();
    }

    [Fact]
    public async Task Reading_main_database_data_after_entering_an_organization_fails_clearly()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.ForOrganization(organization.Id).GetRequiredService<AppDbContext>();

        // The organization's database has the table too, but empty: finding nothing would look like an answer.
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => db.Memberships.IgnoreQueryFilters().AnyAsync(Token));
        Assert.Contains("main database", exception.Message, StringComparison.Ordinal);

        await using var main = api.Services.CreateAsyncScope();
        Assert.True(await main.ServiceProvider.GetRequiredService<AppDbContext>().Memberships.IgnoreQueryFilters()
            .AnyAsync(membership => membership.OrganizationId == organization.Id, Token));
        alice.Client.Dispose();
    }

#if (UseNotes)
    [Fact]
    public async Task An_organizations_notes_live_in_its_database_and_not_in_the_main_one()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();
        var note = (await (await alice.Client.PostInAsync(organization.Id, "/v1/notes", new { title = "Own database" })).Content.ReadFromJsonAsync<NoteResponse>(Token))!;

        await using var main = api.Services.CreateAsyncScope();
        var inMain = await main.ServiceProvider.GetRequiredService<AppDbContext>().Notes.IgnoreQueryFilters([TenantFilter.Name]).AnyAsync(stored => stored.Id == note.Id, Token);
        await using var own = api.Services.CreateAsyncScope();
        var inOwn = await own.ServiceProvider.ForOrganization(organization.Id).GetRequiredService<AppDbContext>().Notes.AnyAsync(stored => stored.Id == note.Id, Token);

        Assert.False(inMain);
        Assert.True(inOwn);
        Assert.Equal(HttpStatusCode.OK, (await alice.Client.GetInAsync(organization.Id, $"/v1/notes/{note.Id}")).StatusCode);
        alice.Client.Dispose();
    }

#endif
#if (UseNotes)
    [Fact]
    public async Task A_personal_organization_stays_in_the_main_database()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var note = (await (await alice.Client.PostAsJsonAsync("/v1/notes", new { title = "Personal" }, Token)).Content.ReadFromJsonAsync<NoteResponse>(Token))!;

        await using var scope = api.Services.CreateAsyncScope();
        var inMain = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Notes.IgnoreQueryFilters([TenantFilter.Name]).AnyAsync(stored => stored.Id == note.Id, Token);

        Assert.True(inMain);
        alice.Client.Dispose();
    }

#endif
#if (UseNotes)
    [Fact]
    public async Task Two_organizations_with_their_own_databases_never_see_each_others_notes()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var first = await alice.Client.CreateOrganizationAsync();
        var second = await alice.Client.CreateOrganizationAsync();
        var note = (await (await alice.Client.PostInAsync(first.Id, "/v1/notes", new { title = "First's" })).Content.ReadFromJsonAsync<NoteResponse>(Token))!;

        var fromSecond = await alice.Client.GetInAsync(second.Id, $"/v1/notes/{note.Id}");

        Assert.Equal(HttpStatusCode.NotFound, fromSecond.StatusCode);
        alice.Client.Dispose();
    }

#endif
    [Fact]
    public async Task Platform_admins_see_each_database_and_its_migrations()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();
        var admin = await TestUsers.SignInNewUserAsync(api, Roles.Admin);

        var databases = await admin.Client.GetFromJsonAsync<TenantDatabaseStatus[]>("/v1/admin/organizations/databases", Token);
        var migrated = await admin.Client.PostAsync("/v1/admin/organizations/databases/migrate", null, Token);
#if (UseNotes)
        var notes = await admin.Client.GetFromJsonAsync<PagedResult<AdminNoteResponse>>($"/v1/admin/notes?organizationId={organization.Id}", Token);
#endif

        var own = Assert.Single(databases!, status => status.OrganizationId == organization.Id);
        Assert.True(own.Applied > 0);
        Assert.Empty(own.Pending);
        Assert.Null(own.Error);
        Assert.Equal(HttpStatusCode.OK, migrated.StatusCode);
#if (UseNotes)
        Assert.NotNull(notes);
#endif
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.Client.GetAsync("/v1/admin/organizations/databases", Token)).StatusCode);
        alice.Client.Dispose();
        admin.Client.Dispose();
    }
#if (UseJobs)
#if (UseNotes)

    [Fact]
    public async Task Purging_reaches_every_organizations_database()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();
        var note = (await (await alice.Client.PostInAsync(organization.Id, "/v1/notes", new { title = "Old news" })).Content.ReadFromJsonAsync<NoteResponse>(Token))!;
        (await alice.Client.SendInAsync(organization.Id, HttpMethod.Delete, $"/v1/notes/{note.Id}")).EnsureSuccessStatusCode();
        await using (var own = api.Services.CreateAsyncScope())
        {
            await own.ServiceProvider.ForOrganization(organization.Id).GetRequiredService<AppDbContext>().Notes
                .IgnoreQueryFilters([SoftDelete.Filter])
                .Where(stored => stored.Id == note.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(stored => stored.DeletedAt, DateTimeOffset.UtcNow.AddDays(-60)), Token);
        }

        await using var scope = api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PurgeDeletedNotesJob>().RunAsync(Token);

        await using var check = api.Services.CreateAsyncScope();
        Assert.False(await check.ServiceProvider.ForOrganization(organization.Id).GetRequiredService<AppDbContext>().Notes
            .IgnoreQueryFilters([SoftDelete.Filter]).AnyAsync(stored => stored.Id == note.Id, Token));
        alice.Client.Dispose();
    }
#endif
#endif

    [Fact]
    public async Task Work_over_every_database_skips_one_dropped_while_its_organization_is_erased()
    {
        // Erasing an organization drops its database a moment before the organization row goes, so
        // work over every database can find a name that no longer has a database behind it.
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();
        await using var scope = api.Services.CreateAsyncScope();
        var databases = scope.ServiceProvider.GetRequiredService<TenantDatabases>();
        await databases.DropAsync(organization.Id, await databases.ForOrganizationAsync(organization.Id, Token), Token);

        var counts = await databases.ForEachDatabaseAsync(
#if (UseNotes)
            (services, cancellationToken) => services.GetRequiredService<AppDbContext>().Notes.IgnoreQueryFilters([TenantFilter.Name]).CountAsync(cancellationToken),
#else
            (services, cancellationToken) => services.GetRequiredService<AppDbContext>().AuditEntries.IgnoreQueryFilters().CountAsync(cancellationToken),
#endif
            Token);

        Assert.NotEmpty(counts);
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Organizations.Where(stored => stored.Id == organization.Id).ExecuteDeleteAsync(Token);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task Two_runs_dropping_the_same_database_at_once_both_succeed()
    {
        // Two instances' cleanup loops can erase the same organization side by side; whichever drops
        // the database second must not fail because it is already gone.
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();
        await using var scope = api.Services.CreateAsyncScope();
        var databases = scope.ServiceProvider.GetRequiredService<TenantDatabases>();
        var database = await databases.ForOrganizationAsync(organization.Id, Token);

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => databases.DropAsync(organization.Id, database, Token)));
        await databases.DropAsync(organization.Id, database, Token);

        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Organizations.Where(stored => stored.Id == organization.Id).ExecuteDeleteAsync(Token);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task Migrating_every_database_does_not_make_one_that_erasing_dropped()
    {
        // Erasing drops the database first and removes the organization's row after; another
        // instance starting in between migrates every organization it still sees.
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();
        await using var scope = api.Services.CreateAsyncScope();
        var databases = scope.ServiceProvider.GetRequiredService<TenantDatabases>();
        var database = await databases.ForOrganizationAsync(organization.Id, Token);
        await databases.DropAsync(organization.Id, database, Token);

        await databases.MigrateAllAsync(Token);

        Assert.False(await databases.ExistsAsync(database, Token));
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Organizations.Where(stored => stored.Id == organization.Id).ExecuteDeleteAsync(Token);
        alice.Client.Dispose();
    }
}
