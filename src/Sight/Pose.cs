using System.Numerics;

namespace AntiWallHack.Sight;

/// <summary>How a thing stands in the world.</summary>
/// <param name="Origin">Where its own point zero is.</param>
/// <param name="X">The way its own x axis points, of length one.</param>
/// <param name="Y">The way its own y axis points.</param>
/// <param name="Z">The way its own z axis points.</param>
/// <param name="Mins">The low corner of its hull along those axes.</param>
/// <param name="Maxs">The high corner of its hull along those axes.</param>
public readonly record struct Pose(Vector3 Origin, Vector3 X, Vector3 Y, Vector3 Z, Vector3 Mins, Vector3 Maxs)
{
    // How much wider than the thing its box is taken, on every side.
    private const float Wider = 1;

    /// <summary>A thing that is not turned, given by its corners in the world.</summary>
    public static Pose Of(Vector3 min, Vector3 max) => new(Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, min, max);

    /// <summary>The way one of its axes points (0, 1 or 2).</summary>
    public Vector3 Axis(int axis) => axis == 0 ? X : axis == 1 ? Y : Z;

    /// <summary>Where a place on the thing is in the world.</summary>
    public Vector3 At(Vector3 local) => Origin + X * local.X + Y * local.Y + Z * local.Z;

    /// <summary>The box along the world's axes that holds the thing, a unit wider on every side.</summary>
    public (Vector3 Min, Vector3 Max) World()
    {
        Vector3 at = At((Mins + Maxs) / 2), half = (Maxs - Mins) / 2;
        var reach = Vector3.Abs(X) * half.X + Vector3.Abs(Y) * half.Y + Vector3.Abs(Z) * half.Z + new Vector3(Wider);
        return (at - reach, at + reach);
    }

    /// <summary>Whether a line touches the thing's own turned box, a unit wider on every side.</summary>
    public bool Meets(Vector3 from, Vector3 to)
    {
        from -= Origin;
        to -= Origin;
        float enter = 0, leave = 1;

        for (int axis = 0; axis < 3; axis++)
        {
            float a = Vector3.Dot(from, Axis(axis)), b = Vector3.Dot(to, Axis(axis)), way = b - a, low = Mins[axis] - Wider - a, high = Maxs[axis] + Wider - a;

            if (MathF.Abs(way) < 1e-6f)
            {
                if (low > 0 || high < 0)
                    return false;

                continue;
            }

            (low, high) = way > 0 ? (low / way, high / way) : (high / way, low / way);
            (enter, leave) = (MathF.Max(enter, low), MathF.Min(leave, high));
        }

        return enter <= leave;
    }
}

/// <summary>What the engine says about one line.</summary>
/// <param name="By">The number of the box that stops it, or one of the answers <see cref="MovingWalls.Passed"/>, <see cref="MovingWalls.Other"/> and <see cref="MovingWalls.Unsure"/>.</param>
/// <param name="Fraction">How much of its way the line got, 0 to 1; 0 when it started inside something.</param>
public readonly record struct Halt(int By, float Fraction = 1);
