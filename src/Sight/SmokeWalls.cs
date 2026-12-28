using System.Numerics;
using System.Runtime.Intrinsics;

namespace AntiWallHack.Sight;

/// <summary>
/// The smokes of a tick, by the plugin's own rule: a target is hidden when smoke stops every one of its lines. The
/// plugin walks each line cell by cell. Here every smoke first gives a few boxes in which each cell alone stops a line
/// (density 0.8 and more), and eight lines at once are tried against those; only a line that misses them is walked.
/// </summary>
/// <remarks>
/// A line that goes through such a box passes through one of its cells, and the walk ends there with the same answer. The
/// boxes are drawn in by two units, more than the walk's rounding and the one unit it skips where it enters a smoke. So
/// this never hides a line that the plugin's walk lets through.
/// </remarks>
internal sealed unsafe class SmokeWalls
{
    private const int Most = 32, Boxes = 4, Side = 16;
    private const float Inset = 2;

    private readonly SmokeVolume?[] volumes = new SmokeVolume?[Most];
    private readonly Vector3[] centers = new Vector3[Most];
    private readonly float[] ages = new float[Most];
    private readonly bool[] wanted = new bool[Most];
    private readonly ushort[] rows = new ushort[Side * Side];
    private int count;

    /// <summary>Lines walked cell by cell since <see cref="BeginTick"/>, once for each smoke in the way.</summary>
    public int Walks { get; private set; }

    /// <summary>Walks allowed in a tick (the plugin's own number); past it a line counts as clear.</summary>
    public int Allowed { get; init; } = 2048;

    /// <summary>Forgets last tick's smokes.</summary>
    public void BeginTick() => (count, Walks) = (0, 0);

    /// <summary>Takes in one smoke whose cells are ready (<see cref="SmokeOcclusion.Prepare"/>, <see cref="SmokeCells"/>).</summary>
    public int Add(SmokeVolume volume) => Add(volume.Center, volume.Age, volume);

    /// <summary>
    /// Takes in one smoke of this age and answers its number, or -1 when there are too many. One without a volume hides
    /// nobody; whether it is worth reading out of the game is what <see cref="Wanted"/> tells afterwards.
    /// </summary>
    public int Add(Vector3 center, float age, SmokeVolume? volume)
    {
        if (count == Most)
            return -1;

        if (volume != null)
        {
            volume.Age = age;

            if (!volume.Measured)
                FindBoxes(volume);
        }

        (centers[count], ages[count], volumes[count], wanted[count]) = (center, age, volume, false);
        return count++;
    }

    /// <summary>Whether a line between two opponents that no wall stops ran through this smoke since <see cref="BeginTick"/>.</summary>
    public bool Wanted(int smoke) => smoke < count && wanted[smoke];

    /// <summary>
    /// Whether this line, which no wall stops, runs through a smoke that has been read. If not, the target at its end is in
    /// sight and nothing else need be asked. Every smoke it runs through is noted as wanted.
    /// </summary>
    public bool Meets(Vector3 from, Vector3 to)
    {
        bool read = false;

        for (int i = 0; i < count; i++)
        {
            if (!SmokeOcclusion.ClipFast(centers[i], from, to - from, out _, out _))
                continue;

            wanted[i] = true;
            read |= volumes[i] != null;
        }

        return read;
    }

    /// <summary>
    /// Whether smoke stops every line from every start (each so many seconds ahead) to every point.
    /// <paramref name="hint"/> is the line that was clear last time, tried first.
    /// </summary>
    public bool Hides(ReadOnlySpan<Vector3> starts, ReadOnlySpan<float> ahead, float* points, int number, ref int hint)
    {
        if (count == 0)
            return false;

        if (hint < number * starts.Length && !Stops(starts[hint / number], At(points, hint % number), ahead[hint / number]))
            return false;

        for (int start = 0; start < starts.Length; start++)
        {
            var from = starts[start];
            float seconds = ahead[start];
            var left = PointSet.First(number);

            for (int s = 0; s < count && !left.None; s++)
                if (volumes[s] is { } volume && SmokeOcclusion.AgeScale(ages[s] + seconds) >= 0.2f)
                    fixed (float* boxes = volume.Boxes)
                        for (int b = 0; b < Boxes && !left.None; b++)
                            Cover(boxes + b * 6, from, points, number, ref left);

            for (; !left.None; left.Drop(left.Next))
            {
                if (Stops(from, At(points, left.Next), seconds))
                    continue;

                hint = start * number + left.Next;
                return false;
            }
        }

        return true;
    }

    private static Vector3 At(float* points, int i) => new(points[i], points[BodyPoints.Room + i], points[2 * BodyPoints.Room + i]);

    /// <summary>The plugin's own answer for one line (SmokeManager.IsBlockedLine).</summary>
    public bool Stops(Vector3 from, Vector3 to, float seconds)
    {
        float total = 0;

        for (int i = 0; i < count; i++)
        {
            if (volumes[i] is not { } volume || !SmokeOcclusion.ClipFast(centers[i], from, to - from, out _, out _))
                continue;

            if (Walks >= Allowed)
                return false;

            Walks++;
            total += SmokeOcclusion.Contribution(volume, from, to, seconds);

            if (total >= 0.2f)
                return true;
        }

        return false;
    }

    // Takes the points out whose line goes through the box.
    private static void Cover(float* box, Vector3 from, float* points, int number, ref PointSet left)
    {
        if (!(box[0] < box[3]))
            return;

        Vector256<float> zero = Vector256<float>.Zero, one = Vector256<float>.One;

        for (int i = 0; i < number; i += 8)
        {
            Vector256<float> enter = zero, leave = one;

            for (int axis = 0; axis < 3; axis++)
            {
                var way = Vector256.LoadAligned(points + axis * BodyPoints.Room + i) - Vector256.Create(from[axis]);
                // A way of zero becomes a tiny one, so that no lane turns into "no number".
                way = Vector256.ConditionalSelect(Vector256.LessThan(Vector256.Abs(way), Vector256.Create(1e-6f)), Vector256.Create(1e-6f), way);
                Vector256<float> a = Vector256.Create(box[axis] - from[axis]) / way, b = Vector256.Create(box[3 + axis] - from[axis]) / way;
                enter = Vector256.Max(enter, Vector256.Min(a, b));
                leave = Vector256.Min(leave, Vector256.Max(a, b));
            }

            ulong hit = Vector256.LessThan(enter, leave).ExtractMostSignificantBits();

            if (i < 64)
                left.Low &= ~(hit << i);
            else
                left.High &= ~(hit << (i - 64));
        }
    }

    // Boxes of 2x2x2 groups whose eight cells all stop a line. Each grows from the middle of the smoke, in another order of
    // the axes, so that together they fill more of a ball than one box can.
    private void FindBoxes(SmokeVolume volume)
    {
        float[] boxes = volume.Boxes;
        volume.Measured = true;
        Array.Clear(boxes);
        Array.Clear(rows);
        int full = 0;
        var sum = Vector3.Zero;

        fixed (float* cells = volume.Cell)
            for (int group = 0; group < Side * Side * Side; group++)
            {
                // Cells lie in Morton order, so eight in a row are one group.
                if (Vector256.GreaterThanOrEqual(Vector256.Load(cells + group * 8), Vector256.Create(0.8f)).ExtractMostSignificantBits() != 255)
                    continue;

                int x = Unmix(group), y = Unmix(group >> 1), z = Unmix(group >> 2);
                rows[z * Side + y] |= (ushort)(1 << x);
                sum += new Vector3(x, y, z);
                full++;
            }

        if (full == 0)
            return;

        var middle = sum / full + new Vector3(0.5f);
        int mx = (int)middle.X, my = (int)middle.Y, mz = (int)middle.Z;

        if ((rows[mz * Side + my] >> mx & 1) == 0)
            return;

        var corner = volume.Center - new Vector3(320);

        for (int b = 0; b < Boxes; b++)
        {
            // low and high of x, y and z, both included.
            Span<int> low = [mx, my, mz], high = [mx, my, mz];

            if (b < 3)
                Grow(low, high, b, (b + 1) % 3, 9);

            Grow(low, high, 0, 1, 2);

            for (int axis = 0; axis < 3; axis++)
            {
                boxes[b * 6 + axis] = corner[axis] + low[axis] * 40 + Inset;
                boxes[b * 6 + 3 + axis] = corner[axis] + (high[axis] + 1) * 40 - Inset;
            }
        }
    }

    // Grows a box along the given axes, one group to each side in turn, for as long as only full groups are added.
    private void Grow(Span<int> low, Span<int> high, int first, int second, int third)
    {
        for (bool more = true; more;)
        {
            more = false;

            for (int axis = 0; axis < 3; axis++)
            {
                if (axis != first && axis != second && axis != third)
                    continue;

                if (low[axis] > 0 && Full(low, high, axis, low[axis] - 1))
                    (low[axis], more) = (low[axis] - 1, true);

                if (high[axis] < Side - 1 && Full(low, high, axis, high[axis] + 1))
                    (high[axis], more) = (high[axis] + 1, true);
            }
        }
    }

    private bool Full(ReadOnlySpan<int> low, ReadOnlySpan<int> high, int axis, int at)
    {
        int x0 = axis == 0 ? at : low[0], x1 = axis == 0 ? at : high[0], y0 = axis == 1 ? at : low[1], y1 = axis == 1 ? at : high[1];
        int z0 = axis == 2 ? at : low[2], z1 = axis == 2 ? at : high[2], mask = (1 << (x1 + 1)) - (1 << x0);

        for (int z = z0; z <= z1; z++)
            for (int y = y0; y <= y1; y++)
                if ((rows[z * Side + y] & mask) != mask)
                    return false;

        return true;
    }

    // Every third bit of a group's number, from the lowest.
    private static int Unmix(int group) => (group & 1) | ((group >> 2) & 2) | ((group >> 4) & 4) | ((group >> 6) & 8);
}
