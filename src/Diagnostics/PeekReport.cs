using System.Globalization;

namespace AntiWallHack;

// awh_peek's counters, histograms, event log and report text (test only).
internal sealed partial class PeekProbe
{
    private static readonly string[] MotionNames = ["still", "viewer_moving", "target_moving", "both_moving"];

    private readonly PeekEvent?[] events = new PeekEvent?[EventCapacity];
    private int eventNext;
    private int logged;

    // [motion + 4 * (bot viewer ? 1 : 0)]
    private readonly MarginHistogram[] margins = [.. Enumerable.Range(0, 8).Select(_ => new MarginHistogram())];
    private readonly MarginHistogram allMargins = new();
    private readonly PeekViewerStats[] viewers = new PeekViewerStats[64];

    public DateTime Started { get; private set; }
    public long Ticks { get; private set; }
    public long Passes { get; private set; }
    public long PairTicks { get; private set; }
    public long WithheldTicks { get; private set; }
    public long BudgetSkips { get; private set; }
    public long FalseHiddenTicks { get; private set; }
    public long Streaks { get; private set; }
    public long[] StreaksBy { get; } = new long[4];
    // By the first truth point found in sight at the streak's start: eye, head top, weapon tip (only when no body point
    // was in sight), hull (any other point).
    public long[] StreaksByPoint { get; } = new long[4];
    public StreakHistogram LateStreaks { get; } = new();
    public StreakHistogram UnseenStreaks { get; } = new();
    public long CutStreaks { get; private set; }
    public long Reveals { get; private set; }
    public long[] RevealBy { get; } = new long[6];
    public long RevealUnmeasured { get; private set; }
    public long Rehidden { get; private set; }
    public long WatchDropped { get; private set; }

    private PeekViewerStats Viewer(int slot) => viewers[slot] ??= new PeekViewerStats();

    private void Margin(int viewer, int margin, byte motion, bool human, int ping)
    {
        margins[motion + (human ? 0 : 4)].Add(margin);
        allMargins.Add(margin);

        if (human)
        {
            var stats = Viewer(viewer);
            stats.Margins.Add(margin);
            stats.AddPing(ping);
        }
    }

    private void Never(int viewer, byte motion, bool human, int ping)
    {
        margins[motion + (human ? 0 : 4)].AddNever();
        allMargins.AddNever();

        if (human)
        {
            var stats = Viewer(viewer);
            stats.Margins.AddNever();
            stats.AddPing(ping);
        }
    }

    /// <summary>Clears every counter, histogram and event, and starts every pair over.</summary>
    public void ResetCounters()
    {
        ClearPairs();
        Array.Clear(events);
        eventNext = 0;
        logged = 0;
        allMargins.Clear();

        foreach (var histogram in margins)
            histogram.Clear();

        Array.Clear(viewers);
        Array.Clear(StreaksBy);
        Array.Clear(StreaksByPoint);
        Array.Clear(RevealBy);
        LateStreaks.Clear();
        UnseenStreaks.Clear();
        Ticks = Passes = PairTicks = WithheldTicks = BudgetSkips = FalseHiddenTicks = Streaks = CutStreaks = 0;
        Reveals = RevealUnmeasured = Rehidden = WatchDropped = 0;
        tracer.Total = tracer.Indeterminate = 0;
        Started = DateTime.UtcNow;
    }

    /// <summary>One line: the main counters.</summary>
    public string Status(Config settings)
    {
        int openStreaks = open.Count(e => e != null);
        int watching = watchFrom.Count(w => w >= 0);
        return $"[awh-peek] on={(Active ? 1 : 0)} map={map} seconds={(long)(DateTime.UtcNow - Started).TotalSeconds} ticks={Ticks} passes={Passes} pair_ticks={PairTicks} withheld_ticks={WithheldTicks} " +
            $"false_hidden_ticks={FalseHiddenTicks} streaks={Streaks} open={openStreaks} reveals={Reveals} watching={watching} truth_traces={tracer.Total} indeterminate={tracer.Indeterminate} budget={tracer.Budget} budget_skips={BudgetSkips} " +
            $"settings: pad={F(settings.BoundsPadding)} table_pad={F(settings.TablePadding)} lead_s={F(settings.CornerPredictionSeconds)} lead_max={F(settings.CornerMaxDistance)} prediction={(settings.CornerPrediction ? 1 : 0)} grace={settings.VisibleGraceTicks}";
    }

    /// <summary>The full report, one string per line.</summary>
    public List<string> Report(Config settings)
    {
        var lines = new List<string>
        {
            Status(settings),
            $"[awh-peek] false_hidden: ticks={FalseHiddenTicks} streaks={Streaks} by_reason vis={StreaksBy[(int)PeekReason.Vis]} smoke={StreaksBy[(int)PeekReason.Smoke]} walls={StreaksBy[(int)PeekReason.Walls]} unknown={StreaksBy[(int)PeekReason.Unknown]} by_first_visible eye={StreaksByPoint[0]} head_top={StreaksByPoint[1]} weapon_tip={StreaksByPoint[2]} hull={StreaksByPoint[3]}",
            $"[awh-peek] false_hidden streak ticks: late_reveal [{LateStreaks.Describe()}] unseen_exposure [{UnseenStreaks.Describe()}] cut={CutStreaks}",
            $"[awh-peek] reveals={Reveals} by visible={RevealBy[(int)PeekCause.Visible]} unknown={RevealBy[(int)PeekCause.Unknown]} held={RevealBy[(int)PeekCause.Held]} grace={RevealBy[(int)PeekCause.Grace]} bundle={RevealBy[(int)PeekCause.Bundle]} unchecked={RevealBy[(int)PeekCause.Unchecked]} unmeasured={RevealUnmeasured} rehidden_before_sight={Rehidden} watch_dropped={WatchDropped}",
            $"[awh-peek] margin all: {allMargins.Describe()}"
        };

        for (int kind = 0; kind < 2; kind++)
        {
            for (int motion = 0; motion < 4; motion++)
            {
                var histogram = margins[motion + 4 * kind];

                if (histogram.Count != 0 || histogram.Never != 0)
                    lines.Add($"[awh-peek] margin {(kind == 0 ? "human" : "bot")}_viewer {MotionNames[motion]}: {histogram.Describe()}");
            }
        }

        lines.Add($"[awh-peek] margin bins (ticks:count): {allMargins.Bins()}");

        for (int slot = 0; slot < 64; slot++)
        {
            if (viewers[slot]?.Describe(slot) is { Length: > 0 } line)
                lines.Add(line);
        }

        int shown = 0;

        for (int k = 1; k <= EventCapacity && shown < 16; k++)
        {
            if (events[((eventNext - k) % EventCapacity + EventCapacity) % EventCapacity] is { } e && eventNext - k >= 0)
            {
                lines.Add(e.ToString());
                shown++;
            }
        }

        return lines;
    }

    private static string F(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
