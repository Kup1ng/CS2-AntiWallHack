using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace AntiWallHack.Sight;

/// <summary>
/// What can stop a line of sight but is not part of the map's static collision: doors, breakable things, moving brushes,
/// props of the game. They are kept as boxes, read from the engine every tick. A line the static map leaves clear is
/// clear for certain when it touches none of these boxes; only a line that does is worth asking the engine about.
/// </summary>
public sealed unsafe class MovingWalls : IDisposable
{
    /// <summary>A thing narrower than this in two directions is left out: what it alone hides is shown.</summary>
    public const float Least = 32;

    /// <summary>Boxes that fit; what comes after them is left out, so it hides nobody.</summary>
    public const int Room = 256;

    // Blocks of eight boxes: low x, y, z, then high x, y, z.
    private readonly float* store = (float*)NativeMemory.AlignedAlloc(Room / 8 * 48 * 4, 64);

    /// <summary>Boxes held.</summary>
    public int Count { get; private set; }

    /// <summary>Asks the engine whether something stops this line; null when there is no engine to ask.</summary>
    public Func<Vector3, Vector3, bool>? Stops { get; init; }

    /// <summary>The engine's lines allowed in one tick; past it, such a line counts as clear and the player is shown.</summary>
    public int Allowed { get; init; } = 128;

    /// <summary>Engine lines asked since <see cref="BeginTick"/>.</summary>
    public int Asked { get; private set; }

    /// <summary>Forgets last tick's boxes.</summary>
    public void BeginTick() => (Count, Asked) = (0, 0);

    /// <summary>Adds one thing's world box, when it is large enough to matter.</summary>
    public void Add(Vector3 min, Vector3 max)
    {
        var size = max - min;
        int wide = (size.X >= Least ? 1 : 0) + (size.Y >= Least ? 1 : 0) + (size.Z >= Least ? 1 : 0);

        if (wide < 2 || Count == Room)
            return;

        float* block = store + Count / 8 * 48;
        int lane = Count++ % 8;

        // A new block starts with boxes that no line can touch.
        if (lane == 0)
            for (int i = 0; i < 48; i++)
                block[i] = i < 24 ? float.PositiveInfinity : float.NegativeInfinity;

        for (int axis = 0; axis < 3; axis++)
        {
            block[axis * 8 + lane] = min[axis];
            block[24 + axis * 8 + lane] = max[axis];
        }
    }

    /// <summary>
    /// Whether something of these really stops the line. False whenever that cannot be told. A line that touches a box
    /// but is not to be asked about on this tick (<paramref name="ask"/>) counts as stopped.
    /// </summary>
    public bool Stop(Vector3 from, Vector3 to, bool ask)
    {
        if (Stops == null || !Touches(from, to))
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
        // A way of zero becomes a tiny one, so that no lane turns into "no number".
        var way = to - from;
        Vector3 one = new(1 / Off(way.X), 1 / Off(way.Y), 1 / Off(way.Z));
        Vector256<float> ox = Vector256.Create(from.X), oy = Vector256.Create(from.Y), oz = Vector256.Create(from.Z);
        Vector256<float> wx = Vector256.Create(one.X), wy = Vector256.Create(one.Y), wz = Vector256.Create(one.Z);

        for (float* b = store; b < store + (Count + 7) / 8 * 48; b += 48)
        {
            Vector256<float> ax = (Vector256.Load(b) - ox) * wx, bx = (Vector256.Load(b + 24) - ox) * wx;
            Vector256<float> ay = (Vector256.Load(b + 8) - oy) * wy, by = (Vector256.Load(b + 32) - oy) * wy;
            Vector256<float> az = (Vector256.Load(b + 16) - oz) * wz, bz = (Vector256.Load(b + 40) - oz) * wz;
            var enter = Vector256.Max(Vector256.Max(Vector256.Min(ax, bx), Vector256.Min(ay, by)), Vector256.Max(Vector256.Min(az, bz), Vector256<float>.Zero));
            var leave = Vector256.Min(Vector256.Min(Vector256.Max(ax, bx), Vector256.Max(ay, by)), Vector256.Min(Vector256.Max(az, bz), Vector256<float>.One));
            // An empty lane is outside in: its low side is at plus infinity and its high side at minus infinity.
            var held = Vector256.LessThan(Vector256.Load(b), Vector256.Load(b + 24));

            if ((Vector256.LessThanOrEqual(enter, leave) & held).ExtractMostSignificantBits() != 0)
                return true;
        }

        return false;
    }

    private static float Off(float way) => MathF.Abs(way) < 1e-6f ? 1e-6f : way;

    /// <summary>Frees the boxes.</summary>
    public void Dispose()
    {
        NativeMemory.AlignedFree(store);
        GC.SuppressFinalize(this);
    }

    /// <summary>Frees the boxes when nobody did.</summary>
    ~MovingWalls() => NativeMemory.AlignedFree(store);
}
