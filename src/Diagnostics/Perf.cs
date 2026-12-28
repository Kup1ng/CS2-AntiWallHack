using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;

namespace AntiWallHack;

// Timed sections. Nested sections are also inside their parent's time.
internal enum PerfSection
{
    Engine,      // CS2's own CheckTransmit (the hooked original, before OnTransmit)
    Transmit,    // the whole managed OnTransmit post-hook
    Gate,        // convar and game rules checks before BeginFrame
    BeginFrame,  // whole BeginFrame call
    Snapshot,    // per-player snapshot loop (inside BeginFrame)
    Scene,       // CollectChildren scene-tree walks (inside Snapshot)
    Weapons,     // MyWeapons reads (inside Snapshot)
    Equipment,   // CollectOwnedEquipment entity walk (inside BeginFrame)
    Evaluate,    // the EvaluateViewer loop
    Check,       // LineOfSight.Check (inside Evaluate)
    Trace,       // TraceShapeLine calls (inside Check)
    Smoke,       // IsSmokeHidden (inside Check)
    Prepare,     // PrepareViewer called from Check (inside Check; its trace is also in Trace)
    Ignore,      // EntitiesToIgnore/OwnersToIgnore setup in Check (inside Check)
    HitEntity,   // the occluded hit's entity test (IsOccluder + EntitiesToIgnore.Any, inside Check)
    Occluder,    // IsOccluder on the hit entity (inside HitEntity)
    IgnoreScan,  // EntitiesToIgnore.Any on the hit entity (inside HitEntity)
    IgnoreLoop,  // the same test as a plain for loop over the list (measurement only, inside HitEntity)
    AddressRead, // one Address read of the hit entity (measurement only, inside HitEntity)
    SmokeCapture,// SmokeManager.Capture: reading and decoding every smoke volume (inside Smoke, once per tick)
    SmokeWalk,   // SmokeOcclusion.Contribution voxel walks (inside SmokeLine)
    SmokeLine,   // SmokeManager.IsBlocked after the tick's Capture: the per-line loop over volumes (inside Smoke)
    Hidden,      // TryGetHidden calls (OnTransmit's recipients; in tick-driven mode, MeasureHiddenForBots' bot slots)
    Withhold,    // the TransmitMask.Withhold loops
    GameTick,    // OnTick handler
    WorldUpdate, // OnWorldUpdate handler
    TreeSet,     // sight tree: taking in the tick's players, things and smokes (inside BeginFrame)
    TreeAudit,   // sight tree: the live audit's line (inside Evaluate)
    Count
}

internal enum PerfCounter
{
    Recipients,   // CheckTransmit infos handed to OnTransmit
    FrameTicks,   // BeginFrame calls that built a new frame
    Players,      // snapshots built
    Walked,       // econ entities walked by CollectOwnedEquipment (all CBaseEntity before perf7)
    Viewers,      // eligible viewers evaluated
    Queried,      // directions that needed a query (both directions)
    Held,         // directions NeedsQuery answered without a query (grace window or already answered this tick)
    VisBlocked,   // checks answered Hidden by the VIS table
    CheckHidden,  // checks answered Hidden (any reason)
    FilterCalls,  // ShouldHitEntity callbacks from TraceShapeLine
    HiddenPairs,  // viewer/target pairs TryGetHidden returned as hidden (tick-driven mode counts its bot viewers' pairs too)
    Withheld,     // entity bits cleared by TransmitMask.Withhold
    Allocated,    // managed bytes allocated inside OnTransmit
    IgnoreLength, // EntitiesToIgnore.Count summed over Check calls that traced
    HitTests,     // occluded hits whose entity was tested
    WorldHits,    // occluded hits on the world entity (index 0)
    LiveEvals,    // Live() evaluations of stored snapshots (at most one per snapshot per pass)
    SmokeLines,   // SmokeManager.IsBlocked calls (sight lines tested against smoke)
    SmokeWalks,   // Contribution calls (a line that crosses a smoke's 640-unit box)
    SmokeVolumes, // smoke volumes read by Capture
    Reverse,      // reverse directions entered (a live bot target checked as the viewer of the recipient, 1.0.5)
    TreeWalks,    // sight tree: lines walked through the tree
    TreeUndecided,// sight tree: pairs left undecided (shown)
    TreeEngine,   // sight tree: lines asked of the engine (doors, props and the audit)
    Count
}

// Measurement-only instrumentation. Everything runs on the game thread. When
// collection is off each section costs one bool check and no timestamp.
internal static class Perf
{
    public static bool Enabled;

    // awh_perf fine on|off: the per-line smkline and per-walk smkwalk timers (on by default); off leaves only the
    // per-check smoke section, to see what the fine timers themselves cost.
    public static bool Fine = true;

    public static long StartFine() => Enabled && Fine ? Stopwatch.GetTimestamp() : 0;

    private static readonly string[] SectionNames = ["cs2", "transmit", "gate", "begin", "snapshot", "scene", "weapons", "equipment", "evaluate", "check", "trace", "smoke", "prepare", "ignore", "hitent", "occluder", "ignscan", "ignloop", "addr", "smkcap", "smkwalk", "smkline", "hidden", "withhold", "ontick", "world", "tree_set", "tree_audit"];
    private static readonly string[] CounterNames = ["recipients", "frame_ticks", "players", "walked", "viewers", "queried", "held", "vis_blocked", "check_hidden", "filter_calls", "hidden_pairs", "withheld", "alloc_b", "ign_len", "hit_tests", "world_hits", "live_evals", "smk_lines", "smk_walks", "smk_vols", "reverse", "tree_walks", "tree_undecided", "tree_engine"];
    private static readonly PerfSection[] CalledSections = [PerfSection.Transmit, PerfSection.Check, PerfSection.Trace];
    private const long ReportSeconds = 5;

    private static readonly long[] tickTime = new long[(int)PerfSection.Count];
    private static readonly long[] tickLongest = new long[(int)PerfSection.Count];
    private static readonly long[] tickCalls = new long[(int)PerfSection.Count];
    private static readonly long[] sumTime = new long[(int)PerfSection.Count];
    private static readonly long[] maxTime = new long[(int)PerfSection.Count];
    private static readonly long[] sumCalls = new long[(int)PerfSection.Count];
    private static readonly long[] maxCalls = new long[(int)PerfSection.Count];
    private static readonly long[] tickCounts = new long[(int)PerfCounter.Count];
    private static readonly long[] sumCounts = new long[(int)PerfCounter.Count];
    private static readonly long[] maxCounts = new long[(int)PerfCounter.Count];

    private static long ticks;
    private static long windowStart;
    private static long nextReport;
    private static long transmitStart;
    private static long transmitAllocated;
    private static readonly int[] gcBase = new int[3];
    private static TimeSpan pauseBase;

    public static long Start() => Enabled ? Stopwatch.GetTimestamp() : 0;

    public static void Stop(PerfSection section, long start)
    {
        if (start == 0)
            return;

        Add(section, Stopwatch.GetTimestamp() - start);
        tickCalls[(int)section]++;
    }

    public static void Stop(PerfSection section, long start, PerfCounter counter, long amount)
    {
        if (start == 0)
            return;

        Add(section, Stopwatch.GetTimestamp() - start);
        tickCalls[(int)section]++;
        tickCounts[(int)counter] += amount;
    }

    private static void Add(PerfSection section, long time)
    {
        tickTime[(int)section] += time;
        tickLongest[(int)section] = Math.Max(tickLongest[(int)section], time);
    }

    public static void Count(PerfCounter counter, long amount = 1)
    {
        if (Enabled)
            tickCounts[(int)counter] += amount;
    }

    // queried, held and hidden cover both directions (the viewer's own and the reverse bot ones); reverse counts the
    // reverse directions entered, whether they queried or were held.
    public static void CountViewer(int queried, int held, int hidden, int reverse)
    {
        if (!Enabled)
            return;

        tickCounts[(int)PerfCounter.Viewers]++;
        tickCounts[(int)PerfCounter.Queried] += queried;
        tickCounts[(int)PerfCounter.Held] += held;
        tickCounts[(int)PerfCounter.CheckHidden] += hidden;
        tickCounts[(int)PerfCounter.Reverse] += reverse;
    }

    public static void BeginTransmit()
    {
        if (!Enabled)
            return;

        SlowTicks.Begin();
        transmitAllocated = GC.GetAllocatedBytesForCurrentThread();
        transmitStart = Stopwatch.GetTimestamp();
    }

    public static void EndTransmit(int recipients)
    {
        if (transmitStart == 0)
            return;

        long now = Stopwatch.GetTimestamp();
        Add(PerfSection.Transmit, now - transmitStart);
        SlowTicks.Stop(now - transmitStart);
        tickCalls[(int)PerfSection.Transmit]++;
        tickCounts[(int)PerfCounter.Recipients] += recipients;
        tickCounts[(int)PerfCounter.Allocated] += GC.GetAllocatedBytesForCurrentThread() - transmitAllocated;
        transmitStart = 0;
    }

    public static void Begin()
    {
        Clear();
        Enabled = true;
    }

    public static void End()
    {
        Enabled = false;
        transmitStart = 0;
    }

    // Closes the current tick. Called once per OnTick, before that tick's own work.
    public static void EndTick(ILogger logger)
    {
        if (!Enabled)
            return;

        SlowTicks.End(logger, tickTime[(int)PerfSection.Transmit], tickTime, tickLongest, SectionNames, tickCounts[(int)PerfCounter.TreeWalks], tickCounts[(int)PerfCounter.TreeEngine]);
        Array.Clear(tickLongest);

        for (int i = 0; i < (int)PerfSection.Count; i++)
        {
            sumTime[i] += tickTime[i];
            maxTime[i] = Math.Max(maxTime[i], tickTime[i]);
            sumCalls[i] += tickCalls[i];
            maxCalls[i] = Math.Max(maxCalls[i], tickCalls[i]);
            tickTime[i] = 0;
            tickCalls[i] = 0;
        }

        for (int i = 0; i < (int)PerfCounter.Count; i++)
        {
            sumCounts[i] += tickCounts[i];
            maxCounts[i] = Math.Max(maxCounts[i], tickCounts[i]);
            tickCounts[i] = 0;
        }

        ticks++;

        if (Stopwatch.GetTimestamp() >= nextReport)
        {
            Report(logger);
            ClearWindow();
        }
    }

    public static void Report(ILogger logger) => logger.LogInformation("{Message}", Summary());

    private static string Summary()
    {
        // A window that never started reports zeros instead of the time since boot.
        double seconds = windowStart == 0 ? 0 : (Stopwatch.GetTimestamp() - windowStart) / (double)Stopwatch.Frequency;
        double perSecond = seconds > 0 ? 1.0 / seconds : 0;
        double perTick = ticks == 0 ? 0 : 1.0 / ticks;
        long transmits = sumCalls[(int)PerfSection.Transmit];
        var line = new StringBuilder(1024);
        var culture = CultureInfo.InvariantCulture;

        line.Append(culture, $"[AntiWallHack][perf] window={seconds:F1}s ticks={ticks} ({ticks * perSecond:F1}/s) tx_calls={transmits} ({transmits * perSecond:F1}/s) bot_viewers={(TestSwitches.BotViewers ? 1 : 0)} collecting={(Enabled ? 1 : 0)}");
        line.Append(" | us/tick avg/max:");

        for (int i = 0; i < (int)PerfSection.Count; i++)
            line.Append(culture, $" {SectionNames[i]}={Micros(sumTime[i] * perTick):F0}/{Micros(maxTime[i]):F0}");

        line.Append(" | per tick avg/max:");

        foreach (var section in CalledSections)
            line.Append(culture, $" {SectionNames[(int)section]}_calls={sumCalls[(int)section] * perTick:F1}/{maxCalls[(int)section]}");

        for (int i = 0; i < (int)PerfCounter.Count; i++)
            line.Append(culture, $" {CounterNames[i]}={sumCounts[i] * perTick:F1}/{maxCounts[i]}");

        line.Append(culture, $" | jit methods={System.Runtime.JitInfo.GetCompiledMethodCount(false)} jit_ms={System.Runtime.JitInfo.GetCompilationTime(false).TotalMilliseconds:F0}");
        line.Append(culture, $" | gc gen0/1/2={GC.CollectionCount(0) - gcBase[0]}/{GC.CollectionCount(1) - gcBase[1]}/{GC.CollectionCount(2) - gcBase[2]} pause_ms={(GC.GetTotalPauseDuration() - pauseBase).TotalMilliseconds:F1}");

        return line.ToString();
    }

    private static double Micros(double timestampTicks) => timestampTicks * 1_000_000.0 / Stopwatch.Frequency;

    private static void Clear()
    {
        Array.Clear(tickTime);
        Array.Clear(tickCalls);
        Array.Clear(tickLongest);
        Array.Clear(tickCounts);
        transmitStart = 0;
        ClearWindow();
    }

    private static void ClearWindow()
    {
        Array.Clear(sumTime);
        Array.Clear(maxTime);
        Array.Clear(sumCalls);
        Array.Clear(maxCalls);
        Array.Clear(sumCounts);
        Array.Clear(maxCounts);
        ticks = 0;

        for (int i = 0; i < gcBase.Length; i++)
            gcBase[i] = GC.CollectionCount(i);

        pauseBase = GC.GetTotalPauseDuration();
        windowStart = Stopwatch.GetTimestamp();
        nextReport = windowStart + ReportSeconds * Stopwatch.Frequency;
    }
}
