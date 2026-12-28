using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace AntiWallHack.Sight;

/// <summary>
/// What can stop a line of sight but is not part of the map's static collision: doors, breakable things, moving brushes,
/// props of the game. They are kept as boxes that whoever owns this moves along with them. A line the static map leaves
/// clear is clear for certain when it touches none of these boxes; only a line that does is worth asking the engine
/// about. A box in the wrong place therefore never hides anybody: the engine has the last word on every line.
/// </summary>
public sealed unsafe class MovingWalls : IDisposable
{
    /// <summary>A thing narrower than this in two directions is left out: what it alone hides is shown.</summary>
    public const float Least = 32;

    /// <summary>Boxes that fit; what comes after them is left out, so it hides nobody.</summary>
    public const int Room = 1024;

    /// <summary>An answer of <see cref="Stops"/>: nothing stops the line.</summary>
    public const int Passed = -1;

    /// <summary>An answer of <see cref="Stops"/>: something stops the line that has no box here.</summary>
    public const int Other = -2;

    /// <summary>An answer of <see cref="Stops"/>: it cannot be told (the line starts inside something).</summary>
    public const int Unsure = -3;

    // A box whose lines the engine lets through this often in a row is no wall (an open door's frame, a trigger, a cage):
    // it sleeps until it moves or is woken. One that has stopped a line is trusted for longer.
    private const int Patience = 40, Trusted = 400;

    // Blocks of eight boxes: low x, y, z, then high x, y, z.
    private readonly float* store = (float*)NativeMemory.AlignedAlloc(Room / 8 * 48 * 4, 64);
    private readonly (Vector3 Min, Vector3 Max)[] bounds = new (Vector3, Vector3)[Room];
    private readonly int[] patience = new int[Room];
    private readonly bool[] used = new bool[Room];
    private readonly Stack<int> free = new(Room);
    private int top;

    /// <summary>Boxes held, also those asleep.</summary>
    public int Count { get; private set; }

    /// <summary>Asks the engine what stops this line: a box's number, or one of the three answers above; null when there is no engine.</summary>
    public Func<Vector3, Vector3, int>? Stops { get; init; }

    /// <summary>The engine's lines allowed in one tick; past it, a line that touches a box is undecided and the player is shown.</summary>
    public int Allowed { get; init; } = 128;

    /// <summary>Engine lines asked since <see cref="BeginTick"/>.</summary>
    public int Asked { get; private set; }

    /// <summary>Lines since <see cref="BeginTick"/> that the engine should have been asked about and was not.</summary>
    public int Skipped { get; private set; }

    /// <summary>Starts a tick; the boxes stay.</summary>
    public void BeginTick() => (Asked, Skipped) = (0, 0);

    /// <summary>Forgets all boxes.</summary>
    public void Clear()
    {
        (Count, top) = (0, 0);
        free.Clear();
        Array.Clear(used);
    }

    /// <summary>Whether a thing of this size is worth a box: large enough in two directions.</summary>
    public static bool Fits(Vector3 min, Vector3 max)
    {
        var size = max - min;
        return (size.X >= Least ? 1 : 0) + (size.Y >= Least ? 1 : 0) + (size.Z >= Least ? 1 : 0) >= 2;
    }

    /// <summary>Adds one thing's world box and answers its number, or -1 when it is too small or there is no room.</summary>
    public int Add(Vector3 min, Vector3 max)
    {
        if (!Fits(min, max) || (free.Count == 0 && top == Room))
            return -1;

        if (!free.TryPop(out int box))
        {
            // A new block starts with boxes that no line can touch.
            if (top % 8 == 0)
                for (int lane = 0; lane < 8; lane++)
                    Put(top + lane, new(float.PositiveInfinity), new(float.NegativeInfinity));

            box = top++;
        }

        Count++;
        used[box] = true;
        Move(box, min, max);
        return box;
    }

    /// <summary>Puts a box somewhere else, and awake.</summary>
    public void Move(int box, Vector3 min, Vector3 max)
    {
        bounds[box] = (min, max);
        Wake(box);
    }

    /// <summary>Has a sleeping box asked about again.</summary>
    public void Wake(int box)
    {
        if (!used[box])
            return;

        patience[box] = Patience;
        Put(box, bounds[box].Min, bounds[box].Max);
    }

    /// <summary>Whether the engine let every line through this box, so that it is not asked about for now.</summary>
    public bool Asleep(int box) => used[box] && patience[box] <= 0;

    /// <summary>Takes a box away; its number may be given to another.</summary>
    public void Remove(int box)
    {
        if (!used[box])
            return;

        used[box] = false;
        Count--;
        free.Push(box);
        Put(box, new(float.PositiveInfinity), new(float.NegativeInfinity));
    }

    private void Put(int box, Vector3 min, Vector3 max)
    {
        float* block = store + box / 8 * 48 + box % 8;

        for (int axis = 0; axis < 3; axis++)
        {
            block[axis * 8] = min[axis];
            block[24 + axis * 8] = max[axis];
        }
    }

    /// <summary>
    /// Whether something of these really stops the line. When that was not asked because the tick's allowance is used up,
    /// the answer is no and <paramref name="unsure"/> says so.
    /// </summary>
    public bool Stop(Vector3 from, Vector3 to, out bool unsure)
    {
        unsure = false;

        if (Stops == null || !Touches(from, to))
            return false;

        if (Asked >= Allowed)
        {
            Skipped++;
            unsure = true;
            return false;
        }

        Asked++;
        int by = Stops(from, to);

        if (by == Passed)
            Blame(from, to);
        else if (by >= 0 && used[by])
            patience[by] = Trusted;

        return by >= 0 || by == Other;
    }

    /// <summary>Whether the line touches a box.</summary>
    public bool Touches(Vector3 from, Vector3 to)
    {
        var line = new Line(from, to);

        for (float* b = store; b < store + (top + 7) / 8 * 48; b += 48)
            if (line.Meets(b) != 0)
                return true;

        return false;
    }

    // The engine let this line through: every box it touches loses some patience, and at the end of it sleeps.
    private void Blame(Vector3 from, Vector3 to)
    {
        var line = new Line(from, to);

        for (int block = 0; block < (top + 7) / 8; block++)
            for (uint hits = line.Meets(store + block * 48); hits != 0; hits &= hits - 1)
            {
                int box = block * 8 + BitOperations.TrailingZeroCount(hits);

                if (--patience[box] <= 0)
                    Put(box, new(float.PositiveInfinity), new(float.NegativeInfinity));
            }
    }

    // A line against eight boxes at once.
    private readonly struct Line
    {
        private readonly Vector256<float> ox, oy, oz, wx, wy, wz;

        public Line(Vector3 from, Vector3 to)
        {
            // A way of zero becomes a tiny one, so that no lane turns into "no number".
            var way = to - from;
            (ox, oy, oz) = (Vector256.Create(from.X), Vector256.Create(from.Y), Vector256.Create(from.Z));
            (wx, wy, wz) = (Vector256.Create(1 / Off(way.X)), Vector256.Create(1 / Off(way.Y)), Vector256.Create(1 / Off(way.Z)));
        }

        public uint Meets(float* b)
        {
            Vector256<float> ax = (Vector256.Load(b) - ox) * wx, bx = (Vector256.Load(b + 24) - ox) * wx;
            Vector256<float> ay = (Vector256.Load(b + 8) - oy) * wy, by = (Vector256.Load(b + 32) - oy) * wy;
            Vector256<float> az = (Vector256.Load(b + 16) - oz) * wz, bz = (Vector256.Load(b + 40) - oz) * wz;
            var enter = Vector256.Max(Vector256.Max(Vector256.Min(ax, bx), Vector256.Min(ay, by)), Vector256.Max(Vector256.Min(az, bz), Vector256<float>.Zero));
            var leave = Vector256.Min(Vector256.Min(Vector256.Max(ax, bx), Vector256.Max(ay, by)), Vector256.Min(Vector256.Max(az, bz), Vector256<float>.One));
            // An empty lane is outside in: its low side is at plus infinity and its high side at minus infinity.
            var held = Vector256.LessThan(Vector256.Load(b), Vector256.Load(b + 24));
            return (Vector256.LessThanOrEqual(enter, leave) & held).ExtractMostSignificantBits();
        }

        private static float Off(float way) => MathF.Abs(way) < 1e-6f ? 1e-6f : way;
    }

    /// <summary>Frees the boxes.</summary>
    public void Dispose()
    {
        NativeMemory.AlignedFree(store);
        GC.SuppressFinalize(this);
    }

    /// <summary>Frees the boxes when nobody did.</summary>
    ~MovingWalls() => NativeMemory.AlignedFree(store);
}
