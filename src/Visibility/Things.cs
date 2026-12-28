using System.Numerics;
using AntiWallHack.Sight;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Events;
using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.SchemaDefinitions;
using Vector = SwiftlyS2.Shared.Natives.Vector;

namespace AntiWallHack;

/// <summary>
/// Keeps the box of everything in the game that can stand in a line of sight and is not part of the map: doors, breakable
/// things, brushes that move, large props. The list follows the engine's own events, so nothing is searched for; of what
/// is on it a few are read again on each tick, and those that moved lately on every tick. A box in the wrong place hides
/// nobody (see <see cref="MovingWalls"/>), it only leaves a player shown whom the door hides.
/// </summary>
internal sealed class Things : IDisposable
{
    // Newcomers looked at in one tick, ticks a thing counts as moving after it moved, ticks until a sleeping box is woken.
    private const int NewPerTick = 24, Moving = 64, SleepTicks = 2048;

    private const byte NotSolid = 4, Trigger = 8;

    private sealed class Thing
    {
        public required CEntityInstance Entity;
        public required CCollisionProperty Collision;
        public required CGameSceneNode Node;
        public nint Address;
        public Vector3 Origin, Turn, Mins, Maxs;
        public bool Solid;
        public int Box = -1, MovingUntil, SleptAt;
    }

    private readonly ISwiftlyCore core;
    private readonly MovingWalls walls;
    private readonly List<Thing> things = new(512);
    private readonly Dictionary<nint, Thing> known = new(512);
    private readonly Dictionary<nint, int> boxes = new(512);
    private readonly List<CEntityInstance> waiting = new(512);
    private readonly EventDelegates.OnEntitySpawned spawned;
    private readonly EventDelegates.OnEntityDeleted deleted;
    private int next;

    /// <summary>The smoke grenades in the world, thrown or gone off.</summary>
    public List<CSmokeGrenadeProjectile> Smokes { get; } = new(32);

    /// <summary>Things followed.</summary>
    public int Count => things.Count;

    /// <summary>Starts following the game's things; everything there already is taken in over the next ticks.</summary>
    public Things(ISwiftlyCore core, MovingWalls walls)
    {
        this.core = core;
        this.walls = walls;
        spawned = e => Consider(e.Entity);
        deleted = e => Drop(e.Entity.Address);
        core.Event.OnEntitySpawned += spawned;
        core.Event.OnEntityDeleted += deleted;

        foreach (var entity in core.EntitySystem.GetAllEntities())
            Consider(entity);
    }

    /// <summary>The number of an entity's box, or <see cref="MovingWalls.Other"/> when it has none.</summary>
    public int BoxOf(CEntityInstance? entity) => entity != null && boxes.TryGetValue(entity.Address, out int box) ? box : MovingWalls.Other;

    private void Consider(CEntityInstance entity)
    {
        if (entity is CSmokeGrenadeProjectile smoke)
        {
            Smokes.Add(smoke);
            return;
        }

        // Players, what they carry and what they throw are never walls.
        if (entity is CBaseModelEntity and not CBasePlayerPawn and not CEconEntity and not CBaseGrenade)
            waiting.Add(entity);
    }

    /// <summary>Brings the boxes up to date for a tick.</summary>
    public void BeginTick(int tick)
    {
        for (int i = Math.Min(NewPerTick, waiting.Count); i > 0; i--)
        {
            var entity = waiting[^1];
            waiting.RemoveAt(waiting.Count - 1);
            Follow(entity, tick);
        }

        for (int i = 0; i < things.Count; i++)
            if (things[i].MovingUntil > tick)
                Read(things[i], tick);

        for (int i = Math.Min(things.Count, 8 + things.Count / 64); i > 0 && things.Count > 0; i--)
        {
            next = (next + 1) % things.Count;

            if (!things[next].Entity.IsValid)
                Drop(things[next].Address);
            else
                Read(things[next], tick);
        }
    }

    private void Follow(CEntityInstance entity, int tick)
    {
        if (!entity.IsValid || known.ContainsKey(entity.Address) || !LineOfSight.PeekOccludes(entity))
            return;

        var model = (CBaseModelEntity)entity;

        if (model.Collision is not { } collision || model.CBodyComponent?.SceneNode is not { } node)
            return;

        var thing = new Thing { Entity = entity, Collision = collision, Node = node, Address = entity.Address };
        known[thing.Address] = thing;
        things.Add(thing);
        Read(thing, tick);
        thing.MovingUntil = 0;
    }

    private void Read(Thing thing, int tick)
    {
        var origin = Plain(thing.Node.AbsOrigin);
        QAngle angles = thing.Node.AbsRotation;
        var turn = new Vector3(angles.Pitch, angles.Yaw, angles.Roll);
        Vector3 mins = Plain(thing.Collision.Mins), maxs = Plain(thing.Collision.Maxs);
        bool solid = thing.Collision.SolidType != SolidType_t.SOLID_NONE && (thing.Collision.SolidFlags & (NotSolid | Trigger)) == 0;

        if (origin == thing.Origin && turn == thing.Turn && mins == thing.Mins && maxs == thing.Maxs && solid == thing.Solid)
        {
            Rest(thing, tick);
            return;
        }

        (thing.Origin, thing.Turn, thing.Mins, thing.Maxs, thing.Solid) = (origin, turn, mins, maxs, solid);
        thing.MovingUntil = tick + Moving;
        var (min, max) = World(origin, angles, mins, maxs);

        if (!solid || !MovingWalls.Fits(min, max))
        {
            Unbox(thing);
        }
        else if (thing.Box >= 0)
        {
            walls.Move(thing.Box, min, max);
        }
        else if ((thing.Box = walls.Add(min, max)) >= 0)
        {
            boxes[thing.Address] = thing.Box;
        }
    }

    // A box the engine never stopped a line at is asked about again now and then: a cage may have been closed.
    private void Rest(Thing thing, int tick)
    {
        if (thing.Box < 0 || !walls.Asleep(thing.Box))
            thing.SleptAt = tick;
        else if (tick - thing.SleptAt > SleepTicks || tick < thing.SleptAt)
            walls.Wake(thing.Box);
    }

    // The box around the turned hull, a unit wider on every side.
    private static (Vector3 Min, Vector3 Max) World(Vector3 origin, QAngle angles, Vector3 mins, Vector3 maxs)
    {
        angles.ToDirectionVectors(out var forward, out var right, out var up);
        Vector3 x = Plain(forward), y = -Plain(right), z = Plain(up), middle = (mins + maxs) / 2, half = (maxs - mins) / 2;
        var at = origin + x * middle.X + y * middle.Y + z * middle.Z;
        var reach = Vector3.Abs(x) * half.X + Vector3.Abs(y) * half.Y + Vector3.Abs(z) * half.Z + Vector3.One;
        return (at - reach, at + reach);
    }

    private void Drop(nint address)
    {
        for (int i = Smokes.Count - 1; i >= 0; i--)
            if (Smokes[i].Address == address || !Smokes[i].IsValid)
                Smokes.RemoveAt(i);

        if (!known.Remove(address, out var thing))
            return;

        Unbox(thing);
        things.Remove(thing);
    }

    private void Unbox(Thing thing)
    {
        if (thing.Box < 0)
            return;

        walls.Remove(thing.Box);
        boxes.Remove(thing.Address);
        thing.Box = -1;
    }

    private static Vector3 Plain(Vector v) => new(v.X, v.Y, v.Z);

    /// <summary>Stops following.</summary>
    public void Dispose()
    {
        core.Event.OnEntitySpawned -= spawned;
        core.Event.OnEntityDeleted -= deleted;
        waiting.Clear();
        Smokes.Clear();
        things.Clear();
        known.Clear();
        boxes.Clear();
    }
}
