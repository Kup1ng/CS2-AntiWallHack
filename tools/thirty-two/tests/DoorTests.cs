using System.Numerics;
using AntiWallHack.Sight;

namespace AntiWallHack.ThirtyTwo.Tests;

/// <summary>Shut doors, and what a player gets to see who stands, runs or waits at one.</summary>
public sealed class DoorTests
{
    // A wall at x = 0, 16 thick and 400 high, with a doorway in the middle.
    private static SightTree Rooms(float wide) => new(new World().Sheet(new(-3000, -3000, 0), new(6000, 0, 0), new(0, 6000, 0))
        .Box(new(-8, -3000, 0), new(8, -wide / 2, 400)).Box(new(-8, wide / 2, 0), new(8, 3000, 400)).Box(new(-8, -wide / 2, 112), new(8, wide / 2, 400)).Faces);

    private static MadeEngine.Thing Door(float wide) => MadeEngine.Solid(new(-2, -wide / 2, 0), new(2, wide / 2, 112));

    // A tick as the plugin does it.
    private static void Begin(MovingWalls things, SightField field)
    {
        things.BeginTick();
        things.Learn(64, 16);
        field.BeginTick();
    }

    // How many pair ticks of two teams beside a shut door are sent, in percent, with a grace time of 20 ticks.
    private static double Sent(float wide, int each, bool move, MadeEngine engine, out int most, int skip = 128)
    {
        using var tree = Rooms(wide);
        using var things = new MovingWalls { Stops = engine.Ask };
        engine.Things[things.Add(Door(wide).Pose, new ThingShape())] = Door(wide);
        using var field = new SightField(tree, 32, new SightSettings(), things);
        var last = new int[32, 32];
        long pairs = 0, shown = 0;
        most = 0;

        for (int tick = 0; tick < 512; tick++)
        {
            Begin(things, field);

            for (int i = 0; i < 2 * each; i++)
            {
                int n = i % each;
                float phase = (tick + n * 9) / 12f, along = (n - (each - 1) / 2f) * 40;
                var feet = new Vector3((i < each ? -1 : 1) * (250 + 60 * (n % 3)), along + (move ? 60 * MathF.Sin(phase) : 0), 0);
                field.Set(i, World.Stand(feet, move ? new(0, 60 * 64 / 12f * MathF.Cos(phase), 0) : default));
            }

            for (int k = 0; k < 2 * each; k++)
                for (int o = 0; o < each; o++)
                {
                    int viewer = (k + tick) % (2 * each), target = (viewer < each ? each : 0) + (o + tick) % each;

                    if (field.Look(viewer, target) != SightAnswer.Stopped)
                        last[viewer, target] = tick + 1;

                    if (tick < skip)
                        continue;

                    pairs++;
                    shown += last[viewer, target] > 0 && tick - (last[viewer, target] - 1) <= 20 ? 1 : 0;
                }

            most = tick < skip ? 0 : Math.Max(most, things.Asked);
        }

        return 100.0 * shown / pairs;
    }

    [Theory]
    [InlineData(64)]
    [InlineData(128)]
    public void Two_teams_beside_a_shut_door_do_not_see_each_other(float wide)
    {
        foreach (int each in new[] { 1, 2, 3, 5, 8, 16 })
            foreach (bool move in new[] { false, true })
            {
                double sent = Sent(wide, each, move, new MadeEngine(), out int most);
                Assert.True(sent <= 2, $"doorway {wide}, {each} against {each}, moving {move}: {sent:F1} % sent although the door is shut, at most {most} engine lines a tick");
                Assert.InRange(most, 0, 128);
            }
    }

    [Fact]
    public void A_shut_door_hides_within_a_second_of_the_first_look_at_it()
    {
        double sent = Sent(64, 8, true, new MadeEngine(), out _, skip: 64);
        Assert.True(sent <= 2, $"{sent:F1} % sent");
    }

    [Fact]
    public void Running_at_a_shut_door_shows_nobody_behind_it()
    {
        using var tree = Rooms(64);

        foreach (bool known in new[] { false, true })
            foreach (var (what, x, speed, buttons) in new[] { ("stands", -22f, 0f, 0UL), ("holds W", -22f, 0f, 8UL), ("runs at it", -42f, 250f, 8UL), ("runs, nearer", -32f, 250f, 8UL), ("slides along it", -20f, 180f, 8UL | 0x400) })
                foreach (float delay in new[] { 0f, 0.1f })
                {
                    var engine = new MadeEngine();
                    using var things = new MovingWalls { Stops = engine.Ask, Allowed = 10000 };
                    engine.Things[things.Add(Door(64).Pose, known ? new ThingShape() : null)] = Door(64);
                    using var field = new SightField(tree, 2, new SightSettings(), things);

                    for (int tick = 0; tick < 64; tick++)
                    {
                        Begin(things, field);
                        field.Set(0, World.Stand(new(x, 0, 0), buttons > 8 ? new(0, -speed, 0) : new(speed, 0, 0)) with { Buttons = buttons, Delay = delay });
                        field.Set(1, World.Stand(new(500, 200, 0)));
                        Assert.True(field.Look(0, 1) == SightAnswer.Stopped, $"{what}, delay {delay}, shape known {known}, tick {tick}: lead {field.Lead(0)}");
                        Assert.True(x + field.Lead(0).X <= -3);
                    }
                }
    }

    [Fact]
    public void A_door_that_begins_to_open_hides_nobody_from_that_tick_on()
    {
        using var tree = Rooms(64);
        var engine = new MadeEngine();
        using var things = new MovingWalls { Stops = engine.Ask };
        var door = Door(64);
        int box = things.Add(door.Pose, new ThingShape());
        engine.Things[box] = door;
        using var field = new SightField(tree, 2, new SightSettings(), things);

        SightAnswer Tick()
        {
            Begin(things, field);
            field.Set(0, World.Stand(new(-300, 0, 0)));
            field.Set(1, World.Stand(new(300, 0, 0)));
            return field.Look(0, 1);
        }

        for (int tick = 0; tick < 100; tick++)
            Tick();

        Assert.Equal(1, things.Shapes.Walls);
        Assert.Equal(SightAnswer.Stopped, Tick());

        // It slides sideways out of the way: the last place where it stood is no wall any more, on the very tick.
        for (int step = 1; step <= 5; step++)
        {
            var moved = door.Pose with { Origin = new(0, 14 * step, 0) };
            engine.Things[box] = new() { Pose = moved, Solids = door.Solids };
            things.Move(box, moved);
            Assert.Equal(SightAnswer.Clear, Tick());
            Assert.Equal(0, things.Shapes.Walls);
        }

        // Shut again it is a wall after a few ticks, and nothing has to be learnt anew.
        engine.Things[box] = door;
        things.Move(box, door.Pose);
        long learnt = things.Shapes.Lines;

        for (int tick = 0; tick < 5; tick++)
            Tick();

        Assert.Equal((1, learnt), (things.Shapes.Walls, things.Shapes.Lines));
        engine.Asked = 0;
        Assert.Equal(SightAnswer.Stopped, Tick());
        Assert.InRange(engine.Asked, 0, 10);

        // Broken: it is gone at once.
        engine.Things.Clear();
        things.Remove(box);
        Assert.Equal(SightAnswer.Clear, Tick());
    }

    [Fact]
    public void Nothing_a_thing_lets_through_is_ever_stopped_by_what_was_learnt_of_it()
    {
        var random = new Random(8);
        float Any(float least, float most) => least + (most - least) * random.NextSingle();

        long allStopped = 0, allKnown = 0;

        for (int round = 0; round < 400; round++)
        {
            // A door or a crate, whole, with a window, with a missing corner or of two wings with a crack between them, turned any
            // way, and a box that may be too large for it.
            float thick = round % 3 == 0 ? Any(20, 50) : Any(1, 6), wide = Any(33, 120), high = Any(40, 130), loose = round % 2 == 0 ? 0 : Any(0, 5);
            Vector3 min = new(-thick / 2, -wide / 2, 0), max = new(thick / 2, wide / 2, high);
            float left = Any(-wide / 2, 0), right = Any(left + 6, wide / 2), low = Any(10, high / 2), up = Any(low + 6, high);
            // Every eleventh is a shelf: a front and a back with air between them, open at both ends.
            (Vector3, Vector3)[] solids = round % 11 == 5 ? [(min, new(min.X + thick / 4, max.Y, max.Z)), (new(max.X - thick / 4, min.Y, min.Z), max)] : (round % 4) switch
            {
                0 => [(min, max)],
                1 => [(min, new(max.X, left, max.Z)), (new(min.X, right, min.Z), max), (new(min.X, left, 0), new(max.X, right, low)), (new(min.X, left, up), new(max.X, right, max.Z))],
                2 => [(min, new(max.X, max.Y, low)), (min, new(max.X, left, max.Z))],
                _ => [(min, new(max.X, left, max.Z)), (new(min.X, left + 1, min.Z), max)],
            };
            var turn = Quaternion.CreateFromYawPitchRoll(Any(0, 6), round % 5 == 0 ? Any(0, 6) : 0, 0);
            var pose = new Pose(new(Any(-3000, 3000), Any(-3000, 3000), Any(-500, 500)), Vector3.Transform(Vector3.UnitX, turn), Vector3.Transform(Vector3.UnitY, turn), Vector3.Transform(Vector3.UnitZ, turn), min - new Vector3(loose), max + new Vector3(loose));
            var engine = new MadeEngine();
            using var things = new MovingWalls { Stops = engine.Ask, Allowed = 0 };
            int box = things.Add(pose, new ThingShape());
            engine.Things[box] = new() { Pose = pose, Solids = solids };

            for (int tick = 0; tick < 200 && things.Shapes.Walls == 0; tick++)
            {
                things.BeginTick();
                things.Learn(1000, 1000);
            }

            int stopped = 0, also = 0;

            for (int i = 0; i < 5000; i++)
            {
                Vector3 Spot(float side) => pose.At(new(side * Any(thick / 2 + loose + 2, 200), Any(-wide, wide), Any(-20, high + 20)));
                Vector3 from = i % 3 == 0 ? pose.At(new(Any(-60, 60), -wide / 2 - loose - Any(2, 100), Any(0, high))) : Spot(1), to = i % 3 == 0 ? pose.At(new(Any(-60, 60), wide / 2 + loose + Any(2, 100), Any(0, high))) : Spot(-1);
                bool known = things.Stop(from, to, out int piece, out _), real = engine.Stops(from, to);
                stopped += real ? 1 : 0;
                also += known ? 1 : 0;

                if (known && !real)
                    Assert.Fail($"round {round}, line {i} from {Own(pose, from)} to {Own(pose, to)} passes, plate {things.PlateOf(piece)}, solids {string.Join(" ", solids.Select(s => $"{s.Item1}..{s.Item2}"))}");

                // One of many points tried at once has the same answer as the line by itself.
                if (known)
                    Assert.True(Covers(things, piece, from, to));
            }

            // A door without holes is known almost all over. Of a shelf nothing may be known.
            if (round % 11 != 5 && round % 4 == 0 && round % 3 != 0)
                Assert.True(also >= stopped * 0.9, $"round {round}: {also} of {stopped} lines known");

            allStopped += stopped;
            allKnown += also;
        }

        Assert.True(allKnown > allStopped * 0.6, $"{allKnown} of {allStopped} lines known");
    }

    private static Vector3 Own(in Pose pose, Vector3 at) => new(Vector3.Dot(at - pose.Origin, pose.X), Vector3.Dot(at - pose.Origin, pose.Y), Vector3.Dot(at - pose.Origin, pose.Z));

    private static unsafe bool Covers(MovingWalls things, int piece, Vector3 from, Vector3 to)
    {
        using var points = new BodyPoints(1);
        var left = PointSet.First(BodyPoints.Still);
        points.Set(0, new Body(to, to, new(-1), new(1), Vector3.UnitX, default), 0, false);
        things.Cover(piece, from, points.Of(0), BodyPoints.Still, ref left);
        return !left.Has(0);
    }

    [Theory]
    [InlineData(0.5f)]
    [InlineData(0.05f)]
    public void A_door_right_above_the_floor_and_between_two_posts_is_learnt_whole(float gap)
    {
        var engine = new MadeEngine { Floor = 0 };
        using var things = new MovingWalls { Stops = engine.Ask };
        var pose = Door(60).Pose with { Origin = new(0, 0, gap) };
        engine.Things[things.Add(pose, new ThingShape())] = new() { Pose = pose, Solids = Door(60).Solids };
        engine.Things[MovingWalls.Other] = new() { Pose = Pose.Of(default, default), Solids = [(new(-8, -50, 0), new(8, -30 - gap, 200)), (new(-8, 30 + gap, 0), new(8, 50, 200)), (new(-8, -50, 112 + 2 * gap), new(8, 50, 200))] };

        for (int tick = 0; tick < 200; tick++)
        {
            things.BeginTick();
            things.Learn(64, 64);
        }

        Assert.Equal(1, things.Shapes.Walls);

        for (float y = -29; y <= 29; y += 2)
            for (float z = 1; z < 111; z += 2)
                Assert.True(things.Stop(new(-50, y, z), new(50, y, z), out int piece, out _) && piece >= 0);
    }

    [Fact]
    public void A_shape_the_engine_disagrees_with_is_not_used_again()
    {
        using var tree = Rooms(64);
        var engine = new MadeEngine();
        var shape = new ThingShape();
        using var things = new MovingWalls { Stops = engine.Ask };
        engine.Things[things.Add(Door(64).Pose, shape)] = Door(64);
        engine.Things[things.Add(Door(64).Pose with { Origin = new(1000, 0, 0) }, shape)] = new() { Pose = Door(64).Pose with { Origin = new(1000, 0, 0) }, Solids = Door(64).Solids };
        using var field = new SightField(tree, 2, new SightSettings(), things);
        SightAnswer answer = default;

        void Tick()
        {
            Begin(things, field);
            field.Set(0, World.Stand(new(-300, 0, 0)));
            field.Set(1, World.Stand(new(300, 0, 0)));
            answer = field.Look(0, 1);
        }

        Tick();
        Assert.False(field.SampleThing(out _, out _, out _, out _, out _));

        for (int tick = 0; tick < 100; tick++)
            Tick();

        // Both of one kind are walls, and what they stop can be looked at again.
        Assert.Equal((2, 0), (things.Shapes.Walls, things.Shapes.Unknown));
        Assert.True(field.SampleThing(out int viewer, out int target, out var from, out var to, out int piece));
        Assert.Equal((0, 1), (viewer, target));
        Assert.True(engine.Stops(from, to));

        // A part of the door breaks off without the door moving: the line that is looked at tells, and then the engine is asked.
        engine.Things.Clear();
        Assert.Equal(SightAnswer.Stopped, answer);
        things.Refuse(piece);
        Tick();
        Assert.Equal(SightAnswer.Clear, answer);
        Assert.Equal((0, 0), (things.Shapes.Walls, things.Shapes.Unknown));
    }

    [Fact]
    public void A_door_that_loses_a_part_is_no_wall_from_that_tick_on_and_is_learnt_anew()
    {
        var engine = new MadeEngine();
        var shape = new ThingShape();
        using var things = new MovingWalls { Stops = engine.Ask };
        var door = Door(64);
        int box = things.Add(door.Pose, shape), other = things.Add(door.Pose with { Origin = new(1000, 0, 0) }, shape);
        engine.Things[box] = door;
        engine.Things[other] = new() { Pose = door.Pose with { Origin = new(1000, 0, 0) }, Solids = door.Solids };

        void Ticks(int count)
        {
            for (int tick = 0; tick < count; tick++)
            {
                things.BeginTick();
                things.Learn(64, 16);
            }
        }

        bool Stops(float x, float z, out int piece) => things.Stop(new(x - 50, 0, z), new(x + 50, 0, z), out piece, out _);

        Ticks(300);
        Assert.InRange(things.Shapes.Lines, 500, 300 * 16);
        Assert.True(Stops(0, 80, out int piece));
        Assert.True(piece >= 0);

        // The upper half breaks off; the door stays where it is.
        engine.Things[box] = new() { Pose = door.Pose, Solids = [(new(-2, -32, 0), new(2, 32, 50))] };
        things.Renew(box, new ThingShape());
        Assert.False(Stops(0, 80, out _));
        Assert.True(Stops(1000, 80, out piece) && piece >= 0);
        Ticks(300);
        Assert.False(Stops(0, 80, out _));
        Assert.True(Stops(0, 30, out piece) && piece >= 0);
        Assert.Equal((2, 0), (things.Shapes.Walls, things.Shapes.Unknown));

        // And given up for good.
        things.Renew(box, null);
        Ticks(100);
        Assert.True(Stops(0, 30, out piece));
        Assert.Equal(-1, piece);
    }

    [Fact]
    public void A_thing_that_may_change_where_it_stands_is_always_asked_about()
    {
        var engine = new MadeEngine();
        using var things = new MovingWalls { Stops = engine.Ask };
        engine.Things[things.Add(Door(64).Pose)] = Door(64);

        for (int tick = 0; tick < 200; tick++)
        {
            things.BeginTick();
            Assert.Equal(0, things.Learn(64, 16));
            Assert.True(things.Stop(new(-50, 0, 40), new(50, 0, 40), out int piece, out _));
            Assert.Equal(-1, piece);
            Assert.Equal(1, things.Asked);
        }
    }
}
