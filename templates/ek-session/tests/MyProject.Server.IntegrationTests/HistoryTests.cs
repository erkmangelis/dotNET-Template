using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MyProject.Server.IntegrationTests;

/// <summary>With --db postgres, chat lines and round results outlive the room.</summary>
public sealed class HistoryTests(ServerFactory factory)
{
    [Fact]
    public async Task Someone_who_joins_later_gets_the_latest_chat()
    {
        var room = $"history-{Guid.NewGuid():N}"[..20];
        await using var ana = await factory.ConnectAsync("Ana");
        await ana.ReceiveAsync("welcome");
        await ana.SendAsync(new { type = "join", room });
        await ana.ReceiveAsync("joined");
        await ana.SendAsync(new { type = "chat", room, text = "first!" });
        await ana.ReceiveAsync("chat");

        await using var bo = await factory.ConnectAsync("Bo");
        await bo.ReceiveAsync("welcome");
        await bo.SendAsync(new { type = "join", room });

        await bo.ReceiveAsync("joined");
        var history = await bo.ReceiveAsync("history");
        var line = Assert.Single(history.GetProperty("messages").EnumerateArray());
        Assert.Equal("first!", line.GetProperty("text").GetString());
        Assert.Equal("Ana", line.GetProperty("from").GetProperty("name").GetString());
    }

    [Fact]
    public async Task Chat_lines_are_written_to_the_database()
    {
        var room = $"stored-{Guid.NewGuid():N}"[..20];
        await using var ana = await factory.ConnectAsync("Ana");
        await ana.ReceiveAsync("welcome");
        await ana.SendAsync(new { type = "join", room });
        await ana.ReceiveAsync("joined");

        await ana.SendAsync(new { type = "chat", room, text = "keep me" });

        var stored = await EventuallyAsync(db => db.ChatMessages.Where(chat => chat.Room == room).Select(chat => chat.Text).ToListAsync());
        Assert.Equal(["keep me"], stored);
    }

    [Fact]
    public async Task A_round_result_from_the_game_is_written_to_the_database()
    {
        await using var app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.Replace(ServiceDescriptor.Singleton<IRoomGameFactory, OneRoundGameFactory>())));
        var room = $"round-{Guid.NewGuid():N}"[..20];
        await using var ana = await ServerFactory.ConnectAsync(app, "Ana");
        await ana.ReceiveAsync("welcome");
        await ana.SendAsync(new { type = "join", room });
        await ana.ReceiveAsync("joined");

        await ana.SendAsync(new { type = "input", room, data = new { score = 42 } });

        var results = await EventuallyAsync(db => db.RoundResults.Where(result => result.Room == room).ToListAsync());
        Assert.Equal(42, Assert.Single(results).Result.RootElement.GetProperty("score").GetInt32());
    }

    private async Task<List<T>> EventuallyAsync<T>(Func<ServerDbContext, Task<List<T>>> query)
    {
        var options = new DbContextOptionsBuilder<ServerDbContext>().UseNpgsql(factory.DatabaseConnectionString).Options;
        for (var attempt = 0; ; attempt++)
        {
            await using var db = new ServerDbContext(options);
            var found = await query(db);
            if (found.Count > 0 || attempt == 50)
            {
                return found;
            }

            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>A game whose round ends with the first input: its score is the result.</summary>
    private sealed class OneRoundGame : IRoomGame
    {
        private JsonElement? _result;

        public void Join(RoomMember member)
        {
        }

        public void Leave(RoomMember member)
        {
        }

        public bool Input(RoomMember member, JsonElement data)
        {
            _result = data.Clone();
            return true;
        }

        public JsonElement? Tick(TimeSpan elapsed) => null;

        public JsonElement? Snapshot() => null;

        public JsonElement? TakeResult()
        {
            var result = _result;
            _result = null;
            return result;
        }
    }

    private sealed class OneRoundGameFactory : IRoomGameFactory
    {
        public IRoomGame Create(string room) => new OneRoundGame();
    }
}
