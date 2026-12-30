using System.Net;
using System.Net.Http.Json;

namespace MyProject.Api.IntegrationTests.Tenancy;

/// <summary>Organizations, members and invitations, and who may change them.</summary>
public sealed class OrganizationTests(ApiFactory api)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_new_user_works_in_a_personal_organization_they_own()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);

        (await alice.Client.GetAsync("/v1/organizations/current", Token)).EnsureSuccessStatusCode();
        var organizations = await alice.Client.GetFromJsonAsync<OrganizationResponse[]>("/v1/organizations", Token);

        var personal = Assert.Single(organizations!);
        Assert.True(personal.Personal);
        Assert.Equal(OrganizationRoles.Owner, personal.Role);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task Creating_an_organization_makes_the_caller_its_only_owner()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);

        var organization = await alice.Client.CreateOrganizationAsync("Acme");

        Assert.Equal(("Acme", OrganizationRoles.Owner, false), (organization.Name, organization.Role, organization.Personal));
        var member = Assert.Single(await alice.Client.MembersAsync(organization.Id));
        Assert.Equal(OrganizationRoles.Owner, member.Role);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task An_invited_user_joins_with_the_token_once_and_works_in_the_organization()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var bob = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();
        var token = await alice.Client.InviteAsync(organization.Id, bob.Email);

        var accepted = await bob.Client.AcceptAsync(token);
        var again = await bob.Client.AcceptAsync(token);
        var inside = await bob.Client.GetInAsync(organization.Id, "/v1/organizations/current");

        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal(OrganizationRoles.Member, (await accepted.Content.ReadFromJsonAsync<OrganizationResponse>(Token))!.Role);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal(HttpStatusCode.OK, inside.StatusCode);
        Assert.Equal(2, (await alice.Client.MembersAsync(organization.Id)).Length);
        alice.Client.Dispose();
        bob.Client.Dispose();
    }

    [Fact]
    public async Task An_invitation_works_only_for_the_email_it_was_sent_to()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var bob = await TestUsers.SignInNewUserAsync(api);
        var mallory = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();
        var token = await alice.Client.InviteAsync(organization.Id, bob.Email.ToUpperInvariant());

        var stolen = await mallory.Client.AcceptAsync(token);
        var rightful = await bob.Client.AcceptAsync(token);

        Assert.Equal(HttpStatusCode.Forbidden, stolen.StatusCode);
        Assert.Equal(HttpStatusCode.OK, rightful.StatusCode);
        alice.Client.Dispose();
        bob.Client.Dispose();
        mallory.Client.Dispose();
    }

    [Fact]
    public async Task A_withdrawn_invitation_cannot_be_accepted()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var bob = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();
        var token = await alice.Client.InviteAsync(organization.Id, bob.Email);
        var pending = Assert.Single((await alice.Client.GetFromJsonAsync<InvitationResponse[]>($"/v1/organizations/{organization.Id}/invitations", Token))!);

        var withdrawn = await alice.Client.DeleteAsync($"/v1/organizations/{organization.Id}/invitations/{pending.Id}", Token);
        var accepted = await bob.Client.AcceptAsync(token);

        Assert.Equal(HttpStatusCode.NoContent, withdrawn.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, accepted.StatusCode);
        alice.Client.Dispose();
        bob.Client.Dispose();
    }

    [Fact]
    public async Task Members_cannot_rename_the_organization_or_invite_people()
    {
        var (alice, bob, organization) = await OrganizationWithMemberAsync();

        var renamed = await bob.Client.PutAsJsonAsync($"/v1/organizations/{organization.Id}", new { name = "Mine now" }, Token);
        var invited = await bob.Client.PostAsJsonAsync($"/v1/organizations/{organization.Id}/invitations", new { email = "friend@example.com" }, Token);

        Assert.Equal(HttpStatusCode.Forbidden, renamed.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, invited.StatusCode);
        alice.Client.Dispose();
        bob.Client.Dispose();
    }

    [Fact]
    public async Task Only_an_owner_can_make_someone_an_owner()
    {
        var (alice, bob, organization) = await OrganizationWithMemberAsync();
        var carol = await TestUsers.SignInNewUserAsync(api);
        (await carol.Client.AcceptAsync(await alice.Client.InviteAsync(organization.Id, carol.Email, OrganizationRoles.Admin))).EnsureSuccessStatusCode();
        var bobId = (await alice.Client.MembersAsync(organization.Id)).Single(member => member.Role == OrganizationRoles.Member).UserId;

        var byAdmin = await carol.Client.PutAsJsonAsync($"/v1/organizations/{organization.Id}/members/{bobId}", new { role = OrganizationRoles.Owner }, Token);
        var byOwner = await alice.Client.PutAsJsonAsync($"/v1/organizations/{organization.Id}/members/{bobId}", new { role = OrganizationRoles.Owner }, Token);

        Assert.Equal(HttpStatusCode.Forbidden, byAdmin.StatusCode);
        Assert.Equal(HttpStatusCode.OK, byOwner.StatusCode);
        alice.Client.Dispose();
        bob.Client.Dispose();
        carol.Client.Dispose();
    }

    [Fact]
    public async Task The_last_owner_can_neither_leave_nor_step_down()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();
        var aliceId = Assert.Single(await alice.Client.MembersAsync(organization.Id)).UserId;

        var left = await alice.Client.DeleteAsync($"/v1/organizations/{organization.Id}/members/{aliceId}", Token);
        var steppedDown = await alice.Client.PutAsJsonAsync($"/v1/organizations/{organization.Id}/members/{aliceId}", new { role = OrganizationRoles.Member }, Token);

        Assert.Equal(HttpStatusCode.Conflict, left.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, steppedDown.StatusCode);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task A_member_can_leave()
    {
        var (alice, bob, organization) = await OrganizationWithMemberAsync();
        var bobId = (await alice.Client.MembersAsync(organization.Id)).Single(member => member.Role == OrganizationRoles.Member).UserId;

        var left = await bob.Client.DeleteAsync($"/v1/organizations/{organization.Id}/members/{bobId}", Token);
        var afterwards = await bob.Client.GetInAsync(organization.Id, "/v1/organizations/current");

        Assert.Equal(HttpStatusCode.NoContent, left.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, afterwards.StatusCode);
        alice.Client.Dispose();
        bob.Client.Dispose();
    }

    [Fact]
    public async Task Outsiders_see_no_organization_and_cannot_work_in_it()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var mallory = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();

        var details = await mallory.Client.GetAsync($"/v1/organizations/{organization.Id}", Token);
        var members = await mallory.Client.GetAsync($"/v1/organizations/{organization.Id}/members", Token);
        var inside = await mallory.Client.GetInAsync(organization.Id, "/v1/organizations/current");

        Assert.Equal(HttpStatusCode.NotFound, details.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, members.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, inside.StatusCode);
        alice.Client.Dispose();
        mallory.Client.Dispose();
    }

    [Fact]
    public async Task A_malformed_organization_header_answers_400()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/organizations/current");
        request.Headers.Add(TenantResolution.HeaderName, "not-an-id");

        var response = await alice.Client.SendAsync(request, Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task Platform_admins_list_every_organization_and_others_cannot()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var admin = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        var organization = await alice.Client.CreateOrganizationAsync();

        var all = await admin.Client.GetFromJsonAsync<PagedResult<OrganizationSummary>>("/v1/admin/organizations?pageSize=100", Token);
        var refused = await alice.Client.GetAsync("/v1/admin/organizations", Token);

        Assert.Contains(all!.Items, summary => summary.Id == organization.Id && summary.Members == 1);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        alice.Client.Dispose();
        admin.Client.Dispose();
    }

    [Fact]
    public async Task The_member_list_shows_each_members_email_and_display_name()
    {
        var (owner, member, organization) = await OrganizationWithMemberAsync();
        (await member.Client.PutAsJsonAsync("/v1/me/profile", new { displayName = "Bob B.", timeZone = "UTC", locale = "en", theme = "system" }, Token)).EnsureSuccessStatusCode();

        var members = await owner.Client.MembersAsync(organization.Id);

        var bob = Assert.Single(members, row => row.Role == OrganizationRoles.Member);
        Assert.Equal((member.Email, "Bob B."), (bob.Email, bob.DisplayName));
#if (UseIdentity)
        Assert.Equal(owner.Email, Assert.Single(members, row => row.Role == OrganizationRoles.Owner).Email);
#endif
        owner.Client.Dispose();
        member.Client.Dispose();
    }

    [Fact]
    public async Task Claiming_joins_every_organization_that_invited_the_verified_email_without_a_token()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var bob = await TestUsers.SignInNewUserAsync(api);
        var first = await alice.Client.CreateOrganizationAsync("First");
        var second = await alice.Client.CreateOrganizationAsync("Second");
        await alice.Client.InviteAsync(first.Id, bob.Email);
        await alice.Client.InviteAsync(second.Id, bob.Email, OrganizationRoles.Admin);

        var claimed = await bob.Client.PostAsync("/v1/invitations/claim", null, Token);
        var again = await bob.Client.PostAsync("/v1/invitations/claim", null, Token);

        Assert.Equal(HttpStatusCode.OK, claimed.StatusCode);
        var joined = await claimed.Content.ReadFromJsonAsync<OrganizationResponse[]>(Token);
        Assert.Equal([("First", OrganizationRoles.Member), ("Second", OrganizationRoles.Admin)], joined!.Select(row => (row.Name, row.Role)));
        Assert.Empty((await again.Content.ReadFromJsonAsync<OrganizationResponse[]>(Token))!);
        alice.Client.Dispose();
        bob.Client.Dispose();
    }

    [Fact]
    public async Task Claiming_takes_no_invitation_for_another_email()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var mallory = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();
        await alice.Client.InviteAsync(organization.Id, $"someone-{Guid.NewGuid():N}@example.com");

        var claimed = await mallory.Client.PostAsync("/v1/invitations/claim", null, Token);

        Assert.Empty((await claimed.Content.ReadFromJsonAsync<OrganizationResponse[]>(Token))!);
        Assert.Single(await alice.Client.MembersAsync(organization.Id));
        alice.Client.Dispose();
        mallory.Client.Dispose();
    }
#if (UseOidc)

    [Fact]
    public async Task An_email_the_provider_did_not_verify_takes_no_invitation()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();
        var email = $"unverified-{Guid.NewGuid():N}@example.com";
        var token = await alice.Client.InviteAsync(organization.Id, email);
        using var unverified = api.CreateClient();
        unverified.DefaultRequestHeaders.Authorization = new("Bearer", TestTokens.Create(
            TestTokens.Issuer, TestTokens.Audience, new() { ["sub"] = Guid.NewGuid().ToString(), ["email"] = email, ["email_verified"] = false }));

        var claimed = await unverified.PostAsync("/v1/invitations/claim", null, Token);
        var accepted = await unverified.AcceptAsync(token);

        Assert.Equal(HttpStatusCode.Forbidden, claimed.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, accepted.StatusCode);
        alice.Client.Dispose();
    }
#endif

    private async Task<(TestUser Owner, TestUser Member, OrganizationResponse Organization)> OrganizationWithMemberAsync()
    {
        var owner = await TestUsers.SignInNewUserAsync(api);
        var member = await TestUsers.SignInNewUserAsync(api);
        var organization = await owner.Client.CreateOrganizationAsync();
        (await member.Client.AcceptAsync(await owner.Client.InviteAsync(organization.Id, member.Email))).EnsureSuccessStatusCode();
        return (owner, member, organization);
    }
}
