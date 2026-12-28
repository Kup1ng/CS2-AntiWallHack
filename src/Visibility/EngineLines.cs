using System.Numerics;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.SchemaDefinitions;
using SwiftlyS2.Shared.Trace;
using Vector = SwiftlyS2.Shared.Natives.Vector;

namespace AntiWallHack;

/// <summary>What the engine says about a line.</summary>
internal enum EngineAnswer
{
    /// <summary>It arrives.</summary>
    Clear,

    /// <summary>Something that hides a player stops it.</summary>
    Stopped,

    /// <summary>It starts inside something, or ends at a thing that is no wall: in doubt the player is shown.</summary>
    Unsure,
}

/// <summary>
/// The engine's own line of sight between two players, by the rule of the older check (LineOfSight): the same mask, the
/// same filter, and nothing the two carry. Used for lines that touch a door or a prop, and by the live audit.
/// </summary>
internal sealed class EngineLines
{
    private readonly ISwiftlyCore core;
    private readonly List<CEntityInstance> ignored, owners;
    private PlayerSnapshot? viewer, target;
    private bool ready;

    // Typed as the parameter of TraceShapeLine, so that the struct is not copied for every call.
    private TraceParams? trace = new TraceParams
    {
        InteractWith = MaskTrace.Solid,
        InteractExclude = MaskTrace.Player | MaskTrace.Hitbox | MaskTrace.Trigger | MaskTrace.PlayerClip | MaskTrace.NpcClip | MaskTrace.Window | MaskTrace.CarriedObject | MaskTrace.CarriedWeapon,
        ShouldHitEntity = LineOfSight.PeekOccludes
    };

    /// <summary>Lines asked since <see cref="BeginTick"/>.</summary>
    public int Asked { get; private set; }

    /// <summary>What stopped the last line; null when it was the map or nothing.</summary>
    public CEntityInstance? By { get; private set; }

    /// <summary>How far the last line got, 0 to 1.</summary>
    public float Fraction { get; private set; }

    /// <summary>Whether the last line started inside something.</summary>
    public bool Inside { get; private set; }

    /// <summary>Makes the engine's side of the check.</summary>
    public EngineLines(ISwiftlyCore core)
    {
        this.core = core;
        ignored = trace!.Value.EntitiesToIgnore;
        owners = trace.Value.OwnersToIgnore;
    }

    /// <summary>Starts a tick.</summary>
    public void BeginTick()
    {
        Asked = 0;
        Between(null, null);
    }

    /// <summary>The next lines are between these two (either may be missing). What they carry is only gathered when a line is asked.</summary>
    public void Between(PlayerSnapshot? from, PlayerSnapshot? to) => (viewer, target, ready) = (from, to, false);

    /// <summary>Asks the engine about one line.</summary>
    public EngineAnswer Ask(Vector3 from, Vector3 to)
    {
        if (!ready)
            Gather();

        Asked++;
        long started = Perf.Start();
        var hit = core.Trace.TraceShapeLine(new Vector(from.X, from.Y, from.Z), new Vector(to.X, to.Y, to.Z), trace);
        Perf.Stop(PerfSection.Trace, started);
        (By, Fraction, Inside) = (null, hit.Fraction, hit.StartInSolid);

        if (hit.StartInSolid || !float.IsFinite(hit.Fraction) || hit.Fraction <= 0)
            return EngineAnswer.Unsure;

        if (hit.Fraction >= 0.99f)
            return EngineAnswer.Clear;

        if (hit.Entity is not { } entity)
            return EngineAnswer.Stopped;

        By = entity;

        if (!LineOfSight.PeekOccludes(entity))
            return EngineAnswer.Unsure;

        nint address = entity.Address;

        foreach (var own in ignored)
            if (own.Address == address)
                return EngineAnswer.Unsure;

        return EngineAnswer.Stopped;
    }

    private void Gather()
    {
        ignored.Clear();
        owners.Clear();
        ready = true;
        Add(viewer);
        Add(target);
    }

    private void Add(PlayerSnapshot? player)
    {
        if (player == null)
            return;

        ignored.AddRange(player.Entities);
        owners.Add(player.Pawn);
    }
}
