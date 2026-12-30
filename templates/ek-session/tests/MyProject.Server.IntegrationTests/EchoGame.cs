using System.Text.Json;

namespace MyProject.Server.IntegrationTests;

/// <summary>
/// The tests' own room game, since the server starts with a blank one: each member's last input,
/// sent back as the state after every join and input. It lets the tests see inputs, ticks and state travel without a sample game.
/// </summary>
internal sealed class EchoGame : IRoomGame
{
    private readonly Dictionary<string, JsonElement> _inputs = new(StringComparer.Ordinal);
    private bool _changed;

    public void Join(RoomMember member) => _changed = true;

    public void Leave(RoomMember member) => _changed |= _inputs.Remove(member.Id);

    public bool Input(RoomMember member, JsonElement data)
    {
        _inputs[member.Id] = data.Clone();
        _changed = true;
        return true;
    }

    public JsonElement? Tick(TimeSpan elapsed)
    {
        if (!_changed)
        {
            return null;
        }

        _changed = false;
        return Snapshot();
    }

    public JsonElement? Snapshot() => JsonSerializer.SerializeToElement(new { inputs = _inputs });
}

internal sealed class EchoGameFactory : IRoomGameFactory
{
    public IRoomGame Create(string room) => new EchoGame();
}
