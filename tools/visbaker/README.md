# VisBaker for newer map files

[VisBaker](https://github.com/ZusDev/VisBaker) by ZusDev makes the VIS tables this plugin reads (`resources/maps/<map>.awvis`). Version 1.0.0 (commit `8ec57e12`) stops at map files compiled since December 2026 with `Unknown KV3 type: 26`.

`kv3-uint32-constants.patch` adds the two missing value types to its reader (`Source2/Kv3Binary.cs`): 26 is the constant 0 and 27 the constant 1, both as uint32 and both without any data of their own. Nothing else is changed.

`wall-rule.patch` changes what counts as a wall (`Source2/WorldBvh.cs`, `Solid`): only shapes of the collision group `Default` that name no interaction. Version 1.0.0 looks at the interactions alone and so takes the bushes of de_train (411 shapes of the group `ConditionallySolid`) for walls, behind which players were hidden although they can be seen. The sight trees are baked by the same rule ([tools/bake](../bake/README.md)). Of the maps released here only de_train's table changes.

```sh
git clone https://github.com/ZusDev/VisBaker && cd VisBaker && git checkout 1.0.0
git apply --ignore-whitespace /path/to/kv3-uint32-constants.patch /path/to/wall-rule.patch   # its files have CRLF line ends
dotnet build -c Release
dotnet bin/Release/net10.0/VisBaker.dll <game/csgo directory> de_mirage 12
```

The table is written to `<game/csgo directory>/addons/antiwallhack/vis/<map>.awvis`. Point it at a folder that holds copies of the `maps/<map>.vpk` files, not at a running server. The output does not depend on the number of threads.

The patches quote a few lines of VisBaker, which is under the MIT license: `LICENSE.VisBaker` (ZusDev) and `LICENSE.ByDexter` (its Source 2 file readers).
