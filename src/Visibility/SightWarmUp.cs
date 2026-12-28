using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using AntiWallHack.Sight;

namespace AntiWallHack;

/// <summary>
/// Runs the sight code on made-up players before the first tick needs it. .NET compiles a method when it is first
/// called, and again, better, once it was called often: done on the game thread, that is a hitch of 30 ms at the first
/// tick with players in it and slow ticks for seconds after. The loader's thread does it here instead.
/// </summary>
internal static class SightWarmUp
{
    private const int Players = 12, Ticks = 100, Rounds = 6;

    // The runtime looks for often-called methods when it has compiled nothing new for 100 ms.
    private const int Pause = 130;

    private static bool done;

    /// <summary>Warms the code up; after the first time in a process there is nothing left to do.</summary>
    public static void Run(SightTree tree, CancellationToken token)
    {
        if (done)
            return;

        CompileAll(token);
        CallWarmUp.Run(typeof(SightWarmUp).Assembly, "SwiftlyS2", token);

        // Doors beside the players, and an engine that says what they stop, so that their shapes are learnt and used too.
        var doors = new Pose[Players];
        using var moving = new MovingWalls { Stops = (from, to) => Array.FindIndex(doors, d => d.Meets(from, to)) is var by and >= 0 ? new Halt(by, 0.5f) : new Halt(MovingWalls.Passed) };
        var smokes = new SmokeWalls();
        using var field = new SightField(tree, Players, new SightSettings(), moving) { Smokes = smokes };
        var random = new Random(1);
        var players = new PlayerState[Players];
        var ways = new Vector3[Players];
        var smoke = Ball();

        for (int round = 0; round < Rounds; round++)
        {
            Place(tree, random, players, ways);
            moving.Clear();

            for (int i = 0; i < Players; i++)
            {
                doors[i] = Pose.Of(players[i].Origin + ways[i], players[i].Origin + ways[i] + new Vector3(64, 8, 100));
                moving.Add(doors[i], new ThingShape());
            }

            for (int tick = 0; tick < Ticks; tick++)
            {
                token.ThrowIfCancellationRequested();
                SmokeOcclusion.Prepare(smoke);
                moving.BeginTick();
                moving.Learn(256, 256);
                smokes.BeginTick();
                smokes.Add(smoke);
                field.BeginTick();

                for (int i = 0; i < Players; i++)
                {
                    players[i] = players[i] with { Origin = players[i].Origin + ways[i] / 64, Eye = players[i].Eye + ways[i] / 64 };
                    field.Set(i, in players[i]);
                }

                for (int viewer = 0; viewer < Players; viewer++)
                    for (int target = viewer % 2 == 0 ? 1 : 0; target < Players; target += 2)
                        field.Look(viewer, target);
            }

            smoke.Center = players[0].Eye + new Vector3(200, 0, 0);
            token.WaitHandle.WaitOne(Pause);
        }

        done = true;
    }

    // Players beside walls picked at random: the places a map's players come to.
    private static void Place(SightTree tree, Random random, PlayerState[] players, Vector3[] ways)
    {
        for (int i = 0; i < players.Length; i++)
        {
            int face = -1;

            for (int attempt = 0; attempt < 200 && face < 0; attempt++)
                face = tree.Blocker(Somewhere(random), Somewhere(random));

            var feet = Vector3.Zero;

            if (face >= 0)
            {
                ref readonly var wall = ref tree.Wall(face);
                var side = Vector3.Cross(wall.B - wall.A, wall.C - wall.A);
                feet = (wall.A + wall.C) / 2 + (side.LengthSquared() > 0 ? Vector3.Normalize(side) : Vector3.UnitZ) * 60;
            }

            var (sin, cos) = MathF.SinCos(random.NextSingle() * MathF.Tau);
            ways[i] = i % 3 == 0 ? Vector3.Zero : new Vector3(cos, sin, 0) * 240;
            players[i] = new PlayerState(feet, feet + new Vector3(0, 0, 64), new(-16, -16, 0), new(16, 16, 72), ways[i], new(cos, sin, 0), 0, (ulong)(i % 2 * 8));
        }
    }

    private static Vector3 Somewhere(Random random) => new(8000 * random.NextSingle() - 4000, 8000 * random.NextSingle() - 4000, 1000 * random.NextSingle() - 500);

    // A smoke as dense as the game's in the middle and thinner outwards.
    private static SmokeVolume Ball()
    {
        var volume = new SmokeVolume { Age = 8 };

        for (int x = 0; x < 32; x++)
            for (int y = 0; y < 32; y++)
                for (int z = 0; z < 32; z++)
                    volume.Density[SmokeOcclusion.Morton(x, y, z)] = Math.Max(0, 90 - 10 * new Vector3(x - 15.5f, y - 15.5f, z - 15.5f).Length());

        return volume;
    }

    // Every method of the plugin once, so that no tick waits for a first compilation. Methods that cannot be compiled
    // on their own (generic, or of a library this machine does not have) are left to their first call.
    private static void CompileAll(CancellationToken token)
    {
        const BindingFlags Own = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        foreach (var type in typeof(SightWarmUp).Assembly.GetTypes())
        {
            if (type.ContainsGenericParameters)
                continue;

            foreach (var method in type.GetMethods(Own).Cast<MethodBase>().Concat(type.GetConstructors(Own)))
            {
                token.ThrowIfCancellationRequested();

                if (method.IsAbstract || method.ContainsGenericParameters || (method.Attributes & MethodAttributes.PinvokeImpl) != 0)
                    continue;

                try
                {
                    RuntimeHelpers.PrepareMethod(method.MethodHandle);
                }
                catch (Exception)
                {
                    // It will be compiled when it is called.
                }
            }
        }
    }
}
