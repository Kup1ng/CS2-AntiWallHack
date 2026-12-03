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

    private static bool Finite(Vector v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    public void BeginFrame(int tick, VisibilityMap map)
    {
        pass++;
        sight.Pass = pass;

        if (frameTick == tick)
            return;

        // Release 1.0.5, in its place: after the same-tick return, before the tick < frameTick reset. The convar is
        // looked up by name once per new tick, as 1.0.5 does (no cached handle).
        bool sameTeam = VisibilityRules.IncludeTeammates(settings.FilterTeammates, core.ConVar.FindAsString("mp_teammates_are_enemies")?.ValueAsString);

        if (sameTeam != filterSameTeam)
        {
            Reset();
            filterSameTeam = sameTeam;
        }

        if (tick < frameTick)
            Reset();

        frameTick = tick;
        Perf.Count(PerfCounter.FrameTicks);

        Array.Clear(players);
        Array.Clear(evaluated);

        pairs.BeginTick();
        sight.BeginTick();
        HiddenPairs = 0;

        long snapshot = Perf.Start();
        int built = 0;

        // Equal to upstream's GetAllValidPlayers + PlayerPawn + Live + AbsOrigin + EyePosition, without their repeated
        // reads (each a SwiftlyS2 wrapper call, several behind a lock):
        // - GetAllValidPlayers is PlayerObjects.Values filtered by player.IsValid, which also established that
        //   player.Controller (one table object) is valid, so PlayerPawn is controller.PlayerPawn.Value and Live's
        //   player.IsValid and controller tests are true; its last clause compares pawn with the expression pawn came from.
        // - AbsOrigin is CBodyComponent?.SceneNode?.AbsOrigin: both getters return a wrapper only for a non-null pointer,
        //   and the wrappers' IsValid is that pointer test. EyePosition (SwiftlyS2 1.5.5) is that origin with
        //   Z += ViewOffset.Z.Value after the pawn IsValid test already passed here; re-check it on a SwiftlyS2 upgrade.
        // - TeamNum, Collision Mins/Maxs, AbsVelocity and EyeAngles are entity memory nothing writes during BeginFrame.
        foreach (var player in core.PlayerManager.GetAllPlayers())
        {
            if (!player.IsValid)
                continue;

            int slot = player.PlayerID;

            if (slot is < 0 or >= 64)
                continue;

            var controller = player.Controller;
            var pawn = controller.PlayerPawn.Value;

            if (pawn is not { IsValid: true } || pawn.Health <= 0 || pawn.LifeState != 0 || pawn.IsSpawning || pawn.Controller.Value?.Address != controller.Address)
                continue;

            byte team = pawn.TeamNum;

            if (team is not (2 or 3))
                continue;

            var scene = pawn.CBodyComponent?.SceneNode;

            if (scene == null)
                continue;

            Vector origin = scene.AbsOrigin;
            Vector eye = origin;
            eye.Z += pawn.ViewOffset.Z.Value;

            if (pawn.Collision is not { } bounds || pawn.Identity is not { } pawnIdentity)
                continue;

            Vector mins = bounds.Mins;
            Vector maxs = bounds.Maxs;
            Vector velocity = pawn.AbsVelocity;
            QAngle angles = pawn.EyeAngles;

            if (!Finite(origin) || !Finite(eye) || !Finite(mins) || !Finite(maxs) || !Finite(velocity) || !float.IsFinite(angles.Pitch) || !float.IsFinite(angles.Yaw) || !float.IsFinite(angles.Roll) || mins.X >= maxs.X || mins.Y >= maxs.Y || mins.Z >= maxs.Z)
                continue;

            var identity = (player.SessionId, pawnIdentity.EntityHandle.Raw, team);

            if (identities[slot] != identity)
            {
                identities[slot] = identity;
                pairs.Invalidate(slot, tick, settings.VisibleGraceTicks);
            }

            // ReadButtons (which may log once) still runs after every skip test, as in upstream's initializer.
            var frame = pool[slot] ??= new PlayerSnapshot();
            frame.Build(player, pawn, origin, eye, mins, maxs, velocity, angles, team, slot, pawnIdentity.EntityHandle.EntityIndex, ReadButtons(pawn));

            if (VisibilityMap.TrustHull(new(mins.X, mins.Y, mins.Z), new(maxs.X, maxs.Y, maxs.Z), eye.Z - origin.Z, settings.BoundsPadding, (pawn.Flags & 1) != 0))
            {
                frame.Cell = map.Cell(new(origin.X, origin.Y, origin.Z));
            }
            
            frame.Entities.Add(pawn);

            long children = Perf.Start();
            traversal.Reset();

            // scene is the same wrapper upstream re-read here (the body component's cached SceneNode wrapper, same node),
            // so upstream's "scene != null &&" is true.
            frame.Complete = CollectChildren(scene.Child, frame.Entities, traversal, 0);
            Perf.Stop(PerfSection.Scene, children);

            long owned = Perf.Start();

            if (pawn.WeaponServices is { } weapons)
            {
                // foreach copied the vector struct into its iterator and yielded this[i] for i < Count of that copy.
                var list = weapons.MyWeapons;

                for (int i = 0; i < list.Count; i++)
                {
                    var handle = list[i];

                    if (handle.Value is { IsValid: true } weapon)
                        frame.Entities.Add(weapon);
                }
            }
            else
            {
                frame.Complete = false;
            }

            Perf.Stop(PerfSection.Weapons, owned);
            // Live(player, pawn) holds: the tests at the top of this loop are Live's, in this same pass.
            frame.LivePass = pass;
            frame.LiveValue = true;
            players[slot] = frame;
            built++;
        }

        Perf.Stop(PerfSection.Snapshot, snapshot, PerfCounter.Players, built);
        CollectOwnedEquipment();

        for (int i = 0; i < 64; i++)
        {
            if (players[i] == null && identities[i] != default)
            {
                pairs.Invalidate(i, tick, settings.VisibleGraceTicks);
                identities[i] = default;
            }
        }
    }

    private void CollectOwnedEquipment()
    {
        // Include owned equipment that is not parented into the scene tree.
        long started = Perf.Start();
        int walked = 0;
        owners.Clear();

        foreach (var frame in players)
        {
            if (frame != null)
                owners[frame.PawnIndex] = frame;
        }

        // Ownership alone also matches thrown projectiles. Only equipment (CEconEntity) belongs in a player's hidden
        // bundle, world grenades must keep transmitting. CEconEntity derives from CBaseEntity, so this is upstream's
        // CBaseEntity walk filtered by `is CEconEntity`, in the same order. The add condition is a conjunction of
        // side-effect-free reads of the entity's own memory and SwiftlyS2's entity table, so testing the cheap owner
        // lookup before the owner handle's IsValid changes nothing.
        foreach (CBaseEntity entity in core.EntitySystem.GetAllEntitiesByClass<CEconEntity>())
        {
            walked++;

            if (!entity.IsValid)
                continue;

            var ownerHandle = entity.OwnerEntity;

            if (!owners.TryGetValue(ownerHandle.EntityIndex, out var owner) || !ownerHandle.IsValid)
                continue;

            if (entity != owner.Pawn && !HoldsReference(owner.Entities, entity)) owner.Entities.Add(entity);
        }

        Perf.Stop(PerfSection.Equipment, started, PerfCounter.Walked, walked);
    }

    // A held weapon is already in the bundle as the same SwiftlyS2 table object (MyWeapons' CHandle.Value returns the
    // entity table's object). Every consumer of the bundle applies per-object tests and set semantics (Any, Contains,
    // HoldsAddress, the idempotent Withhold), so a second reference to the same object changes no result. Reference
    // equality only: CEntityInstance's Equals compares addresses and costs SwiftlyS2 calls.
    private static bool HoldsReference(List<CEntityInstance> entities, CEntityInstance entity)
    {
        for (int i = 0; i < entities.Count; i++)
        {
            if (ReferenceEquals(entities[i], entity))
                return true;
        }

        return false;
    }

    private static bool CollectChildren(CGameSceneNode? node, List<CEntityInstance> entities, AttachmentTraversal seen, int depth)
    {
        while (node != null)
        {
            if (depth > 16 || !seen.Insert(node.Address))
                return false;

            if (node.Owner is not { IsValid: true } entity)
                return false;

            if (entity is CCSPlayerPawn || entity is CCSPlayerController)
                return false;

            entities.Add(entity);

            if (!CollectChildren(node.Child, entities, seen, depth + 1))
                return false;

            node = node.NextSibling;
        }

        return true;
    }

    private static bool Live(SwiftlyS2.Shared.Players.IPlayer player, CCSPlayerPawn? pawn) => player.IsValid && pawn is { IsValid: true } && pawn.Health > 0 && pawn.LifeState == 0 && !pawn.IsSpawning && player.Controller is { IsValid: true } controller && pawn.Controller.Value?.Address == controller.Address && controller.PlayerPawn.Value?.Address == pawn.Address;

    // Live for a stored snapshot, computed at most once per pass (see pass); the value cannot change within a pass.
    private bool Live(PlayerSnapshot s)
    {
        if (s.LivePass != pass)
        {
            Perf.Count(PerfCounter.LiveEvals);
            s.LiveValue = Live(s.Player, s.Pawn);
            s.LivePass = pass;
        }

        return s.LiveValue;
    }

    private ulong ReadButtons(CCSPlayerPawn pawn)
    {
        if (!settings.CornerPrediction)
        {
            return 0;
        }

        try
        {
            if (pawn.MovementServices?.Buttons is { } buttons)
            {
                return buttons.ButtonStates[0];
            }
        }
        catch (Exception)
        {
            // Missing movement schema falls back to the captured velocity.
        }

        if (!warnedInput)
        {
            warnedInput = true;
            core.Logger.LogWarning("[AntiWallHack] Movement buttons unavailable, corner prediction uses velocity only.");
        }

        return 0;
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
    public void EvaluateBots(int tick, VisibilityMap map)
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

    public void EvaluateViewer(int slot, int tick, VisibilityMap map)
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
    private void EvaluateDirection(int viewerSlot, int targetSlot, int tick, VisibilityMap map, ref DirectionCounts counts)
    {
        if (!pairs.NeedsQuery(viewerSlot, targetSlot, tick))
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

    private DirectVisibility CheckTimed(PlayerSnapshot viewer, PlayerSnapshot target, VisibilityMap map)
    {
        long started = Perf.Start();
        var value = sight.Check(viewer, target, map);
        Perf.Stop(PerfSection.Check, started);
        return value;
    }

    // A target's withheld entity indices, built once per pass. Upstream accepted a hidden target iff
    // Live(target) && !target.Entities.Any(e => !e.IsValid || e.Index == 0 || e.Index >= EntityLimit), for every recipient
    // it was hidden from, and then withheld (int)e.Index of every entity (guarded by e.IsValid, true for an accepted
    // bundle). IsValid and Index have one implementation (CEntityInstanceImpl) and are pure functions of the entity's
    // Address, SwiftlyS2's entity table and entity memory, none of which change within a pass (Withhold writes only the
    // transmit bitmaps), so the verdict is the same for every recipient, an entity repeating an earlier entity's
    // Address repeats its test result and index, and each index is read once.
    private bool Bundle(PlayerSnapshot target)
    {
        if (target.BundlePass == pass)
            return target.BundleOk;

        target.BundlePass = pass;
        target.BundleOk = false;
        target.BundleCount = 0;

        if (!Live(target))
            return false;

        var entities = target.Entities;

        if (bundleAddresses.Length < entities.Count)
            bundleAddresses = new nint[Math.Max(entities.Count, bundleAddresses.Length * 2)];

        if (target.BundleIndices.Length < entities.Count)
            target.BundleIndices = new int[Math.Max(entities.Count, target.BundleIndices.Length * 2)];

        int addresses = 0;

        for (int i = 0; i < entities.Count; i++)
        {
            var entity = entities[i];
            nint address = entity.Address;
            bool repeated = false;

            for (int j = 0; j < addresses && !repeated; j++)
                repeated = bundleAddresses[j] == address;

            if (repeated)
                continue;

            bundleAddresses[addresses++] = address;

            if (!entity.IsValid)
                return false;

            uint index = entity.Index;

            if (index == 0 || index >= TransmitMask.EntityLimit)
                return false;

            target.BundleIndices[target.BundleCount++] = (int)index;
        }

        target.BundleOk = true;
        return true;
    }

    // Build masks only after every recipient has had its ordinary evaluation. False where upstream's GetHidden returned
    // null; otherwise the entity indices to withhold from this recipient, each once (Withhold is idempotent per index
    // and commutes across indices, so the masks and the withheld count equal upstream's per-entity loop). The span is
    // valid until the next call.
    public bool TryGetHidden(int slot, int tick, out ReadOnlySpan<int> indices)
    {
        indices = default;
        var viewer = players[slot];

        if (!Eligible(viewer) || !evaluated[slot])
        {
            return false;
        }

        if (++stamp == 0)
        {
            Array.Clear(outStamp);
            stamp = 1;
        }

        int count = 0;

        for (int other = 0; other < 64; other++)
        {
            var target = players[other];

            if (target == null || !VisibilityRules.FilterTarget(slot, other, viewer!.Team, target.Team, filterSameTeam) || !pairs.Hidden(slot, other, tick) || !Bundle(target))
            {
                continue;
            }

            var bundle = target.BundleIndices;

            for (int i = 0; i < target.BundleCount; i++)
            {
                int index = bundle[i];

                if (outStamp[index] != stamp)
                {
                    outStamp[index] = stamp;
                    outIndices[count++] = index;
                }
            }

            HiddenPairs++;
            Perf.Count(PerfCounter.HiddenPairs);
        }

        indices = new ReadOnlySpan<int>(outIndices, 0, count);
        return true;
    }
}


