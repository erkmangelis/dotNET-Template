using System.Net;
using System.Net.Http.Json;

namespace Acme.Notes.Api.IntegrationTests.Tenancy;

/// <summary>
/// An organization's history is its owners' to read, and only theirs; platform admins see any
/// organization, suspend it, and delete it only with a second admin's approval.
/// </summary>
public sealed class TenantAdminTests(ApiFactory api)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Owners_read_their_organization_history_and_nobody_else_does()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var bob = await TestUsers.SignInNewUserAsync(api);
        var carol = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();
        (await bob.Client.AcceptAsync(await alice.Client.InviteAsync(organization.Id, bob.Email))).EnsureSuccessStatusCode();
        (await alice.Client.PutAsJsonAsync($"/v1/organizations/{organization.Id}", new { name = "Renamed" }, Token)).EnsureSuccessStatusCode();
        var note = (await (await alice.Client.PostInAsync(organization.Id, "/v1/notes", new { title = "Audited" })).Content.ReadFromJsonAsync<NoteResponse>(Token))!;

        var history = await alice.Client.GetFromJsonAsync<PagedResult<AdminAuditEntryResponse>>($"/v1/organizations/{organization.Id}/audit", Token);
        var asMember = await bob.Client.GetAsync($"/v1/organizations/{organization.Id}/audit", Token);
        var asOutsider = await carol.Client.GetAsync($"/v1/organizations/{organization.Id}/audit", Token);

        Assert.Contains(history!.Items, entry => entry.EntityType == "Note" && entry.EntityId == note.Id.ToString() && entry.Action == "Created");
        Assert.Contains(history!.Items, entry => entry.EntityType == "Organization" && entry.Action == "Updated");
        Assert.Contains(history.Items, entry => entry.EntityType == "Membership" && entry.Action == "Created");
        Assert.Equal(HttpStatusCode.Forbidden, asMember.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, asOutsider.StatusCode);
        alice.Client.Dispose();
        bob.Client.Dispose();
        carol.Client.Dispose();
    }

    [Fact]
    public async Task One_organization_history_never_shows_another_organization()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var first = await alice.Client.CreateOrganizationAsync();
        var second = await alice.Client.CreateOrganizationAsync();
        var note = (await (await alice.Client.PostInAsync(second.Id, "/v1/notes", new { title = "Elsewhere" })).Content.ReadFromJsonAsync<NoteResponse>(Token))!;

        var history = await alice.Client.GetFromJsonAsync<PagedResult<AdminAuditEntryResponse>>($"/v1/organizations/{first.Id}/audit?pageSize=100", Token);

        Assert.DoesNotContain(history!.Items, entry => entry.EntityId == note.Id.ToString());
        alice.Client.Dispose();
    }

    [Fact]
    public async Task A_suspended_organization_keeps_its_data_out_of_reach_until_the_suspension_is_lifted()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var admin = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        var organization = await alice.Client.CreateOrganizationAsync();

        var suspended = await admin.Client.PutAsJsonAsync($"/v1/admin/organizations/{organization.Id}/suspension", new { reason = "Unpaid invoices" }, Token);
        var whileSuspended = await alice.Client.GetInAsync(organization.Id, "/v1/notes");
        var seen = await alice.Client.GetFromJsonAsync<OrganizationResponse>($"/v1/organizations/{organization.Id}", Token);
        var exported = await alice.Client.GetAsync($"/v1/organizations/{organization.Id}/export", Token);
        var lifted = await admin.Client.DeleteAsync($"/v1/admin/organizations/{organization.Id}/suspension", Token);
        var afterwards = await alice.Client.GetInAsync(organization.Id, "/v1/notes");

        Assert.Equal("Unpaid invoices", (await suspended.Content.ReadFromJsonAsync<OrganizationDetail>(Token))!.SuspendedReason);
        Assert.Equal(HttpStatusCode.Forbidden, whileSuspended.StatusCode);
        Assert.True(seen!.Suspended);
        Assert.Equal(HttpStatusCode.OK, exported.StatusCode);
        Assert.Equal(HttpStatusCode.OK, lifted.StatusCode);
        Assert.Equal(HttpStatusCode.OK, afterwards.StatusCode);
        alice.Client.Dispose();
        admin.Client.Dispose();
    }

    [Fact]
    public async Task Admins_see_any_organization_and_its_history_but_users_cannot()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var admin = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        var organization = await alice.Client.CreateOrganizationAsync();
        (await alice.Client.PostInAsync(organization.Id, "/v1/notes", new { title = "Seen by support" })).EnsureSuccessStatusCode();

        var detail = await admin.Client.GetFromJsonAsync<OrganizationDetail>($"/v1/admin/organizations/{organization.Id}", Token);
        var history = await admin.Client.GetFromJsonAsync<PagedResult<AdminAuditEntryResponse>>($"/v1/admin/organizations/{organization.Id}/audit", Token);
        var asUser = await alice.Client.GetAsync($"/v1/admin/organizations/{organization.Id}", Token);
        var suspendAsUser = await alice.Client.PutAsJsonAsync($"/v1/admin/organizations/{organization.Id}/suspension", new { reason = "Self" }, Token);

        Assert.Single(detail!.Members);
        Assert.Contains(history!.Items, entry => entry.EntityType == "Note");
        Assert.Equal(HttpStatusCode.Forbidden, asUser.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, suspendAsUser.StatusCode);
        alice.Client.Dispose();
        admin.Client.Dispose();
    }

    [Fact]
    public async Task Deleting_an_organization_as_an_admin_waits_for_a_second_admin()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var first = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        var second = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        var organization = await alice.Client.CreateOrganizationAsync();

        var asked = await first.Client.PostAsJsonAsync($"/v1/admin/organizations/{organization.Id}/deletion", new { reason = "Fraud report 42" }, Token);
        var approval = (await asked.Content.ReadFromJsonAsync<ApprovalResponse>(Token))!;
        var askedAgain = await first.Client.PostAsJsonAsync($"/v1/admin/organizations/{organization.Id}/deletion", new { reason = "Again" }, Token);
        var beforeApproval = await alice.Client.GetInAsync(organization.Id, "/v1/notes");
        var bySelf = await first.Client.PostAsJsonAsync($"/v1/admin/approvals/{approval.Id}/approve", new { }, Token);
        var approved = await second.Client.PostAsJsonAsync($"/v1/admin/approvals/{approval.Id}/approve", new { note = "Checked" }, Token);
        var twice = await second.Client.PostAsJsonAsync($"/v1/admin/approvals/{approval.Id}/reject", new { }, Token);
        var afterApproval = await alice.Client.GetInAsync(organization.Id, "/v1/notes");
        var seen = await alice.Client.GetFromJsonAsync<OrganizationResponse>($"/v1/organizations/{organization.Id}", Token);

        Assert.Equal(HttpStatusCode.Accepted, asked.StatusCode);
        Assert.Equal("Pending", approval.Status);
        Assert.Equal(approval.Id, (await askedAgain.Content.ReadFromJsonAsync<ApprovalResponse>(Token))!.Id);
        Assert.Equal(HttpStatusCode.OK, beforeApproval.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, bySelf.StatusCode);
        Assert.Equal("Approved", (await approved.Content.ReadFromJsonAsync<ApprovalResponse>(Token))!.Status);
        Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, afterApproval.StatusCode);
        Assert.NotNull(seen!.DeletionScheduledFor);
        alice.Client.Dispose();
        first.Client.Dispose();
        second.Client.Dispose();
    }

    [Fact]
    public async Task A_rejected_request_changes_nothing()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var first = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        var second = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        var organization = await alice.Client.CreateOrganizationAsync();
        var approval = (await (await first.Client.PostAsJsonAsync($"/v1/admin/organizations/{organization.Id}/deletion", new { reason = "Mistake" }, Token)).Content.ReadFromJsonAsync<ApprovalResponse>(Token))!;

        var rejected = await second.Client.PostAsJsonAsync($"/v1/admin/approvals/{approval.Id}/reject", new { note = "Wrong organization" }, Token);
        var listed = await second.Client.GetFromJsonAsync<PagedResult<ApprovalResponse>>("/v1/admin/approvals?status=rejected&pageSize=100", Token);
        var seen = await alice.Client.GetFromJsonAsync<OrganizationResponse>($"/v1/organizations/{organization.Id}", Token);

        Assert.Equal("Rejected", (await rejected.Content.ReadFromJsonAsync<ApprovalResponse>(Token))!.Status);
        Assert.Contains(listed!.Items, item => item.Id == approval.Id && item.DecisionNote == "Wrong organization");
        Assert.Null(seen!.DeletionScheduledFor);
        alice.Client.Dispose();
        first.Client.Dispose();
        second.Client.Dispose();
    }
}
