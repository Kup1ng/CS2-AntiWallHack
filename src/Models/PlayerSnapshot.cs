using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace AntiWallHack;

// One player's state for one frame. PlayerVisibility keeps one object per slot in its pool and rebuilds it with Build,
// which sets every field (a rebuilt object is indistinguishable from a new one). PlayerVisibility.players points at a
// snapshot only for slots built in the current frame and is cleared at every new frame. The pool and the owners scratch
// map also keep references across frames, but nothing reads a snapshot through them before BeginFrame has rebuilt it
// (pool) or cleared and refilled the map from players (owners), so no stale snapshot is ever read.
// Release 1.0.5 pools its snapshots the same way and calls Reset on all 64 at every new frame, on a full reset and on
// the invalidated slot; the fork calls Reset only for the last two (see PlayerVisibility.ClearPool): at a new frame a
// snapshot is either rebuilt by Build before anything reads it or left unreachable, so the extra resets change nothing.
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
    // The newer 1.0.5 build: the lead time PrepareViewer used (latency-compensated for humans), for predicted smoke samples.
    public float PredictionSeconds { get; set; }
    // Test-only (awh_compare): the NetChannel.EngineLatency PrepareViewer read for this viewer in this frame, NaN when it
    // read none (a bot, prediction off, or not prepared yet). Compare checks it against the reference's own read.
    public float EngineLatency = float.NaN;
    public Vector EyeLead { get; set; }
    public List<CEntityInstance> Entities { get; } = [];
    // False after Reset as in 1.0.5; BeginFrame always assigns it after Build, so no reader sees Build's value.
    public bool Complete { get; set; }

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
        PredictionSeconds = 0;
        EngineLatency = float.NaN;
        EyeLead = default;
        Entities.Clear();
        Complete = false;
        LivePass = 0;
        LiveValue = false;
        WorldKey = null;
        WorldPass = 0;
        WorldHolds = false;
        BundlePass = 0;
        BundleOk = false;
        BundleCount = 0;
    }
    // Release 1.0.5's PlayerSnapshot.Reset: drops the references and clears the state (Complete false). The fork's
    // pass-scoped memos are cleared too; BundleIndices keeps its array for reuse (BundleCount 0 empties it).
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
        Slot = 0;
        PawnIndex = 0;
        Buttons = 0;
        Cell = -1;
        PeekCell = -1;
        PredictionReady = false;
        PredictionSeconds = 0;
        EngineLatency = float.NaN;
        EyeLead = default;
        Complete = false;
        Entities.Clear();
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
