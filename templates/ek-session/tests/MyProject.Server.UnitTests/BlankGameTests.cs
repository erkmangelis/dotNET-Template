using System.Text.Json;

namespace MyProject.Server.UnitTests;

/// <summary>The blank game's tests: replace them with your game's, as you replace the game.</summary>
public sealed class BlankGameTests
{
    private static readonly RoomMember _ana = new("s_ana", "Ana");

    [Fact]
    public void It_takes_no_input_and_sends_no_state()
    {
        var game = new BlankGame();
        game.Join(_ana);

        Assert.False(game.Input(_ana, JsonDocument.Parse("""{"dx":1}""").RootElement));
        Assert.Null(game.Tick(TimeSpan.FromMilliseconds(50)));
        Assert.Null(game.Snapshot());
    }
}
