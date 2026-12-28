using System.Numerics;
using AntiWallHack.Sight;

namespace AntiWallHack.ThirtyTwo.Tests;

public sealed unsafe class SmokeWallsTests
{
    [Theory, InlineData(0), InlineData(3), InlineData(12)]
    public void Hides_exactly_when_the_plugins_walk_stops_every_line(int holes)
    {
        using var smokes = new SmokeWalls { Allowed = int.MaxValue };
        using var plain = new SmokeWalls { Allowed = int.MaxValue };
        using var points = new BodyPoints(1);
        var random = new Random(holes);
        int hidden = 0, shown = 0;
        long walks = 0, lines = 0;

        for (int i = 0; i < 1500; i++)
        {
            smokes.BeginTick();
            plain.BeginTick();

            for (int s = 0; s < 1 + i % 3; s++)
            {
                var volume = MadeSmoke.At(new(120 * s, 90 * (s % 2), 0), i / 100 * 10 + s, holes);
                // Every fifth is just growing or going away.
                volume.Age = i % 5 != 0 ? 8 : random.Next(2) == 0 ? 1.1f : 20.7f;
                smokes.Add(volume);
                plain.Add(volume);
            }

            Vector3 eye = new(-400 + 200 * random.NextSingle(), 400 * random.NextSingle() - 200, 64), feet = new(200 + 200 * random.NextSingle(), 300 * random.NextSingle() - 150, 0);
            var lead = i % 2 == 0 ? Vector3.Zero : new Vector3(0, 48, 0);
            points.Turn();
            points.Set(0, new Body(feet, feet + new Vector3(0, 0, 64), new(-16, -16, 0), new(16, 16, 72), -Vector3.UnitX, Vector3.Zero), 28, true);
            bool all = true;

            for (int start = 0; start < (lead == Vector3.Zero ? 1 : 2) && all; start++)
                for (int p = 0; p < points.Count(0) && all; p++, lines++)
                    all = plain.Stops(eye + start * lead, points.At(0, p), start * 0.2f);

            int hint = 0;
            ReadOnlySpan<Vector3> starts = lead == Vector3.Zero ? [eye] : [eye, eye + lead];
            Assert.Equal(all, smokes.Hides(starts, [0, 0.2f], points.Of(0), points.Count(0), ref hint));
            _ = all ? hidden++ : shown++;
            walks += all ? smokes.Walks : 0;

            if (!all)
                Assert.False(plain.Stops(eye + (hint >= points.Count(0) ? lead : Vector3.Zero), points.At(0, hint % points.Count(0)), hint >= points.Count(0) ? 0.2f : 0));
        }

        Assert.True(hidden > 100 && shown > 100, $"{hidden} hidden, {shown} shown");
        // What it is for: far fewer walks than the 48 or 96 lines of a hidden player. A smoke full of holes has no large
        // dense box, and there the walks stay.
        Assert.True(holes > 3 || walks < hidden * 24L, $"{walks} walks for {hidden} hidden players");
    }

    [Fact]
    public void Past_its_allowance_smoke_hides_nobody()
    {
        using var smokes = new SmokeWalls { Allowed = 0 };
        smokes.Add(MadeSmoke.At(Vector3.Zero, 1));
        Assert.False(smokes.Stops(new(-400, 0, 64), new(400, 0, 64), 0));
    }
}
