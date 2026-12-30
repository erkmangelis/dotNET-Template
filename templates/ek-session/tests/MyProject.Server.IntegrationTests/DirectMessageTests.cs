using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace MyProject.Server.IntegrationTests;

/// <summary>A game can send one member a message the others never see, and a server can leave out join and leave messages.</summary>
public sealed class DirectMessageTests(ServerFactory factory)
{
    [Fact]
    public async Task A_direct_message_reaches_only_its_member()
    {
        var room = Room();
        var whispering = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IRoomGameFactory>(new WhisperGames())));
        await using var ana = await ServerFactory.ConnectAsync(whispering, "Ana");
        await using var bo = await ServerFactory.ConnectAsync(whispering, "Bo");
        await ana.ReceiveAsync("welcome");
        await bo.ReceiveAsync("welcome");
        await ana.SendAsync(new { type = "join", room });
        await ana.ReceiveAsync("joined");
        await bo.SendAsync(new { type = "join", room });
        await bo.ReceiveAsync("joined");

        await ana.SendAsync(new { type = "input", room, data = new { secret = "only for Ana" } });
        var direct = await ana.ReceiveAsync("direct");
        await bo.SendAsync(new { type = "ping", id = 9 });

        Assert.Equal(room, direct.GetProperty("room").GetString());
        Assert.Equal("only for Ana", direct.GetProperty("data").GetProperty("secret").GetString());
        while (await bo.NextAsync() is { } message && message.GetProperty("type").GetString() != "pong")
        {
            Assert.NotEqual("direct", message.GetProperty("type").GetString());
        }
    }

    [Fact]
    public async Task With_member_announcements_off_nobody_hears_of_joins_and_leaves()
    {
        var room = Room();
        var quiet = factory.WithWebHostBuilder(builder => builder.UseSetting("Rooms:AnnounceMembers", "false"));
        await using var ana = await ServerFactory.ConnectAsync(quiet, "Ana");
        await ana.ReceiveAsync("welcome");
        await ana.SendAsync(new { type = "join", room });
        await ana.ReceiveAsync("joined");
        await using (var bo = await ServerFactory.ConnectAsync(quiet, "Bo"))
        {
            await bo.ReceiveAsync("welcome");
            await bo.SendAsync(new { type = "join", room });
            await bo.ReceiveAsync("joined");
            await bo.SendAsync(new { type = "leave", room });
            await bo.ReceiveAsync("left");
        }

        await ana.SendAsync(new { type = "ping", id = 9 });
        while (await ana.NextAsync() is { } message && message.GetProperty("type").GetString() != "pong")
        {
            Assert.DoesNotContain("member-", message.GetProperty("type").GetString(), StringComparison.Ordinal);
        }
    }

    private static string Room() => "d-" + Guid.NewGuid().ToString("N")[..12];

    private sealed class WhisperGames : IRoomGameFactory
    {
        public IRoomGame Create(string room) => new WhisperGame();
    }

    /// <summary>Sends each input back to the member who sent it, and to nobody else.</summary>
    private sealed class WhisperGame : IRoomGame
    {
        private readonly List<DirectMessage> _outbox = [];

        public void Join(RoomMember member)
        {
        }

        public void Leave(RoomMember member)
        {
        }

        public bool Input(RoomMember member, JsonElement data)
        {
            _outbox.Add(new DirectMessage(member.Id, data.Clone()));
            return true;
        }

        public JsonElement? Tick(TimeSpan elapsed) => null;

        public JsonElement? Snapshot() => null;

        public IReadOnlyList<DirectMessage> TakeDirectMessages()
        {
            var taken = _outbox.ToArray();
            _outbox.Clear();
            return taken;
        }
    }
}
