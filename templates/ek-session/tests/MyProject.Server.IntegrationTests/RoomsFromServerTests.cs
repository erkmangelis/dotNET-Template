using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace MyProject.Server.IntegrationTests;

/// <summary>Server code opens rooms with games it made, games say why they refuse, and join tickets give roles.</summary>
public sealed class RoomsFromServerTests(ServerFactory factory)
{
    private static readonly string _ticketKey = Convert.ToBase64String(Enumerable.Range(1, 32).Select(value => (byte)value).ToArray());

    [Fact]
    public async Task Server_code_opens_a_room_with_its_own_game_that_clients_could_not_open()
    {
        var room = Room();
        var closed = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IRoomGate>(new NoGate())));
        var rooms = closed.Services.GetRequiredService<RoomRegistry>();

        var opened = rooms.Open(room, new RulesGame("made by the server"));
        var again = rooms.Open(room, new RulesGame("a second game"));
        var invalid = rooms.Open("Not A Room", new RulesGame("never"));
        await using var client = await ServerFactory.ConnectAsync(closed, "Ana");
        await client.ReceiveAsync("welcome");
        await client.SendAsync(new { type = "join", room });
        var joined = await client.ReceiveAsync("joined");
        await client.SendAsync(new { type = "join", room = Room(), id = 2 });
        var refused = await client.ReceiveAsync("error");

        Assert.Equal(RoomOpening.Opened, opened);
        Assert.Equal(RoomOpening.AlreadyRunning, again);
        Assert.Equal(RoomOpening.InvalidName, invalid);
        Assert.Equal("made by the server", joined.GetProperty("state").GetProperty("label").GetString());
        Assert.Equal("no-such-room", refused.GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_game_says_why_it_refused_a_join_or_an_input()
    {
        var room = Room();
        var rooms = factory.Services.GetRequiredService<RoomRegistry>();
        rooms.Open(room, new RulesGame("rules"));
        await using var ana = await ServerFactory.ConnectAsync(factory, "Ana");
        await using var mallory = await ServerFactory.ConnectAsync(factory, "Mallory");
        await ana.ReceiveAsync("welcome");
        await mallory.ReceiveAsync("welcome");

        await mallory.SendAsync(new { type = "join", room });
        var notIn = await mallory.ReceiveAsync("error");
        await ana.SendAsync(new { type = "join", room });
        await ana.ReceiveAsync("joined");
        await ana.SendAsync(new { type = "input", room, data = new { answer = "late" }, id = 5 });
        var tooLate = await ana.ReceiveAsync("error");
        await ana.SendAsync(new { type = "input", room, data = new { answer = "junk" }, id = 6 });
        var plain = await ana.ReceiveAsync("error");

        Assert.Equal("name-taken", notIn.GetProperty("code").GetString());
        Assert.Equal("Someone here already uses that name.", notIn.GetProperty("message").GetString());
        Assert.Equal("too-late", tooLate.GetProperty("code").GetString());
        Assert.Equal(5, tooLate.GetProperty("replyTo").GetInt32());
        // A refusal that breaks the rules is never sent: the member gets the plain error.
        Assert.Equal("bad-input", plain.GetProperty("code").GetString());
        Assert.Equal(6, plain.GetProperty("replyTo").GetInt32());
    }

    [Fact]
    public async Task A_join_ticket_gives_a_role_in_its_room_and_nowhere_else()
    {
        var (room, other) = (Room(), Room());
        var signed = factory.WithWebHostBuilder(builder => builder.UseSetting("RoomTickets:Key", _ticketKey));
        var rooms = signed.Services.GetRequiredService<RoomRegistry>();
        var tickets = signed.Services.GetRequiredService<RoomTickets>();
        rooms.Open(room, new RulesGame("roles"));
        rooms.Open(other, new RulesGame("roles"));
        var ticket = tickets.Issue(room, "host", TimeSpan.FromMinutes(5));
        await using var host = await ServerFactory.ConnectAsync(signed, "Ana");
        await using var player = await ServerFactory.ConnectAsync(signed, "Ben");
        await host.ReceiveAsync("welcome");
        await player.ReceiveAsync("welcome");

        await player.SendAsync(new { type = "join", room = other, ticket, id = 1 });
        var wrongRoom = await player.ReceiveAsync("error");
        await player.SendAsync(new { type = "join", room, ticket = ticket + "x", id = 2 });
        var changed = await player.ReceiveAsync("error");
        await host.SendAsync(new { type = "join", room, ticket });
        await host.ReceiveAsync("joined");
        await player.SendAsync(new { type = "join", room });
        var joined = await player.ReceiveAsync("joined");

        Assert.Equal("bad-ticket", wrongRoom.GetProperty("code").GetString());
        Assert.Equal(1, wrongRoom.GetProperty("replyTo").GetInt32());
        Assert.Equal("bad-ticket", changed.GetProperty("code").GetString());
        var roles = joined.GetProperty("state").GetProperty("roles");
        Assert.Equal("host", roles.GetProperty("Ana").GetString());
        Assert.Equal(JsonValueKind.Null, roles.GetProperty("Ben").ValueKind);
    }

    [Fact]
    public async Task Without_a_key_every_ticket_is_refused()
    {
        var room = Room();
        var signer = factory.WithWebHostBuilder(builder => builder.UseSetting("RoomTickets:Key", _ticketKey));
        var ticket = signer.Services.GetRequiredService<RoomTickets>().Issue(room, "host", TimeSpan.FromMinutes(5));
        await using var client = await ServerFactory.ConnectAsync(factory, "Ana");
        await client.ReceiveAsync("welcome");

        await client.SendAsync(new { type = "join", room, ticket });

        Assert.Equal("bad-ticket", (await client.ReceiveAsync("error")).GetProperty("code").GetString());
    }

    private static string Room() => "s-" + Guid.NewGuid().ToString("N")[..12];

    private sealed class NoGate : IRoomGate
    {
        public bool CanOpen(string room) => false;
    }

    /// <summary>A game with a label from the code that opened it, roles in its state, and reasons for saying no.</summary>
    private sealed class RulesGame(string label) : IRoomGame
    {
        private readonly Dictionary<string, string?> _roles = new(StringComparer.Ordinal);
        private GameRefusal? _refusal;

        public bool CanJoin(RoomMember member)
        {
            if (string.Equals(member.Name, "Mallory", StringComparison.Ordinal))
            {
                _refusal = new GameRefusal("name-taken", "Someone here already uses that name.");
                return false;
            }

            return true;
        }

        public void Join(RoomMember member) => _roles[member.Name] = member.Role;

        public void Leave(RoomMember member) => _roles.Remove(member.Name);

        public bool Input(RoomMember member, JsonElement data)
        {
            _refusal = data.GetProperty("answer").GetString() == "late"
                ? new GameRefusal("too-late", "The question closed.")
                : new GameRefusal("Not A Code", "<b>markup</b>");
            return false;
        }

        public GameRefusal? TakeRefusal()
        {
            var refusal = _refusal;
            _refusal = null;
            return refusal;
        }

        public JsonElement? Tick(TimeSpan elapsed) => null;

        public JsonElement? Snapshot() => JsonSerializer.SerializeToElement(new { label, roles = _roles });
    }
}
