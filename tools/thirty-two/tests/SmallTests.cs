using System.Numerics;
using AntiWallHack.Sight;

namespace AntiWallHack.ThirtyTwo.Tests;

public sealed class SmallTests
{
    [Fact]
    public void The_first_twelve_points_are_the_plugins_own()
    {
        using var points = new BodyPoints(2);
        Vector3 origin = new(100, 200, 300), eye = new(100, 200, 364), forward = Vector3.Normalize(new(1, 2, 0));
        points.Set(1, new Body(origin, eye, new(-16, -16, 0), new(16, 16, 72), forward, Vector3.Zero), 28, true);
        var expected = new List<Vector3> { eye, origin + new Vector3(0, 0, 40) };

        for (int i = 0; i < 8; i++)
            expected.Add(origin + new Vector3((i & 1) == 0 ? -44 : 44, (i & 2) == 0 ? -44 : 44, (i & 4) == 0 ? 4 : 80));

        expected.Add(eye + forward * 64);
        expected.Add(origin + new Vector3(0, 0, 32) + forward * 40);

        for (int i = 0; i < BodyPoints.Plugin; i++)
            Assert.True((points.At(1, i) - expected[i]).Length() < 1e-3f, $"point {i}: {points.At(1, i)} for {expected[i]}");

        Assert.Equal(BodyPoints.Still, points.Count(1));
    }

    [Fact]
    public void The_cloud_turns_covers_the_hull_and_can_be_asked_for_again()
    {
        using var points = new BodyPoints(1);
        var body = new Body(new(10, 20, 30), new(10, 20, 94), new(-16, -16, 0), new(16, 16, 72), Vector3.UnitX, new(40, 0, 0));
        var heights = new List<float>();
        points.Turn();
        points.Set(0, in body, 28, true);
        int then = points.Now;
        Vector3 one = points.At(0, 20), led = points.At(0, 60);

        for (int turn = 0; turn < BodyPoints.Turns; turn++)
        {
            points.Turn();
            points.Set(0, in body, 28, true);
            Assert.Equal(BodyPoints.Moving, points.Count(0));

            for (int i = 16; i < 48; i++)
            {
                var at = points.At(0, i) - body.Origin;
                Assert.True(MathF.Max(MathF.Abs(at.X), MathF.Abs(at.Y)) <= 15.001f && at.Z > 0 && at.Z < 72);
                heights.Add(at.Z);
            }
        }

        heights.Sort();
        Assert.True(heights[0] < 0.5f && heights[^1] > 71.5f);
        Assert.True(heights.Zip(heights.Skip(1), (a, b) => b - a).Max() < 0.2f);
        Assert.True(points.Again(0, 20, then, out var same) && (same - one).Length() < 1e-3f);
        Assert.True(points.Again(0, 60, then, out same) && (same - led).Length() < 1e-3f);

        // A player who stopped has no point ahead any more.
        points.Set(0, body with { Lead = Vector3.Zero }, 28, true);
        Assert.False(points.Again(0, 60, then, out _));
    }

    [Fact]
    public void A_point_set_holds_128()
    {
        for (int count = 1; count <= 128; count++)
        {
            var set = PointSet.First(count);
            int seen = 0;

            while (!set.None)
            {
                Assert.Equal(seen, set.Next);
                Assert.True(set.Has(seen));
                set.Drop(seen++);
            }

            Assert.Equal(count, seen);
        }
    }

    [Fact]
    public void Asking_on_every_tick_never_withholds_what_asking_after_the_grace_time_sends()
    {
        var random = new Random(1);
        Clock old = new(2, 20, everyTick: false), now = new(2, 20, everyTick: true);
        bool open = false;

        for (int tick = 0; tick < 100000; tick++)
        {
            open = random.Next(25) == 0 ? !open : open;
            bool oldHidden = old.Due(0, 1, tick) && !open;

            if (old.Due(0, 1, tick) && open)
                old.Seen(0, 1, tick);

            if (open)
                now.Seen(0, 1, tick);

            Assert.False(!open && now.Over(0, 1, tick) && !oldHidden);
        }
    }
}
