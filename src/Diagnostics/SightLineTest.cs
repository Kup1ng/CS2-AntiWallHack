using System.Globalization;
using System.Numerics;
using AntiWallHack.Sight;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;

namespace AntiWallHack;

/// <summary>
/// Test only (<c>awh_sight lines</c>): random lines between places where a player can stand, asked of the tree and of the
/// engine, a few thousand on each tick. A line that the tree stops and the engine lets through would hide somebody who is
/// in sight; each is written down with its place. The other way round only leaves somebody shown.
/// </summary>
internal sealed class SightLineTest(ISwiftlyCore core, SightTree tree, string map, int wanted, int seed)
{
    private const int PerTick = 2000, Told = 40;
    private const float Farthest = 4000;

    private readonly EngineLines engine = new(core);
    private readonly Random random = new(seed);
    private int asked, agree, clear, wrong, things, more, unsure;

    /// <summary>Whether all lines have been asked.</summary>
    public bool Done => asked >= wanted;

    /// <summary>Asks the next lines.</summary>
    public void Tick()
    {
        engine.Between(null, null);

        for (int i = 0; i < PerTick && !Done; i++, asked++)
        {
            var from = Spot() + new Vector3(0, 0, random.Next(2) == 0 ? 64 : 46);
            Vector3 to;

            do
                to = Spot() + new Vector3(0, 0, 2 + 70 * random.NextSingle());
            while (Vector3.DistanceSquared(from, to) > Farthest * Farthest);

            Compare(from, to);
        }

        if (Done)
            core.Logger.LogInformation("{Message}", string.Create(CultureInfo.InvariantCulture,
                $"[awh-sight] lines map={map} seed={seed} asked={asked} both_stop={agree} both_clear={clear} tree_stops_engine_not={wrong} engine_stops_by_thing={things} engine_stops_by_map={more} unsure={unsure}"));
    }

    private void Compare(Vector3 from, Vector3 to)
    {
        int face = tree.Blocker(from, to);
        var answer = engine.Ask(from, to);

        if (answer == EngineAnswer.Unsure)
        {
            unsure++;
        }
        else if (answer == EngineAnswer.Clear)
        {
            if (face < 0)
                clear++;
            else if (++wrong <= Told)
                Tell("tree_stops_engine_not", from, to, face);
        }
        else if (face >= 0)
        {
            agree++;
        }
        else if (engine.By is { Index: > 0 } thing)
        {
            if (++things <= Told / 4)
                core.Logger.LogInformation("{Message}", string.Create(CultureInfo.InvariantCulture, $"[awh-sight] engine_stops_by_thing {thing.DesignerName} #{thing.Index} from {from} to {to} at {engine.Fraction:F4}"));
        }
        else if (++more <= Told)
        {
            Tell("engine_stops_by_map", from, to, face);
        }
    }

    private void Tell(string what, Vector3 from, Vector3 to, int face)
    {
        float fraction = tree.Fraction(from, to);
        string wall = face >= 0 ? $" wall {tree.Wall(face).A} {tree.Wall(face).B} {tree.Wall(face).C}" : "";
        core.Logger.LogInformation("{Message}", string.Create(CultureInfo.InvariantCulture,
            $"[awh-sight] {what} from {from} to {to} length {Vector3.Distance(from, to):F0} tree {fraction:F5} at {from + (to - from) * fraction} engine {engine.Fraction:F5} at {from + (to - from) * engine.Fraction}{wall}"));
    }

    // A place on a face that looks up: a floor, a crate, a roof.
    private Vector3 Spot()
    {
        for (; ; )
        {
            int face = random.Next(tree.Lanes);

            if (!tree.Holds(face))
                continue;

            ref readonly var wall = ref tree.Wall(face);
            var up = Vector3.Cross(wall.B - wall.A, wall.C - wall.A);

            if (up.LengthSquared() < 1 || MathF.Abs(Vector3.Normalize(up).Z) < 0.7f)
                continue;

            float a = random.NextSingle(), b = random.NextSingle();
            return wall.A + (wall.B - wall.A) * a * (1 - b) + (wall.C - wall.A) * a * b;
        }
    }
}
