using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Acme.Notes.Api.Features.Billing;

/// <summary>Stripe settings, bound from <c>Billing:Stripe</c>. Keep the keys in user secrets or the environment.</summary>
internal sealed class StripeOptions
{
    /// <summary>The secret API key (<c>sk_test_…</c> or <c>sk_live_…</c>), or a restricted key with Checkout, Billing portal and Subscriptions write access.</summary>
    public string? SecretKey { get; set; }

    /// <summary>The webhook endpoint's signing secrets (<c>whsec_…</c>). Two while one is being rolled.</summary>
    public string[] WebhookSecrets { get; set; } = [];

    /// <summary>The Stripe API version to ask for, such as <c>2025-03-31.basil</c>. Empty for the account's default.</summary>
    public string? ApiVersion { get; set; }

    /// <summary>Where Checkout sends the customer after paying. Stripe fills in <c>{CHECKOUT_SESSION_ID}</c>.</summary>
    [Url]
    public string SuccessUrl { get; set; } = "https://localhost/billing/success?session={CHECKOUT_SESSION_ID}";

    /// <summary>Where Checkout sends the customer who turns back.</summary>
    [Url]
    public string CancelUrl { get; set; } = "https://localhost/billing";

    /// <summary>Where the customer portal's back link goes.</summary>
    [Url]
    public string PortalReturnUrl { get; set; } = "https://localhost/billing";

    /// <summary>How old a webhook's signed timestamp may be before it is refused as a replay.</summary>
    [Range(1, 3600)]
    public int ToleranceSeconds { get; set; } = 300;
}

/// <summary>
/// Stripe Billing through its HTTP API: Checkout for the first payment, the customer portal for
/// cards, invoices, plan changes and cancelling, and webhooks to hear about every change. Plain
/// HTTP rather than the Stripe.net package keeps the API version a setting rather than a package
/// upgrade; see docs/billing.md.
/// </summary>
internal sealed class StripeBilling(HttpClient http, IOptions<BillingOptions> options, TimeProvider time) : IBillingProvider
{
    public const string ClientName = "stripe";
    public const string ApiHost = "api.stripe.com";
    public const string SignatureHeader = "Stripe-Signature";

    /// <summary>The metadata key on Stripe subscriptions that names the organization.</summary>
    public const string OrganizationMetadataKey = "organization_id";

    private StripeOptions Settings => options.Value.Stripe;

    public string Name => ClientName;

    public bool IsConfigured => !string.IsNullOrEmpty(Settings.SecretKey) && Settings.WebhookSecrets.Any(secret => !string.IsNullOrEmpty(secret));

    public async Task<CheckoutStarted> StartCheckoutAsync(CheckoutStart checkout, CancellationToken cancellationToken)
    {
        var organization = checkout.OrganizationId.ToString();
        var form = new List<KeyValuePair<string, string>>
        {
            new("mode", "subscription"),
            new("line_items[0][price]", checkout.Price),
            new("line_items[0][quantity]", "1"),
            new("success_url", Settings.SuccessUrl),
            new("cancel_url", Settings.CancelUrl),
            new("client_reference_id", organization),
            // On the subscription, so every later webhook says whose it is.
            new($"subscription_data[metadata][{OrganizationMetadataKey}]", organization),
            new($"metadata[{OrganizationMetadataKey}]", organization),
        };
        if (checkout.CustomerId is { } customer)
        {
            form.Add(new("customer", customer));
        }

        using var session = await SendAsync(HttpMethod.Post, "v1/checkout/sessions", form, cancellationToken);
        var root = session.RootElement;
        return new CheckoutStarted(Text(root, "id")!, new CheckoutResponse(Text(root, "url")!));
    }

    /// <summary>A link to the customer portal, where the customer manages cards, invoices, the plan and cancelling.</summary>
    public async Task<string> PortalUrlAsync(string customerId, CancellationToken cancellationToken)
    {
        using var session = await SendAsync(
            HttpMethod.Post,
            "v1/billing_portal/sessions",
            [new("customer", customerId), new("return_url", Settings.PortalReturnUrl)],
            cancellationToken);
        return Text(session.RootElement, "url")!;
    }

    public async Task CancelAsync(Subscription subscription, CancellationToken cancellationToken)
    {
        // At the end of the period the customer paid for, as the portal does.
        using var _ = await SendAsync(
            HttpMethod.Post,
            $"v1/subscriptions/{Uri.EscapeDataString(subscription.ProviderSubscriptionId!)}",
            [new("cancel_at_period_end", "true")],
            cancellationToken);
    }

    public BillingNotification? ReadWebhook(IHeaderDictionary headers, byte[] body)
    {
        if (!VerifySignature(Settings.WebhookSecrets, headers[SignatureHeader].ToString(), body, time.GetUtcNow(), TimeSpan.FromSeconds(Settings.ToleranceSeconds)))
        {
            return null;
        }

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var type = Text(root, "type");
        var data = root.TryGetProperty("data", out var value) && value.TryGetProperty("object", out var item) ? item : default;
        var subscriptionId = type switch
        {
            "checkout.session.completed" or "checkout.session.async_payment_succeeded" => Text(data, "subscription"),
            _ when type?.StartsWith("customer.subscription.", StringComparison.Ordinal) == true => Text(data, "id"),
            _ => null,
        };
        return new BillingNotification(Text(root, "id") ?? throw new JsonException("A Stripe event has an id."), type, subscriptionId);
    }

    public async Task<ProviderSubscription?> FindSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken)
    {
        using var document = await SendAsync(HttpMethod.Get, $"v1/subscriptions/{Uri.EscapeDataString(subscriptionId)}", null, cancellationToken);
        var root = document.RootElement;
        var firstItem = root.TryGetProperty("items", out var items) && items.TryGetProperty("data", out var data) && data.GetArrayLength() > 0 ? data[0] : default;
        Guid? organization = root.TryGetProperty("metadata", out var metadata) && Guid.TryParse(Text(metadata, OrganizationMetadataKey), out var id) ? id : null;
        // Newer API versions keep the period on each item; older ones on the subscription.
        var periodEnd = Number(firstItem, "current_period_end") ?? Number(root, "current_period_end");
        return new ProviderSubscription(
            Text(root, "id")!,
            organization,
            Text(root, "customer"),
            firstItem.ValueKind == JsonValueKind.Object && firstItem.TryGetProperty("price", out var price) ? Text(price, "id") : null,
            ToStatus(Text(root, "status")),
            periodEnd is { } seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null,
            root.TryGetProperty("cancel_at_period_end", out var cancel) && cancel.ValueKind == JsonValueKind.True);
    }

    /// <summary>
    /// Checks <c>Stripe-Signature</c>: <c>t=&lt;unix seconds&gt;,v1=&lt;hex&gt;[,v1=…]</c>, where each <c>v1</c> is the
    /// HMAC-SHA256 of <c>{t}.{body}</c> keyed with a whole <c>whsec_…</c> secret. A timestamp further than
    /// <paramref name="tolerance"/> from <paramref name="now"/> fails, so a captured webhook cannot be replayed.
    /// </summary>
    public static bool VerifySignature(IEnumerable<string> secrets, string? header, ReadOnlySpan<byte> body, DateTimeOffset now, TimeSpan tolerance)
    {
        if (string.IsNullOrEmpty(header))
        {
            return false;
        }

        long? timestamp = null;
        var signatures = new List<byte[]>();
        foreach (var part in header.Split(',', StringSplitOptions.TrimEntries))
        {
            var (key, value) = part.IndexOf('=', StringComparison.Ordinal) is var index and > 0 ? (part[..index], part[(index + 1)..]) : (part, "");
            if (key == "t" && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
            {
                timestamp = seconds;
            }
            else if (key == "v1" && value.Length == 64)
            {
                try
                {
                    signatures.Add(Convert.FromHexString(value));
                }
                catch (FormatException)
                {
                }
            }
        }

        if (timestamp is not { } signedAt || signatures.Count == 0 || Math.Abs(now.ToUnixTimeSeconds() - signedAt) > tolerance.TotalSeconds)
        {
            return false;
        }

        var prefix = Encoding.UTF8.GetBytes($"{signedAt.ToString(CultureInfo.InvariantCulture)}.");
        var payload = new byte[prefix.Length + body.Length];
        prefix.CopyTo(payload, 0);
        body.CopyTo(payload.AsSpan(prefix.Length));
        // An empty secret would let anyone sign, so it never counts (compose passes one when unset).
        foreach (var secret in secrets.Where(secret => !string.IsNullOrEmpty(secret)))
        {
            var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), payload);
            if (signatures.Any(signature => CryptographicOperations.FixedTimeEquals(signature, expected)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The <c>Stripe-Signature</c> value Stripe would send, for tests and local tools.</summary>
    public static string Sign(string secret, long timestamp, ReadOnlySpan<byte> body)
    {
        var prefix = Encoding.UTF8.GetBytes($"{timestamp.ToString(CultureInfo.InvariantCulture)}.");
        var payload = new byte[prefix.Length + body.Length];
        prefix.CopyTo(payload, 0);
        body.CopyTo(payload.AsSpan(prefix.Length));
        return $"t={timestamp.ToString(CultureInfo.InvariantCulture)},v1={Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), payload))}";
    }

    public static SubscriptionStatus ToStatus(string? status) => status switch
    {
        "active" => SubscriptionStatus.Active,
        "trialing" => SubscriptionStatus.Trialing,
        "past_due" => SubscriptionStatus.PastDue,
        "incomplete" => SubscriptionStatus.Incomplete,
        "paused" => SubscriptionStatus.Paused,
        // "unpaid" means Stripe stopped retrying; "incomplete_expired" that the first payment never came.
        _ => SubscriptionStatus.Canceled,
    };

    private async Task<JsonDocument> SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string>>? form, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, new Uri($"https://{ApiHost}/{path}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Settings.SecretKey);
        if (!string.IsNullOrEmpty(Settings.ApiVersion))
        {
            request.Headers.Add("Stripe-Version", Settings.ApiVersion);
        }

        if (form is not null)
        {
            request.Content = new FormUrlEncodedContent(form);
        }

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            throw new BillingProviderException($"Stripe could not be reached: {exception.Message}", exception);
        }

        using (response)
        {
            var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                // Stripe's error message names the problem (a wrong price id, a revoked key) without secrets.
                var message = TryMessage(body) ?? response.ReasonPhrase;
                throw new BillingProviderException($"Stripe answered {(int)response.StatusCode} to {method} /{path}: {message}");
            }

            return JsonDocument.Parse(body);
        }
    }

    private static string? TryMessage(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.TryGetProperty("error", out var error) ? Text(error, "message") : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? Number(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt64() : null;
}
