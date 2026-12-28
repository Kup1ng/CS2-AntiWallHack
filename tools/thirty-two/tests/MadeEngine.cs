using System.Numerics;
using AntiWallHack.Sight;

namespace AntiWallHack.ThirtyTwo.Tests;

/// <summary>
/// Stands in for the engine: things made of solid boxes, each in the axes of its thing. It answers as the engine does, with
/// what stops a line first and where.
/// </summary>
internal sealed class MadeEngine
{
    /// <summary>One thing: how it stands and the solid boxes it is made of.</summary>
    public sealed class Thing
    {
        public required Pose Pose;
        public required (Vector3 Min, Vector3 Max)[] Solids;
    }

    /// <summary>The things by the number of their box.</summary>
    public Dictionary<int, Thing> Things { get; } = [];

    /// <summary>The height of a floor: a sheet of the map that stops lines from both sides and has nothing solid under it.</summary>
    public float Floor { get; set; } = float.NaN;

    /// <summary>Lines asked.</summary>
    public int Asked { get; set; }

    /// <summary>A box, given by its corners in the world, that is solid throughout.</summary>
    public static Thing Solid(Vector3 min, Vector3 max) => new() { Pose = Pose.Of(min, max), Solids = [(min, max)] };

    /// <summary>The answer to one line.</summary>
    public Halt Ask(Vector3 from, Vector3 to)
    {
        Asked++;
        var best = new Halt(MovingWalls.Passed);

        if ((from.Z - Floor) * (to.Z - Floor) < 0)
            best = new Halt(MovingWalls.Other, (from.Z - Floor) / (from.Z - to.Z));

        foreach (var (number, thing) in Things)
        {
            Vector3 a = Local(thing.Pose, from), b = Local(thing.Pose, to);

            foreach (var (min, max) in thing.Solids)
            {
                float at = Enters(a, b, min, max);

                if (at == 0)
                    return new Halt(MovingWalls.Unsure, 0);

                if (at < 0.99f && at < best.Fraction)
                    best = new Halt(number, at);
            }
        }

        return best;
    }

    /// <summary>Whether one of the solids stops the line.</summary>
    public bool Stops(Vector3 from, Vector3 to) => Ask(from, to).By != MovingWalls.Passed;

    private static Vector3 Local(in Pose pose, Vector3 at) => new(Vector3.Dot(at - pose.Origin, pose.X), Vector3.Dot(at - pose.Origin, pose.Y), Vector3.Dot(at - pose.Origin, pose.Z));

    // Where the line enters the box: 0 when it starts in it, 2 when it never does.
    private static float Enters(Vector3 from, Vector3 to, Vector3 min, Vector3 max)
    {
        double enter = double.NegativeInfinity, leave = double.PositiveInfinity;

        for (int axis = 0; axis < 3; axis++)
        {
            double way = (double)to[axis] - from[axis], low = (double)min[axis] - from[axis], high = (double)max[axis] - from[axis];

            if (Math.Abs(way) < 1e-9)
            {
                if (low > 0 || high < 0)
                    return 2;

                continue;
            }

            (low, high) = way > 0 ? (low / way, high / way) : (high / way, low / way);
            (enter, leave) = (Math.Max(enter, low), Math.Min(leave, high));
        }

        return enter > leave || leave < 0 || enter > 1 ? 2 : enter <= 0 ? 0 : (float)enter;
    }
}
