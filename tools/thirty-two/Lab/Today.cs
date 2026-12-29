using System.Numerics;
using AntiWallHack.Sight;

namespace AntiWallHack.ThirtyTwo;

/// <summary>
/// The rule of the older check: the VIS table first, then lines from the eye (and from its lead) to its twelve points, each
/// until one is clear. As in the plugin its padding ends at <see cref="VisibilityMap.WidestPadding"/>. The lines are answered
/// from the map's static geometry instead of by the engine; there are no smokes, doors or props in these sessions.
/// </summary>
internal sealed class Today(SightTree tree, VisibilityMap? vis, SightField shared) : IDisposable
{
    private readonly BodyPoints points = new(64);
    private readonly Vector3[] eyes = new Vector3[64];
    private readonly int[] cells = new int[64], peeks = new int[64];

    /// <summary>Lines the engine would have been asked for on this tick.</summary>
    public long Lines { get; private set; }

    /// <summary>Pairs the table hid on this tick.</summary>
    public long Table { get; private set; }

    /// <summary>Starts a tick.</summary>
    public void BeginTick() => (Lines, Table) = (0, 0);

    /// <summary>Takes in a player that <paramref name="shared"/> already holds (its lead is the plugin's own).</summary>
    public void Set(int player, in PlayerState state, bool grounded, float padding)
    {
        padding = MathF.Min(padding, VisibilityMap.WidestPadding);
        points.Set(player, new Body(state.Origin, state.Eye, state.Mins, state.Maxs, state.Forward, Vector3.Zero), padding, false);
        eyes[player] = state.Eye;
        cells[player] = peeks[player] = -1;
        var lead = shared.Lead(player);

        if (lead != Vector3.Zero)
            Lines++;

        if (vis == null || !VisibilityMap.TrustHull(state.Mins, state.Maxs, state.Eye.Z - state.Origin.Z, padding, grounded))
            return;

        cells[player] = vis.Cell(state.Origin);
        peeks[player] = cells[player] >= 0 && lead != Vector3.Zero ? vis.Cell(state.Origin + lead) : cells[player];
    }

    /// <summary>Whether the plugin would call the target hidden.</summary>
    public bool Hidden(int viewer, int target)
    {
        if (vis != null && vis.Blocked(cells[viewer], peeks[viewer], cells[target]))
        {
            Table++;
            return true;
        }

        var lead = shared.Lead(viewer);
        int starts = lead.Length() < 1 ? 1 : 2;

        for (int start = 0; start < starts; start++)
            for (int point = 0; point < BodyPoints.Plugin; point++)
            {
                Lines++;

                if (tree.Blocker(start == 0 ? eyes[viewer] : eyes[viewer] + lead, points.At(target, point)) < 0)
                    return false;
            }

        return true;
    }

    /// <summary>The plugin's lines that the tree leaves clear, and what the slow exact method says of each.</summary>
    public string Explain(int viewer, int target, BruteForce brute)
    {
        var said = new List<string>();

        for (int line = 0; line < 2 * BodyPoints.Plugin; line++)
        {
            Vector3 from = eyes[viewer] + (line < BodyPoints.Plugin ? Vector3.Zero : shared.Lead(viewer)), to = points.At(target, line % BodyPoints.Plugin);

            if (tree.Blocker(from, to) < 0)
                said.Add($"line {line} from {from} to {to}: {brute.Judge(from, to)}");
        }

        return string.Join("; ", said);
    }

    /// <summary>Frees the points.</summary>
    public void Dispose() => points.Dispose();
}
