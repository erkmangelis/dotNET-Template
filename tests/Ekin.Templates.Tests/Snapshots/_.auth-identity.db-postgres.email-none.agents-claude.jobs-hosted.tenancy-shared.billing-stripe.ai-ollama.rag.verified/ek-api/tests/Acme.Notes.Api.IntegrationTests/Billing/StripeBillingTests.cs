using System.Net;
using System.Net.Http.Json;
using System.Text;

namespace Acme.Notes.Api.IntegrationTests.Billing;

/// <summary>
/// Stripe, end to end against a fake of its API: checkout, the portal, cancelling, and signed
/// webhooks that keep the subscription in step whatever order they arrive in.
/// </summary>
public sealed class StripeBillingTests(ApiFactory api)
{
    public const string WebhookSecret = "whsec_test_secret_for_integration_tests";
    public const string ProPrice = "price_test_pro";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_owner_starts_checkout_for_a_plan_with_a_price()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = (await alice.Client.CreateOrganizationAsync()).Id;
        var session = $"cs_test_{Guid.NewGuid():N}";
        api.BillingApi.Respond(HttpMethod.Post, "/v1/checkout/sessions", $$"""{"id":"{{session}}","url":"https://checkout.stripe.com/c/pay/{{session}}"}""");

        var response = await alice.Client.PostAsJsonAsync($"/v1/organizations/{organization}/billing/checkout", new { planId = "pro" }, Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.EndsWith(session, (await response.Content.ReadFromJsonAsync<CheckoutResponse>(Token))!.Url, StringComparison.Ordinal);
        var sent = api.BillingApi.To(HttpMethod.Post, "/v1/checkout/sessions").Last(request => request.Body.Contains(organization.ToString(), StringComparison.Ordinal));
        Assert.Contains($"line_items%5B0%5D%5Bprice%5D={ProPrice}", sent.Body, StringComparison.Ordinal);
        Assert.Contains($"subscription_data%5Bmetadata%5D%5Borganization_id%5D={organization}", sent.Body, StringComparison.Ordinal);
        Assert.Equal("Bearer sk_test_fake", sent.Authorization);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task Checkout_is_for_owners_and_for_plans_that_can_be_bought()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var bob = await TestUsers.SignInNewUserAsync(api);
        var organization = (await alice.Client.CreateOrganizationAsync()).Id;
        (await bob.Client.AcceptAsync(await alice.Client.InviteAsync(organization, bob.Email, OrganizationRoles.Admin))).EnsureSuccessStatusCode();

        var byAdmin = await bob.Client.PostAsJsonAsync($"/v1/organizations/{organization}/billing/checkout", new { planId = "pro" }, Token);
        var freePlan = await alice.Client.PostAsJsonAsync($"/v1/organizations/{organization}/billing/checkout", new { planId = "free" }, Token);

        Assert.Equal(HttpStatusCode.Forbidden, byAdmin.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, freePlan.StatusCode);
        alice.Client.Dispose();
        bob.Client.Dispose();
    }

    [Fact]
    public async Task A_webhook_puts_the_organization_on_its_subscriptions_plan()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = (await alice.Client.CreateOrganizationAsync()).Id;
        var subscription = Subscribe(organization, "active", periodEnd: 1_900_000_000);

        var response = await SendWebhookAsync("customer.subscription.created", subscription);
        var billing = await alice.Client.GetFromJsonAsync<BillingResponse>($"/v1/organizations/{organization}/billing", Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(("pro", "active", "stripe"), (billing!.Plan.Id, billing.Status, billing.Provider));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_900_000_000), billing.CurrentPeriodEnd);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task The_subscription_is_read_again_so_an_old_webhook_cannot_undo_a_newer_state()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = (await alice.Client.CreateOrganizationAsync()).Id;
        var subscription = Subscribe(organization, "active");
        (await SendWebhookAsync("customer.subscription.created", subscription)).EnsureSuccessStatusCode();

        // Stripe now says canceled; a late "updated" webhook from before still reads the current state.
        Subscribe(organization, "canceled", id: subscription);
        (await SendWebhookAsync("customer.subscription.updated", subscription)).EnsureSuccessStatusCode();
        var billing = await alice.Client.GetFromJsonAsync<BillingResponse>($"/v1/organizations/{organization}/billing", Token);

        Assert.Equal("canceled", billing!.Status);
        Assert.Equal(BillingTests.UnlimitedPlan, billing.Plan.Id);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task A_failed_payment_keeps_the_plan_while_stripe_retries()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = (await alice.Client.CreateOrganizationAsync()).Id;
        var subscription = Subscribe(organization, "past_due");

        (await SendWebhookAsync("customer.subscription.updated", subscription)).EnsureSuccessStatusCode();
        var billing = await alice.Client.GetFromJsonAsync<BillingResponse>($"/v1/organizations/{organization}/billing", Token);

        Assert.Equal(("pro", "past_due"), (billing!.Plan.Id, billing.Status));
        alice.Client.Dispose();
    }

    [Fact]
    public async Task The_same_webhook_twice_is_applied_once()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = (await alice.Client.CreateOrganizationAsync()).Id;
        var subscription = Subscribe(organization, "active");
        var eventId = $"evt_{Guid.NewGuid():N}";

        var first = await SendWebhookAsync("customer.subscription.created", subscription, eventId);
        var again = await SendWebhookAsync("customer.subscription.created", subscription, eventId);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Single(api.BillingApi.To(HttpMethod.Get, $"/v1/subscriptions/{subscription}"));
        alice.Client.Dispose();
    }

    [Theory]
    [InlineData("wrong secret", 0)]
    [InlineData(WebhookSecret, -600)]
    public async Task A_webhook_with_a_wrong_signature_or_an_old_timestamp_is_refused(string secret, int ageSeconds)
    {
        var body = Event($"evt_{Guid.NewGuid():N}", "customer.subscription.updated", $"sub_{Guid.NewGuid():N}");

        var response = await PostWebhookAsync(body, StripeBilling.Sign(secret, DateTimeOffset.UtcNow.AddSeconds(ageSeconds).ToUnixTimeSeconds(), Encoding.UTF8.GetBytes(body)));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task An_owner_cancels_at_the_end_of_the_period_and_opens_the_portal()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = (await alice.Client.CreateOrganizationAsync()).Id;
        var subscription = Subscribe(organization, "active");
        (await SendWebhookAsync("customer.subscription.created", subscription)).EnsureSuccessStatusCode();
        api.BillingApi.Respond(HttpMethod.Post, $"/v1/subscriptions/{subscription}", "{}");
        Subscribe(organization, "active", id: subscription, cancelAtPeriodEnd: true);
        api.BillingApi.Respond(HttpMethod.Post, "/v1/billing_portal/sessions", """{"url":"https://billing.stripe.com/p/session/test"}""");

        var cancelled = await alice.Client.PostAsync($"/v1/organizations/{organization}/billing/cancel", null, Token);
        var portal = await alice.Client.PostAsync($"/v1/organizations/{organization}/billing/portal", null, Token);

        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        var billing = (await cancelled.Content.ReadFromJsonAsync<BillingResponse>(Token))!;
        Assert.True(billing.CancelAtPeriodEnd);
        Assert.Equal("pro", billing.Plan.Id);
        Assert.Contains("cancel_at_period_end=true", api.BillingApi.To(HttpMethod.Post, $"/v1/subscriptions/{subscription}").Single().Body, StringComparison.Ordinal);
        Assert.Equal("https://billing.stripe.com/p/session/test", (await portal.Content.ReadFromJsonAsync<PortalResponse>(Token))!.Url);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task An_organization_with_a_subscription_cannot_start_another_or_be_assigned_a_plan()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var admin = await TestUsers.SignInNewUserAsync(api, Roles.Admin);
        var organization = (await alice.Client.CreateOrganizationAsync()).Id;
        (await SendWebhookAsync("customer.subscription.created", Subscribe(organization, "active"))).EnsureSuccessStatusCode();

        var checkout = await alice.Client.PostAsJsonAsync($"/v1/organizations/{organization}/billing/checkout", new { planId = "pro" }, Token);
        var assigned = await admin.Client.PutAsJsonAsync($"/v1/admin/organizations/{organization}/plan", new { planId = BillingTests.TinyPlan }, Token);

        Assert.Equal(HttpStatusCode.Conflict, checkout.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, assigned.StatusCode);
        alice.Client.Dispose();
        admin.Client.Dispose();
    }

    /// <summary>Makes the fake Stripe answer for a subscription of <paramref name="organization"/>'s on the pro price. Returns its id.</summary>
    private string Subscribe(Guid organization, string status, string? id = null, long periodEnd = 1_800_000_000, bool cancelAtPeriodEnd = false)
    {
        id ??= $"sub_{Guid.NewGuid():N}";
        api.BillingApi.Respond(HttpMethod.Get, $"/v1/subscriptions/{id}", $$"""
            {
              "id": "{{id}}",
              "object": "subscription",
              "status": "{{status}}",
              "customer": "cus_{{organization:N}}",
              "cancel_at_period_end": {{(cancelAtPeriodEnd ? "true" : "false")}},
              "metadata": { "organization_id": "{{organization}}" },
              "items": { "data": [ { "price": { "id": "{{ProPrice}}" }, "current_period_end": {{periodEnd}} } ] }
            }
            """);
        return id;
    }

    private Task<HttpResponseMessage> SendWebhookAsync(string type, string subscription, string? eventId = null)
    {
        var body = Event(eventId ?? $"evt_{Guid.NewGuid():N}", type, subscription);
        return PostWebhookAsync(body, StripeBilling.Sign(WebhookSecret, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Encoding.UTF8.GetBytes(body)));
    }

    private async Task<HttpResponseMessage> PostWebhookAsync(string body, string signature)
    {
        using var client = api.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/billing/webhooks/stripe") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add(StripeBilling.SignatureHeader, signature);
        return await client.SendAsync(request, Token);
    }

    private static string Event(string id, string type, string subscription) =>
        $$"""{"id":"{{id}}","object":"event","type":"{{type}}","created":{{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}},"data":{"object":{"id":"{{subscription}}","object":"subscription"} } }""";
}
