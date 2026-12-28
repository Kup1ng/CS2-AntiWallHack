using System.Numerics;
using AntiWallHack.Sight;

namespace AntiWallHack.ThirtyTwo.Tests;

public sealed class SightFieldTests
{
    // A wall between x = 0 and x = 10, from y = -500 to y = 0.
    private static SightTree OneWall() => new(new World().Box(new(0, -500, -10), new(10, 0, 300)).Faces);

    private static SightAnswer Look(SightField field, PlayerState viewer, PlayerState target)
    {
        field.BeginTick();
        field.Set(0, in viewer);
        field.Set(1, in target);
        return field.Look(0, 1);
    }

    [Fact]
    public void A_wall_hides_and_stepping_out_shows_on_that_very_tick()
    {
        using var tree = OneWall();
        using var field = new SightField(tree, 2, new SightSettings());

        for (int tick = 0; tick < 50; tick++)
            Assert.Equal(SightAnswer.Stopped, Look(field, World.Stand(new(-200, -300, 0)), World.Stand(new(200, -300, 0))));

        // Everything is remembered by now; the answer still comes from this tick's places.
        Assert.Equal(SightAnswer.Clear, Look(field, World.Stand(new(-200, -300, 0)), World.Stand(new(200, 400, 0))));
        Assert.Equal(SightAnswer.Stopped, Look(field, World.Stand(new(-200, -300, 0)), World.Stand(new(200, -300, 0))));
        Assert.Equal(SightAnswer.Clear, Look(field, World.Stand(new(-200, 400, 0)), World.Stand(new(200, -300, 0))));
    }

    [Fact]
    public void A_ducked_viewer_already_sees_what_standing_up_shows_and_a_slow_connection_what_lies_further_on()
    {
        // A wall as high as a ducked player, and the end of a high one.
        using var tree = new SightTree(new World().Box(new(0, -500, -10), new(10, 0, 52)).Box(new(0, 0, -10), new(10, 500, 300)).Faces);
        using var field = new SightField(tree, 2, new SightSettings(Padding: 0));
        PlayerState low = World.Stand(new(-60, -300, 0)), target = World.Stand(new(60, -300, 0));
        low = low with { Eye = low.Origin + new Vector3(0, 0, 46), Maxs = new(16, 16, 54) };
        target = target with { Eye = target.Origin + new Vector3(0, 0, 46), Maxs = new(16, 16, 54) };
        Assert.Equal(SightAnswer.Stopped, Look(field, low, target));
        Assert.Equal(SightAnswer.Clear, Look(field, low with { Rise = 18 }, target));

        // Running along the high wall towards its end: beyond the usual lead, within that of a slow connection.
        PlayerState runner = World.Stand(new(-60, 75, 0), new(0, -250, 0)), far = World.Stand(new(60, 6, 0));
        Assert.Equal(SightAnswer.Stopped, Look(field, runner, far));
        Assert.Equal(SightAnswer.Clear, Look(field, runner with { Delay = 0.1f }, far));

        // A ceiling stops the rise.
        using var under = new SightTree(new World().Box(new(0, -500, -10), new(10, 0, 52)).Box(new(-200, -500, 47), new(-1, 0, 57)).Faces);
        using var below = new SightField(under, 2, new SightSettings(Padding: 0));
        Assert.Equal(SightAnswer.Stopped, Look(below, low with { Rise = 18 }, target));
    }

    [Fact]
    public void Shows_whenever_one_of_the_plugins_own_lines_is_clear()
    {
        var world = World.Clutter(400, 11);
        using var tree = new SightTree(world.Faces);
        var brute = new BruteForce(world.Triangles);
        using var field = new SightField(tree, 2, new SightSettings());
        var random = new Random(11);
        Vector3 Any() => new(1600 * random.NextSingle() - 800, 1600 * random.NextSingle() - 800, 1600 * random.NextSingle() - 800);
        int stopped = 0, clear = 0;

        for (int i = 0; i < 3000; i++)
        {
            var viewer = World.Stand(Any(), new(240 * random.NextSingle(), 0, 0));
            var target = World.Stand(Any());

            // Several ticks of small steps, so that walls remembered from one place are used at the next.
            for (int step = 0; step < 4; step++)
            {
                var answer = Look(field, viewer, target);
                bool open = false;

                for (int point = 0; point < BodyPoints.Plugin && !open; point++)
                    for (int start = 0; start < 2 && !open; start++)
                        open = brute.Judge(viewer.Eye + start * field.Lead(0), field.Points.At(1, point)) == Exact.Clear;

                Assert.False(open && answer != SightAnswer.Clear);
                _ = answer == SightAnswer.Stopped ? stopped++ : clear++;
                var move = new Vector3(3.9f, -2, 0);
                viewer = viewer with { Origin = viewer.Origin + move, Eye = viewer.Eye + move };
            }
        }

        Assert.True(stopped > 500 && clear > 500, $"{stopped} stopped, {clear} clear");
    }

    [Fact]
    public void Teams_put_side_by_side_are_judged_rightly_from_the_first_tick()
    {
        var world = World.Clutter(250, 21);
        using var tree = new SightTree(world.Faces);
        var brute = new BruteForce(world.Triangles);
        using var field = new SightField(tree, 10, new SightSettings()) { WalksAllowed = int.MaxValue };
        var random = new Random(21);
        Vector3 Any() => new(1600 * random.NextSingle() - 800, 1600 * random.NextSingle() - 800, 1600 * random.NextSingle() - 800);
        var players = new PlayerState[10];
        var inSight = new bool[100];
        int stopped = 0, clear = 0;

        for (int round = 0; round < 60; round++)
        {
            // Two teams of five, each in a row, somewhere else in every round: pairs borrow the walls of their neighbours.
            Vector3 one = Any(), two = Any();

            for (int i = 0; i < 10; i++)
                players[i] = World.Stand((i < 5 ? one : two) + new Vector3(0, 45 * (i % 5), 0));

            for (int tick = 0; tick < 2; tick++)
            {
                field.BeginTick();

                for (int i = 0; i < 10; i++)
                    field.Set(i, in players[i]);

                for (int viewer = 0; viewer < 10; viewer++)
                    for (int target = 0; target < 10; target++)
                    {
                        if (viewer < 5 == target < 5)
                            continue;

                        bool hidden = field.Look(viewer, target) == SightAnswer.Stopped, open = false, edge = false;

                        for (int point = 0; point < field.Points.Count(target) && !open; point++)
                        {
                            var said = brute.Judge(players[viewer].Eye, field.Points.At(target, point));
                            open = said == Exact.Clear;
                            edge |= said == Exact.Edge;
                        }

                        // On the second tick the line that was clear on the first is tried again; nobody moved, so it still is.
                        bool still = tick == 1 && inSight[viewer * 10 + target];
                        Assert.True(open ? !hidden : hidden || edge || still, $"round {round}, tick {tick}, {viewer} to {target}: hidden {hidden}, open {open}");
                        inSight[viewer * 10 + target] = open;
                        _ = hidden ? stopped++ : clear++;
                    }
            }
        }

        Assert.True(stopped > 300 && clear > 300, $"{stopped} stopped, {clear} clear");
    }

    [Fact]
    public void Without_an_allowance_nobody_new_is_hidden()
    {
        using var tree = OneWall();
        using var field = new SightField(tree, 2, new SightSettings()) { WalksAllowed = 0 };
        Assert.Equal(SightAnswer.Undecided, Look(field, World.Stand(new(-200, -300, 0)), World.Stand(new(200, -300, 0))));
        Assert.Equal(1, field.Counts.Undecided);
    }

    [Fact]
    public void An_undecided_pair_is_finished_on_the_next_ticks()
    {
        using var tree = new SightTree(new World().Sheet(new(0, 0, -10), new(0, -500, 0), new(0, 0, 310), 24, (x, y) => (x * 7 + y) % 97 == 0).Faces);
        using var field = new SightField(tree, 2, new SightSettings(0)) { WalksAllowed = 3 };
        PlayerState viewer = World.Stand(new(-200, -300, 0)), target = World.Stand(new(20, -300, 0));
        int ticks = 0;

        while (Look(field, viewer, target) == SightAnswer.Undecided)
            Assert.True(++ticks < 40);

        Assert.True(ticks > 0);
    }

    [Fact]
    public void The_engine_is_asked_only_about_lines_that_touch_a_moving_thing()
    {
        // The wall has a doorway from y = -340 to y = -260, and a door in it.
        using var tree = new SightTree(new World().Box(new(0, -500, -10), new(10, -340, 300)).Box(new(0, -260, -10), new(10, 0, 300)).Box(new(0, -340, 110), new(10, -260, 300)).Faces);
        bool shut = true;
        int asked = 0;
        using var doors = new MovingWalls { Allowed = 128, Stops = (_, _) => { asked++; return new Halt(shut ? MovingWalls.Other : MovingWalls.Passed); } };
        using var field = new SightField(tree, 2, new SightSettings(), doors);
        PlayerState viewer = World.Stand(new(-200, -300, 0)), target = World.Stand(new(200, -300, 0));

        SightAnswer Tick(bool door)
        {
            doors.BeginTick();
            doors.Clear();
            asked = 0;

            if (door)
                doors.Add(new(2, -340, 0), new(8, -260, 110));

            return Look(field, viewer, target);
        }

        Assert.Equal(SightAnswer.Clear, Tick(door: false));
        Assert.Equal(0, asked);

        for (int tick = 0; tick < 20; tick++)
        {
            Assert.Equal(SightAnswer.Stopped, Tick(door: true));
            Assert.InRange(asked, 1, 60);
        }

        shut = false;
        Assert.Equal(SightAnswer.Clear, Tick(door: true));
        Assert.Equal(1, asked);
    }

    [Fact]
    public void Past_the_engine_allowance_a_door_hides_nobody()
    {
        using var doors = new MovingWalls { Allowed = 1, Stops = (_, _) => new Halt(MovingWalls.Other) };
        doors.Add(new(-20, -20, -20), new(20, 20, 20));
        Assert.True(doors.Stop(new(-50, 0, 0), new(50, 0, 0), out _, out bool unsure));
        Assert.False(unsure);
        Assert.False(doors.Stop(new(-50, 0, 0), new(50, 0, 0), out _, out unsure));
        Assert.True(unsure);
        Assert.False(doors.Stop(new(-50, 40, 0), new(50, 40, 0), out _, out unsure));
        Assert.False(unsure);
        Assert.Equal((1, 1), (doors.Asked, doors.Skipped));
    }

    [Fact]
    public void A_target_behind_a_door_that_could_not_be_asked_about_is_undecided()
    {
        using var tree = OneWall();
        using var doors = new MovingWalls { Allowed = 5, Stops = (_, _) => new Halt(MovingWalls.Other) };
        doors.Add(new(-4, -500, -10), new(4, 900, 300));
        using var field = new SightField(tree, 2, new SightSettings(), doors);

        for (int tick = 0; tick < 5; tick++)
        {
            doors.BeginTick();
            // Beyond the wall's end there is only the door: more lines than the engine may be asked about.
            Assert.Equal(SightAnswer.Undecided, Look(field, World.Stand(new(-200, 300, 0)), World.Stand(new(200, 300, 0))));
            doors.BeginTick();
            Assert.Equal(SightAnswer.Stopped, Look(field, World.Stand(new(-200, -300, 0)), World.Stand(new(200, -300, 0))));
        }
    }

    [Fact]
    public void A_box_that_never_stops_a_line_goes_to_sleep_until_it_moves()
    {
        int by = MovingWalls.Passed;
        using var doors = new MovingWalls { Allowed = int.MaxValue, Stops = (_, _) => new Halt(by) };
        int cage = doors.Add(new(-20, -20, -20), new(20, 20, 20)), door = doors.Add(new(80, -20, -20), new(120, 20, 20));

        for (int i = 0; i < 200 && !doors.Asleep(cage); i++)
            Assert.False(doors.Stop(new(-50, 0, 0), new(50, 0, 0), out _, out _));

        Assert.True(doors.Asleep(cage));
        Assert.False(doors.Touches(new(-50, 0, 0), new(50, 0, 0)));
        doors.Move(cage, Pose.Of(new(-20, 0, -20), new(20, 40, 20)));
        Assert.True(doors.Touches(new(-50, 10, 0), new(50, 10, 0)));

        // A thing that does stop lines is asked about for far longer.
        by = door;
        Assert.True(doors.Stop(new(50, 0, 0), new(150, 0, 0), out _, out _));
        by = MovingWalls.Passed;

        for (int i = 0; i < 100; i++)
            doors.Stop(new(50, 0, 0), new(150, 0, 0), out _, out _);

        Assert.False(doors.Asleep(door));
        doors.Remove(door);
        Assert.False(doors.Touches(new(50, 0, 0), new(150, 0, 0)));
        Assert.Equal(1, doors.Count);
        Assert.Equal(door, doors.Add(new(200, -20, -20), new(240, 20, 20)));
    }

    [Fact]
    public void Touching_a_box_is_told_for_every_place_and_way()
    {
        var random = new Random(4);
        using var boxes = new MovingWalls();
        var list = new List<(Vector3 Min, Vector3 Max)>();

        for (int i = 0; i < 21; i++)
        {
            Vector3 at = new(800 * random.NextSingle(), 800 * random.NextSingle(), 200 * random.NextSingle()), size = new(33 + 20 * random.NextSingle(), i % 2 == 0 ? 4 : 60, 110);
            boxes.Add(at, at + size);
            list.Add((at, at + size));
        }

        // A bottle is not kept.
        boxes.Add(Vector3.Zero, new(8, 8, 40));
        Assert.Equal(21, boxes.Count);

        for (int i = 0; i < 20000; i++)
        {
            Vector3 from = new(800 * random.NextSingle(), 800 * random.NextSingle(), 200 * random.NextSingle()), to = new(800 * random.NextSingle(), 800 * random.NextSingle(), 200 * random.NextSingle());
            to = i % 5 == 0 ? to with { X = from.X } : i % 7 == 0 ? to with { Y = from.Y, Z = from.Z } : to;
            // Slowly: two hundred places along the line, is one inside a box.
            bool inside = false;

            for (int step = 0; step <= 200 && !inside; step++)
            {
                var at = Vector3.Lerp(from, to, step / 200f);
                inside = list.Any(b => at.X > b.Min.X && at.X < b.Max.X && at.Y > b.Min.Y && at.Y < b.Max.Y && at.Z > b.Min.Z && at.Z < b.Max.Z);
            }

            if (inside)
                Assert.True(boxes.Touches(from, to));
        }

        Assert.False(boxes.Touches(new(0, 0, -50), new(800, 800, -50)));
    }
}
