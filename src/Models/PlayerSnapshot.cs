using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace AntiWallHack;

// One player's state for one frame. PlayerVisibility keeps one object per slot in its pool and rebuilds it with Build,
// which sets every field (a rebuilt object is indistinguishable from a new one). PlayerVisibility.players points at a
// snapshot only for slots built in the current frame and is cleared at every new frame. The pool and the owners scratch
// map also keep references across frames, but nothing reads a snapshot through them before BeginFrame has rebuilt it
// (pool) or cleared and refilled the map from players (owners), so no stale snapshot is ever read.
internal sealed class PlayerSnapshot
{
    public IPlayer Player { get; private set; } = null!;
    public CCSPlayerPawn Pawn { get; private set; } = null!;
    public Vector Origin { get; private set; }
    public Vector Eye { get; private set; }
    public Vector Mins { get; private set; }
    public Vector Maxs { get; private set; }
    public Vector Velocity { get; private set; }
    public QAngle Angles { get; private set; }
    public byte Team { get; private set; }
    // players[] index, equal to Player.PlayerID (a get-only property set once in SwiftlyS2's Player constructor).
    public int Slot { get; private set; }
    // Pawn.Index read when the snapshot was built: Entity.EntityHandle.EntityIndex of the same identity.
    public uint PawnIndex { get; private set; }
    public ulong Buttons { get; private set; }
    public int Cell { get; set; } = -1;
    public int PeekCell { get; set; } = -1;
    public bool PredictionReady { get; set; }
    public Vector EyeLead { get; set; }
    public List<CEntityInstance> Entities { get; } = [];
    public bool Complete { get; set; } = true;

    // Live() of this snapshot as last computed by PlayerVisibility, valid only while LivePass is the current pass.
    public long LivePass;
    public bool LiveValue;

    // Whether Entities holds the address of LineOfSight's world entity WorldKey, valid only while WorldPass is the
    // current pass and WorldKey is still the cached world.
    public CEntityInstance? WorldKey;
    public long WorldPass;
    public bool WorldHolds;

    // PlayerVisibility.Bundle's result for this snapshot, valid only while BundlePass is the current pass: whether it
    // may be withheld, and its entity indices (BundleIndices[0..BundleCount), one per distinct entity address).
    public long BundlePass;
    public bool BundleOk;
    public int[] BundleIndices = new int[16];
    public int BundleCount;

    public void Build(IPlayer player, CCSPlayerPawn pawn, Vector origin, Vector eye, Vector mins, Vector maxs, Vector velocity, QAngle angles, byte team, int slot, uint pawnIndex, ulong buttons)
    {
        Player = player;
        Pawn = pawn;
        Origin = origin;
        Eye = eye;
        Mins = mins;
        Maxs = maxs;
        Velocity = velocity;
        Angles = angles;
        Team = team;
        Slot = slot;
        PawnIndex = pawnIndex;
        Buttons = buttons;
        Cell = -1;
        PeekCell = -1;
        PredictionReady = false;
        EyeLead = default;
        Entities.Clear();
        Complete = true;
        LivePass = 0;
        LiveValue = false;
        WorldKey = null;
        WorldPass = 0;
        WorldHolds = false;
        BundlePass = 0;
        BundleOk = false;
        BundleCount = 0;
    }
}
