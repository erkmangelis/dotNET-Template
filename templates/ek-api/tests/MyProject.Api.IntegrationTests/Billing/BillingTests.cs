using System.Net;
using System.Net.Http.Json;
#if (UseNotes)
using System.Text.Json;
#endif
using Microsoft.Extensions.DependencyInjection;

namespace MyProject.Api.IntegrationTests.Billing;

/// <summary>Plans, entitlements and quotas, whoever bills: what a plan allows, what it refuses, and who may change it.</summary>
public sealed class BillingTests(ApiFactory api)
{
    /// <summary>The default plan in tests: everything, no limits, so other tests never meet a plan.</summary>
    public const string UnlimitedPlan = "unlimited";

#if (UseNotes)
    /// <summary>No features, two notes a month, two seats.</summary>
#else
    /// <summary>No features, two seats.</summary>
#endif
    public const string TinyPlan = "tiny";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Anyone_can_list_the_plans()
    {
        using var anonymous = api.CreateClient();

        var plans = await anonymous.GetFromJsonAsync<PlanResponse[]>("/v1/billing/plans", Token);

#if (UseNotes)
        Assert.Contains(plans!, plan => plan.Id == TinyPlan && plan.Limits[Meters.Notes] == 2);
        Assert.Contains(plans!, plan => plan.Id == UnlimitedPlan && plan.Features.Contains(PlanFeatures.NoteExport));
#else
        Assert.Contains(plans!, plan => plan.Id == TinyPlan && plan.Limits[Meters.Members] == 2);
        Assert.Contains(plans!, plan => plan.Id == UnlimitedPlan && plan.Limits.Count == 0);
#endif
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
#if (UseNotes)
        Assert.Equal(0, billing.Usage.Single(usage => usage.Meter == Meters.Notes).Used);
#endif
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

#if (UseNotes)
    [Fact]
    public async Task A_plans_monthly_note_limit_refuses_the_next_note_with_402()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = await OnPlanAsync(alice, TinyPlan);

        var first = await alice.Client.PostInAsync(organization, "/v1/notes", new { title = $"One {Guid.NewGuid():N}" });
        var second = await alice.Client.PostInAsync(organization, "/v1/notes", new { title = $"Two {Guid.NewGuid():N}" });
        var third = await alice.Client.PostInAsync(organization, "/v1/notes", new { title = $"Three {Guid.NewGuid():N}" });

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(HttpStatusCode.PaymentRequired, third.StatusCode);
        var problem = await third.Content.ReadFromJsonAsync<JsonElement>(Token);
        Assert.Equal(Meters.Notes, problem.GetProperty("meter").GetString());
        Assert.Equal(2, problem.GetProperty("limit").GetInt64());
        alice.Client.Dispose();
    }

#endif
#if (UseNotes)
    [Fact]
    public async Task Each_organization_counts_its_own_usage()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var full = await OnPlanAsync(alice, TinyPlan);
        var other = await OnPlanAsync(alice, TinyPlan);
        for (var index = 0; index < 2; index++)
        {
            (await alice.Client.PostInAsync(full, "/v1/notes", new { title = $"Note {Guid.NewGuid():N}" })).EnsureSuccessStatusCode();
        }

        var inOther = await alice.Client.PostInAsync(other, "/v1/notes", new { title = $"Note {Guid.NewGuid():N}" });
        var billing = await alice.Client.GetFromJsonAsync<BillingResponse>($"/v1/organizations/{other}/billing", Token);

        Assert.Equal(HttpStatusCode.Created, inOther.StatusCode);
        Assert.Equal(1, billing!.Usage.Single(usage => usage.Meter == Meters.Notes).Used);
        alice.Client.Dispose();
    }

#endif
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
#if (UseNotes)
        Assert.Equal(0, billing.Usage.Single(usage => usage.Meter == Meters.Notes).Used);
#endif
        alice.Client.Dispose();
    }

#if (UseNotes)
    [Fact]
    public async Task Requests_at_once_cannot_take_more_than_the_limit()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = await OnPlanAsync(alice, TinyPlan);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            alice.Client.PostInAsync(organization, "/v1/notes", new { title = $"Race {Guid.NewGuid():N}" })));

        Assert.Equal(2, responses.Count(response => response.StatusCode == HttpStatusCode.Created));
        Assert.Equal(4, responses.Count(response => response.StatusCode == HttpStatusCode.PaymentRequired));
        alice.Client.Dispose();
    }

#endif
#if (UseNotes)
    [Fact]
    public async Task A_note_that_is_not_created_is_not_counted()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = await OnPlanAsync(alice, TinyPlan);
        var title = $"Same {Guid.NewGuid():N}";
        (await alice.Client.PostInAsync(organization, "/v1/notes", new { title })).EnsureSuccessStatusCode();

        var duplicate = await alice.Client.PostInAsync(organization, "/v1/notes", new { title });
        var next = await alice.Client.PostInAsync(organization, "/v1/notes", new { title = $"Other {Guid.NewGuid():N}" });

        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(HttpStatusCode.Created, next.StatusCode);
        alice.Client.Dispose();
    }

#endif
#if (UseNotes)
    [Fact]
    public async Task A_feature_outside_the_plan_answers_402()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var tiny = await OnPlanAsync(alice, TinyPlan);
        var unlimited = (await alice.Client.CreateOrganizationAsync()).Id;

        var refused = await alice.Client.GetInAsync(tiny, "/v1/notes/export");
        var allowed = await alice.Client.GetInAsync(unlimited, "/v1/notes/export");

        Assert.Equal(HttpStatusCode.PaymentRequired, refused.StatusCode);
        Assert.Equal(PlanFeatures.NoteExport, (await refused.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("feature").GetString());
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        alice.Client.Dispose();
    }

#endif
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
