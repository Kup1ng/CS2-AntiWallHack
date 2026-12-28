using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.SchemaDefinitions;
using Microsoft.Extensions.Logging;

namespace AntiWallHack;

// The frame: every living player as the engine has it on this tick, with everything that belongs to it.
internal sealed partial class PlayerVisibility
{
    private static bool Finite(Vector v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    public void BeginFrame(int tick, VisibilityMap? map)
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

            if (map != null && VisibilityMap.TrustHull(new(mins.X, mins.Y, mins.Z), new(maxs.X, maxs.Y, maxs.Z), eye.Z - origin.Z, settings.BoundsPadding, (pawn.Flags & 1) != 0))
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

        treeSight?.BeginTick(tick, players);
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
}
