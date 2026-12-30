using System.Text.Json;
using System.Text.Json.Serialization;

namespace Acme.Live.Server.Rooms.Dots;

/// <summary>
/// The example game: everyone in the room is a dot in a 100 by 100 field and steers it with
/// <c>{"dx": -1..1, "dy": -1..1}</c>. The server owns the positions; clients only say where they
/// want to go, so nobody can teleport. Replace it with your own rules (docs/rooms.md).
/// </summary>
internal sealed class DotsGame : IRoomGame
{
    public const double Size = 100;

    /// <summary>Field units per second at full speed.</summary>
    public const double Speed = 20;

    private readonly Dictionary<string, Dot> _dots = new(StringComparer.Ordinal);
    private bool _changed;

    public void Join(RoomMember member)
    {
        // Newcomers start spread along the middle, so they do not all sit on one spot.
        var x = 10 + (_dots.Count * 17 % 80);
        _dots[member.Id] = new Dot { X = x, Y = Size / 2 };
        _changed = true;
    }

    public void Leave(RoomMember member) => _changed |= _dots.Remove(member.Id);

    public bool Input(RoomMember member, JsonElement data)
    {
        if (!_dots.TryGetValue(member.Id, out var dot))
        {
            return false;
        }

        DotsInput? input;
        try
        {
            input = data.Deserialize(DotsJson.Default.DotsInput);
        }
        catch (JsonException)
        {
            return false;
        }

        if (input is null || !IsAxis(input.Dx) || !IsAxis(input.Dy))
        {
            return false;
        }

        dot.Dx = input.Dx;
        dot.Dy = input.Dy;
        return true;
    }

    public JsonElement? Tick(TimeSpan elapsed)
    {
        var step = Speed * Math.Min(elapsed.TotalSeconds, 0.25);
        foreach (var dot in _dots.Values.Where(dot => dot.Dx != 0 || dot.Dy != 0))
        {
            var length = Math.Sqrt((dot.Dx * dot.Dx) + (dot.Dy * dot.Dy));
            var x = Math.Clamp(dot.X + (dot.Dx / Math.Max(length, 1) * step), 0, Size);
            var y = Math.Clamp(dot.Y + (dot.Dy / Math.Max(length, 1) * step), 0, Size);
            _changed |= x != dot.X || y != dot.Y;
            (dot.X, dot.Y) = (x, y);
        }

        if (!_changed)
        {
            return null;
        }

        _changed = false;
        return Snapshot();
    }

    public JsonElement? Snapshot() => JsonSerializer.SerializeToElement(
        new DotsState([.. _dots.Select(pair => new DotPosition(pair.Key, Math.Round(pair.Value.X, 2), Math.Round(pair.Value.Y, 2)))]),
        DotsJson.Default.DotsState);

    private static bool IsAxis(double value) => double.IsFinite(value) && value is >= -1 and <= 1;

    private sealed class Dot
    {
        public double X { get; set; }

        public double Y { get; set; }

        public double Dx { get; set; }

        public double Dy { get; set; }
    }
}

internal sealed record DotsInput(double Dx, double Dy);

internal sealed record DotPosition(string Id, double X, double Y);

internal sealed record DotsState(DotPosition[] Dots);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(DotsInput))]
[JsonSerializable(typeof(DotsState))]
internal sealed partial class DotsJson : JsonSerializerContext;

/// <summary>Every room plays the dots game. A real server could pick the game by the room's name.</summary>
internal sealed class DotsGameFactory : IRoomGameFactory
{
    public IRoomGame Create(string room) => new DotsGame();
}
