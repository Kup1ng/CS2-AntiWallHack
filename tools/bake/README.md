# awh-bake: sight trees from the maps that stand on the machine

The plugin's sight test (`SightTree` in its settings) needs one file per map, `<map>.awsight`: the map's own collision as a
tree of boxes. The files are made from the `.vpk` files of the installed game, so an update of CS2 needs no new release of
the plugin; the tool has to run once after it. It reads the maps and writes the trees. It never starts the game, opens no
connection and changes nothing in the game's folder.

It is in the release archive under `AntiWallHack/bake/` and needs .NET 10, for example the one inside SwiftlyS2:

```sh
<csgo>/addons/swiftlys2/bin/managed/dotnet/dotnet awh-bake.dll all <csgo> <csgo>/addons/swiftlys2/plugins/AntiWallHack/sight
```

| Argument | What |
|---|---|
| `all`, or `de_mirage,de_nuke` | every map people play on (not `*_vanity`, `lobby_*`, `workshop_preview_*`), or these |
| the `csgo` folder | its `maps/*.vpk` are read |
| the output folder | must exist; the plugin looks for `sight/` beside its DLL |

One line a map, the smallest map first, then the counts:

```text
map de_mirage ok 8806976 2.9        bytes and seconds
map de_nuke kept                    its tree is whole and was made from this very map file
map graphics_settings skipped no collision
map de_example failed <reason>      the other maps go on
done 1 1 1 1                        ok, kept, skipped, failed
```

The exit code is 0 when the run came to its end, whatever became of the maps, and 64 when it was called wrongly. A tree is
written as `<map>.awsight.part` and gets its name when it is whole, so a server may be running meanwhile: it takes the new
file at its next map start, or within seconds when it had none. The largest map of CS2 today (rush_001) takes about 2.3 GB of
memory for a moment and gives a file of 335 MB; de_mirage gives 9 MB. The machine of a hoster can read the wanted memory and
the output folder's name in `bake.json`.

## What counts as a wall

Shapes of the collision group `Default` that name no interaction of their own (`Rules.Stops`). Glass, clip brushes, ladders
and what bullets pass name one; bushes are in another group. The VIS tables are baked by the same rule
([tools/visbaker](../visbaker/README.md)). Changing the rule needs a new version of the file format (`SightTreeFile.cs`), so
that no old tree stays in use.

## Building

The map readers are VisBaker's (MIT, ZusDev and ByDexter), compiled in from a checkout with the patches of
[tools/visbaker](../visbaker/README.md) applied; its two packages ZstdSharp (MIT, Oleg Stepanischev) and K4os.Compression.LZ4
(MIT, Milosz Krajewski) are taken from its build. All four licences lie beside the tool.

```sh
dotnet build AwhBake.csproj -c Release -p:VisBakerDir=<VisBaker checkout> -p:VisBakerLibs=<folder with the two dlls>
```
