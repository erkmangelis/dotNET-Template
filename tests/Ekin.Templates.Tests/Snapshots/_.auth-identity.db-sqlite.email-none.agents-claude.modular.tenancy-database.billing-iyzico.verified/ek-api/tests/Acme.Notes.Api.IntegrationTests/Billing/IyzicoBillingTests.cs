using System.Net;
using System.Net.Http.Json;
using System.Text;

namespace Acme.Notes.Api.IntegrationTests.Billing;

/// <summary>
/// iyzico, end to end against a fake of its API: the checkout form, its callback, cancelling, and
/// signed subscription notifications.
/// </summary>
public sealed class IyzicoBillingTests(ApiFactory api)
{
    public const string ApiKey = "sandbox-test-api-key";
    public const string SecretKey = "sandbox-test-secret-key";
    public const string MerchantId = "123456";
    public const string ProPlanReference = "pricing-plan-pro";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_owner_starts_the_checkout_form_with_signed_requests()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = (await alice.Client.CreateOrganizationAsync()).Id;
        var token = $"token-{Guid.NewGuid():N}";
        api.BillingApi.Respond(HttpMethod.Post, "/v2/subscription/checkoutform/initialize", $$"""{"status":"success","token":"{{token}}","checkoutFormContent":"<script>form</script>"}""");

        var response = await alice.Client.PostAsJsonAsync($"/v1/organizations/{organization}/billing/checkout", new { planId = "pro", customer = Customer() }, Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(token, (await response.Content.ReadFromJsonAsync<CheckoutResponse>(Token))!.Token);
        var sent = api.BillingApi.To(HttpMethod.Post, "/v2/subscription/checkoutform/initialize").Last(request => request.Body.Contains(organization.ToString(), StringComparison.Ordinal));
        Assert.Contains(ProPlanReference, sent.Body, StringComparison.Ordinal);
        // The signature covers the random key, the path and the exact body sent.
        Assert.Equal(IyzicoBilling.Authorization(ApiKey, SecretKey, sent.RandomKey!, sent.Path, sent.Body), sent.Authorization);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task Checkout_needs_the_customer_iyzico_bills()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = (await alice.Client.CreateOrganizationAsync()).Id;

        var response = await alice.Client.PostAsJsonAsync($"/v1/organizations/{organization}/billing/checkout", new { planId = "pro" }, Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        alice.Client.Dispose();
    }

    [Fact]
    public async Task The_callback_reads_the_result_from_iyzico_and_puts_the_organization_on_the_plan()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = (await alice.Client.CreateOrganizationAsync()).Id;
        await CheckoutAsync(alice, organization);

        var billing = await alice.Client.GetFromJsonAsync<BillingResponse>($"/v1/organizations/{organization}/billing", Token);

        Assert.Equal(("pro", "active", "iyzico"), (billing!.Plan.Id, billing.Status, billing.Provider));
        alice.Client.Dispose();
    }

    [Fact]
    public async Task A_callback_with_a_token_this_app_did_not_issue_changes_nothing()
    {
        using var browser = api.CreateClient(new() { AllowAutoRedirect = false });

        var response = await browser.PostAsync("/v1/billing/iyzico/callback", new FormUrlEncodedContent([new("token", "made-up")]), Token);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.EndsWith("status=failure", response.Headers.Location!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_renewal_notification_marks_the_subscription_past_due()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = (await alice.Client.CreateOrganizationAsync()).Id;
        var subscription = await CheckoutAsync(alice, organization);
        RespondSubscription(subscription, "UNPAID");

        var response = await NotifyAsync("subscription.order.failure", subscription);
        var billing = await alice.Client.GetFromJsonAsync<BillingResponse>($"/v1/organizations/{organization}/billing", Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(("pro", "past_due"), (billing!.Plan.Id, billing.Status));
        alice.Client.Dispose();
    }

    [Fact]
    public async Task A_notification_with_a_wrong_signature_is_refused()
    {
        var body = Notification("subscription.order.success", "sub-ref", "order-ref", "customer-ref", Guid.NewGuid().ToString());

        var response = await PostNotificationAsync(body, IyzicoBilling.Sign("wrong-secret", MerchantId, "subscription.order.success", "sub-ref", "order-ref", "customer-ref"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_notification_for_a_subscription_no_organization_has_yet_is_left_for_iyzico_to_send_again()
    {
        var subscription = $"sub-{Guid.NewGuid():N}";
        RespondSubscription(subscription, "ACTIVE");

        var response = await NotifyAsync("subscription.order.success", subscription);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task An_owner_cancels_and_the_organization_returns_to_the_default_plan()
    {
        var alice = await TestUsers.SignInNewUserAsync(api);
        var organization = (await alice.Client.CreateOrganizationAsync()).Id;
        var subscription = await CheckoutAsync(alice, organization);
        api.BillingApi.Respond(HttpMethod.Post, $"/v2/subscription/subscriptions/{subscription}/cancel", """{"status":"success"}""");
        RespondSubscription(subscription, "CANCELED");

        var cancelled = await alice.Client.PostAsync($"/v1/organizations/{organization}/billing/cancel", null, Token);

        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        var billing = (await cancelled.Content.ReadFromJsonAsync<BillingResponse>(Token))!;
        Assert.Equal(("canceled", BillingTests.UnlimitedPlan), (billing.Status, billing.Plan.Id));
        alice.Client.Dispose();
    }

    /// <summary>Runs a checkout through the form's callback. Returns the subscription's reference code.</summary>
    private async Task<string> CheckoutAsync(TestUser owner, Guid organization)
    {
        var token = $"token-{Guid.NewGuid():N}";
        var subscription = $"sub-{Guid.NewGuid():N}";
        api.BillingApi.Respond(HttpMethod.Post, "/v2/subscription/checkoutform/initialize", $$"""{"status":"success","token":"{{token}}","checkoutFormContent":"<script></script>"}""");
        (await owner.Client.PostAsJsonAsync($"/v1/organizations/{organization}/billing/checkout", new { planId = "pro", customer = Customer() }, Token)).EnsureSuccessStatusCode();
        api.BillingApi.Respond(HttpMethod.Get, $"/v2/subscription/checkoutform/{token}", $$"""
            {"status":"success","token":"{{token}}","data":{"referenceCode":"{{subscription}}","customerReferenceCode":"customer-{{organization:N}}","pricingPlanReferenceCode":"{{ProPlanReference}}","subscriptionStatus":"ACTIVE"} }
            """);

        using var browser = api.CreateClient(new() { AllowAutoRedirect = false });
        var back = await browser.PostAsync("/v1/billing/iyzico/callback", new FormUrlEncodedContent([new("token", token)]), Token);
        Assert.EndsWith("status=success", back.Headers.Location!.ToString(), StringComparison.Ordinal);
        return subscription;
    }

    private void RespondSubscription(string subscription, string status) =>
        api.BillingApi.Respond(HttpMethod.Get, $"/v2/subscription/subscriptions/{subscription}", $$"""
            {"status":"success","data":{"referenceCode":"{{subscription}}","customerReferenceCode":"customer","pricingPlanReferenceCode":"{{ProPlanReference}}","subscriptionStatus":"{{status}}"} }
            """);

    private Task<HttpResponseMessage> NotifyAsync(string type, string subscription)
    {
        var order = $"order-{Guid.NewGuid():N}";
        var body = Notification(type, subscription, order, "customer", Guid.NewGuid().ToString());
        return PostNotificationAsync(body, IyzicoBilling.Sign(SecretKey, MerchantId, type, subscription, order, "customer"));
    }

    private async Task<HttpResponseMessage> PostNotificationAsync(string body, string signature)
    {
        using var client = api.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/billing/webhooks/iyzico") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add(IyzicoBilling.SignatureHeader, signature);
        return await client.SendAsync(request, Token);
    }

    private static string Notification(string type, string subscription, string order, string customer, string reference) =>
        $$"""{"orderReferenceCode":"{{order}}","customerReferenceCode":"{{customer}}","subscriptionReferenceCode":"{{subscription}}","iyziReferenceCode":"{{reference}}","iyziEventType":"{{type}}","iyziEventTime":{{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}}}""";

    private static object Customer() => new
    {
        name = "Ayşe",
        surname = "Yılmaz",
        email = $"ayse-{Guid.NewGuid():N}@example.com",
        gsmNumber = "+905555555555",
        identityNumber = "11111111111",
        address = "Nidakule Göztepe, Merdivenköy Mah. Bora Sok. No:1",
        city = "Istanbul",
        country = "Turkey",
        zipCode = "34732",
    };
}
