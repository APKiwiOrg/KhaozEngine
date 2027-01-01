# KhaozEngine.TileEdit.Tool

The `ke-tileedit` dotnet tool: an MCP (Model Context Protocol) server that opens, queries, mutates, validates,
renders and saves KhaozEngine tile worlds over stdio, so an AI client can author a world before any GUI editor
exists. Every mutation runs through `KhaozEngine.TileWorld.Editing`, the same command layer the later GUI
editor uses, so an MCP edit and a GUI edit are the same undoable operation. Author-time dev tool, not a runtime
package.

## Install

```bash
dotnet tool install --global KhaozEngine.TileEdit.Tool
```

Installs the `ke-tileedit` command. The tool package includes `khaoz_native` under
`runtimes/<rid>/native/` for each supported RID, using the same native stage as `ke-mapedit`.

## Wiring into an MCP client

Register it as an MCP server. For a source run, build the
[native library for source runs](../native/README.md#library-for-source-runs) first. Its worlddata domain opens the tile
world, its render domain reads the models and its gpu domain draws the renders. Replace `/path/to/KhaozEngine` with the absolute path of the checkout and
`macos-arm64` with the preset of your host.

```bash
claude mcp add ke-tileedit -- dotnet run --project /path/to/KhaozEngine/KhaozEngine.TileEdit.Tool -c Debug -p:KhaozNativeLibPath=/path/to/KhaozEngine/native/out/build/macos-arm64
```

A library with the [worlddata domain](../native/README.md#world-data-domain) alone is enough to edit a world that has no
clearance rules, without renders. Measuring heights and checking clearance read models, and so do validation and save
in a world with clearance rules. They need the render domain, which brings gpu along, but no graphics device.

Against the packaged tool, once installed globally:

```bash
claude mcp add ke-tileedit -- ke-tileedit
```

Or run it ephemerally with `dnx`, no install required:

```bash
claude mcp add ke-tileedit -- dnx KhaozEngine.TileEdit.Tool
```

Equivalent `.mcp.json` entry (repo-local form):

```json
{
  "mcpServers": {
    "ke-tileedit": {
      "command": "dotnet",
      "args": ["run", "--project", "/path/to/KhaozEngine/KhaozEngine.TileEdit.Tool", "-c", "Debug", "-p:KhaozNativeLibPath=/path/to/KhaozEngine/native/out/build/macos-arm64"]
    }
  }
}
```

Swap `command`/`args` for `"ke-tileedit"` with no args once it is installed as a global tool.

## Session model

One world open at a time (`TileEditSession`): the `TileEditingDocument` being edited, the directory it came
from, and the catalog paths it resolved. All members lock internally, so a query sees one consistent world even
while another call is mid-edit.

**Tool calls execute in transport arrival order.** A batch of newline-delimited `tools/call` requests may be
written to stdin without waiting for each response. The server completes each call before starting the next, so
later edits observe earlier edits and a final `world_save` persists every mutation before it. Other protocol
messages remain independent, including request cancellation. A `notifications/cancelled` the server reads while
its call is still queued settles that call in the same transport order: the call never starts and gets no
response, and the next call starts once the calls ahead of it finish. A cancellation read after the call
started reaches the running tool through its cancellation token.

**World content.** `world_open` reads the catalogs listed in `world.json`. Catalog references and clearance
model paths must stay within the selected content root. Use `contentRoot` on `world_open` or `world_create`,
or start the server with `--content-root <directory>` for a default shared by all worlds. Without either
setting, the world directory is the root. References use relative paths with forward slashes, such as `../shared/catalog.json`
when the selected root contains both directories. `world_create` stores catalog references as supplied.
Clearance checks and height measurements resolve external glTF buffers and images relative to the model.
Those resources must resolve inside the session's content root, including after links are followed.
The tool names the model and the path when the content-root policy refuses a resource. The glTF reader
refuses absolute resource references and reports the reason and table row.
`world_open` replaces the open world, and `world_summary` reports unsaved changes.

World directories supplied to `world_open`, `world_create` and `world_finish_save` resolve from the process
working directory when relative, as does a relative `contentRoot`. Other caller-supplied paths resolve from
the open world directory. After an open uses staged regions, the server warns on stderr if it is writable.
Run `world_finish_save` before
copying or committing that world. Saving works on drives without locks, where simultaneous writers can still
leave an unreadable world. The server warns on stderr when it saves without an exclusive lock.

**One verb is one undo step.** The session seals the gesture after every command, so the drag coalescing the
command layer offers never fires over MCP, where each call is a discrete instruction rather than one sample of
a held mouse button. Two `object_move` calls that quietly became one undo step would leave a client unable to
step back through its own edits. `undo(steps)` and `redo(steps)` move up to that many steps and report how many
actually moved. The GUI editor of a later round drives `TileEditingDocument` directly and keeps the coalescing
for its drag tools.

**Collision is kept in step automatically.** Each command rebakes the derived collision map over its own dirty
rects, so `collision_at`, `is_walkable`, `path` and `walkable_rect` answer correctly on the call right after an
edit, with no explicit rebake verb and no full-world rebake.

**Errors keep their message.** A `TileWorldException`, an `ArgumentException` or an out-of-range plane reaches
the client with the lower layer's own precise text rather than a generic failure, through one guard every verb
goes through.

## Refusals

Direct in-process session operations, object, prefab and foliage queries and foliage mutations keep the exact
`TileWorldException` type for the refusals below. Inspect its `Reason` and identifiers rather than parsing the
message. MCP error responses retain the human-readable text described above. Every tool guard retains the original exception
in `McpException.InnerException`, so
in-process tool callers inspect the inner family's reason and identifiers. An existing `McpException`
passes through unchanged.

| `TileWorldRefusal` reason | Refuses | Identifiers |
| --- | --- | --- |
| `CatalogArchetypeMissing` | Placing or scattering an archetype absent from the catalogs | `ArchetypeId` |
| `ObjectMissing` | Querying an absent object id through `QueryService.ObjectGet` | `ObjectId` |
| `SessionOpenFailed` | Opening a world when loading fails without a known tile-world refusal | Supplied path as `SourceName`, original `InnerException` |
| `SessionWorldExists` | Creating a world in a directory already holding a manifest | Supplied `WorldDirectory`, manifest path as `SourceName` |
| `SessionNotOpen` | Any operation requiring an open world before opening or creating one | Owned read-only `RequiredTools` containing `world_open` and `world_create` |
| `SessionClearanceFailed` | Saving a world with clearance issues | `WorldId`, total `IssueCount`, complete owned read-only `Issues` and `Overlaps`, `MeshRoot`, `ResolvedMeshRoot` |
| `PrefabDirectoryMissing` | Listing prefabs in a directory that does not exist | Normalized absolute directory as `SourceName` |
| `ClearanceBlockMissing` | Setting or removing a rule before declaring a clearance block | `WorldId`, owned read-only `RequiredTools` containing `clearance_set` |
| `FoliageLayerMissing` | Querying, replacing density, painting or removing an absent foliage layer | `LayerId` |
| `FoliageCatalogArchetypeMissing` | Setting a foliage layer with an archetype absent from the catalogs | `LayerId`, `ArchetypeId` |
| `FoliageCatalogUnderlayMissing` | Setting a foliage layer with an allowed material absent from the catalogs | `LayerId`, `MaterialId` |

`TileEditSession.Open` passes known `TileWorldException` instances through unchanged. Its fallback
`SessionOpenFailed` preserves an otherwise unstructured load failure as the original inner exception.
A refused create or open leaves the current world open. Plain parameter checks remain BCL exceptions.

Direct mutation service calls propagate the command and document reasons. See the
[editing refusal table](../KhaozEngine.TileWorld.Editing/README.md#refusals) and the
[TileWorld refusal table](../KhaozEngine.TileWorld/README.md#refusals) for object and marker identifiers.

### Catalog edit refusals

`CatalogWriter.SetCollisionHeights` uses the same `TileWorldRefusal` enum. Invalid heights throw
`CatalogEditRangeException`, derived from `ArgumentOutOfRangeException`, with the original `ParamName`
(`heights`) and `ActualValue` plus the offending `ArchetypeId`. The other edit refusals retain the exact
`TileWorldException` type. Null arguments and blank paths remain ordinary parameter exceptions.

| `TileWorldRefusal` reason | Refuses | Identifiers |
| --- | --- | --- |
| `CatalogEditHeightInvalid` | A requested height that is not finite and positive | `CatalogEditRangeException.ArchetypeId`, `ParamName`, `ActualValue` |
| `CatalogEditJsonMalformed` | Catalog bytes that cannot be read as JSON | Original `JsonException` in `InnerException` |
| `CatalogEditReadFailed` | A source catalog that cannot be read | `SourceName`, original `InnerException` |
| `CatalogEditNotObject` | A JSON root that is not an object | `SourceName` when prepared from a file |
| `CatalogEditArchetypesMissing` | Requested archetypes absent from the catalog | Complete ordinal-sorted, owned read-only `ArchetypeIds` snapshot |
| `CatalogEditArchetypeDuplicate` | A requested archetype defined more than once | `ArchetypeId` |
| `CatalogEditHeightDuplicate` | A requested archetype with repeated height properties | `ArchetypeId`, `Field` equal to `collisionHeight` |

`Prepare` and `WriteCollisionHeights` add `SourceName` to a byte-splice `TileWorldException` without changing
its specific `Reason` or identifiers. The new wrapper retains the exact original exception in
`InnerException`, including a malformed-JSON refusal's own parser cause. These refusals write nothing.
Post-edit loader validation propagates the loader's catalog reason and source unchanged.

## Coordinate conventions

- **Tile space throughout the query and mutation surface**: x runs east, z runs north, and a plane is a storey
  index from 0.
- **A rect is four ints, `x, z, width, height`, with the far edges EXCLUSIVE**, so `(0, 0, 64, 64)` is tiles
  0..63 on both axes. `x, z` is the rect's south-west corner.
- **Heights live on tile CORNERS, not tiles**, so every rect in the height family is a rect of corners: the
  corners of tiles (0, 0) to (3, 3) are the rect `(0, 0, 5, 5)`, one wider and one deeper than the tiles they
  carry.
- **Rotation is quarter turns clockwise**, 0 west, 1 north, 2 east, 3 south, on objects, overlay shapes and
  prefab stamps. Outside 0..3 is refused rather than masked.
- **Regions are 64x64 tiles.** Region `(rx, rz)` covers tiles x `rx*64 .. rx*64+63` and z `rz*64 .. rz*64+63`.
- **`render_view` is the one exception: it speaks WORLD metres**, where y is up and world z is MINUS tile z
  (north is minus world z). To look at tile (10, 20) from the south-east, put the target at world
  (10.5, 0, -20.5) and the eye at (18, 8, -12). `render_topdown` takes a tile rect like everything else.

**Rows on the wire run NORTH FIRST.** Every ASCII map and every height row set has row 0 as the HIGHEST z of
the rect, each row running west to east, which is the way round a top-down render reads. `height_get_rect`
hands its rows straight to `height_set` without flipping the terrain.

## Verb surface (56 tools)

### World, catalogs, regions, history

| Verb | What it does |
|---|---|
| `world_open(path, contentRoot?)` | Opens the world in a directory, replacing any open world. Returns the path, identity and a full summary. |
| `world_create(path, id, displayName, catalogPaths, planeCount = 4, tileSize = 1, contentRoot?)` | Creates a world with one empty region at (0, 0) and keeps it open. Checks whether the directory already holds a world under the save lock. |
| `world_save(replace = false)` | Validates the world and clearance, then commits a revision at home. Returns its directory and hash. A changed destination is refused unless the fully loaded world explicitly replaces it. |
| `world_save_copy(path)` | Saves a copy while preserving the open world's home, history and saved point. |
| `world_finish_save(path)` | Completes a staged save and verifies its region files under the save lock. Reports promoted regions, removed staging files and leftover scratch files. Works without an open world. |
| `world_summary()` | Id, display name, directory, plane count, tile size, region/object/marker counts, world hash, dirty flag, undo and redo depths with their labels, and the manifest's catalog paths. |
| `world_validate()` | Every validator issue, then every clearance issue, as `[code] message` rather than a failed call. Returns a valid flag and the list. |
| `catalog_list(kind)` | The loaded catalogs' `materials` or `archetypes`, so a client knows the legal ids before it paints or places. Each archetype carries its footprint, collision kind and authored `collisionBoxes` in the mesh's local metres. |
| `region_create(rx, rz)` | Materialises an empty 64x64 region, void ground until something paints it. |
| `region_delete(rx, rz)` | Deletes a whole region, tile layers, objects and markers included. The undo puts all of it back. |
| `region_list()` | Every region the world holds, south row first and west to east, each with its tile rect and its object and marker counts. The map of where the world actually exists. |
| `undo(steps = 1)` | Steps back, stopping early when the stack runs out. Reports how many moved, the depths and labels, and the hash after the move. |
| `redo(steps = 1)` | The same forwards. |

### Tiles

| Verb | What it does |
|---|---|
| `tile_get(x, z, plane)` | One tile in full: both material ids with their catalog names, overlay shape and rotation, authored settings, DERIVED collision flags and blocked state, the four corner heights in centimetres, and which region holds it. |
| `tile_set(x, z, plane, underlay?, overlay?, shape?, rotation?, settings?)` | Paints one tile, exactly a 1x1 `tiles_fill`. |
| `tiles_fill(x, z, width, height, plane, underlay?, overlay?, shape?, rotation?, settings?)` | Paints every tile of a rect. A layer left null is not touched, so a fill can repaint the ground without disturbing what was built on it. Underlay 0, overlay 0, shape `Full`, rotation 0 and settings `none` CLEARS the rect back to void ground. |
| `tiles_get_rect(x, z, width, height, plane, layer)` | One layer of a rect as an ASCII map with the legend that decodes it. |

`shape` is a NAME (`Full`, `DiagonalHalf`, `CornerQuarter`, `CornerThreeQuarter`, case-insensitive) and
`settings` a comma list of NAMES (`None`, `Blocked`, `Indoors`, `Bridge`, `NoDraw`, `FeatherOverlay`), with `none` or an empty
string clearing every flag. A number is refused in both, so a wrong enum value cannot land silently.

### Cosmetic foliage

| Verb | What it does |
|---|---|
| `foliage_layer_set(layer)` | Adds or replaces a complete validated layer. `density` is base64 row-major bytes and must contain `width * height` samples. |
| `foliage_get(id?)` | Reads one detached layer, or lists all layers in authoring order when id is omitted. |
| `foliage_density_set(id, width, height, rows)` | Replaces the complete density raster from numeric 0 to 255 rows. Dimensions must match the configured layer. |
| `foliage_paint(id, worldX, worldZ, radius, density, hardness)` | Paints a circular brush in world metres. Hardness 0 is fully soft and 1 is a hard circle. |
| `foliage_remove(id)` | Removes a layer. |

Every foliage mutation is one undo step and changes no gameplay object or collision. In the layer object and
`foliage_density_set`, X advances within each row. Row 0 starts at `originZ` and later rows advance along
positive world Z. This is a world-space raster convention, so it differs from the north-first tile maps and
height rows above. Tile north maps to negative world Z. `allowedUnderlays` applies to the visible material at
the sample, including the painted part of a shaped overlay. A door clearance uses objects tagged `door` on the
layer plane.

Required foliage lookups and catalog reference checks use the reasons in the [refusal table](#refusals).
These refusals leave the document and undo history unchanged, including when replacing an existing layer.

`tiles_get_rect` legends, one character per tile:

| Layer | Legend |
|---|---|
| `underlay` / `overlay` | one base36 digit of the material id modulo 36, `.` for id 0 (void, or no overlay). Ids above 35 wrap, `tile_get` names the exact id |
| `shape` | `.` full tile, `d` diagonal half, `q` corner quarter, `t` corner three quarter |
| `settings` | `.` none, `b` blocked, `i` indoors, `r` bridge, `x` nodraw, `B` blocked and nodraw, `+` another mix |
| `collision` | `#` blocked, `\|` a west or east wall, `-` a north or south wall, `+` both, `.` open, `v` no region |

The collision map's `v` matters: the collision map answers blocked for a region the world does not hold, and an
author reading a map needs to tell "there is a wall here" from "there is no world here".

### Clearance

| Verb | What it does |
|---|---|
| `clearance_get()` | The world's clearance block: mesh root relative to the world directory, cell size in metres, waiver tag and the rules in authoring order. Null when the world declares no block. |
| `clearance_set(meshRoot, cellSize = 0.1, waiverTag?)` | Creates the block, or replaces its header keeping its rules. Every call sets all three fields, so an omitted `cellSize` or `waiverTag` resets to its default rather than keeping the current value. Pass the current values from `clearance_get` to keep them. `meshRoot` uses forward slashes, and a rooted one or one with a backslash is refused on every OS. |
| `clearance_rule_set(name, subjectTags, obstacleTags, tolerance = 0)` | Adds a rule, or replaces the rule of the same name in place. Refuses when the world has no block, so run `clearance_set` first. |
| `clearance_rule_remove(name)` | Removes one rule by name. Refuses an unknown name. |
| `clearance_check()` | Runs the check against the meshes on disk and reports a clear flag and every issue as `[code] message`, writing nothing. |

Direct clearance validation uses `TileClearanceArgumentException`, an `ArgumentException` subtype sharing
`TileWorldRefusal` with `TileWorldException`. Unknown rule removal exposes `ClearanceRuleMissing` with
`RuleName`, a rooted mesh root exposes `ClearanceMeshRootRooted` with `MeshRoot`, and an empty tag list exposes
`ClearanceTagsEmpty` with `RuleName`, `Field` and `TagCount`. Tool callers reach these values through
`McpException.InnerException`. The complete clearance reasons and identifiers are in the
[TileWorld refusal table](../KhaozEngine.TileWorld/README.md#refusals).

Each mutation is one undo step through `SetClearanceCommand` and changes no tile, object or collision. A rule
makes every object whose archetype carries any subject tag keep its mesh clear of every object whose archetype
carries any obstacle tag, allowing `tolerance` metres of depth. The waiver tag is an OBJECT tag, set with
`object_set_tags`, and exempts that object from every rule. The codes are `clearance.overlap` (a subject inside an
obstacle, at its deepest point), `clearance.mesh` (a matched archetype with no `meshRef`, a mesh that cannot be
read, or a mesh root that is not a directory) and `clearance.rule` (a rule whose tags match no archetype). The
block, the solid model and its limit are in the [`KhaozEngine.TileWorld` README](../KhaozEngine.TileWorld/README.md#clearance).

A changed world on disk reports `WorldChangedOnDisk` with the changed regions when available. Reopen it,
save a copy, or use `world_save(replace: true)` to overwrite it with a fully loaded document. A refused or
uncertain save keeps pending edits dirty. Retry an uncertain save at the same destination.
`SavedWithLeftovers` has committed and clears covered dirty marks at home. Run `world_finish_save` to move
staged region files into place. It counts scratch files and does not remove them.
A blocked deletion reports `WorldSaveIoFailed` with `SavedWithLeftovers`, `Region` and `SourceName`. The world
loads without that region, and the unlisted normal file stays until the region is added again or somebody deletes
it. The error names only the first file that failed, which can be a staged `.new` file. Never delete a `.new`
file, because it can be the only copy of a saved region. After `SavedWithLeftovers`, delete a normal region file
by hand only when `world.json` no longer lists its region. After an uncertain save, retry instead.
`WorldStaleRegionDeleteFailed` is no longer raised.

**`world_save` refuses a world with any clearance issue** whenever the world declares rules, after the validator
passes. The native check uses one version of the loaded world and catalogs while the tool supplies the mesh
geometry. In-process callers inspect `SessionClearanceFailed` through `McpException.InnerException`.
It carries `WorldId`, the full `IssueCount`, all `Issues`, the authored `MeshRoot` and the normalized absolute
`ResolvedMeshRoot`. `Overlaps` holds every penetrating pair as an immutable `TileClearanceOverlap` with
`RuleName`, `SubjectObjectId`, `ObstacleObjectId` and sampled `Depth` in metres. Each corresponding issue also
carries that value in `TileWorldIssue.Overlap`, and its `Code` remains `clearance.overlap`. Non-overlap issues
leave `Overlap` null. Both exception collections are owned read-only snapshots. Nothing is written and the
dirty state is retained. Fix the placement, or tag a deliberate overlap with the waiver tag, which is a decision
for the world's owner. `world_validate` reports the same issues without failing. MCP text responses still list every
issue one per line.

The editor resolves `meshRoot` from the world directory and each `meshRef` from the mesh root. Both stay inside
the content root. A `GltfTileMeshGeometry` caches the resolved meshes across saves and checks, so an unchanged glb
is parsed once. It is replaced lazily at the next check after
the resolved root changes, whether through `clearance_set` or an undo or redo of one, and on `world_open` or
`world_create`. Each glb is stamped with its last write time and length and re-read when the stamp changes, and a
missing glb is probed again on every check, so a glb exported or re-exported while the world is open is seen at
the next save or check with no `world_open`. Only the named file is stamped, so a `.gltf` whose external buffers
change on their own keeps its old geometry until the `.gltf` itself is rewritten.

### Heights (corner rects, rows north first)

| Verb | What it does |
|---|---|
| `height_set(x, z, width, height, plane, rows)` | Writes explicit corner heights in centimetres. `rows[0]` is the highest z, each row west to east and `width` long, `height` rows in total. |
| `height_raise(x, z, width, height, plane, deltaCm, falloff = 0)` | Raises (negative lowers) the corners, optionally fading the delta out toward the rect's edge ring so the patch blends in. Falloff 1 fades to nothing on the edge ring. |
| `height_flatten(x, z, width, height, plane, toCm?)` | Levels every corner to one height, or to the rect's own rounded average when none is given. This is how a building gets flat ground. |
| `height_smooth(x, z, width, height, plane, iterations = 1)` | An iterated box blur over the corners, blending into the terrain around them. 1 to 64 passes. |
| `height_get_rect(x, z, width, height, plane)` | Reads the corner heights, north first, in the exact shape `height_set` takes. |
| `height_import(pgmPath, x, z, width, height, plane, minCm, maxCm)` | Resamples a binary PGM or PNG heightmap onto the corner rect, black to `minCm` and white to `maxCm`. |

Every height verb also reports how many corners the rect COVERED against how many actually LANDED. They differ
where the rect reached space no region holds, which the lattice edge-extends into rather than refusing, so a
brush overlapping the edge of the world is normal and the two counts are how a client sees how much of it took.

**`height_import` reads PGM and PNG.** Binary PGM (netpbm P5) may carry 8-bit or 16-bit
samples. PNG may use any colour type and bit depth. PNG greyscale is read directly, scaled to 8 bits below 8, alpha is ignored, and RGB, RGBA or palette input uses the red channel.
Interlaced PNG is accepted. Write PGM
headers with LF line endings: a header terminated with CRLF spends its CR as the single delimiter byte and leaves
the LF as sample 0, shifting the whole raster. The image's own row 0 is treated as the NORTH edge of the rect.

### Objects

| Verb | What it does |
|---|---|
| `object_place(archetypeId, x, z, plane, rotation = 0, tags?)` | Places one object from a catalog archetype and reports the id the document allocated. The archetype's collision kind is what makes the tile a wall or a solid block. |
| `object_move(id, x, z, plane)` | Moves the anchor, and the plane with it. The dirty rects cover both footprints. |
| `object_rotate(id, rotation)` | Turns it in place. A non-square archetype covers different tiles afterwards, so both footprints are reported. |
| `object_remove(id)` | Deletes it. The undo puts it back with the id it had, so every reference still resolves. |
| `object_set_tags(id, tags?)` | Replaces the authoring tags outright. Null or empty removes every tag. |
| `object_get(id)` | Archetype, anchor, plane, rotation, tags, the tile rect its rotated footprint covers, and `collisionBoxes`: where each authored collision box stands in world metres. |
| `objects_in_rect(x, z, width, height, plane?)` | Every object whose ANCHOR falls inside the rect, in id order. An object anchored just outside but overhanging in is NOT listed, so widen the rect by the largest archetype when that matters. |
| `object_find(archetypeId?, tag?)` | Every object in the world matching an archetype, a tag, or both, in id order. Both null lists everything. |
| `objects_line(archetypeId, fromX, fromZ, toX, toZ, plane, rotation = 0)` | One object per tile of the straight line between two tiles, both ends included, as a SINGLE undo step. The fence and wall-run verb. |
| `objects_scatter(archetypeId, x, z, width, height, plane, spacing, jitter, seed)` | A deterministic scatter over a rect as a SINGLE undo step: a grid at `spacing`, each point jittered from a hash of that point and the seed, skipping blocked and already-occupied tiles. |

Both batch verbs report how many landed and their ids, so the batch can be tagged or removed as a unit. The
same scatter arguments always produce the same world, and an empty scatter is a legitimate answer for a crowded
rect.

### Markers

| Verb | What it does |
|---|---|
| `marker_set(name, x, z, plane, tags?)` | Places the named marker, or moves it when the name is taken (names are unique world-wide). |
| `marker_remove(name)` | Deletes it. The undo puts it back with its tags. |
| `marker_list()` | Every marker in name order, each with its tile, plane and tags. |

A marker is a uniquely named point on a tile carrying tags and nothing else. It is how a world names the places
a game looks up later (a spawn, a shop door, a quest step) without inventing an object for them, so markers
draw nothing and block nothing.

### Prefabs

| Verb | What it does |
|---|---|
| `prefab_save(x, z, width, height, planeFrom, planeCount, savePath, includeObjects = true, includeMarkers = true)` | Extracts a rect of the world into a prefab FILE. The file name without its extension becomes the prefab's name. |
| `prefab_place(prefabPath, x, z, plane, rotation = 0)` | Stamps a prefab with its south-west corner at the tile, turned by the given quarter turns. Everything it carries lands as a SINGLE undo step. |
| `prefab_list(directory)` | The prefab json files in a directory, by name, each with its full path and size. Fails when the directory does not exist. |

`prefab_save` writes a file without changing the world or its history. Redoing `prefab_place` restores
the recorded stamp and its original object ids. With the same surrounding world, the hash matches the first
placement.

### Derived collision

| Verb | What it does |
|---|---|
| `collision_at(x, z, plane)` | The flag names, whether the tile is blocked outright, and whether a one-tile agent standing there could step north, east, south or west. Use it to work out why a path refuses to go somewhere. |
| `is_walkable(x, z, plane, agentSize = 1)` | Whether an agent that many tiles square, anchored here and extending north and east, stands clear: no tile of the footprint is blocked and no wall lies between two of its tiles (`TileCollision.CanStand`). The same footprint rule the pathfinder walks with. |
| `path(fromX, fromZ, toX, toZ, plane, agentSize = 1, maxRadius = 64)` | The walk between two tiles on one plane, and the tiles it steps through. |
| `walkable_rect(x, z, width, height, plane)` | What a one-tile agent could stand on over a rect, as an ASCII map: `#` blocked, `.` open. North first. |

Collision is DERIVED, never authored: it is baked from the tiles' own `Blocked` setting plus the collision kind
of every object standing on them. The way to change what these verbs report is to paint a setting or place an
object and ask again. An archetype's `collisionBoxes` refine only the physics shape: a boxed object still blocks
the tiles its collision kind blocks, so these verbs read the same with or without them. `object_get` and the
`collision` overlay show the boxes themselves.

The boxes are read, validated and kept by the tool like every other catalog field. `world_open` loads them through
the engine loader, which refuses an inverted, empty or non-finite box and boxes on a kind that builds no object
collider, `catalog_list` reports them as authored, and `archetype_set_collision_heights` rewrites only
`collisionHeight`, so every byte of a box survives a height write. A box edited in the catalog file outside the tool
needs `world_open`, like any other catalog edit. The field and placement rules are in the
[`KhaozEngine.TileWorld`](../KhaozEngine.TileWorld/README.md#catalogs-and-validation) and
[`KhaozEngine.TileWorld.Physics`](../KhaozEngine.TileWorld.Physics/README.md#what-becomes-a-collider) READMEs.

`path` never changes plane. An unreachable goal still returns the steps to the NEAREST reachable tile with
`reached` false, and so does a goal simply further away than `maxRadius`, which is a search-window limit rather
than a verdict on the world. Widen `maxRadius` before concluding a place is cut off.

### Archetype collision heights

| Verb | What it does |
|---|---|
| `archetype_measure_heights(kitRoot)` | Every archetype of the open catalogs with its model top in metres above the mesh's local base (max Y of the glb's vertices), its collision kind, the height its catalog already records, and an error when it could not be measured. Read-only. |
| `archetype_set_collision_heights(heights, overwrite = false)` | Writes `collisionHeight` into the catalog file that defines each archetype. Returns each change with its file, the skips, the per-entry errors and `sessionRefreshError`. |

A physics consumer needs a height on every `Wall` and `WallCorner` archetype and on every `Solid` and `Diagonal`
one that lists no `collisionBoxes` (each box carries its own top), and these two
fill it from the kit. `kitRoot` resolves against the world directory when relative and must exist.
Choose a `kitRoot` that contains the models and give each model a `meshRef` relative to it with forward slashes.
A model's external glTF buffers and images must resolve inside the open world's content root. Measuring uses the
transformed geometry of each material part and preserves its weld boundaries. It requires the engine's
native library with the `render` domain. A missing or unreadable model is an error entry, and so is a model top
at or below 0, which the catalog loader would refuse. Those archetypes take a hand-set height. The good rows of
the measure result pass straight into `heights`, since both carry `id` and `height`.

Writing changes catalog FILES, never the world, so it is not an undo step. Each height goes into the one file the
loader recorded the archetype from (`TileWorldCatalogs.ArchetypeSource`). `CatalogWriter` edits the JSON text
in place: a new `collisionHeight` goes right after `collisionKind` (or last when the entry has none) with
the entry's own separator, line ending and indentation, an existing one has only its value replaced, and
comments, trailing commas, a byte order mark and every other byte stay. A catalog with nothing to change is not rewritten. The
number is the float's shortest invariant round-trip form. An archetype that already records a height is skipped
unless `overwrite`, a height that is not a finite number above 0 or an id the open catalogs do not define is an
error entry, and every file is checked to load before any is written.

Afterwards ONLY `collisionHeight` is refreshed in the open session, read back from the files, so the next verb sees
the new heights without a `world_open`. Any other catalog edit made outside the tool (a new archetype, a changed
footprint or collision kind) still needs `world_open`. If the refresh fails because another of the world's catalog
files no longer loads, the written files are still reported as changed and `sessionRefreshError` carries the
loader's message and says `world_open` is needed. It is null otherwise, and a call that wrote nothing does not
refresh at all. `errors` holds per-entry errors only.

### Renders

| Verb | What it does |
|---|---|
| `render_topdown(x, z, width, height, plane, pxPerTile = 4, overlays = "", savePath?)` | An orthographic top-down PNG of one plane over a tile rect, north up and west left, exactly `pxPerTile` pixels per tile, so the image is `width * pxPerTile` across. |
| `render_view(eyeX, eyeY, eyeZ, targetX, targetY, targetZ, width = 640, height = 480, observerX?, observerZ?, savePath?)` | A perspective PNG from an eye toward a target, both in WORLD metres. The eye and the target must not coincide. |

**Both return the image INLINE**, as two content blocks: a text block naming the framing (rect, plane, scale,
overlays for the top-down, or eye, target, size and roof observer for the view), then the PNG itself. The text
comes first so a client can map image pixels back to tiles before it looks at them. `savePath` is optional and
additive: when given, the PNG is ALSO written there (the directory is created, a relative path resolves against
the world directory) and the saved path joins the framing line, so a client reading only the text still learns
where the file went.

`overlays` is a comma list painted into the captured pixels afterwards: `grid` (one line per tile edge),
`collision` (blocked tiles tinted, each wall drawn on the edge it blocks, and each authored collision box of an
object on the queried plane filled where physics places it, turned with the object), `objects` (a dot at each anchor,
coloured by archetype, for the QUERIED plane only, since one dot per plane stacked on a tile would say nothing
about either) and `regions` (the borders between regions). They paint in a fixed order whatever order they were
asked in, so the anchors stay on top and two renders of the same overlays look the same. Empty paints none, and
an unknown name fails before any GPU work.

`observerX`/`observerZ` pin the tile the roof rule is judged from, so a shot aimed inside a building hides that
building's roof. Give both or neither: null for both uses the tile under the target, and one alone is refused
rather than silently ignored.

Meshes are greybox boxes sized from each archetype's footprint and collision kind, so a render reads as
structure rather than as art. A resolver that loads a game's real glb by mesh reference is later work.

**These two are the only verbs that need a GPU** (a headless Metal or Vulkan device, through
`TileWorldSnapshot` over `Render3DSnapshot`, the same code path the render goldens take). Every other verb runs
on a machine with no display or graphics device, and a render on a machine without a headless device fails with
a precise error rather than hanging.

## An authoring walkthrough

```text
world_create("/abs/path/assets/worlds/hollowmere", "hollowmere", "Hollowmere",
             ["../../catalogs/ground.json", "../../catalogs/archetypes.json"], contentRoot: "/abs/path/assets")
catalog_list("materials")                      # learn the legal ids before painting
tiles_fill(0, 0, 64, 64, 0, underlay: 2)       # grass over the whole starter region
height_raise(20, 20, 13, 13, 0, 220, 0.8)      # a hill, faded out at its edge ring
height_smooth(18, 18, 17, 17, 0, 2)            # blend it into the flat ground around it
height_flatten(8, 8, 7, 7, 0)                  # level the ground the house will sit on
prefab_place("prefabs/cottage.json", 8, 8, 0)  # or object_place, one piece at a time
objects_line("fence", 4, 4, 4, 20, 0)          # a run of fence posts, one undo step
objects_scatter("tree_oak", 40, 0, 24, 24, 0, spacing: 3, jitter: 1, seed: 7)
marker_set("spawn", 10, 10, 0)
walkable_rect(0, 0, 32, 32, 0)                 # cheap ASCII check before rendering
render_topdown(0, 0, 64, 64, 0, pxPerTile: 6, overlays: "grid,collision,objects")
clearance_check()                              # meshes kept clear of each other, when the world declares rules
world_validate()                               # what world_save would refuse, without failing
world_save()
```

Read an area with `tiles_get_rect` or `walkable_rect` for a few hundred tokens rather than thousands of
`tile_get` calls, then drill into the specific tile a map raised a question about. `world_summary` after a
batch of edits shows where the history and the dirty flag stand. The flag clears at the saved history point.

## Composition

`QueryService`, `MutationService` and `RenderService` share the open `TileEditSession`.
`TopDownOverlayPainter` paints the requested overlays into the captured top-down image.

`Tools/McpBootstrap.cs` is the one place the server's services and verb classes are registered, shared by the
stdio host in `Program.cs` and by the in-process wire-level tests, so the two can never disagree on which verbs
exist. Logging routes to stderr, so it never corrupts the JSON-RPC stream on stdout, and the host shuts down
cleanly when stdin closes.

Full document format, the command layer every mutation goes through, and the render arm sharing this same
model: [`KhaozEngine.TileWorld`](../KhaozEngine.TileWorld/README.md),
[`KhaozEngine.TileWorld.Editing`](../KhaozEngine.TileWorld.Editing/README.md), and
[`docs/design/TILE-WORLD-DESIGN-2026-08-15.md`](../docs/design/TILE-WORLD-DESIGN-2026-08-15.md). The
`ke-tileedit` section of [`docs/USING-KHAOZENGINE.md`](../docs/USING-KHAOZENGINE.md) has the same wiring
example plus more on the session model.

Part of [KhaozEngine](https://github.com/APKiwiOrg/KhaozEngine).
