# The sight test for 32 players

How the plugin finds out who sees whom when a map has a sight tree: what was built, how fast and how right it is, and what is
still unknown. The code is in [`src/Sight`](../src/Sight/README.md), the tools that measured it without a game in
[`tools/thirty-two`](../tools/thirty-two), the tool that makes the trees in [`tools/bake`](../tools/bake). "The older check" is
the way of 1.0.5: a VIS table and the engine's traces. It runs where a map has no tree, and one thing in it has changed: since
1.0.7 it uses at most 38 of the padding, as far as the tables are proven.

## The goal

Up to 32 living players, 16 against 16 and as far as possible all against all, on one core of a server processor (the test
server has an older Intel Xeon, 3.5 GHz):

- at most 2 ms of the game's thread per tick on average, 4 ms on a bad tick;
- no ray ceiling that leaves players unfiltered in ordinary play;
- nobody sent later than the older check sends them, and nobody withheld who is in sight.

In doubt a player is shown. A difference from today's answers is allowed in one direction only: showing earlier.

### The short answer

Measured in the game on a server with a Xeon of this kind, bots in a fight with machine guns and smokes, the whole plugin:

| | Sight tree | Older check |
|---|---|---|
| Average with 28 to 30 players | 1.0 to 1.6 ms | 9.9 to 13.7 ms |
| Worst tick in 20 s with 28 to 30 players | 2.7 to 4.1 ms ([what is in it](#the-single-slow-ticks)) | 15 to 25 ms |
| Ticks a second, slowest five seconds | 64 | 40 to 58 |
| In sight but withheld because of walls | 1 tick in 1.1 million withheld ones with smokes about, 0 in 3.6 million without | 38 ticks in one run of 24 s |
| Sent later than the real sight opened | 0 of 563 measured reveals without smokes | 4 of 133 |

Not measured: 32 living players (the maps have room for 15 a side), all against all in the game, and people instead of bots.

## Where the older check's time goes

There every pair that the VIS table does not settle costs up to 12 engine traces, 24 when the viewer moves. On the test server one
trace took 2.4 to 4.0 us. Replaying made sessions of 32 players through its rule gives:

| | Engine lines a tick, average | Most | Time at 2.4 to 4.0 us a line |
|---|---|---|---|
| 16 v 16, all in one part of the map | 2,800 to 5,300 | 10,600 | 7 to 21 ms |
| 32, all v all | 6,300 to 12,200 | 16,200 | 15 to 49 ms |
| 32, all v all, padding 48, distance 64 | 18,000 | 21,800 | 43 to 72 ms |

The last row is from before 1.0.7: a padding above 38 left the table without use. Now the padding ends at 38 there. With 20
players, all v all, and padding 48 the older check asks for 2,708 lines a tick on de_dust2, 3,541 on de_mirage and 3,046 on
de_inferno, about as many as with 28 (2,740, 3,579 and 3,085). Before, it asked for 7,120, 7,251 and 7,319.

The plugin stops at 4,096 lines (`MaxTracesPerTick`), which alone is 10 to 16 ms, and shows everybody it did not get to. No
trimming around the traces mends that: the traces have to go. They also cannot run on other threads, because the engine's
trace is not safe there.

## The design

### 1. A ray caster of our own over the map's own collision

The geometry is the `world_physics` part of the map's `.vpk`: the hulls and meshes the game itself collides with, read by the
same VisBaker code (MIT) that bakes the VIS tables, with the same rule for what stops sight: only shapes of the collision
group `Default` that name no interaction. Glass, clip brushes, ladders, the sky, sound blockers and what bullets pass name one,
and bushes are in another group: none of them hides anybody. (The engine's trace does stop at some of these, so the older
check withholds players behind the edge of a sky brush.)

- `SightTree` is an eight-wide box tree in native memory. Four faces are tested at once, boxes are widened by 1/32 unit, and
  the test is watertight where faces meet, so there is no crack that lets a line through.
- A face stops lines from its front only. An eye that ended up inside a solid therefore sees out.
- A line counts as arrived at 0.99 of its way, as in the plugin.
- It touches neither the engine nor managed memory. It could run on any thread.

### 2. Every pair on every tick, and nothing proven in advance

No answer is carried from one tick to the next. **Hidden** means: on this very tick, at this tick's positions, a wall stopped
every single line. That is why no reveal can come late because of a cache, a bound on speed or a pair that waited its turn. This
is about the server's clock: a reveal still travels to the player, and a player with a slow connection sees the past. The points
further along (below) and the padding are what covers that way.

The grace time only puts off the hiding: a pair in sight is asked again on the next tick like any other.

What is carried over is only a hint about where to look first:

- **Sixteen walls for each ordered pair** (`PairWalls`), the ones that stopped its lines last. One AVX2 pass tests a wall
  against all of a target's points. Most hidden pairs are settled by a few of these passes and no walk through the tree.
- The walls are **grown** (`WallGrower`): faces of one flat wall are joined to large convex quads, so one wall covers a whole
  player. They are given out 1/64 unit smaller than they are, so that a line along an edge is always decided by the tree.
- **The line that was clear last** is tried first, so a pair in sight mostly costs one walk.
- A pair that nothing is known about starts with the walls of the pair before it when both players of both pairs stand
  within 400 units: a team starts a round side by side.

### 3. More points

Lines go from the eye, from where the eye will be (`CornerPrediction.Lead`, unchanged), and for some viewers from a third
place: standing height for one who is ducked, and a tenth of a second further along for one whose connection needs more than
50 ms for a round trip. The third place stands in for the longer lead that the older check gives to every human viewer. They go
to:

- the older check's own 12 points, in the same places. So whatever its lines show, these show (up to a padding of 38; above
  it the older check stops there, and its corners lie further in);
- 4 padded corners at half height;
- 32 points on the real hull. The cloud turns every tick: 512 places in 16 ticks;
- the same cloud where the target itself will soon be, when it moves.

That is 48 points for a target at rest and 80 for one that moves.

### 4. What moves

Doors, breakable things, moving brushes and props are not in the static geometry. `Things` keeps a list of them by the
engine's events for new and removed entities, reads a box anew on every tick only while it moves, and looks at the others in
turn. `MovingWalls` tests a line against eight boxes at a time. Only a line that the map leaves clear **and** that touches such
a box is worth an engine trace, and the engine has the last word, so a box in a wrong place costs time but hides nobody. At
most 128 are asked in a tick; a target behind a door that was not asked about is shown. A box the engine lets 40 lines through
without stopping any is left out for half a minute. Things narrower than 32 units in two directions are left out: what only a
bottle hides is shown.

That alone does not hide two teams at a shut door: every pair wants 48 to 160 lines, and with five a side most pairs did not
get theirs and were shown. So the plugin **learns the shape** of what stands still (`ThingShape`). It asks the engine once
where the thing begins and ends, on a net of places 4 units apart from both sides along each axis, looks for cracks between
them, and keeps the largest rectangles that are solid all over and closed at the rim, at most 16. From then on these are walls
like the map's: tried against all points of a player at once, with nothing to ask. A door takes some 1,000 to 3,000 lines, 64 a
tick when somebody stands behind it, 16 otherwise, 128 while no round is being played; all things of one model share the result.

- What the rectangles do not cover (a window, a ragged edge) is still asked line by line.
- They hold only while the thing is as it was. Its place, turn, hull, model, switched-off parts and health are read on every
  tick; when one of them differs, it is no wall on that very tick. After a movement it is one again two ticks later. A door
  that was shot at is learnt anew, after the third time it is asked about line by line.
- Props that play animations are never learnt: their parts move while they stand still.
- On every tick one line that such a rectangle stopped is asked of the engine. If it gets through, the shape is given up for
  all things of that kind until the next map.
- The places where a viewer will soon be end at a door or a prop, as they do at a wall. Before, a player who ran at a shut
  door saw who stood behind it.

Clip brushes, marks for the bots and the area of a button stop the engine's line, and so the older check hides players behind
them, though nobody can see them. Here the line goes through (`EngineLines.Hides`).

### 5. An allowance instead of a cliff

A tick may walk the tree 2,000 times (ordinary ticks of 32 players take 330 to 1,150 on average, at most 2,400), which is
about 3.5 ms on the server with everything around it. At most 900 of these go to pairs that nothing is known about yet: when a round starts everybody is
put somewhere else at once, and their first looks are spread over a few ticks. The pairs that did not get their turn are
**undecided**, which is treated as in sight. The walls found so far are kept, so the next ticks finish it.

### 6. Trees as files

Reading and building takes seconds and up to 2 GB for a moment (de_inferno), which a game server must not do. So a tree is
baked once per map file (`.awsight`) by a tool of its own and mapped into memory read-only. All servers of a machine that
open the same file (mounted from the host, not copied into each container) share its pages. On the server all 22 maps of the
game took 73 s with four cores, 2.3 GB of memory at most and 1.7 GB of files.

| Map | Faces | File | Checking and mapping |
|---|---|---|---|
| de_mirage | 72,770 | 8.8 MB | 0.06 s |
| de_nuke | 88,052 | 11.0 MB | not measured |
| de_dust2 | 251,810 | 30.4 MB | not measured |
| de_ancient | 734,341 | 92.1 MB | not measured |
| de_cache | 938,678 | 113.1 MB | 0.73 s |
| de_inferno | 1,877,421 | 234.7 MB | 1.79 s |

Hashing the map's `.vpk` takes 2 to 5 s more here. Both happen on the loader's own thread, and so does compiling the code. The
change to the new tree, and back, happens on the game's thread between two ticks.

### 7. An audit while people play

On every tick one line that the tree says is stopped is asked of the engine too, of another viewer each time. If the engine
lets it through, that is logged once for each place; after more than 4 plus one in 200 the map goes back to the older check,
with a line in the log. If the engine says that a line from the eye itself starts inside something solid, the viewer sees
everybody for a second. (A place where the eye will only be in a moment does not count: it can lie inside a prop, and whoever
found such a spot would have seen everybody from there.)

### 8. When something goes wrong

An error in the new check costs the map its tree: it is written to the log and the older check goes on. Only when that fails as
well does the filter stop, and the next map starts anew. `SightTree` is off only when it says `off` or `false`; a slip in that one word does
not leave a server without protection.

## Speed

### Without a game

The test alone, before it moved into the plugin. One thread, .NET 10 in a Linux container held to one processor of a Ryzen 7 9800X3D. Made players over the map's navigation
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

### In the game

A server (Xeon, 3.5 GHz), CS2 with SwiftlyS2 1.5.8 in a container with four cores, no network, bots 15 a side at most.
Everybody has a machine gun and endless ammunition, a smoke goes off about every two seconds, and every bot is a viewer. Twenty
seconds for each count, the two ways at the same time on cores of their own. Milliseconds a tick, average / worst (`awh_perf`):

| Bots | de_dust2, sight tree | de_dust2, older check | de_inferno, sight tree | de_inferno, older check |
|---|---|---|---|---|
| 10 | 0.2 / 0.8 | 1.7 / 6.7 | 0.5 / 3.9 | 2.7 / 5.7 |
| 20 | 0.7 / 1.6 | 2.3 / 7.9 | 0.5 / 3.0 | 7.6 / 16.3 |
| 24 | 1.2 / 1.9 | 5.4 / 11.6 | 0.9 / 1.6 | 9.5 / 16.8 |
| 28 | 1.0 / 1.6 | 9.9 / 17.5 | 1.3 / 2.3 | 13.7 / 21.7 |
| 30 | 1.2 / 2.5 | 10.6 / 15.1 | 1.4 / 5.1 | 12.5 / 25.3 |

That was the first build. This is the last one, on de_dust2 and on de_cache, the map that costs the most, beside each other:

| Bots | de_dust2 | de_cache |
|---|---|---|
| 10 | 0.3 / 2.1 | 0.5 / 1.8 |
| 20 | 0.5 / 1.2 | 0.8 / 2.1 |
| 24 | 1.0 / 2.2 | 1.2 / 2.9 |
| 28 | 1.0 / 2.7 | 1.4 / 4.1 |
| 30 | 1.2 / 3.0 | 1.6 / 3.6 |
| 30, a round starts every 5 seconds | 0.7 / 1.8 | 1.2 / 4.1 |

The averages move by up to a half from one run to the next, with how the bots meet: the same code with a slightly larger
allowance had 1.9 / 4.2 with 30 bots on de_cache. So the average stays below 2 ms, and the worst tick is **at** the 4 ms that
were the aim, on the heaviest map a tenth above it. The whole main thread, game included, took 6.0 and 6.5 ms a tick with 30
bots; with the older check and the first build's fights 14.7 and 15.4, which is all there is of a tick.

With 30 players on de_inferno the 1.4 ms are: 0.26 for reading the players out of the game (0.1 of it smokes), 1.06 for all
pairs, 0.06 for the lists of what to withhold. The tree is walked 208 times on average; the pairs' remembered walls do the
rest. One to twenty engine lines are asked, against 2,000 to 2,600. The plugin allocates about 2 KB a tick instead of 1.2 to 1.4
MB, so .NET collected memory 3 to 5 times in six minutes instead of about 1,900 times.

#### The single slow ticks

While `awh_perf` collects, a tick above 2.5 ms gets a line of its own: what took long in it, and what else happened to the
thread (methods compiled, memory collected, taken off the processor, waited, pages missing). It showed:

- **Nothing but work** in nearly all of them: many players near each other who move, with 600 to 2,000 walks.
- A memory collection of .NET takes 1 to 3 ms and can fall into the plugin's part of a tick. There was one in the first
  build's 5.1 ms, none in the last fights.
- The first smoke of a server's life costs up to 1.7 ms once.
- One tick of the first minute used to spend 2.7 to 3.5 ms in a single engine line. That line was the first that met a thing,
  and SwiftlyS2's filter for it was compiled there and then. It is compiled ahead now, and in the last fights it was gone.
- The first tick with living players takes 5.5 to 7.5 ms (20 before the warm-up followed the plugin's calls into SwiftlyS2):
  some 30 methods that cannot be reached that way are compiled in it.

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

**Against the older check and the truth, with made players.** The same session goes through the older rule (its table, its lines, its grace time; the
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

The rows with padding 48 are from before 1.0.7, when the older rule used all of it. In all 18 sessions there was **no** pair and
tick that today's rule sends and the new one withholds. With padding 48 and the older rule at 38 there are some: 588, 408 and
1,112 of 1.46 million on de_dust2, de_mirage and de_inferno, where one sees a corner of its box that the other does not have.
What the new rule still misses are slits: a hand's width between two edges that falls between the points. Today's plugin
misses the same ones.

The price is hiding a little less. The seven points with a grace time of 128 ticks come from the round starts, every 20
seconds here: a pair left undecided stays shown for two seconds.

Two mistakes were found by these tools and mended: a remembered wall stopped one line in twelve sessions that the tree let
through, along an edge (now the 1/64 unit, with a test of lines along the edges of walls, about 40,000 times 128 of them); and undecided pairs first got no grace
time.

**Against the engine, in the game.** Random lines between places where players can stand, 100,000 a map (`awh_sight lines`):

| Map | Both stop it | Both let it through | Only the tree stops it | Only the engine: a thing | Only the engine: the map | Started inside something |
|---|---|---|---|---|---|---|
| de_dust2 | 71,435 | 4,477 | 0 (4 with other lines) | 6 | 146 | 23,936 |
| de_nuke | 82,509 | 3,874 | 2 | 11 | 943 | 12,661 |
| de_train | 94,336 | 2,793 | 1 | 149 | 308 | 2,413 |
| de_inferno | 95,163 | 3,071 | 0 | 11 | 717 | 1,038 |

All seven lines that only the tree stops pass within 0.06 units of the edge of a face, six of them within 0.02: rounding,
either answer is right. Of the lines that only the engine stops by the map 160 were looked up in the map files: all but one
end at the sky, clip brushes for grenades and players, sound blockers, bushes, or what bullets pass. That one ends at a plain
wall and was not followed up.

**Withheld players against the engine's real line of sight** (`awh_peek`, 35 points on the unpadded body), without smokes, 24
seconds for each count from 10 to 30 bots and a longer run with 28 to 30: on de_dust2, de_inferno and de_nuke no player in sight
was withheld in 3.6 million withheld ticks, and all 563 reveals that could be measured came before the real sight opened. The
older check on de_dust2 withheld five players in sight with 30 bots, for up to 16 ticks, and sent 4 of 133 late. In a fight with
smokes (24 bots, 48 seconds a map, 1.1 million withheld ticks on three maps) there was one hide by walls that was wrong: one
tick, one corner of the feet, 2,666 units away. Hides by smoke are not counted, since the truth does not know smoke.

The last build was held against the engine again on de_dust2 and de_cache with 24 and 30 bots, and two builds shortly before it
with 10 to 30: no player in sight withheld in 3.3 million withheld ticks, and none of the 531 reveals that could be measured
was late.

**Doors.** Two made teams at a shut door, standing or moving, one to sixteen a side: at most 2 % of the pairs are sent once the
door is known. Before, it was 80 to 100 % with five a side. In the game, on de_nuke, de_inferno, cs_office and de_cache, 24 doors,
machines and pictures were learnt; 400 random lines were drawn through each, and none of the 9,079 that the learnt shapes
stopped got through in the engine. Whoever stood or ran at one of the doors saw nobody behind it (14 places). In 40 seconds
with 20 bots on de_nuke the engine was asked 113 times about a line that a door stopped, and agreed each time.

**The way back** was tried with a build that throws an error inside a tick, on de_cache: the older check took over
at once (one tick of 54 ms), and the next map had its tree again.

**The two ways on the same tick** (`awh_compare`, de_nuke, de_train, de_inferno, 5.7 million pairs): three times the older way saw
somebody whom the tree hid by walls, for one tick each. The one that was followed up passes 0.007 units from an edge. The tree hides
1 to 2 % fewer pairs, because it tries more points and does not take the sky for a wall. Without a tree, or with `SightTree` off,
the plugin does exactly what it did: no difference in 2,078 ticks with 20 bots and smokes.

**What this does not prove.** Bots do not peek like people and have no latency. The third place to look from was tested for
ducked bots only; the one for slow connections has unit tests and nothing else.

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

Most of that was `Prepare`, 40 to 60 us for every smoke, done anew on each tick, and copying each smoke's 512 KB out of the
game came on top, about 0.2 ms a smoke. The plugin now does both only when it must (`SmokeManager.Copies.cs`):

- **only while the smoke matters**: a line that no wall stops runs from a living player to an opponent through it. In the
  fights above that was true for no more than 4 of up to 30 smokes at a time;
- **only when the smoke changed**: the game writes the cells of a smoke 2 to 27 times a second, and its small header changes with
  every write. In 60 seconds of watching, bullets and grenades included, no cell changed without it. So the header is read on
  every tick, and the copy serves until it changes;
- **at most four in a tick**, those that waited longest. A smoke without a right copy hides nobody on that tick;
- the bytes become cells eight at a time (`SmokeCells`), without the step in between.

## Still to be shown

1. **People**, and not only bots, for half an hour, with `awh_peek` on and off.
2. **32 living players** on a map with room for them.
3. **Memory**: that a second server on the same machine shares the tree. The file is mapped shared and read-only, so it should.
4. **The way back** to the older check when the audit finds a tree wrong: unit tests only. In the game the engine never disagreed
   in the 100,000 audited lines that the logs count.
5. **A door that is shot to pieces** while players stand on both sides: unit tests only.

## Risks

| Risk | What happens |
|---|---|
| A CS2 update changes a map | The tree carries the size and hash of the `.vpk` it was made from, as the VIS table does. A file that does not match is refused, with a line in the log. Then the older check runs until a new tree is there. From about 20 players on that is too slow for one core, so the line in the log is worth an alarm. |
| An update changes the format of `world_physics` | The bake stops with an error and writes nothing. |
| An update changes what stops sight, not the file | Only the audit notices (above), and takes the tree out of use. |
| A damaged or cut file | Refused: a checksum over everything, and every link in the tree is checked to lead onwards and stay inside. |
| A mapped file is changed in place | The server would crash. So a tree is only ever replaced by renaming a new file over it, and whoever copies trees by hand must do the same: copy under another name, then rename. Where that cannot be promised, read it into the server's own memory and pay for a copy per server. |
| Little memory | The kernel may drop mapped pages, and reading one back costs a slow tick. Load all pages at map start and watch the worst tick. |
| The eye inside a solid | The engine answers "started in solid", which shows. The tree sees out of that solid, but a second wall behind it can stop the line. The audit's line tells (`StartInSolid`), and then this viewer sees everybody for a second. It comes to each viewer about twice a second, so up to half a second can pass. |
| A workshop map without a tree | As with a changed map: the older check, or nobody hidden without a VIS table either. |
| A thing that grew after its box was read | Every box is read again within about a second, one that moves on every tick. |
| First ticks before the code is compiled | The loader's thread plays a few hundred ticks with made players and compiles what the plugin calls in SwiftlyS2, before the tree is switched on. |
| A round's first ticks | Bounded by the allowance of 900 first walks a tick; who is undecided is shown. |
| A door loses a part without its model, its parts or its health telling | A player seen through the hole is withheld until the line that is asked of the engine on every tick finds it. No such thing was met. |
| A new thing appears | It is taken in on the same tick or a few later, 24 a tick, and is no wall before. |

## Tried and dropped

- **Proofs that outlive a tick** ("this wall hides this pair until somebody moved 40 units"): they held for 4 to 18 % of the
  pairs only and saved no time. Without them there is nothing that could be late.
- **24 or 32 remembered walls**: no faster than 16. With 8, de_cache walked twice as much.
- **An allowance of 3,000 walks**: a round's start then took 4.6 ms on de_cache.
- **An allowance of 1,500 walks**: too little for all against all on de_cache, where players then blinked in and out.
- **512-bit registers**: not worth the lower clock on this Xeon (not measured, .NET avoids them there by itself).

Not tried: keeping the VIS table in front of the new test. It settles 300 to 550 of 992 pairs without a line, so it may save a
little where the padding allows it.

## Licences

The plugin and everything here are GPL-3.0. VisBaker (map reading, bake tool only) and its two packages ZstdSharp and
K4os.Compression.LZ4 are MIT. A baked tree is made from Valve's map file, like a VIS table.
