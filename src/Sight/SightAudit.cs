using System.Numerics;

namespace AntiWallHack.Sight;

/// <summary>
/// Counts what the engine says about lines the tree stops. The two agree as long as the tree belongs to the map; a game
/// update that changes what stops a line, or a map that is not what its tree was made from, shows here within seconds.
/// </summary>
public sealed class SightAudit
{
    // Disagreements forgiven: a handful, and one line in two hundred on top. A line that slides along an edge can fall on
    // either side of it in two different calculations.
    private const int Forgiven = 4, Share = 200;

    private readonly HashSet<(int, int, int)> places = [];

    /// <summary>Lines compared with the engine.</summary>
    public int Asked { get; private set; }

    /// <summary>Lines of those that the engine lets through.</summary>
    public int Against { get; private set; }

    /// <summary>Whether the tree can no longer be believed.</summary>
    public bool Broken => Against > Forgiven + Asked / Share;

    /// <summary>The engine stops this line too.</summary>
    public void Agree() => Asked++;

    /// <summary>The engine lets a line through that the tree stops at this place. Answers whether the place is new.</summary>
    public bool Disagree(Vector3 at)
    {
        Asked++;
        Against++;
        return places.Count < 64 && places.Add(((int)MathF.Floor(at.X / 64), (int)MathF.Floor(at.Y / 64), (int)MathF.Floor(at.Z / 64)));
    }
}
