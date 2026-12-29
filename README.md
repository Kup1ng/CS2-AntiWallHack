<div align="center">

<img width="96" height="auto" alt="332" src="https://github.com/user-attachments/assets/87ce35ec-7e90-4a0e-a61b-09e184a05bca" />

  
# CS2-AntiWallHack

### A Counter-Strike 2 AntiWallHack plugin built on SwiftlyS2.

**It does not detect cheats, issue bans or replace a complete anti-cheat system.**

[![Protection](https://img.shields.io/badge/protection-WallHack-6f42c1?style=for-the-badge)](#features)
[![Framework](https://img.shields.io/badge/framework-SwiftlyS2-2ea44f?style=for-the-badge)](https://github.com/swiftly-solution/swiftlys2)
[![License](https://img.shields.io/badge/license-GNU%20GPL%20v3-2ea44f?style=for-the-badge)](LICENSE)
[![Discord](https://img.shields.io/badge/Discord-Join-5865F2?style=for-the-badge&logo=discord&logoColor=white)](https://discord.gg/d5uvMmUpuE)
[![Buy Me a Coffee](https://img.shields.io/badge/Buy_Me_a_Coffee-Support_Development-FFDD00?style=for-the-badge&logo=buy-me-a-coffee&logoColor=000000)](https://buymeacoffee.com/cs4fun)

This AC feature is taken from [CS2 AntiCheat Defense](https://github.com/ZusDev/CS2-Anticheat-Defense)
</div>

## Showcase

<table>
<tr>
<td width="50%" align="center">
<img src="img/AntiWallHack_showcase_de_mirage.gif" width="100%" alt="CS2 AntiWallHack blocking wallhack on Mirage"><br>
<strong>Showcase on Mirage</strong>
</td>
<td width="50%" align="center">
<img src="img/AntiWallHack_showcase_de_dust2.gif" width="100%" alt="CS2 AntiWallHack blocking wallhack on Dust2"><br>
<strong>Showcase on Dust2</strong>
</td>
</tr>
</table>

### A wallhack cannot render player data that has not been transmitted by the server.

AntiWallHack aims to reduce the enemy information available to wallhacks. When an enemy is completely hidden behind solid cover, the plugin can stop sending that enemy and their equipment to a player's game client. Once a visibility check finds a clear path, normal transmission is allowed again.

<img src="img/awh.png" width="1200" alt="ACD (AntiCheat Defense)">

</div>

---

> [!NOTE]
> Dead or spectator viewers, warmup, freeze time and ended rounds are not filtered. Teammates are not filtered unless `FilterTeammates` is true or the server sets `mp_teammates_are_enemies` (free for all). Bots can be targets, but the plugin does not filter what bot viewers receive. Enemies outside the selected nearest group are left untouched.

## Requirements

- [SwiftlyS2](https://github.com/swiftly-solution/swiftlys2)

## Features

- **Checks solid cover** with a ray caster of its own over the map's collision geometry, or with the game's line-tracing API where a map has no sight tree.
- **Anticipates movement** to help reduce sudden appearances around corners.
- **Keeps recently visible enemies available briefly** to reduce flickering.

## How it works

1. **Check for a clear path.** Rays run from the viewer's eyes to several points around each selected enemy.
2. **Check ahead when moving.** Additional rays use estimated future positions based on current movement speed and direction.
3. **Keep visible enemies available.** One clear or uncertain result is enough to allow normal transmission.
4. **Hide fully blocked enemies.** If every tested path is blocked and the grace period has expired, the plugin withholds that enemy and their collected equipment from that viewer.

With a sight tree for the map, every pair of players is checked anew on every tick of the server, with 48 to 80 points on each enemy; the grace period then only puts off the hiding. Without one the older check runs: 12 points, the engine's own traces, and a limit of 4,096 of them in a tick. In doubt an enemy is shown, in both.

Doors, crates and other things that move are not in the tree. The plugin asks the engine once for their shape and uses it like a wall for as long as the thing stands still and whole; what it does not know, it asks the engine line by line. It does not take clip brushes and other things that nobody can see for walls.

## How to bake map visibility

VisBaker is published separately at [VisBaker](https://github.com/ZusDev/VisBaker).
You do not need to download the AntiWallHack source project to build this tool.

<img src="img/wh.png" width="1200" alt="ACD (AntiCheat Defense)">

## Sight trees (fork)

A sight tree is a map's own collision in a form the plugin can look through quickly: one file per map, `sight/<map>.awsight` beside the plugin's DLL. The release holds no trees but the tool that makes them from the maps on your machine, [`bake/`](tools/bake/README.md):

```sh
<csgo>/addons/swiftlys2/bin/managed/dotnet/dotnet awh-bake.dll all <csgo> <csgo>/addons/swiftlys2/plugins/AntiWallHack/sight
```

It takes one to three minutes and up to 2.3 GB of memory for all maps of the game, which make 1.7 GB of files. Run it again after an update of CS2: it keeps what still fits. A tree belongs to one exact `.vpk`; the plugin refuses any other and any damaged one. Several servers of a machine should open the same files (mounted, not copied): then the memory is used once. Never write over a tree while a server may be using it: put the new file beside it under another name and rename it, as the tool does.

The plugin says once for each map start which way it goes:

```text
[AntiWallHack] Sight tree active for <map>
[AntiWallHack] No sight tree for <map>: <reason>; the older check is used
```

A tree that turns up while the map runs is taken into use within seconds. While a tree is in use, the plugin asks the engine about one line a tick that the tree says is stopped. If the engine lets too many of them through, the plugin goes back to the older check on that map by itself and writes the second line. It does the same after an error in the new check. **From about 20 players on the older check costs too much time on one core**, so watch for that line on a full server.

## Installation

1. Get the packaged `AntiWallHack.zip`.
2. Extract to your server's swiftlys2/plugins/ directory.
3. Make the sight trees (above). Without them the plugin works, by the older check.
4. Restart the server.

The server files should look like this:

```text
game/csgo/addons/swiftlys2/
├── plugins/
│   └── AntiWallHack/
│       ├── AntiWallHack.dll
│       ├── bake/                 the tool that makes the sight trees
│       ├── resources/maps/       VIS tables, for the older check
│       └── sight/                <map>.awsight, made by the tool
└── config/
    └── plugins/
        └── AntiWallHack/
            └── config.jsonc
```

## Configuration

```text
addons/swiftlys2/config/plugins/AntiWallHack/config.jsonc
```

The included config.jsonc contains:

```jsonc
{
  "Enabled": true,
  "Debug": false,
  "FilterTeammates": false,
  "SmokeOcclusion": true,
  "VisibleGraceTicks": 20,
  "BoundsPadding": 28,
  "CornerPrediction": true,
  "CornerPredictionSeconds": 0.2,
  "CornerMaxDistance": 48,
  "SightTree": "auto"
}
```

`SightTree` is `auto` (a sight tree where the map has one) or `off` (always the older check, as in 1.0.5; what differs above a padding of 38 is told below). `false` is `off` too; anything else counts as `auto`.

### Adjusting corner pop-in

Larger `BoundsPadding` and `CornerPrediction` values can make enemies available earlier. A longer `VisibleGraceTicks` period delays hiding them again. These settings trade stricter hiding for smoother appearances and prediction is an estimate not a guarantee.

For players who still see enemies pop in, the author suggests:

```jsonc
  "BoundsPadding": 48,
  "CornerPredictionSeconds": 0.2,
  "CornerMaxDistance": 64
```

With a sight tree there is less to adjust: many more points are tried, a ducked viewer is also checked from standing height, and a viewer whose connection needs more than 50 ms for a round trip a tenth of a second further along.

A sight tree takes `BoundsPadding` as it is set. The older check uses at most 38 of it, for its VIS tables and for its rays: the tables are baked for a body with a margin of up to 38 units, and for a wider one "cannot be seen from here" is not proven. Up to 1.0.6 a higher value left the tables without use on every map without a tree, so that every viewer-enemy pair had to be traced; since 1.0.7 it only stops at 38 there. So 48 is fine with and without trees.

## Performance

Time of the whole plugin on the game's thread, in milliseconds a tick, average / worst: bots in a fight with machine guns and smokes, everybody a viewer, 20 seconds each, the two ways side by side on the same server machine.

| Bots | de_dust2, sight tree | de_dust2, older check | de_inferno, sight tree | de_inferno, older check |
|---|---|---|---|---|
| 10 | 0.2 / 0.8 | 1.7 / 6.7 | 0.5 / 3.9 | 2.7 / 5.7 |
| 20 | 0.7 / 1.6 | 2.3 / 7.9 | 0.5 / 3.0 | 7.6 / 16.3 |
| 24 | 1.2 / 1.9 | 5.4 / 11.6 | 0.9 / 1.6 | 9.5 / 16.8 |
| 28 | 1.0 / 1.6 | 9.9 / 17.5 | 1.3 / 2.3 | 13.7 / 21.7 |
| 30 | 1.2 / 2.5 | 10.6 / 15.1 | 1.4 / 5.1 | 12.5 / 25.3 |

The server kept its 64 ticks a second at every count with the sight tree. With the older check it fell to 58 on de_dust2 and to 40 on de_inferno, in the slowest five seconds with 28 bots.

The last build, measured later on de_dust2 and on de_cache, the heaviest map, had 1.2 / 3.0 and 1.6 / 3.6 with 30 bots, 1.0 / 2.7 and 1.4 / 4.1 with 28, and at most 4.1 while rounds started one after another. A memory collection of .NET (1 to 3 ms, three to five times in six minutes) can come on top. The very first tick with living players takes 5.5 to 7.5 ms. Not measured: more than 30 players, and people instead of bots. How it works, what was measured and what was not: [docs/thirty-two.md](docs/thirty-two.md).

The rest of this section is about the older check.

Open paths can finish after one ray, fully blocked enemies can need all 12 sample rays, plus another 12 for predicted positions when players move.

The plugin reuses visibility decisions within the same tick. If the shared trace budget runs out, it leaves affected enemies available instead of hiding them without a completed check. A smaller budget can reduce trace work but also reduce filtering coverage.

For 32 players (16 against 16, or all against all) those rays are too many for one core. That is what the sight trees are for.

## Fork base: release 1.0.5 and the author's newer 1.0.5 build

This fork follows ZusDev's **newer 1.0.5 build** of 2026-12-03 (see below), on top of **release 1.0.5** (`AntiWallHack.zip` of the 1.0.5 GitHub release), not the source on GitHub. The 1.0.5 source is not published, and the GitHub source (commit 94270dd) is not what the 1.0.4 release was built from either. The release DLLs were decompiled with ilspycmd (the plugin is GPL-3.0, so its code may be studied and ported) and compared with a build of 94270dd decompiled the same way. In this README and in the code comments, "upstream" means the 1.0.5 release, and since `1.0.5-ace.2` the newer 1.0.5 build where the comments say so.

What 1.0.4 already had over 94270dd:

- each viewer-enemy check needs both players live and complete, and a live **bot** target is also checked in the other direction (the bot as viewer). A clear line from the bot to the human keeps the bot visible to that human for the grace window;
- more Linux server binaries on the smoke list.

What 1.0.5 adds over 1.0.4, all ported:

- `FilterTeammates` (default `false`), also on when `mp_teammates_are_enemies` is `1` or `true`; a change resets the filter;
- `BoundsPadding` default 32 (was 28);
- player spawn, death and disconnect invalidate only that player instead of resetting the whole filter (round start and end, map changes and freeze time still reset everything);
- the check no longer needs the viewer's own attachments to be complete (only the target's);
- on map load, an engine map name is resolved against the game files (stock map or workshop id), and a map already resolved is kept;
- the CheckTransmit vtable index comes from SwiftlyS2's gamedata entry `CSource2GameEntities::CheckTransmit` (1..128, else the plugin does not load);
- HE detonations are recorded only while the filter runs; a reset also empties the trace's ignore lists;
- the attachment walk refuses a null node; snapshots are pooled; the VIS loader's worker thread is kept off the game thread's CPU on Linux;
- reworded log lines and a longer smoke binary list.

What the newer 1.0.5 build adds over the 1.0.5 release, all ported. The author gave this build to the owner on 2026-12-03, still labelled 1.0.5 and not on GitHub yet (`AntiWallHack.zip`, sha256 `8b229c5ec4f45b2c9da354e657299fbfc5a1f948a9fac384d18fde74f21a0e22`); its DLL was decompiled the same way:

- new defaults `BoundsPadding` 28, `CornerPredictionSeconds` 0.2, `CornerMaxDistance` 48 (the default config file is written with CRLF line breaks);
- a human viewer's corner lead is compensated for its connection's latency (`NetChannel.EngineLatency`, read once per viewer per tick): up to 0.2 s of latency adds up to 0.1 s of lead time (at most 0.2 s) and up to 16 units of distance (at most the larger of the setting and 48). Bots get none. Predicted smoke samples use the compensated lead time;
- the sample boxes are padded at most 8 units above the head (the sides keep the full padding);
- the ignore list's addresses are kept in a hash set (the fork keeps its own exact scan, which answers the same question);
- every pass first checks that the engine's map name and workshop id still resolve to the loaded map identity; a different one switches the map, none resets the filter; a workshop map named without its workshop path keeps its identity; with `Debug` on, each new identity line is logged once (the fork skips the resolve when the engine's names and the loaded identity repeat; on a map without a VIS file every pass still checks that the map's `.vpk` exists, as in that build);
- on map load, a workshop path whose identity differs from the current one is resolved again;
- one more Linux server binary on the smoke list (41630264);
- the release zip also ships a `de_cbble` VIS file.

The 1.0.5 release notes also mention an `mp_playerid` change. It is not in the 1.0.5 DLL (its only convar reads are `sv_enable_donttransmit` and `mp_teammates_are_enemies`), so the fork does not have it.

What the fork keeps different from the newer 1.0.5 build:

- speed work that withholds exactly what that build withholds, at a `BoundsPadding` of up to 38 (each equivalence is explained in the code comments, and `awh_compare` checks it on a live server);
- above 38 the older check goes on with a padding of 38 and its VIS table, where that build drops the table and traces every pair;
- the smoke layout proof below instead of the binary list (the list only labels the log line);
- test-only diagnostics: `awh_perf`, `awh_test_bot_viewers`, `awh_compare`, `awh_smoke_probe`, `awh_peek`.

The plugin version is `<number>-csclub.N` since `1.0.7-csclub.1`. The number is the fork's own from 1.0.6 on, N counts the releases with the same number. Earlier releases had the suffix `-ace.N`.

## VIS tables of this fork's releases

A VIS table belongs to one exact build of a map's `.vpk` (its size and hash are in the table's header). When a CS2 update ships a newer file of a map, the plugin refuses the old table (`VIS validation failed: VIS source size changed`) and hides nobody on that map until a new table is there.

`1.0.5-ace.3` changes only data: new tables for `de_mirage`, `de_inferno` and `de_cache`, baked from the map files of CS2 1.42.0.2 (December 16, 2026). The other nine tables are the ones of `1.0.5-ace.2` and are still valid on that build. The plugin's code is the same but for its version.

The tables were made with ZusDev's [VisBaker](https://github.com/ZusDev/VisBaker) 1.0.0 (MIT) and one small addition: these three map files store some numbers with two KV3 value types VisBaker 1.0.0 does not know (26 and 27, the constants 0 and 1 as uint32), so it stops at them with `Unknown KV3 type: 26`. The addition and how to build it are in [`tools/visbaker`](tools/visbaker). With it, VisBaker still makes the nine other tables byte for byte as they were released.

`1.0.6-ace.1` changes the table of `de_train`: its bushes no longer count as walls (`wall-rule.patch`, the same rule as for the sight trees). With that patch the eleven other tables come out byte for byte as they were. The tables are used only where a map has no sight tree. `1.0.7-csclub.1` has the same tables.

## Smoke filtering on new CS2 builds (fork)

Upstream turns smoke filtering off on any server binary it has not checked by hand, so every CS2 update leaves smokes hiding nobody until a new release. This fork keeps smoke filtering on and makes every smoke prove that the private smoke data is still where the plugin reads it:

- the schema fields `m_vSmokeDetonationPos` and `m_bExplodeFromInferno` must sit right before and right after the smoke volume (checked once, at the first smoke; otherwise smoke filtering turns off with `smoke layout moved` in the log);
- the volume's centre must equal the smoke's `m_vSmokeDetonationPos`, and its start time `m_nSmokeEffectTickBegin` (within two ticks);
- an opaque mask beside an empty density frame is rejected.

A smoke that fails a per-smoke check hides nobody and is logged (`Smoke at (...) not used`); wall filtering is never affected. After a CS2 update, `awh_smoke_probe spawn` then `awh_smoke_probe scan` (server console) prints the anchors, the checks and sight-line tests through and beside a smoke.

## Smoke speed (fork)

The smoke check returns the same bits as upstream's for every line; only its speed changes:

- `SmokeOcclusion.Prepare` turns each captured volume into one float per cell (1 for an opaque cell, else density / 50 clamped to 0..1, as upstream computes it during the walk) and a 512-bit map of the 4x4x4 blocks that hold a cell above 0.1. The walk (`Contribution`) does upstream's float operations in upstream's order, keeps its state in locals, and skips the cells of clear blocks, which upstream's walk reads and ignores.
- A box around the occupied blocks, one cell wider on each side, lets a line that misses it return 0 without walking: upstream's walk over it would end with nothing accumulated. Lines with a coordinate beyond 65536 units always walk, because there the walk's float error could exceed the margin.
- `ClipFast` is upstream's box clip with X, Y and Z read directly instead of through `Vector3`'s indexer, which cost about 1.3 us per call on the test server (12 ns after).

On the test server (build 2000951, 10 bot viewers, 4 to 6 probe smokes on the players) a walk went from about 15.5 to 3.9 us and a whole smoke line from about 41 to 15 us. Upstream's walk (`ContributionUpstream`) and `Clip` stay in the source for the test tools: `awh_smoke_probe check on|off` compares every walk the filter makes with upstream's, `awh_smoke_probe sweep N` compares N lines per live smoke (including axis-parallel and very long ones), and `awh_smoke_probe record` then `awh_smoke_probe replay` times recorded game lines and compares `ClipFast` with `Clip`, including NaN, infinite and edge values.

With a sight tree smokes are read differently. A smoke is copied out of the game only while a line that no wall stops runs from a living player to an opponent through it, at most four in a tick, and the copy serves until the game writes the smoke anew, which its header tells. A smoke without a right copy hides nobody. `awh_smoke_probe watch on|off` reads the oldest living smoke on every tick and prints once a second how often its cells changed and whether the header told of every change (`without the header 0`): run it after an update of CS2.

## Sight tree against the engine (fork test tool)

Server console commands:

- `awh_sight` prints the state: the tree's faces, the doors and props that are followed (`things`, `boxes`; `known` are walls now, `unknown` are still to be learnt, with `learnt` lines so far), and what the live audit has counted (`audited`/`against` for the tree, `things_audited`/`things_refused` for what was learnt of doors).
- `awh_perf on` also prints a line for every tick above 2.5 ms: what took long in it, and whether something was compiled, collected or waited for meanwhile.
- `awh_sight lines N [seed]` asks the tree and the engine about the same N random lines between places where players can stand, 2,000 a tick, and prints one line with the counts. `tree_stops_engine_not` is the number that matters: each of these lines is printed with the wall that stopped it. On four maps with 100,000 lines each there were 0 to 4, all of them within 0.06 units of the edge of a face. `engine_stops_by_map` counts lines the engine stops and the tree does not: the sky, clip brushes for grenades, sound blockers and what bullets pass, none of which hides a player.

## Compare harness (fork test tool)

**With a sight tree** the two ways are not meant to be equal, and the lines below about equal traces and states do not apply. Every 5 s and in `awh_compare status` there is one more line that counts every pair on every tick:

```text
[awh-compare] tree pairs=.. both_hide=.. both_show=.. | only the tree hides: old_saw_walls=.. old_saw_smoke=.. old_smoke_used_up=.. old_grace=.. old_unknown=.. | only the older way hides: tree_sees=.. tree_grace=.. tree_undecided=..
```

`old_saw_walls` must stay at next to nothing: the older way sees the target on this very tick, and the tree says walls hide it. Each case is printed with the line in question. `old_saw_smoke` is the same for smoke. Both mean this only at a `BoundsPadding` of up to 38: above it the tree looks at the corners of a wider body than the older way does, and one of the two may see a corner that the other does not have. The other counts of the first half are the older way's own slack: it had used up its allowance of smoke walks (`old_smoke_used_up`) or traces (`old_unknown`), or had not asked again yet (`old_grace`). The second half is what the new way shows more. The rest of this section is about comparing the older check with upstream's.


The fork carries a copy of upstream's pipeline (release 1.0.5, ported from the decompiled DLL: `PlayerVisibility`, `LineOfSight` and `PlayerSnapshot` under `src/Reference/`, unchanged except for the `awh_test_bot_viewers` switch in its `Eligible`, four test counters, a read-only `FilterSameTeam` accessor, an `EngineLatency` snapshot field that records its latency read, and a padding that ends at 38 as in the fork). While compare is on, the copy runs after every pass of the fork's filter (each CheckTransmit call, and each tick-driven pass of `awh_test_bot_viewers 2`) on the same tick, with the same viewers in the same order. It has its own snapshots, pair state, trace budget and smoke state, and it never withholds anything. For each recipient the harness compares whether each side filters that recipient at all, and the set of entity indices each side would withhold. After each pass it also compares the two pipelines' internal state: every pair verdict and deadline (64x64), the trace and budget-skip counts, and the smoke filter's state. Every filter reset, per-player invalidation (spawn, death, disconnect) and HE detonation reaches both sides. The fork's withholds do not change, and with compare off the only added cost is a null test and the fork's own `EngineLatency` field store (one float per human viewer per pass).

Server console commands (not saved):

- `awh_compare on` starts the reference. Creating it runs the smoke filter's start-up check again (it only logs the server binary). Counting starts at the next filter reset (round start or end, freeze time, warmup, map change) at which smoke filtering is on in both pipelines or off in both, and both filter teammates or neither does. At that reset the harness copies the fork's smoke memory (recent HE detonations and the smoke cooldown, the only state a reset keeps) into the reference and checks that the two are equal. If smoke is on in only one pipeline, it logs `smoke_state_diff: not arming` and does not count. If only one side filters teammates (the reference takes the flag at its first live pass, so on an FFA server or with `FilterTeammates` a reset during warmup or freeze time can come first), it logs `teammates_diff: not arming` and waits for the next reset. `armed=1` in the log line shows that counting has started.
- `awh_compare status` prints the totals since `on`.
- `awh_compare selftest` waits for the next recipient that both sides filter and that has a hidden entity in both sets. It compares that recipient again with one index dropped from the harness's copy of the fork's set and one index added to it. The `selftest` line must say `PASS` (only_new +1, only_old +1). Real withholding is never touched.
- `awh_compare off` logs the totals and stops.

Every 5 s the log gets one line for the last 5 s, followed by the totals since `on`:

```text
[awh-compare] passes=.. recipients=.. pairs_hidden=fork/upstream entities_both=.. only_new=.. only_old=.. status_diff=.. pair_diff=.. trace_diff=.. smoke_diff=.. ref_errors=.. smoke_passes=.. reverse=entered/queried/visible same_team_hidden=.. invalidations=.. invalidated_reuse=.. latency=reads/drift vacuous=0|1 armed=1 unarmed_passes=.. smoke=fork/upstream teammates=fork/upstream | since on: ...
```

- `only_new` counts entities the fork withholds and upstream does not (the fork hides a visible enemy). `only_old` counts entities upstream withholds and the fork does not (the fork leaks an enemy). `status_diff` counts recipients that one side filtered and the other did not.
- `pairs_hidden` gives the hidden viewer-enemy pairs on each side; the two numbers must be equal. `entities_both` counts entities both sides withheld.
- `pair_diff` counts pair cells (viewer, target) whose verdict or deadline differs, including viewers that are not compared recipients. `trace_diff` counts passes with a different trace or budget-skip count. `smoke_diff` counts passes after which the two smoke filters' state differs.
- `ref_errors` counts exceptions inside the reference or the comparison; the first 5 are logged with their stack. They never reach the real filter, and counting pauses until the next filter reset. In production upstream would have stopped filtering at such an exception, so any `ref_errors` fails the run.
- `smoke=fork/upstream` shows whether smoke filtering is on in each pipeline (1 on, 0 off). `smoke_passes` counts passes in which the fork's smoke check had at least one smoke on the map. With `smoke=0/0` or `smoke_passes=0` the run did not test the smoke path, and the result must say so.
- `reverse` gives three counts of upstream's reverse (bot as viewer) directions: entered, those that ran a query, and those whose query answered Visible (the answer that extends the pair's reverse deadline and cancels a hide). `same_team_hidden` counts the hidden teammate pairs upstream returned. `teammates=fork/upstream` shows whether each side filters teammates. With `reverse=0/0/0` the run did not exercise the bot path, and with a last count of 0 it did not exercise the reverse deadline; with `same_team_hidden=0` it did not exercise teammate filtering.
- `invalidations` counts the per-player invalidations (spawn, death, disconnect) while armed, and `invalidated_reuse` the passes that reused a frame after such an invalidation (a second pass in the same tick). With `invalidations=0` the run did not exercise per-player invalidation; with `invalidated_reuse=0` it did not exercise the reused-frame case.
- `latency=reads/drift` covers the human latency path. Each pipeline reads a human viewer's `NetChannel.EngineLatency` itself; `reads` counts the viewers whose latency both read, and `drift` those whose two reads differ. A drift changes that viewer's lead in one pipeline only, so mismatches on such a pass are not evidence against the fork. Bots never reach this path, so a bot-only run (`awh_test_bot_viewers`) shows `reads=0` and says nothing about it: the human path is compared only when real humans with corner prediction are on the server. `CornerPrediction.Compensate` and `Lead` are shared by both pipelines, so `awh_compare` cannot catch a transcription error in them; they were checked against the decompiled build instead.
- `vacuous=1` means passes were counted but no entity was withheld by either side, so nothing was really compared.
- The first 20 mismatches on each map get their own line: `mismatch` (the tick, the recipient's slot and team, the entity's index and designer name, the side that withheld it, the owning player's slot, and both sides' pair verdict for that viewer and owner), `status`, `pair` (the first differing cell of the pass and both sides' verdict), `traces` (both sides' counts), `smoke_state` (both sides' smoke state) or `latency_drift` (the number of drifting viewers, the first one's slot and both reads).
- Recipients are the CheckTransmit recipients. With `awh_test_bot_viewers 2` they are the bot viewers. Mode 2 only runs on ticks when CS2 sends no snapshot to anyone, so it needs CSTV off (`tv_enable 0`): with CSTV on, the only recipient is the CSTV client, which neither side filters, and nothing is compared. With `awh_test_bot_viewers 1`, both sides evaluate bots as viewers, but only real recipients have their withheld sets compared; the bots' pair verdicts are still compared through `pair_diff`. Mode 1 without a human compares no sets.
- Do not read `awh_perf` timings while compare is on, because the reference runs inside the timed transmit call.

A run passes only if all of these hold:

- the `since on` totals show `armed=1`, `passes` > 0, `entities_both` > 0 (`vacuous=0`), and `pairs_hidden` with two equal numbers;
- `only_new`, `only_old`, `status_diff`, `pair_diff`, `trace_diff`, `smoke_diff` and `ref_errors` are all 0;
- the `selftest` line says `PASS`;
- the server log has no `Smoke filtering disabled` line (either wording) after plugin load or `awh_compare on`, and no `AntiWallHack filtering stopped` line;
- the latency `drift` is 0 (with drift, the run is inconclusive, not failed: run it again);
- the result states whether the smoke path was covered (`smoke=1/1` and `smoke_passes` > 0) or not, and whether the human latency path was (`latency` reads > 0).

## Peek probe (fork test tool)

It works the same with a sight tree. A hide by smoke is then told from one by walls with the tree's own lines, and `vis` does not occur.

`awh_peek` measures how the filter behaves in a peek: does it ever withhold an enemy whose body is really in sight, and how long before the real line of sight opens does it send a withheld enemy again. It runs after each pass's withhold decisions (each CheckTransmit call, and each tick-driven pass of `awh_test_bot_viewers 2`), before `awh_compare`'s reference, and only reads the filter's state: no withheld set, pair verdict, deadline, trace count or smoke budget changes. It has its own traces and its own trace budget per tick (default 1024). When it is off, the only cost on the hot path is one static bool test. An exception inside the probe is logged once and turns the probe off; the filter keeps running. It works with `awh_compare` on or off.

For each evaluated viewer and each enemy the filter applies to, once per tick:

- **Verdict**: whether the enemy is withheld from the viewer on this tick (the pair is Hidden past its grace deadline and the enemy's entity bundle is accepted, the same test `TryGetHidden` uses).
- **Truth**: the real line of sight from the viewer's actual eye (no corner lead) to the enemy's unpadded collision hull: the eye, the top of the head, the four corners and four edge midpoints of the hull (inset 1 unit) at four heights (eye, 70% and 35% of the eye height, and 2 units above the feet), and last a weapon-tip point (eye + forward x 40), 35 points. It uses the filter's trace mask, occluder filter and ignore lists, and the filter's rule: a point is in sight when its line did not start in solid and reached at least 99%, or hit an entity that is not an occluder or is on the ignore list. Smoke is ignored. The truth is traced only for pairs that are withheld, on the tick a pair is sent again, and for up to 128 ticks after that until it opens; a pair whose truth does not fit in the tick's budget is skipped as a whole (`budget_skips`) and its tracking starts over.

Server console commands (not saved):

- `awh_peek on [budget]` starts a new probe (budget: traces per tick, 35 to 16384, default 1024).
- `awh_peek status` prints one line of counters and the settings (`table_pad` is what the older check uses of `pad`).
- `awh_peek report` prints the whole report (also to the server log).
- `awh_peek reset` clears the counters and events.
- `awh_peek off` stops the probe and logs the status line; `report` still prints the counters until the next `on`.

The probe's traces run inside the transmit call: do not read `awh_perf` timings while it is on.

Reading the report:

- `false_hidden: ticks=.. streaks=..` counts ticks (and runs of consecutive ticks, "streaks") in which an enemy was withheld while the truth was in sight. Healthy is 0. `by_reason` says why the filter hid the pair when the streak started: `vis` (the VIS map short-cut), `smoke` (one of the filter's own padded sample lines is clear of walls or indeterminate, for example starting in solid, so the filter's trace loop could not have answered hidden and only smoke can have hidden it), `walls` (every one of the filter's own sample lines is blocked; smoke is not ruled out when volumes were active) or `unknown` (out of budget). `by_first_visible` says which truth point was found in sight first, in the order eye, head top, hull, weapon tip: `eye`, `head_top`, `hull` (a body point while the eye and head top were blocked) or `weapon_tip` (only the weapon tip was in sight, no body point). Weapon-tip streaks are usually a gun barrel through a corner; body exposures count as `hull` even when the tip was in sight too.
- `false_hidden streak ticks` is the streak length histogram (ticks; 1 tick = 15.6 ms at 64 tick). `late_reveal` streaks ended with the enemy being sent: the reveal came that many ticks after the real sight opened. `unseen_exposure` streaks ended with the truth closing again while the enemy was still withheld: the viewer never received an enemy that was in sight. `cut` counts streaks whose tracking stopped (budget, the pair left the pass, a reset, a spawn, death or disconnect).
- Each streak gets a `false_hidden` line in the server log when it ends (at most 300 per `on`; the report also prints the last 16, `end=open` for running ones): map, tick, viewer and enemy slots (`(bot)` for bots; never names or SteamIDs), the reason, the length, distance, both horizontal speeds, the viewer's corner lead length, the padding this pair was judged with, the smoke volumes captured on that tick (`?` when no smoke check ran yet in that tick, `off` when smoke filtering is off), the first visible point, the viewer's ping at the reveal, and both positions rounded to units.
- `reveals=..` counts withheld-to-sent transitions, `by` what the filter's pair state said on that tick: `visible` (the check saw the padded box from the eye or the lead), `unknown` (the check could not decide, for example its own trace budget), `held` (a grace deadline set earlier, for example by the reverse bot direction), `grace` and `bundle` (rare), `unchecked`. `unmeasured` reveals had no known truth on the tick before (budget); `rehidden_before_sight` reveals were withheld again before the truth opened; `watch_dropped` lost their truth to the budget.
- `margin` is, for each reveal, the number of ticks from the reveal to the tick the truth first opened, shown in ms at 64 tick: positive = the enemy was sent that long before the real sight opened, `zero` = on the same tick, negative (`late`) = after it (the late-reveal streak length), `never` = the truth did not open within 128 ticks (2 s). Lines split the margins by viewer kind (`human_viewer`, `bot_viewer`) and by who moved at the reveal (`still`, `viewer_moving`, `target_moving`, `both_moving`; moving = at least 30 units/s horizontally); `margin bins` lists every margin in ticks.
- `viewer slot=..` lines (human viewers only) give the ping (`CCSPlayerController.m_iPing`, sampled at each reveal), that viewer's false-hidden ticks and margins. A server-side margin is only useful to the client if the entity arrives before the client's own view of the corner opens; as a rough reading, a margin shorter than the viewer's ping plus about two ticks of interpolation can show as a late appearance on that client even though the server sent the enemy before the server's line of sight opened. A slot may belong to different players over a session; `awh_peek reset` between tests keeps them apart.

## FAQ

### Does this stop every wallhack?

No. It limits transmission of hidden enemies and their equipment. It does not filter sound, radar messages or all other information a cheat might use.

### Does smoke hide enemies from transmission?

Yes. Smoke is part of the plugin's visibility checks.
## Discord
<a href="https://discord.gg/d5uvMmUpuE"><img src="img/discord.png"></a>
