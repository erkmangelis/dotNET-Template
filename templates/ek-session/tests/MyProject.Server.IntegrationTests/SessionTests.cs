using System.Net;
using System.Net.WebSockets;

namespace MyProject.Server.IntegrationTests;

public sealed class SessionTests(ServerFactory factory)
{
    private static readonly int[] _unknownVersion = [99];

    [Fact]
    public async Task Hello_gets_a_welcome_with_a_session_and_a_resume_token()
    {
        await using var client = await factory.ConnectAsync("Ana");

        var welcome = await client.ReceiveAsync("welcome");

        Assert.Equal(1, welcome.GetProperty("version").GetInt32());
        Assert.StartsWith("s_", welcome.GetProperty("sessionId").GetString(), StringComparison.Ordinal);
        Assert.Equal(22, welcome.GetProperty("token").GetString()!.Length);
        Assert.False(welcome.GetProperty("resumed").GetBoolean());
    }

    [Fact]
    public async Task Members_of_a_room_see_each_other_join_chat_and_move()
    {
        var room = Room();
        await using var ana = await factory.ConnectAsync("Ana");
        await using var bo = await factory.ConnectAsync("Bo");
        var anaId = (await ana.ReceiveAsync("welcome")).GetProperty("sessionId").GetString();
        await bo.ReceiveAsync("welcome");

        await ana.SendAsync(new { type = "join", room });
        await ana.ReceiveAsync("joined");
        await bo.SendAsync(new { type = "join", room });
        var joined = await bo.ReceiveAsync("joined");
        Assert.Equal(2, joined.GetProperty("members").GetArrayLength());
        Assert.Equal("Bo", (await ana.ReceiveAsync("member-joined")).GetProperty("member").GetProperty("name").GetString());

        await bo.SendAsync(new { type = "chat", room, text = "  hello  " });
        var chat = await ana.ReceiveAsync("chat");
        Assert.Equal("hello", chat.GetProperty("text").GetString());
        Assert.Equal("Bo", chat.GetProperty("from").GetProperty("name").GetString());

        await ana.SendAsync(new { type = "input", room, data = new { dx = 1, dy = 0 } });
        while (true)
        {
            var state = await bo.ReceiveAsync("state");
            var dot = state.GetProperty("data").GetProperty("dots").EnumerateArray().Single(d => d.GetProperty("id").GetString() == anaId);
            if (dot.GetProperty("x").GetDouble() > 11)
            {
                break;
            }
        }

        await ana.SendAsync(new { type = "leave", room });
        await ana.ReceiveAsync("left");
        Assert.Equal(anaId, (await bo.ReceiveAsync("member-left")).GetProperty("memberId").GetString());
    }

    [Fact]
    public async Task A_dropped_client_resumes_and_gets_what_it_missed()
    {
        var room = Room();
        var ana = await factory.ConnectAsync("Ana");
        await using var bo = await factory.ConnectAsync("Bo");
        var welcome = await ana.ReceiveAsync("welcome");
        await bo.ReceiveAsync("welcome");
        await ana.SendAsync(new { type = "join", room });
        var lastSeq = (await ana.ReceiveAsync("joined")).GetProperty("seq").GetInt64();
        await bo.SendAsync(new { type = "join", room });
        await bo.ReceiveAsync("joined");
        await ana.ReceiveAsync("member-joined");
        lastSeq++;

        ana.Socket.Abort();
        await bo.SendAsync(new { type = "chat", room, text = "while you were away" });
        await bo.ReceiveAsync("chat");

        await using var again = await factory.ConnectAsync(hello: false);
        await again.SendAsync(new
        {
            type = "hello",
            versions = TestClient.Versions,
            resume = new { token = welcome.GetProperty("token").GetString(), lastSeq },
        });
        var resumed = await again.ReceiveAsync("welcome");
        Assert.True(resumed.GetProperty("resumed").GetBoolean());
        Assert.Equal(welcome.GetProperty("sessionId").GetString(), resumed.GetProperty("sessionId").GetString());
        Assert.Equal([room], resumed.GetProperty("rooms").EnumerateArray().Select(r => r.GetString()));
        Assert.Equal("while you were away", (await again.ReceiveAsync("chat")).GetProperty("text").GetString());
    }

    [Fact]
    public async Task A_resume_from_too_far_back_gets_the_rooms_again_from_fresh_state()
    {
        var room = Room();
        var ana = await factory.ConnectAsync("Ana");
        var token = (await ana.ReceiveAsync("welcome")).GetProperty("token").GetString();
        await ana.SendAsync(new { type = "join", room });
        await ana.ReceiveAsync("joined");
        ana.Socket.Abort();

        await using var again = await factory.ConnectAsync(hello: false);
        await again.SendAsync(new { type = "hello", versions = TestClient.Versions, resume = new { token, lastSeq = -5 } });

        Assert.True((await again.ReceiveAsync("welcome")).GetProperty("resumed").GetBoolean());
        Assert.Equal(room, (await again.ReceiveAsync("joined")).GetProperty("room").GetString());
    }

    [Fact]
    public async Task A_client_that_closes_normally_leaves_its_rooms_at_once_and_cannot_resume()
    {
        var room = Room();
        var ana = await factory.ConnectAsync("Ana");
        await using var bo = await factory.ConnectAsync("Bo");
        var welcome = await ana.ReceiveAsync("welcome");
        await bo.ReceiveAsync("welcome");
        await ana.SendAsync(new { type = "join", room });
        await ana.ReceiveAsync("joined");
        await bo.SendAsync(new { type = "join", room });
        await bo.ReceiveAsync("joined");

        await ana.DisposeAsync();

        Assert.Equal(welcome.GetProperty("sessionId").GetString(), (await bo.ReceiveAsync("member-left")).GetProperty("memberId").GetString());
        await using var again = await factory.ConnectAsync(hello: false);
        await again.SendAsync(new { type = "hello", versions = TestClient.Versions, resume = new { token = welcome.GetProperty("token").GetString(), lastSeq = 0 } });
        Assert.False((await again.ReceiveAsync("welcome")).GetProperty("resumed").GetBoolean());
    }

    [Fact]
    public async Task An_unknown_token_starts_a_new_session()
    {
        await using var client = await factory.ConnectAsync(hello: false);
        await client.SendAsync(new { type = "hello", versions = TestClient.Versions, resume = new { token = "made-up", lastSeq = 0 } });

        Assert.False((await client.ReceiveAsync("welcome")).GetProperty("resumed").GetBoolean());
    }

    [Fact]
    public async Task Resuming_on_a_second_connection_closes_the_first()
    {
        await using var first = await factory.ConnectAsync();
        var token = (await first.ReceiveAsync("welcome")).GetProperty("token").GetString();

        await using var second = await factory.ConnectAsync(hello: false);
        await second.SendAsync(new { type = "hello", versions = TestClient.Versions, resume = new { token, lastSeq = 0 } });
        await second.ReceiveAsync("welcome");

        Assert.Equal(4001, await first.ClosedAsync());
    }

    [Fact]
    public async Task The_first_message_must_be_hello()
    {
        await using var client = await factory.ConnectAsync(hello: false);
        await client.SendAsync(new { type = "join", room = "lobby", id = 1 });

        var error = await client.ReceiveAsync("error");
        Assert.Equal("handshake-first", error.GetProperty("code").GetString());
        Assert.Equal(1, error.GetProperty("replyTo").GetInt32());
        Assert.Equal((int)WebSocketCloseStatus.PolicyViolation, await client.ClosedAsync());
    }

    [Fact]
    public async Task An_unsupported_protocol_version_is_refused()
    {
        await using var client = await factory.ConnectAsync(hello: false);
        await client.SendAsync(new { type = "hello", versions = _unknownVersion });

        Assert.Equal("unsupported-version", (await client.ReceiveAsync("error")).GetProperty("code").GetString());
        Assert.Equal((int)WebSocketCloseStatus.PolicyViolation, await client.ClosedAsync());
    }

    [Fact]
    public async Task A_message_that_is_not_the_protocol_closes_the_connection()
    {
        await using var client = await factory.ConnectAsync();
        await client.ReceiveAsync("welcome");
        await client.SendTextAsync("""{"type":"join","room":"lobby","admin":true}""");

        Assert.Equal("bad-message", (await client.ReceiveAsync("error")).GetProperty("code").GetString());
        Assert.Equal((int)WebSocketCloseStatus.InvalidPayloadData, await client.ClosedAsync());
    }

    [Fact]
    public async Task A_message_over_the_size_limit_closes_the_connection()
    {
        await using var client = await factory.ConnectAsync();
        await client.ReceiveAsync("welcome");
        await client.SendAsync(new { type = "chat", room = "lobby", text = new string('x', 5000) });

        Assert.Equal((int)WebSocketCloseStatus.MessageTooBig, await client.ClosedAsync());
    }

    [Theory]
    [InlineData("Lobby")]
    [InlineData("-lobby")]
    [InlineData("a/b")]
    [InlineData("")]
    public async Task Bad_room_names_are_refused(string room)
    {
        await using var client = await factory.ConnectAsync();
        await client.ReceiveAsync("welcome");
        await client.SendAsync(new { type = "join", room, id = 9 });

        var error = await client.ReceiveAsync("error");
        Assert.Equal("invalid-room", error.GetProperty("code").GetString());
        Assert.Equal(9, error.GetProperty("replyTo").GetInt32());
    }

    [Fact]
    public async Task A_session_can_be_in_only_so_many_rooms()
    {
        await using var client = await factory.ConnectAsync();
        await client.ReceiveAsync("welcome");
        for (var i = 0; i < 4; i++)
        {
            await client.SendAsync(new { type = "join", room = Room() });
            await client.ReceiveAsync("joined");
        }

        await client.SendAsync(new { type = "join", room = Room() });

        Assert.Equal("too-many-rooms", (await client.ReceiveAsync("error")).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Messages_to_a_room_you_are_not_in_are_refused()
    {
        await using var client = await factory.ConnectAsync();
        await client.ReceiveAsync("welcome");
        await client.SendAsync(new { type = "chat", room = Room(), text = "hi" });

        Assert.Equal("not-in-room", (await client.ReceiveAsync("error")).GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_flood_is_cut_to_the_rate_limit_with_one_notice()
    {
        await using var client = await factory.ConnectAsync();
        await client.ReceiveAsync("welcome");
        for (var i = 0; i < 200; i++)
        {
            await client.SendAsync(new { type = "ping" });
        }

        var pongs = 0;
        var limited = 0;
        while (await client.NextOrQuietAsync(TimeSpan.FromMilliseconds(500)) is { } message)
        {
            switch (message.GetProperty("type").GetString())
            {
                case "pong":
                    pongs++;
                    break;
                case "error":
                    Assert.Equal("rate-limited", message.GetProperty("code").GetString());
                    limited++;
                    break;
            }
        }

        // The burst of 60 passes, plus the few tokens that refill while the pings are sent.
        Assert.InRange(pongs, 60, 120);
        Assert.InRange(limited, 1, 2);
    }

    [Fact]
    public async Task A_browser_from_another_site_is_refused_outside_Development()
    {
        var exception = await Assert.ThrowsAnyAsync<Exception>(() => factory.ConnectAsync(origin: "https://evil.example"));

        Assert.Contains("403", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_listed_origin_is_let_in()
    {
        var listed = factory.WithWebHostBuilder(builder => builder.UseSetting("Server:AllowedOrigins:0", "https://play.example.com"));
        await using var client = await ServerFactory.ConnectAsync(listed, origin: "https://play.example.com");

        await client.ReceiveAsync("welcome");
    }

    [Fact]
    public async Task A_plain_request_to_the_endpoint_is_told_to_upgrade()
    {
        using var http = factory.CreateClient();

        var response = await http.GetAsync(new Uri("/ws", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UpgradeRequired, response.StatusCode);
    }

    [Fact]
    public async Task Health_endpoints_answer()
    {
        using var http = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(new Uri("/health/live", UriKind.Relative), TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(new Uri("/health/ready", UriKind.Relative), TestContext.Current.CancellationToken)).StatusCode);
    }

    private static string Room() => "r-" + Guid.NewGuid().ToString("N")[..12];
}
