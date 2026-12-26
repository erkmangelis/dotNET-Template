namespace Acme.Live.Server.IntegrationTests;

/// <summary>With --auth token every hello carries a JWT; the name and the user come from it.</summary>
public sealed class AuthTests(ServerFactory factory)
{
    [Fact]
    public async Task A_valid_token_starts_a_session_named_after_the_token()
    {
        await using var client = await Open(TestTokens.For("user-7", "Ada"));
        await client.HelloAsync(name: "Someone else");

        await client.ReceiveAsync("welcome");
        await client.SendAsync(new { type = "join", room = $"auth-{Guid.NewGuid():N}"[..20] });

        var joined = await client.ReceiveAsync("joined");
        Assert.Equal("Ada", joined.GetProperty("members")[0].GetProperty("name").GetString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-token")]
    public async Task A_hello_without_a_valid_token_is_refused(string? token)
    {
        await using var client = await Open(token);
        await client.HelloAsync(name: "Ada");

        Assert.Equal("unauthorized", (await client.ReceiveAsync("error")).GetProperty("code").GetString());
        Assert.Equal(4004, await client.ClosedAsync());
    }

    [Fact]
    public async Task An_expired_token_is_refused()
    {
        await using var client = await Open(TestTokens.For("user-7", "Ada", issuedAt: DateTime.UtcNow.AddHours(-1)));
        await client.HelloAsync();

        Assert.Equal(4004, await client.ClosedAsync());
    }

    [Fact]
    public async Task A_token_signed_with_another_key_is_refused()
    {
        var other = new AuthOptions
        {
            SigningKey = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
            Issuer = TestTokens.Options.Issuer,
            Audience = TestTokens.Options.Audience,
        };
        await using var client = await Open(DevelopmentTokens.Issue(other, "user-7", "Ada", TimeSpan.FromMinutes(5), DateTime.UtcNow));
        await client.HelloAsync();

        Assert.Equal(4004, await client.ClosedAsync());
    }

    [Fact]
    public async Task Only_the_same_user_can_resume_a_session()
    {
        var first = await Open(TestTokens.For("user-a", "Ada"));
        await first.HelloAsync();
        var welcome = await first.ReceiveAsync("welcome");
        first.Socket.Abort();

        await using var thief = await Open(TestTokens.For("user-b", "Bob"));
        await thief.HelloAsync(resume: new { token = welcome.GetProperty("token").GetString(), lastSeq = 0 });
        Assert.False((await thief.ReceiveAsync("welcome")).GetProperty("resumed").GetBoolean());

        await using var owner = await Open(TestTokens.For("user-a", "Ada"));
        await owner.HelloAsync(resume: new { token = welcome.GetProperty("token").GetString(), lastSeq = 0 });
        Assert.True((await owner.ReceiveAsync("welcome")).GetProperty("resumed").GetBoolean());
        first.Socket.Dispose();
    }

    [Fact]
    public async Task There_are_no_development_tokens_outside_Development()
    {
        using var http = factory.CreateClient();

        var response = await http.PostAsync(new Uri("/dev/token?name=Ada", UriKind.Relative), content: null, TestContext.Current.CancellationToken);

        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task<TestClient> Open(string? token)
    {
        var socket = await factory.Server.CreateWebSocketClient().ConnectAsync(new Uri(factory.Server.BaseAddress, "/ws"), TestContext.Current.CancellationToken);
        return new TestClient(socket, accessToken: token);
    }
}
