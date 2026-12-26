using System.Text.Json;

namespace Acme.Live.Server.UnitTests;

public sealed class DotsGameTests
{
    private static readonly RoomMember _ana = new("s_ana", "Ana");

    [Fact]
    public void A_dot_moves_in_its_input_direction_and_stays_on_the_field()
    {
        var game = new DotsGame();
        game.Join(_ana);
        Assert.True(game.Input(_ana, Json("""{"dx":1,"dy":0}""")));

        for (var i = 0; i < 100; i++)
        {
            game.Tick(TimeSpan.FromMilliseconds(50));
        }

        var dot = Assert.Single(State(game.Snapshot()).Dots);
        Assert.Equal(DotsGame.Size, dot.X);
        Assert.Equal(DotsGame.Size / 2, dot.Y);
    }

    [Theory]
    [InlineData("""{"dx":2,"dy":0}""")]
    [InlineData("""{"dx":"left"}""")]
    [InlineData("""[1,2]""")]
    [InlineData("""{"dx":1,"dy":0,"teleport":true}""")]
    public void Bad_input_is_refused(string input)
    {
        var game = new DotsGame();
        game.Join(_ana);

        Assert.False(game.Input(_ana, Json(input)));
    }

    [Fact]
    public void A_tick_with_nothing_changed_sends_nothing()
    {
        var game = new DotsGame();
        game.Join(_ana);

        Assert.NotNull(game.Tick(TimeSpan.FromMilliseconds(50)));
        Assert.Null(game.Tick(TimeSpan.FromMilliseconds(50)));
    }

    [Fact]
    public void A_long_pause_does_not_jump_the_dot_across_the_field()
    {
        var game = new DotsGame();
        game.Join(_ana);
        var start = State(game.Snapshot()).Dots[0].X;
        game.Input(_ana, Json("""{"dx":1,"dy":0}"""));

        game.Tick(TimeSpan.FromSeconds(10));

        Assert.Equal(start + (DotsGame.Speed * 0.25), State(game.Snapshot()).Dots[0].X, precision: 2);
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static DotsState State(JsonElement? element) => element!.Value.Deserialize(DotsJson.Default.DotsState)!;
}
