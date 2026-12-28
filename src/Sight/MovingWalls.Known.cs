using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace AntiWallHack.Sight;

// Things whose shape is known: while one stands still its plates are walls, tried against all points of a player at once
// like the walls of the map. The moment it moves (or is broken, or taken away) none of that holds any more.
public sealed unsafe partial class MovingWalls
{
    // Ticks a thing has to be seen unmoved before anything is asked about it or it counts as a wall.
    private const int Rest = 2;

    // A plate is used this much smaller all round: a line along its edge is left to the engine.
    private const float Edge = 1f / 64;

    // A plate where the thing stands: its middle, the way it faces, and its two sides with half their lengths.
    private readonly record struct Piece(Vector3 Middle, Vector3 Normal, Vector3 Side, Vector3 Up, float HalfSide, float HalfUp, float Reach);

    private readonly ThingShape?[] shapes = new ThingShape?[Room];
    private readonly Piece[]?[] placed = new Piece[]?[Room];
    private readonly int[] still = new int[Room];
    private readonly bool[] watched = new bool[Room], wanted = new bool[Room];
    private int learning = -1, looked;

    /// <summary>Whether the owner has to read this thing on every tick: what is known of it only holds until it moves.</summary>
    public bool Watched(int box) => used[box] && watched[box];

    /// <summary>Things that are walls now, those whose shape is not known yet, and lines asked about shapes so far.</summary>
    public (int Walls, int Unknown, long Lines) Shapes
    {
        get
        {
            int walls = 0, unknown = 0;

            for (int box = 0; box < top; box++)
            {
                walls += placed[box] is { Length: > 0 } ? 1 : 0;
                unknown += used[box] && shapes[box] is { Known: false } ? 1 : 0;
            }

            return (walls, unknown, learnt);
        }
    }

    private long learnt;

    // Counts the ticks every thing has stood still and puts the plates of those that did for long enough in their places.
    private void Settle()
    {
        for (int box = 0; box < top; box++)
        {
            if (!used[box] || shapes[box] is not { } shape)
                continue;

            if (!watched[box] && shape.Known)
                Watch(box);
            else if (still[box] < Rest)
                still[box]++;
            else if (shape.Known && watched[box] && placed[box] == null)
                placed[box] = Place(shape, in poses[box]);
        }
    }

    // From now on its owner tells on the very tick when it moves; until then it was only looked at now and then.
    private void Watch(int box) => (watched[box], still[box]) = (true, 0);

    private void Unsettle(int box) => (still[box], placed[box]) = (0, null);

    private static Piece[] Place(ThingShape shape, in Pose pose)
    {
        var pieces = new Piece[shape.Plates.Count];

        for (int i = 0; i < pieces.Length; i++)
        {
            var plate = shape.Plates[i];
            int side = (plate.Axis + 1) % 3, up = (plate.Axis + 2) % 3;
            Vector3 middle = default;
            middle[plate.Axis] = plate.Depth;
            middle[side] = (plate.Low.X + plate.High.X) / 2;
            middle[up] = (plate.Low.Y + plate.High.Y) / 2;
            pieces[i] = new Piece(pose.At(middle), pose.Axis(plate.Axis), pose.Axis(side), pose.Axis(up), (plate.High.X - plate.Low.X) / 2 - Edge, (plate.High.Y - plate.Low.Y) / 2 - Edge, plate.Reach);
        }

        return pieces;
    }

    /// <summary>
    /// Asks the engine about the shapes of things that stand still, for at most so many lines: first about one that a line of
    /// sight touched, then about the others in turn. Answers how many it asked.
    /// </summary>
    /// <param name="needed">Lines allowed for a thing that stands in somebody's way now.</param>
    /// <param name="ahead">Lines allowed for one that does not yet.</param>
    public int Learn(int needed, int ahead)
    {
        if (Stops == null)
            return 0;

        if (!Learnable(learning) || !wanted[learning])
            learning = Next();

        if (learning < 0)
            return 0;

        int box = learning;

        if (!watched[box])
        {
            Watch(box);
            return 0;
        }

        int asked = shapes[box]!.Learn(Stops, in poses[box], box, wanted[box] ? needed : ahead);
        learnt += asked;
        return asked;
    }

    // Whether there is something to learn about a thing and it stands still, as far as is known.
    private bool Learnable(int box) => box >= 0 && used[box] && shapes[box] is { Known: false } && (!watched[box] || still[box] >= Rest);

    // The thing to learn next: a wanted one, or the one begun, or the next in turn; -1 for none.
    private int Next()
    {
        int other = Learnable(learning) ? learning : -1;

        for (int i = 0; i < top; i++)
        {
            looked = looked + 1 < top ? looked + 1 : 0;

            if (!Learnable(looked))
                continue;

            if (wanted[looked])
                return looked;

            if (other < 0)
                other = looked;
        }

        return other;
    }

    /// <summary>
    /// A thing is not made as it was (a part of it broke off, say): what was known of its shape is not used from now on, and
    /// the new shape is learnt, or with null none.
    /// </summary>
    public void Renew(int box, ThingShape? shape)
    {
        if (!used[box])
            return;

        (shapes[box], watched[box]) = (shape, false);
        Unsettle(box);
    }

    /// <summary>The engine let a line through this piece: nothing that was learnt of its thing is used any more.</summary>
    public void Refuse(int piece)
    {
        int box = piece / ThingShape.Most;
        shapes[box]?.Refuse();

        for (int i = 0; i < top; i++)
            if (ReferenceEquals(shapes[i], shapes[box]))
                placed[i] = null;
    }

    /// <summary>The plate a piece was made of (tests and tools).</summary>
    public Plate PlateOf(int piece) => shapes[piece / ThingShape.Most]!.Plates[piece % ThingShape.Most];

    // Whether a piece of this thing stops the line.
    private bool Behind(int box, Vector3 from, Vector3 to, out int piece)
    {
        piece = -1;

        if (placed[box] is not { } pieces)
            return false;

        for (int i = 0; i < pieces.Length; i++)
        {
            ref readonly var p = ref pieces[i];
            Vector3 a = from - p.Middle, b = to - p.Middle;
            float gap = Vector3.Dot(p.Normal, a), at = gap / (gap - Vector3.Dot(p.Normal, b));

            if (!(MathF.Abs(gap) > p.Reach && at > 0 && at < SightTree.Arrived))
                continue;

            var cross = a + at * (b - a);

            if (MathF.Abs(Vector3.Dot(p.Side, cross)) <= p.HalfSide && MathF.Abs(Vector3.Dot(p.Up, cross)) <= p.HalfUp)
            {
                piece = box * ThingShape.Most + i;
                patience[box] = Trusted;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Takes the points out of <paramref name="left"/> whose line from the eye this piece stops, and answers how many it
    /// took: none when its thing has moved or is gone since the piece was remembered.
    /// </summary>
    [SkipLocalsInit]
    public int Cover(int piece, Vector3 eye, float* points, int count, ref PointSet left)
    {
        int box = piece / ThingShape.Most, number = piece % ThingShape.Most;

        // A sleeping thing is not asked about either: the engine let everything through it.
        if (placed[box] is not { } pieces || number >= pieces.Length || patience[box] <= 0)
            return 0;

        ref readonly var p = ref pieces[number];
        var from = eye - p.Middle;
        float gap = Vector3.Dot(p.Normal, from);

        if (!(MathF.Abs(gap) > p.Reach))
            return 0;

        Vector256<float> ex = Vector256.Create(eye.X), ey = Vector256.Create(eye.Y), ez = Vector256.Create(eye.Z);
        Vector256<float> side = Vector256.Create(Vector3.Dot(p.Side, from)), up = Vector256.Create(Vector3.Dot(p.Up, from));
        Vector256<float> start = Vector256.Create(gap), arrived = Vector256.Create(SightTree.Arrived), zero = Vector256<float>.Zero;
        Vector256<float> halfSide = Vector256.Create(p.HalfSide), halfUp = Vector256.Create(p.HalfUp);
        ulong low = 0, high = 0;

        for (int i = 0; i < count; i += 8)
        {
            ulong bits = i < 64 ? left.Low >> i : left.High >> (i - 64);

            if ((bits & 255) == 0)
                continue;

            var x = Vector256.LoadAligned(points + i) - ex;
            var y = Vector256.LoadAligned(points + BodyPoints.Room + i) - ey;
            var z = Vector256.LoadAligned(points + 2 * BodyPoints.Room + i) - ez;
            // How far along each line the plane is; a line that never meets it gives a number outside or none at all.
            var at = -start / Along(p.Normal, x, y, z);
            var hit = Vector256.GreaterThan(at, zero) & Vector256.LessThan(at, arrived)
                & Vector256.LessThanOrEqual(Vector256.Abs(side + at * Along(p.Side, x, y, z)), halfSide)
                & Vector256.LessThanOrEqual(Vector256.Abs(up + at * Along(p.Up, x, y, z)), halfUp);
            ulong found = hit.ExtractMostSignificantBits();

            if (i < 64)
                low |= found << i;
            else
                high |= found << (i - 64);
        }

        low &= left.Low;
        high &= left.High;
        left.Low ^= low;
        left.High ^= high;

        if ((low | high) != 0)
            patience[box] = Trusted;

        return BitOperations.PopCount(low) + BitOperations.PopCount(high);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Along(Vector3 way, Vector256<float> x, Vector256<float> y, Vector256<float> z) =>
        Vector256.Create(way.X) * x + Vector256.Create(way.Y) * y + Vector256.Create(way.Z) * z;
}
