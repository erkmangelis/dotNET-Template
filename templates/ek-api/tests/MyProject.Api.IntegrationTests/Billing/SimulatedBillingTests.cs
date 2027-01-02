using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace MyProject.Api.IntegrationTests.Billing;

/// <summary>
/// The simulated provider, end to end: checkout, the payment page's two calls, test cards, and the
/// signed events that reach the app through the same webhook handling a real provider's do.
/// </summary>
public sealed class SimulatedBillingTests(ApiFactory api)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Plans_show_their_price()
    {
        using var anonymous = api.CreateClient();

        var plans = await anonymous.GetFromJsonAsync<List<PlanResponse>>("/v1/billing/plans", Token);

        var pro = Assert.Single(plans!, plan => plan.Id == "pro");
        Assert.Equal(new PriceResponse(12m, "USD", PerMember: true), pro.Price);
        Assert.True(pro.Purchasable);
        Assert.Equal(0m, Assert.Single(plans!, plan => plan.Id == "free").Price!.Amount);
    }

    [Fact]
    public async Task Paying_with_the_test_card_puts_the_organization_on_the_plan()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var bob = await TestUsers.SignInNewUserAsync(api);
        var organization = (await alice.Client.CreateOrganizationAsync()).Id;
        (await bob.Client.AcceptAsync(await alice.Client.InviteAsync(organization, bob.Email))).EnsureSuccessStatusCode();
        using var payer = api.CreateClient();

        var checkout = await StartCheckoutAsync(alice, organization);
        var page = await payer.GetFromJsonAsync<SimulatedCheckoutResponse>($"/v1/billing/simulated/checkouts/{checkout}", Token);
        var paid = await payer.PostAsJsonAsync($"/v1/billing/simulated/checkouts/{checkout}/pay", new { cardNumber = "4242 4242 4242 4242" }, Token);

        Assert.Equal("open", page!.Status);
        Assert.Equal(2, page.Members);
        Assert.Equal(24m, page.Amount);
        Assert.Equal("USD", page.Currency);
        Assert.Equal(HttpStatusCode.OK, paid.StatusCode);
        var billing = await alice.Client.GetFromJsonAsync<BillingResponse>($"/v1/organizations/{organization}/billing", Token);
        Assert.Equal("pro", billing!.Plan.Id);
        Assert.Equal("active", billing.Status);
        Assert.Equal("simulated", billing.Provider);
        Assert.Equal("paid", (await payer.GetFromJsonAsync<SimulatedCheckoutResponse>($"/v1/billing/simulated/checkouts/{checkout}", Token))!.Status);
        alice.Client.Dispose();
        bob.Client.Dispose();
    }

    [Fact]
    public async Task Other_cards_are_declined_or_refused_and_change_nothing()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = (await alice.Client.CreateOrganizationAsync()).Id;
        var checkout = await StartCheckoutAsync(alice, organization);
        using var payer = api.CreateClient();

        var declined = await payer.PostAsJsonAsync($"/v1/billing/simulated/checkouts/{checkout}/pay", new { cardNumber = "4000000000000002" }, Token);
        var realCard = await payer.PostAsJsonAsync($"/v1/billing/simulated/checkouts/{checkout}/pay", new { cardNumber = "5555 5555 5555 4444" }, Token);
        var tooShort = await payer.PostAsJsonAsync($"/v1/billing/simulated/checkouts/{checkout}/pay", new { cardNumber = "42" }, Token);

        Assert.Equal(HttpStatusCode.PaymentRequired, declined.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, realCard.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooShort.StatusCode);
        Assert.Equal(BillingTests.UnlimitedPlan, (await alice.Client.GetFromJsonAsync<BillingResponse>($"/v1/organizations/{organization}/billing", Token))!.Plan.Id);
        Assert.Equal("open", (await payer.GetFromJsonAsync<SimulatedCheckoutResponse>($"/v1/billing/simulated/checkouts/{checkout}", Token))!.Status);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task An_unknown_or_malformed_checkout_answers_404()
    {
        using var payer = api.CreateClient();
        var unknown = $"cs_sim_{Guid.NewGuid():N}";

        var read = await payer.GetAsync($"/v1/billing/simulated/checkouts/{unknown}", Token);
        var pay = await payer.PostAsJsonAsync($"/v1/billing/simulated/checkouts/{unknown}/pay", new { cardNumber = "4242424242424242" }, Token);
        var malformed = await payer.GetAsync("/v1/billing/simulated/checkouts/not-a-checkout", Token);

        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, pay.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, malformed.StatusCode);
    }

    [Fact]
    public async Task Paying_twice_at_once_makes_one_subscription()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = (await alice.Client.CreateOrganizationAsync()).Id;
        var checkout = await StartCheckoutAsync(alice, organization);
        using var payer = api.CreateClient();

        var payments = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            payer.PostAsJsonAsync($"/v1/billing/simulated/checkouts/{checkout}/pay", new { cardNumber = "4242424242424242" }, Token)));

        Assert.All(payments, payment => Assert.Equal(HttpStatusCode.OK, payment.StatusCode));
        await using var scope = api.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider.GetRequiredService<SimulatedProviderDbContext>();
        Assert.Equal(1, await provider.Subscriptions.CountAsync(item => item.OrganizationId == organization, Token));
        alice.Client.Dispose();
    }

    [Fact]
    public async Task A_second_subscription_is_refused_while_the_first_runs()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = (await alice.Client.CreateOrganizationAsync()).Id;
        var first = await StartCheckoutAsync(alice, organization);
        var second = await StartCheckoutAsync(alice, organization);
        using var payer = api.CreateClient();

        var paidFirst = await payer.PostAsJsonAsync($"/v1/billing/simulated/checkouts/{first}/pay", new { cardNumber = "4242424242424242" }, Token);
        var paidSecond = await payer.PostAsJsonAsync($"/v1/billing/simulated/checkouts/{second}/pay", new { cardNumber = "4242424242424242" }, Token);
        var third = await alice.Client.PostAsJsonAsync($"/v1/organizations/{organization}/billing/checkout", new { planId = "pro" }, Token);

        Assert.Equal(HttpStatusCode.OK, paidFirst.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, paidSecond.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, third.StatusCode);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task A_webhook_the_provider_did_not_sign_is_refused()
    {
        using var stranger = api.CreateClient();
        using var body = new StringContent("""{"id":"evt_sim_forged","type":"subscription.created","subscription":"sub_sim_forged"}""", Encoding.UTF8, "application/json");
        body.Headers.Add(SimulatedBilling.SignatureHeader, "forged");

        var response = await stranger.PostAsync("/v1/billing/webhooks/simulated", body, Token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_cancelled_subscription_ends_with_its_period_and_a_kept_one_renews()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var kept = (await alice.Client.CreateOrganizationAsync()).Id;
        var cancelled = (await alice.Client.CreateOrganizationAsync()).Id;
        await SubscribeAsync(alice, kept);
        await SubscribeAsync(alice, cancelled);
        var firstEnd = (await alice.Client.GetFromJsonAsync<BillingResponse>($"/v1/organizations/{kept}/billing", Token))!.CurrentPeriodEnd!.Value;

        (await alice.Client.PostAsync($"/v1/organizations/{cancelled}/billing/cancel", null, Token)).EnsureSuccessStatusCode();
        await RunCycleAsync(firstEnd.AddDays(1));

        var renewed = await alice.Client.GetFromJsonAsync<BillingResponse>($"/v1/organizations/{kept}/billing", Token);
        var ended = await alice.Client.GetFromJsonAsync<BillingResponse>($"/v1/organizations/{cancelled}/billing", Token);
        Assert.Equal("pro", renewed!.Plan.Id);
        Assert.True(renewed.CurrentPeriodEnd > firstEnd.AddDays(1));
        Assert.Equal(BillingTests.UnlimitedPlan, ended!.Plan.Id);
        Assert.Equal("canceled", ended.Status);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task An_event_the_app_did_not_take_is_sent_again()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = (await alice.Client.CreateOrganizationAsync()).Id;
        await SubscribeAsync(alice, organization);
        await using (var scope = api.Services.CreateAsyncScope())
        {
            // As if the app had been down when the provider cancelled at once.
            var provider = scope.ServiceProvider.GetRequiredService<SimulatedProviderDbContext>();
            var subscription = await provider.Subscriptions.SingleAsync(item => item.OrganizationId == organization, Token);
            subscription.Status = SubscriptionStatus.Canceled;
            provider.Events.Add(new SimulatedEvent { Id = SimulatedBilling.NewId("evt_sim_"), Type = "subscription.deleted", SubscriptionId = subscription.Id, CreatedAt = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow() });
            await provider.SaveChangesAsync(Token);
        }

        Assert.Equal("pro", (await alice.Client.GetFromJsonAsync<BillingResponse>($"/v1/organizations/{organization}/billing", Token))!.Plan.Id);
        await RunCycleAsync(api.Services.GetRequiredService<TimeProvider>().GetUtcNow());

        Assert.Equal(BillingTests.UnlimitedPlan, (await alice.Client.GetFromJsonAsync<BillingResponse>($"/v1/organizations/{organization}/billing", Token))!.Plan.Id);
        alice.Client.Dispose();
    }

    [Fact]
    public void The_simulated_provider_refuses_to_start_in_production_unless_allowed()
    {
        var production = new SimulatedBillingGuard(new FakeEnvironment(Environments.Production));
        var development = new SimulatedBillingGuard(new FakeEnvironment(Environments.Development));
        var allowed = new BillingOptions { Simulated = { AllowInProduction = true } };

        Assert.True(production.Validate(null, new BillingOptions()).Failed);
        Assert.True(production.Validate(null, allowed).Succeeded);
        Assert.True(development.Validate(null, new BillingOptions()).Succeeded);
    }

    private static async Task<string> StartCheckoutAsync(TestUser owner, Guid organization)
    {
        var response = await owner.Client.PostAsJsonAsync($"/v1/organizations/{organization}/billing/checkout", new { planId = "pro" }, Token);
        response.EnsureSuccessStatusCode();
        var url = (await response.Content.ReadFromJsonAsync<CheckoutResponse>(Token))!.Url;
        return url[(url.IndexOf("checkout=", StringComparison.Ordinal) + "checkout=".Length)..];
    }

    private async Task SubscribeAsync(TestUser owner, Guid organization)
    {
        var checkout = await StartCheckoutAsync(owner, organization);
        using var payer = api.CreateClient();
        (await payer.PostAsJsonAsync($"/v1/billing/simulated/checkouts/{checkout}/pay", new { cardNumber = "4242424242424242" }, Token)).EnsureSuccessStatusCode();
    }

    private async Task RunCycleAsync(DateTimeOffset now)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var cycle = scope.ServiceProvider.GetRequiredService<SimulatedProviderCycle>();
        await cycle.RenewDueAsync(now, Token);
        await cycle.DeliverPendingAsync(Token);
    }

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "MyProject.Api";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
