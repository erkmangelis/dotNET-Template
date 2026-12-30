using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MyProject.Api.IntegrationTests.Tenancy;

/// <summary>
/// Support sessions: an admin acts as a user with a short-lived token that says who is behind it,
/// can be ended at once, never touches the account's credentials, and leaves a trail.
/// </summary>
public sealed class ImpersonationTests(ApiFactory api)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

#if (UseNotes)
    [Fact]
    public async Task An_admin_works_as_the_user_and_the_audit_names_the_admin()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var admin = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        var session = await StartAsync(admin, await IdOfAsync(alice.Email));
        using var support = ClientWith(session.AccessToken);

        var created = await support.PostAsJsonAsync("/v1/notes", new { title = "Fixed by support" }, Token);
        var note = (await created.Content.ReadFromJsonAsync<NoteResponse>(Token))!;
        var seenByAlice = await alice.Client.GetAsync($"/v1/notes/{note.Id}", Token);
        var audit = await admin.Client.GetFromJsonAsync<PagedResult<AdminAuditEntryResponse>>($"/v1/admin/audit?entityType=Note&entityId={note.Id}", Token);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(HttpStatusCode.OK, seenByAlice.StatusCode);
        var entry = Assert.Single(audit!.Items);
        Assert.Equal(await IdOfAsync(alice.Email), entry.ActorId);
        Assert.Equal(await IdOfAsync(admin.Email), entry.ImpersonatorId);
        alice.Client.Dispose();
        admin.Client.Dispose();
    }

#endif
    [Fact]
    public async Task A_support_session_never_touches_credentials_or_access()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var admin = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        var organization = await alice.Client.CreateOrganizationAsync();
        var session = await StartAsync(admin, await IdOfAsync(alice.Email));
        using var support = ClientWith(session.AccessToken);

        var account = await support.GetAsync("/v1/auth/manage/info", Token);
        var key = await support.PostAsJsonAsync("/v1/api-keys", new { name = "backdoor" }, Token);
        var settings = await support.PutAsJsonAsync($"/v1/organizations/{organization.Id}/settings", new { allowSupportAccess = true }, Token);
        var again = await support.PostAsJsonAsync("/v1/admin/impersonation", new { userId = await IdOfAsync(admin.Email), reason = "chain" }, Token);

        Assert.Equal(HttpStatusCode.Forbidden, account.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, key.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, settings.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, again.StatusCode);
        alice.Client.Dispose();
        admin.Client.Dispose();
    }

    [Fact]
    public async Task An_ended_or_expired_session_stops_working_at_once()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var admin = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        var aliceId = await IdOfAsync(alice.Email);
        var ended = await StartAsync(admin, aliceId);
        var expired = await StartAsync(admin, aliceId);
        using var endedClient = ClientWith(ended.AccessToken);
        using var expiredClient = ClientWith(expired.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await endedClient.GetAsync(TestEndpoints.SignedIn, Token)).StatusCode);

        (await admin.Client.DeleteAsync($"/v1/admin/impersonation/{ended.SessionId}", Token)).EnsureSuccessStatusCode();
        await using (var scope = api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().ImpersonationSessions
                .Where(session => session.Id == expired.SessionId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(session => session.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)), Token);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await endedClient.GetAsync(TestEndpoints.SignedIn, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await expiredClient.GetAsync(TestEndpoints.SignedIn, Token)).StatusCode);
        var sessions = await admin.Client.GetFromJsonAsync<PagedResult<ImpersonationSessionResponse>>($"/v1/admin/impersonation?userId={aliceId}", Token);
        Assert.Contains(sessions!.Items, session => session.Id == ended.SessionId && session.EndedAt is not null);
        alice.Client.Dispose();
        admin.Client.Dispose();
    }

    [Fact]
    public async Task Staff_cannot_be_impersonated_and_only_admins_may_start_a_session()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var admin = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        var auditor = await TestUsers.SignInNewUserAsync(api, Roles.Auditor);

        var asAuditor = await admin.Client.PostAsJsonAsync("/v1/admin/impersonation", new { userId = await IdOfAsync(auditor.Email), reason = "Ticket 42" }, Token);
        var byAuditor = await auditor.Client.PostAsJsonAsync("/v1/admin/impersonation", new { userId = await IdOfAsync(alice.Email), reason = "Ticket 42" }, Token);
        var byUser = await alice.Client.PostAsJsonAsync("/v1/admin/impersonation", new { userId = await IdOfAsync(admin.Email), reason = "Ticket 42" }, Token);
        var nobody = await admin.Client.PostAsJsonAsync("/v1/admin/impersonation", new { userId = Guid.NewGuid().ToString(), reason = "Ticket 42" }, Token);

        Assert.Equal(HttpStatusCode.Forbidden, asAuditor.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, byAuditor.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, byUser.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, nobody.StatusCode);
        alice.Client.Dispose();
        admin.Client.Dispose();
        auditor.Client.Dispose();
    }

#if (UseNotes)
    [Fact]
    public async Task An_organization_that_turned_support_access_off_refuses_the_session()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var admin = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        var closed = await alice.Client.CreateOrganizationAsync();
        var open = await alice.Client.CreateOrganizationAsync();
        (await alice.Client.PutAsJsonAsync($"/v1/organizations/{closed.Id}/settings", new { allowSupportAccess = false }, Token)).EnsureSuccessStatusCode();
        var session = await StartAsync(admin, await IdOfAsync(alice.Email));
        using var support = ClientWith(session.AccessToken);

        var inClosed = await support.GetInAsync(closed.Id, "/v1/notes");
        var inOpen = await support.GetInAsync(open.Id, "/v1/notes");

        Assert.Equal(HttpStatusCode.Forbidden, inClosed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, inOpen.StatusCode);
        alice.Client.Dispose();
        admin.Client.Dispose();
    }

#endif
    private static async Task<ImpersonationResponse> StartAsync(TestUser admin, string userId)
    {
        var response = await admin.Client.PostAsJsonAsync("/v1/admin/impersonation", new { userId, reason = "Ticket 42", minutes = 10 }, Token);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ImpersonationResponse>(Token))!;
    }

    private HttpClient ClientWith(string accessToken)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return client;
    }

    private async Task<string> IdOfAsync(string email)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().FindByEmailAsync(email))!.Id;
    }
}
