using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Acme.Live.Server.IntegrationTests;

/// <summary>A server decides who may open a room and who may join one, and can turn chat off.</summary>
public sealed class RoomGateTests(ServerFactory factory)
{
    [Fact]
    public async Task A_gate_keeps_clients_from_opening_rooms_the_server_did_not_make()
    {
        var made = Room();
        var gated = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IRoomGate>(new OnlyGate(made))));
        await using var client = await ServerFactory.ConnectAsync(gated, "Ana");
        await client.ReceiveAsync("welcome");

        await client.SendAsync(new { type = "join", room = Room(), id = 1 });
        var refused = await client.ReceiveAsync("error");
        await client.SendAsync(new { type = "join", room = made });
        var joined = await client.ReceiveAsync("joined");

        Assert.Equal("no-such-room", refused.GetProperty("code").GetString());
        Assert.Equal(1, refused.GetProperty("replyTo").GetInt32());
        Assert.Equal(made, joined.GetProperty("room").GetString());
    }

    [Fact]
    public async Task A_game_can_refuse_a_member()
    {
        var room = Room();
        var picky = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IRoomGameFactory>(new NoMalloryGames())));
        await using var ana = await ServerFactory.ConnectAsync(picky, "Ana");
        await using var mallory = await ServerFactory.ConnectAsync(picky, "Mallory");
        await ana.ReceiveAsync("welcome");
        await mallory.ReceiveAsync("welcome");

        await ana.SendAsync(new { type = "join", room });
        await ana.ReceiveAsync("joined");
        await mallory.SendAsync(new { type = "join", room });

        Assert.Equal("join-refused", (await mallory.ReceiveAsync("error")).GetProperty("code").GetString());
    }

    [Fact]
    public async Task One_address_opens_only_so_many_rooms_but_may_join_running_ones()
    {
        var (first, second) = (Room(), Room());
        var limited = factory.WithWebHostBuilder(builder => builder.UseSetting("Rooms:MaxOpenedPerAddress", "2"));
        await using var ana = await ServerFactory.ConnectAsync(limited, "Ana");
        await using var ben = await ServerFactory.ConnectAsync(limited, "Ben");
        await ana.ReceiveAsync("welcome");
        await ben.ReceiveAsync("welcome");

        await ana.SendAsync(new { type = "join", room = first });
        await ana.ReceiveAsync("joined");
        await ana.SendAsync(new { type = "join", room = second });
        await ana.ReceiveAsync("joined");
        await ana.SendAsync(new { type = "join", room = Room(), id = 3 });
        var refused = await ana.ReceiveAsync("error");
        await ben.SendAsync(new { type = "join", room = first });
        var joined = await ben.ReceiveAsync("joined");

        Assert.Equal("too-many-rooms", refused.GetProperty("code").GetString());
        Assert.Equal(3, refused.GetProperty("replyTo").GetInt32());
        Assert.Equal(first, joined.GetProperty("room").GetString());
    }

    [Fact]
    public async Task With_chat_off_a_chat_line_is_refused()
    {
        var room = Room();
        var quiet = factory.WithWebHostBuilder(builder => builder.UseSetting("Rooms:AllowChat", "false"));
        await using var client = await ServerFactory.ConnectAsync(quiet, "Ana");
        await client.ReceiveAsync("welcome");
        await client.SendAsync(new { type = "join", room });
        await client.ReceiveAsync("joined");

        await client.SendAsync(new { type = "chat", room, text = "hello", id = 7 });

        var error = await client.ReceiveAsync("error");
        Assert.Equal("chat-off", error.GetProperty("code").GetString());
        Assert.Equal(7, error.GetProperty("replyTo").GetInt32());
    }

    private static string Room() => "g-" + Guid.NewGuid().ToString("N")[..12];

    private sealed class OnlyGate(string room) : IRoomGate
    {
        public bool CanOpen(string name) => string.Equals(name, room, StringComparison.Ordinal);
    }

    private sealed class NoMalloryGames : IRoomGameFactory
    {
        public IRoomGame Create(string room) => new NoMalloryGame();
    }

    private sealed class NoMalloryGame : IRoomGame
    {
        public bool CanJoin(RoomMember member) => !string.Equals(member.Name, "Mallory", StringComparison.Ordinal);

        public void Join(RoomMember member)
        {
        }

        public void Leave(RoomMember member)
        {
        }

        public bool Input(RoomMember member, JsonElement data) => false;

        public JsonElement? Tick(TimeSpan elapsed) => null;

        public JsonElement? Snapshot() => null;
    }
}
