using System.Numerics;

namespace AntiWallHack.Sight;

/// <summary>
/// What can stop a line of sight but is not part of the map's static collision: doors, breakable things, moving brushes,
/// props of the game. They are kept as boxes, read from the engine every tick. A line the static map leaves clear is
/// clear for certain when it touches none of these boxes; only a line that does is worth asking the engine about.
/// </summary>
public sealed class MovingWalls
{
    private readonly List<(Vector3 Min, Vector3 Max)> boxes = [];

    /// <summary>Boxes held.</summary>
    public int Count => boxes.Count;

    /// <summary>Asks the engine whether something stops this line; null when there is no engine to ask.</summary>
    public Func<Vector3, Vector3, bool>? Stops { get; init; }

    /// <summary>The engine's lines allowed in one tick; past it, such a line counts as clear and the player is shown.</summary>
    public int Allowed { get; init; } = 128;

    /// <summary>Engine lines asked since <see cref="BeginTick"/>.</summary>
    public int Asked { get; private set; }

    /// <summary>Forgets last tick's boxes.</summary>
    public void BeginTick()
    {
        boxes.Clear();
        Asked = 0;
    }

    /// <summary>Adds one thing's world box.</summary>
    public void Add(Vector3 min, Vector3 max) => boxes.Add((min, max));

    /// <summary>
    /// Whether something of these really stops the line. False whenever that cannot be told. A line that touches a box
    /// but is not to be asked about on this tick (<paramref name="ask"/>) counts as stopped.
    /// </summary>
    public bool Stop(Vector3 from, Vector3 to, bool ask)
    {
        if (Stops == null || boxes.Count == 0 || !Touches(from, to))
            return false;

        if (!ask)
            return true;

        if (Asked >= Allowed)
            return false;

        Asked++;
        return Stops(from, to);
    }

    /// <summary>Whether the line touches a box.</summary>
    public bool Touches(Vector3 from, Vector3 to)
    {
        var direction = to - from;

        foreach (var (min, max) in boxes)
        {
            float enter = 0, leave = 1;

            if (Slab(min.X, max.X, from.X, direction.X, ref enter, ref leave) && Slab(min.Y, max.Y, from.Y, direction.Y, ref enter, ref leave)
                && Slab(min.Z, max.Z, from.Z, direction.Z, ref enter, ref leave))
                return true;
        }

        return false;
    }

    private static bool Slab(float low, float high, float at, float way, ref float enter, ref float leave)
    {
        if (MathF.Abs(way) < 1e-7f)
            return at >= low && at <= high;

        float a = (low - at) / way, b = (high - at) / way;
        enter = MathF.Max(enter, MathF.Min(a, b));
        leave = MathF.Min(leave, MathF.Max(a, b));
        return enter <= leave;
    }
}
