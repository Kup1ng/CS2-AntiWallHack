// Reference copy for the awh_compare harness (a fork test tool): ZusDev's 1.0.5 PlayerSnapshot, whose source is not
// published, ported from the 1.0.5 release DLL decompiled with ilspycmd (settable properties for pooling, Complete
// false by default, Reset), with the newer 1.0.5 build's PredictionSeconds (2026-12-03, its DLL decompiled the same
// way). Edits: this header and the namespace line (AntiWallHack.Reference: PlayerVisibility,
// LineOfSight and PlayerSnapshot resolve to these copies, every other type to the shared original); a test field,
// EngineLatency (NaN until LineOfSight.PrepareViewer stores its read, NaN again at Reset), which awh_compare checks
// against the fork's read.

using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace AntiWallHack.Reference;

internal sealed class PlayerSnapshot
{
    public IPlayer Player { get; set; } = null!;
    public CCSPlayerPawn Pawn { get; set; } = null!;
    public Vector Origin { get; set; }
    public Vector Eye { get; set; }
    public Vector Mins { get; set; }
    public Vector Maxs { get; set; }
    public Vector Velocity { get; set; }
    public QAngle Angles { get; set; }
    public byte Team { get; set; }
    public ulong Buttons { get; set; }
    public int Cell { get; set; } = -1;
    public int PeekCell { get; set; } = -1;
    public bool PredictionReady { get; set; }
    // The newer 1.0.5 build: the lead time PrepareViewer used (latency-compensated for humans), for predicted smoke samples.
    public float PredictionSeconds { get; set; }
    public float EngineLatency = float.NaN;
    public Vector EyeLead { get; set; }
    public List<CEntityInstance> Entities { get; } = [];
    public bool Complete { get; set; }

    public void Reset()
    {
        Player = null!;
        Pawn = null!;
        Origin = default;
        Eye = default;
        Mins = default;
        Maxs = default;
        Velocity = default;
        Angles = default;
        Team = 0;
        Buttons = 0;
        Cell = -1;
        PeekCell = -1;
        PredictionReady = false;
        PredictionSeconds = 0;
        EngineLatency = float.NaN;
        EyeLead = default;
        Complete = false;
        Entities.Clear();
    }
}
