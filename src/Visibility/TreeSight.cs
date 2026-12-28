using System.Numerics;
using AntiWallHack.Sight;
using SwiftlyS2.Shared;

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

    private readonly ISwiftlyCore core;
    private readonly Config settings;
    private readonly SightTree tree;
    private readonly SightField lines;
    private PlayerSnapshot?[] players = [];

    /// <summary>Makes the state for a tree.</summary>
    public TreeSight(ISwiftlyCore core, Config settings, SightTree tree)
    {
        this.core = core;
        this.settings = settings;
        this.tree = tree;
        lines = new SightField(tree, Slots, new SightSettings(settings.BoundsPadding, settings.CornerPrediction ? settings.CornerPredictionSeconds : 0, settings.CornerMaxDistance));
    }

    /// <summary>What this tick has cost so far.</summary>
    public SightCounts Counts => lines.Counts;

    /// <summary>Takes in the players of a new tick.</summary>
    public void BeginTick(int tick, PlayerSnapshot?[] frame)
    {
        long started = Perf.Start();
        players = frame;
        lines.BeginTick();

        for (int slot = 0; slot < Slots; slot++)
        {
            if (frame[slot] is not { } player)
                continue;

            player.Angles.ToDirectionVectors(out var forward, out _, out _);
            lines.Set(slot, new PlayerState(Plain(player.Origin), Plain(player.Eye), Plain(player.Mins), Plain(player.Maxs), Plain(player.Velocity), Plain(forward), player.Angles.Yaw, player.Buttons));
            var lead = lines.Lead(slot);
            player.EyeLead = new SwiftlyS2.Shared.Natives.Vector(lead.X, lead.Y, lead.Z);
        }

        Perf.Stop(PerfSection.TreeSet, started);
    }

    /// <summary>Whether the viewer has the target in sight on this tick; unknown when that could not be told.</summary>
    public DirectVisibility Check(PlayerSnapshot viewer, PlayerSnapshot target) => lines.Look(viewer.Slot, target.Slot) switch
    {
        SightAnswer.Clear => DirectVisibility.Visible,
        SightAnswer.Stopped => DirectVisibility.Hidden,
        _ => DirectVisibility.Unknown,
    };

    /// <summary>awh_peek: whether walls alone hide the target.</summary>
    public bool Walled(int viewer, int target) => lines.Walled(viewer, target);

    /// <summary>All pairs of the tick have been asked about.</summary>
    public void EndEvaluate()
    {
        var counts = lines.Counts;
        Perf.Count(PerfCounter.TreeWalks, counts.Walks);
        Perf.Count(PerfCounter.TreeUndecided, counts.Undecided);
    }

    private static Vector3 Plain(SwiftlyS2.Shared.Natives.Vector v) => new(v.X, v.Y, v.Z);

    /// <summary>Frees everything but the tree.</summary>
    public void Dispose() => lines.Dispose();
}
