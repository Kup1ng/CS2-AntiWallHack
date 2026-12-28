using System.Numerics;
using System.Runtime.CompilerServices;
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
/// is on it a few are read again on each tick, and on every tick those that moved lately and those whose shape is known and
/// may be a wall. A box in the wrong place hides nobody (see <see cref="MovingWalls"/>), it only leaves a player shown whom
/// the door hides.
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
        public ThingShape? Shape;
        public CModelState? Model;
        public Looks Looks;
        public int Changes;
        public Vector3 Origin, Turn, Mins, Maxs;
        public float Scale;
        public bool Solid;
        public int Box = -1, MovingUntil, SleptAt;
    }

    // What a thing is made of just now. A door that is shot at loses parts of itself without moving: it is given another model,
    // or parts of its model are switched off, and its health is less.
    private readonly record struct Looks(nint Model, ulong Parts, int Health);

    // A thing that has changed so often is asked about line by line instead of being learnt once more.
    private const int MostChanges = 3;

    private readonly ISwiftlyCore core;
    private readonly MovingWalls walls;
    private readonly List<Thing> things = new(512);
    private readonly Dictionary<nint, Thing> known = new(512);
    private readonly Dictionary<nint, int> boxes = new(512);
    private readonly List<CEntityInstance> waiting = new(512);
    private readonly Dictionary<(string Model, Looks Looks, float Scale, Vector3 Mins, Vector3 Maxs), ThingShape> shapes = [];
    private readonly EventDelegates.OnEntitySpawned spawned;
    private readonly EventDelegates.OnEntityDeleted deleted;
    private int next;

    /// <summary>The smoke grenades in the world, thrown or gone off.</summary>
    public List<CSmokeGrenadeProjectile> Smokes { get; } = new(32);

    /// <summary>Things followed.</summary>
    public int Count => things.Count;

    /// <summary>New ones not yet looked at.</summary>
    public int Waiting => waiting.Count;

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

    /// <summary>Looks at some of the new ones. On every tick of the game, also between two rounds, when most of them come.</summary>
    public void TakeIn(int tick)
    {
        for (int i = Math.Min(NewPerTick, waiting.Count); i > 0; i--)
        {
            var entity = waiting[^1];
            waiting.RemoveAt(waiting.Count - 1);
            Follow(entity, tick);
        }
    }

    /// <summary>Brings the boxes up to date for a tick.</summary>
    public void BeginTick(int tick)
    {
        for (int i = 0; i < things.Count; i++)
            if (things[i].MovingUntil > tick || (things[i].Box >= 0 && walls.Watched(things[i].Box)))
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
        if (!entity.IsValid || known.ContainsKey(entity.Address) || !EngineLines.Hides(entity))
            return;

        var model = (CBaseModelEntity)entity;

        if (model.Collision is not { } collision || model.CBodyComponent?.SceneNode is not { } node)
            return;

        var thing = new Thing { Entity = entity, Collision = collision, Node = node, Address = entity.Address, Scale = node.AbsScale };
        // Without a skeleton SwiftlyS2 gives an object at address 0, and reading that ends the server.
        thing.Model = model.GetSkeletonInstance() is { } skeleton && skeleton.Address != 0 ? skeleton.ModelState : null;
        thing.Looks = Look(thing);
        thing.Shape = ShapeOf(model, thing);
        known[thing.Address] = thing;
        things.Add(thing);
        Read(thing, tick);
        thing.MovingUntil = 0;
    }

    // One shape for all things of a model. A prop that plays animations moves its parts while it stands where it is, so it is
    // always asked about; the doors among them turn as a whole.
    private ThingShape? ShapeOf(CBaseModelEntity entity, Thing thing)
    {
        if (entity is CDynamicProp and not CBasePropDoor)
            return null;

        if (thing.Model?.ModelName is not { Length: > 0 } model)
            return new ThingShape();

        var key = (model, thing.Looks, thing.Scale, Plain(thing.Collision.Mins), Plain(thing.Collision.Maxs));

        if (!shapes.TryGetValue(key, out var shape))
            shapes[key] = shape = new ThingShape();

        return shape;
    }

    private static Looks Look(Thing thing)
    {
        int health = ((CBaseEntity)thing.Entity).Health;
        return thing.Model is { } model ? new(Unsafe.As<CStrongHandle<InfoForResourceTypeCModel>, nint>(ref model.Model), model.MeshGroupMask, health) : new(0, 0, health);
    }

    // What is known of a thing holds for what it was made of then.
    private void Renew(Thing thing)
    {
        if (thing.Shape == null || Look(thing) is var looks && looks == thing.Looks)
            return;

        thing.Looks = looks;
        thing.Shape = ++thing.Changes < MostChanges ? new ThingShape() : null;

        if (thing.Box >= 0)
            walls.Renew(thing.Box, thing.Shape);
    }

    private void Read(Thing thing, int tick)
    {
        Renew(thing);
        var origin = Plain(thing.Node.AbsOrigin);
        QAngle angles = thing.Node.AbsRotation;
        var turn = new Vector3(angles.Pitch, angles.Yaw, angles.Roll);
        Vector3 mins = Plain(thing.Collision.Mins), maxs = Plain(thing.Collision.Maxs);
        bool solid = EngineLines.Hides(thing.Entity) && thing.Collision.SolidType != SolidType_t.SOLID_NONE && (thing.Collision.SolidFlags & (NotSolid | Trigger)) == 0;

        if (origin == thing.Origin && turn == thing.Turn && mins == thing.Mins && maxs == thing.Maxs && solid == thing.Solid)
        {
            Rest(thing, tick);
            return;
        }

        // Another hull than the one its shape was looked up by: what is known of that one says nothing about this one.
        if (thing.Shape != null && thing.Box >= 0 && (mins != thing.Mins || maxs != thing.Maxs))
            walls.Renew(thing.Box, thing.Shape = ++thing.Changes < MostChanges ? new ThingShape() : null);

        (thing.Origin, thing.Turn, thing.Mins, thing.Maxs, thing.Solid) = (origin, turn, mins, maxs, solid);
        thing.MovingUntil = tick + Moving;
        var pose = Stands(origin, angles, mins, maxs);
        var (min, max) = pose.World();

        if (!solid || !MovingWalls.Fits(min, max))
        {
            Unbox(thing);
        }
        else if (thing.Box >= 0)
        {
            walls.Move(thing.Box, in pose);
        }
        else if ((thing.Box = walls.Add(in pose, thing.Shape)) >= 0)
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

    private static Pose Stands(Vector3 origin, QAngle angles, Vector3 mins, Vector3 maxs)
    {
        angles.ToDirectionVectors(out var forward, out var right, out var up);
        return new Pose(origin, Plain(forward), -Plain(right), Plain(up), mins, maxs);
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
