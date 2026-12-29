# thirty-two: the workbench of the sight test

The plugin's sight test for 32 players lives in [src/Sight](../../src/Sight/README.md). This folder is **not part of the
plugin**: it holds the tools that show how fast and how right that code is, without a game. The numbers are in
[docs/thirty-two.md](../../docs/thirty-two.md).

| Folder | What |
|---|---|
| `Lab/` | Reads maps, makes players walk, and measures. |
| `tests/` | Unit tests over made-up geometry; they need neither a map nor VisBaker. |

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
| `info` | Sizes, load times and the memory it took | |
| `bake` | Writes each map's tree to a file | `out=<folder>` |
| `open` | What a game server would do: checks the map file's mark, maps the tree and checks it | `from=<folder>` |
| `bench` | Time per tick for 5v5, 10v10, 16v16 and 32 all against all, on one thread | `seconds=60` `cold=1` (empties the processor's caches before every tick) `rounds=3` (least of so many) `mode=16v16,32 ffa` `grace=20` `doors=48` (so many made doors, shut) `smokes=4` (so many made smokes, for the whole round) `holes=12` (so many tunnels shot through each). `mode` takes any group, such as `12v12`, `28 ffa` or `14v14 crowd` |
| `compare` | Random pairs against the slow exact method (every triangle, in double precision) | `pairs=4000` |
| `replay` | The same session through today's rule and the new one, both held against the truth | `seconds=60` `players=32` `ffa=1` `seed=7` `crowd=0` `vis=<folder of .awvis tables>` `tell=1` (every tick on which somebody in sight is withheld, and why the two rules differ) |

All take `padding=28`, `lead=0.2`, `distance=48` (the plugin's BoundsPadding, CornerPredictionSeconds, CornerMaxDistance)
and `sidelead=1`. Today's rule uses at most 38 of the padding, as the plugin's older check does. `least=24` leaves solids out that are narrower than that in two directions; `from=<folder>` takes baked
trees instead of building them.

The walkers run, walk, hold corners, jiggle, crouch and jump over the map's navigation mesh at 64 ticks a second; they are
made, not recorded from people. Every twenty seconds a round starts and everybody is put somewhere else at once. With
`crowd` all head for the same part of the map. The benchmark's column `start` is the worst of the first four ticks of a
round, which the other columns leave out.
