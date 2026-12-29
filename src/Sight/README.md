# Sight: who sees whom, without the engine's traces

A ray caster over the map's own collision geometry and a way to use it for every pair of players on every tick. Nothing in
this folder knows the engine or SwiftlyS2, so the tools and tests in [tools/thirty-two](../../tools/thirty-two) use the very
same code. Why it is built like this and what it costs: [docs/thirty-two.md](../../docs/thirty-two.md).

From the bottom up:

- `FaceList`: the map's faces. Each stops lines from its front only, so an eye inside a solid sees out.
- `SightTreeBuilder`, `SightTree`: an eight-wide box tree in native memory. `Blocker(from, to)` gives the face that stops a
  line, or -1. The test is watertight where faces meet.
- `SightTreeFile`: the tree as a file that is mapped into memory, tied to one version of the map by size and hash, and
  refused when it is damaged. All servers of a machine that open the same file share its memory.
- `WallGrower`: joins the faces of one flat wall into large convex quads. The tree does not use them for its answers; they
  are what a pair of players remembers, a hair smaller than they are.
- `BodyPoints`: the points of a player that lines are tried to. The first twelve are the older check's; a cloud of 32 more
  lies elsewhere on the hull on every tick, 512 places in 16 ticks.
- `PairWalls`: for each ordered pair the sixteen walls that stopped its lines last, tested against all points at once.
- `MovingWalls`: boxes of doors, breakable things and props (`Pose`: how one stands). Only a line that touches one is worth
  asking the engine about, and the engine has the last word.
- `ThingShape`: where such a thing is solid all over, learnt from the engine once for all things of a model. In
  `MovingWalls.Known.cs` these pieces are walls while the thing stands still.
- `SmokeWalls`: the plugin's smoke rule with its own walk (`src/Smoke/SmokeOcclusion.cs`), and in front of it a few boxes per
  smoke that are dense throughout, tested against all points at once. It also tells which smokes stand in a clear line, and
  so are worth reading out of the game.
- `SightField`: all of it together. `BeginTick`, `Set` for every player, `Look` for every pair, which answers clear, stopped
  or undecided.
- `SightAudit`: counts how often the engine agreed, and says when a tree must not be used any more.

Around it, in `src/Visibility`: `SightLoader` (opens and checks a tree on a thread of its own), `SightWarmUp` (has the code
compiled before players need it), `TreeSight` (the way from the plugin's snapshots to `SightField`, and the live audit),
`EngineLines` (the engine's own line, by the older check's rule) and `Things` (the list of doors, props and smokes). Reading
smokes is `src/Smoke/SmokeManager.Copies.cs` and `SmokeCells.cs`.

Rules this code lives by:

- what was learnt of a thing holds only until it moves or changes, and its owner tells that on the very tick;
- in doubt a player is shown: undecided, inside something solid, a smoke without a right copy, a line that touches a door and
  was not asked about on this tick;
- everything runs on the game's thread, and so does the change to another tree;
- no list grows and nothing is allocated by `Look`.
