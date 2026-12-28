using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.Intrinsics;
using AntiWallHack.Sight;

namespace AntiWallHack.ThirtyTwo;

/// <summary>
/// Times the design's whole sight work of a tick over made paths, on one thread. Every session is played several times
/// and the least time of each tick counts: the work is the same every time, so what differs is other programs' doing.
/// </summary>
internal static class Bench
{
    /// <summary>One group of players.</summary>
    public readonly record struct Mode(string Name, int Players, bool Ffa, bool Crowd);

    /// <summary>The groups the owner asked about.</summary>
    public static readonly Mode[] Modes =
    [
        new("5v5", 10, false, false), new("10v10", 20, false, false), new("16v16", 32, false, false), new("32 ffa", 32, true, false),
        new("16v16 crowd", 32, false, true), new("32 ffa crowd", 32, true, true),
    ];

    /// <summary>Reads a group: "14v14" or "28 ffa", with " crowd" behind it when all head for the same part of the map.</summary>
    public static Mode Read(string name)
    {
        bool crowd = name.EndsWith(" crowd", StringComparison.Ordinal);
        string group = crowd ? name[..^6] : name;
        bool ffa = group.EndsWith(" ffa", StringComparison.Ordinal);
        int side = int.Parse(ffa ? group[..^4] : group[..group.IndexOf('v', StringComparison.Ordinal)], CultureInfo.InvariantCulture);
        return new(name, ffa ? side : 2 * side, ffa, crowd);
    }

    /// <summary>
    /// Runs every mode, or those named in <paramref name="only"/>. Every one of the <paramref name="smokes"/> has <paramref name="holes"/>
    /// tunnels shot through it, as machine guns leave them. With <paramref name="cold"/> the processor's caches are emptied before each tick, which is what
    /// the game's own work between two of our turns does at worst.
    /// </summary>
    public static void Run(MapSource map, NavGraph nav, SightTree tree, float seconds, bool cold, int grace, SightSettings settings, string? only, int rounds, int doors, int smokes, int holes)
    {
        Console.WriteLine($"{map.Name}: {(cold ? "caches emptied before every tick" : "warm caches")}, {seconds:F0} s of play, 64 ticks a second, least of {rounds} rounds, one thread, Vector512 {(Vector512.IsHardwareAccelerated ? "on" : "off")}");
        Console.WriteLine("  mode          pairs/tick hidden% walks/tick  most covers/tick |  mean us    p50    p95    p99  p99.9    max  start");

        // Made doors at random places of the map, shut and solid: every line that touches one would be asked of the engine.
        var random = new Random(41);
        var boxes = Enumerable.Range(0, doors).Select(i => (At: nav.Place(random).At, Along: i % 2 == 0)).Select(d => (Min: d.At - (d.Along ? new Vector3(32, 2, 0) : new Vector3(2, 32, 0)), Max: d.At + (d.Along ? new Vector3(32, 2, 110) : new Vector3(2, 32, 110)))).ToArray();

        foreach (var mode in only == null ? Modes : only.Split(',').Select(Read))
        {
            var session = new Walkers(nav, tree, 32 + mode.Players, mode.Crowd).Play(mode.Players, seconds, mode.Ffa);
            // Smokes stand where the first players are in the middle of each round, all of them for the whole round.
            SmokeVolume[][] clouds = [.. Enumerable.Range(0, session.States.Length / session.Round + 1).Select(r => Enumerable.Range(0, smokes)
                .Select(i => MadeSmoke.At(session.States[Math.Min(session.States.Length - 1, r * session.Round + session.Round / 2)][i * 5 % mode.Players].Origin, 100 * r + i, holes)).ToArray())];
            Measure(session, tree, grace, settings, boxes, clouds, cold: false, 256);
            var (times, sum) = Measure(session, tree, grace, settings, boxes, clouds, cold, int.MaxValue);

            for (int round = 1; round < rounds; round++)
            {
                var again = Measure(session, tree, grace, settings, boxes, clouds, cold, int.MaxValue).Times;

                for (int i = 0; i < times.Length; i++)
                    times[i] = Math.Min(times[i], again[i]);
            }

            // The first ticks of a round, for which nothing is remembered yet, stand alone.
            double n = times.Length, start = times.Where((_, tick) => tick % session.Round < Start).Max();
            times = [.. times.Where((_, tick) => tick % session.Round >= Start).Order()];
            double At(double share) => times[Math.Min(times.Length - 1, (int)(share * times.Length))];
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  {mode.Name,-13} {sum.Pairs / n,8:F0} {100.0 * sum.Hidden / Math.Max(1, sum.Pairs),7:F1} {sum.Walks / n,10:F1} {sum.MostWalks,5} {sum.Covers / n,10:F0}  | {times.Average(),8:F1} {At(0.5),6:F0} {At(0.95),6:F0} {At(0.99),6:F0} {At(0.999),6:F0} {times[^1],6:F0} {start,6:F0}{(sum.Undecided > 0 ? $"  undecided {sum.Undecided} in {sum.UndecidedTicks} ticks" : "")}{(doors > 0 ? $"  engine lines {sum.Asked / n:F1}, most {sum.MostAsked}" : "")}{(smokes > 0 ? $"  hidden by smoke {sum.InSmoke / n:F1}, smoke walks {sum.SmokeWalks / n:F0}" : "")}{(sum.Allocated > 0 ? $"  {sum.Allocated} bytes allocated" : "")}"));
        }
    }

    // Ticks that count as the start of a round (every twenty seconds here).
    private const int Start = 4;

    private struct Totals
    {
        public long Pairs, Hidden, Walks, MostWalks, Covers, Undecided, UndecidedTicks, Allocated, Asked, MostAsked, InSmoke, SmokeWalks;
    }

    private static (double[] Times, Totals Sum) Measure(Session session, SightTree tree, int grace, SightSettings settings, (Vector3 Min, Vector3 Max)[] doors, SmokeVolume[][] clouds, bool cold, int most)
    {
        int players = session.Teams.Length, ticks = Math.Min(most, session.States.Length);
        using var moving = new MovingWalls { Stops = (_, _) => new Halt(MovingWalls.Other, 0.5f) };
        var smoke = new SmokeWalls();
        using var field = new SightField(tree, players, settings, doors.Length > 0 ? moving : null) { Smokes = clouds[0].Length > 0 ? smoke : null };
        var clock = new Clock(players, grace, everyTick: true);
        var times = new double[ticks];
        var sum = new Totals();
        long withheld = 0, before = GC.GetAllocatedBytesForCurrentThread();

        for (int tick = 0; tick < ticks; tick++)
        {
            if (cold)
                EmptyCaches();

            var states = session.States[tick];
            long start = Stopwatch.GetTimestamp();
            field.BeginTick();
            moving.BeginTick();
            moving.Clear();

            foreach (var (min, max) in doors)
                moving.Add(min, max);

            smoke.BeginTick();

            // The plugin prepares every smoke anew on every tick, and so does this.
            foreach (var volume in clouds[tick / session.Round])
            {
                SmokeOcclusion.Prepare(volume);
                smoke.Add(volume);
            }

            for (int i = 0; i < players; i++)
                field.Set(i, in states[i]);

            for (int i = 0; i < players; i++)
            {
                // Another viewer goes first on every tick, so that no pair is always the one the allowance misses.
                int viewer = (i + tick) % players;

                for (int target = 0; target < players; target++)
                {
                    if (!session.Enemy(viewer, target))
                        continue;

                    var sight = field.Look(viewer, target);

                    if (sight != SightAnswer.Stopped)
                        clock.Seen(viewer, target, tick);
                    else if (clock.Over(viewer, target, tick))
                        withheld++;
                }
            }

            times[tick] = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            var c = field.Counts;
            sum.Pairs += c.Pairs;
            sum.InSmoke += c.InSmoke;
            sum.SmokeWalks += smoke.Walks;
            sum.Asked += moving.Asked;
            sum.MostAsked = Math.Max(sum.MostAsked, moving.Asked);
            sum.Hidden += c.Hidden;
            sum.Walks += c.Walks;
            sum.MostWalks = Math.Max(sum.MostWalks, tick % session.Round < Start ? 0 : c.Walks);
            sum.Covers += c.Covers;
            sum.Undecided += c.Undecided;
            sum.UndecidedTicks += c.Undecided > 0 ? 1 : 0;
        }

        sum.Allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        GC.KeepAlive(withheld);
        return (times, sum);
    }

    // Larger than this PC's 96 MB of third-level cache.
    private static readonly long[] Rubbish = new long[160 * 1024 * 1024 / 8];

    private static void EmptyCaches()
    {
        var all = Rubbish;

        for (int i = 0; i < all.Length; i += 8)
            all[i]++;
    }
}
