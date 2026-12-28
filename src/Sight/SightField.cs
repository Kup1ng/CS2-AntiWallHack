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

    /// <summary>The tick's allowance ran out before the answer: to be treated as clear, because in doubt a target is shown.</summary>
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

    /// <summary>Pairs hidden by smoke alone.</summary>
    public int InSmoke;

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
    private readonly Vector3[] eyes, leads, places;

    // Units a player may move in one tick before it counts as put somewhere else (3,500 a second allow 55).
    private const float Jump = 128;
    private SightCounts counts;
    private (int Viewer, int Target) recent;

    // For the live audit: of each viewer's targets hidden by walls on this tick one at random, and how many there were.
    private readonly (int Target, int Of)[] stopped;
    private uint dice = 2463534242;

    /// <summary>
    /// Walks of the tree allowed in one tick; a pair that would need more is undecided. An ordinary tick of 32 players
    /// all against all takes 300 to 1,650, by the map. Only when everybody is put somewhere else at once (a round
    /// starts) does nothing remembered help, and then the next ticks finish what this one began, because the walls it
    /// did find are kept.
    /// </summary>
    public int WalksAllowed { get; init; } = 3000;

    /// <summary>This tick's smokes; null when smoke hides nobody. The owner of the field fills it.</summary>
    internal SmokeWalls? Smokes { get; init; }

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
        places = new Vector3[players];
        stopped = new (int, int)[players];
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
        Array.Clear(stopped);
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

        // Further than any run in one tick: nothing this player's pairs remember is of use any more.
        if (!(Vector3.DistanceSquared(state.Origin, places[player]) < Jump * Jump))
            walls.Forget(player);

        places[player] = state.Origin;
        points.Set(player, new Body(state.Origin, state.Eye, state.Mins, state.Maxs, state.Forward, lead), settings.Padding, settings.SideLead);
    }

    /// <summary>Whether a line from the viewer to the target arrives.</summary>
    [SkipLocalsInit]
    public SightAnswer Look(int viewer, int target)
    {
        counts.Pairs++;
        float* pair = walls.Of(walls.Number(viewer, target));
        float* to = points.Of(target);
        int count = points.Count(target);
        int starts = leads[viewer].Length() < 1 ? 1 : 2;
        ref int clear = ref PairWalls.ClearLine(pair);

        // A player who was in sight mostly still is, along the same line.
        if (clear != 0)
        {
            int point = (clear - 1) & 127, start = (clear - 1) >> 7 & 1, turn = (clear - 1) >> 8;

            if (start < starts && points.Again(target, point, turn, out var at) && Reaches(Start(viewer, start), at, true, out _))
                return PastSmoke(viewer, target, pair);

            clear = 0;
        }

        // A pair nothing is known about (one of the two was put somewhere else) starts with the walls of the pair that was
        // hidden just before it when that one is close by: a team starts a round side by side.
        if (PairWalls.Blank(pair) && Near(recent.Viewer, viewer) && Near(recent.Target, target))
            PairWalls.Copy(walls.Of(walls.Number(recent.Viewer, recent.Target)), pair);

        PairWalls.Fade(pair);
        PairWalls.FromEye* seen = stackalloc PairWalls.FromEye[PairWalls.Places / 8];
        int* order = stackalloc int[PairWalls.Places];

        for (int start = 0; start < starts; start++)
        {
            var eye = Start(viewer, start);
            var left = PointSet.First(count);
            uint prepared = 0;
            PairWalls.CopyWorths(pair, order);

            while (PairWalls.Best(order) is var place && place >= 0)
            {
                order[place] = 0;
                counts.Covers++;
                int group = place >> 3;

                if ((prepared >> group & 1) == 0)
                {
                    seen[group].Prepare(pair, group, eye);
                    prepared |= 1u << group;
                }

                PairWalls.Worth(pair, place) += 2 * seen[group].Cover(place & 7, eye, to, count, ref left);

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
                    return PastSmoke(viewer, target, pair);
                }

                left.Drop(point);

                // Stopped by something the engine moves: there is no face to remember.
                if (face < 0)
                    continue;

                int place = PairWalls.Keep(pair, tree.Wall(face));
                seen[place >> 3].Prepare(pair, place >> 3, eye);
                counts.Covers++;
                PairWalls.Worth(pair, place) = 2 + 2 * seen[place >> 3].Cover(place & 7, eye, to, count, ref left);
            }
        }

        recent = (viewer, target);
        counts.Hidden++;

        if (Roll(++stopped[viewer].Of) == 0)
            stopped[viewer].Target = target;

        return SightAnswer.Stopped;
    }

    /// <summary>
    /// One line at random of those that hid a target of this viewer on this tick, for the live audit: the tree says that
    /// <paramref name="face"/> stops it. False when the viewer has no such target or a moving thing stops the line.
    /// </summary>
    public bool Sample(int viewer, out int target, out Vector3 from, out Vector3 to, out int face)
    {
        (target, face) = (stopped[viewer].Target, -1);
        (from, to) = (default, default);

        if (stopped[viewer].Of == 0)
            return false;

        from = Start(viewer, leads[viewer].Length() < 1 ? 0 : Roll(2));
        to = points.At(target, Roll(points.Count(target)));
        face = tree.Blocker(from, to);
        return face >= 0;
    }

    /// <summary>Whether walls and things alone stop every line of a pair (diagnostics; costs a walk for every line).</summary>
    public bool Walled(int viewer, int target)
    {
        for (int start = 0; start < (leads[viewer].Length() < 1 ? 1 : 2); start++)
            for (int point = 0; point < points.Count(target); point++)
                if (tree.Blocker(Start(viewer, start), points.At(target, point)) < 0)
                    return false;

        return true;
    }

    // A small random number below the given one (xorshift); nothing depends on it but which line is looked at.
    private int Roll(int below)
    {
        dice ^= dice << 13;
        dice ^= dice >> 17;
        dice ^= dice << 5;
        return (int)(dice % (uint)below);
    }

    // The walls leave a line clear. As in the plugin, smoke hides the target only when it stops every line by itself. It is
    // asked last here and first there, which gives the same answer, and most pairs never get this far.
    private SightAnswer PastSmoke(int viewer, int target, float* pair)
    {
        if (Smokes == null || !Smokes.Hides(eyes[viewer], leads[viewer], settings.LeadSeconds, points.Of(target), points.Count(target), ref PairWalls.SmokeLine(pair)))
            return SightAnswer.Clear;

        counts.InSmoke++;
        return SightAnswer.Stopped;
    }

    private bool Near(int one, int other) => Vector3.DistanceSquared(places[one], places[other]) < 400 * 400;

    private Vector3 Start(int viewer, int start) => start == 0 ? eyes[viewer] : eyes[viewer] + leads[viewer];

    // Whether the line arrives; when it does not, the face that stopped it (-1: not one of the map's).
    private bool Reaches(Vector3 eye, Vector3 end, bool ask, out int face)
    {
        counts.Walks++;
        face = tree.Blocker(eye, end);
        return face < 0 && (moving == null || !moving.Stop(eye, end, ask));
    }

    /// <summary>Frees the field's own memory (not the tree).</summary>
    public void Dispose()
    {
        points.Dispose();
        walls.Dispose();
    }
}
