using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.Trace;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace AntiWallHack;

internal sealed partial class LineOfSight
{
    private const int MaxTracesPerTick = 4096;
    private const float SmokeBoundsPadding = 28;
    private readonly ISwiftlyCore core;
    private readonly Config settings;
    private readonly SmokeManager smoke;
    private readonly Vector[][] samplePoints = Enumerable.Range(0, 64).Select(_ => new Vector[12]).ToArray();
    private readonly Vector[][] smokePoints = Enumerable.Range(0, 64).Select(_ => new Vector[12]).ToArray();
    private readonly bool[] samplesReady = new bool[64];
    // Encodes current/predicted pass and sample index, only ordering is cached.
    private readonly int[,] preferredSamples = new int[64, 64];

    public void Reset()
    {
        world = null;
        // Release 1.0.5: a reset also empties the trace's ignore lists (every use refills them first, so this only
        // drops the references they held).
        ignored.Clear();
        ignoredOwners.Clear();
        Array.Clear(preferredSamples);
        BeginTick();
    }

    // Typed as the parameter of ITraceManager.TraceShapeLine (in TraceParams?), so the field goes by reference instead
    // of through a ~200-byte Nullable temporary per call. ignored and ignoredOwners are its two lists (reference types, read
    // once here), so filling them never copies the struct.
    private TraceParams? trace = new TraceParams
    {
        // Visibility is blocked by solid geometry, not transparent windows,
        // player hitboxes, clip brushes, or carried equipment.
        InteractWith = MaskTrace.Solid,
        InteractExclude = MaskTrace.Player | MaskTrace.Hitbox | MaskTrace.Trigger | MaskTrace.PlayerClip | MaskTrace.NpcClip | MaskTrace.Window | MaskTrace.CarriedObject | MaskTrace.CarriedWeapon,
        ShouldHitEntity = ShouldHit
    };

    private readonly List<CEntityInstance> ignored;
    private readonly List<CEntityInstance> ignoredOwners;

    private static bool ShouldHit(CEntityInstance entity)
    {
        Perf.Count(PerfCounter.FilterCalls);
        return IsOccluder(entity);
    }

    // The world entity's wrapper, once a trace on this map hit it as an occluder. Nearly every occluded trace hits the
    // world, and testing it again each time (IsOccluder's schema reads and a scan of the ignore list, run with cold caches
    // between native traces) cost several times the trace itself: about 86% of Check in the fork's measurement of
    // 2026-12-02 with 10 viewers. SwiftlyS2 hands out one wrapper per live entity address, so a hit on the world is the
    // same object; a deleted or replaced world gives a different object and takes the full test again. Cleared by Reset.
    private CEntityInstance? world;

    // Whether this Check's ignore list holds the world's address (set once per Check, not per trace).
    private bool worldIgnored;

    // PlayerVisibility's pass (one per OnTransmit or DriveFromTick invocation), set by BeginFrame.
    public long Pass { get; set; }

    // Whether a snapshot's entities hold the world's address, computed once per snapshot per pass. The ignore list is
    // exactly viewer.Entities + target.Entities, so it holds the address iff either part does. Entities lists are only
    // written in BeginFrame, and within a pass no code re-points their wrappers (only BeginFrame's scene walk reads the
    // scene-node Owner wrappers), so each element's Address is fixed for the pass. A different world object recomputes.
    private bool HoldsWorld(PlayerSnapshot snapshot, CEntityInstance current)
    {
        if (snapshot.WorldPass != Pass || !ReferenceEquals(snapshot.WorldKey, current))
        {
            snapshot.WorldHolds = HoldsAddress(snapshot.Entities, current.Address);
            snapshot.WorldKey = current;
            snapshot.WorldPass = Pass;
        }

        return snapshot.WorldHolds;
    }

    private static bool HoldsAddress(List<CEntityInstance> entities, nint address)
    {
        for (int i = 0; i < entities.Count; i++)
        {
            if (entities[i].Address == address)
                return true;
        }

        return false;
    }

    private static bool IsOccluder(CEntityInstance entity) => entity.IsValid && entity is not CCSPlayerPawn && entity is not CCSPlayerController && entity is not CEconEntity && entity.DesignerName != "player";

    public int Traces { get; private set; }
    public int BudgetSkips { get; private set; }

    public LineOfSight(ISwiftlyCore core, Config settings)
    {
        this.core = core;
        this.settings = settings;
        smoke = new SmokeManager(core, settings);
        ignored = trace!.Value.EntitiesToIgnore;
        ignoredOwners = trace.Value.OwnersToIgnore;
    }

    public void OnSmokeExplosion(System.Numerics.Vector3 center, float time) => smoke.OnExplosion(center, time);

    public void BeginTick()
    {
        Array.Clear(samplesReady);
        smoke.BeginTick();
        Traces = 0;
        BudgetSkips = 0;
    }

    public void PrepareViewer(PlayerSnapshot viewer, VisibilityMap map)
    {
        if (viewer.PredictionReady)
        {
            return;
        }

        viewer.PredictionReady = true;
        viewer.PeekCell = viewer.Cell;

        if (!settings.CornerPrediction)
        {
            return;
        }

        // The newer 1.0.5 build: a human viewer's lead is compensated for its connection's latency, read once per viewer per
        // pass here (PredictionReady). ServerSideClient re-points one shared wrapper at this slot's client, so it is used in
        // the same expression that fetches it, before anything else can re-point it (as ClientReady does). Bots get none.
        float seconds = settings.CornerPredictionSeconds;
        float distance = settings.CornerMaxDistance;

        if (!viewer.Player.IsFakeClient && seconds > 0 && distance > 0)
        {
            float latency = viewer.Player.ServerSideClient.NetChannel.EngineLatency;
            viewer.EngineLatency = latency;
            (seconds, distance) = CornerPrediction.Compensate(seconds, distance, latency);
        }

        viewer.PredictionSeconds = seconds;
        var velocity = viewer.Velocity;
        var requested = CornerPrediction.Lead(new(velocity.X, velocity.Y, velocity.Z), viewer.Angles.Yaw, viewer.Buttons, seconds, distance);
        float length = requested.Length();

        if (length <= 0.01f || Traces >= MaxTracesPerTick)
        {
            return;
        }

        ignored.Clear();
        ignored.AddRange(viewer.Entities);
        ignoredOwners.Clear();
        ignoredOwners.Add(viewer.Pawn);
        var wanted = new Vector(requested.X, requested.Y, requested.Z);
        var endpoint = viewer.Eye + wanted;

        if (!CornerPrediction.Finite(new(endpoint.X, endpoint.Y, endpoint.Z)))
        {
            return;
        }

        Traces++;
        long traced = Perf.Start();
        var hit = core.Trace.TraceShapeLine(viewer.Eye, endpoint, trace);
        Perf.Stop(PerfSection.Trace, traced);
        viewer.EyeLead = wanted * CornerPrediction.ClipScale(length, hit.Fraction, hit.StartInSolid);

        if (viewer.Cell >= 0)
        {
            var predicted = viewer.Origin + viewer.EyeLead;
            viewer.PeekCell = map.Cell(new(predicted.X, predicted.Y, predicted.Z));
        }
    }

    public DirectVisibility Check(PlayerSnapshot viewer, PlayerSnapshot target, VisibilityMap map)
    {
        long prepared = Perf.Start();
        PrepareViewer(viewer, map);
        Perf.Stop(PerfSection.Prepare, prepared);

        if (map.Blocked(viewer.Cell, viewer.PeekCell, target.Cell))
        {
            Perf.Count(PerfCounter.VisBlocked);
            return DirectVisibility.Hidden;
        }

        long ignoring = Perf.Start();
        ignored.Clear();

        ignored.AddRange(viewer.Entities);
        ignored.AddRange(target.Entities);

        ignoredOwners.Clear();
        
        ignoredOwners.Add(viewer.Pawn);
        ignoredOwners.Add(target.Pawn);
        Perf.Stop(PerfSection.Ignore, ignoring);
        Perf.Count(PerfCounter.IgnoreLength, ignored.Count);
        // The newer 1.0.5 build rebuilds a HashSet of the ignore list's addresses after the smoke check and asks it per hit
        // (IgnoredEntityAddresses). Nothing between here and a hit changes the list or its wrappers' addresses, so "the set
        // holds the address" equals "the list holds the address", which HoldsAddress and the world verdict answer.
        worldIgnored = world != null && (HoldsWorld(viewer, world) || HoldsWorld(target, world));

        int viewerSlot = viewer.Slot;
        int targetSlot = target.Slot;

        if (!samplesReady[targetSlot])
        {
            BuildSamples(target);
        }

        var points = samplePoints[targetSlot];

        var eyeLead = viewer.EyeLead;

        int sampleCount = eyeLead.Length() < 1 ? 12 : 24;
        int preferred = preferredSamples[viewerSlot, targetSlot];

        if (preferred >= sampleCount)
        {
            preferred %= 12;
        }

        long smoked = Perf.Start();
        bool smokeHidden = IsSmokeHidden(viewer, targetSlot, eyeLead, sampleCount, preferred);
        Perf.Stop(PerfSection.Smoke, smoked);

        if (smokeHidden)
        {
            return DirectVisibility.Hidden;
        }

        for (int order = 0; order < sampleCount; order++)
        {
            int sampleIndex = VisibilityRules.OrderedSample(order, preferred);
            bool predicted = sampleIndex >= 12;

            if (Traces >= MaxTracesPerTick)
            {
                BudgetSkips++;
                return DirectVisibility.Unknown;
            }

            Traces++;
            var start = viewer.Eye + (predicted ? eyeLead : new Vector());
            var end = points[sampleIndex % 12];

            if (!CornerPrediction.Finite(new(start.X, start.Y, start.Z)) || !CornerPrediction.Finite(new(end.X, end.Y, end.Z)))
            {
                return DirectVisibility.Unknown;
            }

            long traced = Perf.Start();
            var hit = core.Trace.TraceShapeLine(start, end, trace);
            Perf.Stop(PerfSection.Trace, traced);

            if (!VisibilityRules.IsOccluded(hit.Fraction, hit.StartInSolid))
            {
                bool clear = !hit.StartInSolid && float.IsFinite(hit.Fraction) && hit.Fraction >= 0.99f && hit.Fraction <= 1;

                if (!clear)
                {
                    return DirectVisibility.Unknown;
                }

                preferredSamples[viewerSlot, targetSlot] = sampleIndex;

                return DirectVisibility.Visible;
            }

            long tested = Perf.Start();
            bool unknownHit = false;
            if (hit.Entity is { } entity)
            {
                Perf.Count(PerfCounter.HitTests);

                if (world != null && ReferenceEquals(entity, world))
                {
                    // The world entity: an occluder, ignored only if this check's ignore list holds its address.
                    Perf.Count(PerfCounter.WorldHits);
                    unknownHit = worldIgnored;
                }
                else
                {
                    long occ = Perf.Start();
                    bool occluder = IsOccluder(entity);
                    Perf.Stop(PerfSection.Occluder, occ);

                    if (!occluder)
                    {
                        unknownHit = true;
                    }
                    else
                    {
                        long scan = Perf.Start();
                        unknownHit = HoldsAddress(ignored, entity.Address);
                        Perf.Stop(PerfSection.IgnoreScan, scan);

                        // A world not seen yet, or one SwiftlyS2 re-registered under a new wrapper, is cached here.
                        if (!unknownHit && entity.Index == 0)
                        {
                            world = entity;
                            worldIgnored = false;
                        }
                    }
                }
            }
            Perf.Stop(PerfSection.HitEntity, tested);

            if (unknownHit)
            {
                return DirectVisibility.Unknown;
            }
        }

        return DirectVisibility.Hidden;
    }

    private bool IsSmokeHidden(PlayerSnapshot viewer, int targetSlot, Vector eyeLead, int sampleCount, int preferred)
    {
        for (int order = 0; order < sampleCount; order++)
        {
            int index = VisibilityRules.OrderedSample(order, preferred);
            bool predicted = index >= 12;
            var start = viewer.Eye + (predicted ? eyeLead : new Vector());
            var end = smokePoints[targetSlot][index % 12];

            if (!smoke.IsBlocked(new(start.X, start.Y, start.Z), new(end.X, end.Y, end.Z), predicted ? viewer.PredictionSeconds : 0))
            {
                return false;
            }
        }

        return true;
    }

    private void BuildSamples(PlayerSnapshot target)
    {
        target.Angles.ToDirectionVectors(out var forward, out _, out _);
        FillSamples(target, forward, settings.BoundsPadding, samplePoints[target.Slot]);
        FillSamples(target, forward, SmokeBoundsPadding, smokePoints[target.Slot]);
        samplesReady[target.Slot] = true;
    }

    private static void FillSamples(PlayerSnapshot target, Vector forward, float padding, Vector[] points)
    {
        Vector lo = target.Mins - new Vector(padding, padding, 0);
        // The newer 1.0.5 build pads at most 8 units above the head (both sample sets).
        Vector hi = target.Maxs + new Vector(padding, padding, Math.Min(padding, 8f));
        points[0] = target.Eye;
        points[1] = target.Origin + (lo + hi) * 0.5f;

        for (int i = 0; i < 8; i++)
        {
            points[i + 2] = target.Origin + new Vector((i & 1) == 0 ? lo.X : hi.X, (i & 2) == 0 ? lo.Y : hi.Y, (i & 4) == 0 ? lo.Z + 4 : hi.Z);
        }
        
        points[10] = target.Eye + forward * 64;
        points[11] = target.Origin + new Vector(0, 0, 32) + forward * 40;
    }
}
