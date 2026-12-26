namespace MyProject.Server.UnitTests;

public sealed class AuthOptionsTests
{
    private static readonly string _key = Convert.ToBase64String(new byte[32]);

    [Fact]
    public void An_https_authority_is_enough()
    {
        Assert.True(AuthOptions.AreValid(new AuthOptions { Authority = "https://id.example.com/realms/games", Audience = "games" }));
    }

    [Fact]
    public void A_signing_key_needs_an_issuer()
    {
        Assert.True(AuthOptions.AreValid(new AuthOptions { SigningKey = _key, Issuer = "https://id.example.com", Audience = "games" }));
        Assert.False(AuthOptions.AreValid(new AuthOptions { SigningKey = _key, Audience = "games" }));
    }

    [Theory]
    [InlineData("http://id.example.com", null)]
    [InlineData(null, "c2hvcnQ=")]
    [InlineData(null, null)]
    [InlineData("https://id.example.com", "set-both")]
    public void Anything_else_is_refused(string? authority, string? key)
    {
        var options = new AuthOptions
        {
            Authority = authority,
            SigningKey = key == "set-both" ? _key : key,
            Issuer = "https://id.example.com",
            Audience = "games",
        };

        Assert.False(AuthOptions.AreValid(options));
    }

    [Fact]
    public void Development_makes_up_a_key_when_none_is_set()
    {
        var options = new AuthOptions { Audience = "games" };

        DevelopmentTokens.UseRandomKeyWhenUnset(options);

        Assert.True(AuthOptions.AreValid(options));
    }
}
