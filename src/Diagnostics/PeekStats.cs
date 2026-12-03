using System.Globalization;
using System.Text;

namespace AntiWallHack;

/// <summary>
/// A reveal-margin histogram for awh_peek (test only): margins in ticks from -128 to +128, plus "never" (the truth did
/// not become visible within 128 ticks of the reveal). Negative = the reveal came that many ticks after the truth
/// became visible (late), 0 = on the same tick, positive = that many ticks before (early).
/// </summary>
internal sealed class MarginHistogram
{
    public const int Range = 128;
    private readonly long[] bins = new long[2 * Range + 1];

    public long Count { get; private set; }
    public long Never { get; private set; }

    public void Add(int margin)
    {
        bins[Math.Clamp(margin, -Range, Range) + Range]++;
        Count++;
    }

    public void AddNever() => Never++;

    public void Clear()
    {
        Array.Clear(bins);
        Count = 0;
        Never = 0;
    }

    private long Below(int margin, bool inclusive)
    {
        long sum = 0;

        for (int i = 0; i < bins.Length && (i - Range < margin || (inclusive && i - Range == margin)); i++)
            sum += bins[i];

        return sum;
    }

    private int Percentile(double p)
    {
        long want = Math.Max(1, (long)Math.Ceiling(p * Count));
        long seen = 0;

        for (int i = 0; i < bins.Length; i++)
        {
            seen += bins[i];

            if (seen >= want)
                return i - Range;
        }

        return Range;
    }

    private int Min()
    {
        for (int i = 0; i < bins.Length; i++)
        {
            if (bins[i] != 0)
                return i - Range;
        }

        return 0;
    }

    /// <summary>One line: n, late/zero/early/never and the percentiles in ms (64 tick).</summary>
    public string Describe()
    {
        if (Count == 0)
            return $"n=0 never={Never}";

        long late = Below(0, false);
        long zero = bins[Range];
        long early = Count - late - zero;
        return $"n={Count} late={late} zero={zero} early={early} never={Never} min={Ms(Min())} p10={Ms(Percentile(0.10))} p50={Ms(Percentile(0.50))} p90={Ms(Percentile(0.90))}";
    }

    /// <summary>The non-empty bins as "ticks:count" pairs.</summary>
    public string Bins()
    {
        var text = new StringBuilder();

        for (int i = 0; i < bins.Length; i++)
        {
            if (bins[i] == 0)
                continue;

            if (text.Length > 0)
                text.Append(' ');

            text.Append(i - Range).Append(':').Append(bins[i]);
        }

        return text.Length == 0 ? "-" : text.ToString();
    }

    /// <summary>Ticks to ms at 64 tick, signed, one decimal.</summary>
    public static string Ms(int ticks) => (ticks * 15.625).ToString("0.#", CultureInfo.InvariantCulture) + "ms";
}

/// <summary>Why the filter hid a pair, as awh_peek reconstructs it for a false_hidden event.</summary>
internal enum PeekReason : byte
{
    /// <summary>Not determined (the probe's trace budget ran out).</summary>
    Unknown,
    /// <summary>The VIS map short-cut (VisibilityMap.Blocked of the viewer's cell, lead cell and the target's cell).</summary>
    Vis,
    /// <summary>The smoke check: one of the filter's own sample lines is clear of walls, so only smoke can have hidden it.</summary>
    Smoke,
    /// <summary>Every one of the filter's own sample lines is blocked by the world (smoke not ruled out).</summary>
    Walls
}

/// <summary>How a false_hidden streak ended.</summary>
internal enum PeekStreakEnd : byte
{
    /// <summary>Still running at report time.</summary>
    Open,
    /// <summary>The pair was sent while the truth was still visible: a late reveal.</summary>
    Revealed,
    /// <summary>The truth went out of sight again while the pair stayed withheld (the whole exposure was withheld).</summary>
    Unseen,
    /// <summary>Tracking stopped (budget skip, the pair left the pass, a filter reset or invalidation).</summary>
    Cut
}

/// <summary>One false_hidden streak (slots only, never SteamIDs or names).</summary>
internal sealed class PeekEvent
{
    public string Map = "";
    public int Tick;
    public int Viewer;
    public int Target;
    public bool ViewerBot;
    public bool TargetBot;
    public PeekReason Reason;
    public float Distance;
    public float ViewerSpeed;
    public float TargetSpeed;
    public float Lead;
    public float Padding;
    // Smoke volumes captured this tick; -1 when no smoke check ran yet this tick, -2 when smoke filtering is off.
    public int SmokeVolumes;
    public int Point;
    public int ViewerX, ViewerY, ViewerZ, TargetX, TargetY, TargetZ;
    public int Length;
    public PeekStreakEnd End;
    public int Ping = -1;

    public override string ToString()
    {
        var c = CultureInfo.InvariantCulture;
        string point = Point >= 0 && Point < PeekTrace.PointNames.Length ? PeekTrace.PointNames[Point] : "?";
        string smoke = SmokeVolumes == -2 ? "off" : SmokeVolumes < 0 ? "?" : SmokeVolumes.ToString(c);
        return string.Format(c,
            "[awh-peek] false_hidden map={0} tick={1} viewer={2}{3} target={4}{5} reason={6} ticks={7} ({8}) end={9} dist={10:0} v_speed={11:0} t_speed={12:0} lead={13:0.#} pad={14:0.#} smoke_volumes={15} first_visible={16} ping={17} v_eye=({18},{19},{20}) t_origin=({21},{22},{23})",
            Map, Tick, Viewer, ViewerBot ? "(bot)" : "", Target, TargetBot ? "(bot)" : "", Reason.ToString().ToLowerInvariant(), Length,
            MarginHistogram.Ms(Length), End.ToString().ToLowerInvariant(), Distance, ViewerSpeed, TargetSpeed, Lead, Padding, smoke, point,
            Ping < 0 ? "-" : Ping.ToString(c), ViewerX, ViewerY, ViewerZ, TargetX, TargetY, TargetZ);
    }
}

/// <summary>Per human viewer slot: reveal margins and the ping sampled at each reveal.</summary>
internal sealed class PeekViewerStats
{
    public readonly MarginHistogram Margins = new();
    public long PingSum;
    public long PingCount;
    public int PingMin = int.MaxValue;
    public int PingMax;
    public long FalseHiddenTicks;

    public void AddPing(int ping)
    {
        if (ping < 0)
            return;

        PingSum += ping;
        PingCount++;
        PingMin = Math.Min(PingMin, ping);
        PingMax = Math.Max(PingMax, ping);
    }

    public string Describe(int slot) => PingCount == 0 && Margins.Count == 0 && Margins.Never == 0 && FalseHiddenTicks == 0
        ? ""
        : $"[awh-peek] viewer slot={slot} ping_ms avg={(PingCount == 0 ? "-" : (PingSum / PingCount).ToString(CultureInfo.InvariantCulture))} min={(PingCount == 0 ? "-" : PingMin.ToString(CultureInfo.InvariantCulture))} max={(PingCount == 0 ? "-" : PingMax.ToString(CultureInfo.InvariantCulture))} false_hidden_ticks={FalseHiddenTicks} margin: {Margins.Describe()}";
}

/// <summary>Streak lengths of false_hidden (= how late a late reveal came, or how long an unseen exposure lasted).</summary>
internal sealed class StreakHistogram
{
    private static readonly int[] Upper = [1, 2, 3, 4, 8, 16, 32, 64, 128, int.MaxValue];
    private static readonly string[] Labels = ["1", "2", "3", "4", "5-8", "9-16", "17-32", "33-64", "65-128", ">128"];
    private readonly long[] bins = new long[Upper.Length];

    public void Add(int length)
    {
        for (int i = 0; i < Upper.Length; i++)
        {
            if (length <= Upper[i])
            {
                bins[i]++;
                return;
            }
        }
    }

    public void Clear() => Array.Clear(bins);

    public string Describe()
    {
        var text = new StringBuilder();

        for (int i = 0; i < bins.Length; i++)
        {
            if (bins[i] == 0)
                continue;

            if (text.Length > 0)
                text.Append(' ');

            text.Append(Labels[i]).Append(':').Append(bins[i]);
        }

        return text.Length == 0 ? "-" : text.ToString();
    }
}

/// <summary>What the filter's pair state said on the tick a withheld pair was sent again.</summary>
internal enum PeekCause : byte
{
    /// <summary>The check answered Visible (padding, lead or real sight).</summary>
    Visible,
    /// <summary>The check answered Unknown (filter budget, a start in solid, an ignored hit).</summary>
    Unknown,
    /// <summary>Within a grace deadline set earlier (Held), for example by the reverse bot direction.</summary>
    Held,
    /// <summary>Verdict Hidden but before its deadline.</summary>
    Grace,
    /// <summary>Verdict Hidden past its deadline but the target's bundle was rejected.</summary>
    Bundle,
    /// <summary>No verdict this tick (the direction was not checked).</summary>
    Unchecked
}
