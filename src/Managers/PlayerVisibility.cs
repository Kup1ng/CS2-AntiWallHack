using SwiftlyS2.Shared;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace AntiWallHack;

internal sealed class PlayerVisibility
{
    private readonly ISwiftlyCore core;
    private readonly Config settings;
    private readonly PlayerSnapshot?[] players = new PlayerSnapshot?[64];
    private readonly List<CEntityInstance>[] hidden = Enumerable.Range(0, 64) .Select(_ => new List<CEntityInstance>()).ToArray();

    private readonly bool[] evaluated = new bool[64];
    private readonly PairVisibility pairs = new();
    private bool warnedInput;
    private readonly (ulong Session, uint Pawn, byte Team)[] identities = new (ulong, uint, byte)[64];
    private readonly LineOfSight sight;

    private int frameTick = -1;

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

    public void Reset()
    {
        frameTick = -1;

        Array.Clear(players);
        Array.Clear(identities);
        pairs.Reset();
        Array.Clear(evaluated);

        foreach (var row in hidden)
            row.Clear();

        sight.Reset();

        HiddenPairs = 0;
    }

    private static bool Finite(Vector v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    public void BeginFrame(int tick, VisibilityMap map)
    {
        pass++;

        if (frameTick == tick)
            return;

        if (tick < frameTick)
            Reset();

        frameTick = tick;
        Perf.Count(PerfCounter.FrameTicks);

        Array.Clear(players);
        Array.Clear(evaluated);

        foreach (var row in hidden)
            row.Clear();

        pairs.BeginTick();
        sight.BeginTick();
        HiddenPairs = 0;

        long snapshot = Perf.Start();
        int built = 0;

        foreach (var player in core.PlayerManager.GetAllValidPlayers())
        {
            int slot = player.PlayerID;
            var pawn = player.PlayerPawn;

            if (slot is < 0 or >= 64 || !Live(player, pawn) || pawn == null || pawn.TeamNum is not (2 or 3) || pawn.AbsOrigin is not Vector origin || pawn.EyePosition is not Vector eye || pawn.Collision is not { } bounds || pawn.Identity is not { } pawnIdentity)
                continue;

            if (!Finite(origin) || !Finite(eye) || !Finite(bounds.Mins) || !Finite(bounds.Maxs) || !Finite(pawn.AbsVelocity) || !float.IsFinite(pawn.EyeAngles.Pitch) || !float.IsFinite(pawn.EyeAngles.Yaw) || !float.IsFinite(pawn.EyeAngles.Roll) || bounds.Mins.X >= bounds.Maxs.X || bounds.Mins.Y >= bounds.Maxs.Y || bounds.Mins.Z >= bounds.Maxs.Z)
                continue;

            var identity = (player.SessionId, pawnIdentity.EntityHandle.Raw, pawn.TeamNum);

            if (identities[slot] != identity)
            {
                identities[slot] = identity;
                pairs.Invalidate(slot, tick, settings.VisibleGraceTicks);
            }

            var frame = new PlayerSnapshot
            {
                Player = player,
                Pawn = pawn,
                Origin = origin,
                Eye = eye,
                Mins = bounds.Mins,
                Maxs = bounds.Maxs,
                Team = pawn.TeamNum,
                Velocity = pawn.AbsVelocity,
                Angles = pawn.EyeAngles,
                Buttons = ReadButtons(pawn)
            };

            if (VisibilityMap.TrustHull(new(bounds.Mins.X, bounds.Mins.Y, bounds.Mins.Z), new(bounds.Maxs.X, bounds.Maxs.Y, bounds.Maxs.Z), eye.Z - origin.Z, settings.BoundsPadding, (pawn.Flags & 1) != 0))
            {
                frame.Cell = map.Cell(new(origin.X, origin.Y, origin.Z));
            }
            
            frame.Entities.Add(pawn);

            long children = Perf.Start();
            var seen = new HashSet<nint>();
            var scene = pawn.CBodyComponent?.SceneNode;

            frame.Complete = scene != null && CollectChildren(scene.Child, frame.Entities, seen, 0);
            Perf.Stop(PerfSection.Scene, children);

            long owned = Perf.Start();

            if (pawn.WeaponServices is { } weapons)
            {
                foreach (var handle in weapons.MyWeapons)
                {
                    if (handle.Value is { IsValid: true } weapon)
                        frame.Entities.Add(weapon);
                }
            }
            else
            {
                frame.Complete = false;
            }

            Perf.Stop(PerfSection.Weapons, owned);
            // Live(player, pawn) was true above, in this same pass.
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
        var owners = new Dictionary<uint, PlayerSnapshot>();

        foreach (var frame in players)
        {
            if (frame != null)
                owners[frame.Pawn.Index] = frame;
        }

        foreach (var entity in core.EntitySystem.GetAllEntitiesByClass<CBaseEntity>())
        {
            walked++;

            // Ownership alone also matches thrown projectiles. Only equipment belongs
            // in a player's hidden bundle, world grenades must keep transmitting.
            if (entity is not CEconEntity || !entity.IsValid || !entity.OwnerEntity.IsValid)
                continue;

            if (owners.TryGetValue(entity.OwnerEntity.EntityIndex, out var owner) && entity != owner.Pawn) owner.Entities.Add(entity);
        }

        Perf.Stop(PerfSection.Equipment, started, PerfCounter.Walked, walked);
    }

    private static bool CollectChildren(CGameSceneNode? node, List<CEntityInstance> entities, HashSet<nint> seen, int depth)
    {
        while (node != null)
        {
            if (depth > 16 || seen.Count >= 128 || !seen.Add(node.Address))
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
            core.Logger.LogWarning("[AntiWallHack] Movement buttons unavailable; corner prediction uses velocity only.");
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

    public void EvaluateViewer(int slot, int tick, VisibilityMap map)
    {
        var viewer = players[slot];

        // Both lead to return and Eligible has no side effects, so the cheap test goes first.
        if (evaluated[slot] || !Eligible(viewer))
        {
            return;
        }

        evaluated[slot] = true;
        int queried = 0, held = 0, hiddenResults = 0;

        for (int offset = 0; offset < 64; offset++)
        {
            int other = (offset + (tick & 63) + slot) & 63;
            var target = players[other];

            if (target == null || other == slot || target.Team == viewer!.Team)
            {
                continue;
            }

            if (pairs.NeedsQuery(slot, other, tick))
            {
                queried++;
                var value = target.Complete && Live(target) ? CheckTimed(viewer, target, map) : DirectVisibility.Unknown;
                hiddenResults += value == DirectVisibility.Hidden ? 1 : 0;
                pairs.CompleteQuery(slot, other, tick, settings.VisibleGraceTicks, value);
            }
            else
            {
                held++;
            }
        }

        Perf.CountViewer(queried, held, hiddenResults);
    }

    private DirectVisibility CheckTimed(PlayerSnapshot viewer, PlayerSnapshot target, VisibilityMap map)
    {
        long started = Perf.Start();
        var value = sight.Check(viewer, target, map);
        Perf.Stop(PerfSection.Check, started);
        return value;
    }

    // Build masks only after every recipient has had its ordinary evaluation.
    public List<CEntityInstance>? GetHidden(int slot, int tick)
    {
        var viewer = players[slot];

        if (!Eligible(viewer) || !evaluated[slot])
        {
            return null;
        }

        var result = hidden[slot];
        result.Clear();

        for (int other = 0; other < 64; other++)
        {
            var target = players[other];

            if (target == null || target.Team == viewer!.Team || !pairs.Hidden(slot, other, tick) ||
                !Live(target) || target.Entities.Any(entity => !entity.IsValid || entity.Index == 0 || entity.Index >= TransmitMask.EntityLimit))
            {
                continue;
            }

            result.AddRange(target.Entities);
            HiddenPairs++;
            Perf.Count(PerfCounter.HiddenPairs);
        }

        return result;
    }
}


