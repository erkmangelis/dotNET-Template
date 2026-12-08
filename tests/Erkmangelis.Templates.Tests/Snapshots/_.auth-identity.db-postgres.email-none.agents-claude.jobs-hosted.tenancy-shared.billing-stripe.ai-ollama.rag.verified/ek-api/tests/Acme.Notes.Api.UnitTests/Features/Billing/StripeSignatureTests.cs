using System.Text;

namespace Acme.Notes.Api.UnitTests.Features.Billing;

public sealed class StripeSignatureTests
{
    private const string Secret = "whsec_test_secret";
    private const long Timestamp = 1614265330;
    private static readonly byte[] _body = Encoding.UTF8.GetBytes("""{"id":"evt_1"}""");
    private static readonly DateTimeOffset _now = DateTimeOffset.FromUnixTimeSeconds(Timestamp);
    private static readonly TimeSpan _tolerance = TimeSpan.FromMinutes(5);

    [Fact]
    public void Signatures_are_the_hmac_of_the_timestamp_and_body()
    {
        // Worked out separately: HMAC-SHA256("whsec_test_secret", "1614265330.{"id":"evt_1"}") in hex.
        Assert.Equal("t=1614265330,v1=e135cdbed3dda004bf8a2fb350f2541d299393c770e0b9e6e319dc595e9072aa", StripeBilling.Sign(Secret, Timestamp, _body));
    }

    [Fact]
    public void A_correct_signature_verifies()
    {
        Assert.True(StripeBilling.VerifySignature([Secret], StripeBilling.Sign(Secret, Timestamp, _body), _body, _now, _tolerance));
    }

    [Fact]
    public void Any_v1_signature_and_any_secret_may_match_while_a_secret_is_rolled()
    {
        var header = $"t={Timestamp},v1={new string('0', 64)},{StripeBilling.Sign(Secret, Timestamp, _body).Split(',')[1]},v0=ignored";

        Assert.True(StripeBilling.VerifySignature(["whsec_old", Secret], header, _body, _now, _tolerance));
    }

    [Fact]
    public void A_changed_body_does_not_verify()
    {
        var header = StripeBilling.Sign(Secret, Timestamp, _body);

        Assert.False(StripeBilling.VerifySignature([Secret], header, Encoding.UTF8.GetBytes("""{"id":"evt_2"}"""), _now, _tolerance));
    }

    [Fact]
    public void An_old_signature_does_not_verify()
    {
        Assert.False(StripeBilling.VerifySignature([Secret], StripeBilling.Sign(Secret, Timestamp, _body), _body, _now.AddMinutes(6), _tolerance));
    }

    [Fact]
    public void An_empty_secret_never_verifies_a_signature_made_with_it()
    {
        Assert.False(StripeBilling.VerifySignature([""], StripeBilling.Sign("", Timestamp, _body), _body, _now, _tolerance));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("t=1614265330")]
    [InlineData("v1=e135cdbed3dda004bf8a2fb350f2541d299393c770e0b9e6e319dc595e9072aa")]
    [InlineData("t=soon,v1=e135cdbed3dda004bf8a2fb350f2541d299393c770e0b9e6e319dc595e9072aa")]
    [InlineData("t=1614265330,v1=not-hex-not-hex-not-hex-not-hex-not-hex-not-hex-not-hex-not-hex-")]
    public void A_missing_or_malformed_header_does_not_verify(string? header)
    {
        Assert.False(StripeBilling.VerifySignature([Secret], header, _body, _now, _tolerance));
    }

    [Theory]
    [InlineData("active", nameof(SubscriptionStatus.Active))]
    [InlineData("trialing", nameof(SubscriptionStatus.Trialing))]
    [InlineData("past_due", nameof(SubscriptionStatus.PastDue))]
    [InlineData("incomplete", nameof(SubscriptionStatus.Incomplete))]
    [InlineData("paused", nameof(SubscriptionStatus.Paused))]
    [InlineData("unpaid", nameof(SubscriptionStatus.Canceled))]
    [InlineData("incomplete_expired", nameof(SubscriptionStatus.Canceled))]
    [InlineData("canceled", nameof(SubscriptionStatus.Canceled))]
    public void Stripe_states_map_to_the_apps(string status, string expected)
    {
        Assert.Equal(expected, StripeBilling.ToStatus(status).ToString());
    }
}
