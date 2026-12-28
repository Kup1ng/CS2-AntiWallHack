using System.Diagnostics;
using System.Globalization;
using AntiWallHack;
using AntiWallHack.Sight;
using AntiWallHack.ThirtyTwo;

// thirty-two <command> <csgo directory> <map[,map]> [name=value ...]; see the README beside this project.
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

if (args.Length < 3)
{
    Console.Error.WriteLine("usage: thirty-two bake|bench|compare|info|open|replay <csgo directory> <map[,map]> [name=value ...]");
    return 64;
}

var options = args.Skip(3).Select(a => a.Split('=', 2)).ToDictionary(p => p[0], p => p.Length > 1 ? p[1] : "1");
string Option(string name, string otherwise) => options.GetValueOrDefault(name, otherwise);
float Number(string name, float otherwise) => float.Parse(Option(name, otherwise.ToString()));
var settings = new SightSettings(Number("padding", 28), Number("lead", 0.2f), Number("distance", 48), Option("sidelead", "1") == "1");

foreach (string name in args[2].Split(','))
{
    long start = Stopwatch.GetTimestamp();

    // What a game server would do: no map is parsed and no tree is built.
    if (args[0] == "open")
    {
        var source = SightSource.Of(Path.Combine(args[1], "maps", name + ".vpk"));
        double hashed = Stopwatch.GetElapsedTime(start).TotalSeconds;
        start = Stopwatch.GetTimestamp();
        using var saved = SightTree.Open(Path.Combine(Option("from", "."), name + ".awsight"), source);
        Console.WriteLine($"{name}: map file hashed in {hashed:F2} s, {saved.Bytes / 1e6:F0} MB opened and checked in {Stopwatch.GetElapsedTime(start).TotalSeconds:F2} s; {GC.GetTotalMemory(true) / 1e6:F1} MB of managed memory in use");
        continue;
    }

    var map = MapSource.Load(args[1], name, Number("least", 0));
    double read = Stopwatch.GetElapsedTime(start).TotalSeconds;
    start = Stopwatch.GetTimestamp();
    using var tree = options.TryGetValue("from", out var baked)
        ? SightTree.Open(Path.Combine(baked, name + ".awsight"), SightSource.Of(Path.Combine(args[1], "maps", name + ".vpk")))
        : new SightTree(map.Sight);
    double built = Stopwatch.GetElapsedTime(start).TotalSeconds;
    var nav = new NavGraph(map.Nav);
    Console.WriteLine($"{name}: {map.Sight.Triangles} triangles, {tree.Faces} faces in {tree.Walls} walls, tree {tree.Bytes / 1e6:F1} MB; read {read:F1} s, built {built:F1} s; walk mesh {nav.Count} of {map.Nav.Count} polygons, {100 * nav.Share:F0} % of the area");

    switch (args[0])
    {
        case "info":
            Console.WriteLine($"  the process held at most {Process.GetCurrentProcess().PeakWorkingSet64 / 1e6:F0} MB");
            break;
        case "bake":
            tree.Save(Path.Combine(Option("out", "."), name + ".awsight"), SightSource.Of(Path.Combine(args[1], "maps", name + ".vpk")));
            break;
        case "bench":
            Bench.Run(map, nav, tree, Number("seconds", 60), Option("cold", "0") == "1", (int)Number("grace", 20), settings, options.GetValueOrDefault("mode"), (int)Number("rounds", 3), (int)Number("doors", 0), (int)Number("smokes", 0), (int)Number("holes", 0));
            break;
        case "compare":
            Compare.Run(map, nav, tree, (int)Number("pairs", 4000), settings, Environment.ProcessorCount);
            break;
        case "replay":
            VisibilityMap? vis = options.TryGetValue("vis", out var tables) ? VisibilityMap.Load(Path.Combine(tables, name + ".awvis"), args[1], name) : null;
            var walkers = new Walkers(nav, tree, (int)Number("seed", 7), Option("crowd", "0") == "1");
            Replay.Run(tree, vis, walkers.Play((int)Number("players", 32), Number("seconds", 60), Option("ffa", "1") == "1"), (int)Number("grace", 20), settings, Environment.ProcessorCount, Option("tell", "0") == "1", options.ContainsKey("tell") ? new BruteForce(map.Triangles) : null);
            break;
        default:
            Console.Error.WriteLine("unknown command " + args[0]);
            return 64;
    }

    map = null;
    GC.Collect();
}

return 0;
