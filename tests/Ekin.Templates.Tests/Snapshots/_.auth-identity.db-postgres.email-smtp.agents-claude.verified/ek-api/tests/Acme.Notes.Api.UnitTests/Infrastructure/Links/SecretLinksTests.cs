using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace Acme.Notes.Api.UnitTests.Infrastructure.Links;

public sealed class SecretLinksTests
{
    private readonly SecretLinks _links = new(new EphemeralDataProtectionProvider());

    [Fact]
    public void A_new_link_is_long_random_and_url_safe()
    {
        var first = _links.New("tests.link");
        var second = _links.New("tests.link");

        Assert.Equal(SecretLinks.TokenLength, first.Token.Length);
        Assert.Matches("^[A-Za-z0-9_-]+$", first.Token);
        Assert.NotEqual(first.Token, second.Token);
        Assert.Equal(SecretLinks.HashLength, first.Hash.Length);
        Assert.DoesNotContain(first.Token, first.Sealed, StringComparison.Ordinal);
    }

    [Fact]
    public void A_token_is_found_by_its_hash()
    {
        var link = _links.New("tests.link");

        Assert.True(SecretLinks.TryHash(link.Token, out var hash));
        Assert.Equal(link.Hash, hash);
        Assert.True(SecretLinks.Matches(link.Token, link.Hash));
        Assert.False(SecretLinks.Matches(_links.New("tests.link").Token, link.Hash));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA/")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAé")]
    public void Anything_that_cannot_be_a_token_is_turned_away_before_a_lookup(string? token)
    {
        Assert.False(SecretLinks.TryHash(token, out var hash));
        Assert.Empty(hash);
    }

    [Fact]
    public void A_sealed_token_opens_only_for_its_own_purpose()
    {
        var link = _links.New("tests.booking");

        Assert.Equal(link.Token, _links.Reveal("tests.booking", link.Sealed));
        Assert.ThrowsAny<CryptographicException>(() => _links.Reveal("tests.ticket", link.Sealed));
    }
}
