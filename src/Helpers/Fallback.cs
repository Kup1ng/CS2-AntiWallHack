namespace AntiWallHack;

/// <summary>What is left of the filter after an error.</summary>
internal enum FallbackStep
{
    /// <summary>The sight tree is given up for this map and the older check goes on.</summary>
    OlderCheck,

    /// <summary>Nobody is filtered any more until another map is loaded.</summary>
    Stop,

    /// <summary>It had stopped already.</summary>
    Stopped,
}

/// <summary>
/// Decides what follows an error inside a pass. The way with the sight tree has the older one behind it, so an error there
/// costs the map its tree and not all of its protection; only when the older check fails as well is the filter stopped. A
/// new map starts anew.
/// </summary>
internal sealed class Fallback
{
    /// <summary>Whether the filter has stopped.</summary>
    public bool Stopped { get; private set; }

    /// <summary>An error got out of a pass.</summary>
    /// <param name="tree">Whether the sight tree was in use.</param>
    public FallbackStep Fail(bool tree)
    {
        if (Stopped)
            return FallbackStep.Stopped;

        Stopped = !tree;
        return tree ? FallbackStep.OlderCheck : FallbackStep.Stop;
    }

    /// <summary>Another map, or none: whatever failed is tried again.</summary>
    public void NewMap() => Stopped = false;
}
