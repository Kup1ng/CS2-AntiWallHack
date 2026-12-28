using SwiftlyS2.Shared;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace AntiWallHack;

internal sealed partial class PlayerVisibility
{
    private readonly ISwiftlyCore core;
    private readonly Config settings;
    private readonly PlayerSnapshot?[] players = new PlayerSnapshot?[64];
    // One reusable snapshot per slot; players[slot] points at pool[slot] only for slots built in the current frame.
    private readonly PlayerSnapshot?[] pool = new PlayerSnapshot?[64];
    // Scratch collections reused by BeginFrame: the scene walk's visited nodes (one player at a time, release 1.0.5's
    // AttachmentTraversal) and the pawn index to snapshot map of CollectOwnedEquipment; each is cleared before use.
    private readonly AttachmentTraversal traversal = new();
    private readonly Dictionary<uint, PlayerSnapshot> owners = new();
    // TryGetHidden's output: unique entity indices (below EntityLimit, so it never overflows), deduplicated with a
    // per-call stamp; and Bundle's scratch list of the addresses already tested.
    private readonly int[] outIndices = new int[TransmitMask.EntityLimit];
    private readonly int[] outStamp = new int[TransmitMask.EntityLimit];
    private int stamp;
    private nint[] bundleAddresses = new nint[16];

    private readonly bool[] evaluated = new bool[64];
    private readonly PairVisibility pairs = new();
    private bool warnedInput;
    private readonly (ulong Session, uint Pawn, byte Team)[] identities = new (ulong, uint, byte)[64];
    private readonly LineOfSight sight;

    private int frameTick = -1;

    // Release 1.0.5: whether teammates are filtered too (FilterTeammates or mp_teammates_are_enemies), taken at each new
    // tick in BeginFrame; a change resets the filter.
    private bool filterSameTeam;

    // One pass per BeginFrame call, that is per OnTransmit or DriveFromTick invocation (also a second invocation in the
    // same tick, which reuses the frame). Within a pass only this plugin's managed code, read-only trace queries and
    // SwiftlyS2's read-only trace filter run on the game thread, so nothing Live() reads (the player's disposed flag,
    // SwiftlyS2's entity table, the pawn and controller schema fields) can change: Live is computed once per pass.
    private long pass;

    public int Traces => sight.Traces;
    public int BudgetSkips => sight.BudgetSkips;
    public int HiddenPairs { get; private set; }
    public void OnSmokeExplosion(System.Numerics.Vector3 center, float time) => sight.OnSmokeExplosion(center, time);

    public PlayerVisibility(ISwiftlyCore core, Config settings)
    {
        this.core = core;
        this.settings = settings;
        sight = new LineOfSight(core, settings);
    }

    // Release 1.0.5's per-player invalidation (player_spawn, player_death and player_disconnect, which reset the whole
    // filter in 94270dd and 1.0.4): the slot leaves the frame, its identity and every pair it is part of start over with
    // the grace window, and every viewer must be evaluated again before its next TryGetHidden. 1.0.5 also clears every
    // GetHidden list; the fork has none (TryGetHidden builds its output in each call), so there is nothing to clear.
    //
    // The fork's other state against 1.0.5, for an invalidation at any point:
    // - players[slot] = null and evaluated cleared, as in 1.0.5. Until the next tick builds a frame (a second BeginFrame
    //   in the same tick returns early in both) the slot is neither viewer nor target, and every viewer's next
    //   EvaluateViewer runs its whole loop again (NeedsQuery answers the pairs already answered this tick from their
    //   values, as in 1.0.5).
    // - The pass-scoped memos (Live, Bundle, the world test of LineOfSight) cache pure reads that 1.0.5 repeats on each
    //   use. They hold within one pass because no game code runs inside a pass; an event is game code, so the pass ends
    //   here: incrementing pass makes every memo recompute at its next use, as if a new pass had begun.
    // - TryGetHidden's stamps and outIndices are per call; the TestSwitches and Perf state is test only.
    // - The pool snapshot is reset as 1.0.5 resets snapshots[slot]: it is no longer reachable through players, and the
    //   owners map is cleared and refilled from players before it is read again.
    public void InvalidatePlayer(int slot, int tick)
    {
        if (slot is < 0 or >= 64)
            return;

        players[slot] = null;
        pool[slot]?.Reset();
        identities[slot] = default;
        pairs.Invalidate(slot, tick, settings.VisibleGraceTicks);
        Array.Clear(evaluated);

        treeSight?.Forget(slot);

        pass++;
        sight.Pass = pass;
    }

    // 1.0.5's ClearSnapshots on a full reset: every pooled snapshot reset, the owners map and the traversal cleared.
    // (1.0.5 also runs it at every new frame; there the fork's BeginFrame relies on Build instead, see PlayerSnapshot.)
    private void ClearPool()
    {
        Array.Clear(players);
        owners.Clear();
        traversal.Reset();

        foreach (var snapshot in pool)
            snapshot?.Reset();
    }

    public void Reset()
    {
        frameTick = -1;

        ClearPool();
        Array.Clear(identities);
        pairs.Reset();
        Array.Clear(evaluated);

        sight.Reset();

        HiddenPairs = 0;
    }

    // TestSwitches.BotViewers (test only) also admits bots, which may never ack a snapshot.
    private bool Eligible(PlayerSnapshot? viewer) => viewer != null && Live(viewer) && (!viewer.Player.IsFakeClient || TestSwitches.BotViewers) && ClientReady(viewer.Player);

    // ServerSideClient is a P/Invoke that re-points one shared wrapper at the slot's client, which cannot move between
    // two expressions, so it is fetched once; IsHLTV and DeltaTick are still read once each, in the same order.
    private static bool ClientReady(SwiftlyS2.Shared.Players.IPlayer player)
    {
        var client = player.ServerSideClient;
        return !client.IsHLTV && (client.DeltaTick >= 0 || (TestSwitches.BotViewers && player.IsFakeClient));
    }

    // Test only: bots may get no CheckTransmit info of their own, so evaluate them as viewers here
    // to load the checks without humans. Nothing is withheld from a bot without an info.
    public void EvaluateBots(int tick, VisibilityMap? map)
    {
        for (int slot = 0; slot < 64; slot++)
        {
            if (players[slot] is { } bot && bot.Player.IsFakeClient)
            {
                EvaluateViewer(slot, tick, map);
            }
        }
    }

    // Test only (awh_test_bot_viewers 2, from DriveFromTick): runs the recipient half for every bot viewer, each call
    // timed in the Hidden section, so the human recipient path is measured. There are no transmit infos, so nothing
    // is withheld; the indices go only to sink (awh_compare's capture, null when it is off).
    public void MeasureHiddenForBots(int tick, IHiddenSink? sink)
    {
        for (int slot = 0; slot < 64; slot++)
        {
            if (players[slot] is { } bot && bot.Player.IsFakeClient)
            {
                long started = Perf.Start();
                bool filtered = TryGetHidden(slot, tick, out var indices);
                Perf.Stop(PerfSection.Hidden, started);
                sink?.Capture(slot, filtered, indices);
            }
        }
    }

    public void EvaluateViewer(int slot, int tick, VisibilityMap? map)
    {
        var viewer = players[slot];

        // Both lead to return. Eligible's only side effects are the pass-scoped Live memo of the viewer (a value that
        // cannot change within the pass, see pass) and the LiveEvals counter, so testing the cheap flag first changes no result.
        if (evaluated[slot] || !Eligible(viewer))
        {
            return;
        }

        evaluated[slot] = true;
        var counts = new DirectionCounts();

        for (int offset = 0; offset < 64; offset++)
        {
            int other = (offset + (tick & 63) + slot) & 63;
            var target = players[other];

            if (target == null || !VisibilityRules.FilterTarget(slot, other, viewer!.Team, target.Team, filterSameTeam))
            {
                continue;
            }

            EvaluateDirection(slot, other, tick, map, ref counts);

            // Release 1.0.5 (and 1.0.4): a live bot target is also checked as the viewer of this recipient. A Visible
            // answer there extends deadlines[slot, other] too (CompleteQuery's reverse deadline), so a human who comes
            // into a bot's sight keeps receiving that bot for the grace window even if the human's own rays are blocked.
            // Live(target) is the pass memo (see pass), equal to 1.0.5's fresh Live(target.Player, target.Pawn).
            // IsFakeClient is read before Live, as in 1.0.5 (and 1.0.4). SwiftlyS2's IsFakeClient throws on a disposed
            // player where IsValid does not, so a target snapshot whose player was disposed after BeginFrame (only
            // reachable through a second pass in the same tick) would stop the filter here, as it would stop 1.0.5's.
            if (target.Player.IsFakeClient && Live(target))
            {
                counts.Reverse++;
                EvaluateDirection(other, slot, tick, map, ref counts);
            }
        }

        Perf.CountViewer(counts.Queried, counts.Held, counts.Hidden, counts.Reverse);
    }

    // Per-viewer perf counts over both directions: queries, pairs NeedsQuery answered without one, Hidden answers, and
    // reverse (bot) directions entered.
    private struct DirectionCounts
    {
        public int Queried, Held, Hidden, Reverse;
    }

    // Release 1.0.5's EvaluateDirection. The check needs a complete target and both players live (1.0.5 dropped 1.0.4's
    // viewer.Complete); else Unknown, which keeps the pair visible. Live is the pass memo (see pass): for the forward
    // direction Live(viewer) was already computed by Eligible, for the reverse one by the IsFakeClient test above.
    private void EvaluateDirection(int viewerSlot, int targetSlot, int tick, VisibilityMap? map, ref DirectionCounts counts)
    {
        // With a sight tree every pair is asked on every tick, and the grace time only puts off the hiding.
        if (treeSight != null ? !pairs.Unasked(viewerSlot, targetSlot) : !pairs.NeedsQuery(viewerSlot, targetSlot, tick))
        {
            counts.Held++;
            return;
        }

        counts.Queried++;
        var viewer = players[viewerSlot]!;
        var target = players[targetSlot]!;
        var value = target.Complete && Live(viewer) && Live(target) ? CheckTimed(viewer, target, map) : DirectVisibility.Unknown;
        counts.Hidden += value == DirectVisibility.Hidden ? 1 : 0;
        pairs.CompleteQuery(viewerSlot, targetSlot, tick, settings.VisibleGraceTicks, value);
    }

    private DirectVisibility CheckTimed(PlayerSnapshot viewer, PlayerSnapshot target, VisibilityMap? map)
    {
        long started = Perf.Start();
        // The older check needs the VIS table: with neither tree nor table the plugin asks for no pass at all.
        var value = treeSight != null ? treeSight.Check(viewer, target) : map != null ? sight.Check(viewer, target, map) : DirectVisibility.Unknown;
        Perf.Stop(PerfSection.Check, started);
        return value;
    }
}
