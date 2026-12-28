using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace AntiWallHack;

/// <summary>Receives the fork's recipient results (TryGetHidden) as the real pass produces them.</summary>
internal interface IHiddenSink
{
    /// <summary>One TryGetHidden result. The span is only valid during the call, so the sink copies it.</summary>
    void Capture(int slot, bool filtered, ReadOnlySpan<int> indices);
}

/// <summary>
/// awh_compare (fork test tool): after each pass of the fork's pipeline, runs upstream's pipeline (AntiWallHack.Reference,
/// ZusDev's newer 1.0.5 build of 2026-12-03 recovered from its DLL) on the same tick with the same viewers in the same order, as upstream's OnTransmit would, and compares
/// per recipient what each would withhold. Everything runs on the game thread after the real pass, reads only, and
/// never throws into the caller: the real pipeline's inputs and withholds do not change. One input is not shared: each
/// pipeline reads a human viewer's NetChannel.EngineLatency itself, and nothing guarantees the engine returns the same
/// value to both reads, so every pass compares the two reads (latency=reads/drift). Bots skip that read, so the human
/// compensation path is compared only when real humans are on the server.
/// </summary>
internal sealed partial class CompareHarness : IHiddenSink
{
    private const int MaxDetails = 20;
    private const int MaxErrorLogs = 5;
    private const long ReportSeconds = 5;

    private readonly ISwiftlyCore core;
    private readonly ILogger logger;
    private readonly Reference.PlayerVisibility reference;
    private readonly PlayerVisibility fork;

    // Both pipelines' SmokeManagers (readonly fields all the way down, so fixed for the harness's life); null if unreadable.
    private readonly SmokeManager? realSmoke;
    private readonly SmokeManager? refSmoke;

    // The real pass's TryGetHidden results, in call order (one per recipient, at most 64).
    private readonly int[] capturedSlot = new int[64];
    private readonly bool[] capturedFiltered = new bool[64];
    private readonly int[][] capturedIndices = Enumerable.Range(0, 64).Select(_ => new int[64]).ToArray();
    private readonly int[] capturedCount = new int[64];
    private readonly int[] captureOf = new int[64];
    private int captures;
    private bool overflow;
    private bool passOpen;
    private int realHiddenBase;
    private long refReverseBase;
    private long refReverseQueriesBase;
    private long refReverseVisibleBase;
    private long refSameTeamBase;

    // Stamped index sets for one recipient's comparison: real, reference, and real indices already counted.
    private readonly int[] realMark = new int[TransmitMask.EntityLimit];
    private readonly int[] refMark = new int[TransmitMask.EntityLimit];
    private readonly int[] doneMark = new int[TransmitMask.EntityLimit];
    private int stamp;

    private readonly bool[] bots = new bool[64];

    // The counts while a sight tree answers (then equality is not what is asked for), and the reference's pairs for them.
    private readonly CompareTree tree;
    private readonly PairVisibility? refPairs;
    private bool TreeAnswers => fork.Tree != null;

    private Counts window;
    private Counts total;
    private bool armed;
    private bool selftestPending;
    private int errorLogs;
    private int smokeRefusals;
    private int teammateRefusals;

    // The harder invalidation case: an invalidation after a pass of tick T, then another pass of tick T, which reuses the
    // frame (BeginFrame returns early on both sides). lastPassTick is the tick of the reference's last BeginFrame since
    // its last Reset (int.MinValue when none); invalidatedTick the tick of the last invalidation since that pass.
    private int lastPassTick = int.MinValue;
    private int invalidatedTick = int.MinValue;
    private bool reusePass;

    private int detailsLeft = MaxDetails;
    private VisibilityMap? lastMap;
    private long nextReport;

    /// <summary>Creates the upstream reference with its own state (snapshots, pairs, trace budget, smoke).</summary>
    public CompareHarness(ISwiftlyCore core, Config settings, PlayerVisibility real)
    {
        this.core = core;
        fork = real;
        logger = core.Logger;
        reference = new Reference.PlayerVisibility(core, settings);
        realSmoke = CompareProbe.Smoke(real);
        refSmoke = CompareProbe.Smoke(reference);
        tree = new CompareTree(logger, refSmoke);
        refPairs = CompareProbe.Pairs(reference);
        nextReport = Stopwatch.GetTimestamp() + ReportSeconds * Stopwatch.Frequency;
    }

    /// <summary>Whether passes are counted: set at the first joint reset at which both pipelines' smoke state and same-team flag agree.</summary>
    public bool Armed => armed;

    /// <summary>Injects one drop and one add into the next comparable recipient's fork set (harness copy only).</summary>
    public void RequestSelftest() => selftestPending = true;

    /// <summary>Called right after the real BeginFrame of a pass.</summary>
    public void BeginPass(PlayerVisibility real)
    {
        try
        {
            captures = 0;
            overflow = false;
            realHiddenBase = real.HiddenPairs;
            passOpen = true;
        }
        catch (Exception error)
        {
            Fail(error);
        }
    }

    /// <inheritdoc/>
    public void Capture(int slot, bool filtered, ReadOnlySpan<int> indices)
    {
        try
        {
            if (!passOpen)
                return;

            if (captures == capturedSlot.Length)
            {
                overflow = true;
                return;
            }

            int c = captures++;
            capturedSlot[c] = slot;
            capturedFiltered[c] = filtered;

            if (capturedIndices[c].Length < indices.Length)
                capturedIndices[c] = new int[Math.Max(indices.Length, capturedIndices[c].Length * 2)];

            indices.CopyTo(capturedIndices[c]);
            capturedCount[c] = indices.Length;
        }
        catch (Exception error)
        {
            Fail(error);
        }
    }

    /// <summary>The reference half of an OnTransmit pass, after the real pass finished its withholds.</summary>
    public unsafe void RunTransmit(nint infos, int count, int tick, VisibilityMap map, PlayerVisibility real)
    {
        if (!passOpen)
            return;

        passOpen = false;

        try
        {
            Prepare(map, tick);
            reference.BeginFrame(tick, map);
            int refHiddenBase = reference.HiddenPairs;
            TakeCounterBases();

            // Upstream's evaluation order: the rotated infos, then (awh_test_bot_viewers 1|2) the bots in slot order.
            for (int offset = 0; offset < count; offset++)
            {
                int index = (offset + (tick & int.MaxValue) % count) % count;
                if (TransmitInfo.TryRead(((nint*)infos)[index], out int recipient, out _, out _))
                    reference.EvaluateViewer(recipient, tick, map);
            }

            if (TestSwitches.BotViewers)
                EvaluateBots(tick, map);

            var pass = new Counts { Passes = 1 };
            int c = 0;

            // Upstream's recipient half: GetHidden per info in info order; the real pass captured one result per info.
            for (int i = 0; i < count; i++)
            {
                if (!TransmitInfo.TryRead(((nint*)infos)[i], out int slot, out _, out _))
                    continue;

                if (c >= captures || capturedSlot[c] != slot)
                    throw new InvalidOperationException($"capture out of step at info {i} (slot {slot}, {captures} captured)");

                CompareRecipient(tick, slot, c, reference.GetHidden(slot, tick), real, ref pass);
                c++;
            }

            Finish(tick, c, real, refHiddenBase, ref pass);
        }
        catch (Exception error)
        {
            Fail(error);
        }
    }

    /// <summary>The reference half of a DriveFromTick pass (awh_test_bot_viewers 2): bots are the recipients.</summary>
    public void RunTick(int tick, VisibilityMap map, PlayerVisibility real)
    {
        if (!passOpen)
            return;

        passOpen = false;

        try
        {
            Prepare(map, tick);
            reference.BeginFrame(tick, map);
            int refHiddenBase = reference.HiddenPairs;
            TakeCounterBases();
            EvaluateBots(tick, map);

            Array.Fill(captureOf, -1);

            for (int c = 0; c < captures; c++)
                captureOf[capturedSlot[c]] = c;

            var pass = new Counts { Passes = 1 };

            // MeasureHiddenForBots' order (bot slots ascending); a slot only one side treats as a bot viewer is compared too.
            for (int slot = 0; slot < 64; slot++)
            {
                if (bots[slot] || captureOf[slot] >= 0)
                    CompareRecipient(tick, slot, captureOf[slot], reference.GetHidden(slot, tick), real, ref pass);
            }

            Finish(tick, captures, real, refHiddenBase, ref pass);
        }
        catch (Exception error)
        {
            Fail(error);
        }
    }

    /// <summary>Every reset of the real filter resets the reference with it; the first one with agreeing smoke state and same-team flag arms counting.</summary>
    public void OnReset()
    {
        passOpen = false;
        ForgetFrame();

        try
        {
            reference.Reset();

            // Reset clears all pipeline state on both sides except SmokeManager's explosion list, disabledUntil and
            // previousTime. Only the fork's holds HE detonations from before 'on' (and entries it has not pruned yet,
            // since it prunes only when it captures), which also count toward its 64-entry cap. Copying that memory into
            // the reference makes the two SmokeManagers equal; SmokeDiff checks it before arming.
            if (!armed && SmokeAgrees() && TeammatesAgree())
            {
                string? diff = CompareProbe.SyncSmokeMemory(realSmoke, refSmoke) ? CompareProbe.SmokeDiff(realSmoke, refSmoke) : "smoke memory unreadable";

                if (diff == null)
                    armed = true;
                else if (smokeRefusals < MaxErrorLogs)
                {
                    smokeRefusals++;
                    logger.LogWarning("{Message}", "[awh-compare] smoke_state_diff: not arming, " + diff);
                }
            }
        }
        catch (Exception error)
        {
            Fail(error);
        }
    }

    /// <summary>
    /// A player_spawn, player_death or player_disconnect invalidation (release 1.0.5), handed to the reference with the
    /// values the real filter got, at the same moment. Not a joint reset: it does not arm counting.
    /// </summary>
    public void OnInvalidatePlayer(int slot, int tick)
    {
        try
        {
            invalidatedTick = tick;

            if (armed)
            {
                window.Invalidations++;
                total.Invalidations++;
            }

            reference.InvalidatePlayer(slot, tick);
        }
        catch (Exception error)
        {
            Fail(error);
        }
    }

    /// <summary>Hands a HE detonation to the reference's own SmokeManager (the same values the real one got).</summary>
    public void OnSmokeExplosion(System.Numerics.Vector3 center, float time)
    {
        try
        {
            reference.OnSmokeExplosion(center, time);
        }
        catch (Exception error)
        {
            Fail(error);
        }
    }

    /// <summary>Called once per game tick: writes the window line every 5 s.</summary>
    public void Tick()
    {
        if (Stopwatch.GetTimestamp() < nextReport)
            return;

        nextReport = Stopwatch.GetTimestamp() + ReportSeconds * Stopwatch.Frequency;
        logger.LogInformation("{Message}", "[awh-compare] " + window.Format(armed) + " " + SmokeLabel() + " " + TeammatesLabel() + " | since on: " + total.Format(armed));
        window = default;

        if (TreeAnswers)
            logger.LogInformation("{Message}", tree.ToString());
    }

    /// <summary>The running totals since 'on'.</summary>
    public string Status() => "[awh-compare] since on: " + total.Format(armed) + " " + SmokeLabel() + " " + TeammatesLabel() + (selftestPending ? " selftest=pending" : "") + (TreeAnswers ? "\n" + tree : "");

    // Before the reference's BeginFrame: the per-map detail budget, and whether this pass reuses a frame an invalidation
    // touched (an invalidation since the last pass, at this tick, after a pass of this tick).
    private void Prepare(VisibilityMap map, int tick)
    {
        if (!ReferenceEquals(map, lastMap))
        {
            lastMap = map;
            detailsLeft = MaxDetails;
        }

        reusePass = invalidatedTick == tick && lastPassTick == tick;
        invalidatedTick = int.MinValue;
        lastPassTick = tick;
    }

    // A reset of the reference: its next BeginFrame builds a new frame whatever the tick.
    private void ForgetFrame()
    {
        lastPassTick = int.MinValue;
        invalidatedTick = int.MinValue;
        reusePass = false;
    }

    private void TakeCounterBases()
    {
        refReverseBase = reference.ReverseDirections;
        refReverseQueriesBase = reference.ReverseQueries;
        refReverseVisibleBase = reference.ReverseVisible;
        refSameTeamBase = reference.SameTeamHidden;
    }

    // Upstream with the test switch evaluated bots after the infos, in slot order, from its own snapshots. Marking every
    // valid fake client is a superset of the reference's bot snapshots (GetAllValidPlayers is GetAllPlayers filtered by
    // IsValid); a slot without a reference snapshot returns at EvaluateViewer's Eligible test, so the result is the same.
    private void EvaluateBots(int tick, VisibilityMap map)
    {
        Array.Clear(bots);

        foreach (var player in core.PlayerManager.GetAllPlayers())
        {
            if (!player.IsValid || !player.IsFakeClient)
                continue;

            int slot = player.PlayerID;

            if (slot is >= 0 and < 64)
                bots[slot] = true;
        }

        for (int slot = 0; slot < 64; slot++)
        {
            if (bots[slot])
                reference.EvaluateViewer(slot, tick, map);
        }
    }

    private void Finish(int tick, int recipients, PlayerVisibility real, int refHiddenBase, ref Counts pass)
    {
        if (overflow)
            throw new InvalidOperationException("more than 64 captured recipients in one pass");

        pass.Recipients = recipients;
        pass.PairsNew = real.HiddenPairs - realHiddenBase;
        pass.PairsOld = reference.HiddenPairs - refHiddenBase;
        pass.Reverse = reference.ReverseDirections - refReverseBase;
        pass.ReverseQueries = reference.ReverseQueries - refReverseQueriesBase;
        pass.ReverseVisible = reference.ReverseVisible - refReverseVisibleBase;
        pass.InvalidatedReuse = reusePass ? 1 : 0;
        pass.SameTeam = reference.SameTeamHidden - refSameTeamBase;

        if (!armed)
        {
            window.Skipped++;
            total.Skipped++;
            return;
        }

        if (TreeAnswers)
        {
            tree.Count(tick, real, refPairs ?? throw new InvalidOperationException("the older way's pairs cannot be read"));
            window.Add(pass);
            total.Add(pass);
            return;
        }

        // Internal state, so a divergence the recipients never turn into a withhold still shows (for example pairs of
        // viewers that are not compared recipients, such as bots without an info in awh_test_bot_viewers 1).
        int cells = CompareProbe.PairDiff(real, reference, out int viewer, out int target);

        if (cells != 0)
        {
            pass.PairDiff = cells < 0 ? 1 : cells;

            if (detailsLeft > 0)
            {
                detailsLeft--;
                logger.LogInformation("{Message}", cells < 0
                    ? $"[awh-compare] pair tick={tick} unreadable"
                    : CompareProbe.PairLine(tick, cells, viewer, target, real, reference));
            }
        }

        if (real.Traces != reference.Traces || real.BudgetSkips != reference.BudgetSkips)
        {
            pass.TraceDiff = 1;

            if (detailsLeft > 0)
            {
                detailsLeft--;
                logger.LogInformation("{Message}", string.Create(CultureInfo.InvariantCulture,
                    $"[awh-compare] traces tick={tick} new={real.Traces}/skips={real.BudgetSkips} old={reference.Traces}/skips={reference.BudgetSkips}"));
            }
        }

        // The human latency path: each pipeline reads EngineLatency itself, so a pass where the reads differ is marked;
        // only_new/only_old/pair_diff on such a pass may come from the drift, not from the fork. Only humans reach it.
        int reads = CompareProbe.LatencyReads(real, reference, out int drift, out int driftSlot, out float forkLatency, out float refLatency);
        pass.LatencyReads = reads < 0 ? 0 : reads;
        pass.LatencyDrift = reads < 0 ? 1 : drift;

        if ((reads < 0 || drift > 0) && detailsLeft > 0)
        {
            detailsLeft--;
            logger.LogInformation("{Message}", reads < 0
                ? $"[awh-compare] latency tick={tick} unreadable"
                : string.Create(CultureInfo.InvariantCulture, $"[awh-compare] latency_drift tick={tick} viewers={drift} slot={driftSlot} new={forkLatency:R} old={refLatency:R}"));
        }

        // Smoke coverage: the fork's smoke check had at least one active smoke volume on this tick.
        if (CompareProbe.SmokeVolumes(realSmoke) > 0)
            pass.SmokePasses = 1;

        // Both SmokeManagers got the same HE events and, if the fork queries smoke exactly as upstream does, captured in the
        // same passes, so their whole state is equal after every pass.
        if (CompareProbe.SmokeDiff(realSmoke, refSmoke) is { } smokeDiff)
        {
            pass.SmokeDiff = 1;

            if (detailsLeft > 0)
            {
                detailsLeft--;
                logger.LogInformation("{Message}", string.Create(CultureInfo.InvariantCulture, $"[awh-compare] smoke_state tick={tick} {smokeDiff}"));
            }
        }

        window.Add(pass);
        total.Add(pass);
    }

    // One recipient: the fork's capture (or "not filtered" when the real pass made none) against upstream's GetHidden.
    private void CompareRecipient(int tick, int slot, int capture, List<CEntityInstance>? old, PlayerVisibility real, ref Counts pass)
    {
        bool newFiltered = capture >= 0 && capturedFiltered[capture];
        int[] indices = capture >= 0 ? capturedIndices[capture] : [];
        int count = capture >= 0 ? capturedCount[capture] : 0;
        bool detail = armed && !TreeAnswers;

        var result = CompareSets(tick, slot, newFiltered, indices, count, old, real, detail, -1, -1);
        pass.Both += result.Both;
        pass.OnlyNew += result.OnlyNew;
        pass.OnlyOld += result.OnlyOld;

        if (newFiltered != (old != null))
        {
            pass.StatusDiff++;

            if (detail && detailsLeft > 0)
            {
                detailsLeft--;
                logger.LogInformation("{Message}", string.Create(CultureInfo.InvariantCulture,
                    $"[awh-compare] status tick={tick} recipient={slot} team={CompareProbe.Team(real, reference, slot)} new={(newFiltered ? "filtered" : "null")} old={(old != null ? "filtered" : "null")}"));
            }
        }

        if (selftestPending && newFiltered && old != null)
            Selftest(tick, slot, indices, count, old, real, result);
    }

    // Marks the two sets and counts both / only_new / only_old. drop and add (selftest only) edit the fork's set.
    private Result CompareSets(int tick, int slot, bool newFiltered, int[] indices, int count, List<CEntityInstance>? old, PlayerVisibility real, bool detail, int drop, int add)
    {
        if (++stamp == int.MaxValue)
        {
            Array.Clear(realMark);
            Array.Clear(refMark);
            Array.Clear(doneMark);
            stamp = 1;
        }

        var result = new Result();

        if (newFiltered)
        {
            for (int i = 0; i < count; i++)
            {
                if (indices[i] != drop && InRange(indices[i]))
                    realMark[indices[i]] = stamp;
            }

            if (InRange(add))
                realMark[add] = stamp;
        }

        if (old != null)
        {
            // Upstream's OnTransmit withheld (int)entity.Index for every entity with entity.IsValid.
            foreach (var entity in old)
            {
                if (!entity.IsValid)
                    continue;

                int index = (int)entity.Index;

                if (!InRange(index) || refMark[index] == stamp)
                    continue;

                refMark[index] = stamp;

                if (realMark[index] == stamp)
                {
                    result.Both++;
                }
                else
                {
                    result.OnlyOld++;
                    Detail(detail, tick, slot, index, "old", real);
                }
            }
        }

        if (newFiltered)
        {
            for (int i = 0; i <= count; i++)
            {
                int index = i < count ? indices[i] : add;

                if (!InRange(index) || realMark[index] != stamp || doneMark[index] == stamp)
                    continue;

                doneMark[index] = stamp;

                if (refMark[index] != stamp)
                {
                    result.OnlyNew++;
                    Detail(detail, tick, slot, index, "new", real);
                }
            }
        }

        return result;
    }

    // Withhold ignores indices outside 1..EntityLimit-1, so both sides' sets do too.
    private static bool InRange(int index) => index > 0 && index < TransmitMask.EntityLimit;

    private void Detail(bool detail, int tick, int slot, int index, string side, PlayerVisibility real)
    {
        if (!detail || detailsLeft <= 0)
            return;

        detailsLeft--;
        logger.LogInformation("{Message}", CompareProbe.Describe(tick, slot, index, side, real, reference));
    }
}
