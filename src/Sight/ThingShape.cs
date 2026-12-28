using System.Numerics;

namespace AntiWallHack.Sight;

/// <summary>
/// A flat rectangle inside a thing, in the thing's own axes. Every line through it ends at the thing, wherever the line
/// comes from: the thing's hull was found on both sides of it all over.
/// </summary>
/// <param name="Axis">The axis it stands across (0, 1 or 2); the other two follow it in order.</param>
/// <param name="Depth">Where on that axis it stands.</param>
/// <param name="Reach">How far the thing's hull reaches from it along that axis: an eye closer than this may be inside the thing.</param>
/// <param name="Low">Its low corner along the two other axes.</param>
/// <param name="High">Its high corner along the two other axes.</param>
public readonly record struct Plate(int Axis, float Depth, float Reach, Vector2 Low, Vector2 High);

/// <summary>
/// What a thing (a door, a crate) stops, learnt from the engine while the thing stands still. A box around a thing says
/// nothing about windows in it or air beside it, so each of its three middle planes is tried at places four units apart,
/// from the front and from the back. Where the engine stops the line on both sides of the plane at every place, that part of
/// the plane, provided its rim is closed too, is a <see cref="Plate"/>. What is not covered by one is still asked of the
/// engine, line by line.
/// A shape is in the thing's own axes, so it is learnt once for all things of one model and holds after they moved.
/// </summary>
public sealed class ThingShape
{
    /// <summary>Plates a thing can have.</summary>
    public const int Most = 16;

    // Units between two places, places along one axis, how far inside the hull the outermost lie, and how small a plate may be.
    private const float Step = 4, Inset = 1f / 32, Smallest = 12;
    private const int Places = 64, PerPlane = 5;
    private const float Largest = 1.5f * Step * Places;

    // How far the two sides may miss the plane: the engine's own rounding.
    private const float Slack = 1f / 64;

    private readonly List<Plate> plates = [];
    private Func<Vector3, Vector3, Halt>? ask;
    private Pose pose;
    private int box;
    private IEnumerator<int>? work;

    /// <summary>What is known of the shape; empty until <see cref="Known"/>.</summary>
    public IReadOnlyList<Plate> Plates => Known ? plates : [];

    /// <summary>Whether everything has been asked.</summary>
    public bool Known { get; private set; }

    /// <summary>The engine let a line through a plate: the shape is not what it was taken for, and is not learnt again.</summary>
    public void Refuse()
    {
        plates.Clear();
        (work, Known) = (null, true);
    }

    /// <summary>
    /// Goes on asking about the thing as it stands, for about so many lines, and from the beginning when it stands otherwise
    /// than the last time or is another one of its kind. Answers how many lines it took.
    /// </summary>
    /// <param name="engine">Asks the engine about one line.</param>
    /// <param name="stands">How the thing stands.</param>
    /// <param name="number">The number by which the engine's answers name the thing.</param>
    /// <param name="lines">Lines allowed.</param>
    public int Learn(Func<Vector3, Vector3, Halt> engine, in Pose stands, int number, int lines)
    {
        if (Known)
            return 0;

        if (work == null || number != box || stands != pose)
        {
            plates.Clear();
            work = All().GetEnumerator();
        }

        (ask, pose, box) = (engine, stands, number);

        int asked = 0;

        while (asked < lines)
        {
            if (!work.MoveNext())
            {
                (work, Known) = (null, true);
                break;
            }

            asked += work.Current;
        }

        return asked;
    }

    // Each step answers how many lines it asked.
    private IEnumerable<int> All()
    {
        for (int axis = 0; axis < 3; axis++)
        {
            var size = pose.Maxs - pose.Mins;
            float wide = size[(axis + 1) % 3], high = size[(axis + 2) % 3];

            if (wide < MovingWalls.Least || high < MovingWalls.Least || wide > Largest || high > Largest)
                continue;

            foreach (int lines in Plane(axis))
                yield return lines;
        }
    }

    private IEnumerable<int> Plane(int axis)
    {
        float[] across = Spots((axis + 1) % 3), up = Spots((axis + 2) % 3);
        float depth = float.NaN;

        // Where the plane stands: between the thing's two sides at its middle, or at one of four places around it.
        for (int spot = 0; spot < 5 && !float.IsFinite(depth); spot++)
        {
            int i = spot == 0 ? across.Length / 2 : across.Length * (spot % 2 == 0 ? 1 : 3) / 4, j = spot == 0 ? up.Length / 2 : up.Length * (spot < 3 ? 1 : 3) / 4;
            var (front, back) = Sides(axis, across[i], up[j]);
            depth = (front + back) / 2;
            yield return 2;
        }

        if (!float.IsFinite(depth))
            yield break;

        var good = new bool[across.Length, up.Length];

        for (int i = 0; i < across.Length; i++)
            for (int j = 0; j < up.Length; j++)
            {
                good[i, j] = Holds(axis, depth, across[i], up[j]);
                yield return 2;
            }

        var taken = new bool[across.Length - 1, up.Length - 1];
        var split = new bool[across.Length - 1, up.Length - 1];

        foreach (int lines in Cracks(axis, across, up, good, split, turned: false))
            yield return lines;

        foreach (int lines in Cracks(axis, up, across, good, split, turned: true))
            yield return lines;

        float reach = MathF.Max(depth - pose.Mins[axis], pose.Maxs[axis] - depth) + 1;

        for (int n = 0; n < PerPlane && plates.Count < Most; n++)
        {
            var (i0, i1, j0, j1) = Widest(good, split, taken);
            yield return 1;

            if (i1 <= i0)
                break;

            for (int i = i0; i < i1; i++)
                for (int j = j0; j < j1; j++)
                    taken[i, j] = true;

            // Its sides moved outwards to where the thing really ends, but over no crack.
            var side = new float[4];

            for (int s = 0; s < 4; s++)
            {
                bool along = s < 2;
                float[] mine = along ? across : up, other = along ? up : across;
                int at = s switch { 0 => i0, 1 => i1, 2 => j0, _ => j1 }, next = at + (s % 2 == 0 ? -1 : 1), from = along ? j0 : i0, to = along ? j1 : i1;
                side[s] = mine[at];

                bool cracked = false;

                for (int i = from; i < to && next >= 0 && next < mine.Length; i++)
                    cracked |= along ? split[Math.Min(at, next), i] : split[i, Math.Min(at, next)];

                if (next < 0 || next >= mine.Length || cracked)
                    continue;

                // First in small steps, so that nothing is stepped over, then by halves.
                float inside = mine[at], outside = inside, middle = other[(from + to) / 2], step = (mine[next] - inside) / 12;
                bool Holding(float place) => along ? Holds(axis, depth, place, middle) : Holds(axis, depth, middle, place);

                for (int i = 0; i < 12 && inside == outside; i++)
                {
                    outside += step;
                    inside = Holding(outside) ? outside : inside;
                    yield return 2;
                }

                for (int halving = 0; halving < 4 && inside != outside; halving++)
                {
                    float half = (inside + outside) / 2;
                    (inside, outside) = Holding(half) ? (half, outside) : (inside, half);
                    yield return 2;
                }

                inside += s % 2 == 0 ? Inset : -Inset;
                bool all = true;

                for (int i = from; i <= to && all; i++)
                {
                    all = along ? Holds(axis, depth, inside, other[i]) : Holds(axis, depth, other[i], inside);
                    yield return 2;
                }

                if (all)
                    side[s] = inside;
            }

            bool shut = side[1] - side[0] >= Smallest && side[3] - side[2] >= Smallest;

            // Between two sides there may be air, as in a shelf: then a line could come in at the rim and leave there again.
            for (int s = 0; s < 4 && shut; s++)
            {
                float edge = side[s], away = s % 2 == 0 ? -1 : 1, from = side[s < 2 ? 2 : 0], to = side[s < 2 ? 3 : 1];
                int steps = (int)MathF.Ceiling((to - from) / Step);

                for (int i = 0; i <= steps && shut; i++)
                {
                    float at = from + (to - from) * i / steps;
                    shut = s < 2 ? Shut(axis, depth, new(edge + away, at), new(edge - away, at)) : Shut(axis, depth, new(at, edge + away), new(at, edge - away));
                    yield return 2;
                }
            }

            if (shut)
                plates.Add(new Plate(axis, depth, reach, new(side[0], side[2]), new(side[1], side[3])));
        }
    }

    // A crack between two boards or two wings of a door is thinner than the net. Three lines of places a unit apart, each a
    // third of a unit further on, are laid across the thing each way; where one falls through between two good places, that
    // part of the thing is left out.
    private IEnumerable<int> Cracks(int axis, float[] along, float[] other, bool[,] good, bool[,] split, bool turned)
    {
        const int Rows = 3;

        for (int row = 0; row < Rows; row++)
        {
            int j = other.Length * (2 * row + 1) / (2 * Rows), from = (other.Length - 1) * row / Rows, to = (other.Length - 1) * (row + 1) / Rows;

            for (int i = 0; i + 1 < along.Length; i++)
            {
                if (turned ? !good[j, i] || !good[j, i + 1] : !good[i, j] || !good[i + 1, j])
                    continue;

                bool whole = true;

                for (float at = along[i] + (1f + row) / Rows; at < along[i + 1] && whole; at++)
                {
                    whole = turned ? Holds(axis, float.NaN, other[j], at) : Holds(axis, float.NaN, at, other[j]);
                    yield return 2;
                }

                for (int k = from; k < to && !whole; k++)
                    split[turned ? k : i, turned ? i : k] = true;
            }
        }
    }

    // The places along one axis, from one end of the hull to the other.
    private float[] Spots(int axis)
    {
        float low = pose.Mins[axis] + Inset, high = pose.Maxs[axis] - Inset;
        var spots = new float[Math.Clamp((int)MathF.Ceiling((high - low) / Step), 1, Places) + 1];

        for (int i = 0; i < spots.Length; i++)
            spots[i] = low + (high - low) * i / (spots.Length - 1);

        return spots;
    }

    // Whether the thing is on both sides of the plane at a place; with no plane given, whether it is there at all.
    private bool Holds(int axis, float depth, float across, float up)
    {
        var (front, back) = Sides(axis, across, up);
        return float.IsNaN(depth) ? float.IsFinite(front) : front <= depth + Slack && back >= depth - Slack;
    }

    // Whether the thing itself is closed at a place on a plate's edge. A line from beside it into it tells, unless a frame or
    // the floor is in the way: then it is asked whether the thing is solid within, or from as near as a line can start.
    private bool Shut(int axis, float depth, Vector2 beside, Vector2 within)
    {
        Vector3 to = On(axis, depth, within.X, within.Y), from = On(axis, depth, beside.X, beside.Y);
        return ask!(from, to).By == box || ask!(to, from) is { By: MovingWalls.Unsure, Fraction: 0 } || ask!(Vector3.Lerp(to, from, 0.55f), to).By == box;
    }

    private Vector3 On(int axis, float depth, float across, float up)
    {
        Vector3 at = default;
        at[axis] = depth;
        at[(axis + 1) % 3] = across;
        at[(axis + 2) % 3] = up;
        return pose.At(at);
    }

    // How far along the axis the thing begins and ends at a place; not a number where a line does not end at it.
    private (float Front, float Back) Sides(int axis, float across, float up)
    {
        float low = pose.Mins[axis] - 1, high = pose.Maxs[axis] + 1;
        Vector3 one = On(axis, low, across, up), other = On(axis, high, across, up);
        Halt front = ask!(one, other), back = ask(other, one);
        return front.By == box && back.By == box && front.Fraction > 0 && back.Fraction > 0
            ? (low + (high - low) * front.Fraction, high - (high - low) * back.Fraction)
            : (float.NaN, float.NaN);
    }

    // The rectangle of places that holds the most squares no plate has yet, every one of its places good.
    private static (int I0, int I1, int J0, int J1) Widest(bool[,] good, bool[,] split, bool[,] taken)
    {
        int wide = taken.GetLength(0), high = taken.GetLength(1), most = 0;
        (int, int, int, int) best = default;
        var whole = new bool[wide];
        var fresh = new int[wide];

        for (int j0 = 0; j0 < high; j0++)
        {
            Array.Fill(whole, true);
            Array.Clear(fresh);

            for (int j1 = j0; j1 < high; j1++)
            {
                for (int i = 0, start = 0, sum = 0; i < wide; i++)
                {
                    whole[i] &= !split[i, j1] && good[i, j1] && good[i + 1, j1] && good[i, j1 + 1] && good[i + 1, j1 + 1];
                    fresh[i] += taken[i, j1] ? 0 : 1;

                    if (!whole[i])
                    {
                        (start, sum) = (i + 1, 0);
                        continue;
                    }

                    sum += fresh[i];

                    // Of two that gain the same the larger one: plates may lie over each other.
                    if (sum > most || (sum == most && sum > 0 && (i + 1 - start) * (j1 + 1 - j0) > (best.Item2 - best.Item1) * (best.Item4 - best.Item3)))
                        (most, best) = (sum, (start, i + 1, j0, j1 + 1));
                }
            }
        }

        // One square of the net is not worth a plate.
        return most > 1 ? best : default;
    }
}
