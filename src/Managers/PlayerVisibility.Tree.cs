using AntiWallHack.Sight;

namespace AntiWallHack;

// The way of 1.0.6 beside the older one: while there is a sight tree, it answers instead of LineOfSight.
internal sealed partial class PlayerVisibility
{
    private TreeSight? treeSight;

    /// <summary>Whether the sight tree answers; false while the older check does.</summary>
    public bool UsesTree => treeSight != null;

    /// <summary>Why the tree in use must be given up; null while it may be used.</summary>
    public string? TreeFault => treeSight?.Fault;

    /// <summary>
    /// Changes to a map's tree, or back to the older check with null. Between two passes only, and before the tree used
    /// until now is freed. The caller resets the filter.
    /// </summary>
    public void UseTree(SightTree? tree)
    {
        treeSight?.Dispose();
        treeSight = tree == null ? null : new TreeSight(core, settings, tree);
    }

    /// <summary>All viewers of a pass have been evaluated.</summary>
    public void EndEvaluate() => treeSight?.EndEvaluate();
}
