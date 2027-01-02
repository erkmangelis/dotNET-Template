using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Notes.Api.IntegrationTests.Billing;

/// <summary>Plans, entitlements and quotas, whoever bills: what a plan allows, what it refuses, and who may change it.</summary>
public sealed class BillingTests(ApiFactory api)
{
    /// <summary>The default plan in tests: everything, no limits, so other tests never meet a plan.</summary>
    public const string UnlimitedPlan = "unlimited";

    /// <summary>No features, two seats.</summary>
    public const string TinyPlan = "tiny";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Anyone_can_list_the_plans()
    {
        using var anonymous = api.CreateClient();

        var plans = await anonymous.GetFromJsonAsync<PlanResponse[]>("/v1/billing/plans", Token);

        Assert.Contains(plans!, plan => plan.Id == TinyPlan && plan.Limits[Meters.Members] == 2);
        Assert.Contains(plans!, plan => plan.Id == UnlimitedPlan && plan.Limits.Count == 0);
    }

    [Fact]
    public async Task A_new_organization_is_on_the_default_plan()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();

        var billing = await alice.Client.GetFromJsonAsync<BillingResponse>($"/v1/organizations/{organization.Id}/billing", Token);

        Assert.Equal(UnlimitedPlan, billing!.Plan.Id);
        Assert.Equal("active", billing.Status);
        Assert.Null(billing.Provider);
        Assert.Equal(1, billing.Usage.Single(usage => usage.Meter == Meters.Members).Used);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task Members_read_the_billing_and_other_people_get_not_found()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var bob = await TestUsers.SignInNewUserAsync(api);
        var mallory = await TestUsers.SignInNewUserAsync(api);
        var organization = await alice.Client.CreateOrganizationAsync();
        (await bob.Client.AcceptAsync(await alice.Client.InviteAsync(organization.Id, bob.Email))).EnsureSuccessStatusCode();

        var byMember = await bob.Client.GetAsync($"/v1/organizations/{organization.Id}/billing", Token);
        var byOutsider = await mallory.Client.GetAsync($"/v1/organizations/{organization.Id}/billing", Token);

        Assert.Equal(HttpStatusCode.OK, byMember.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, byOutsider.StatusCode);
        alice.Client.Dispose();
        bob.Client.Dispose();
        mallory.Client.Dispose();
    }

    [Fact]
    public async Task Every_meter_that_is_not_monthly_has_its_own_count()
    {
        // The billing page reports each counted meter from its own ICountedMeter, never the seat count.
        await using var scope = api.Services.CreateAsyncScope();
        var counted = scope.ServiceProvider.GetServices<ICountedMeter>().Select(meter => meter.Meter).ToList();

        Assert.Equal(counted.Count, counted.Distinct(StringComparer.Ordinal).Count());
        Assert.All(Meters.All.Where(meter => !Meters.Monthly.Contains(meter, StringComparer.Ordinal)), meter => Assert.Contains(meter, counted));
    }

    [Fact]
    public async Task The_billing_page_counts_the_members_and_their_open_invitations()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = await OnPlanAsync(alice, TinyPlan);
        (await alice.Client.PostAsJsonAsync($"/v1/organizations/{organization}/invitations", new { email = $"{Guid.NewGuid():N}@example.com" }, Token)).EnsureSuccessStatusCode();

        var billing = await alice.Client.GetFromJsonAsync<BillingResponse>($"/v1/organizations/{organization}/billing", Token);

        Assert.Equal(2, billing!.Usage.Single(usage => usage.Meter == Meters.Members).Used);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task Open_invitations_hold_seats_so_inviting_stops_at_the_limit()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = await OnPlanAsync(alice, TinyPlan);

        var first = await alice.Client.PostAsJsonAsync($"/v1/organizations/{organization}/invitations", new { email = $"a-{Guid.NewGuid():N}@example.com" }, Token);
        var second = await alice.Client.PostAsJsonAsync($"/v1/organizations/{organization}/invitations", new { email = $"b-{Guid.NewGuid():N}@example.com" }, Token);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.PaymentRequired, second.StatusCode);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task Invitations_sent_at_once_cannot_take_more_seats_than_the_plan_has()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = await OnPlanAsync(alice, TinyPlan);

        var invitations = await Task.WhenAll(Enumerable.Range(0, 8).Select(index =>
            alice.Client.PostAsJsonAsync($"/v1/organizations/{organization}/invitations", new { email = $"{index}-{Guid.NewGuid():N}@example.com" }, Token)));

        Assert.Equal(1, invitations.Count(response => response.StatusCode == HttpStatusCode.Created));
        Assert.Equal(7, invitations.Count(response => response.StatusCode == HttpStatusCode.PaymentRequired));
        alice.Client.Dispose();
    }

    [Fact]
    public async Task An_invitation_cannot_be_accepted_once_the_plan_is_full()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var bob = await TestUsers.SignInNewUserAsync(api);
        var carol = await TestUsers.SignInNewUserAsync(api);
        var organization = (await alice.Client.CreateOrganizationAsync()).Id;
        var forBob = await alice.Client.InviteAsync(organization, bob.Email);
        var forCarol = await alice.Client.InviteAsync(organization, carol.Email);
        await AssignAsync(organization, TinyPlan);

        var bobJoins = await bob.Client.AcceptAsync(forBob);
        var carolJoins = await carol.Client.AcceptAsync(forCarol);

        Assert.Equal(HttpStatusCode.OK, bobJoins.StatusCode);
        Assert.Equal(HttpStatusCode.PaymentRequired, carolJoins.StatusCode);
        alice.Client.Dispose();
        bob.Client.Dispose();
        carol.Client.Dispose();
    }

    [Fact]
    public async Task Only_admins_assign_plans_and_only_known_ones()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var admin = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        var organization = (await alice.Client.CreateOrganizationAsync()).Id;

        var byOwner = await alice.Client.PutAsJsonAsync($"/v1/admin/organizations/{organization}/plan", new { planId = TinyPlan }, Token);
        var unknownPlan = await admin.Client.PutAsJsonAsync($"/v1/admin/organizations/{organization}/plan", new { planId = "platinum" }, Token);
        var unknownOrganization = await admin.Client.PutAsJsonAsync($"/v1/admin/organizations/{Guid.NewGuid()}/plan", new { planId = TinyPlan }, Token);
        var assigned = await admin.Client.PutAsJsonAsync($"/v1/admin/organizations/{organization}/plan", new { planId = TinyPlan }, Token);

        Assert.Equal(HttpStatusCode.Forbidden, byOwner.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknownPlan.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknownOrganization.StatusCode);
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        Assert.Equal(TinyPlan, (await assigned.Content.ReadFromJsonAsync<BillingResponse>(Token))!.Plan.Id);
        alice.Client.Dispose();
        admin.Client.Dispose();
    }

    /// <summary>A new organization of <paramref name="owner"/>'s, put on <paramref name="plan"/> by an admin.</summary>
    internal async Task<Guid> OnPlanAsync(TestUser owner, string plan)
    {
        var organization = (await owner.Client.CreateOrganizationAsync()).Id;
        await AssignAsync(organization, plan);
        return organization;
    }

    private async Task AssignAsync(Guid organization, string plan)
    {
        var admin = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        (await admin.Client.PutAsJsonAsync($"/v1/admin/organizations/{organization}/plan", new { planId = plan }, Token)).EnsureSuccessStatusCode();
        admin.Client.Dispose();
    }
}
