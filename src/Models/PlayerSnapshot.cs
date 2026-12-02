using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace AntiWallHack;

internal sealed class PlayerSnapshot
{
    public required IPlayer Player { get; init; }
    public required CCSPlayerPawn Pawn { get; init; }
    public required Vector Origin { get; init; }
    public required Vector Eye { get; init; }
    public required Vector Mins { get; init; }
    public required Vector Maxs { get; init; }
    public required Vector Velocity { get; init; }
    public required QAngle Angles { get; init; }
    public required byte Team { get; init; }
    // players[] index, equal to Player.PlayerID (a get-only property set once in SwiftlyS2's Player constructor).
    public required int Slot { get; init; }
    // Pawn.Index read when the snapshot was built: Entity.EntityHandle.EntityIndex of the same identity.
    public required uint PawnIndex { get; init; }
    public ulong Buttons { get; init; }
    public int Cell { get; set; } = -1;
    public int PeekCell { get; set; } = -1;
    public bool PredictionReady { get; set; }
    public Vector EyeLead { get; set; }
    public List<CEntityInstance> Entities { get; } = [];
    public bool Complete { get; set; } = true;

    // Live() of this snapshot as last computed by PlayerVisibility, valid only while LivePass is the current pass.
    public long LivePass;
    public bool LiveValue;
}
