using System.Diagnostics;
using System.Globalization;
using AntiWallHack;
using AntiWallHack.Sight;
using AntiWallHack.ThirtyTwo;

// thirty-two <command> <csgo directory> <map[,map]> [name=value ...]; see the README beside this project.
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

if (args.Length < 3)
{
    Console.Error.WriteLine("usage: thirty-two bench|compare|replay|info <csgo directory> <map[,map]> [name=value ...]");
    return 64;
}

var options = args.Skip(3).Select(a => a.Split('=', 2)).ToDictionary(p => p[0], p => p.Length > 1 ? p[1] : "1");
string Option(string name, string otherwise) => options.GetValueOrDefault(name, otherwise);
float Number(string name, float otherwise) => float.Parse(Option(name, otherwise.ToString()));
var settings = new SightSettings(Number("padding", 28), Number("lead", 0.2f), Number("distance", 48), Option("sidelead", "1") == "1");

foreach (string name in args[2].Split(','))
{
    long before = GC.GetTotalAllocatedBytes(), start = Stopwatch.GetTimestamp();
    var map = MapSource.Load(args[1], name);
    double read = Stopwatch.GetElapsedTime(start).TotalSeconds;
    start = Stopwatch.GetTimestamp();
    using var tree = new SightTree(map.Sight);
    double built = Stopwatch.GetElapsedTime(start).TotalSeconds;
    var nav = new NavGraph(map.Nav);
    Console.WriteLine($"{name}: {map.Sight.Triangles} triangles, {tree.Faces} faces in {tree.Walls} walls, tree {tree.Bytes / 1e6:F1} MB; read {read:F1} s, built {built:F1} s; walk mesh {nav.Count} of {map.Nav.Count} polygons, {100 * nav.Share:F0} % of the area");

    switch (args[0])
    {
        case "info":
            break;
        case "bench":
            Bench.Run(map, nav, tree, Number("seconds", 60), Option("cold", "0") == "1", (int)Number("grace", 20), settings, options.GetValueOrDefault("mode"), (int)Number("rounds", 3));
            break;
        case "compare":
            Compare.Run(map, nav, tree, (int)Number("pairs", 4000), settings, Environment.ProcessorCount);
            break;
        case "replay":
            AntiWallHack.VisibilityMap? vis = options.TryGetValue("vis", out var tables) ? VisibilityMap.Load(Path.Combine(tables, name + ".awvis"), args[1], name) : null;
            var walkers = new Walkers(nav, tree, (int)Number("seed", 7), Option("crowd", "0") == "1");
            Replay.Run(tree, vis, walkers.Play((int)Number("players", 32), Number("seconds", 60), Option("ffa", "1") == "1"), (int)Number("grace", 20), settings, Environment.ProcessorCount, Option("tell", "0") == "1");
            break;
        default:
            Console.Error.WriteLine("unknown command " + args[0]);
            return 64;
    }

    map = null;
    GC.Collect();
}

return 0;
