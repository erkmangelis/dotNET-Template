using Microsoft.Extensions.Hosting.Internal;

namespace MyProject.Server.UnitTests;

public sealed class OptionsTests
{
    [Theory]
    [InlineData("https://play.example.com", true)]
    [InlineData("https://play.example.com/", true)]
    [InlineData("http://localhost:5173", true)]
    [InlineData("*", false)]
    [InlineData("play.example.com", false)]
    [InlineData("https://play.example.com/game", false)]
    [InlineData("ftp://play.example.com", false)]
    public void Allowed_origins_must_be_plain_origins(string origin, bool valid)
    {
        Assert.Equal(valid, ServerOptions.AreValid(new ServerOptions { AllowedOrigins = [origin] }));
    }

    [Fact]
    public void A_blank_origin_from_an_unset_variable_means_none()
    {
        var options = new ServerOptions { AllowedOrigins = ["", "  "] };

        Assert.Empty(options.AllowedOrigins);
        Assert.True(ServerOptions.AreValid(options));
    }

    [Fact]
    public void A_burst_below_the_rate_is_refused()
    {
        Assert.False(ServerOptions.AreValid(new ServerOptions { MessagesPerSecond = 30, MessageBurst = 10 }));
    }

    [Theory]
    [InlineData("", "Production", true)]
    [InlineData("https://evil.example", "Development", true)]
    [InlineData("https://evil.example", "Production", false)]
    [InlineData("https://play.example.com", "Production", false)]
    public void With_no_list_only_Development_lets_browsers_in(string origin, string environment, bool allowed)
    {
        Assert.Equal(allowed, SessionEndpoint.IsAllowedOrigin(origin, new ServerOptions(), Environment(environment)));
    }

    [Theory]
    [InlineData("https://play.example.com", true)]
    [InlineData("HTTPS://PLAY.EXAMPLE.COM", true)]
    [InlineData("https://play.example.com.evil.example", false)]
    [InlineData("http://play.example.com", false)]
    public void Listed_origins_are_matched_exactly(string origin, bool allowed)
    {
        var options = new ServerOptions { AllowedOrigins = ["https://play.example.com/"] };

        Assert.Equal(allowed, SessionEndpoint.IsAllowedOrigin(origin, options, Environment("Development")));
    }

    private static HostingEnvironment Environment(string name) => new() { EnvironmentName = name };
}
