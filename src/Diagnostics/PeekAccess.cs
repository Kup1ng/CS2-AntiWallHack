using SwiftlyS2.Shared.SchemaDefinitions;

namespace AntiWallHack;

// awh_peek's read-only view of the filter's state (test only). Every member reads state the filter already decided on
// in the current pass; none writes a pair, a deadline, a snapshot field the filter reads later, or a trace budget.

internal sealed partial class PlayerVisibility
{
    /// <summary>awh_peek: the snapshot of a slot in the current frame, or null.</summary>
    internal PlayerSnapshot? PeekSnapshot(int slot) => slot is >= 0 and < 64 ? players[slot] : null;

    /// <summary>
    /// awh_peek: whether TryGetHidden would filter this viewer now (its first test, Eligible and evaluated). Eligible's
    /// only side effects are the pass-scoped Live memo and the LiveEvals perf counter.
    /// </summary>
    internal bool PeekViewer(int slot) => slot is >= 0 and < 64 && Eligible(players[slot]) && evaluated[slot];

    /// <summary>awh_peek: whether viewer -> target is a filtered direction (TryGetHidden's FilterTarget test).</summary>
    internal bool PeekFilters(int viewer, int target) =>
        players[viewer] is { } v && players[target] is { } t && VisibilityRules.FilterTarget(viewer, target, v.Team, t.Team, filterSameTeam);

    /// <summary>awh_peek: the pair's Hidden test as TryGetHidden runs it (verdict Hidden and past the grace deadline).</summary>
    internal bool PeekPairHidden(int viewer, int target, int tick) => pairs.Hidden(viewer, target, tick);

    /// <summary>
    /// awh_peek: whether the target's bundle is accepted in this pass. Bundle is a pass memo of pure reads, so this is
    /// the value TryGetHidden used (or would use) in the same pass.
    /// </summary>
    internal bool PeekBundle(int target) => players[target] is { } t && Bundle(t);

    /// <summary>awh_peek: the pair's verdict this tick (Unchecked, Hidden, Visible, Unknown or Held).</summary>
    internal DirectVisibility PeekValue(int viewer, int target) => pairs.Value(viewer, target);

    /// <summary>awh_peek: with a sight tree, whether walls alone hide the target; null with the older check.</summary>
    internal bool? PeekWalled(int viewer, int target) => treeSight?.Walled(viewer, target);

    /// <summary>awh_peek: the filter's settings (BoundsPadding, TablePadding, CornerPredictionSeconds).</summary>
    internal Config PeekSettings => settings;

    /// <summary>awh_peek: the smoke filter, to tell whether smoke volumes were captured this tick.</summary>
    internal SmokeManager PeekSmoke => sight.PeekSmoke;
}

internal sealed partial class PairVisibility
{
    /// <summary>awh_peek: the stored verdict of a pair (read only).</summary>
    internal DirectVisibility Value(int viewer, int target) => values[viewer, target];
}

internal sealed partial class LineOfSight
{
    /// <summary>awh_peek: the trace filter's occluder test (the same test ShouldHit applies, without its perf counter).</summary>
    internal static bool PeekOccludes(CEntityInstance entity) => IsOccluder(entity);

    /// <summary>awh_peek: this filter's smoke manager.</summary>
    internal SmokeManager PeekSmoke => smoke;
}

internal sealed partial class SmokeManager
{
    /// <summary>awh_peek: smoke volumes captured this tick, or -1 when no smoke check has captured them yet this tick.</summary>
    internal int PeekVolumes => Copied.Usable > 0 ? Copied.Usable : captured ? count : -1;

    /// <summary>awh_peek: whether smoke filtering is on.</summary>
    internal bool PeekAvailable => available;
}
