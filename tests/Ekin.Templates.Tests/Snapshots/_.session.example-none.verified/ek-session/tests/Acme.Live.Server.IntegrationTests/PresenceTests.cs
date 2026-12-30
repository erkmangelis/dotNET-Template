using System.Net.Http.Json;
using System.Text.Json;

namespace Acme.Live.Server.IntegrationTests;

public sealed class PresenceTests(ServerFactory factory)
{
    [Fact]
    public async Task Presence_counts_people_and_rooms_without_naming_the_rooms()
    {
        var room = $"lobby-{Guid.NewGuid():N}"[..20];
        await using var ana = await factory.ConnectAsync("Ana");
        await ana.ReceiveAsync("welcome");
        await ana.SendAsync(new { type = "join", room });
        await ana.ReceiveAsync("joined");
        using var http = factory.CreateClient();

        var presence = await EventuallyAsync(http, snapshot => snapshot.GetProperty("roomCount").GetInt32() >= 1);

        Assert.True(presence.GetProperty("online").GetInt32() >= 1);
        Assert.Empty(presence.GetProperty("rooms").EnumerateObject());
    }

    [Fact]
    public async Task Presence_names_the_rooms_only_when_listing_is_on()
    {
        var listed = factory.WithWebHostBuilder(builder => builder.UseSetting("Rooms:ListNames", "true"));
        var room = $"lobby-{Guid.NewGuid():N}"[..20];
        await using var ana = await ServerFactory.ConnectAsync(listed, "Ana");
        await ana.ReceiveAsync("welcome");
        await ana.SendAsync(new { type = "join", room });
        await ana.ReceiveAsync("joined");
        using var http = listed.CreateClient();

        var presence = await EventuallyAsync(http, snapshot => snapshot.GetProperty("rooms").TryGetProperty(room, out _));

        Assert.Equal(1, presence.GetProperty("rooms").GetProperty(room).GetInt32());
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
