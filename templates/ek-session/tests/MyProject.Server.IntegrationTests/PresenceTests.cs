using System.Net.Http.Json;
using System.Text.Json;

namespace MyProject.Server.IntegrationTests;

public sealed class PresenceTests(ServerFactory factory)
{
    [Fact]
    public async Task Presence_counts_people_in_rooms()
    {
        var room = $"lobby-{Guid.NewGuid():N}"[..20];
        await using var ana = await factory.ConnectAsync("Ana");
        await ana.ReceiveAsync("welcome");
        await ana.SendAsync(new { type = "join", room });
        await ana.ReceiveAsync("joined");
        using var http = factory.CreateClient();

        var presence = await EventuallyAsync(http, snapshot => snapshot.GetProperty("rooms").TryGetProperty(room, out _));

        Assert.Equal(1, presence.GetProperty("rooms").GetProperty(room).GetInt32());
        Assert.True(presence.GetProperty("online").GetInt32() >= 1);
    }

    internal static async Task<JsonElement> EventuallyAsync(HttpClient http, Func<JsonElement, bool> until)
    {
        for (var attempt = 0; ; attempt++)
        {
            var snapshot = await http.GetFromJsonAsync<JsonElement>(new Uri("/presence", UriKind.Relative), TestContext.Current.CancellationToken);
            if (until(snapshot) || attempt == 100)
            {
                return snapshot;
            }

            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
    }
}
