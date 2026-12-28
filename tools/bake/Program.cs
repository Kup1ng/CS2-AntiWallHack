using System.Globalization;
using AntiWallHack.Baking;

// awh-bake <all|map[,map]> <csgo directory> <output directory>; see the README beside this project.
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

if (args.Length != 3 || !Directory.Exists(Path.Combine(args[1], "maps")) || !Directory.Exists(args[2]))
{
    Console.Error.WriteLine("usage: awh-bake all|<map[,map]> <csgo directory> <output directory>; both directories must exist");
    return 64;
}

return new BakeRun(args[1], args[2], Console.Out).Run(args[0] == "all" ? null : args[0].Split(','));
