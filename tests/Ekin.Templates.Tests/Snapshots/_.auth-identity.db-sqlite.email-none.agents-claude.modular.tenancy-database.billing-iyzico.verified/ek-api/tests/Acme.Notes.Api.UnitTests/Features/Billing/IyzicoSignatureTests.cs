using System.Text;

namespace Acme.Notes.Api.UnitTests.Features.Billing;

public sealed class IyzicoSignatureTests
{
    private const string SecretKey = "secret-key";
    private const string MerchantId = "merchant-1";

    [Fact]
    public void Notification_signatures_join_the_fields_in_iyzicos_order()
    {
        // Worked out separately: hex HMAC-SHA256 keyed with the secret key of
        // merchant id + secret key + event type + subscription + order + customer reference codes.
        Assert.Equal(
            "a5d9d808b17c945672fdb85b79645903dc7f9f63e04feadf07b5b22278db24a0",
            IyzicoBilling.Sign(SecretKey, MerchantId, "subscription.order.success", "sub-ref", "order-ref", "cust-ref"));
    }

    [Fact]
    public void A_correct_signature_verifies_in_either_case()
    {
        var signature = IyzicoBilling.Sign(SecretKey, MerchantId, "subscription.order.success", "sub-ref", "order-ref", "cust-ref");

        Assert.True(IyzicoBilling.VerifySignature(SecretKey, MerchantId, signature, "subscription.order.success", "sub-ref", "order-ref", "cust-ref"));
        Assert.True(IyzicoBilling.VerifySignature(SecretKey, MerchantId, signature.ToUpperInvariant(), "subscription.order.success", "sub-ref", "order-ref", "cust-ref"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("a5d9")]
    [InlineData("zzd9d808b17c945672fdb85b79645903dc7f9f63e04feadf07b5b22278db24a0")]
    public void A_missing_or_malformed_signature_does_not_verify(string? signature)
    {
        Assert.False(IyzicoBilling.VerifySignature(SecretKey, MerchantId, signature, "subscription.order.success", "sub-ref", "order-ref", "cust-ref"));
    }

    [Fact]
    public void Another_event_type_does_not_verify()
    {
        var signature = IyzicoBilling.Sign(SecretKey, MerchantId, "subscription.order.success", "sub-ref", "order-ref", "cust-ref");

        Assert.False(IyzicoBilling.VerifySignature(SecretKey, MerchantId, signature, "subscription.order.failure", "sub-ref", "order-ref", "cust-ref"));
    }

    [Fact]
    public void Requests_are_signed_the_IYZWSv2_way()
    {
        var header = IyzicoBilling.Authorization("api-key", SecretKey, "123456789", "/payment/bin/check", """{"binNumber":"589004"}""");

        // Worked out separately from the formula in iyzico's HMACSHA256 authentication guide.
        Assert.Equal("IYZWSv2 YXBpS2V5OmFwaS1rZXkmcmFuZG9tS2V5OjEyMzQ1Njc4OSZzaWduYXR1cmU6ZGQ0Yjg2M2MyOGJjNmNlMWUwM2RhYjlhYzU2ODBkZTMyM2NjZGVlY2ZhZjdjZjg2MjMxMGNlNDliMzYyMzcyYg==", header);
        Assert.StartsWith("apiKey:api-key&randomKey:123456789&signature:", Encoding.UTF8.GetString(Convert.FromBase64String(header["IYZWSv2 ".Length..])), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ACTIVE", nameof(SubscriptionStatus.Active))]
    [InlineData("UNPAID", nameof(SubscriptionStatus.PastDue))]
    [InlineData("PENDING", nameof(SubscriptionStatus.Paused))]
    [InlineData("UPGRADED", nameof(SubscriptionStatus.Canceled))]
    [InlineData("CANCELED", nameof(SubscriptionStatus.Canceled))]
    [InlineData("EXPIRED", nameof(SubscriptionStatus.Canceled))]
    public void Iyzico_states_map_to_the_apps(string status, string expected)
    {
        Assert.Equal(expected, IyzicoBilling.ToStatus(status).ToString());
    }
}
