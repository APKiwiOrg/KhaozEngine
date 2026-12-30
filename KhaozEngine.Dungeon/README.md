# KhaozEngine.Dungeon

Deterministic procedural dungeon generator. `DungeonGenerator.Generate(config, seed)` grows a multi-level
room graph (rooms, corridors, and stairs) on a 3D tile grid, committing each room together with its corridor,
doors, and edge atomically, then applies a wall pass and plans gating (an optional boss room, locks on
critical-path bridge edges, and reachability-proven key placement) and gameplay markers (spawn/loot/objective/
entrance). The result is completable by construction, and `DungeonGenerator.Generate` re-proves that via the
always-on `DungeonSolver.Verify` before it ever returns a layout: a generator bug can produce an unsolvable
dungeon, but it can never leave this package. Identical config and seed always produce an identical layout
(`DungeonLayout.LayoutHash`). Render-free and GPU-free throughout.

A generated `DungeonLayout` is a raw tile raster plus a room graph. It carries no kit content or world
position: two sinks (`DungeonMapDocEmitter` and `DungeonStamp`) turn it into concrete content, resolving an
abstract `DungeonPiece` vocabulary through a `DungeonKitMap` and a world placement through a
`DungeonPlotTransform`.

## Generate + solve

```csharp
using KhaozEngine.Dungeon;

var config = new DungeonConfig { RoomCountTarget = 12, MaxFloors = 2, LockCount = 1 };
DungeonLayout layout = DungeonGenerator.Generate(config, seed: 2026UL);

// DungeonGenerator.Generate already ran DungeonSolver.Verify and throws if it failed, so a layout in hand
// is always solvable. Call Verify again yourself only if you hand-edited a layout after generation.
DungeonSolveReport report = DungeonSolver.Verify(layout);
Console.WriteLine($"solvable: {report.IsSolvable}, critical path: {layout.Stats.CriticalPathLength} edges");
```

`DungeonConfig` covers plot and room sizing, floor count, the loop-edge target, lock/key count, marker
density caps, corridor width (`CorridorMinWidth`/`CorridorMaxWidth`, see below), the hall knobs
(`HallChancePercent`, `HallMinLengthTiles`/`HallMaxLengthTiles`, see below), and the roofed-interior toggle
(`CeilingMode`, see below). `Validate()` throws
`ArgumentException` naming the first offending property (`Generate` calls it for you). Cell size and floor height
must be positive and finite. `DungeonLayout` exposes the raster read-only via `GetCell(x, z, floor)` plus
`Rooms`/`Edges`/`Keys`/`Markers` and a `Stats` summary (`RoomsPlaced`, `CriticalPathLength`, `LocksPlaced`,
`Saturated` when the plot or room budget ran out before hitting the target). `CriticalPathTarget` is
validated but advisory and reserved: the boss room is derived as the farthest room from the entrance by BFS,
not steered toward this length, so treat `Stats.CriticalPathLength` as the realized value. The knob is
reserved for a future growth-heuristics/grammar layer.

`DungeonJson.SaveConfig`/`LoadConfig` and `SaveLayout`/`LoadLayout` round-trip both types to JSON (JSONC-
tolerant reads, deterministic byte-identical writes). The JSON matches the embedded schema
(`DungeonSchema.GetJson()`, a `oneOf` over a `config` and a `layout` `$def`), which the package's tests
validate against and which is available for editor/AI tooling. The load path itself enforces its own semantic
checks, throwing `DungeonJsonException`. Its `Reason`, from the `DungeonJsonRefusal` enum, names the rule, and
the identifiers below name the offending member. When set, `JsonPath` is a rooted path, `$.` then member names
and indices. `RootObjectRequired` and a reader failure without a path leave it null. The message is prose naming
the same member in its own camelCase spelling, never a contract. Layout JSON preserves `CeilingMode` and the
resolved `CeilingHeightMeters`. Older layouts without those optional fields load as `Open` with a zero ceiling
height. Config and layout loading require positive, finite cell sizes and floor heights, and a config ceiling
height, when set, must be positive and finite too. Layout loading also rejects a negative or nonfinite persisted
ceiling height before constructing the layout. Writes reject nonfinite floating values.

| `Reason` | What it refuses | Identifiers |
| --- | --- | --- |
| `JsonMalformed` | config or layout text that is not well-formed JSON, or that nests deeper than the reader's 64 levels, with the reader's exception as `InnerException` | `Section`, `JsonPath`, `LineNumber`, `BytePositionInLine` |
| `RootObjectRequired` | a config or layout whose root is not a JSON object | `Section` |
| `JsonMemberUnconvertible` | a member whose value cannot convert to its type, with the deserializer's exception as `InnerException` | `Section`, `JsonPath` (the reader's path, such as `$.roomCountTarget`) |
| `PositiveValueRequired` | a config `cellSizeMeters`, `floorHeightMeters` or set `ceilingHeightMeters`, or a layout `cellSizeMeters` or `floorHeightMeters`, not above zero | `JsonPath`, `ActualNumber` |
| `IntegerBelowMinimum` | a config `roomMinTiles`, `roomCountTarget`, `maxFloors`, `criticalPathTarget`, `corridorMinWidth` or `hallMinLengthTiles` below 1, a config `loopEdgeBudget`, `lockCount`, `spawnMarkersPerRoomMax` or `lootMarkersPerRoomMax` below 0, or a layout `width`, `depth` or `floors` below 1 | `JsonPath`, `ActualInteger`, `MinimumInteger` (1, or 0 for the four config counts and budgets) |
| `RangeUnordered` | a config `roomMinTiles`, `corridorMinWidth` or `hallMinLengthTiles` above its maximum, `JsonPath` naming the minimum | `JsonPath`, `ActualMinimum`, `ActualMaximum` |
| `NonnegativeValueRequired` | a negative layout `ceilingHeightMeters`, negative infinity included | `JsonPath`, `ActualNumber`, `MinimumNumber` (0) |
| `PercentageOutsideRange` | a config `hallChancePercent` outside 0 to 100 | `JsonPath`, `ActualInteger`, `MinimumInteger` (0), `MaximumInteger` (100) |
| `RoomMarginInsufficient` | a config `plotWidthTiles` or `plotDepthTiles` below `roomMaxTiles` + 2 | `JsonPath`, `ActualInteger`, `MinimumInteger` |
| `HallMarginInsufficient` | with halls enabled, a config `plotWidthTiles` or `plotDepthTiles` below `hallMaxLengthTiles` + 2 | `JsonPath`, `ActualInteger`, `MinimumInteger` |
| `NumberNonfinite` | a config or layout `cellSizeMeters`, `floorHeightMeters` or `ceilingHeightMeters` of positive infinity, such as `1e39`. Negative infinity follows the positive-required or nonnegative-required rule first | `JsonPath`, `ActualNumber` |
| `NullValue` | a JSON null for a layout section (`grid`, `rooms`, `edges`, `keys`, `markers`, `stats`), a grid floor or row, a room, edge, key or marker entry, or an edge `path` or `doors` or a marker `tags`. An absent section loads as empty | `JsonPath`, such as `$.rooms[0]` or `$.edges[2].path` |
| `GridFloorCountMismatch` | a `grid` whose floor count is not the layout's `floors` | `JsonPath` (`$.grid`), `ActualCount`, `ExpectedCount` |
| `GridRowCountMismatch` | a grid floor whose row count is not the layout's `depth` | `JsonPath` (`$.grid[f]`), `Floor`, `ActualCount`, `ExpectedCount` |
| `GridColumnCountMismatch` | a grid row whose length is not the layout's `width` | `JsonPath` (`$.grid[f][r]`), `Floor`, `Row`, `ActualCount`, `ExpectedCount` |
| `RoomIdDuplicate` | a room whose id an earlier room uses | `JsonPath` (`$.rooms[i].id`), `Index`, `RoomId` |
| `ReferencedRoomMissing` | an edge `roomA` or `roomB`, or a key `roomId`, that names no room | `JsonPath` (such as `$.edges[i].roomA`), `Index`, `RoomId` |
| `ReferencedLockMissing` | a key `lockId` that no edge carries as its lock | `JsonPath` (`$.keys[i].lockId`), `Index`, `LockId` |
| `GridCharacterUnknown` | a grid character that names no cell kind | `JsonPath` (the row, `$.grid[f][r]`), `Floor`, `Row`, `Column`, `Character` |

The config rules are the ones `DungeonConfig.Validate` checks, in its order, so the first broken rule is the one
reported. `Validate` itself still throws a plain `ArgumentException` whose `ParamName` is the property.
The layout checks run sizes and the ceiling height first, then null sections, the grid shape, rooms, edges, keys
and markers, with each entry's null check before its other rules, and the grid characters last, so the first
broken rule is the one reported.

## Baking into a `MapDocument` (`DungeonMapDocEmitter`)

```csharp
using KhaozEngine.Dungeon;
using KhaozEngine.MapDoc;

DungeonKitMap kit = DungeonKitMap.Greybox();               // or your own kit ids, see below
var plot = new DungeonPlotTransform(originX: 120f, originZ: 0f, baseY: 0f, yawRadians: 0f);

var target = new MapDocument { Id = "dungeon-01", DisplayName = "dungeon-01" };
DungeonMapDocEmitter.Emit(layout, kit, plot, target);      // spawnArchetypeId defaults to "dungeon-spawn"
MapDocumentFile.Save(target, "dungeon-01.map.json");
```

`Emit` appends: never clears or replaces anything already in `target`, so a document can accumulate several
dungeon bakes (different layouts, or the same layout at different plots) or dungeon content alongside
hand-authored content. Placements, spawns, and marker regions carry the "dungeon" tag, spawns and marker
regions add a `floor:<n>` tag, and room regions additionally carry "room" and the room's type (lowercased). Every id is salted per `(layout, plot)` pair, so repeated bakes
into the same document never collide.

## Runtime stamping (`DungeonStamp`)

```csharp
using KhaozEngine.Dungeon;

DungeonStampResult stamp = DungeonStamp.Build(layout, kit, plot);
// stamp.Props: one DungeonPropInstance (KitId, X, Y, Z, Yaw, Scale) per piece - hand these to your scene loader.
// stamp.Statics: merged (PhysicsShape, Pose) pairs - one per wall run, one per floor-slab run, a run of solid
// box steps per stair, plus one per ceiling run when Roofed - register each with IPhysicsWorld.AddStatic(shape, pose).
```

`DungeonStamp.Build` shares its cell-to-piece mapping with `DungeonMapDocEmitter` (both go through the internal
`PieceMapper`), so `stamp.Props` is identical to what a bake of the same layout/kit/plot would place. Statics
are greedy axis-run merges, not one shape per tile: a contiguous wall run along a row becomes one `BoxShape`,
same for a contiguous walkable floor run (stair-tread cells are excluded, they are covered by their stair's step
boxes instead). Each stair run climbs one floor over a three-cell run as a row of solid upright box steps (riser
under the default step-up height, so the character mounts every tread. A single pitched ramp box is not walkable
from a flush floor), matching the greybox stair mesh. See `KhaozEngine.Showcase`'s "Dungeon (walk)" room
for a wiring example (generate once, stamp, load the kit meshes, spawn the player at the `Entrance`
marker). Note the demo wires rendering and the walk camera only, it does not register the physics statics.

A static that is turned takes its orientation from the `worlddata` domain of the native library, so that it has the
same bits on every system. On a system without a native library, or in a source run that has not staged one, `Build`
throws `NativeLibraryUnavailableException`, which a caller catches as `InvalidOperationException`. A library built
without `worlddata` gives an `EntryPointNotFoundException`. Under a plot without yaw only a stair can be turned, so
one seed stamps without the library and the next one does not. Check for the library before you rely on a stamp.

## Kit contract (`DungeonKitMap`)

The generator never references kit content directly. A sink resolves each `DungeonPiece` to a kit id through
a `DungeonKitMap`:

```csharp
var kit = new DungeonKitMap();
kit.Map(DungeonPiece.Floor, "my_floor_tile");
kit.Map(DungeonPiece.Wall, "my_wall_tile");
kit.Map(DungeonPiece.DoorFrame, "my_doorframe");
kit.Map(DungeonPiece.StairUp, "my_stair");
kit.Map(DungeonPiece.StairDown, "my_landing");
kit.Map(DungeonPiece.Ceiling, "my_ceiling");   // only emitted when CeilingMode is Roofed
```

`Require(piece)` throws `DungeonKitException`, which derives from `InvalidOperationException`, if a mapping is
absent, so a partially-configured kit fails loudly at bake/stamp time rather than silently dropping content. Its
`Reason` is `DungeonKitRefusal.PieceUnmapped` and its `Piece` names the missing piece. The message is prose, never a
contract.
`DungeonKitMap.Greybox()` maps all six pieces to the placeholder ids `dungeon_floor`/`dungeon_wall`/
`dungeon_doorframe`/`dungeon_stair`/`dungeon_landing`/`dungeon_ceiling`, matching the committed greybox kit under
`KhaozEngine.Showcase/assets/dungeon/` (glTF pieces plus `dungeon.manifest.json`, loaded through
`KhaozEngine.Render3D`'s `AssetManifest`/`PropLoader`) - useful for tests and early integration before real
content exists.

## Wide corridors and halls

Corridors default to 1-tile single-file connectors. Open the width range to carve grand, multi-tile halls,
and turn on halls for elongated grand-connector rooms:

```csharp
var config = new DungeonConfig
{
    CorridorMinWidth = 2,        // default 1/1 (single-file, exact back-compat)
    CorridorMaxWidth = 5,
    HallChancePercent = 30,      // default 0 (no halls)
    HallMinLengthTiles = 10,     // hall long-axis span (only used when the chance is positive)
    HallMaxLengthTiles = 18,
};
```

When the width range is open, growth corridors and loop corridors carve a straight rectangular tube (a
constant perpendicular band from one room edge to the other) and their door frames become multi-cell
openings. The drawn width is capped to the narrower of the two room edges the corridor spans, so a wide
draw still places against a smaller room by narrowing, and a loop corridor falls back to a 1-wide edge when
a wide band would not fit (so a loop still forms). A hall is a `DungeonRoomType.Hall` room whose long axis
runs along the corridor that reached it and whose girth is a normal room span, so it is provably longer than
any `RoomMaxTiles` room. When halls are enabled the plot must fit `HallMaxLengthTiles + 2` on both axes.

Both are deterministic: the width and hall decisions draw from the `rooms` RNG stream only when their range
is open, so a default config (`CorridorMinWidth == CorridorMaxWidth == 1`, `HallChancePercent == 0`) consumes
no extra randomness and reproduces every existing seed byte-for-byte (`DungeonLayout.LayoutHash`). The
per-cell sinks and `DungeonSolver` handle wide corridors and halls with no extra work.

## Roofed interiors (`CeilingMode`)

By default a dungeon is open-top (roofless, as seen from above). Set `DungeonConfig.CeilingMode = Roofed`
to have both sinks roof it so it reads as an enclosed cave:

```csharp
var config = new DungeonConfig
{
    MaxFloors = 2,
    CeilingMode = DungeonCeilingMode.Roofed,   // default is Open
    CeilingHeightMeters = null,                 // null -> FloorHeightMeters (flush with the floor above)
};
```

A ceiling (`DungeonPiece.Ceiling`) is placed over every walkable cell - AND over each `StairVoid`
headroom cutout - at that cell's own `floorY + CeilingHeightMeters`, EXCEPT where a walkable cell or another
`StairVoid` sits directly above at the same XZ (that upper cell's own slab is the roof, no double geometry). A
`StairVoid` sits on the UPPER floor above every tread, so roofing it caps the stair shaft at the upper floor's
ceiling height - a full ceiling height above the floor the climb emerges onto, well clear of the ~1.8 m capsule -
rather than leaving the shaft open to the sky. The treads themselves stay UNroofed at head height (the cell
directly above a tread is a `StairVoid`, which triggers the above-is-`StairVoid` exemption), so the ramp keeps
its climb clearance.
`DungeonStamp` additionally emits greedy-merged ceiling collision slabs (same pattern as the floor slabs,
lifted a ceiling height and facing down). This is a pure sink-time geometry choice: it never changes the
generated layout structure, so `Open` and `Roofed` layouts from the same seed share a `LayoutHash` and
`Open` output is byte-for-byte the pre-ceiling output.

## CLI (`ke-dungeon`, `tools/KeDungeon`)

A dev CLI over this package. Five verbs, exit codes 0 (success), 1 (a failed `verify`, or a `nav
--require-connected` check on a disconnected space), 2 (unknown verb, an unsupported option value such as a
non-zero `nav --yaw`, or a missing/invalid option), 3 (malformed input JSON):

```bash
dotnet run --project tools/KeDungeon -- generate --seed 2026 --out layout.json
dotnet run --project tools/KeDungeon -- generate --seed 2026 --config dungeon.config.json --out layout.json
dotnet run --project tools/KeDungeon -- preview --layout layout.json --out-dir preview/
dotnet run --project tools/KeDungeon -- verify --layout layout.json
dotnet run --project tools/KeDungeon -- bake --layout layout.json --map zone.map.json \
    --origin-x 120 --origin-z 0 --base-y 0 --yaw 0
dotnet run --project tools/KeDungeon -- nav --layout layout.json \
    --origin-x 120 --origin-z 0 --base-y 0 --agent-height 1.8 --require-connected
```

`generate` prints the `LayoutStats` summary and writes the layout JSON. `preview` renders one 8px-per-cell PNG
per floor for quick visual inspection (a fixed debug palette, not game content). `verify` re-runs
`DungeonSolver.Verify` and prints every error to stderr on failure. `bake` always uses `DungeonKitMap.Greybox()`
and loads the target map document if it already exists (so repeated bakes accumulate), otherwise creates a
fresh one.

`nav` calls `DungeonNav.Bake` (see below) and reports the result: per floor, its grid dimensions and
passable/blocked cell counts, then the whole space's connected-component count (`NavReport`,
`tools/KeDungeon/NavReport.cs`). `--agent-height` defaults to `DungeonNav.DefaultAgentHeight`.
`--require-connected` turns a report of more than one component into exit code 1, so the verb doubles as a
CI gate ("does this layout produce a fully navigable space"). Connectivity counts both same-layer 8-neighbor
grid adjacency (corner-cut prevented, matching `GridPathPlanner`'s own A* neighbor expansion) and every
`NavSpace.Links` stair connection, so it agrees with what `GridPathPlanner` can actually traverse rather than
just what looks adjacent on the grid. `nav --yaw` applies the same plot rotation as `bake --yaw`.
Roofed layout JSON retains its ceiling height, so `--agent-height` affects file-backed nav baking when the
requested agent does not fit below that ceiling.

## NPC pathfinding (`DungeonNav`)

`DungeonNav.Bake(layout, originX, originZ, baseY, agentHeight)` (`KhaozEngine.Dungeon`) turns a generated
layout into a navigable `NavSpace` for NPC pathfinding: one `NavGrid` layer per floor, joined by directed
stair `NavLink` connections a climber crosses between floors. Headroom-aware: in a `DungeonCeilingMode.Roofed`
layout, a cell whose ceiling clearance is below `agentHeight` bakes blocked even though its cell kind is
walkable. An `Open` layout never blocks on headroom. Render-free and deterministic: the same layout always
bakes the same space. The `Bake(layout, plot, agentHeight)` overload accepts a `DungeonPlotTransform`
and shares its rotation and translation with the geometry sinks.

```csharp
using KhaozEngine.Dungeon;
using KhaozEngine.Navigation;

var plot = new DungeonPlotTransform(120f, 0f, 0f, YawRadians: 0.5f);
NavSpace space = DungeonNav.BakeTransformed(layout, plot, agentHeight: 1.8f);
var planner = new GridPathPlanner(space);
```

Each floor f becomes one `NavGrid` layer covering the world-Y band `[baseY + f * FloorHeightMeters, baseY +
(f + 1) * FloorHeightMeters]`, with a cell walkable exactly when `DungeonLayout.IsWalkable` is true for its
`GetCell` kind on that floor AND, in a `Roofed` layout, its headroom to the ceiling (`CeilingHeightMeters`)
clears `agentHeight` (default `DungeonNav.DefaultAgentHeight`, 1.8, the shipped character capsule height).
The XZ grid uses `DungeonLayout.CellSizeMeters`, rotates around the plot origin by `YawRadians`,
then translates to `(OriginX, OriginZ)`. Cell lookup, path smoothing and waypoint centers honor this
transform, matching the same plot's `MapDoc` bake and runtime stamp. The original origin/baseY overload
remains a zero-yaw convenience. Stair topology and local clearance do not change under rotation.

Every stair run contributes a pair of directed links joining its top tread (`DungeonCellKind.StairUpper`, on
the lower floor) to its landing (`DungeonCellKind.StairTop`, one cell past the top tread on the floor above):
one link each way, so a path can climb or descend the stair. Landings are found by scanning every `StairTop`
cell on each floor `f >= 1` and matching it to the single 4-adjacent `StairUpper` cell on floor `f - 1`. Stair
links are keyed off cell kind alone, so headroom blocking never removes one.

## Determinism and completability

- **Deterministic.** Every random draw goes through `DeterministicRng` streams derived from the seed by name
  (`"rooms"`, `"gating"`, `"markers"`), each only consumed when that phase actually needs randomness (a
  `LockCount = 0` config, for example, draws nothing from the gating stream). The same config and seed always
  produce a byte-identical layout, verified by `DungeonLayout.LayoutHash` (a cross-platform-stable FNV-1a 64
  fold over the raster, rooms, edges, keys, and markers).
- **Completable by construction.** Every room is carved together with its connecting corridor or stair and
  that connection's doors in one atomic step, so a partially-built layout is never returned mid-carve.
- **Always re-proven.** `DungeonSolver.Verify` runs a cell-level flood fill from the entrance (collecting keys
  and unlocking their doors as it goes) plus four structural checks (edge cell kinds match the edge's kind,
  every key matches exactly one locked edge, room ids are unique, and no key sits behind its own lock).
  `DungeonGenerator.Generate` calls it on every generated layout and throws `InvalidOperationException` (with
  every reported error) if it fails, so an un-completable dungeon can never leave the generator. `Verify` is
  pure and read-only, so a hand-edited or hand-authored layout can be checked the same way.

Depends on `KhaozEngine.Primitives`, `KhaozEngine.MapDoc`, `KhaozEngine.Physics`, and `KhaozEngine.Navigation`
(`DungeonNav`). In the `Foundation` umbrella metapackage.

Part of [KhaozEngine](https://github.com/APKiwiOrg/KhaozEngine).
