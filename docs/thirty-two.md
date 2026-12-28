# The sight test for 32 players

A design with a working prototype ([`tools/thirty-two`](../tools/thirty-two)) and its measurements. **Nothing of it is in the
plugin yet**: `src/` is unchanged. This page says what was built, how fast and how right it is, what is still unknown, and
the steps that would bring it into the plugin.

## The goal

Up to 32 living players, 16 against 16 and as far as possible all against all, on one core of a server processor (the test
server has an Intel Xeon Gold 6144, 3.5 GHz):

- at most 2 ms of the game's thread per tick on average, 4 ms on a bad tick;
- no ray ceiling that leaves players unfiltered in ordinary play;
- nobody sent later than today's plugin sends them, and nobody withheld who is in sight.

In doubt a player is shown. A difference from today's answers is allowed in one direction only: showing earlier.

### The short answer

| | 16 v 16 (512 pairs) | 32, all v all (992 pairs) |
|---|---|---|
| Average at most 2 ms on the Xeon | likely on five of the six maps measured; de_cache at the edge or over it (1.8 to 2.6 ms) | at the edge on mirage, dust2 and nuke (1.5 to 2.2 ms); **over it** on inferno, ancient and cache (2 to 4 ms) |
| Bad tick at most 4 ms | likely, the first tick of a round aside | likely on the light maps, not on the heavy ones |
| No ceiling in ordinary play | yes | yes |
| Never later than today | yes, in 3 made sessions | yes, in 15 made sessions |
| Nobody withheld who is in sight | almost: slits only, 30 ticks where today has 936 | almost: 112 ticks where today has 6,533 |

The times contain the plugin's own work around the test. "Likely" because they come from another processor: nothing of this
has run on the Xeon. With several live smokes on a heavy map 16 against 16 goes over 2 ms as well (see [Smoke](#smoke)). The
real machine decides; what to measure there takes minutes and is listed [below](#what-the-real-machine-must-show).

## Where today's time goes

Today every pair that the VIS table does not settle costs up to 12 engine traces, 24 when the viewer moves. On the test server one
trace took 2.4 to 4.0 us. Replaying made sessions of 32 players through today's rule gives:

| | Engine lines a tick, average | Most | Time at 2.4 to 4.0 us a line |
|---|---|---|---|
| 16 v 16, all in one part of the map | 2,800 to 5,300 | 10,600 | 7 to 21 ms |
| 32, all v all | 6,300 to 12,200 | 16,200 | 15 to 49 ms |
| 32, all v all, padding 48, distance 64 | 18,000 | 21,800 | 43 to 72 ms |

The plugin stops at 4,096 lines (`MaxTracesPerTick`), which alone is 10 to 16 ms, and shows everybody it did not get to. No
trimming around the traces mends that: the traces have to go. They also cannot run on other threads, because the engine's
trace is not safe there.

## The design

### 1. A ray caster of our own over the map's own collision

The geometry is the `world_physics` part of the map's `.vpk`: the hulls and meshes the game itself collides with, read by the
same VisBaker code (MIT) that bakes the VIS tables, with the same rule for what stops sight: what the file marks as anything
but plain solid (glass, clip brushes, ladders, the sky, what bullets pass) hides nobody.

- `SightTree` is an eight-wide box tree in native memory. Four faces are tested at once, boxes are widened by 1/32 unit, and
  the test is watertight where faces meet, so there is no crack that lets a line through.
- A face stops lines from its front only. An eye that ended up inside a solid therefore sees out.
- A line counts as arrived at 0.99 of its way, as in the plugin.
- It touches neither the engine nor managed memory. It could run on any thread.

### 2. Every pair on every tick, and nothing proven in advance

No answer is carried from one tick to the next. **Hidden** means: on this very tick, at this tick's positions, a wall stopped
every single line. That is why no reveal can come late because of a cache, a bound on speed or a pair that waited its turn.

What is carried over is only a hint about where to look first:

- **Sixteen walls for each ordered pair** (`PairWalls`), the ones that stopped its lines last. One AVX2 pass tests a wall
  against all of a target's points. Most hidden pairs are settled by a few of these passes and no walk through the tree.
- The walls are **grown** (`WallGrower`): faces of one flat wall are joined to large convex quads, so one wall covers a whole
  player. They are given out 1/64 unit smaller than they are, so that a line along an edge is always decided by the tree.
- **The line that was clear last** is tried first, so a pair in sight mostly costs one walk.
- A pair that nothing is known about starts with the walls of the pair before it when both players of both pairs stand
  within 400 units: a team starts a round side by side.

### 3. More points than today

Lines go from the eye, and from where the eye will be (`CornerPrediction.Lead`, unchanged), to:

- the plugin's own 12 points, in the same places. So whatever today's lines show, these show;
- 4 padded corners at half height;
- 32 points on the real hull. The cloud turns every tick: 512 places in 16 ticks;
- the same cloud where the target itself will soon be, when it moves.

That is 48 points for a target at rest and 80 for one that moves.

### 4. What moves

Doors, breakable things, moving brushes and props are not in the static geometry. `MovingWalls` keeps their boxes and tests
eight at a time. Only a line that the map leaves clear **and** that touches such a box is worth an engine trace. At most 128
are asked in a tick, and past that the player is shown. Things narrower than 32 units in two directions are left out: what
only a bottle hides is shown.

### 5. An allowance instead of a cliff

A tick may walk the tree 3,000 times (ordinary ticks of 32 players take 330 to 1,150 on average, at most 2,400). Only when
everybody is put somewhere else at once, as a round starts, does it run out. The pairs that did not get their turn are
**undecided**, which is treated as in sight, grace time included. The walls found so far are kept, so the next ticks finish it.

### 6. Trees as files

Reading and building takes seconds and up to 2 GB for a moment (de_inferno), which a game server must not do. So a tree is
baked once per map file, beside the VIS table (`.awsight`), and mapped into memory read-only. All servers of a machine that
open the same file (mounted from the host, not copied into each container) share its pages.

| Map | Faces | File | Checking and mapping |
|---|---|---|---|
| de_mirage | 72,770 | 8.8 MB | 0.06 s |
| de_nuke | 88,052 | 11.0 MB | not measured |
| de_dust2 | 251,810 | 30.4 MB | not measured |
| de_ancient | 734,341 | 92.1 MB | not measured |
| de_cache | 938,678 | 113.1 MB | 0.73 s |
| de_inferno | 1,877,421 | 234.7 MB | 1.79 s |

Hashing the map's `.vpk` takes 2 to 5 s more here. Both belong on the loader's own thread, where `VisibilityLoader` already
does the same for the VIS table.

## Speed

One thread, .NET 10 in a Linux container held to one processor of a Ryzen 7 9800X3D. Made players over the map's navigation
mesh at 64 ticks a second for a minute, least of three passes for each tick. Other work ran on the PC; the same code gave
averages up to 30 % apart from one run to the next.

Microseconds per tick, average / 99th percentile / worst; then the worst of the first four ticks of a round:

| Map | 10 v 10 | 16 v 16 | 16 v 16, all in one part | 32, all v all |
|---|---|---|---|---|
| de_mirage | 94 / 134 / 164; 418 | 123 / 180 / 230; 504 | 122 / 200 / 242; 575 | 238 / 324 / 409; 1,089 |
| de_dust2 | 51 / 96 / 125; 138 | 108 / 158 / 186; 486 | 126 / 251 / 300; 689 | 251 / 338 / 419; 1,202 |
| de_nuke | 47 / 74 / 101; 239 | 126 / 269 / 314; 614 | 114 / 187 / 223; 326 | 246 / 321 / 376; 897 |
| de_inferno | 60 / 121 / 183; 134 | 159 / 294 / 408; 794 | 165 / 453 / 700; 1,401 | 378 / 601 / 724; 1,708 |
| de_ancient | 120 / 199 / 228; 452 | 283 / 482 / 558; 751 | 269 / 466 / 722; 1,264 | 666 / 1,000 / 1,248; 1,781 |
| de_cache | 148 / 269 / 405; 648 | 515 / 813 / 1,253; 1,604 | 398 / 701 / 1,136; 1,314 | 928 / 1,470 / 2,425; 1,786 |

With all of the processor's caches emptied before every tick, which is worse than a running game does to them:

| Map | 16 v 16 | 32, all v all |
|---|---|---|
| de_mirage | 302 | 539 |
| de_inferno | 435 | 894 |
| de_ancient | 443 | 1,342 |
| de_cache | 830 | 1,393 |

Measured with an earlier state of the same code: 48 shut doors cost 5 to 40 % more, the wider settings (padding 48, distance
64) up to 30 % more on mirage and nothing that can be told from noise on inferno and cache, and a processor without AVX-512 5
to 30 % more. AVX-512 is used for a few instructions only, never with 512-bit registers, so it does not lower the clock.

### On the Xeon

The prototype has **not** run there. Published single-thread scores put this PC 1.8 times ahead. The Xeon has a quarter of the
third-level cache and slower memory, so 2.5 is taken as likely and 4 as bad. "Likely" below runs from the warm to the cold
average times 2.5; "bad" is the cold one times 4.

The plugin's own work around the test (snapshots, lists, withholding) comes on top. Carried on from measurements on the test
server with 10 players it would be about 0.5 ms for 16 v 16 and 0.85 ms for all v all. That too is an estimate, and a part of
it can be saved (step 9).

| Average, ms | 16 v 16: the test | with the plugin's work | bad | All v all: the test | with the plugin's work | bad |
|---|---|---|---|---|---|---|
| de_mirage | 0.3 to 0.8 | **0.8 to 1.3** | 1.7 | 0.6 to 1.3 | **1.5 to 2.2** | 3.0 |
| de_inferno | 0.4 to 1.1 | **0.9 to 1.6** | 2.2 | 0.9 to 2.2 | **1.8 to 3.1** | 4.4 |
| de_ancient | 0.7 to 1.1 | **1.2 to 1.6** | 2.3 | 1.7 to 3.4 | **2.5 to 4.2** | 6.2 |
| de_cache | 1.3 to 2.1 | **1.8 to 2.6** | 3.8 | 2.3 to 3.5 | **3.2 to 4.3** | 6.4 |

(dust2 and nuke are like mirage when warm; the last code was not run cold on them.)

How sure: the number of walks and passes is exact for these sessions, the factor is a guess between about 1.8 and 4. For 16 v
16 on de_cache the 99th percentile would be 2.5 to 4.1 ms. A round's first tick would take 1 to 4 ms for 16 v 16 and 2 to 5
ms for all v all, on top of the plugin's work (one cold pass on inferno took 6.4 ms even here). For 16 v 16 it falls into the
freeze time.

**Not known**: what the core's second thread costs when the game uses it. A test with a busy neighbour showed no difference
here, but this PC's containers run in a virtual machine that does not promise which two processors share a core, so that test
says nothing.

If de_cache or all against all turns out too slow, these are left, in this order:

1. save on the plugin's own work (step 9): an estimated 0.1 ms for 16 v 16 and up to 0.45 ms for all v all;
2. leave out solids narrower than 24 units in two directions (`least=24`): 30 % faster and 40 % smaller, hides 1.3 (cache) to
   2.4 (inferno) points less, shows nobody later;
3. half of the pairs on a second thread, where the machine has one to spare. Nothing is shared between pairs but the counters
   and the hint of the pair before;
4. fewer points in the turning cloud: 16 in place of 32 is 20 % faster and misses twice as much, still far less than today.

## Is it right

**Against the slow exact method** (every triangle of the map, one by one, in double precision, sharing no code with the tree):

| Map | Pairs | Lines | Stopped though clear | Let through though stopped | Pairs hidden with a clear line | Pairs shown with none |
|---|---|---|---|---|---|---|
| de_mirage | 20,000 | 2,243,406 | 0 | 0 | 0 | 0 |
| de_dust2 | 10,000 | 1,082,319 | 0 | 0 | 0 | 0 |
| de_nuke | 10,000 | 1,129,281 | 0 | 0 | 0 | 0 |
| de_cache | 2,500 | 281,578 | 0 | 0 | 0 | 0 |
| de_inferno | 1,500 | 172,897 | 0 | 0 | 0 | 0 |

435 lines passed within a hundredth of a unit of an edge, where either answer is right. They are not counted.

**Against today's plugin and the truth.** The same session goes through today's rule (its table, its lines, its grace time; the
engine's trace replaced by the tree, and **without** its ceiling of 4,096, so better than it really is) and through the new
one. The truth is 260 points on the real hull, seen from the real eye.

| 32 players, sessions of one minute | In sight but withheld, ticks | of these, 5 % of the hull or more | Sent late | Longest | Withheld of what is out of sight |
|---|---|---|---|---|---|
| All v all, 12 sessions, today | 5,914 | 3,288 | 427 of 32,272 | 2.4 s | 95.6 % |
| the same, new | 108 | 3 | 29 of 37,176 | 125 ms | 94.1 % |
| Padding 48, grace 128, 3 sessions, today | 619 | 402 | 19 of 6,306 | 1.1 s | 90.5 % |
| the same, new | 4 | 0 | 3 of 7,000 | 16 ms | 83.8 % |
| 16 v 16 in one part, 3 sessions, today | 936 | 599 | 116 of 3,854 | 2.0 s | 95.7 % |
| the same, new | 30 | 4 | 13 of 3,296 | 94 ms | 95.0 % |

In all 18 sessions there was **no** pair and tick that today's rule sends and the new one withholds. What the new rule still
misses are slits: a hand's width between two edges that falls between the points. Today's plugin misses the same ones.

The price is hiding a little less. The seven points with a grace time of 128 ticks come from the round starts, every 20
seconds here: a pair left undecided stays shown for two seconds.

Two mistakes were found by these tools and mended: a remembered wall stopped one line in twelve sessions that the tree let
through, along an edge (now the 1/64 unit, with a test of lines along the edges of walls, about 40,000 times 128 of them); and undecided pairs first got no grace
time.

**What this does not prove.** The walkers are made, not recorded from people. The geometry is the file's, not the running
engine's. The fork's peek probe did not blame this geometry for a single wrong hide over about 11 million traces per map on
the real engine, but that was through the VIS tables, not line by line. Step 5 below closes that gap.

## Smoke

Smoke is asked last here: only when the walls leave a line clear. Today it is asked first. The answer is the same, since a
player is hidden when smoke stops all lines or walls stop all lines, but most pairs never get to the smoke.

`SmokeWalls` keeps the plugin's rule and its walk (`SmokeOcclusion.Contribution`) and puts four boxes per smoke in front of
it, dense in every cell, tested against eight lines at once. A line through one of them ends there in the plugin's walk as
well. A test compares 4,500 made cases with the plain walk, bullet holes and ages included: always the same answer.

Smokes that stand for the whole round, in the middle of the players (averages, microseconds on this PC):

| | None | 4 smokes | 8 smokes |
|---|---|---|---|
| de_mirage, 16 v 16 | 123 | 394 | 632 |
| de_inferno, 16 v 16 | 159 | 382 | 646 |
| de_cache, 16 v 16 | 515 | 716 | 961 |
| de_cache, all v all | 928 | 1,243 | 1,668 |

Most of it is `Prepare`, 40 to 60 us for every smoke, done anew on each tick. **Not in the numbers:** copying each smoke's 512 KB out of the
game, about 0.2 ms a smoke on the test server. Four smokes on de_cache, 16 v 16, would so come to about 3 ms or more, over the goal. The
way out, not built: read a smoke only on ticks when a clear line crosses its box, and prepare it again only when its bytes
changed. The smokes here are made up; their shape follows the notes in the code, not a recording.

## What the real machine must show

Each of these takes minutes on an empty server.

1. **The factor.** `thirty-two bench` in a container on the core the game would use, with the trees from `bake`; once with the
   core's other thread idle and once busy. Ten minutes, no game needed. It replaces every "likely" above.
2. **The geometry against the engine.** Random lines between places players can stand, 100,000 per map, through the tree and
   through the engine's trace. Lines the tree stops and the engine lets through must be explained one by one.
3. **The whole plugin** with 10, 20 and 32 bots (`awh_perf`): time in the transmit call on average, at the 99th percentile and
   at worst; engine lines asked for doors; undecided pairs; the first tick of a round.
4. **`awh_peek`** at the same time in a separate run: `false_hidden` must be 0 or explained, margins no worse than before.
5. **Smokes**: four and eight at once in the middle of the bots.
6. **Memory**: that a second server on the same machine shares the tree.
7. People, and not only bots, for half an hour. Bots do not peek like people, and have no latency.

## Risks

| Risk | What happens |
|---|---|
| A CS2 update changes a map | The tree carries the size and hash of the `.vpk` it was made from, as the VIS table does. A file that does not match is refused, with a line in the log. Then today's path runs while at most about 12 players live, and above that nobody is hidden on that map, until a new tree is there. |
| An update changes the format of `world_physics` | The bake stops with an error and writes nothing. |
| An update changes what stops sight, not the file | Only the audit notices: a few random lines per tick that the tree calls stopped are asked of the engine too. After a few that the engine calls clear, the tree is off for that map, with a line in the log. **To be built with step 5.** |
| A damaged or cut file | Refused: a checksum over everything, and every link in the tree is checked to lead onwards and stay inside. |
| A mapped file is changed in place | The server would crash. So a tree is only ever replaced by renaming a new file over it. Where that cannot be promised, read it into the server's own memory and pay for a copy per server. |
| Little memory | The kernel may drop mapped pages, and reading one back costs a slow tick. Load all pages at map start and watch the worst tick. |
| The eye inside a solid | The engine answers "started in solid", which shows. The tree sees out of that solid, but a second wall behind it can stop the line. The plugin's one trace per viewer for its lead tells (`StartInSolid`): keep it, for viewers at rest too, and show everybody when it says so (32 traces, about 0.1 ms). |
| A workshop map without a tree | As with a changed map: today's path or nobody hidden. |
| A thing that grew after its box was read | Boxes are read every tick. |
| First ticks before the code is compiled | The loader's thread plays a few hundred ticks with made players before the tree is switched on. |
| A round's first tick | Bounded by the allowance of 3,000 walks; who is undecided is shown. |

## Steps to build it

1. **Bake** (`tools/`): `thirty-two bake` beside the VIS bake, one `.awsight` per map, made from the same `.vpk` as its
   `.awvis`. The six maps here are 490 MB together. Baking on the host itself, outside the game, takes seconds and up to 2 GB a
   map; then a new map file needs no new release.
2. **Move `Sight/` into `src/Sight/`.** It references `CornerPrediction`, `VisibilityRules` and `SmokeOcclusion` only.
3. **Load**: `VisibilityLoader` opens the tree on its worker thread after the VIS table, warms the code, and hands both over
   together. `MapIdentity` already has the size and hash.
4. **Ask**: `PlayerVisibility.BeginFrame` calls `SightField.BeginTick` and `Set` for each living player, with
   `CornerPrediction.Compensate` for people's latency (the prototype has one lead for all). `EvaluateViewer` calls
   `Look(viewer, target)` where it calls `LineOfSight.Check` today: `Clear` and `Undecided` become visible, `Stopped` hidden.
   `PairVisibility` and the grace time stay as they are. The pair is asked every tick, and the VIS table is no longer needed.
5. **Moving things and the audit**: fill `MovingWalls` each tick from the entities that pass `IsOccluder` and are solid; its
   `Stops` is today's `TraceShapeLine`. The audit from the table above.
6. **Smoke**: `SmokeWalls` over the captured volumes, with fewer copies as said above.
7. **Fall back**: a setting `SightTree` (`auto`, `off`). `off`, or no valid tree, is exactly today's path.
8. **Compare**: `awh_compare` with today's path as the reference. A pair that is hidden now and was visible before is a
   mistake; the other way round is allowed and counted.
9. **Around it**: arrays by slot in place of dictionaries and lists in `BeginFrame`, and no allocation per tick (about 0.6 MB
   with 10 players today).

Steps 1 to 5 and 7 are one release; 6 and 9 can follow it.

## Tried and dropped

- **Proofs that outlive a tick** ("this wall hides this pair until somebody moved 40 units"): they held for 4 to 18 % of the
  pairs only and saved no time. Without them there is nothing that could be late.
- **24 or 32 remembered walls**: no faster than 16. With 8, de_cache walked twice as much.
- **An allowance of 1,500 walks**: too little for all against all on de_cache, where players then blinked in and out.
- **512-bit registers**: not worth the lower clock on this Xeon (not measured, .NET avoids them there by itself).

Not tried: keeping the VIS table in front of the new test. It settles 300 to 550 of 992 pairs without a line, so it may save a
little where the padding allows it.

## Licences

The plugin and everything here are GPL-3.0. VisBaker (map reading, bake tool only) and its two packages ZstdSharp and
K4os.Compression.LZ4 are MIT. A baked tree is made from Valve's map file, like a VIS table.
