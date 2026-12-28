using System.Numerics;
using AntiWallHack.Sight;

namespace AntiWallHack.ThirtyTwo;

/// <summary>
/// What the viewer could really see: lines from the real eye to 260 points all over the target's real collision hull,
/// about four units apart. No padding, no lead, no memory of walls beyond one hint.
/// </summary>
public sealed class Truth(SightTree tree)
{
    private static readonly Vector3[] Shape = MakeShape();

    /// <summary>Points on the hull.</summary>
    public static int Points => Shape.Length;

    // On a unit box: x and y in -1..1, z in 0..1.
    private static Vector3[] MakeShape()
    {
        var points = new List<Vector3>();

        for (int row = 0; row < 12; row++)
            for (int column = 0; column < 5; column++)
            {
                float along = -1 + 2 * (column + (row % 2 == 0 ? 0.25f : 0.75f)) / 5, height = row / 11f;
                points.Add(new(1, along, height));
                points.Add(new(-1, along, height));
                points.Add(new(along, 1, height));
                points.Add(new(along, -1, height));
            }

        for (int x = -2; x <= 2; x++)
            for (int y = -2; y <= 1; y++)
                points.Add(new(x / 2.5f, (y + 0.5f) / 2f, 1));

        return [.. points];
    }

    /// <summary>Whether any point of the hull is in sight; <paramref name="hint"/> is the point that was last.</summary>
    public bool InSight(in PlayerState viewer, in PlayerState target, ref int hint)
    {
        if (hint >= 0 && Open(viewer.Eye, in target, hint))
            return true;

        for (int i = 0; i < Shape.Length; i++)
        {
            if (Open(viewer.Eye, in target, i))
            {
                hint = i;
                return true;
            }
        }

        hint = -1;
        return false;
    }

    /// <summary>How many of the points are in sight, and one of them relative to the feet (to look into a mistake).</summary>
    public (int Open, Vector3 One) Count(in PlayerState viewer, in PlayerState target)
    {
        int open = 0;
        var one = Vector3.Zero;

        for (int i = 0; i < Shape.Length; i++)
            if (Open(viewer.Eye, in target, i))
            {
                open++;
                one = At(in target, i) - target.Origin;
            }

        return (open, one);
    }

    private bool Open(Vector3 eye, in PlayerState target, int point) => tree.Blocker(eye, At(in target, point)) < 0;

    // A twentieth of a unit inside the hull.
    private static Vector3 At(in PlayerState target, int point)
    {
        var s = Shape[point];
        return target.Origin + new Vector3(s.X * (target.Maxs.X - 0.05f), s.Y * (target.Maxs.Y - 0.05f), 0.5f + s.Z * (target.Maxs.Z - 1));
    }
}
