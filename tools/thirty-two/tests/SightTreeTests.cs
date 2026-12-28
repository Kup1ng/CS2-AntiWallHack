using System.Numerics;
using AntiWallHack.Sight;

namespace AntiWallHack.ThirtyTwo.Tests;

public sealed class SightTreeTests
{
    [Theory, InlineData(1), InlineData(2), InlineData(3)]
    public void Agrees_with_the_slow_method_on_every_line(int seed)
    {
        var world = World.Clutter(300, seed);
        using var tree = new SightTree(world.Faces);
        var brute = new BruteForce(world.Triangles);
        var random = new Random(seed);
        Vector3 Any() => new(2400 * random.NextSingle() - 1200, 2400 * random.NextSingle() - 1200, 2400 * random.NextSingle() - 1200);
        int stopped = 0, clear = 0;

        for (int i = 0; i < 20000; i++)
        {
            Vector3 from = Any(), to = Any();
            var exact = brute.Judge(from, to);
            int face = tree.Blocker(from, to);

            if (exact == Exact.Edge)
                continue;

            Assert.Equal(exact == Exact.Blocked, face >= 0);
            Assert.Equal(exact == Exact.Blocked, tree.Fraction(from, to) < SightTree.Arrived);
            _ = face >= 0 ? stopped++ : clear++;
        }

        Assert.True(stopped > 2000 && clear > 2000, $"{stopped} stopped, {clear} clear: the lines do not test much");
    }

    [Fact]
    public void Lets_nothing_through_where_faces_meet()
    {
        var world = new World().Sheet(new(100, -64, -64), new(0, 0, 128), new(0, 128, 0), 16);
        using var tree = new SightTree(world.Faces);
        var random = new Random(5);

        for (int i = 0; i < 20000; i++)
        {
            // Aimed at corners of the grid, at points on its lines and at its diagonals.
            float y = 8 * random.Next(-7, 8), z = random.Next(3) switch { 0 => 8 * random.Next(-7, 8), 1 => 120 * random.NextSingle() - 60, _ => y };
            var from = new Vector3(-100 * random.NextSingle(), 200 * random.NextSingle() - 100, 200 * random.NextSingle() - 100);
            var at = new Vector3(100, y, z);
            Assert.True(tree.Blocker(from, from + (at - from) * 3) >= 0, $"from {from} through {at}");
        }
    }

    [Fact]
    public void Faces_stop_lines_from_their_front_only()
    {
        using var tree = new SightTree(new World().Box(new(-10, -10, -10), new(10, 10, 10)).Faces);
        Assert.True(tree.Blocker(new(-50, 0, 0), new(50, 0, 0)) >= 0);
        // An eye inside a solid sees out: in doubt a player is shown.
        Assert.True(tree.Blocker(Vector3.Zero, new(50, 0, 0)) < 0);
        // A wall past 0.99 of the way is the target's own place.
        Assert.True(tree.Blocker(new(-110, 0, 0), new(-9.5f, 0, 0)) < 0);
        Assert.True(tree.Blocker(new(-110, 0, 0), new(-8, 0, 0)) >= 0);
    }

    [Fact]
    public void Nonsense_is_clear_or_refused()
    {
        using var tree = new SightTree(new World().Box(new(-10, -10, -10), new(10, 10, 10)).Faces);
        Assert.True(tree.Blocker(new(float.NaN, 0, 0), new(50, 0, 0)) < 0);
        Assert.True(tree.Blocker(new(-50, 0, 0), new(float.PositiveInfinity, 0, 0)) < 0);
        Assert.True(tree.Blocker(new(-50, 0, 0), new(-50, 0, 0)) < 0);
        Assert.ThrowsAny<Exception>(() => new SightTree(new FaceList()));
        Assert.ThrowsAny<Exception>(() => new FaceList().AddMesh([Vector3.Zero, Vector3.One], [0, 1, 2]));

        // A corner that is no number takes its face away, and a wall that is not there hides nobody.
        var broken = new FaceList();
        broken.AddMesh([Vector3.Zero, Vector3.One, new(float.NaN, 0, 0)], [0, 1, 2]);
        Assert.Empty(broken.Faces);
    }

    [Fact]
    public void A_flat_sheet_grows_into_few_walls_and_a_hole_stays_open()
    {
        using var whole = new SightTree(new World().Sheet(new(100, -64, -64), new(0, 0, 128), new(0, 128, 0), 8).Faces);
        Assert.InRange(whole.Faces, 64, 80);
        Assert.InRange(whole.Walls, 1, 8);

        var holed = new World().Sheet(new(100, -64, -64), new(0, 0, 128), new(0, 128, 0), 8, (x, y) => x == 3 && y == 4);
        using var tree = new SightTree(holed.Faces);
        Assert.InRange(tree.Walls, 4, 24);
        var brute = new BruteForce(holed.Triangles);
        var random = new Random(3);

        for (int i = 0; i < 5000; i++)
        {
            Vector3 from = new(0, 60 * random.NextSingle() - 30, 60 * random.NextSingle() - 30), to = new(200, 100 * random.NextSingle() - 50, 100 * random.NextSingle() - 50);
            int face = tree.Blocker(from, to);

            // The grown wall of the face that was hit stops this line too, and no wall lies across the hole.
            if (brute.Judge(from, to) == Exact.Clear)
                Assert.True(face < 0);
            else if (face >= 0)
                Assert.True(Inside(tree.Wall(face), from, to));
        }
    }

    // The second place is further out than any map of the game: there a float is good to a thousandth of a unit.
    [Theory, InlineData(0), InlineData(15000)]
    public unsafe void A_remembered_wall_never_stops_a_line_the_tree_lets_through(float away)
    {
        var middle = new Vector3(away, -away, away / 8);
        using var tree = new SightTree(World.Clutter(300, 31, middle).Faces);
        using var memory = new PairWalls(1);
        using var points = new BodyPoints(1);
        var random = new Random(31);
        float* pair = memory.Of(0), to = points.Of(0);
        var seen = new PairWalls.FromEye();
        int near = 0, stopped = 0;

        for (int i = 0; i < 20000; i++)
        {
            Vector3 Any() => middle + new Vector3(2000 * random.NextSingle() - 1000, 2000 * random.NextSingle() - 1000, 2000 * random.NextSingle() - 1000);
            Vector3 eye = Any(), far = Any();
            int face = tree.Blocker(eye, far);

            if (face < 0)
                continue;

            // Lines that pass the wall's edges within a tenth of a unit, on either side, and end near the 0.99 limit or beyond.
            var wall = tree.Wall(face);
            Vector3[] corners = [wall.A, wall.B, wall.C, wall.D];

            for (int p = 0; p < BodyPoints.Room; p++)
            {
                var at = Vector3.Lerp(corners[p % 4], corners[(p + 1) % 4], random.NextSingle()) + 0.1f * new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f);
                var end = eye + (at - eye) * (p % 8 == 0 ? 1 / (0.99f + 1e-5f * (random.NextSingle() - 0.5f)) : 1.05f + random.NextSingle());
                (to[p], to[BodyPoints.Room + p], to[2 * BodyPoints.Room + p]) = (end.X, end.Y, end.Z);
            }

            int place = PairWalls.Keep(pair, wall);
            seen.Prepare(pair, place / 8, eye);
            var left = PointSet.First(BodyPoints.Room);
            stopped += seen.Cover(place % 8, eye, to, BodyPoints.Room, ref left);

            for (int p = 0; p < BodyPoints.Room; p++, near++)
                if (!left.Has(p))
                    Assert.True(tree.Blocker(eye, points.At(0, p)) >= 0);
        }

        Assert.True(stopped > near / 50, $"{stopped} of {near} lines stopped: the test does not test much");
    }

    private static bool Inside(FaceList.Face w, Vector3 from, Vector3 to)
    {
        var normal = Vector3.Normalize(Vector3.Cross(w.B - w.A, w.C - w.A));
        var at = from + (to - from) * (Vector3.Dot(w.A - from, normal) / Vector3.Dot(to - from, normal));
        Vector3[] corners = [w.A, w.B, w.C, w.D];

        for (int i = 0; i < 4; i++)
        {
            var side = corners[(i + 1) % 4] - corners[i];

            if (Vector3.Dot(Vector3.Cross(side, at - corners[i]), normal) < -0.05f * side.Length())
                return false;
        }

        return true;
    }
}
