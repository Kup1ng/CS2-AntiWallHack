using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace AntiWallHack.Sight;

/// <summary>Up to 128 points of one player, one bit each.</summary>
public struct PointSet
{
    /// <summary>Points 0 to 63.</summary>
    public ulong Low;

    /// <summary>Points 64 to 127.</summary>
    public ulong High;

    /// <summary>The first <paramref name="count"/> points (at most 128).</summary>
    public static PointSet First(int count) => new()
    {
        Low = count >= 64 ? ulong.MaxValue : (1UL << count) - 1,
        High = count >= 128 ? ulong.MaxValue : count > 64 ? (1UL << (count - 64)) - 1 : 0,
    };

    /// <summary>Whether no point is left.</summary>
    public readonly bool None => (Low | High) == 0;

    /// <summary>The lowest point left.</summary>
    public readonly int Next => Low != 0 ? BitOperations.TrailingZeroCount(Low) : 64 + BitOperations.TrailingZeroCount(High);

    /// <summary>Whether a point is left.</summary>
    public readonly bool Has(int point) => ((point < 64 ? Low >> point : High >> (point - 64)) & 1) != 0;

    /// <summary>Takes a point out.</summary>
    public void Drop(int point)
    {
        if (point < 64)
            Low &= ~(1UL << point);
        else
            High &= ~(1UL << (point - 64));
    }
}

/// <summary>
/// The faces that hid each target from each viewer when they were last asked about. Walls do not move and players move a
/// few units a tick, so the same few faces almost always hide the same player again, and trying them against all points
/// at once costs far less than one walk of the tree. A remembered face is only ever a guess about where to look first:
/// every line is tried against it afresh, from this tick's positions, so nothing here can keep a player hidden.
/// </summary>
public sealed unsafe class PairWalls : IDisposable
{
    /// <summary>
    /// Faces remembered for a pair, a whole number of eights. Eight do on maps with plain walls; where walls are made of
    /// many small pieces (de_cache) sixteen halve the walks, and more gain nothing.
    /// </summary>
    public const int Places = 16;

    // A group: corner[4] x axis[3] x face[8] floats and each face's worth. A pair: its groups, and the line that was
    // clear last time.
    private const int CornerFloats = 96, Group = 104, ClearAt = Places / 8 * Group, Stride = (ClearAt + 16) / 16 * 16;

    private readonly float* store;
    private readonly int players;

    /// <summary>Makes room for every ordered pair of so many players.</summary>
    public PairWalls(int players)
    {
        this.players = players;
        store = (float*)NativeMemory.AlignedAlloc((nuint)(players * players) * Stride * 4, 64);
        Clear();
    }

    /// <summary>Forgets everything (a new map).</summary>
    public void Clear() => NativeMemory.Clear(store, (nuint)(players * players) * Stride * 4);

    /// <summary>The number of an ordered pair.</summary>
    public int Number(int viewer, int target) => viewer * players + target;

    /// <summary>A pair's memory.</summary>
    public float* Of(int pair) => store + (long)pair * Stride;

    /// <summary>Whether no face of a pair is worth trying.</summary>
    public static bool Blank(float* pair)
    {
        int* worths = stackalloc int[Places];
        CopyWorths(pair, worths);
        return Best(worths) < 0;
    }

    /// <summary>Gives a pair the faces another one remembers, but not its clear line.</summary>
    public static void Copy(float* from, float* to) => new ReadOnlySpan<float>(from, ClearAt).CopyTo(new Span<float>(to, ClearAt));

    /// <summary>Makes every face that pairs with this player remember worthless, and those pairs new.</summary>
    public void Forget(int player)
    {
        for (int other = 0; other < players; other++)
        {
            Forget(Of(Number(player, other)));
            Forget(Of(Number(other, player)));
        }
    }

    private static void Forget(float* pair)
    {
        for (int group = 0; group < Places / 8; group++)
            Vector256<int>.Zero.StoreAligned((int*)(pair + group * Group + CornerFloats));

        Settled(pair) = 0;
    }

    /// <summary>Remembers a face for a pair, in place of the one that was of least use, and answers its place.</summary>
    public static int Keep(float* pair, in FaceList.Face face)
    {
        int place = 0;

        for (int i = 1; i < Places; i++)
        {
            if (Worth(pair, i) < Worth(pair, place))
                place = i;
        }

        Put(pair, place, 0, face.A);
        Put(pair, place, 1, face.B);
        Put(pair, place, 2, face.C);
        Put(pair, place, 3, face.D);
        return place;
    }

    private static void Put(float* pair, int place, int corner, Vector3 v)
    {
        pair += place / 8 * Group;
        place %= 8;
        pair[corner * 24 + place] = v.X;
        pair[corner * 24 + 8 + place] = v.Y;
        pair[corner * 24 + 16 + place] = v.Z;
    }

    /// <summary>What a face was worth the last time (the points it covered); the least worthy is replaced first.</summary>
    public static ref int Worth(float* pair, int place) => ref ((int*)(pair + (place >> 3) * Group + CornerFloats))[place & 7];

    /// <summary>Copies the worths of all faces, to be crossed out one by one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void CopyWorths(float* pair, int* to)
    {
        for (int group = 0; group < Places / 8; group++)
            Vector256.LoadAligned((int*)(pair + group * Group + CornerFloats)).Store(to + group * 8);
    }

    /// <summary>The place with the most worth left, or -1 when none has any.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Best(int* worths)
    {
        var most = Vector256.Load(worths);

        for (int i = 8; i < Places; i += 8)
            most = Vector256.Max(most, Vector256.Load(worths + i));

        var half = Vector128.Max(most.GetLower(), most.GetUpper());
        half = Vector128.Max(half, Vector128.Shuffle(half, Vector128.Create(2, 3, 0, 1)));
        half = Vector128.Max(half, Vector128.Shuffle(half, Vector128.Create(1, 0, 3, 2)));
        int best = half.ToScalar();

        if (best <= 0)
            return -1;

        var wanted = Vector256.Create(best);

        for (int i = 0; ; i += 8)
        {
            uint here = Vector256.Equals(Vector256.Load(worths + i), wanted).ExtractMostSignificantBits();

            if (here != 0)
                return i + BitOperations.TrailingZeroCount(here);
        }
    }

    /// <summary>The line that was clear the last time, so that a player in sight costs one walk: 0 for none, else as <see cref="SightField"/> packs it.</summary>
    public static ref int ClearLine(float* pair) => ref ((int*)(pair + ClearAt))[0];

    /// <summary>The line smoke let through the last time.</summary>
    public static ref int SmokeLine(float* pair) => ref ((int*)(pair + ClearAt))[1];

    /// <summary>The piece of a door or a crate that stopped lines the last time: 0 for none, else 1 + its number (<see cref="MovingWalls.Cover"/>).</summary>
    public static ref int Thing(float* pair) => ref ((int*)(pair + ClearAt))[2];

    /// <summary>Whether the pair has been answered since one of the two was put where it is (1) or not yet (0).</summary>
    public static ref int Settled(float* pair) => ref ((int*)(pair + ClearAt))[3];

    /// <summary>Lowers every face's worth, so that one that stopped helping is replaced in the end.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Fade(float* pair)
    {
        for (int group = 0; group < Places / 8; group++)
        {
            int* worth = (int*)(pair + group * Group + CornerFloats);
            (Vector256.LoadAligned(worth) >> 1).StoreAligned(worth);
        }
    }

    /// <summary>
    /// One group of remembered faces as seen from one eye: for each the four edge planes through the eye and its own plane. One
    /// setup serves all points of the target.
    /// </summary>
    public struct FromEye
    {
        // edge[4] x axis[3] x face[8], then the plane's normal and the eye's distance to it.
        private fixed float planes[96];
        private fixed float normal[24];
        private fixed float gap[8];

        /// <summary>Prepares the eight faces of a group for an eye.</summary>
        [SkipLocalsInit]
        public void Prepare(float* pair, int group, Vector3 eye)
        {
            pair += group * Group;
            var ox = Vector256.Create(eye.X);
            var oy = Vector256.Create(eye.Y);
            var oz = Vector256.Create(eye.Z);

            fixed (float* e = planes, n = normal, g = gap)
            {
                float* edge = e;
                var ax = Vector256.LoadAligned(pair) - ox;
                var ay = Vector256.LoadAligned(pair + 8) - oy;
                var az = Vector256.LoadAligned(pair + 16) - oz;
                var bx = Vector256.LoadAligned(pair + 24) - ox;
                var by = Vector256.LoadAligned(pair + 32) - oy;
                var bz = Vector256.LoadAligned(pair + 40) - oz;
                var cx = Vector256.LoadAligned(pair + 48) - ox;
                var cy = Vector256.LoadAligned(pair + 56) - oy;
                var cz = Vector256.LoadAligned(pair + 64) - oz;
                var dx = Vector256.LoadAligned(pair + 72) - ox;
                var dy = Vector256.LoadAligned(pair + 80) - oy;
                var dz = Vector256.LoadAligned(pair + 88) - oz;
                Edge(edge, ax, ay, az, bx, by, bz);
                Edge(edge + 24, bx, by, bz, cx, cy, cz);
                Edge(edge + 48, cx, cy, cz, dx, dy, dz);
                Edge(edge + 72, dx, dy, dz, ax, ay, az);
                Edge(n, bx - ax, by - ay, bz - az, cx - ax, cy - ay, cz - az);
                Vector256<float> nx = Vector256.Load(n), ny = Vector256.Load(n + 8), nz = Vector256.Load(n + 16);
                var ahead = nx * ax + ny * ay + nz * az;
                // As if the eye stood a hair further from the plane: a line that ends right at the limit of 0.99 is left to
                // the tree, whose rounding may differ.
                var further = ahead - Vector256.Create(1f / 128) * Vector256.Sqrt(nx * nx + ny * ny + nz * nz);
                Vector256.ConditionalSelect(Vector256.LessThan(ahead, Vector256<float>.Zero), further, ahead).Store(g);
            }
        }

        // The plane through the eye and an edge. The same edge walked the other way gives the exact opposite, which is
        // what keeps two neighbouring faces free of a gap (so no fused operations here).
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void Edge(float* to, Vector256<float> px, Vector256<float> py, Vector256<float> pz, Vector256<float> qx, Vector256<float> qy, Vector256<float> qz)
        {
            (py * qz - pz * qy).Store(to);
            (pz * qx - px * qz).Store(to + 8);
            (px * qy - py * qx).Store(to + 16);
        }

        /// <summary>
        /// Takes the points out of <paramref name="left"/> whose line from the eye the group's face at <paramref name="place"/>
        /// (0 to 7) stops, and answers how many it took.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization), SkipLocalsInit]
        public int Cover(int place, Vector3 eye, float* points, int count, ref PointSet left)
        {
            // Not facing the eye, or edge-on, or no face at all.
            if (!(gap[place] < 0))
                return 0;

            fixed (float* e = planes, n = normal)
            {
                float* f = e + place;
                var ox = Vector256.Create(eye.X);
                var oy = Vector256.Create(eye.Y);
                var oz = Vector256.Create(eye.Z);
                var limit = Vector256.Create(gap[place]);
                var arrived = Vector256.Create(SightTree.Arrived);
                var zero = Vector256<float>.Zero;
                ulong low = 0, high = 0;

                for (int i = 0; i < count; i += 8)
                {
                    ulong bits = i < 64 ? left.Low >> i : left.High >> (i - 64);

                    if ((bits & 255) == 0)
                        continue;

                    var x = Vector256.LoadAligned(points + i) - ox;
                    var y = Vector256.LoadAligned(points + BodyPoints.Room + i) - oy;
                    var z = Vector256.LoadAligned(points + 2 * BodyPoints.Room + i) - oz;
                    var inside = Vector256.LessThanOrEqual(Along(f, x, y, z), zero) & Vector256.LessThanOrEqual(Along(f + 24, x, y, z), zero)
                        & Vector256.LessThanOrEqual(Along(f + 48, x, y, z), zero) & Vector256.LessThanOrEqual(Along(f + 72, x, y, z), zero);
                    // gap / speed below 0.99 with both negative; where speed is not negative the line never meets the plane.
                    var speed = Along(n + place, x, y, z);
                    ulong hit = (inside & Vector256.GreaterThan(limit, arrived * speed)).ExtractMostSignificantBits();

                    if (i < 64)
                        low |= hit << i;
                    else
                        high |= hit << (i - 64);
                }

                low &= left.Low;
                high &= left.High;
                left.Low ^= low;
                left.High ^= high;
                return BitOperations.PopCount(low) + BitOperations.PopCount(high);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector256<float> Along(float* plane, Vector256<float> x, Vector256<float> y, Vector256<float> z) =>
            Vector256.MultiplyAddEstimate(Vector256.Create(plane[16]), z, Vector256.MultiplyAddEstimate(Vector256.Create(plane[8]), y, Vector256.Create(plane[0]) * x));
    }

    /// <summary>Frees the store.</summary>
    public void Dispose()
    {
        NativeMemory.AlignedFree(store);
        GC.SuppressFinalize(this);
    }
}
