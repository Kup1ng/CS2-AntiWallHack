namespace AntiWallHack.ThirtyTwo;

/// <summary>
/// The grace rule of the plugin's PairVisibility: a pair found in sight stays shown for the grace time, and so does the
/// opposite pair. <paramref name="everyTick"/> is the new design: a pair is asked about on every tick, so the grace
/// time runs from the last tick it was in sight and not from the last tick somebody looked.
/// </summary>
public sealed class Clock(int players, int grace, bool everyTick)
{
    private readonly int[] until = [.. Enumerable.Repeat(-1, players * players)];

    /// <summary>Whether the pair has to be looked at on this tick.</summary>
    public bool Due(int viewer, int target, int tick) => everyTick || tick > until[viewer * players + target];

    /// <summary>Takes in an answer.</summary>
    public void Seen(int viewer, int target, int tick)
    {
        until[viewer * players + target] = Math.Max(until[viewer * players + target], tick + grace);
        until[target * players + viewer] = Math.Max(until[target * players + viewer], tick + grace);
    }

    /// <summary>Whether a pair whose lines were all stopped may be withheld on this tick.</summary>
    public bool Over(int viewer, int target, int tick) => tick > until[viewer * players + target];
}
