using System.Numerics;
using AntiWallHack.Sight;

namespace AntiWallHack.ThirtyTwo.Tests;

/// <summary>Single mistakes that were found by attacking the finished code, each held down by a test.</summary>
public sealed class MendTests
{
    [Fact]
    public void Settings_made_of_nothing_are_the_plugins_defaults()
    {
        var plugin = new Config();
        Assert.Equal(new SightSettings(plugin.BoundsPadding, plugin.CornerPredictionSeconds, plugin.CornerMaxDistance, true), new SightSettings());
        Assert.Equal(plugin.BoundsPadding, new SightSettings().Padding);
    }

    [Theory]
    [InlineData("{ }", true)]
    [InlineData("{ \"SightTree\": \"auto\" }", true)]
    [InlineData("{ \"SightTree\": \"on\" }", true)]
    [InlineData("{ \"SightTree\": true }", true)]
    [InlineData("{ \"SightTree\": null }", true)]
    [InlineData("{ \"SightTree\": [1, { \"a\": 2 }], \"BoundsPadding\": 28 }", true)]
    [InlineData("{ \"SightTree\": \" Off \" }", false)]
    [InlineData("{ \"SightTree\": false }", false)]
    public void A_slip_in_the_setting_does_not_keep_the_plugin_from_loading(string text, bool wanted)
    {
        var config = Config.Parse(text);
        Assert.Equal((wanted, 28f), (config.UseSightTree, config.BoundsPadding));
    }

    [Fact]
    public void An_error_costs_the_sight_tree_first_and_the_filter_only_when_the_older_check_fails_too()
    {
        var fallback = new Fallback();
        Assert.Equal(FallbackStep.OlderCheck, fallback.Fail(tree: true));
        Assert.False(fallback.Stopped);
        Assert.Equal(FallbackStep.Stop, fallback.Fail(tree: false));
        Assert.True(fallback.Stopped);
        Assert.Equal(FallbackStep.Stopped, fallback.Fail(tree: false));
        fallback.NewMap();
        Assert.False(fallback.Stopped);
        Assert.Equal(FallbackStep.OlderCheck, fallback.Fail(tree: true));
    }

    [Fact]
    public void A_line_for_the_audit_says_whether_it_leaves_from_the_eye_itself()
    {
        using var tree = new SightTree(new World().Box(new(0, -500, -10), new(10, 0, 300)).Faces);
        using var field = new SightField(tree, 2, new SightSettings());
        var viewer = World.Stand(new(-200, -300, 0), new(0, 200, 0)) with { Delay = 0.1f };
        var seen = new HashSet<int>();

        for (int tick = 0; tick < 60; tick++)
        {
            field.BeginTick();
            field.Set(0, viewer);
            field.Set(1, World.Stand(new(200, -300, 0)));
            Assert.Equal(SightAnswer.Stopped, field.Look(0, 1));
            Assert.True(field.Sample(0, out _, out int start, out var from, out _, out _));
            Assert.Equal(start == 0, from == viewer.Eye);
            seen.Add(start);
        }

        Assert.Equal([0, 1, 2], seen.Order());
    }

    [Fact]
    public void A_grown_wall_lies_where_its_faces_lie_also_when_three_of_its_corners_are_almost_in_line()
    {
        var random = new Random(3);
        int grown = 0;

        for (int round = 0; round < 3000; round++)
        {
            // A strip of quads on a leaning plane whose outline bends by next to nothing at one corner: three of the grown wall's
            // corners are then almost on one line, and a plane through these three may lean any way.
            float wide = 8 + 200 * random.NextSingle(), high = 8 + 60 * random.NextSingle(), bend = 0.0011f + 0.004f * random.NextSingle(), at = 0.1f + 0.8f * random.NextSingle();
            var turn = Quaternion.CreateFromYawPitchRoll(random.NextSingle() * 6, random.NextSingle() * 6, random.NextSingle() * 6);
            Vector3 middle = new(8000 * random.NextSingle() - 4000, 8000 * random.NextSingle() - 4000, 1000 * random.NextSingle());
            Vector3 On(float x, float y) => middle + Vector3.Transform(new Vector3(x, y, 0), turn);
            Vector3[] corners = [On(0, 0), On(wide * at, -bend * wide / 60), On(wide, 0), On(wide * at, high)];
            var faces = new FaceList();
            int first = random.Next(4);
            int[] order = [.. Enumerable.Range(0, 4).Select(i => (i + first) % 4)];
            faces.AddMesh(corners, round % 2 == 0 ? [order[0], order[1], order[2], order[0], order[2], order[3]] : [1, 2, 3, 0, 1, 3]);
            using var tree = new SightTree(faces);
            var normal = Vector3.Transform(Vector3.UnitZ, turn);

            for (int face = 0; face < tree.Lanes; face++)
            {
                if (!tree.Holds(face))
                    continue;

                var wall = tree.Wall(face);

                if (wall.A == wall.C)
                    continue;

                grown++;
                Assert.True(wall.Unevenness <= 1f / 64, $"round {round}: the fourth corner is {wall.Unevenness} off");
                Assert.True(Vector3.Dot(Vector3.Normalize(Vector3.Cross(wall.B - wall.A, wall.C - wall.A)), normal) > 0.999f, $"round {round}: the wall leans by {Vector3.Dot(Vector3.Normalize(Vector3.Cross(wall.B - wall.A, wall.C - wall.A)), normal)}");
            }
        }

        Assert.True(grown > 1000);
    }

    [Fact]
    public void First_looks_of_a_round_are_spread_over_ticks_and_come_to_an_end()
    {
        var world = World.Clutter(900, 5);
        using var tree = new SightTree(world.Faces);
        using var field = new SightField(tree, 32, new SightSettings()) { FirstWalksAllowed = 300 };
        using var free = new SightField(tree, 32, new SightSettings()) { FirstWalksAllowed = int.MaxValue, WalksAllowed = int.MaxValue };
        var random = new Random(5);

        for (int round = 0; round < 5; round++)
        {
            // Everybody somewhere else at once.
            var players = Enumerable.Range(0, 32).Select(_ => World.Stand(new(1600 * random.NextSingle() - 800, 1600 * random.NextSingle() - 800, 1600 * random.NextSingle() - 800))).ToArray();
            int undecided = 0, ticks = 0;

            do
            {
                (undecided, int first, int walks) = Tick(field, players);
                Assert.InRange(first, 0, 300);
                Assert.True(ticks++ < 60, $"round {round}: {undecided} still undecided");

                if (ticks == 1)
                    Assert.True(undecided > 0);
            }
            while (undecided > 0);

            Assert.Equal(0, Tick(free, players).Undecided);
        }

        static (int Undecided, int First, int Walks) Tick(SightField field, PlayerState[] players)
        {
            field.BeginTick();

            for (int i = 0; i < 32; i++)
                field.Set(i, in players[i]);

            for (int viewer = 0; viewer < 32; viewer++)
                for (int target = 0; target < 32; target++)
                    if (viewer < 16 != target < 16)
                        field.Look(viewer, target);

            return (field.Counts.Undecided, field.Counts.FirstWalks, field.Counts.Walks);
        }
    }
}
