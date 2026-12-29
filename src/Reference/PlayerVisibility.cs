// Reference copy for the awh_compare harness (a fork test tool): ZusDev's release 1.0.5 PlayerVisibility, whose source
// is not published, ported statement by statement from the 1.0.5 release DLL decompiled with ilspycmd and written in
// the style of upstream commit 94270dd's src/Managers/PlayerVisibility.cs. The author's newer 1.0.5 build (2026-12-03)
// decompiles to the same PlayerVisibility. Edits versus 1.0.5:
// - this header and the namespace line (AntiWallHack.Reference: PlayerVisibility, LineOfSight and PlayerSnapshot resolve
//   to these copies, every other type, AttachmentTraversal and VisibilityRules included, to the shared original);
// - the awh_test_bot_viewers switch in Eligible (its comment and expression, byte-identical to the fork's measurement
//   branch perf/world-hit 50cecae), so bots can be reference viewers too; with the switch off it is 1.0.5's expression;
// - four test counters, ReverseDirections, ReverseQueries, ReverseVisible and SameTeamHidden, which only count
//   (awh_compare status shows them), and the optional reverse parameter of EvaluateDirection that feeds two of them;
// - a read-only test accessor, FilterSameTeam (awh_compare arms only when it equals the fork's flag);
// - TrustHull is asked with Config.TablePadding, as in the fork since 1.0.7: the same as BoundsPadding up to 38; above
//   that 1.0.5 uses no table.

using SwiftlyS2.Shared;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace AntiWallHack.Reference;

internal sealed class PlayerVisibility
{
    private readonly ISwiftlyCore core;
    private readonly Config settings;
    private readonly PlayerSnapshot[] snapshots = Enumerable.Range(0, 64).Select(_ => new PlayerSnapshot()).ToArray();
    private readonly AttachmentTraversal traversal = new();
    private readonly Dictionary<uint, PlayerSnapshot> owners = new(64);
    private readonly PlayerSnapshot?[] players = new PlayerSnapshot?[64];
    private readonly List<CEntityInstance>[] hidden = Enumerable.Range(0, 64).Select(_ => new List<CEntityInstance>()).ToArray();

    private readonly bool[] evaluated = new bool[64];
    private readonly PairVisibility pairs = new();
    private bool warnedInput;
    private readonly (ulong Session, uint Pawn, byte Team)[] identities = new (ulong, uint, byte)[64];
    private readonly LineOfSight sight;

    private int frameTick = -1;
    private bool filterSameTeam;

    public int Traces => sight.Traces;
    public int BudgetSkips => sight.BudgetSkips;
    public int HiddenPairs { get; private set; }

    // Test counters (not in 1.0.5), never reset: reverse directions entered (a live bot target checked as the viewer),
    // the reverse directions that ran a query (NeedsQuery true) and those whose query answered Visible (only sight.Check
    // gives Visible; such an answer extends the pair's reverse deadline, the path that cancels a hide), and hidden pairs
    // of teammates returned by GetHidden.
    public long ReverseDirections { get; private set; }
    public long ReverseQueries { get; private set; }
    public long ReverseVisible { get; private set; }
    public long SameTeamHidden { get; private set; }

    // Test accessor (not in 1.0.5): whether teammates are filtered on the current frame.
    public bool FilterSameTeam => filterSameTeam;

    public void OnSmokeExplosion(System.Numerics.Vector3 center, float time) => sight.OnSmokeExplosion(center, time);

    public PlayerVisibility(ISwiftlyCore core, Config settings)
    {
        this.core = core;
        this.settings = settings;
        sight = new LineOfSight(core, settings);
    }

    private void ClearSnapshots()
    {
        Array.Clear(players);
        owners.Clear();
        traversal.Reset();

        foreach (var snapshot in snapshots)
            snapshot.Reset();
    }

    public void InvalidatePlayer(int slot, int tick)
    {
        if (slot is >= 0 and < 64)
        {
            players[slot] = null;
            snapshots[slot].Reset();
            identities[slot] = default;
            pairs.Invalidate(slot, tick, settings.VisibleGraceTicks);
            Array.Clear(evaluated);

            foreach (var row in hidden)
                row.Clear();
        }
    }

    public void Reset()
    {
        frameTick = -1;

        ClearSnapshots();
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
        if (frameTick == tick)
            return;

        bool sameTeam = VisibilityRules.IncludeTeammates(settings.FilterTeammates, core.ConVar.FindAsString("mp_teammates_are_enemies")?.ValueAsString);

        if (sameTeam != filterSameTeam)
        {
            Reset();
            filterSameTeam = sameTeam;
        }

        if (tick < frameTick)
            Reset();

        frameTick = tick;

        ClearSnapshots();
        Array.Clear(evaluated);

        foreach (var row in hidden)
            row.Clear();

        pairs.BeginTick();
        sight.BeginTick();
        HiddenPairs = 0;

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

            var frame = snapshots[slot];
            frame.Player = player;
            frame.Pawn = pawn;
            frame.Origin = origin;
            frame.Eye = eye;
            frame.Mins = bounds.Mins;
            frame.Maxs = bounds.Maxs;
            frame.Team = pawn.TeamNum;
            frame.Velocity = pawn.AbsVelocity;
            frame.Angles = pawn.EyeAngles;
            frame.Buttons = ReadButtons(pawn);

            if (VisibilityMap.TrustHull(new(bounds.Mins.X, bounds.Mins.Y, bounds.Mins.Z), new(bounds.Maxs.X, bounds.Maxs.Y, bounds.Maxs.Z), eye.Z - origin.Z, settings.TablePadding, (pawn.Flags & 1) != 0))
            {
                frame.Cell = map.Cell(new(origin.X, origin.Y, origin.Z));
            }

            frame.Entities.Add(pawn);

            traversal.Reset();
            var scene = pawn.CBodyComponent?.SceneNode;

            frame.Complete = scene != null && CollectChildren(scene.Child, frame.Entities, traversal, 0);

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

            players[slot] = frame;
        }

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
        owners.Clear();

        foreach (var frame in players)
        {
            if (frame != null)
                owners[frame.Pawn.Index] = frame;
        }

        foreach (var entity in core.EntitySystem.GetAllEntitiesByClass<CBaseEntity>())
        {
            // Ownership alone also matches thrown projectiles. Only equipment belongs
            // in a player's hidden bundle, world grenades must keep transmitting.
            if (entity is CEconEntity && entity.IsValid && entity.OwnerEntity.IsValid && owners.TryGetValue(entity.OwnerEntity.EntityIndex, out var owner) && entity != owner.Pawn)
                owner.Entities.Add(entity);
        }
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
    private static bool Eligible(PlayerSnapshot? viewer) => viewer != null && Live(viewer.Player, viewer.Pawn) && (!viewer.Player.IsFakeClient || TestSwitches.BotViewers) && !viewer.Player.ServerSideClient.IsHLTV && (viewer.Player.ServerSideClient.DeltaTick >= 0 || (TestSwitches.BotViewers && viewer.Player.IsFakeClient));

    public void EvaluateViewer(int slot, int tick, VisibilityMap map)
    {
        var viewer = players[slot];

        if (!Eligible(viewer) || evaluated[slot])
        {
            return;
        }

        evaluated[slot] = true;

        for (int offset = 0; offset < 64; offset++)
        {
            int other = (offset + (tick & 63) + slot) & 63;
            var target = players[other];

            if (target != null && VisibilityRules.FilterTarget(slot, other, viewer!.Team, target.Team, filterSameTeam))
            {
                EvaluateDirection(slot, other, tick, map);

                if (target.Player.IsFakeClient && Live(target.Player, target.Pawn))
                {
                    ReverseDirections++;
                    EvaluateDirection(other, slot, tick, map, reverse: true);
                }
            }
        }
    }

    // reverse (test only) only selects the two reverse counters.
    private void EvaluateDirection(int viewerSlot, int targetSlot, int tick, VisibilityMap map, bool reverse = false)
    {
        if (pairs.NeedsQuery(viewerSlot, targetSlot, tick))
        {
            var viewer = players[viewerSlot]!;
            var target = players[targetSlot]!;
            var value = target.Complete && Live(viewer.Player, viewer.Pawn) && Live(target.Player, target.Pawn) ? sight.Check(viewer, target, map) : DirectVisibility.Unknown;

            if (reverse)
            {
                ReverseQueries++;
                ReverseVisible += value == DirectVisibility.Visible ? 1 : 0;
            }

            pairs.CompleteQuery(viewerSlot, targetSlot, tick, settings.VisibleGraceTicks, value);
        }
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

            if (target != null && VisibilityRules.FilterTarget(slot, other, viewer!.Team, target.Team, filterSameTeam) && pairs.Hidden(slot, other, tick) &&
                Live(target.Player, target.Pawn) && !target.Entities.Any(entity => !entity.IsValid || entity.Index == 0 || entity.Index >= TransmitMask.EntityLimit))
            {
                result.AddRange(target.Entities);
                HiddenPairs++;

                if (target.Team == viewer.Team)
                    SameTeamHidden++;
            }
        }

        return result;
    }
}
