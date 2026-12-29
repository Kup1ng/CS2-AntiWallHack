// Reference copy for the awh_compare harness (a fork test tool): ZusDev's LineOfSight of the author's newer 1.0.5 build
// (2026-12-03, given to the owner; no source is published for either 1.0.5 build). This is upstream commit 94270dd's
// src/Managers/LineOfSight.cs (the 1.0.4 release DLL decompiles to the same code) with the 1.0.5 release's one change,
// Reset emptying the trace's ignore lists, and the newer build's changes (latency compensation of a human viewer's lead,
// PredictionSeconds for predicted smoke samples, at most 8 units of padding above the head, the ignore list's addresses
// in a HashSet), checked against both DLLs decompiled with ilspycmd. Other edits: this header and the namespace line
// (AntiWallHack.Reference: PlayerVisibility, LineOfSight, PlayerSnapshot and IgnoredEntityAddresses resolve to these
// copies, every other type to the shared original); in PrepareViewer, the EngineLatency read goes through a local that is
// also stored in the test field viewer.EngineLatency (Compensate gets the same value), so awh_compare can check that
// both pipelines read the same latency; and the wall samples take Config.TablePadding, as the fork's do since 1.0.7
// (that is BoundsPadding up to 38; upstream takes it at any value).

using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.Trace;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace AntiWallHack.Reference;

internal sealed class LineOfSight
{
    private const int MaxTracesPerTick = 4096;
    private const float SmokeBoundsPadding = 28;
    private readonly ISwiftlyCore core;
    private readonly Config settings;
    private readonly SmokeManager smoke;
    private readonly IgnoredEntityAddresses ignoredAddresses = new();
    private readonly Vector[][] samplePoints = Enumerable.Range(0, 64).Select(_ => new Vector[12]).ToArray();
    private readonly Vector[][] smokePoints = Enumerable.Range(0, 64).Select(_ => new Vector[12]).ToArray();
    private readonly bool[] samplesReady = new bool[64];
    // Encodes current/predicted pass and sample index, only ordering is cached.
    private readonly int[,] preferredSamples = new int[64, 64];

    public void Reset()
    {
        trace.EntitiesToIgnore.Clear();
        trace.OwnersToIgnore.Clear();
        Array.Clear(preferredSamples);
        BeginTick();
    }

    private TraceParams trace = new()
    {
        // Visibility is blocked by solid geometry, not transparent windows,
        // player hitboxes, clip brushes, or carried equipment.
        InteractWith = MaskTrace.Solid,
        InteractExclude = MaskTrace.Player | MaskTrace.Hitbox | MaskTrace.Trigger | MaskTrace.PlayerClip | MaskTrace.NpcClip | MaskTrace.Window | MaskTrace.CarriedObject | MaskTrace.CarriedWeapon,
        ShouldHitEntity = IsOccluder
    };

    private static bool IsOccluder(CEntityInstance entity) => entity.IsValid && entity is not CCSPlayerPawn && entity is not CCSPlayerController && entity is not CEconEntity && entity.DesignerName != "player";

    public int Traces { get; private set; }
    public int BudgetSkips { get; private set; }

    public LineOfSight(ISwiftlyCore core, Config settings)
    {
        this.core = core;
        this.settings = settings;
        smoke = new SmokeManager(core, settings);
    }

    public void OnSmokeExplosion(System.Numerics.Vector3 center, float time) => smoke.OnExplosion(center, time);

    public void BeginTick()
    {
        ignoredAddresses.Clear();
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

        trace.EntitiesToIgnore.Clear();
        trace.EntitiesToIgnore.AddRange(viewer.Entities);
        ignoredAddresses.Clear();
        trace.OwnersToIgnore.Clear();
        trace.OwnersToIgnore.Add(viewer.Pawn);
        var wanted = new Vector(requested.X, requested.Y, requested.Z);
        var endpoint = viewer.Eye + wanted;

        if (!CornerPrediction.Finite(new(endpoint.X, endpoint.Y, endpoint.Z)))
        {
            return;
        }

        Traces++;
        var hit = core.Trace.TraceShapeLine(viewer.Eye, endpoint, trace);
        viewer.EyeLead = wanted * CornerPrediction.ClipScale(length, hit.Fraction, hit.StartInSolid);

        if (viewer.Cell >= 0)
        {
            var predicted = viewer.Origin + viewer.EyeLead;
            viewer.PeekCell = map.Cell(new(predicted.X, predicted.Y, predicted.Z));
        }
    }

    public DirectVisibility Check(PlayerSnapshot viewer, PlayerSnapshot target, VisibilityMap map)
    {
        PrepareViewer(viewer, map);

        if (map.Blocked(viewer.Cell, viewer.PeekCell, target.Cell))
        {
            return DirectVisibility.Hidden;
        }

        trace.EntitiesToIgnore.Clear();
        ignoredAddresses.Clear();

        trace.EntitiesToIgnore.AddRange(viewer.Entities);
        trace.EntitiesToIgnore.AddRange(target.Entities);

        trace.OwnersToIgnore.Clear();
        
        trace.OwnersToIgnore.Add(viewer.Pawn);
        trace.OwnersToIgnore.Add(target.Pawn);

        int viewerSlot = viewer.Player.PlayerID;
        int targetSlot = target.Player.PlayerID;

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

        if (IsSmokeHidden(viewer, targetSlot, eyeLead, sampleCount, preferred))
        {
            return DirectVisibility.Hidden;
        }

        ignoredAddresses.Rebuild(trace.EntitiesToIgnore);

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

            var hit = core.Trace.TraceShapeLine(start, end, trace);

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

            if (hit.Entity is { } entity && (!IsOccluder(entity) || ignoredAddresses.Contains(entity.Address)))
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
        FillSamples(target, forward, settings.TablePadding, samplePoints[target.Player.PlayerID]);
        FillSamples(target, forward, SmokeBoundsPadding, smokePoints[target.Player.PlayerID]);
        samplesReady[target.Player.PlayerID] = true;
    }

    private static void FillSamples(PlayerSnapshot target, Vector forward, float padding, Vector[] points)
    {
        Vector lo = target.Mins - new Vector(padding, padding, 0);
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
