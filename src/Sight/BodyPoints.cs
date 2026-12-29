using System.Numerics;
using System.Runtime.InteropServices;

namespace AntiWallHack.Sight;

/// <summary>What the points of a player are laid out from, all of it from the same tick.</summary>
/// <param name="Origin">The feet.</param>
/// <param name="Eye">The eye.</param>
/// <param name="Mins">The collision hull's low corner, relative to the feet.</param>
/// <param name="Maxs">The collision hull's high corner, relative to the feet.</param>
/// <param name="Forward">The unit view direction.</param>
/// <param name="Lead">How far the player may get soon (already cut at the first wall), or zero.</param>
public readonly record struct Body(Vector3 Origin, Vector3 Eye, Vector3 Mins, Vector3 Maxs, Vector3 Forward, Vector3 Lead);

/// <summary>
/// The points of every player that a line of sight is tried to. The first twelve are the older check's (eye, middle, the
/// eight corners of the padded box, two points ahead of the weapon), at the same place and in the same order, so
/// whatever that check shows is shown here too; only above a padding of 38, where it stops, its corners lie further in.
/// The others only add chances to be seen: four padded corners at half height, a cloud over the real hull, and for a moving
/// player the same cloud where the player will soon be.
/// The cloud turns: each tick has another <see cref="Turns"/>th of 512 places on the hull. One line that arrives shows a
/// player for the whole grace time (20 ticks and more), so in that time a slit is looked through at all 512.
/// </summary>
public sealed unsafe class BodyPoints : IDisposable
{
    /// <summary>The twelve points of the older check.</summary>
    public const int Plugin = 12;

    /// <summary>Points of a player that stands still.</summary>
    public const int Still = 48;

    /// <summary>Points of a player that moves.</summary>
    public const int Moving = 80;

    /// <summary>Points kept per player: a whole number of vectors.</summary>
    public const int Room = 80;

    /// <summary>Ticks until the cloud is back where it was; not more than the shortest useful grace time.</summary>
    public const int Turns = 16;

    private const int Cloud = 32, CloudAt = 16;

    // The clouds of all turns: heights evenly apart, directions a golden angle apart, so that the shadow on any level
    // line has no wide gap. On a unit box: x, y and z in -1..1.
    private static readonly Vector3[] Spread = MakeSpread();

    private readonly float* store;
    private readonly int[] counts;
    private readonly (Vector3 Middle, Vector3 Half, Vector3 Lead)[] hulls;
    private int turn;

    /// <summary>Makes room for so many players.</summary>
    public BodyPoints(int players)
    {
        store = (float*)NativeMemory.AlignedAlloc((nuint)players * Room * 3 * 4, 64);
        counts = new int[players];
        hulls = new (Vector3, Vector3, Vector3)[players];
    }

    private static Vector3[] MakeSpread()
    {
        var spread = new Vector3[Turns * Cloud];
        float golden = MathF.PI * (3 - MathF.Sqrt(5));

        for (int t = 0; t < Turns; t++)
        {
            // The turns in an order that is spread out in itself (bit reversal), so that any few ticks in a row do well.
            int step = ((t & 1) << 3) | ((t & 2) << 1) | ((t & 4) >> 1) | ((t & 8) >> 3);

            for (int i = 0; i < Cloud; i++)
            {
                int n = i * Turns + step;
                var (sin, cos) = MathF.SinCos(n * golden);
                // On the outline of a square rather than on a circle: the hull is a box.
                float reach = 1 / MathF.Max(MathF.Abs(cos), MathF.Abs(sin));
                spread[t * Cloud + i] = new(cos * reach, sin * reach, (2 * n + 1f) / (Turns * Cloud) - 1);
            }
        }

        return spread;
    }

    /// <summary>Turns the clouds for a new tick; before any player is set.</summary>
    public void Turn() => turn = (turn + 1) % Turns;

    /// <summary>Which turn the clouds are at.</summary>
    public int Now => turn;

    /// <summary>
    /// Where a point of an earlier turn is on this tick, so that a line that was clear can be tried again; false when the
    /// player has no such point any more.
    /// </summary>
    public bool Again(int player, int point, int turnThen, out Vector3 at)
    {
        at = default;

        if (point >= counts[player])
            return false;

        if (point < CloudAt)
        {
            at = At(player, point);
            return true;
        }

        var (middle, half, lead) = hulls[player];
        int place = point - CloudAt;
        at = middle + Spread[turnThen * Cloud + place % Cloud] * half + (place >= Cloud ? lead : Vector3.Zero);
        return true;
    }

    /// <summary>How many points a player has this tick.</summary>
    public int Count(int player) => counts[player];

    /// <summary>A player's points: all x, then all y at <see cref="Room"/>, then all z at twice that.</summary>
    public float* Of(int player) => store + (long)player * Room * 3;

    /// <summary>One point (tests and tools).</summary>
    public Vector3 At(int player, int point) => new(Of(player)[point], Of(player)[Room + point], Of(player)[2 * Room + point]);

    /// <summary>Lays out a player's points for this tick.</summary>
    /// <param name="player">The player's place in the store.</param>
    /// <param name="body">Where the player is.</param>
    /// <param name="padding">The plugin's BoundsPadding.</param>
    /// <param name="sideLead">Whether a moving player also gets the cloud at its lead.</param>
    public void Set(int player, in Body body, float padding, bool sideLead)
    {
        float* p = Of(player);
        int n = 0;

        void Add(Vector3 v)
        {
            p[n] = v.X;
            p[Room + n] = v.Y;
            p[2 * Room + n] = v.Z;
            n++;
        }

        // The plugin's FillSamples, expression for expression.
        var lo = body.Mins - new Vector3(padding, padding, 0);
        var hi = body.Maxs + new Vector3(padding, padding, MathF.Min(padding, 8f));
        Add(body.Eye);
        Add(body.Origin + (lo + hi) * 0.5f);

        for (int i = 0; i < 8; i++)
            Add(body.Origin + new Vector3((i & 1) == 0 ? lo.X : hi.X, (i & 2) == 0 ? lo.Y : hi.Y, (i & 4) == 0 ? lo.Z + 4 : hi.Z));

        Add(body.Eye + body.Forward * 64);
        Add(body.Origin + new Vector3(0, 0, 32) + body.Forward * 40);

        float middle = (body.Mins.Z + body.Maxs.Z) * 0.5f;

        for (int i = 0; i < 4; i++)
            Add(body.Origin + new Vector3((i & 1) == 0 ? lo.X : hi.X, (i & 2) == 0 ? lo.Y : hi.Y, middle));

        // One unit inside the hull's sides, so that a player who touches a wall has no point in it, but down to the soles
        // and up to the crown: from afar those are what shows first under a beam and over a crate.
        var centre = body.Origin + (body.Mins + body.Maxs) * 0.5f;
        var half = (body.Maxs - body.Mins) * 0.5f - new Vector3(1, 1, 0.25f);
        hulls[player] = (centre, half, body.Lead);
        AddCloud(centre);

        if (sideLead && body.Lead.LengthSquared() >= 1)
            AddCloud(centre + body.Lead);

        counts[player] = n;

        void AddCloud(Vector3 at)
        {
            foreach (var place in Spread.AsSpan(turn * Cloud, Cloud))
                Add(at + place * half);
        }
    }

    /// <summary>Frees the store.</summary>
    public void Dispose()
    {
        NativeMemory.AlignedFree(store);
        GC.SuppressFinalize(this);
    }
}
