using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.SchemaDefinitions;
using SwiftlyS2.Shared.Trace;

namespace AntiWallHack;

/// <summary>Outcome of one awh_peek line-of-sight test.</summary>
internal enum PeekSight : byte
{
    /// <summary>Not traced (the probe's trace budget for this tick ran out).</summary>
    Skipped,
    /// <summary>Every point is blocked by the occluder rule.</summary>
    Hidden,
    /// <summary>At least one point is clear.</summary>
    Visible
}

/// <summary>
/// awh_peek's own traces (test only): the "truth" (the viewer's actual eye to the target's unpadded body, no lead, no
/// smoke) and a re-run of the filter's padded samples to tell a smoke verdict from a wall verdict. It has its own
/// TraceParams, ignore lists and trace budget, so it never touches LineOfSight's lists, counters or caches.
/// </summary>
internal sealed class PeekTrace
{
    /// <summary>
    /// Truth points per target: eye, head top, then 4 heights x (4 corners + 4 edge midpoints), then the weapon tip
    /// last, so the tip is the first point in sight only when no body point is.
    /// </summary>
    public const int TruthPoints = 35;

    /// <summary>Index of the weapon-tip truth point (the last one).</summary>
    public const int WeaponTipPoint = TruthPoints - 1;

    /// <summary>Names of the truth points, for the event lines.</summary>
    public static readonly string[] PointNames = BuildNames();

    private readonly ISwiftlyCore core;
    private readonly Vector[] truth = new Vector[64 * TruthPoints];
    private readonly int[] truthTick = new int[64];
    private readonly Vector[] padded = new Vector[12];

    // Same mask and filter as LineOfSight's trace; the filter is LineOfSight's occluder test without its perf counter.
    private TraceParams? trace = new TraceParams
    {
        InteractWith = MaskTrace.Solid,
        InteractExclude = MaskTrace.Player | MaskTrace.Hitbox | MaskTrace.Trigger | MaskTrace.PlayerClip | MaskTrace.NpcClip | MaskTrace.Window | MaskTrace.CarriedObject | MaskTrace.CarriedWeapon,
        ShouldHitEntity = LineOfSight.PeekOccludes
    };

    private readonly List<CEntityInstance> ignored;
    private readonly List<CEntityInstance> ignoredOwners;

    /// <summary>Traces used in the current tick.</summary>
    public int Used { get; private set; }

    /// <summary>Per-tick trace budget.</summary>
    public int Budget { get; set; } = 1024;

    /// <summary>Lines whose result was neither clear nor occluded (start in solid, fraction 0 or not finite), since reset.</summary>
    public long Indeterminate { get; set; }

    /// <summary>Traces since reset.</summary>
    public long Total { get; set; }

    public PeekTrace(ISwiftlyCore core)
    {
        this.core = core;
        ignored = trace!.Value.EntitiesToIgnore;
        ignoredOwners = trace.Value.OwnersToIgnore;
        Array.Fill(truthTick, int.MinValue);
    }

    /// <summary>Starts a tick: the budget is refilled and every cached point set is stale.</summary>
    public void BeginTick()
    {
        Used = 0;
        Array.Fill(truthTick, int.MinValue);
    }

    /// <summary>Drops the entity references held by the ignore lists.</summary>
    public void Clear()
    {
        ignored.Clear();
        ignoredOwners.Clear();
    }

    /// <summary>
    /// Whether any truth point of target is in sight of viewer's actual eye. point is the index of the first clear
    /// point (-1 when none). Skipped when the budget cannot cover every point (no partial answer is used).
    /// </summary>
    public PeekSight Truth(PlayerSnapshot viewer, PlayerSnapshot target, int tick, out int point)
    {
        point = -1;

        if (Used + TruthPoints > Budget)
            return PeekSight.Skipped;

        var points = TruthFor(target, tick);
        Ignore(viewer, target);
        int start = target.Slot * TruthPoints;

        for (int i = 0; i < TruthPoints; i++)
        {
            if (Trace(viewer.Eye, points[start + i]) == LineResult.Clear)
            {
                point = i;
                return PeekSight.Visible;
            }
        }

        return PeekSight.Hidden;
    }

    /// <summary>
    /// Re-runs the filter's own sample lines (padded box, eye and eye + lead, LineOfSight's rule) for a pair the filter
    /// hid without VIS: Visible means a line is clear or indeterminate (LineOfSight.Check would have answered Visible or
    /// Unknown there, never Hidden), so the verdict came from smoke; Hidden means every line is blocked by walls (smoke
    /// not ruled out). Skipped when the budget cannot cover every line.
    /// </summary>
    public PeekSight FilterLines(PlayerSnapshot viewer, PlayerSnapshot target, float padding)
    {
        var lead = viewer.EyeLead;
        int count = lead.Length() < 1 ? 12 : 24;

        if (Used + count > Budget)
            return PeekSight.Skipped;

        target.Angles.ToDirectionVectors(out var forward, out _, out _);
        Vector lo = target.Mins - new Vector(padding, padding, 0);
        Vector hi = target.Maxs + new Vector(padding, padding, Math.Min(padding, 8f)); // as the filter: at most 8 above the head
        padded[0] = target.Eye;
        padded[1] = target.Origin + (lo + hi) * 0.5f;

        for (int i = 0; i < 8; i++)
            padded[i + 2] = target.Origin + new Vector((i & 1) == 0 ? lo.X : hi.X, (i & 2) == 0 ? lo.Y : hi.Y, (i & 4) == 0 ? lo.Z + 4 : hi.Z);

        padded[10] = target.Eye + forward * 64;
        padded[11] = target.Origin + new Vector(0, 0, 32) + forward * 40;
        Ignore(viewer, target);

        for (int i = 0; i < count; i++)
        {
            var from = viewer.Eye + (i >= 12 ? lead : new Vector());

            if (Trace(from, padded[i % 12]) != LineResult.Blocked)
                return PeekSight.Visible;
        }

        return PeekSight.Hidden;
    }

    private void Ignore(PlayerSnapshot viewer, PlayerSnapshot target)
    {
        ignored.Clear();
        ignored.AddRange(viewer.Entities);
        ignored.AddRange(target.Entities);
        ignoredOwners.Clear();
        ignoredOwners.Add(viewer.Pawn);
        ignoredOwners.Add(target.Pawn);
    }

    // How one line came out under LineOfSight's rule.
    private enum LineResult : byte
    {
        Blocked,
        Clear,
        // Not occluded but not clear either (start in solid, fraction 0, or not finite): LineOfSight.Check answers
        // Unknown for such a line.
        Indeterminate
    }

    // LineOfSight's rule: an unoccluded line is clear when it did not start in solid and reached at least 99%, and
    // indeterminate otherwise; an occluded line still counts as clear when it hit an entity that is not an occluder or
    // is on the ignore list (Check answers Unknown there, which the probe reads the same as clear).
    private LineResult Trace(Vector from, Vector to)
    {
        if (!Finite(from) || !Finite(to))
        {
            Indeterminate++;
            return LineResult.Indeterminate;
        }

        Used++;
        Total++;
        var hit = core.Trace.TraceShapeLine(from, to, trace);

        if (!VisibilityRules.IsOccluded(hit.Fraction, hit.StartInSolid))
        {
            bool clear = !hit.StartInSolid && float.IsFinite(hit.Fraction) && hit.Fraction >= 0.99f && hit.Fraction <= 1;

            if (!clear)
            {
                Indeterminate++;
                return LineResult.Indeterminate;
            }

            return LineResult.Clear;
        }

        if (hit.Entity is { } entity && (!LineOfSight.PeekOccludes(entity) || Holds(entity.Address)))
            return LineResult.Clear;

        return LineResult.Blocked;
    }

    private bool Holds(nint address)
    {
        for (int i = 0; i < ignored.Count; i++)
        {
            if (ignored[i].Address == address)
                return true;
        }

        return false;
    }

    // The target's unpadded collision hull, inset 1 unit on X and Y so a player touching a wall does not put the end
    // of every corner line inside the wall. Heights: 2 units above the hull's floor, 35% and 70% of the eye height,
    // and the eye height. The weapon tip (eye + forward * 40) comes last. Built once per target per tick.
    private Vector[] TruthFor(PlayerSnapshot target, int tick)
    {
        int start = target.Slot * TruthPoints;

        if (truthTick[target.Slot] == tick)
            return truth;

        truthTick[target.Slot] = tick;
        target.Angles.ToDirectionVectors(out var forward, out _, out _);
        var o = target.Origin;
        float eyeHeight = target.Eye.Z - o.Z;
        float x0 = target.Mins.X + 1, x1 = target.Maxs.X - 1, y0 = target.Mins.Y + 1, y1 = target.Maxs.Y - 1;
        float xm = (x0 + x1) * 0.5f, ym = (y0 + y1) * 0.5f;
        int n = start;
        truth[n++] = target.Eye;
        truth[n++] = o + new Vector(xm, ym, Math.Max(eyeHeight + 4, target.Maxs.Z - 1));

        Span<float> heights = [eyeHeight, eyeHeight * 0.7f, eyeHeight * 0.35f, target.Mins.Z + 2];

        foreach (float z in heights)
        {
            truth[n++] = o + new Vector(x0, y0, z);
            truth[n++] = o + new Vector(x1, y0, z);
            truth[n++] = o + new Vector(x0, y1, z);
            truth[n++] = o + new Vector(x1, y1, z);
            truth[n++] = o + new Vector(xm, y0, z);
            truth[n++] = o + new Vector(xm, y1, z);
            truth[n++] = o + new Vector(x0, ym, z);
            truth[n++] = o + new Vector(x1, ym, z);
        }

        truth[n] = target.Eye + forward * 40;
        return truth;
    }

    private static string[] BuildNames()
    {
        var names = new List<string> { "eye", "head_top" };
        string[] levels = ["eye_h", "chest", "knee", "feet"];
        string[] spots = ["corner_x-y-", "corner_x+y-", "corner_x-y+", "corner_x+y+", "mid_y-", "mid_y+", "mid_x-", "mid_x+"];

        foreach (var level in levels)
        {
            foreach (var spot in spots)
                names.Add(level + ":" + spot);
        }

        names.Add("weapon_tip");
        return [.. names];
    }

    private static bool Finite(Vector v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
