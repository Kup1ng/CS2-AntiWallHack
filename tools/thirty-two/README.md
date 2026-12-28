# thirty-two: the sight test for 32 players, as a prototype with its proof

This folder is **not part of the plugin** and changes nothing in it. It holds a ray caster of our own over the map's
collision geometry, a way to use it for every pair of players on every tick, and the tools that show how fast and how
right it is. What it is for, the numbers and the steps to bring it into the plugin are in
[docs/thirty-two.md](../../docs/thirty-two.md).

## Parts

| Folder | What |
|---|---|
| `Sight/` | What would move into the plugin. No reference to the engine, to files or to VisBaker. |
| `Lab/` | Reads maps, makes players walk, and measures. Stays here. |
| `tests/` | Unit tests over made-up geometry; they need neither a map nor VisBaker. |

`Sight/`, from the bottom up:

- `FaceList`: the map's faces. Each stops lines from its front only, so an eye inside a solid sees out.
- `SightTreeBuilder`, `SightTree`: an eight-wide box tree in native memory. `Blocker(from, to)` gives the face that stops a
  line, or -1. The test is watertight where faces meet.
- `WallGrower`: joins the faces of one flat wall into large convex quads. The tree does not use them for its answers; they
  are what a pair of players remembers.
- `BodyPoints`: the points of a player that lines are tried to. The first twelve are the plugin's own.
- `PairWalls`: for each ordered pair the eight walls that stopped its lines last, tested against all points at once.
- `MovingWalls`: boxes of doors, breakable things and props; only a line that touches one is worth asking the engine about.
- `SightField`: all of it together. `BeginTick`, `Set` for every player, `Look` for every pair.

## Building

The map readers are VisBaker's (MIT, ZusDev and ByDexter), compiled in from a checkout with
[the patch beside it](../visbaker/README.md) applied; its two packages (ZstdSharp, K4os.Compression.LZ4) are taken from its
build.

```
dotnet build ThirtyTwo.csproj -c Release -p:VisBakerDir=<VisBaker checkout> -p:VisBakerLibs=<folder with its two dlls>
dotnet run --project tests -c Release
```

## Using

`thirty-two <command> <csgo directory> <map[,map]> [name=value ...]`. It only reads the maps' `.vpk` files; the game is
never started.

| Command | What | Options |
|---|---|---|
| `info` | Sizes and load times | |
| `bench` | Time per tick for 5v5, 10v10, 16v16 and 32 all against all, on one thread | `seconds=60` `cold=1` (empties the processor's caches before every tick) `rounds=3` (least of so many) `mode=16v16` `grace=20` |
| `compare` | Random pairs against the slow exact method (every triangle, in double precision) | `pairs=4000` |
| `replay` | The same session through today's rule and the new one, both held against the truth | `seconds=60` `players=32` `ffa=1` `seed=7` `crowd=0` `vis=<folder of .awvis tables>` `tell=1` (every tick on which somebody in sight is withheld) |

All take `padding=28`, `lead=0.2`, `distance=48` (the plugin's BoundsPadding, CornerPredictionSeconds, CornerMaxDistance)
and `sidelead=1`.

`crowd` lets the players meet in the middle of the map rather than spread out. The walkers run, walk, hold corners, jiggle,
crouch and jump over the map's navigation mesh at 64 ticks a second; they are made, not recorded from people.
