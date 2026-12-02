// Reference copy for the awh_compare harness (a fork test tool). Upstream ZusDev/CS2-AntiWallHack commit 94270dd,
// src/Models/PlayerSnapshot.cs, kept as written. Edits versus upstream: this header and the namespace line (AntiWallHack.Reference:
// PlayerVisibility, LineOfSight and PlayerSnapshot resolve to these copies, every other type to the shared original).

using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace AntiWallHack.Reference;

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
    public ulong Buttons { get; init; }
    public int Cell { get; set; } = -1;
    public int PeekCell { get; set; } = -1;
    public bool PredictionReady { get; set; }
    public Vector EyeLead { get; set; }
    public List<CEntityInstance> Entities { get; } = [];
    public bool Complete { get; set; } = true;
}
