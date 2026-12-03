// Reference copy for the awh_compare harness (a fork test tool): ZusDev's release 1.0.5 PlayerSnapshot, whose source is
// not published, ported from the 1.0.5 release DLL decompiled with ilspycmd (settable properties for pooling, Complete
// false by default, Reset). Edits: this header and the namespace line (AntiWallHack.Reference: PlayerVisibility,
// LineOfSight and PlayerSnapshot resolve to these copies, every other type to the shared original).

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
        EyeLead = default;
        Complete = false;
        Entities.Clear();
    }
}
