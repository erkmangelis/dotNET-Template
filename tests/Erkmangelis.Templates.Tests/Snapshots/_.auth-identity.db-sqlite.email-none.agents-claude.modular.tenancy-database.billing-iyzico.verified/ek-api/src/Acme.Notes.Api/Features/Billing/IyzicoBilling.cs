using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Acme.Notes.Api.Features.Billing;

/// <summary>iyzico settings, bound from <c>Billing:Iyzico</c>. Keep the keys in user secrets or the environment.</summary>
internal sealed class IyzicoOptions
{
    public string? ApiKey { get; set; }

    public string? SecretKey { get; set; }

    /// <summary>The merchant id from the iyzico panel. Webhook signatures include it.</summary>
    public string? MerchantId { get; set; }

    /// <summary>The API's address: <c>https://sandbox-api.iyzipay.com</c> for the sandbox, <c>https://api.iyzipay.com</c> for real payments.</summary>
    [Required]
    public Uri BaseUrl { get; set; } = new("https://api.iyzipay.com");

    /// <summary>This API's public address of <c>/v1/billing/iyzico/callback</c>, where iyzico posts the customer back after the checkout form.</summary>
    [Url]
    public string CallbackUrl { get; set; } = "https://localhost/v1/billing/iyzico/callback";

    /// <summary>Where the callback then sends the customer's browser. <c>?status=success</c> or <c>?status=failure</c> is added.</summary>
    [Url]
    public string ReturnUrl { get; set; } = "https://localhost/billing";

    /// <summary>The checkout form's language: <c>tr</c> or <c>en</c>.</summary>
    [RegularExpression("^(tr|en)$")]
    public string Locale { get; set; } = "tr";
}

/// <summary>
/// iyzico subscriptions through its HTTP API (v2, IYZWSv2 signed requests): the hosted checkout form
/// for the first payment, cancelling, and subscription notifications to hear about renewals and
/// failed payments. Customers have no self-service portal, so this app offers cancel itself.
/// See docs/billing.md.
/// </summary>
internal sealed class IyzicoBilling(HttpClient http, IOptions<BillingOptions> options) : IBillingProvider
{
    public const string ClientName = "iyzico";
    public const string SignatureHeader = "X-IYZ-SIGNATURE-V3";
    public static readonly string[] ApiHosts = ["api.iyzipay.com", "sandbox-api.iyzipay.com"];

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private IyzicoOptions Settings => options.Value.Iyzico;

    public string Name => ClientName;

    public bool IsConfigured =>
        !string.IsNullOrEmpty(Settings.ApiKey) && !string.IsNullOrEmpty(Settings.SecretKey) && !string.IsNullOrEmpty(Settings.MerchantId);

    public async Task<CheckoutStarted> StartCheckoutAsync(CheckoutStart checkout, CancellationToken cancellationToken)
    {
        var customer = checkout.Request.Customer!;
        var address = new
        {
            contactName = $"{customer.Name} {customer.Surname}",
            address = customer.Address,
            city = customer.City,
            country = customer.Country,
            zipCode = customer.ZipCode,
        };
        using var result = await SendAsync(HttpMethod.Post, "/v2/subscription/checkoutform/initialize", new
        {
            locale = Settings.Locale,
            conversationId = checkout.OrganizationId.ToString(),
            callbackUrl = Settings.CallbackUrl,
            pricingPlanReferenceCode = checkout.Price,
            subscriptionInitialStatus = "ACTIVE",
            customer = new
            {
                name = customer.Name,
                surname = customer.Surname,
                email = customer.Email,
                gsmNumber = customer.GsmNumber,
                identityNumber = customer.IdentityNumber,
                billingAddress = address,
                shippingAddress = address,
            },
        }, cancellationToken);
        var root = result.RootElement;
        return new CheckoutStarted(Text(root, "token")!, new CheckoutResponse(Text(root, "token")!, Text(root, "checkoutFormContent")!));
    }

    /// <summary>The subscription a finished checkout form made, read with the form's token.</summary>
    public async Task<ProviderSubscription> CompleteCheckoutAsync(string token, CancellationToken cancellationToken)
    {
        using var result = await SendAsync(HttpMethod.Get, $"/v2/subscription/checkoutform/{Uri.EscapeDataString(token)}", null, cancellationToken);
        return ToSubscription(result.RootElement.GetProperty("data"));
    }

    public async Task CancelAsync(Subscription subscription, CancellationToken cancellationToken)
    {
        using var _ = await SendAsync(HttpMethod.Post, $"/v2/subscription/subscriptions/{Uri.EscapeDataString(subscription.ProviderSubscriptionId!)}/cancel", new { }, cancellationToken);
    }

    public BillingNotification? ReadWebhook(IHeaderDictionary headers, byte[] body)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var type = Text(root, "iyziEventType");
        var subscription = Text(root, "subscriptionReferenceCode");
        var order = Text(root, "orderReferenceCode");
        if (type is null || subscription is null
            || !VerifySignature(Settings.SecretKey!, Settings.MerchantId!, headers[SignatureHeader].ToString(), type, subscription, order, Text(root, "customerReferenceCode")))
        {
            return null;
        }

        // The same notification keeps its reference code when iyzico sends it again.
        var eventId = Text(root, "iyziReferenceCode") ?? $"{type}:{order}";
        return new BillingNotification(eventId, type, subscription);
    }

    public async Task<ProviderSubscription?> FindSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken)
    {
        using var result = await SendAsync(HttpMethod.Get, $"/v2/subscription/subscriptions/{Uri.EscapeDataString(subscriptionId)}", null, cancellationToken);
        return ToSubscription(result.RootElement.GetProperty("data"));
    }

    /// <summary>
    /// Checks <c>X-IYZ-SIGNATURE-V3</c> on a subscription notification: the lower-case hex HMAC-SHA256,
    /// keyed with the secret key, of merchant id, secret key, event type, subscription, order and
    /// customer reference codes, joined in that order.
    /// </summary>
    public static bool VerifySignature(string secretKey, string merchantId, string? signature, string eventType, string subscription, string? order, string? customer)
    {
        if (string.IsNullOrEmpty(signature) || signature.Length != 64)
        {
            return false;
        }

        byte[] received;
        try
        {
            received = Convert.FromHexString(signature);
        }
        catch (FormatException)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(received, Convert.FromHexString(Sign(secretKey, merchantId, eventType, subscription, order, customer)));
    }

    /// <summary>The <c>X-IYZ-SIGNATURE-V3</c> value iyzico would send, for tests and local tools.</summary>
    public static string Sign(string secretKey, string merchantId, string eventType, string subscription, string? order, string? customer) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(secretKey),
            Encoding.UTF8.GetBytes(merchantId + secretKey + eventType + subscription + order + customer)));

    /// <summary>
    /// The IYZWSv2 <c>Authorization</c> value: Base64 of <c>apiKey:…&amp;randomKey:…&amp;signature:…</c>, where the
    /// signature is the hex HMAC-SHA256, keyed with the secret key, of the random key, the path and the body.
    /// </summary>
    public static string Authorization(string apiKey, string secretKey, string randomKey, string path, string body)
    {
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secretKey), Encoding.UTF8.GetBytes(randomKey + path + body)));
        return "IYZWSv2 " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"apiKey:{apiKey}&randomKey:{randomKey}&signature:{signature}"));
    }

    public static SubscriptionStatus ToStatus(string? status) => status switch
    {
        "ACTIVE" => SubscriptionStatus.Active,
        // A renewal payment failed; iyzico retries it.
        "UNPAID" => SubscriptionStatus.PastDue,
        "PENDING" => SubscriptionStatus.Paused,
        // CANCELED, EXPIRED, and UPGRADED (replaced by a subscription to another plan).
        _ => SubscriptionStatus.Canceled,
    };

    private static ProviderSubscription ToSubscription(JsonElement data) => new(
        Text(data, "referenceCode") ?? throw new BillingProviderException("iyzico returned a subscription without a reference code."),
        OrganizationId: null,
        Text(data, "customerReferenceCode"),
        Text(data, "pricingPlanReferenceCode"),
        ToStatus(Text(data, "subscriptionStatus")),
        data.TryGetProperty("endDate", out var end) && end.ValueKind == JsonValueKind.Number ? DateTimeOffset.FromUnixTimeMilliseconds(end.GetInt64()) : null,
        CancelAtPeriodEnd: false);

    private async Task<JsonDocument> SendAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        var json = body is null ? "" : JsonSerializer.Serialize(body, _json);
        // Any value that does not repeat: iyzico signs it into the request.
        var randomKey = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
        using var request = new HttpRequestMessage(method, new Uri(Settings.BaseUrl, path));
        request.Headers.TryAddWithoutValidation("Authorization", Authorization(Settings.ApiKey!, Settings.SecretKey!, randomKey, path, json));
        request.Headers.Add("x-iyzi-rnd", randomKey);
        if (body is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            throw new BillingProviderException($"iyzico could not be reached: {exception.Message}", exception);
        }

        using (response)
        {
            JsonDocument document;
            try
            {
                document = await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken)
                    ?? throw new BillingProviderException($"iyzico answered {(int)response.StatusCode} with no body.");
            }
            catch (JsonException exception)
            {
                throw new BillingProviderException($"iyzico answered {(int)response.StatusCode} with a body that is not JSON.", exception);
            }

            // iyzico reports failures in the body, sometimes with 200.
            if (!response.IsSuccessStatusCode || Text(document.RootElement, "status") != "success")
            {
                var message = Text(document.RootElement, "errorMessage") ?? response.ReasonPhrase;
                document.Dispose();
                throw new BillingProviderException($"iyzico answered {(int)response.StatusCode} to {method} {path}: {message}");
            }

            return document;
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
