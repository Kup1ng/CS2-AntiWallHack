using System.Numerics;
using AntiWallHack.Sight;

namespace AntiWallHack.ThirtyTwo;

/// <summary>Random pairs of places, the fast method against the slow exact one.</summary>
public static class Compare
{
    /// <summary>
    /// Judges every line of so many random pairs with <see cref="BruteForce"/> and compares the tree's answer, then the
    /// field's hidden or shown with the brute one. A line that passes an edge within a hundredth of a unit may go either way.
    /// </summary>
    public static void Run(MapSource map, NavGraph nav, SightTree tree, int pairs, SightSettings settings, int threads)
    {
        var brute = new BruteForce(map.Triangles);
        long lines = 0, edge = 0, blocked = 0, wrongHide = 0, wrongShow = 0, hidden = 0, badHidden = 0, badShown = 0, doubtful = 0;
        var gate = new Lock();
        int next = 0;
        Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads }, worker =>
        {
            var random = new Random(9000 + worker);
            using var field = new SightField(tree, 2, settings);
            long n = 0, e = 0, b = 0, wh = 0, ws = 0, h = 0, bh = 0, bs = 0, d = 0;

            while (Interlocked.Increment(ref next) <= pairs)
            {
                PlayerState a = Stand(nav, tree, random), c = Stand(nav, tree, random);
                field.BeginTick();
                field.Set(0, in a);
                field.Set(1, in c);
                bool said = field.Look(0, 1) == SightAnswer.Stopped;
                // Again with its memory warm: the answer must not depend on what is remembered.
                bool again = field.Look(0, 1) == SightAnswer.Stopped;
                int starts = field.Lead(0).Length() < 1 ? 1 : 2;
                bool anyClear = false, anyEdge = false;

                for (int s = 0; s < starts && !anyClear; s++)
                    for (int p = 0; p < field.Points.Count(1); p++)
                    {
                        var eye = a.Eye + (s == 0 ? Vector3.Zero : field.Lead(0));
                        var to = field.Points.At(1, p);
                        var exact = brute.Judge(eye, to);
                        bool fast = tree.Blocker(eye, to) >= 0;
                        n++;
                        e += exact == Exact.Edge ? 1 : 0;
                        b += exact == Exact.Blocked ? 1 : 0;
                        wh += exact == Exact.Clear && fast ? 1 : 0;
                        ws += exact == Exact.Blocked && !fast ? 1 : 0;
                        anyEdge |= exact == Exact.Edge;

                        if (exact == Exact.Clear)
                        {
                            anyClear = true;
                            break;
                        }
                    }

                h += said ? 1 : 0;
                bh += (said || again) && anyClear ? 1 : 0;
                bs += (!said || !again) && !anyClear && !anyEdge ? 1 : 0;
                d += !anyClear && anyEdge ? 1 : 0;
            }

            lock (gate)
            {
                lines += n;
                edge += e;
                blocked += b;
                wrongHide += wh;
                wrongShow += ws;
                hidden += h;
                badHidden += bh;
                badShown += bs;
                doubtful += d;
            }
        });

        Console.WriteLine($"  {pairs} pairs, {hidden} hidden: hidden though a line is clear {badHidden}, shown though every line is stopped {badShown} ({doubtful} pairs hang on a line along an edge)");
        Console.WriteLine($"  {lines} lines against all {map.Triangles.Count} triangles: {blocked} stopped, {edge} along an edge; stopped by the tree though clear {wrongHide}, let through though stopped {wrongShow}");
    }

    private static PlayerState Stand(NavGraph nav, SightTree tree, Random random)
    {
        var (_, at) = nav.Place(random);
        float drop = tree.Fraction(at + new Vector3(0, 0, 40), at - new Vector3(0, 0, 60));
        at.Z = drop < 1 ? at.Z + 40 - 100 * drop : at.Z;
        float yaw = 360 * random.NextSingle(), way = MathF.Tau * random.NextSingle();
        var (sin, cos) = MathF.SinCos(yaw * MathF.PI / 180);
        bool low = random.Next(5) == 0;
        var velocity = random.Next(4) == 0 ? Vector3.Zero : new Vector3(MathF.Cos(way), MathF.Sin(way), 0) * 250 * random.NextSingle();
        return new PlayerState(at, at + new Vector3(0, 0, low ? 46 : 64.0625f), new Vector3(-16, -16, 0), new Vector3(16, 16, low ? 54 : 72), velocity, new Vector3(cos, sin, 0), yaw, 0);
    }
}
