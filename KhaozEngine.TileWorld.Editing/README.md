# KhaozEngine.TileWorld.Editing

`PendingRebuilds` is a read-only view of the pending renderer work. Once the renderer consumes it, use
`AcknowledgeRebuilds()` to clear it.

The editing kernel over a `KhaozEngine.TileWorld` document: every mutation is a reversible command, so undo
and redo behave the same way whoever issued the edit. GPU-free and render-free, in the `Foundation` umbrella,
referencing `KhaozEngine.TileWorld` and `KhaozEngine.Imaging` for PNG heightmap imports. See the
[tile-world design](../docs/design/TILE-WORLD-DESIGN-2026-08-15.md).

## Why it is its own package

A tile world is authored from two frontends: the `ke-tileedit` MCP tool (an AI client over stdio) and, in a
later round, an in-engine GUI editor. Both mutate the same document and both need the same undo stack. Putting
the command layer here rather than in either frontend means the two cannot drift apart on what a single edit
is, and it keeps the layer free of any Gui or Render3D dependency, which is what lets a headless test cover the
whole thing.

The `MapDoc` side of the engine learned this the other way round: its command stack lives inside
`KhaozEngine.MapEditor`, which drags in Gui, Render3D and Terrain.Render3D, so the `ke-mapedit` tool carries a
renderer it only needs for two verbs. This package is that shape corrected.

## Quick start

```csharp
using System.IO;
using System.Linq;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;

string dir = "assets/worlds/hollowmere";
TileWorldDocument doc = TileWorldFile.Load(dir);
// manifest catalog paths are relative to the WORLD directory, so resolve them against it
TileWorldCatalogs catalogs = TileWorldCatalogs.Load(
    doc.CatalogPaths.Select(p => Path.IsPathRooted(p) ? p : Path.Combine(dir, p)));
var editing = new TileEditingDocument(doc, catalogs);   // bakes the collision map once, up front

// one edit: paint a 16x16 patch of grass on the ground plane
editing.Execute(new SetTilesCommand(new TileRect(0, 0, 16, 16), plane: 0,
    underlay: 1, overlay: null, shape: null, rotation: null, settings: null));

// a factory reads the document and hands back the command that expresses the edit
editing.Execute(TileEditOps.Raise(doc, new TileRect(4, 4, 9, 9), plane: 0, deltaCm: 150, falloff: 1f));

editing.Undo();                       // the hill is gone, collision rebaked over the same rects
editing.Redo();                       // and back

foreach (TileDirtyRect d in editing.PendingRebuilds)
    view.MarkDirty(d.Rect, d.Plane);  // a TileWorldView, if this frontend has a renderer.
                                      // d.FoliageLayerId names the layer when only foliage changed there
editing.AcknowledgeRebuilds();

TileWorldFile.Save(doc, "assets/worlds/hollowmere");
editing.MarkSaved();                  // records the current history position and seals the gesture
```

## The command contract

Each apply marks the world's metadata and captures a region before the first write to it, including
writes through a layer, object or list. Nested edits capture their own first-write state. If the command,
its preparation or its merge throws, the world returns to the mark and the history keeps both stacks.
The object id allocator only advances. Catalog edits, files, other worlds and a game's command fields
are outside the mark.

Engine commands record what they changed. Undo checks the values the step left before restoring the previous
ones. Redo checks the previous values before restoring the recorded effect, including object ids. A write
beside the step survives. A write over the step can cause `EditConflict`, and an unloaded region that the
record needs causes `RegionNotLoaded`. Use the refusal's structured fields to locate the difference.
When multiple rows share a writer key before or after an edit and their sequence changes, the record
covers the whole group. A direct change to any member can refuse the entire replay.
The record remains available for retry. Load the region or resolve the conflict and retry. To abandon the
history, call `History.Clear()`. It preserves the world and an already current saved position.

Engine edits made through history replay in loaded regions. A snapshot that inserts duplicate ids or names
by hand can conflict on redo. Replay can restore duplicates that the files supplied, within their original count.

A game command's own `Apply` and `Revert` run inside a step. Engine command records belong to that invocation.
When a game command redoes an apply of the same nested command instance, a placement reuses its previous id
and a snapshot replays its effect without running its action. Applies taken back within the game command
still count in the replay sequence. Extra applies run as new edits. If a nested snapshot edits an object
the game command created with `document.AddObject`, redo may refuse when the new id differs. Create the
object inside the snapshot or through `PlaceObjectCommand`.

`TryMerge` runs last, after preparing the edit, and may edit the game's own command fields or catalogs.
Keep all world writes in `Apply` and `Revert`. When a game command absorbs another, its `Revert` must undo
the absorbed engine commands before its own, in reverse apply order. Undo refuses if an absorbed record
was skipped and all its recorded values still stand. On redo, the merged command's snapshot actions run
again so they can produce the full gesture.

## `TileEditHistory` and `TileEditingDocument`

The history groups moves of the same object into one gesture. It folds uninterrupted single-row moves
into one change from the first origin to the final destination when that preserves row order. Other
moves in the gesture keep their individual records. Call
`SealGesture()` on release or focus loss. `MarkSaved()` and any attempt to undo or redo an existing step
also end the gesture. Standalone history works without an editor or collision map. Failed undo and redo
attempts keep both stacks.

`TileEditingDocument` derives collision and renderer work from the rects the command reports and the
recorded areas it changed. Object edits use both recorded footprints as applicable, resolved from the current
catalogs. Unknown archetypes and changes to region membership use whole regions.
Replay also rebuilds the areas previously baked for that history entry, including the footprints queued during
a drag. After changing an archetype's size, create a new editing document to rebake its other instances.
Replaying ground heights also rebuilds upper floors that now follow the
ground there. `PendingRebuilds` is a read-only view. Consume it and call
`AcknowledgeRebuilds()` outside a command. The collision map keeps the plane count it had at construction.
Create a fresh editing document after changing the world to a different plane count.

A changed foliage layer is one entry of `PendingRebuilds` with its id in `FoliageLayerId`, or two when it changed its
plane. The rect covers the old and the new raster, and every raster between them when one edit changes the layer more than
once, so a listener can grow only that layer again. Collision does not
depend on foliage and skips these entries. An edit that also changes tiles has its tile areas beside them, with a null
`FoliageLayerId`. The `DirtyRects` of a command do not carry the id.

`MarkSaved()` records the current position and seals the gesture. `IsDirty` also considers authored
content and an uncertain home save. `CommandApplied`, `CommandUndone` and `CommandRedone` run after
the world, history and collision are in step. A listener exception leaves the successful edit in place.

Inside a command, save and publication calls, history mutations, opening a new editing document for the
same world, saving or acknowledging editor state, and public writes to that world's editing collision
map refuse with `StepRunning`. Read queries and work on another world remain available.

## The commands

| Command | Constructor | Declared rebuild area |
|---|---|---|
| `SetTilesCommand` | `(rect, plane, underlay?, overlay?, shape?, rotation?, settings?)` | The tile rect |
| `SetCornerHeightsCommand` | `(cornerRect, plane, newCm[])` | The tiles on both sides of the corners |
| `PlaceObjectCommand` | `(catalogs, archetypeId, x, z, plane, rotation, tags?)` | The rotated footprint |
| `MoveObjectCommand` | `(catalogs, id, x, z, plane)` | Both footprints |
| `RotateObjectCommand` | `(catalogs, id, rotation)` | Both rotated footprints |
| `RemoveObjectCommand` | `(catalogs, id)` | The previous footprint |
| `SetObjectTagsCommand` | `(id, tags?)` | None |
| `SetMarkerCommand` | `(name, x, z, plane, tags?)` | None |
| `RemoveMarkerCommand` | `(name)` | None |
| `SetFoliageLayerCommand` | `(doc, layer)` | The old and new raster extents, for the renderer only |
| `RemoveFoliageLayerCommand` | `(doc, id)` | The removed raster extent, for the renderer only |
| `SetClearanceCommand` | `(doc, settings?)` | None |
| `CreateRegionCommand` | `(coord)` | The region rect on every plane |
| `DeleteRegionCommand` | `(coord)` | The region rect on every plane |
| `CompositeCommand` | `(label, commands)` | The children's declared areas |
| `SnapshotRectCommand` | `(label, rect, planes, mutate)` | The declared rect on each plane, plus its actual changes |

`SetTilesCommand` checks every region in the rect before writing. It writes only layers given a value.
`SetCornerHeightsCommand` skips corners outside loaded regions on apply. `WrittenCount` reports the
corners written by that apply. Undo can return an upper floor to following the ground.

Every fresh execution of `PlaceObjectCommand` takes a new id. `ObjectId` reports the last id it gave.
An object or marker that survives replay keeps its instance, including when it moves. Look up a restored
object by id or a restored marker by name to get its new instance.
`DeleteRegionCommand` requires a loaded region and restores the deleted region's instance on undo.
Its delete removes the region from the authored world rather than unloading its file. A recorded
edit that replaces an unloaded region also requires loading the original before the edit.

Replaying a foliage value edit keeps the layer at its current list position. Replay of an order edit
checks that the relative order of the affected layers still matches the recorded state.

A composite of engine commands records one change for the entire group, including nested engine groups.
Undo and redo act on the group. A child of an engine group has no individual apply to revert. A composite
with a game command records its children separately and undoes them in reverse order. If any child throws,
the world rolls back without calling the other children's `Revert`.

A snapshot records every edit its action made, including outside its declared area. Undo and history redo
replay the record. An engine group nested in a game command also replays its recorded change during redo.
In a merged game command, redo runs the group's parts again using their previous ids.
For many placements, use one engine-only composite or place the objects through the document inside
one snapshot action. Calling individual placement commands in a loop opens a step for each apply.
Measured rotation cost rose at 1,000 objects per region and fell at 4,000. Individual placement and bulk redo
cost more than in the previous editor. Bulk undo of 10,000 placements is faster.
See the [release measurements](../CHANGELOG.md#2500).

## Refusals

Required object, marker and foliage lookups and PGM heightmap reads keep the exact `TileWorldException` type.
Inspect its `Reason` and the identifiers below, rather than parsing the message.

| `TileWorldRefusal` reason | Refuses | Identifiers |
| --- | --- | --- |
| `StepRunning` | Saving, publication, history and editing state changes, or a public collision map write inside an edit step | Reason |
| `EditConflict` | Undo or redo over content that differs from the recorded values | Region, tile and layer, object id, marker name, foliage layer id or field |
| `RegionNotLoaded` | Replay or deletion of a region that the document has not loaded | `Region` |
| `CatalogArchetypeMissing` | Constructing a placement for an archetype absent from the catalogs | `ArchetypeId` |
| `ObjectMissing` | Moving, rotating, removing or setting tags on an absent object id | `ObjectId` |
| `MarkerMissing` | Removing an absent marker name | `MarkerName` |
| `FoliageLayerMissing` | Constructing a foliage removal for an absent layer | `LayerId` |
| `PgmReadFailed` | A PGM file that cannot be read | `SourceName`, original `InnerException` |
| `PgmMagicUnsupported` | An image without the binary PGM P5 signature | `SourceName`, `ExpectedMagic` = `P5`, owned read-only `ActualMagic` snapshot of up to two bytes |
| `PgmDimensionsNonPositive` | A PGM with a non-positive width or height | `SourceName`, `Width`, `Height` |
| `PgmMaxValueOutsideRange` | A maxval outside 1 through 65535 | `SourceName`, `Field` = `maxval`, `MaxValue`, `Minimum` = 1, `Maximum` = 65535 |
| `PgmRasterDelimiterMissing` | A maxval without the required raster whitespace delimiter | `SourceName`, `Field` = `maxval`, `ByteOffset` |
| `PgmRasterTruncated` | A raster shorter than its header requires | `SourceName`, `Width`, `Height`, `BitsPerSample`, `RequiredByteCount`, `AvailableByteCount` |
| `PgmHeaderSeparatorMissing` | A header integer without a preceding separator | `SourceName`, `Field`, `ByteOffset` |
| `PgmHeaderIntegerMalformed` | A missing or non-decimal header integer | `SourceName`, `Field`, `ByteOffset` |
| `PgmHeaderIntegerOverflow` | A header integer above the supported integer range | `SourceName`, `Field`, `ByteOffset`, `ParsedValue` |

Document admission reasons also propagate through commands, including `ObjectIdDuplicate` when a fresh id is
already occupied and `MarkerNameInUnloadedRegion` when a marker name belongs to an unloaded region.
Replay of an occupied id reports `EditConflict` with `ObjectId`.
The [TileWorld refusal table](../KhaozEngine.TileWorld/README.md#refusals) lists their identifiers.

## `TileEditOps`

Static factories that READ the document and return the command expressing the edit. Nothing here mutates: the
returned command goes to `TileEditingDocument.Execute`, which is what keeps every path undoable and the
collision map in step.

- `Raise(doc, cornerRect, plane, deltaCm, falloff = 0)` moves every corner of the rect by the delta (negative
  lowers). Above a falloff of 0 the delta is scaled by `1 - falloff * (distance / halfExtent)` clamped into
  0..1, where distance is the Chebyshev distance from the rect centre in CORNER units and halfExtent is the
  distance out to the rect's outermost ring, half of the larger dimension less one. Falloff 1 therefore fades a
  square brush to exactly nothing on its edge ring, and 0.5 to half there. The centre is measured in local
  corner coordinates. A single corner has no extent to fade across and keeps the full delta.
- `Flatten(doc, cornerRect, plane, toCm?)` levels every corner to the given height, or to the rounded average
  of the corners as they stand when it is null (half a centimetre rounds away from zero).
- `Smooth(doc, cornerRect, plane, iterations)` runs 1 to 64 passes of a 3 by 3 box blur. It reads the surrounding
  heights once using the document's corner rules and keeps them fixed so the patch blends into the terrain.
  Each pass reads the previous pass's whole-centimetre results.
- `SetHeights(doc, cornerRect, plane, cm[])` is the plain write every other height factory ends up building.
- `Line(catalogs, archetypeId, from, to, plane, rotation = 0)` places one object per tile of the integer
  Bresenham line, both ends included, as one `CompositeCommand`. Every object takes the same archetype and
  rotation, which is what a run of fence or wall pieces wants. An inclusive point count beyond
  `Array.MaxLength` throws `ArgumentOutOfRangeException` for `to`.
- `Scatter(editing, archetypeId, rect, plane, spacing, jitter, seed)` is a deterministic scatter: a grid at
  `spacing`, each point pushed by up to `jitter` tiles on each axis from a hash of the grid point and the seed
  rather than a random source, so the same arguments always produce the same world (splitmix64's finaliser,
  written out in the package on purpose, because this IS the world's content). A point is skipped when the
  jitter carries it out of the rect, when its tile reads blocked (which covers a region that does not exist,
  since the collision map answers blocked for one it does not hold), when an object is already anchored there,
  or when an earlier point of the same scatter claimed it. Jitter is tested against the rect before
  coordinates narrow to an int. An empty result is legitimate.
- `PlacePrefab(prefab, x, z, plane, rotation)` stamps a prefab as one undo step, as a `SnapshotRectCommand`
  over the exact rect `TilePrefabs.Place` touches (the tile rect grown one tile west and south and one row and
  column north and east, for the corner writes on its far edges) across the planes the prefab carries. The
  planes are `plane` through `plane + prefab.PlaneCount - 1`. The factory throws
  `ArgumentOutOfRangeException` for `plane` if the last plane does not fit in an int. The editor refuses a
  stamp whose declared area exceeds the collision map's plane count and rolls back the command.
- `ImportHeights(PgmImage, ...)`, `ImportHeights(PngImage, ...)` and the path overload resample a
  greyscale heightmap onto the corner rect. The image is stretched over the rect with bilinear interpolation,
  its first and last columns landing on the west and east corners and its first and last rows on the north and
  south ones, and image row 0 is the NORTH edge, because an image is written top row first while tile z grows
  northward. An image exactly the size of the rect maps one sample to one corner with nothing interpolated.
  Each interpolated sample is then mapped linearly from `0..PgmImage.MaxValue` onto `minCm..maxCm` and rounded
  away from zero, the mapping running AFTER the interpolation so a heightmap rounds once at the end. A sample
  above maxval (which a malformed file can carry) is treated as white rather than allowed to push a corner past
  `maxCm`.

Every height factory returns a `SetCornerHeightsCommand`, so `WrittenCount` against `CornerCount` reports how
much of the edit landed inside the authored world. Height buffers, including Smooth's one-corner halo,
are limited to `Array.MaxLength`. A larger request throws `ArgumentOutOfRangeException` for `cornerRect`.

## `PgmReader` and `PgmImage`

`PgmReader.Read(path)` and `Read(bytes, name?)` decode binary PGM (netpbm P5) greyscale images, 8 or 16 bit,
which remains the smallest heightmap format for generated tooling. `TileEditOps.ImportHeights(string, ...)`
also accepts `.png` through `KhaozEngine.Imaging.PngReader`. Its `PngImage` overload ignores alpha and reads
the first color channel, preserving ordinary greyscale RGB heightmaps and all 16 bits of sample precision.
The PNG path propagates `PngDecodeDataException : MalformedDataException` or
`PngDecodeNotSupportedException : NotSupportedException`, with `PngDecodeRefusal Reason` and the
[Imaging identifiers](../KhaozEngine.Imaging/README.md#refusals). PNG callers catch `MalformedDataException`
in place of the former `InvalidDataException` boundary.

`PgmImage(Width, Height, MaxValue, Samples)` carries the decoded samples row-major with the TOP row first, the
order the file itself is written in, and `Sample(x, y)` reads one with per-axis bounds checks (a raw flat index
would quietly hand back the wrong sample for an out-of-range y on a wide image rather than throwing).

Every PGM refusal carries a `TileWorldRefusal` reason and `SourceName` on `TileWorldException`, as listed in
the [refusal table](#refusals). File reads use the supplied path, or `<empty path>` for an empty path.
In-memory reads use the supplied name, or `<bytes>` when it is null or empty. `PgmReadFailed` keeps the
original file-read cause as `InnerException`. `ActualMagic` is a copied read-only snapshot, so changing the
input bytes or casting the exposed collection cannot change the recorded signature. `ByteOffset` is zero-based,
naming the byte where the guard refused, or the input length at end of input. An overflow names the digit
that first exceeded the integer range, and `ParsedValue` is the value accumulated through that digit.
`RequiredByteCount` and `AvailableByteCount` are `long` values, retaining even a 100000 by 100000 eight-bit
raster's 10000000000-byte requirement before allocation. The existing `Minimum` and `Maximum` members are
`float?` values and represent the integer maxval bounds exactly.

The reader enforces these rules before decoding, because a heightmap that reads a byte out of step is a
terrain nobody can tell is wrong until it has been authored on top of:

- The first two bytes must be the magic `P5`, so a P2 ascii greymap or a P6 colour pixmap is refused rather
  than read as one.
- Width, height and maxval follow as ASCII decimals, with whitespace or a `#` comment (to the end of its line)
  allowed between any two of them. Both dimensions must be positive and maxval must be 1 to 65535.
- **Maxval is closed by EXACTLY ONE whitespace byte, and no comment may follow it**, because the byte after
  that one is already the first sample of the raster. Skipping every whitespace byte there would eat the first
  sample of any raster beginning with a byte worth 9 to 13 or 32.
- **That rule makes line endings matter: write PGMs with LF.** A header terminated with CRLF spends its CR as
  the delimiter and leaves the LF as sample 0, shifting the whole raster by a byte. The reader cannot paper
  over it, because a raster whose first sample is genuinely 10 looks identical to a stray LF, and guessing
  between them would corrupt one of the two files silently.
- The byte count is checked against the header BEFORE anything is allocated, so a header claiming a 100000 by
  100000 image is refused on the bytes it does not have rather than after asking for 20 GB of samples.

Trailing bytes after the raster are the one thing tolerated, because a file with a stray newline at the end is
still a whole image.

Part of [KhaozEngine](https://github.com/APKiwiOrg/KhaozEngine).
