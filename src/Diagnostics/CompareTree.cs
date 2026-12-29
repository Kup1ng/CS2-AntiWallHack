using System.Globalization;
using Microsoft.Extensions.Logging;

namespace AntiWallHack;

/// <summary>
/// awh_compare while a sight tree answers. The two ways are not meant to be equal then, so instead of demanding equal
/// traces, smoke state and pair values it counts every pair on every tick by what each side does with it, and why. What
/// must stay at nothing is <c>old_saw_walls</c>: the older way sees the target now and the tree says walls hide it. (Up to a
/// BoundsPadding of 38. Above it the older way stops there, and its corners are not the tree's.)
/// </summary>
internal sealed class CompareTree(ILogger logger, SmokeManager? oldSmoke)
{
    private const int MaxDetails = 20;

    private long pairs, bothHide, bothShow;
    private long oldSawWalls, oldSawSmoke, oldSmokeUsedUp, oldGrace, oldUnknown;
    private long newSees, newGrace, newUndecided;
    private int details;

    /// <summary>Counts one tick, after both sides have decided.</summary>
    public void Count(int tick, PlayerVisibility real, PairVisibility old)
    {
        for (int v = 0; v < 64; v++)
        {
            if (!real.PeekViewer(v))
                continue;

            for (int t = 0; t < 64; t++)
            {
                if (!real.PeekFilters(v, t))
                    continue;

                pairs++;
                bool now = real.PeekPairHidden(v, t, tick), then = old.Hidden(v, t, tick);

                if (now == then)
                {
                    bothHide += now ? 1 : 0;
                    bothShow += now ? 0 : 1;
                }
                else if (now)
                {
                    Hides(tick, real, v, t, old.Value(v, t));
                }
                else
                {
                    var value = real.PeekValue(v, t);
                    newSees += value == DirectVisibility.Visible ? 1 : 0;
                    newGrace += value == DirectVisibility.Hidden ? 1 : 0;
                    newUndecided += value is not (DirectVisibility.Visible or DirectVisibility.Hidden) ? 1 : 0;
                }
            }
        }
    }

    // The tree hides a target the older way still sends.
    private void Hides(int tick, PlayerVisibility real, int v, int t, DirectVisibility old)
    {
        if (old != DirectVisibility.Visible)
        {
            oldUnknown += old == DirectVisibility.Unknown ? 1 : 0;
            oldGrace += old == DirectVisibility.Unknown ? 0 : 1;
            return;
        }

        bool walls = real.PeekWalled(v, t) == true;
        oldSawWalls += walls ? 1 : 0;

        // Past its allowance of walks the older way takes every smoke for clear air.
        if (!walls && oldSmoke?.WalksUsedUp == true)
        {
            oldSmokeUsedUp++;
            return;
        }

        oldSawSmoke += walls ? 0 : 1;

        if (details >= MaxDetails || real.PeekSnapshot(v) is not { } viewer || real.PeekSnapshot(t) is not { } target)
            return;

        details++;
        logger.LogInformation("{Message}", string.Create(CultureInfo.InvariantCulture,
            $"[awh-compare] tree tick={tick} viewer={v} target={t} hidden by {(walls ? "walls" : "smoke")}, the older way sees it: eye {viewer.Eye} lead {viewer.EyeLead} target {target.Origin} velocity {target.Velocity}; {(walls ? real.Tree?.Explain(viewer, target) : "")}"));
    }

    /// <summary>All counts since the start, in one line.</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"[awh-compare] tree pairs={pairs} both_hide={bothHide} both_show={bothShow} | only the tree hides: old_saw_walls={oldSawWalls} old_saw_smoke={oldSawSmoke} old_smoke_used_up={oldSmokeUsedUp} old_grace={oldGrace} old_unknown={oldUnknown} | only the older way hides: tree_sees={newSees} tree_grace={newGrace} tree_undecided={newUndecided}");
}
