using System.Globalization;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace AntiWallHack;

// awh_compare's agreement before it counts, its self test, its handling of errors and its counters.
internal sealed partial class CompareHarness
{
    // teammates=<fork>/<upstream>: whether each side filters teammates on its current frame (FilterTeammates or
    // mp_teammates_are_enemies; 1 yes, 0 no, ? unreadable).
    private string TeammatesLabel() =>
        "teammates=" + CompareProbe.Flag(CompareProbe.FilterSameTeam(fork)) + "/" + CompareProbe.Flag(reference.FilterSameTeam);

    // smoke=<fork>/<upstream>: SmokeManager.available on each side right now (1 on, 0 off, ? unreadable). With 0/0 the
    // smoke path (IsSmokeHidden, SmokeManager) is not exercised at all, so a clean run says nothing about smoke.
    private string SmokeLabel() =>
        "smoke=" + CompareProbe.Flag(CompareProbe.SmokeOn(realSmoke)) + "/" + CompareProbe.Flag(CompareProbe.SmokeOn(refSmoke));

    // The reference ran SmokeCompatibility.Verify again at 'on', the fork at plugin load, and the fork may also have turned
    // smoke off at run time since. If the two differ (or cannot be read), every smoke-blocked pair would differ, so the
    // harness does not arm; the reason is in a "Smoke filtering disabled" line in the server log.
    private bool SmokeAgrees()
    {
        bool? realOn = CompareProbe.SmokeOn(realSmoke);
        bool? refOn = CompareProbe.SmokeOn(refSmoke);

        if (realOn != null && realOn == refOn)
            return true;

        if (smokeRefusals < MaxErrorLogs)
        {
            smokeRefusals++;
            logger.LogWarning("{Message}", "[awh-compare] smoke_state_diff: not arming, " + SmokeLabel() +
                " (fork/upstream). Smoke filtering is on in only one pipeline; see the 'Smoke filtering disabled' line in the log. Reload the plugin (or restart the server), then run awh_compare on again.");
        }

        return false;
    }

    // Each side takes its same-team flag at its first BeginFrame of a new tick (a Reset keeps it), and the reference
    // starts with false. On an FFA server or with FilterTeammates the fork's flag can already be true when the harness
    // would arm, for example at 'on' during warmup or freeze time, when passes reset the filter and never reach
    // BeginFrame. The reference's next BeginFrame would then flip its flag with a full Reset that the fork does not run,
    // and the pair state would differ for no fault of the fork. So the harness arms only when the two flags are equal;
    // after any reference BeginFrame they are, because both sides read the same convar on the same tick.
    private bool TeammatesAgree()
    {
        bool? realOn = CompareProbe.FilterSameTeam(fork);

        if (realOn != null && realOn == reference.FilterSameTeam)
            return true;

        if (teammateRefusals < MaxErrorLogs)
        {
            teammateRefusals++;
            logger.LogWarning("{Message}", "[awh-compare] teammates_diff: not arming, " + TeammatesLabel() +
                " (fork/upstream). The reference takes the flag at its next live pass; counting starts at the filter reset after that.");
        }

        return false;
    }

    // Recompares one recipient with one index dropped from the fork's set (one held by both) and one added (held by
    // neither): it must give exactly only_old + 1 and only_new + 1. The injected result never enters the counters.
    private void Selftest(int tick, int slot, int[] indices, int count, List<CEntityInstance> old, PlayerVisibility real, Result clean)
    {
        int cleanStamp = stamp;
        int drop = -1, add = -1;

        for (int i = 0; i < count && drop < 0; i++)
        {
            if (InRange(indices[i]) && realMark[indices[i]] == cleanStamp && refMark[indices[i]] == cleanStamp)
                drop = indices[i];
        }

        for (int index = TransmitMask.EntityLimit - 1; index > 0 && add < 0; index--)
        {
            if (realMark[index] != cleanStamp && refMark[index] != cleanStamp)
                add = index;
        }

        if (drop < 0 || add < 0)
            return;

        selftestPending = false;
        var injected = CompareSets(tick, slot, true, indices, count, old, real, false, drop, add);
        bool pass = injected.OnlyOld - clean.OnlyOld == 1 && injected.OnlyNew - clean.OnlyNew == 1 && clean.Both - injected.Both == 1;
        logger.LogInformation("{Message}", string.Create(CultureInfo.InvariantCulture,
            $"[awh-compare] selftest tick={tick} recipient={slot} dropped={drop} added={add} clean: both={clean.Both} only_new={clean.OnlyNew} only_old={clean.OnlyOld} injected: both={injected.Both} only_new={injected.OnlyNew} only_old={injected.OnlyOld} -> {(pass ? "PASS" : "FAIL")} (expected only_new +1, only_old +1, both -1)"));
    }

    private void Fail(Exception error)
    {
        window.RefErrors++;
        total.RefErrors++;
        passOpen = false;
        armed = false;
        ForgetFrame();

        if (errorLogs < MaxErrorLogs)
        {
            errorLogs++;
            logger.LogError(error, "[awh-compare] reference or comparison error {Count}; the real filter is unaffected; counting resumes at the next joint reset.", errorLogs);
        }

        try
        {
            reference.Reset();
        }
        catch (Exception)
        {
            // The reference stays unarmed; the real filter is unaffected either way.
        }
    }

    private struct Result
    {
        public int Both;
        public int OnlyNew;
        public int OnlyOld;
    }

    private struct Counts
    {
        public long Passes, Skipped, Recipients, PairsNew, PairsOld, Both, OnlyNew, OnlyOld, StatusDiff, RefErrors, SmokePasses, SmokeDiff, PairDiff, TraceDiff, Reverse, ReverseQueries, ReverseVisible, SameTeam, Invalidations, InvalidatedReuse, LatencyReads, LatencyDrift;

        public void Add(in Counts pass)
        {
            Passes += pass.Passes;
            Recipients += pass.Recipients;
            PairsNew += pass.PairsNew;
            PairsOld += pass.PairsOld;
            Both += pass.Both;
            OnlyNew += pass.OnlyNew;
            OnlyOld += pass.OnlyOld;
            StatusDiff += pass.StatusDiff;
            SmokePasses += pass.SmokePasses;
            SmokeDiff += pass.SmokeDiff;
            PairDiff += pass.PairDiff;
            TraceDiff += pass.TraceDiff;
            Reverse += pass.Reverse;
            ReverseQueries += pass.ReverseQueries;
            ReverseVisible += pass.ReverseVisible;
            SameTeam += pass.SameTeam;
            InvalidatedReuse += pass.InvalidatedReuse;
            LatencyReads += pass.LatencyReads;
            LatencyDrift += pass.LatencyDrift;
        }

        public readonly string Format(bool armed) => string.Create(CultureInfo.InvariantCulture,
            $"passes={Passes} recipients={Recipients} pairs_hidden={PairsNew}/{PairsOld} entities_both={Both} only_new={OnlyNew} only_old={OnlyOld} status_diff={StatusDiff} pair_diff={PairDiff} trace_diff={TraceDiff} smoke_diff={SmokeDiff} ref_errors={RefErrors} smoke_passes={SmokePasses} reverse={Reverse}/{ReverseQueries}/{ReverseVisible} same_team_hidden={SameTeam} invalidations={Invalidations} invalidated_reuse={InvalidatedReuse} latency={LatencyReads}/{LatencyDrift} vacuous={(Passes > 0 && Both == 0 ? 1 : 0)} armed={(armed ? 1 : 0)} unarmed_passes={Skipped}");
    }
}
