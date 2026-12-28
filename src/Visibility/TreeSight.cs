using System.Numerics;
using AntiWallHack.Sight;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Players;

namespace AntiWallHack;

/// <summary>
/// The way of 1.0.6: the map's own sight tree answers for every pair on every tick, and the engine is asked only where
/// the tree cannot know. It owns everything that belongs to one tree but the tree itself, and is made anew with it.
/// Game thread only.
/// </summary>
/// <remarks>Players keep their slot as their number all through, so that nothing is searched for and nothing allocated.</remarks>
internal sealed partial class TreeSight : IDisposable
{
    private const int Slots = 64;

    // Lines a tick may ask to learn the shape of a door or a prop: of one that stands in somebody's way, of another, and of
    // any while no round is being played.
    private const int LearnNeeded = 64, LearnAhead = 16, LearnIdle = 128;

    // The eye of a player who stands, the round trip from which a connection is slow, and what it is given for that.
    private const float StandingEye = 64.0625f, SlowRoundTrip = 0.05f, FurtherSeconds = 0.1f;

    private readonly ISwiftlyCore core;
    private readonly Config settings;
    private readonly SightTree tree;
    private readonly SightField lines;
    private readonly EngineLines engine;
    private readonly MovingWalls moving;
    private readonly Things things;
    private readonly SmokeManager smoke;
    private readonly SmokeWalls smokes = new();
    private PlayerSnapshot?[] players = [];
    private int now;
    private readonly float[] delays = new float[Slots];
    private readonly bool[] delayKnown = new bool[Slots];

    /// <summary>Makes the state for a tree.</summary>
    public TreeSight(ISwiftlyCore core, Config settings, SightTree tree, SmokeManager smoke)
    {
        this.core = core;
        this.settings = settings;
        this.tree = tree;
        this.smoke = smoke;
        engine = new EngineLines(core);
        moving = new MovingWalls { Stops = Stops };
        things = new Things(core, moving);
        lines = new SightField(tree, Slots, new SightSettings(settings.BoundsPadding, settings.CornerPrediction ? settings.CornerPredictionSeconds : 0, settings.CornerMaxDistance), moving) { Smokes = settings.SmokeOcclusion ? smokes : null };

        smoke.MakeRoom();
    }

    /// <summary>What this tick has cost so far.</summary>
    public SightCounts Counts => lines.Counts;

    /// <summary>Doors, props and the like that are followed.</summary>
    public int Things => things.Count;

    /// <summary>Those of them large enough to have a box.</summary>
    public int Boxes => moving.Count;

    /// <summary>Boxes whose known shape is a wall now, those whose shape is still to be learnt, and lines spent on learning.</summary>
    public (int Walls, int Unknown, long Lines) Shapes => moving.Shapes;

    /// <summary>Takes in the players of a new tick.</summary>
    public void BeginTick(int tick, PlayerSnapshot?[] frame)
    {
        long started = Perf.Start();
        (players, now) = (frame, tick);
        FollowThings(tick, LearnNeeded, LearnAhead);
        smoke.Follow(tick, things.Smokes, smokes);
        lines.BeginTick();

        for (int slot = 0; slot < Slots; slot++)
        {
            if (frame[slot] is not { } player)
                continue;

            engine.Between(player, null);
            player.Angles.ToDirectionVectors(out var forward, out _, out _);
            lines.Set(slot, new PlayerState(Plain(player.Origin), Plain(player.Eye), Plain(player.Mins), Plain(player.Maxs), Plain(player.Velocity), Plain(forward), player.Angles.Yaw, player.Buttons, Rise(player), Delay(player)));
            var lead = lines.Lead(slot);
            player.EyeLead = new SwiftlyS2.Shared.Natives.Vector(lead.X, lead.Y, lead.Z);
        }

        Perf.Stop(PerfSection.TreeSet, started);
    }

    /// <summary>
    /// A tick of the game, before its pass if there is one: takes in new things, and while nobody is filtered (between two
    /// rounds, in warm-up) learns their shapes, so that doors hide from a round's first moment on.
    /// </summary>
    public void Idle(int tick)
    {
        things.TakeIn(tick);

        if (tick - now is 0 or 1 || (things.Waiting == 0 && moving.Shapes.Unknown == 0))
            return;

        FollowThings(tick, LearnIdle, LearnIdle);
    }

    private void FollowThings(int tick, int needed, int ahead)
    {
        engine.BeginTick();
        things.BeginTick(tick);
        moving.BeginTick();
        moving.Learn(needed, ahead);
    }

    // A ducked viewer stands up within a few ticks, over the edge it hides behind.
    private static float Rise(PlayerSnapshot player)
    {
        float rise = StandingEye - (player.Eye.Z - player.Origin.Z);
        return rise is >= 2 and < StandingEye ? rise : 0;
    }

    // The older check gives every human viewer a longer lead, by the connection's round trip. Here a slow connection gets
    // one more start instead: a tenth of a second further along. It is read anew about once a second.
    private float Delay(PlayerSnapshot player)
    {
        int slot = player.Slot;

        if (!settings.CornerPrediction)
            return 0;

        if (!delayKnown[slot] || ((now + slot) & 63) == 0)
        {
            delayKnown[slot] = true;
            float round = RoundTrip(player.Player);
            delays[slot] = float.IsFinite(round) && round > SlowRoundTrip ? FurtherSeconds : 0;
        }

        return delays[slot];
    }

    // Only of a client the plugin would filter for: one that is still connecting or already leaving may have no channel, and
    // SwiftlyS2 does not check for that. A round trip that cannot be read is an ordinary one.
    private static float RoundTrip(IPlayer player)
    {
        if (player.IsFakeClient)
            return 0;

        try
        {
            var client = player.ServerSideClient;
            return client.IsHLTV || client.DeltaTick < 0 ? 0 : client.NetChannel.EngineLatency;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>Whether the viewer has the target in sight on this tick; unknown when that could not be told.</summary>
    public DirectVisibility Check(PlayerSnapshot viewer, PlayerSnapshot target)
    {
        engine.Between(viewer, target);

        return lines.Look(viewer.Slot, target.Slot) switch
        {
            SightAnswer.Clear => DirectVisibility.Visible,
            SightAnswer.Stopped when now >= shownUntil[viewer.Slot] => DirectVisibility.Hidden,
            _ => DirectVisibility.Unknown,
        };
    }

    // The engine's word on a line that touches the box of a door or a prop.
    private Halt Stops(Vector3 from, Vector3 to)
    {
        int by = engine.Ask(from, to) switch
        {
            EngineAnswer.Clear => MovingWalls.Passed,
            EngineAnswer.Stopped => things.BoxOf(engine.By),
            _ => MovingWalls.Unsure,
        };

        return new Halt(by, engine.Inside || !float.IsFinite(engine.Fraction) ? 0 : engine.Fraction);
    }

    /// <summary>Somebody spawned, died or left: nothing remembered of this slot holds any more.</summary>
    public void Forget(int slot) => (shownUntil[slot], delayKnown[slot]) = (0, false);

    /// <summary>awh_peek: whether walls alone hide the target.</summary>
    public bool Walled(int viewer, int target) => lines.Walled(viewer, target);

    /// <summary>
    /// awh_compare: which of the older way's lines the engine lets through to a target the tree hides, and what stops it
    /// here.
    /// </summary>
    public string Explain(PlayerSnapshot viewer, PlayerSnapshot target)
    {
        engine.Between(viewer, target);
        var eye = Plain(viewer.Eye);

        for (int i = 0; i < 2 * BodyPoints.Plugin; i++)
        {
            var from = i < BodyPoints.Plugin ? eye : eye + lines.Lead(viewer.Slot);
            var to = lines.Points.At(target.Slot, i % BodyPoints.Plugin);

            if (engine.Ask(from, to) != EngineAnswer.Clear)
                continue;

            int face = tree.Blocker(from, to);
            return face < 0 ? $"line {i} from {from} to {to} is stopped by a thing" : $"line {i} from {from} to {to} is stopped at {from + tree.Fraction(from, to) * (to - from)} by wall {tree.Wall(face).A} {tree.Wall(face).B} {tree.Wall(face).C}";
        }

        return "the engine lets none of these lines through";
    }

    /// <summary>All pairs of the tick have been asked about.</summary>
    public void EndEvaluate()
    {
        Audit();
        var counts = lines.Counts;
        Perf.Count(PerfCounter.TreeWalks, counts.Walks);
        Perf.Count(PerfCounter.TreeUndecided, counts.Undecided);
        Perf.Count(PerfCounter.TreeEngine, engine.Asked);
    }

    private static Vector3 Plain(SwiftlyS2.Shared.Natives.Vector v) => new(v.X, v.Y, v.Z);

    /// <summary>Frees everything but the tree.</summary>
    public void Dispose()
    {
        things.Dispose();
        lines.Dispose();
        moving.Dispose();
    }
}
