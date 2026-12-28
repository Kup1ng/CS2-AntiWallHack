using System.Numerics;
using System.Runtime.CompilerServices;

namespace AntiWallHack.Sight;

/// <summary>One player as the engine had it this tick.</summary>
/// <param name="Origin">The feet.</param>
/// <param name="Eye">The eye.</param>
/// <param name="Mins">The collision hull's low corner, relative to the feet.</param>
/// <param name="Maxs">The collision hull's high corner, relative to the feet.</param>
/// <param name="Velocity">Units per second.</param>
/// <param name="Forward">The unit view direction.</param>
/// <param name="Yaw">The view's yaw in degrees.</param>
/// <param name="Buttons">The movement buttons held.</param>
public readonly record struct PlayerState(Vector3 Origin, Vector3 Eye, Vector3 Mins, Vector3 Maxs, Vector3 Velocity, Vector3 Forward, float Yaw, ulong Buttons);

/// <summary>The settings of the plugin that decide what is in sight.</summary>
/// <param name="Padding">BoundsPadding.</param>
/// <param name="LeadSeconds">CornerPredictionSeconds.</param>
/// <param name="LeadDistance">CornerMaxDistance.</param>
/// <param name="SideLead">Also try the target where it will soon be (new; only ever shows earlier).</param>
public readonly record struct SightSettings(float Padding = 28, float LeadSeconds = 0.2f, float LeadDistance = 48, bool SideLead = true);

/// <summary>What a tick found out about a pair.</summary>
public enum SightAnswer
{
    /// <summary>A line arrives: show the target, and keep showing it for the grace time.</summary>
    Clear,

    /// <summary>Every line ends at a wall: withhold the target once its grace time is over.</summary>
    Stopped,

    /// <summary>The tick's allowance ran out before the answer: show the target on this tick, and ask again on the next.</summary>
    Undecided,
}

/// <summary>Counts of what one tick cost.</summary>
public struct SightCounts
{
    /// <summary>Pairs asked about.</summary>
    public int Pairs;

    /// <summary>Pairs found hidden.</summary>
    public int Hidden;

    /// <summary>Walks of the tree.</summary>
    public int Walks;

    /// <summary>Remembered faces tried.</summary>
    public int Covers;

    /// <summary>Pairs left undecided because the tick's walks were used up.</summary>
    public int Undecided;
}

/// <summary>
/// Decides, from one tick's positions, whether any line from a viewer's eye (now, and where it will soon be) reaches any
/// point of a target. Stopped means that a wall stopped every single line of this very tick; nothing is carried over from
/// an earlier one but the hint which walls to try first. Whenever a line is in doubt it counts as clear.
/// </summary>
public sealed unsafe class SightField : IDisposable
{
    private readonly SightTree tree;
    private readonly MovingWalls? moving;
    private readonly SightSettings settings;
    private readonly BodyPoints points;
    private readonly PairWalls walls;
    private readonly Vector3[] eyes, leads;
    private SightCounts counts;

    /// <summary>
    /// Walks of the tree allowed in one tick; a pair that would need more is undecided. An ordinary tick of 32 players
    /// takes 250 to 950. Only when everybody is put somewhere else at once (a round starts) does nothing remembered help,
    /// and then the next ticks finish what this one began, because the walls it did find are kept.
    /// </summary>
    public int WalksAllowed { get; init; } = 1500;

    /// <summary>What this tick has cost so far.</summary>
    public SightCounts Counts => counts;

    /// <summary>Makes a field over a map's tree, which it does not own.</summary>
    public SightField(SightTree tree, int players, SightSettings settings, MovingWalls? moving = null)
    {
        this.tree = tree;
        this.settings = settings;
        this.moving = moving;
        points = new BodyPoints(players);
        walls = new PairWalls(players);
        eyes = new Vector3[players];
        leads = new Vector3[players];
    }

    /// <summary>The way a player may get soon, cut at the first wall (tests and tools).</summary>
    public Vector3 Lead(int player) => leads[player];

    /// <summary>A player's points of this tick (tests and tools).</summary>
    public BodyPoints Points => points;

    /// <summary>Starts a tick.</summary>
    public void BeginTick()
    {
        counts = default;
        points.Turn();
    }

    /// <summary>Takes in one player's state of this tick.</summary>
    public void Set(int player, in PlayerState state)
    {
        // The plugin's PrepareViewer with the tree in place of the engine's trace. A thing the tree does not know (a
        // closed door) leaves the lead longer than the engine would, which can only show more.
        var wanted = CornerPrediction.Lead(state.Velocity, state.Yaw, state.Buttons, settings.LeadSeconds, settings.LeadDistance);
        float length = wanted.Length();
        var lead = Vector3.Zero;

        if (length > 0.01f && CornerPrediction.Finite(state.Eye + wanted))
        {
            counts.Walks++;
            lead = wanted * CornerPrediction.ClipScale(length, tree.Fraction(state.Eye, state.Eye + wanted), false);
        }

        eyes[player] = state.Eye;
        leads[player] = lead;
        points.Set(player, new Body(state.Origin, state.Eye, state.Mins, state.Maxs, state.Forward, lead), settings.Padding, settings.SideLead);
    }

    /// <summary>Whether a line from the viewer to the target arrives.</summary>
    [SkipLocalsInit]
    public SightAnswer Look(int viewer, int target)
    {
        counts.Pairs++;
        float* pair = walls.Of(viewer, target);
        float* to = points.Of(target);
        int count = points.Count(target);
        int starts = leads[viewer].Length() < 1 ? 1 : 2;
        ref int clear = ref PairWalls.ClearLine(pair);

        // A player who was in sight mostly still is, along the same line.
        if (clear != 0)
        {
            int point = (clear - 1) & 127, start = (clear - 1) >> 7 & 1, turn = (clear - 1) >> 8;

            if (start < starts && points.Again(target, point, turn, out var at) && Reaches(Start(viewer, start), at, true, out _))
                return SightAnswer.Clear;

            clear = 0;
        }

        PairWalls.Fade(pair);
        PairWalls.FromEye seen;

        for (int start = 0; start < starts; start++)
        {
            var eye = Start(viewer, start);
            var left = PointSet.First(count);
            seen.Prepare(pair, eye);

            for (uint tried = 0; tried != 255;)
            {
                int place = Best(pair, tried);

                if (place < 0)
                    break;

                tried |= 1u << place;
                counts.Covers++;
                PairWalls.Worth(pair, place) += 2 * seen.Cover(place, eye, to, count, ref left);

                if (left.None)
                    break;
            }

            while (!left.None)
            {
                int point = left.Next;

                if (counts.Walks >= WalksAllowed)
                {
                    counts.Undecided++;
                    return SightAnswer.Undecided;
                }

                var end = new Vector3(to[point], to[BodyPoints.Room + point], to[2 * BodyPoints.Room + point]);

                // Behind a closed door every line of the target would have to be asked of the engine. The plugin's own
                // twelve are; of the others an eighth on each tick, and those left out do not count as clear.
                bool ask = point < BodyPoints.Plugin || ((point + points.Now) & 7) == 0;

                if (Reaches(eye, end, ask, out int face))
                {
                    clear = 1 + point + 128 * start + 256 * points.Now;
                    return SightAnswer.Clear;
                }

                left.Drop(point);

                // Stopped by something the engine moves: there is no face to remember.
                if (face < 0)
                    continue;

                int place = PairWalls.Keep(pair, tree.Wall(face));
                seen.Prepare(pair, eye);
                counts.Covers++;
                PairWalls.Worth(pair, place) = 2 + 2 * seen.Cover(place, eye, to, count, ref left);
            }
        }

        counts.Hidden++;
        return SightAnswer.Stopped;
    }

    private Vector3 Start(int viewer, int start) => start == 0 ? eyes[viewer] : eyes[viewer] + leads[viewer];

    // Whether the line arrives; when it does not, the face that stopped it (-1: not one of the map's).
    private bool Reaches(Vector3 eye, Vector3 end, bool ask, out int face)
    {
        counts.Walks++;
        face = tree.Blocker(eye, end);
        return face < 0 && (moving == null || !moving.Stop(eye, end, ask));
    }

    // The untried face with the most worth, or -1 when none has any.
    private static int Best(float* pair, uint tried)
    {
        int best = -1, most = 0;

        for (int i = 0; i < PairWalls.Places; i++)
        {
            int worth = PairWalls.Worth(pair, i);

            if (worth > most && (tried >> i & 1) == 0)
            {
                most = worth;
                best = i;
            }
        }

        return best;
    }

    /// <summary>Frees the field's own memory (not the tree).</summary>
    public void Dispose()
    {
        points.Dispose();
        walls.Dispose();
    }
}
