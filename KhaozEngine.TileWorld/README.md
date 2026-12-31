# KhaozEngine.TileWorld

Region coordinates and object IDs use process-local hashes in runtime lookups. Persisted region
digests and authoring order use the file format.

The OSRS-style tile world: a discrete grid of 64x64 tile regions with stacked planes, a global tile-corner
height lattice, ground and overlay materials, tile-anchored objects and named markers, saved as a hash-checked
directory. GPU-free and render-free, so client, server, editor and authoring tool read one document through one
path. In the `Foundation` umbrella, also carried by `Game2D`, `Game3D` and `Server`.
Tile placement, collider orientations and steep material validation use correctly rounded trigonometry.
You can create a layer-free world in memory without the library. Opening a world file or creating the first tile
layer requires the [native library with the worlddata domain](../native/README.md#world-data-domain).
Creating a collision region, baking collision for loaded regions and opening those worlds in the editor require the native worlddata library.
A NuGet publish for a supported RID picks it up from `KhaozEngine.Native`.
TileWorld is a sibling of `KhaozEngine.MapDoc`. See the
[tile-world design](../docs/design/TILE-WORLD-DESIGN-2026-08-15.md).

Comparison tests also read published worlds and catalogs back through the native tiles ABI. The comparison
reader adopts each region or catalog request after the full readback succeeds, and a failure keeps the previously
loaded objects and catalog selection. Catalogs load one at a time in caller order. A failed native append needs a
fresh catalog request, even when an allocation failed. The reader can rebuild a streaming source and its catalog from
a retained lease after the files are gone, and compares the world, catalog and combined identities of scheme 2 on that
lease. The native calls reject output storage that overlaps their input. The engine decodes refusal details for
these reads, including their structured identifiers and underlying causes, and releases the detail after projection.

The region materializer can take ownership of native layer and row shares while it builds a detached region.
Layers keep their original storage until the first write. The materializer decodes objects and markers once and
reuses equal text, including tags. The next hand-over uses the original row shares until a list or its entries
change. A failed materialization releases all its shares before the caller can attach the region.

## Native versions

A document can have a native counterpart, a native document of its own that is made at the first use. A
[height, ray or box](#heights-rays-and-boxes), a collision bake or rebake, the editor, a save and the picks and builds of
`KhaozEngine.TileWorld.Render3D` make one. The other public methods read the managed document and hand nothing over. The
counterpart needs no owner, its handles are freed with the document.

The counterpart holds versions. A version is the whole world, with what its source knows of the regions that are not
loaded, at one time of the document. Nothing changes it afterwards.

- A question on the writing thread gets the newest version. It stays the same while the document is unchanged and the
  catalog selection has the same values. Otherwise the world is handed over as a new version that readers do not see.
- Publishing shows a version. The shown version is one reference, so a reader gets one whole world or the next one. Take
  the hold on the document's thread, because a later publication may end a version that nobody holds.
- Versions that were never shown are dropped when native code refuses a publication as stale, when the outcome of a
  hand-over or a publication is unknown and when a catalog selection goes back to the shown one. The counterpart goes
  on from the shown version. If the native side then reports a version that the engine does not know, the counterpart
  closes, and the next use starts a new one with a new lineage.
- A refusal changes nothing that readers see. The next question hands the same edits over again.

Edits, hand-overs and publications happen on the document's thread. A hold keeps its version readable after the
counterpart has moved on, and it can be read from any thread. Heights, rays, boxes, bakes, rebakes and the renderer's
take are the exception: several threads may run them on one document while nobody writes or saves it, because they take
their version under a lock. A save takes its version under the same lock, but it also writes, so do not run one beside a bake.

### Bakes, steps and the shown version

Outside of a step a bake shows the version it reads. Inside of a step it asks for a hidden one, so it sees the edits
made so far. When an editor step that changed collision completes, its version is shown. When a step fails, every
version since the shown one is dropped, and the next question hands over the regions written since then. Without a shown
version it would have to hand over the whole world.

- A step that touches no tile and no object asks for nothing and shows nothing. What it wrote goes over with the next
  question.
- If showing fails after a step completed, the step stands. The counterpart goes back to the version that native code
  confirms, or closes and starts again with the next question.
- A document that was baked keeps its last version. A version shares the layers of the document, so an unchanged layer
  exists once, but a region that is unloaded later stays in memory until the next version is shown.

### What a hand-over sends

The document counts the time of each change, on the region that changed or on one of its other parts: the header, the
foliage layers, the clearance settings and the marker index of the source. Layer writes, list edits and edits of an
object or a marker count whether or not anything is marked dirty. The writer tests changes against the last committed revision.

A hand-over sends the changed parts, each loaded region that changed since the newest version, each region that left
the document since then and the catalog when the selection has other values. It uses change clocks to select the
affected regions and sends loaded regions in arrival order. The first hand-over sends everything. A region goes with
its objects, its markers and the tokens of its layers. The native side shares the [layers](#layers) of the document
and the packed rows of objects and markers, so no value of an unchanged layer is copied. The next write to a shared
layer goes into new memory, so a version keeps what it was handed.

### Renderer lease

A native renderer needs a complete world that stays valid while its workers read it.
`TileNativeWorld.TryPublishForRenderer` shows the current version and gives the renderer a `TileRendererLease`.
Both types are internal to the engine. The ground builds of `KhaozEngine.TileWorld.Render3D` take one per request
through `TryPublishForRenderer`, and release it when the build has run or can no longer run. Publishing there matters:
without a shown version a failed edit step hands the whole world over again, and the document keeps every region that
was ever unloaded on record. Inside a running edit step, which publishes nothing, they take the lease of the version
that `Ask(catalogs)` gives, in the same expression, because the next `Ask` retires it.

A lease covers the whole world with the catalog selection the caller names. It holds its own share of the shown version.
Its token, lineage, generation and catalog binding belong to that version. A changed catalog gets a new binding, and the
version that holds it refuses the old one.

- Bakes may run beside the call that takes a lease, no write and no save. The lease itself may go to any thread.
- A lease stays valid through edits, later publications and the end of the native document. Only its `Dispose` ends it, on any
  thread, and a second one does nothing. After that `Token` throws `ObjectDisposedException`.
- `Token` is a plain number and holds nothing. Keep the lease until the native call that takes the version has returned,
  and end it on no other thread before that. All managed leases and reads of a version share one native lease. The world
  holds a lease on the shown and newest versions. The token stops working when its last managed holder ends.
- A null catalog entry returns false. A world refusal throws as it does through `Publish`. An earlier lease stays valid.

An unchanged world and equal catalog selection reuse the same version. Two versions share every unchanged block.
An older lease retains the layers and row blocks that changed, the bodies of regions that were unloaded or removed,
the earlier catalog and world settings if they changed, and its own list of blocks.

Acquire once for each batch of dirty regions and hold the lease until the next region is marked dirty, never once per
frame. Acquisition checks the document and catalog clocks and hands over only changed data. The native side takes
a share of its own before the lease ends, as
[its rule for leases](../native/README.md#taking-a-lease-into-native-code) says.

### Compared products

The [tiles ABI](../native/README.md#world-data-domain) also computes what this package derives from a document or a collision
map. Comparison tests ask a hold of a version, or a borrow of a map, for each answer and compare it with the managed one:

| Native answer | Managed counterpart |
| --- | --- |
| Ground cells, lattice positions and region meshes | `TileGroundTriangles` |
| Drawn ground heights | `TileGroundHeight` |
| Object placements and walk surface rows | `TileObjectPlacement` |
| Box and deck rows | The colliders of `KhaozEngine.TileWorld.Physics` |
| Water bodies and mask cuts | `TileWaterBodies` |
| The clearance check | `TileWorldClearance` |

The public methods in the table read the managed document. The rules of [collision](#collision-bakes) and of
[heights, rays and boxes](#heights-rays-and-boxes) exist in C++ only.

All answers of one hold or borrow are for the same version of its world or map. An edit, a new publication or a save
changes none of them, even between the call that counts a result and the call that fills it. The next one answers for
the edit.
A comparison leaves the dirty flags, the layers and the order of objects and tags as they were.

The answers differ in these cases, which that later change has to settle:

| Case | Native answer | Managed answer |
| --- | --- | --- |
| A clearance mesh so tall that it needs more samples than an array holds | `TileClearanceUnsupportedException` | Checks the world |
| A clearance check with at least one rule, in a world with an object without the waiver tag whose archetype has a null `Id` | `TileClearanceUnsupportedException` | `ArgumentNullException` for `key` |
| A clearance check whose findings need more than 2^32 - 1 rows, tags or bytes of text | `InvalidOperationException` | Checks the world |
| A mesh source that edits the document during a clearance check | The world of its version | Can place an object where the edit moved it |
| A path search that is refused for its agent size | Leaves the `Capacity` of the scratch alone | Can raise it first |

A catalog that only holds an archetype with a null `Id` fails neither check. The sections below give the details, and
what a source that writes into its own mesh does.

### Heights, rays and boxes

`CornerHeightCm`, `CornerHeight`, `HeightAt`, `TileRaycast.Pick`, `TileWalkSurfaces` and the placed collision boxes ask
the native world data library, so they need its worlddata domain. Every call answers for the document and the catalogs
as they are when it begins.

- The first question after an edit hands over what changed and pays for it. The next ones cost no hand-over and allocate
  nothing. Many heights over an unchanged world are therefore cheap, and a write before each read is not.
- A loaded region with another plane count than the document makes them throw `TileWorldException` with
  `RegionPlaneCountMismatch`, also when that region is far from the question. Set the plane count before you add regions.
- Several threads may ask one document while nobody writes or saves it.
- Whole rectangles of corners are read in one question. Tools that smooth or stamp heights do that.

### Collision map storage

A `TileCollisionMap` holds each region in one native block, with its planes laid out consecutively. Managed reads
and writes use the same flags as the live native queries. `TileCollision.CanStand` and `CanStep`, `TilePathfinder` and
the reach classes of [TileWorld.Netcode](../KhaozEngine.TileWorld.Netcode/README.md) are calls into C++ on those flags,
so each of their rules exists once. Native queries hold the region table for one call.
One writer can update the flags while a query reads them, so a query may observe several edits. A region block
stays alive for as long as its managed holder or native map retains it.

Several threads may read a map while one writes it. `Get` and `HasRegion` take no lock. A region that comes or goes changes
one short chain of the table, so it costs the same however many regions are loaded. A walk of `Regions` copies the keys
first and keeps those. Ask `HasRegion` for one region, because `Regions.Contains` walks all of them.

### Collision bakes

`TileCollisionBaker` and the editor run the native [bake and rebake](../native/README.md#world-data-domain) through
`TileBakeAdapter`, on [the version of the document as it stands](#bakes-steps-and-the-shown-version). The bake rule
exists in C++ only.
`Bake` derives flags directly into native region blocks and adopts them in the managed map in world order.
The managed region and live native table each keep the same block alive. A game's custom ground rule is sampled in C#
and sent as one bit per tile. Objects are applied after ground in both cases.
`Rebake` stages a delta for a live map. The adapter adopts the new blocks and reserves room in the dictionary
before exchanging the delta. Existing regions keep their blocks and receive only the changed flags. The managed
dictionary applies the region changes in their original order.

The edit can exchange again to restore the old flags and region order. Restore runs in reverse publication order.
Releasing the edit keeps the map at its current state. An edit cannot exchange while a later one is published. Once
`Or`, `Clear`, `EnsureRegion` or `RemoveRegion` changed the map, earlier edits can never exchange again. A call that
changes no flag and no region does not count. A refused stage, including a failed block adoption, leaves the live map
alone. A `Regions` view taken before a rebake stays valid.

- An empty rectangle changes nothing on any plane and asks the native side nothing.
- A bake or rebake of a world with a region of another plane count throws `TileWorldException` with
  `RegionPlaneCountMismatch`, also when that region is far from the rectangle. A rebake of a map with another plane count
  than the document throws it with `CollisionPlaneCountMismatch`. Set the plane count before you add regions.
- A bake of a document with a plane count of zero or less throws `ArgumentOutOfRangeException` for `planeCount`.
- A result past the 32-bit counts throws `NotSupportedException`.
- A refused read throws `TileAdmissionException`. A stale edit throws the same exception with `KHAOZ_TILES_STALE_BASE`.
- A rebake that fails changes nothing. Coordinates that do not fit and a plane that the map does not have throw
  `ArgumentOutOfRangeException`.
- A rebake of several areas gives what one rebake after the other gives. If one area is refused, none is applied.

### Path search comparison

`TilePathAdapter.Search` runs one native [path search](../native/README.md#world-data-domain) on a borrowed copy of a
collision map, in the arrays of a `TilePathfinderScratch`. Only comparison tests call it. The public `TilePathfinder`
searches the live map in the same scratch, and the two can take turns. One goal gets the answer of `FindPath`, and its index is 0
when it was reached. A list gets the answer of `FindPathToAny`. Without a scratch the search gets new arrays.

Both searches use the distances and parents of the scratch. Each also needs a queue with one `int` for each window cell
and one `int` for each goal of a list. The adapter adds its own two arrays to the scratch, so a caller that never uses it
does not pay for them.

The arrays and the goal list stay pinned from the search until its walk is read. When the native side reports short
scratch, the adapter ends the pins, grows the arrays to the reported counts and searches again. Only a search that has
passed its checks and opens a window reports that. So a refused search, a start on its goal and an empty list leave
`Capacity` as it was.

- Each path owns its steps, so later searches do not change it.
- `CellsExpanded` and `SearchesRun` grow by what a search reports, once and before its walk is read. A refused search
  adds nothing.
- The scratch keeps the record of its last completed native search. Each one gets a new id, also one without a window.
  The walk that the record names ends with the next completed adapter search, or with the next search of either kind that
  opens a window.
- The adapter checks the radius and the window with the two checks of `TilePathfinder`, after the borrow and before it
  allocates or pins anything, so both searches throw the same exception. A bad size comes back from the native search and
  throws the exception with the same parameter name. The map has to be borrowed for every search, also for one that opens
  no window.

### Clearance check comparison

`TileClearanceAdapter.Check` runs the native [clearance check](../native/README.md#world-data-domain) on the version held by
the caller, with meshes from an `ITileMeshGeometry`. Only comparison tests call it. The public `TileWorldClearance.Check`
stays managed. As long as the source leaves the world and the meshes it has built alone, both give the same findings in the
same order, with the same code, region, tile and overlap.

The adapter first takes a native plan of the world and copies the list of its meshes. Then it calls `TryLoad` once for
each of them, on the calling thread and in the order of the managed check. It holds no lock and runs no native code during
a call. It copies the positions and indices of a mesh before it asks for the next one, so a source that writes into an
earlier mesh changes nothing. The native check gets all copies at once. The returned list owns its texts. The plan and the
result are released on every path, before the call returns or throws.

The whole check answers for the version it was given. A source can edit the document in `TryLoad`, read it again or
start another check, and only a later version has the edit. This is a planned change from the managed check, which fixes its
rules and its list of objects before the first mesh but places the objects after the last one. There an edit in a call can
move an object in the same check. The other planned change concerns a source that casts the lists of a `ClearanceMesh` and
writes an index past its positions into them before it returns. That is a `clearance.mesh` finding here, and the managed
check throws an `IndexOutOfRangeException`. The public check is not routed, so only the comparison shows the differences.

| `TryLoad` | Outcome |
| --- | --- |
| Returns false | A `clearance.mesh` finding with the reason of the source |
| Returns true without a mesh | A `clearance.mesh` finding |
| Throws an `ArgumentException`, as `ClearanceMesh` does for bad geometry | A `clearance.mesh` finding with the message of the exception |
| Throws anything else | The same exception object leaves the check, and no later mesh is asked for |

- An object that cannot be placed throws the exception of the managed check, with the same parameter name. An obstacle
  without an inverse throws its `ArgumentException` for `obstacleToWorld`.
- `TileClearanceUnsupportedException` leaves the world to the managed check. `MeshRef` names a mesh with too many samples,
  which that check takes. It is null when the native plan refused the world because an object without the waiver tag has an
  archetype with a null `Id`. The managed check throws an `ArgumentNullException` for `key` there, also before the first
  mesh. The type is its own, so a `NotSupportedException` of the source never looks like it.
- The check needs a version with catalogs. One without throws `TileAdmissionException` before the first mesh.

## Coordinates and rotation

**World tile coordinates everywhere.** `TileCoord(X, Z, Plane)` is a world address, x east and z north, and so
are `TileObject.X/Z` and `TileMarker.X/Z`. The owning region is always `RegionCoord.Of(X, Z)`, which floors, so
a negative coordinate lands in a negative region with a local coordinate in 0..63. **Rotation is quarter turns
clockwise from above**, 0 west, 1 north, 2 east, 3 south, on objects, overlay shapes and prefab stamps.

**World z is MINUS tile z, and `TileWorldSpace` is the only place that knows it.** The engine renders in a
right-handed space with y up, where a camera facing +z has +x on its left, so mapping the document's north
(+tile z) onto +world z renders the world mirrored against a compass and makes a north-up minimap contradict
what the player sees. Negating z instead puts north on -z, which is also a right-handed camera's default
forward, and keeps (east, north, up) = (+x, -z, +y) a right-handed triple, so one top-down view has north up
AND east right. `TileWorldSpace.WorldX/WorldZ/TileX/TileZ/ToWorld` are the whole seam: every conversion between
the two spaces goes through them, including `HeightAt`, the raycast, the ground mesher's vertices and region
transform, and the prop anchors. Two consequences worth stating outright: a region-local ground mesh runs from
0 to MINUS 64 tiles on z, and an object's yaw is NEGATIVE per quarter turn, which is what makes a rotation turn
clockwise viewed from above with north up.

`TileRect` is a rect of world tiles with EXCLUSIVE far edges (`X1`, `Z1`, plus `FromCorners`, `Expand`,
`Intersect`, `Union`, `Intersects`, `Contains`), and `TileDirection` with `TileDirections.All/Delta/IsDiagonal`
gives the eight step directions in the fixed W, E, S, N, SW, SE, NW, NE order the pathfinder needs.
Tile addresses use signed 32-bit coordinates. Rect operations that read or produce an exclusive far edge reject
geometry whose edge falls outside that same domain, so a rect cannot include `int.MaxValue` on either axis.

## The document

`TileWorldDocument` holds the header (`Id`, `DisplayName`, `TileSize` metres per tile, `PlaneCount`,
`PlaneHeight`, `CatalogPaths`, `NextObjectId`) plus a sparse map of `TileRegion`s. It is mutable, has no undo
of its own and raises no events. Document editing methods track `Dirty` and callers track the touched rectangle.
The header, foliage, clearance, and source marker index each record their own change time. `CatalogPaths`
is an ordered `TileList<string>`. Use its list methods, or materialise a separate `List<string>` with `ToList()`.

The [editing package](../KhaozEngine.TileWorld.Editing/README.md) adds atomic steps and recorded undo and redo.
Read queries inside a step see the edits made so far. After a failed step the next query sees the restored world,
and the object id allocator keeps advancing. Save and publication entry points refuse an active step with
`StepRunning`. Call them after the command completes.

A step, a hand-over, a dirty check and a marker lookup cost what was written, not what is loaded. A step notes each
region at its first write and journals what it has to take back. The write itself notes its region for the dirty
check, since a layer counts a new time only on the first write after it was lent. Saving, loading, a change of the
plane count, tile size or plane height, and the first step of a document still walk every region. So does a
replay of object ids after object lists were written directly. A dirty check and a marker lookup bring what they keep up
to date, so several threads may ask while nobody writes, and none may ask during a write.

A step that changes the plane count, the tile size or the plane height records one changed area for each loaded region.
A changed foliage layer is recorded once, by its id, and adds no area for a region.

Editing undo and redo compare values as the file writes them, including U+FFFD in place of a lone
UTF-16 surrogate. Replay restores the original authored text. If either side has multiple rows with the
same writer key, the sequence of values for that key is one group. Replay checks and restores the
whole group when the sequence changed. A direct edit to any member of a recorded group can refuse
replay of that group with `EditConflict`. Replay checks incoming ids and names against
loaded regions and regions the editor saw before they were unloaded. It can restore duplicates
already present in loaded files up to the count those files supplied.

The native row writer packs objects and markers into one block per list. Text follows the rows as UTF-16.
Equal text and tag runs share storage. Absent and empty text or tag lists keep distinct encodings.
Each region keeps packed rows after lending its list. The first list edit clears the mark and the cached
rows, including while the region is detached. Loading marks both lists without allocating row blocks.

A handover captures the document time before it gathers changed parts, known hashes, departures and
loaded regions. Loaded regions follow arrival order. The handover holds each captured native block
until its caller returns from native code. If row allocation fails, earlier regions keep their marks.
In the affected region, completed lists keep their marks and its layers acquire no new marks.

An internal native question opens the native document before capturing the world. A question reuses
the newest version when its world time and catalog selection agree. It checks the catalog object and
process-wide write count first, then compares catalog values if needed. The unchanged path calls no
native code and allocates nothing. A changed question hands over whole changed regions and parts to
prepare a hidden version. Versions keep the captured document time, native lineage and catalog binding.
An explicit hold keeps a version readable after another question or after the document owner ends.
Ending the owner releases its current version and makes the next question start from the whole document.
`Publish` makes the current version visible to readers through `Shown`. Without an explicit catalog,
it keeps the shown catalog selection and abandons any hidden version with a different binding. Departure
history is forgotten through the time of the confirmed shown version. An uncertain call reconciles with
the native shown version and closes the native owner if the returned version is unfamiliar. Holds keep
their versions readable through an abandon, a later publication or an owner close.

- Regions: `GetRegion`, `GetOrCreateRegion`, `RegionAt`, `RequireRegion`, `RemoveRegion`, `DeleteRegion`,
  `RegionsTouching`.
  `RequireRegion` refuses a region that does not exist with `TileWorldRefusal.RegionMissing`. Both it and
  `GetOrCreateRegion` refuse one the manifest knows about but that is not in memory with `RegionNotLoaded`
  (creating it blind would let the next save overwrite authored terrain), so load that one through
  `TileWorldSource` first. Both carry `TileWorldException.Region`, and `RequireRegion` also carries the
  requested planar `TileX` and `TileZ`.
  `Regions` is a read-only view in arrival order. Use the document's methods to change membership.
  A restored or reloaded region arrives last. Removing a region during a walk preserves the relative order
  of the remaining regions and skips none. Adding one ends that walk with `InvalidOperationException`.
- Tiles: `Get`/`Set` pairs for `Underlay`, `Overlay`, `OverlayShape`, `OverlayRotation` and `Settings`, where
  `TileSettings` is `Blocked`, `Indoors`, `Bridge`, `NoDraw`, `FeatherOverlay` and `TileOverlayShape` is `Full`, `DiagonalHalf`,
  `CornerQuarter`, `CornerThreeQuarter`. Reads outside a loaded region answer the default, writes require it.
- Heights: `CornerHeightCm`/`CornerHeight` read the ONE GLOBAL LATTICE (the owning region, else edge-extended
  from the region west, south or south-west), `SetCornerHeightCm`/`TrySetCornerHeightCm` write it,
  `FillDerivedHeights` materialises a higher plane from plane 0 plus the plane lift, and `HeightAt` is the
  bilinear height in metres at a world position.
- Objects and markers: `AddObject`, `FindObject`, `MoveObject`, `RemoveObject`, `ObjectsIn`, `AllObjects`,
  `SetMarker`, `FindMarker`, `RemoveMarker`, `AllMarkers`, `AllocateObjectId`, `RebuildObjectIndex`.
  A marker name with a lone UTF-16 surrogate is written with U+FFFD in its place, so saving that region again
  after a reload can change its marker order.
- Cosmetic foliage: immutable `TileFoliageLayer` values through `FoliageLayers`, `GetFoliageLayer`,
  `SetFoliageLayer` and `RemoveFoliageLayer`. A layer carries a world-metre density raster, weighted archetypes,
  deterministic placement settings and material, indoor, solid, door and edge rules. Density is row major.
  X advances within a row and row index advances along positive world Z from `OriginZ`. `CopyDensity` returns a
  detached copy and `WithDensity` builds a replacement layer.
- `Source` is the `TileWorldSource` this document was opened through, or null for one built in memory. It is the
  document's only view of the regions it does not hold, and `SetMarker` uses it: a marker name is unique across
  the WHOLE world, so a name an unloaded region already carries is refused rather than authored into a second
  region that collides once both are loaded. A document with no source checks the loaded regions alone.

`TileRegion` is 64x64 (`Size`, `TileCount`) with one `TilePlaneData` per plane, its own object and marker lists
and a `Dirty` flag. `TilePlanes` holds a fixed number of non-null planes in lowest-first order. It supports indexed
reads and replacement, `Length`, `FindIndex` and allocation-free `foreach`. A plane belongs to one slot at a time.
Replace it to free it for another slot, or use `Copy()` to place an independent plane over the same layer memory.

`TilePlaneData` carries six dense layers (`Heights` in centimetre shorts, `Underlay`, `Overlay`, `OverlayShape`,
`OverlayRotation`, `Settings`), each null until first written. `TileRegion.Trim()` drops all-default layers and
reports the change without advancing the region's file edit time. A placed plane goes by its own place, whatever index
`TilePlaneData.Trim(planeIndex)` gets, so a plane that moved up does not lose heights that its file has. Above plane 0
a null height layer derives heights from plane 0, so a trim keeps authored all-zero heights there.

### Objects, markers and tags

`TileRegion.Objects` and `TileRegion.Markers` are ordered `TileList<T>` collections. Each object or marker occupies
one slot at a time. Remove it before moving it to a different list, or use `Copy()` for a free instance with the
same values and independent tags. Copies keep the object id or marker name. Give them distinct identifiers
when using document APIs that require uniqueness. The region's object and marker lists reject null entries.
Editing a `TileList<T>` from its own `RemoveAll` predicate, `Sort` comparer or `AddRange` source throws
`InvalidOperationException`. Make those edits outside the callback. `AddRange` reads all items before inserting
any, so a range source that throws adds nothing. Replace `RemoveRange` with indexed removals and `ForEach`
with `foreach`. LINQ's `ToList()` copies the container and retains the same items. Updating an item's fields
during a walk leaves that walk open. `Find`, `FindIndex` and `Exists` allow callback mutations.

The `Tags` property takes a free `TileList<string>` as its own. Assigning an already placed list, a `List<string>`
or an array copies its items. Mutate the property to edit the placed tags. A replaced tag list stays readable and
can be assigned elsewhere. Null tag entries stay valid. The prefab types keep their file-oriented tag lists.

The first edit to an object or marker list after it is marked advances its region's change time. Field writes and
tag edits count, including assigning a field its current value. Assigning the same tag list back or making a
list operation with no item or order change leaves the clock alone. A load marks both lists. Direct writes leave
`Dirty` alone. A save tracks authored changes independently of the dirty flag.

### Layers

Each layer is a `TileLayer<T>`, whose elements are `short`, `ushort` or `byte`. Any other type throws
`NotSupportedException` when the layer is made. It has a fixed `Length`, zero included, and the values live in
native memory.

```csharp
TilePlaneData ground = doc.GetOrCreateRegion(new RegionCoord(0, 0)).Plane(0);
ground.Heights = new TileLayer<short>(TileRegion.TileCount);  // zeros
ground.Heights[TilePlaneData.Index(3, 4)] = 150;              // read and written by index
ground.Underlay = new TileLayer<ushort>(painted);             // a copy of an array or a span
ushort[] copy = ground.Underlay.ToArray();                    // or CopyTo, foreach and LINQ
doc.GetOrCreateRegion(new RegionCoord(0, 0)).Dirty = true;    // see below
```

- `null` means "not authored". A free layer can have any length, including zero. A plane requires
  `TileRegion.TileCount` values on assignment and throws `ArgumentException` for any other length.
- An index outside the layer throws `IndexOutOfRangeException`, as an array does.
- A layer copies what it is made from. Writing to that array afterwards does not change the world.
- A layer belongs to one slot at a time. Replacing or clearing the slot frees its previous layer. Use `Copy()`
  to place the same values in another slot. Assigning the same layer or plane to its own slot changes nothing.
  Layer equality is by reference. Compare values with `SequenceEqual`.
- Direct writes leave `Dirty` alone. A save tracks authored changes independently of the dirty flag.
- One thread writes a layer. A reader on another thread may read one value during a write and sees the old or the
  new value. Use `Copy()` on the writing thread for a stable view of the whole layer, or `ToArray()` for a managed copy.
  Live document queries still require the document to stay unchanged while they run.
- `foreach` over a layer reads each value as its turn comes and allocates nothing. LINQ, and a walk through `IEnumerable<T>`
  or another interface, allocates a small enumerator.
- **The first layer requires the native worlddata library.** You can construct a layer-free document in memory.
- **A write that fails changes nothing.** Making a layer, or moving one that something else shares, takes native memory
  and throws `OutOfMemoryException` when there is none. The layer then has its old values, the region has no new mark, and
  the same call can be tried again.

The movement snapshot of `KhaozEngine.TileWorld.Physics` and the build snapshots of `KhaozEngine.TileWorld.Render3D`
share the memory of a layer instead of copying it, and so does the [native version](#what-a-hand-over-sends) of a document.
Three objects keep that safe:

| Object | Rule |
| --- | --- |
| The native buffer | Holds the values, counted in native code. It goes with its last holder, on any thread |
| `TileNativeBlock`, internal | One native share. It never points to other memory. Packed rows count their holders, and the last `Return` ends the share at once, so a door that turns leaves nothing behind. A holder that never returns them, and every layer, leaves the end to the garbage collector. The share then ends when no code can reach the block any more, also after the finalizer of another object handed its layer back |
| `TileNativePressure`, internal | Tells the garbage collector how much native memory is held. The runtime adds up every report since its last full collection and never subtracts, so only growth is reported |
| `TileLayer<T>` | The only object that can move to another buffer, and only on the thread that writes the document |

- `Lend` and `Copy()` mark the block on the writing thread. The first write to a marked block takes a new block and
  records the change on the layer's region. An unmarked block has already been accounted for by placement or an earlier write.
- A region loaded from a file starts with marked layers so the first edit counts even before a native capture.
- A snapshot gets layers of its own over the same buffers. So no thread reads a layer that another one can move.
- A bulk read holds the buffer and not the layer, so it goes on over the old values when the layer moves. It lasts for no
  call into a game, because the next read after such a call has to see what the game wrote.

## File form

One on-disk form, a directory with `world.json` and `regions/r_<rx>_<rz>.json`. Dense layers use base64
little-endian arrays. `TileWorldFile.Save(doc, directory, force: false)` prepares a complete revision under
the nonwaiting native lock in `.tileworld-save.lock`. It checks the destination and the new file contents
before staging changes. The writer publishes the manifest after the changed regions are durable under
hash-qualified `.new` names. It then promotes those files and removes regions the previous manifest named
and the new revision omits. A load reads the payload selected by each manifest hash, including staged
payloads after an interrupted save. Leave the empty lock file in place and out of version control. Close older
writers before saving because they do not take this lock.

The first committed save establishes home. Later copies maintain their own destination baselines. A save
that encounters a changed tracked destination reports `WorldChangedOnDisk` with the manifest hashes and
the region differences when available. Reopen the world, save to another directory, or explicitly replace
the destination with `Save(doc, directory, force: false, replace: true)`. Replacement overwrites that
destination with the fully loaded document. Load every region before saving to an empty copy destination.
A partly loaded copy can carry an unloaded region only when the target already has its matching payload.

The writer finds authored changes even when `Dirty` is clear. `force: true` rewrites all loaded regions and
still checks the destination revision. Saving and unloading preserve layer instances and values on a held
region. The files omit all-default layers. Call `TileRegion.Trim()` to drop those layers in memory.
`TileWorldHash.OfRegion` and `OfWorld` also trim their input regions.

A failed save reports `TileWorldException.SaveOutcome`. `Refused` leaves the previous revision selected.
`Uncertain` leaves the document dirty and keeps both candidate revisions. Retry the same save to settle
the destination. `SavedWithLeftovers` means the revision committed and promotion or cleanup could not
finish. A committed home save clears the dirty marks covered by that revision, including on
`SavedWithLeftovers`. Run `TileWorldFiles.FinishSave(directory)` to move staged region files into place
before copying the folder. It counts scratch files and does not remove them.

A blocked deletion reports `WorldSaveIoFailed` and `SavedWithLeftovers` with the obsolete file in `SourceName`
and its coordinate in `Region`. The world loads without that region, and the unlisted normal file stays until
the region is added again or somebody deletes it. The error names only the first file that failed, which can be
a staged `.new` file. Never delete a `.new` file, because it can be the only copy of a saved region. After
`SavedWithLeftovers`, delete a normal region file by hand only when `world.json` no longer lists its region.
After an uncertain save, retry instead.

Opening a world requires the matching `khaoz_native` library with the worlddata domain. The native loader
captures and admits the manifest once. Registered migrations run on that capture in version order, and an
exception thrown by a callback reaches the caller. A full load retries once after a region read or hash refusal
when a new capture proves the manifest changed. The retry can run migration callbacks again. Streaming keeps
the original manifest and resolves its directory at open, so a later change to the working directory has no effect.
When opening a world from someone else, use a copy with no concurrent writers. The engine confines reads to
the world directory and the content root you name. A hostile world can still consume substantial memory and
time, so open it in a process that can fail and handle any exception at that boundary.
`TileWorldFiles.Open` exposes the original decoded `ManifestText` and an immutable snapshot of its ordered
`Regions` after admission. `ReadRegionFile` returns owned bytes matching the captured hash, or null for an
unlisted coordinate. The bytes are not decoded. A hash written as null in the manifest stays null in
`Regions`, and reading a file with that hash refuses with `RegionHashMismatch`. Full loads and streams attach native layer and row blocks to the
document for its next handover.

The native reader tries the region's normal name, its hash-qualified staging name and the normal name again.
It only returns bytes matching the requested hash. Reads leave staging files and the world directory untouched.
`UsedStagedRegion` becomes true once the source attaches a region from staging or the raw view returns staged
bytes. It stays true for that instance, and a server can log the signal.

`TileWorldFiles.FinishSave(directory)` takes the writer lock, promotes recoverable staged files with exact names and verifies every
region against the manifest under its normal file name. Its result reports the promotion and removal counts.
It also reports writer scratch files that remain. FinishSave leaves unlisted normal region files in place.
Finish a staged save before copying or committing the world.

Manifest loading distinguishes read, JSON, format-version, migration and field admission failures through
`TileWorldRefusal`. Each carries the caller's manifest path in `SourceName`. Malformed JSON projects a
`JsonException` into `InnerException` and carries the nullable JSON path in `Field`. Duplicate root keys,
invalid root encoding, null rows and null marker names use the same malformed-file reason with a cause of
type `ArgumentException`, `InvalidOperationException`, `NullReferenceException` or `ArgumentNullException`,
respectively. Region wrappers for null rows or names also carry the coordinate in `Region`.
Required or invalid manifest fields use their property name in `Field`, with the refused `PlaneCount` or
`TileSize` where applicable.
`ManifestFormatVersionUnsupported` carries the requested `FormatVersion` and `SupportedFormatVersion`.
`ManifestMigrationMissing` carries the original `FormatVersion` and the missing step's `MigrationFrom`
and `MigrationTo`. `ManifestMigrationReturnedNull` carries the step's `MigrationFrom` and `MigrationTo`.
`ManifestNotObject` distinguishes a non-object JSON root from `ManifestEmpty`, a null deserialization result.
`ManifestReadFailed` and `RegionReadFailed` carry a projected file-read cause in `InnerException`, such as
`FileNotFoundException`, `DirectoryNotFoundException`, `UnauthorizedAccessException`, `EndOfStreamException`
or `IOException`. Region read failures carry the file path and region coordinate.
`WorldStaleRegionDeleteFailed` is no longer raised.
The [refusal table](#refusals) lists each reason and identifier.

Foliage layers are an optional manifest block. Their density bytes use base64 and retain the row convention
above. An empty layer list is omitted, so old world JSON and old world hashes stay unchanged. Non-empty foliage
is part of `TileWorldHash.OfWorld`, including every placement and exclusion setting. `TileWorldSource.Open`
loads the global layers without materialising a region, and a partial save carries them forward.

Layer construction, DTO admission and document admission throw `TileFoliageArgumentException`, an
`ArgumentException` subtype with non-nullable `TileWorldRefusal Reason` and the foliage identifiers in the
[refusal table](#refusals). `ParamName` retains its original null value. File loading adds the manifest path
in `TileWorldException.SourceName`, preserves the same reason and every identifier, and retains the original
refusal in `InnerException`. Direct null `density` and `archetypes` constructor arguments stay plain
`ArgumentNullException`s with their original `ParamName`. A null manifest density instead uses
`FoliageDensityNull`, `LayerId` and `Field` = `density`, retaining the original null-parameter exception.
`ExpectedCount` is `long?` on the foliage subtype and retains the existing `int?` type on `TileWorldException`.
The density-length guard runs after the sample limit, so its expected count fits both types without loss.
A null layer entry carries `LayerIndex` only when the caller knows its position. No placeholder index is used.

The optional `clearance` block is the other manifest-level authoring block. It is outside every world hash and
is described under [Clearance](#clearance).

`TileWorldSource` is the streaming entry point over the same document: `Open(directory)` reads the manifest
only, `EnsureLoaded(coord)`/`EnsureLoaded(rect)` materialise regions on demand hash-checked, `IsKnown`,
`IsLoaded`, `KnownRegions` and `Document` expose the state. `Unload(coord)` detaches a clean resident,
keeps its acknowledged file hash and refreshes marker rows from the live region. It remembers the region's
last edit through unload and reload. A delete records an edit even when the region was only known by its hash.
Unsaved changes are refused with `RegionDirty` and the region coordinate in `TileWorldException.Region`, even
when `Dirty` is clear. Save at home before unloading. A copy keeps existing `Dirty` marks and the source reading from home.
`Document.RemoveRegion(coord)` takes that same safe unload path on a source-backed document. Use
`Document.DeleteRegion(coord)` for permanent deletion: it accepts dirty or unloaded regions and clears the
source's known hash, unloaded hash and marker rows. The next save omits the region from the manifest and
attempts to delete its old file.
`FindMarker(name)` and `Markers` answer off the manifest's marker index with no
region read at all, which is how a client finds the spawn before it streams anything. The index is DERIVED from
the regions, like the collision map: `Save` rebuilds it for every region it holds and carries the rest forward
from the document's source, so a partial save keeps the markers of regions it never materialised. A walk of
`KnownRegions` or `Markers` keeps the keys it began with, so ask `IsKnown` or `FindMarker` after a deletion. It rides
outside `OfWorld`, which reads region hashes and the header only, so no digest moved when it landed. A world
saved by an older engine carries no index and answers null.

`TileWorldHash` is world identity: `OfRegionBytes` over a region file's exact bytes, `OfRegion` over the
canonical write of a live region, `OfWorld` composing loaded regions with the stored hashes of unloaded ones,
and `OfManifestRegions` doing the same from a manifest's rows, rejecting a null hash or a duplicate region. It
folds in `TileSize`, `PlaneCount` and `PlaneHeight`, excludes the id, display name, catalog paths and object-id
allocator so renaming a world never desyncs a server from its clients, and formats every number invariant.
`OfRegion` and `OfWorld` TRIM the regions they hash, so re-take any layer you were holding.

`OfCatalogs` is the second half of that identity: every material and every archetype, field by field, composed
canonically so the digest is independent of file formatting and merge order. `OfWorldAndCatalogs` composes the
two, and it is the one a netcode connect gate should compare. `OfWorld` alone cannot see an archetype gaining a
`CollisionKind`, so two heads over the same world directory with independently updated catalogs pass the gate and
then disagree on the baked collision map, which reads as a per-step correction on every wall instead of a refusal
at the door. `OfWorld` is unchanged, so moving a gate to the composed digest is a change on BOTH heads at once.

## Refusals

`TileWorldException` retains its exact type and both message-only constructors. Use `Reason` and the
identifiers below to distinguish region residency, content, world-file, manifest-region, object, marker, dense-layer,
embedded-schema, validation, prefab, catalog, steep-companion, clearance and foliage refusals.
Placing a plane, layer, object or marker that already has a place throws `TileWorldException`, with
the corresponding `AlreadyPlaced` reason below. Internally attaching a region that already belongs to a world
throws `InvalidOperationException`.
Messages remain developer prose. `Reason` is nullable only for a message-only instance built outside the
engine. Its reason-taking constructors also accept an original cause through `InnerException`.
`TileWorldRefusalConstructorFenceTests` guards engine callers against both message-only constructors.
It scans the complete TileWorld, Editing, Physics, Render3D and TileEdit.Tool assemblies, including
compiler-generated lambda bodies, so every engine-created refusal supplies a reason.
PGM heightmap reads also use this type and enum. Their source, header and raster identifiers are listed in
the [editing refusal table](../KhaozEngine.TileWorld.Editing/README.md#refusals).
Byte-preserving catalog edits share this enum and use `ArchetypeIds` for the complete ordinal-sorted list
of missing archetypes, copied into an owned read-only snapshot. See the
[catalog edit refusal table](../KhaozEngine.TileEdit.Tool/README.md#catalog-edit-refusals) for their reasons
and the `ArgumentOutOfRangeException`-compatible `CatalogEditRangeException`.
TileEdit session admission and prefab discovery also share this type and enum. The
[tool refusal table](../KhaozEngine.TileEdit.Tool/README.md#refusals) lists their session, source-path and
clearance aggregate identifiers.
Placed collider geometry also shares this type and enum. The
[physics refusal table](../KhaozEngine.TileWorld.Physics/README.md#refusals) lists `ColliderCollisionHeightMissing`
and its archetype, collision-kind, object and tile identifiers.

Regions are planar. `Region` is a `RegionCoord?`, and `TileX` and `TileZ` are `int?` values set only when the
guard received tile coordinates. They never imply a plane. A region-only operation leaves both null.
For an authored object or marker outside its containing region, `Tile` carries its full address, including
the plane supplied by that content. Region content is checked on parse and before the first save write.
Region attachment and undo restoration also check plane counts. `SourceName` is set when parsing a named
region file and is null for these in-memory attachment, restoration and save checks.

| `TileWorldRefusal` reason | Refuses | Identifiers |
| --- | --- | --- |
| `RegionMissing` | An operation requiring a region that does not exist | `Region`, plus `TileX` and `TileZ` for a tile lookup |
| `RegionNotLoaded` | An operation requiring a known region that is not loaded | `Region`, plus `TileX` and `TileZ` for a tile lookup |
| `RegionDirty` | Unloading a region with unsaved changes | `Region` |
| `ObjectAlreadyPlaced` | Adding an object that occupies another slot or occurs twice in one batch | `ObjectId`, `Region` of its placement or the target region for a duplicate in the batch |
| `MarkerAlreadyPlaced` | Adding a marker that occupies another slot or occurs twice in one batch | `MarkerName`, `Region` of its placement or the target region for a duplicate in the batch |
| `PlaneAlreadyPlaced` | Assigning a plane that already occupies another slot | `Region` and `Plane` of its current placement |
| `LayerAlreadyPlaced` | Assigning a layer that already occupies another slot | `LayerName` of its current slot and, when its plane is attached, `Region` and `Plane` |
| `ManifestRegionDuplicate` | A repeated region coordinate in `Open` or `OfManifestRegions` | `Region`, plus `SourceName` for `Open` |
| `ManifestRegionHashMissing` | A null region hash passed to `OfManifestRegions` | `Region` |
| `RegionHashMismatch` | Region bytes that disagree with the manifest's hash | `Region`, `SourceName`, `ExpectedHash`, `ActualHash` |
| `WorldStaleRegionDeleteFailed` | Legacy reason. A blocked deletion now uses `WorldSaveIoFailed` with `SavedWithLeftovers` | |
| `ManifestReadFailed` | A world manifest that cannot be read | `SourceName`, projected file-read cause in `InnerException` |
| `ManifestNotObject` | A manifest whose JSON root is not an object | `SourceName` |
| `ManifestJsonMalformed` | Invalid manifest JSON, including duplicate root keys, invalid root encoding and null rows or marker names | `SourceName`, nullable parser path or refused parameter in `Field`, projected cause in `InnerException` |
| `ManifestFormatVersionMissing` | A manifest with no format version | `SourceName`, `Field` = `formatVersion` |
| `ManifestFormatVersionNotInteger` | A manifest whose format version is not an integer | `SourceName`, `Field` = `formatVersion` |
| `ManifestFormatVersionUnsupported` | A manifest newer than the supported format | `SourceName`, `FormatVersion`, `SupportedFormatVersion` |
| `ManifestMigrationMissing` | A manifest requiring an unregistered migration step | `SourceName`, original `FormatVersion`, `MigrationFrom`, `MigrationTo` |
| `ManifestMigrationReturnedNull` | A migration that returns no JSON object | `SourceName`, `MigrationFrom`, `MigrationTo` |
| `ManifestEmpty` | A manifest that deserializes to no value | `SourceName` |
| `ManifestPlaneCountInvalid` | A manifest whose plane count is below one | `SourceName`, `Field` = `planeCount`, `PlaneCount` |
| `ManifestTileSizeInvalid` | A manifest whose tile size is not finite and positive, when read or saved | `SourceName`, `Field` = `tileSize`, `TileSize` |
| `ManifestIdMissing` | A manifest with a missing or blank world id | `SourceName`, `Field` = `id` |
| `WorldFileLimitExceeded` | A tile file exceeds an admission limit | `SourceName`, `Field`, `Actual`, `Limit`, plus `Region` for a region file |
| `WorldFilePathUnsafe` | A file path cannot be traversed safely inside its allowed directory | `SourceName`, plus `Region` for a region file or `Field` = `contentRoot` for a content reference |
| `WorldSaveLockBusy` | Another writer is holding the world's save lock | `SourceName` |
| `WorldSaveLockUnavailable` | The save lock could not be opened, for example on a read-only drive | `SourceName`, original I/O cause |
| `WorldChangedOnDisk` | The tracked save destination changed on disk | `WorldDirectory`, `SourceName`, and expected and actual hashes when available. `DiskChange` lists the changed regions when `RegionComparisonAvailable` is true |
| `WorldSaveRequiresLoadedRegions` | Replacement requires all regions loaded, or the destination cannot carry an unloaded region with its recorded hash | `WorldDirectory`, plus `SourceName`, `Region` and available hashes for a carried-region refusal |
| `WorldSaveReadBackMismatch` | The encoded world or region did not preserve the prepared content when read back | `SourceName`, plus `Region` for a region file |
| `WorldSaveCopyIsHome` | The copy destination resolves to the world's home directory | `WorldDirectory` |
| `StepRunning` | The operation must run outside a tile world edit | |
| `EditConflict` | Undo or redo found a changed value or an occupied destination | `Region`, `Tile`, `LayerName`, `ObjectId`, `MarkerName`, `LayerId` or `Field`, where applicable |
| `WorldSaveRegionUnavailable` | Save planning or recovery could not verify a required region payload | `SourceName`, `Region`, hashes when available |
| `WorldSaveIoFailed` | A file operation failed during save or recovery | `SourceName`, original I/O cause, `Region` when available and `SaveOutcome` for a save |
| `RegionReadFailed` | A region file that cannot be read | `SourceName`, `Region`, projected file-read cause in `InnerException` |
| `RegionPlaneCountMismatch` | A region whose plane count differs from the document | `Region`, `ActualPlaneCount`, `ExpectedPlaneCount`, plus `SourceName` on parse |
| `RegionObjectOutsideBounds` | An object anchored outside its containing region | `Region`, `ObjectId`, `ArchetypeId`, `Tile`, plus `SourceName` on parse |
| `RegionObjectPlaneOutsideRange` | An object on a plane the document does not have | `Region`, `ObjectId`, `ArchetypeId`, `Plane`, `PlaneCount`, plus `SourceName` on parse |
| `RegionMarkerOutsideBounds` | A marker outside its containing region | `Region`, `MarkerName`, `Tile`, plus `SourceName` on parse |
| `RegionMarkerPlaneOutsideRange` | A marker on a plane the document does not have | `Region`, `MarkerName`, `Plane`, `PlaneCount`, plus `SourceName` on parse |
| `RegionCoordinateMismatch` | A region file whose coordinate differs from its manifest row | Expected `Region`, `ActualRegion`, `SourceName` |
| `RegionFileEmpty` | A region file that deserializes to no region | `SourceName` |
| `RegionJsonMalformed` | Region JSON that cannot be parsed or deserialized, a null row, or a placement whose region edge exceeds the coordinate range | `SourceName`, `Field` when available, projected cause in `InnerException`, plus `Region` when known |
| `ObjectMissing` | Moving, editing or querying a required object id that is absent | `ObjectId` |
| `ObjectIdDuplicate` | Inserting an object id already in use | `ObjectId` |
| `ObjectIndexStale` | Moving an indexed object absent from its indexed region | `ObjectId`, indexed `Region` |
| `MarkerMissing` | Removing a required marker name that is absent | `MarkerName` |
| `MarkerNameInUnloadedRegion` | Authoring a marker name already held by an unloaded region | `MarkerName`, holding `Region`, existing marker's full `Tile` |
| `LayerBase64Malformed` | A dense layer with malformed base64 | `LayerName`, `SourceName` and `Plane` when loading a region or prefab, original `FormatException` in `InnerException` |
| `LayerByteCountMismatch` | A dense layer whose decoded byte count differs from its shape | `LayerName`, `ActualByteCount`, `ExpectedByteCount`, plus `SourceName` and `Plane` when loading a region or prefab |
| `SchemaResourceMissing` | An embedded catalog schema resource absent from the assembly | `ResourceName` |
| `CatalogJsonMalformed` | Catalog JSON that cannot be parsed or deserialized, an invalid Unicode string, or a null row | `SourceName`, nullable parser path in `Field`, and the cause in `InnerException` (`JsonException`, `InvalidOperationException` for invalid Unicode, or `NullReferenceException` for a null row) |
| `CatalogSchemaMismatch` | A catalog that fails its JSON schema | `SourceName`, owned read-only `SchemaFields` and `SchemaFindings` snapshots |
| `CatalogReadFailed` | A catalog file that cannot be read | `SourceName`, projected file-read cause in `InnerException` |
| `CatalogMaterialIdReserved` | A material using id 0, reserved for void | `SourceName`, `MaterialId` |
| `CatalogMaterialDuplicate` | A material id already defined | `SourceName`, `FirstSourceName`, `MaterialId`, `MaterialName` |
| `CatalogArchetypeIdMissing` | An archetype with a missing or blank id | `SourceName`, `ArchetypeId` as supplied |
| `CatalogArchetypeDuplicate` | An archetype id already defined | `SourceName`, `FirstSourceName`, `ArchetypeId` |
| `CatalogWalkSurfaceNull` | A null entry in an archetype's walk surfaces | `SourceName`, `ArchetypeId`, `SurfaceIndex` |
| `CatalogCollisionHeightInvalid` | A collision height that is not finite and positive | `SourceName`, `ArchetypeId`, `Field`, `Value` |
| `CatalogWalkSurfaceNonFinite` | A non-finite walk-surface height or extent | `SourceName`, `ArchetypeId`, `SurfaceIndex`, `Field`, `Value` |
| `CatalogWalkSurfaceBoundsUnordered` | Walk-surface bounds whose minimum is not below the maximum | `SourceName`, `ArchetypeId`, `SurfaceIndex`, `MinField`, `MaxField`, `Minimum`, `Maximum` |
| `CatalogCollisionBoxKindUnsupported` | Collision boxes on an archetype whose collision kind builds no object collider (`None`, `Wall`, `WallCorner`) | `SourceName`, `ArchetypeId`, `CollisionKind` |
| `CatalogCollisionBoxNull` | A null entry in an archetype's collision boxes | `SourceName`, `ArchetypeId`, `CollisionBoxIndex` |
| `CatalogCollisionBoxNonFinite` | A non-finite collision-box bound or yaw | `SourceName`, `ArchetypeId`, `CollisionBoxIndex`, `Field`, `Value` |
| `CatalogCollisionBoxBoundsUnordered` | A collision box whose minimum is not below its maximum on an axis, so it is inverted or empty | `SourceName`, `ArchetypeId`, `CollisionBoxIndex`, `MinField`, `MaxField`, `Minimum`, `Maximum` |
| `CatalogArchetypeMissing` | Placement or scatter requiring an archetype absent from the catalogs | `ArchetypeId` |
| `SteepSelfReference` | A material using itself as its steep companion | `SourceName`, `MaterialId`, `MaterialName`, `CompanionMaterialId` |
| `SteepCompanionMissing` | A steep companion absent from the same catalog | `SourceName`, `MaterialId`, `MaterialName`, `CompanionMaterialId` |
| `SteepCompanionWater` | A water material used as a steep companion | `SourceName`, `MaterialId`, `MaterialName`, `CompanionMaterialId`, `CompanionMaterialName` |
| `SteepFromOutsideRightAngle` | A resolved steep blend start outside (0, 90) | `SourceName`, `MaterialId`, `MaterialName`, `Field` = `fromDegrees`, `FromDegrees`, `ToDegrees` |
| `SteepToOutsideRightAngle` | A resolved steep blend end outside (0, 90) | `SourceName`, `MaterialId`, `MaterialName`, `Field` = `toDegrees`, `FromDegrees`, `ToDegrees` |
| `SteepBandUnordered` | A resolved steep blend start not below its end | `SourceName`, `MaterialId`, `MaterialName`, `FromDegrees`, `ToDegrees`, `FromIsDefault`, `ToIsDefault` |
| `SteepCosinesCollapsed` | A steep blend whose endpoint cosines cannot be ordered in single precision | `SourceName`, `MaterialId`, `MaterialName`, `FromDegrees`, `ToDegrees` |
| `GroundMaterialHeightSharpnessWithoutHeight` | A height blend sharpness on a material with no height map | `SourceName`, `MaterialId`, `MaterialName`, `Field` = `heightBlendSharpness` |
| `GroundMaterialHeightSharpnessOutsideRange` | A height blend sharpness outside 1 to 64 or not a number | `SourceName`, `MaterialId`, `MaterialName`, `Field` = `heightBlendSharpness`, `Value` |
| `GroundMaterialFeatherWidthInvalid` | A feather width that is not a finite number above 0 | `SourceName`, `MaterialId`, `MaterialName`, `Field` = `feather.widthMetres`, `Value` |
| `GroundMaterialFeatherBreakupOutsideRange` | A feather breakup outside 0 to 1 or not a number | `SourceName`, `MaterialId`, `MaterialName`, `Field` = `feather.breakup`, `Value` |
| `GroundMaterialAntiTilingUndefined` | An anti-tiling value the enum does not define | `SourceName`, `MaterialId`, `MaterialName`, `Field` = `antiTiling`, `Value` |
| `WorldValidationFailed` | A document with semantic validation issues | `WorldId`, total `IssueCount`, complete owned read-only `Issues` snapshot |
| `PrefabSizeNonPositive` | A prefab whose width or height is not positive | `PrefabName`, `Width`, `Height`, plus `SourceName` on load |
| `PrefabPlaneCountNonPositive` | A prefab file whose plane count is not positive | `SourceName`, `PrefabName`, `PlaneCount` |
| `PrefabPlaneCountMismatch` | A prefab whose plane list differs from its declaration | `PrefabName`, `ActualPlaneCount`, `ExpectedPlaneCount`, plus `SourceName` on load |
| `PrefabLayerCountMismatch` | A hand-built prefab layer whose entry count differs from its size | `PrefabName`, `Plane`, `LayerName`, `ActualCount`, `ExpectedCount`, `Width`, `Height` |
| `PrefabFootprintTooLarge` | A prefab corner grid exceeds the per-plane sample limit | `SourceName`, `PrefabName`, `Width`, `Height`, `Actual`, `Limit` |
| `PrefabObjectOutsideBounds` | An object anchor outside the file footprint or outside the coordinate range during a turn or stamp | `PrefabName`, `ArchetypeId`, relative `Tile`, `Width`, `Height`, plus `SourceName` for file admission |
| `PrefabObjectPlaneOutsideRange` | A prefab object on a plane the prefab does not have | `PrefabName`, `ArchetypeId`, `Plane`, `PlaneCount`, full relative `Tile`, plus `SourceName` on load |
| `PrefabMarkerOutsideBounds` | A marker anchor outside the file footprint or outside the coordinate range during a turn or stamp | `PrefabName`, `MarkerName`, relative `Tile`, `Width`, `Height`, plus `SourceName` for file admission |
| `PrefabMarkerPlaneOutsideRange` | A prefab marker on a plane the prefab does not have | `PrefabName`, `MarkerName`, `Plane`, `PlaneCount`, full relative `Tile`, plus `SourceName` on load |
| `PrefabEmpty` | A prefab file that deserializes to no value | `SourceName` |
| `PrefabJsonMalformed` | Prefab JSON that cannot be parsed or deserialized, including null objects or markers | `SourceName`, nullable parser path in `Field`, parser or placement cause in `InnerException` |
| `PrefabReadFailed` | A prefab file that cannot be read | `SourceName`, projected file-read cause in `InnerException` |
| `ClearanceMeshRootRooted` | A rooted clearance mesh root | `MeshRoot` |
| `ClearanceMeshRootBackslash` | A clearance mesh root containing a backslash | `MeshRoot` |
| `ClearanceCellSizeOutsideRange` | A non-finite or out-of-range sampling cell edge | `CellSize`, `Minimum`, `Maximum` |
| `ClearanceWaiverTagBlank` | A supplied blank waiver tag | `WaiverTag` |
| `ClearanceRuleDuplicate` | A repeated ordinal rule name | `RuleName` |
| `ClearanceMeshRootRequired` | Rules with a missing or blank mesh root | `MeshRoot`, `RuleCount` |
| `ClearanceRuleMissing` | Removing an unknown rule | `RuleName` |
| `ClearanceRuleNull` | A null rule entry | Zero-based `RuleIndex` |
| `ClearanceRuleNameBlank` | A null or blank rule name | Nullable `RuleName` |
| `ClearanceToleranceInvalid` | A negative or non-finite tolerance | `RuleName`, `Tolerance` |
| `ClearanceTagsEmpty` | A missing or empty tag list | `RuleName`, `Field`, `TagCount` (null for a null list) |
| `ClearanceTagBlank` | A null or blank tag | `RuleName`, `Field`, zero-based `TagIndex`, nullable `Tag` |
| `ClearanceRulesNull` | A file block with a null rule list | `Field` = `rules` |
| `ClearanceMeshRootNull` | A file block with a null mesh root | `SourceName`, `Field` = `meshRoot`, original `ArgumentNullException` with `ParamName` = `meshRoot` in `InnerException` |
| `ClearanceBlockMissing` | Editing rules before declaring a clearance block through TileEdit | `WorldId`, owned read-only `RequiredTools` snapshot containing `clearance_set` |
| `FoliageIdBlank` | A null or blank foliage layer id | Nullable `LayerId` |
| `FoliagePlaneNegative` | A negative foliage plane | `LayerId`, `Plane` |
| `FoliageOriginNonFinite` | A non-finite raster origin | `LayerId`, `OriginX`, `OriginZ` |
| `FoliageCellSizeInvalid` | A non-finite or non-positive cell edge | `LayerId`, `CellSize` |
| `FoliageDimensionsNonPositive` | A non-positive raster dimension | `LayerId`, `Width`, `Height` |
| `FoliageSampleLimitExceeded` | A raster exceeding the supported sample count | `LayerId`, `SampleCount` (`long`), `MaximumSampleCount` |
| `FoliageDensityLengthMismatch` | Density length differing from the raster dimensions | `LayerId`, `ActualCount`, `ExpectedCount`, `Width`, `Height` |
| `FoliageSpacingInvalid` | Non-finite or non-positive placement spacing | `LayerId`, `Spacing` |
| `FoliageScaleRangeInvalid` | A non-finite, non-positive or unordered scale range | `LayerId`, `ScaleMin`, `ScaleMax` |
| `FoliageRootOffsetNonFinite` | A non-finite root offset | `LayerId`, `RootOffset` |
| `FoliageDoorClearanceInvalid` | A negative or non-finite door clearance | `LayerId`, `DoorClearance` |
| `FoliageEdgeFadeInvalid` | A negative or non-finite edge fade | `LayerId`, `EdgeFade` |
| `FoliageArchetypesEmpty` | A layer without an archetype | `LayerId`, `ArchetypeCount` |
| `FoliageArchetypeIdBlank` | A null or blank archetype id | `LayerId`, nullable `ArchetypeId`, zero-based `ArchetypeIndex` |
| `FoliageArchetypeDuplicate` | A repeated ordinal archetype id | `LayerId`, `ArchetypeId` |
| `FoliageWeightInvalid` | A non-finite or non-positive archetype weight | `LayerId`, `ArchetypeId`, `Weight` |
| `FoliageTotalWeightNonFinite` | A non-finite accumulated archetype weight | `LayerId`, `TotalWeight` |
| `FoliageUnderlayVoid` | Void material zero as an allowed underlay | `LayerId`, `MaterialId` = `0` |
| `FoliageLayerNull` | A null layer entry in a manifest | Zero-based `LayerIndex` when the caller knows the index |
| `FoliageArchetypesNull` | A null archetype list in a manifest layer | `LayerId` |
| `FoliageArchetypeNull` | A null archetype entry in a manifest layer | `LayerId`, zero-based `ArchetypeIndex` |
| `FoliageLayerDuplicate` | A repeated ordinal layer id | `LayerId` |
| `FoliagePlaneOutsideWorld` | A layer on a plane the world does not have | `LayerId`, `Plane`, `PlaneCount` |
| `FoliageDensityNull` | A null density array in a manifest layer | `SourceName`, `LayerId`, `Field` = `density`, original `ArgumentNullException` with `ParamName` = `density` in `InnerException` |
| `FoliageLayerMissing` | A required foliage query, density edit, paint or removal for an absent layer | `LayerId` |
| `FoliageCatalogArchetypeMissing` | A TileEdit foliage configuration referencing an archetype absent from the catalogs | `LayerId`, `ArchetypeId` |
| `FoliageCatalogUnderlayMissing` | A TileEdit foliage configuration allowing a material absent from the catalogs | `LayerId`, `MaterialId` |

Required foliage adapters share `FoliageLayerMissing`. The document's optional `GetFoliageLayer` still returns
null for an absent id. TileEdit checks catalog references before replacing a layer. A refused lookup or
reference change leaves the document and undo history unchanged.

`MoveObject`, required object commands and `QueryService.ObjectGet` share `ObjectMissing`. A stale object
index can follow direct edits to a region's public object list. `MoveObject` checks the destination region
before reporting `ObjectIndexStale`, and `RebuildObjectIndex` repairs the index after bulk list edits.
`MarkerNameInUnloadedRegion` identifies the existing marker's tile, including its known plane, rather than
the requested destination. Load that region before moving the marker, or choose a different name.

Region and prefab loaders pass dense-layer context directly to the codec. `LayerName` is `heights`,
`underlay`, `overlay`, `overlayShape`, `overlayRotation` or `settings`, with `heights` also used for prefab
relative heights. `SourceName` is the file name or supplied content name, and `Plane` is the decoded plane's
index. Neither identifier is reconstructed from message text.

File-read refusals keep the caller's spelling in `SourceName` and provide the absolute filename in
`FileNotFoundException.FileName`. A system path-length error produces `PathTooLongException`.
Other system errors with a generic `IOException` preserve the operating system's message and error code.

## Catalogs and validation

Catalogs are game content, referenced by id and never stored in the world. `TileWorldCatalogs.Load(paths)` uses
native worlddata to read files of up to 64 MiB and merges each editable catalog before opening the next file.
A malformed catalog includes the line and byte position when a bounded reread confirms the same JSON failure.
`LoadJson` parses catalog JSON in memory without the native file reader. Its steep companion check uses
native `PortableMath`. `Merge` combines already loaded catalogs and revalidates edited entries.
`Greybox()` is the engine's six-material, twelve-archetype test catalog covering every
collision kind with square and non-square footprints. `Material(id)` and `Archetype(id)` are the lookups, and
`Archetype` is null-tolerant, so a null archetype id in content is a validator finding rather than a throw.
Required-archetype adapters in placement commands and scatter use `CatalogArchetypeMissing` and `ArchetypeId`.
The null-returning queries keep their existing behavior.
Malformed or duplicate content throws the exact `TileWorldException` type with a catalog reason from the
[refusal table](#refusals). `SourceName` identifies the content label or file path, and duplicates also carry
`FirstSourceName` plus the material or archetype id. `CatalogSchemaMismatch` carries `SchemaFields` as distinct
failing instance locations and immutable `KhaozEngine.Content.JsonSchemaFinding` values in `SchemaFindings`.
Locations are JSON Pointers, including unknown properties such as `/materials/0/steep/chain`. Both collections
are owned read-only snapshots. Catalog files report the first 1,000 schema findings in breadth-first order.
Catalog and prefab files over 1 MiB retain the reported field without a second managed read for line and byte positions.
`TileWorldSchema.GetCatalogJson()` returns the embedded catalog schema. If the
resource is missing, it throws `SchemaResourceMissing` with `ResourceName`. `GroundMaterial` is
`{ Id, Name, Color, Texture, NormalTexture, RoughnessTexture, HeightTexture, HeightBlendSharpness, Feather,
AntiTiling, Kind, TilesPerMetre, Steep }` (`Ground` or `Water`, id 0 reserved for void) and
`TileObjectArchetype` is
`{ Id, Name, MeshRef, LodMeshRef, SizeX, SizeZ, CollisionKind, IsRoof, Interactive, YawOffsetDegrees, Tags, WalkSurfaces, CollisionHeight, CollisionBoxes }`, with
`TileCollisionKind` one of `None`, `Solid`, `Wall`, `WallCorner`, `Diagonal`. `TileFootprint.Rotated` and
`TileFootprint.Of` give the rotated footprint size and the world rect an instance covers.

`Materials` and `Archetypes` are read-only views of catalog membership. Use catalog loaders or `Merge` to
populate membership, and edit an entry through its properties.

For catalog paths from a saved world, call `TileWorldFiles.ResolveCatalogs(worldDirectory, contentRoot)`.
It returns up to 4,096 absolute paths in manifest order. Relative paths use forward slashes and can include `..`
and links that resolve within `contentRoot`. Rooted references, backslashes, devices and paths that escape the root are refused.
`Load(paths)` continues to take paths chosen directly by the caller. Each empty file path is opened once per
load. A repeated catalog with entries still fails on the duplicate id.
Each catalog entry setter and each change to an archetype list advances the process-wide catalog write count
after storing the new value. Readers can check the count before comparing a catalog with a captured image.
`Tags`, `WalkSurfaces` and `CollisionBoxes` are nullable `TileList<T>` values. Assigning a `List<T>`, an array
or another archetype's list copies the container and keeps the entry references. Edit the assigned list
through the archetype property. Reassigning the same list and list operations that leave its entries and
order alone do not advance the count. The catalog JSON and canonical hash use the same fields and values.

`LodMeshRef` is the optional authored render LOD for an archetype. A missing or blank value means the archetype
has no simplified tier. Both mesh references participate in the canonical catalog hash, while collision and
pathing continue to use the archetype footprint and `CollisionKind`.

```json
{
  "id": "oak",
  "name": "Oak",
  "meshRef": "models/oak.glb",
  "lodMeshRef": "models/lod/oak.glb"
}
```

This is one authored render tier only. It does not change the object's footprint, stable ID, collision, pathing,
world-region bytes or server representation. Catalog hash scheme 2 includes `lodMeshRef`, so client and server
catalog gates detect a different LOD reference even though gameplay authority still comes from the full object.

`WalkSurfaces` is the optional `walkSurfaces` catalog field: the flat tops a body can stand on, for a bridge deck,
a dock or a pier whose prop is anchored on ground well below its top. Each `TileWalkSurface` is
`{ Height, MinX, MaxX, MinZ, MaxZ }`, a horizontal rectangle in the MESH's local metres (the frame its vertices are
authored in, before the instance rotation and the yaw offset) at `Height` metres above the mesh base, which is the
anchor. A null extent is the footprint edge on that side (`SizeX * tileSize / 2` on x, `SizeZ * tileSize / 2` on z,
unrotated), and an extent may reach past the footprint, the way a bridge landing overhangs the bank.

```json
{
  "id": "bridge",
  "name": "Bridge",
  "meshRef": "models/bridge.glb",
  "sizeX": 3,
  "sizeZ": 3,
  "walkSurfaces": [ { "height": 0.825, "minX": -2.5, "maxX": 2.5 } ]
}
```

The schema requires `height` and refuses any other key. The loader uses `CatalogWalkSurfaceNonFinite` for a
non-finite height or extent and `CatalogWalkSurfaceBoundsUnordered` for a min that is not below its max when
both are given. Both carry `SourceName`, `ArchetypeId` and `SurfaceIndex`, plus the field and value or both
bound fields and values. `Merge` re-runs that check on every archetype it adds, so an in-memory edit cannot carry a NaN through it. A pair with one null side is not
judged at load, because its resolved edge depends on a tile size the catalog does not know, and a rectangle that
comes out inverted simply covers nothing. An empty list loads as null. Walk surfaces change no footprint, no
collision and no pathing. `OfCatalogs` digests them, writing nothing for an archetype without any, so a catalog
with no walk surfaces keeps the digest it had before the field existed.

`KhaozEngine.TileWorld.Physics` builds a thin box under each top. It leaves out a surface whose placed values or
turned corners a float cannot hold, using the same bounds check as authored collision boxes, without failing the
world build or dropping other surfaces. This placement limit does not change catalog validation or `OfCatalogs`,
which still digests every authored surface. The [physics README](../KhaozEngine.TileWorld.Physics/README.md#what-becomes-a-collider)
describes the bounds and collider hash rules.

`CollisionHeight` is the optional `collisionHeight` catalog field: how tall the object stands for collision, in
metres above the mesh's local base, so a collider's top is the height the model stands at plus this. Absent loads
as null, and a present value must be a finite number above 0. The schema refuses 0, a negative number and a JSON
`null`. `Merge` refuses any such value edited in after load, NaN and infinity included, with
`CatalogCollisionHeightInvalid`, `SourceName`, `ArchetypeId`, `Field` = `collisionHeight` and `Value`.
The tile collision map and pathing never read it. `KhaozEngine.TileWorld.Physics` requires it on every `Wall`
and `WallCorner` archetype and on every `Solid` and `Diagonal` one that lists no collision boxes, and
`ke-tileedit`'s `archetype_measure_heights` and `archetype_set_collision_heights` fill it from the kit.
`OfCatalogs` digests it only when present, so a catalog without heights keeps its digest.

`CollisionBoxes` is the optional `collisionBoxes` catalog field: the shape tile world physics builds for a prop in
place of one box over its whole footprint, so a body bumps into a bench's seat and back, stands on the seat, and
stands on nothing the bench does not have. Each `TileCollisionBox` is
`{ MinX, MaxX, MinY, MaxY, MinZ, MaxZ, YawDegrees }` in the MESH's local metres, the frame walk surfaces use (x east
and z south at rotation 0, before the instance rotation and the yaw offset turn it). Y is metres above the mesh base,
which is the placed standing height, so a seat box topped at 0.45 is a seat 0.45 m above where the bench stands.
`minY` defaults to 0, a box resting on the base, and `yawDegrees` defaults to 0. A box may reach past the footprint,
the way an awning or a cart's shafts do.

```json
{
  "id": "bench",
  "name": "Bench",
  "meshRef": "models/bench.glb",
  "sizeX": 2,
  "collisionKind": "Solid",
  "collisionBoxes": [
    { "minX": -0.8, "maxX": 0.8, "minZ": -0.18, "maxZ": 0.42, "maxY": 0.45 },
    { "minX": -0.8, "maxX": 0.8, "minZ": -0.3, "maxZ": -0.18, "maxY": 0.94 }
  ]
}
```

`yawDegrees` turns a box about its own centre, clockwise seen from above like `yawOffsetDegrees` and the quarter
turns. It is there for round props and diagonal members: two boxes at 0 and 45 degrees make an octagon around a
barrel or a well far closer than one square, and one box turned 45 degrees is a cart shaft or a diagonal rail. A
box's centre turns with the object (rotation and yaw offset) and its axes by the whole turn, its own yaw included. A
whole turn that is a whole number of quarter turns places the box axis-aligned, and each of the two turns that is
one is placed with no trigonometry, so only a genuinely diagonal box, or one on a yawed object, costs the
cross-architecture exactness the [physics hash](../KhaozEngine.TileWorld.Physics/README.md#hash) describes.

Only a `Solid` or `Diagonal` archetype may list boxes, because those are the two kinds that build an object
collider. Boxes on `None`, `Wall` or `WallCorner` would be ignored, so the loader refuses them with
`CatalogCollisionBoxKindUnsupported` rather than hide the mistake. The schema requires `minX`, `maxX`, `maxY`,
`minZ` and `maxZ` and refuses any other key. Every bound is explicit, so unlike a walk surface nothing waits on the
tile size: the loader refuses a null entry with `CatalogCollisionBoxNull`, a non-finite bound or yaw with
`CatalogCollisionBoxNonFinite` and a min that is not below its max on any axis, an inverted or empty box, with
`CatalogCollisionBoxBoundsUnordered`, each carrying `CollisionBoxIndex`. `Merge` re-runs the checks. An empty list
loads as null. A boxed archetype needs no `collisionHeight`, since every box carries its own top. A roof builds no
physics collider at all, so boxes on a roof change nothing in physics. Boxes change no footprint, no tile collision
and no pathing (see [collision](#collision-derived-and-never-authored)). `OfCatalogs` digests every box value only
for an archetype that lists any, so a catalog without boxes keeps its digest.

`TilesPerMetre` is the optional `tilesPerMetre` catalog field, the texture repeats per metre the textured ground
path gives that material, null to take the renderer default of 0.5. `MaterialSource(id)` returns the catalog
FILE a material was loaded from, or null when the catalog came from `LoadJson`, `Merge` or `Greybox` rather than
`Load(paths)`, which is what lets a caller resolve a relative `Texture` against the file that declared it.
`ArchetypeSource(id)` is the same for an archetype under the same file-only rule, which is how `ke-tileedit`'s
`archetype_set_collision_heights` finds the one file to write an archetype's height into.

`Steep` is the optional `steep` catalog field, a `GroundMaterialSteep` naming the material this one blends toward
on steep ground: `{ "material": 14, "fromDegrees": 40, "toDegrees": 55 }`. `material` is required. The band ends
are optional and default to `GroundMaterialSteep.DefaultFromDegrees` (40) and `DefaultToDegrees` (55), which
`ResolvedFromDegrees` and `ResolvedToDegrees` apply. The rule is the material's own: the tile ground renderer
blends every tap of the material toward the companion over that band of the ground normal's slope, whichever corner
or overlay slot the material fills, so a cliff face renders the companion even where the corner vote picked the
material at its foot. A companion's own `steep` is never followed. The schema refuses a missing `material`, an
unknown key, and a band end outside (0, 90). `GroundMaterialSteepRules.ThrowIfInvalid` throws
`TileWorldException` with one of the seven `Steep` reasons in the refusal table. `SourceName`, `MaterialId`
and `MaterialName` identify the source and first invalid material in ascending id order.
`SteepSelfReference`, `SteepCompanionMissing` and `SteepCompanionWater` carry `CompanionMaterialId`, with
`CompanionMaterialName` also set for water. Companions must belong to the SAME catalog file.
`SteepFromOutsideRightAngle` and `SteepToOutsideRightAngle` name the invalid endpoint in `Field`.
All four endpoint and band reasons carry resolved `FromDegrees` and `ToDegrees`, and `SteepBandUnordered`
also carries `FromIsDefault` and `ToIsDefault`. `SteepCosinesCollapsed` refuses ends that cannot be ordered
in single precision cosine, which is what the renderer blends on. `Problem` reports the same validation
finding as developer prose without throwing. `OfCatalogs` digests the companion only when present, so a
catalog without companions keeps its digest.

The relief fields give a material maps and edge behaviour for the textured ground renderer (the relief tile-ground
programs, see `TileGroundRelief` in the Render3D README). All are optional, and a catalog that sets none of them
renders exactly as before.

- `normalTexture`, `roughnessTexture` and `heightTexture` are map paths, resolved like `texture` against the
  catalog FILE. A normal map uses the glTF convention, +X right and +Y toward the top of the image (green up), the
  same as the model pass, so one authoring path serves both. Roughness and height are read from the GREEN channel,
  which is a grayscale image's value and where a glTF metallic-roughness texture keeps roughness. A height of 0.5
  is level with a material that has no height map, so stones above it win a blend and joints below it fill.
- `heightBlendSharpness` (1 to 64, default 8) shapes how crisply the height map resolves blends, from a soft
  height-biased ramp to a cut along the stones. It requires `heightTexture`, because it shapes nothing else.
- `feather` is `{ "widthMetres": 0.3, "breakup": 0.6 }`, both optional. `widthMetres` replaces the mesher's
  `OverlayFeatherWidthMetres` on this material's tiles marked `FeatherOverlay`, so a cut-stone apron stays crisp
  beside a soft dirt track, and is still capped at half a tile. `breakup` (0 to 1) wanders the feathered edge
  inward by world-space noise. The width belongs to the material rather than to a tile because the look of an
  edge is the material's, one width per material keeps a connected overlay seamless, and a per-tile width would
  need a tile format change and per-tile authoring.
- `antiTiling` is `None`, `Offset` or `Rotate`, hex-tiling of the top-down taps. It suits stochastic textures
  such as grass, dirt and gravel and shatters a mosaic of discrete stones, so leave cobble and flagstones at None.

The schema refuses a sharpness outside 1 to 64, a width not above 0, a breakup outside 0 to 1, an unknown anti-tiling
name and an unknown key inside `feather`. `GroundMaterialReliefRules.ThrowIfInvalid` refuses the same values
edited in memory, NaN included, plus a sharpness without a height map, throwing `TileWorldException` with one of
the five `GroundMaterial` relief reasons in the refusal table and `SourceName`, `MaterialId`, `MaterialName`,
`Field` and `Value` (the anti-tiling value as a number). Materials are checked in ascending id order and
`Problem(material)` reports the same finding as prose. `GroundMaterialRelief` holds the sharpness bounds, which
match the renderer's. `OfCatalogs` digests the relief fields only when one is authored, so a catalog without them
keeps its digest, and an empty `feather` object is distinct from none.

`TileWorldValidator.Validate(doc, catalogs)` returns `TileWorldIssue(Code, Message, Region, Tile)` records and
never throws on bad content. `ValidateOrThrow` throws `WorldValidationFailed` with `WorldId`, total
`IssueCount` and the complete `Issues` list, including findings beyond the first five summarized in the
developer message. `Issues` is copied when set and exposed as a read-only snapshot, so changing the source
collection or casting the exposed list cannot mutate it. The codes are stable
and callers may branch on them: `header.planeCount`, `header.tileSize`, `header.planeHeight`,
`region.planeCount`, `material.missing`, `overlay.shape`, `archetype.missing`, `object.plane`,
`object.footprint`, `object.duplicateId`, `object.region`, `marker.plane`, `marker.duplicateName`,
`marker.region`, `foliage.archetype`, `foliage.underlay`, `material.steep`, `material.relief`. The last two report
a steep companion or a relief field edited unsound in memory after the loader accepted it. The three `clearance.*` codes below share
`TileWorldIssue` but never come from `Validate`.

## Clearance

An authoring-time check that keeps tagged object meshes out of each other, for a tree crown drawing through a
roof or a wall. A world declares it in an optional `clearance` manifest block beside `foliageLayers`:

```json
"clearance": {
  "meshRoot": "../../models",
  "cellSize": 0.1,
  "waiverTag": "clearance-waived",
  "rules": [
    { "name": "trees-clear-buildings", "subjectTags": ["tree"], "obstacleTags": ["structure"], "tolerance": 0.05 }
  ]
}
```

`TileWorldDocument.Clearance` holds it as an immutable `TileClearanceSettings`, null when the world declares
none, and `SetClearance(settings)` replaces it. The constructor validates every field and `WithRule`,
`WithoutRule`, `With` and `Rule(name)` build and read the next value.

| Field | Contract |
|---|---|
| `meshRoot` | Directory the archetypes' `meshRef` paths resolve under, relative to the directory holding `world.json`, with forward slashes only (`../models`). A rooted path is refused with `TileClearanceArgumentException` (`ClearanceMeshRootRooted`), because world files are committed and shared. The rule is the same on every OS: a leading `/` or `\`, a drive prefix such as `C:` and any backslash are refused. Required while rules exist. |
| `cellSize` | Sampling and rasterizing pitch in metres, 0.02 through 1. Default 0.1 (`TileClearanceSettings.DefaultCellSize`). |
| `waiverTag` | Object tag that exempts an object from every rule. Optional. Null waives nothing. |
| `rules` | `TileClearanceRule(Name, SubjectTags, ObstacleTags, Tolerance)` in authoring order. Names are unique by ordinal comparison, both tag lists are non-empty with no blank tag, and `tolerance` is metres of allowed depth, finite and at least 0, default 0. |

`TileClearanceRule` compares by value: the name and every tag ordinally, tag order included, and the tolerance.
A save writes every default out. An absent block stays absent, so an older world keeps its bytes. The block is
outside `TileWorldHash.OfWorld`, so adding or tuning a rule changes no world digest and forces no navigation
rebake. Direct validation throws `TileClearanceArgumentException`, an `ArgumentException` subtype with a
non-nullable `TileWorldRefusal Reason` and the identifiers in the [refusal table](#refusals). Its `ParamName`
remains null, as before. A null constructor `meshRoot` and a null `WithRule` argument remain plain
`ArgumentNullException`s with their original `ParamName`.

A malformed block, a rooted `meshRoot` included, fails the load as a `TileWorldException`. The file wrapper
adds the manifest path in `SourceName` and preserves the exact reason, all applicable clearance identifiers
and the original exception in `InnerException`. A null file mesh root translates the plain parameter check
to `ClearanceMeshRootNull`, with `Field` = `meshRoot` and the original `ArgumentNullException` retained.

**Rule matching.** An object is a subject of a rule when its archetype's catalog `tags` contain any of the rule's
`subjectTags`, and an obstacle when they contain any `obstacleTags`. Matching reads archetype tags only, and the
engine interprets no tag string. The waiver reads the OBJECT's own tags: a waived object pairs with nothing under
any rule. An object never pairs with itself, and pairs across planes are checked, because a roof stands on the
plane above the trees beside it.

**Running it.** `TileWorldClearance.Check(doc, catalogs, meshes)` returns `TileWorldIssue`s for the loaded
regions, empty when the world declares no rules. `meshes` is an `ITileMeshGeometry`, the seam that keeps mesh
loading out of this package: `TryLoad(meshRef, out mesh, out error)` returns a `ClearanceMesh` in the archetype's
local metres, centred on its footprint with its base at y 0, or false with a reason.
`KhaozEngine.TileWorld.Render3D`'s `GltfTileMeshGeometry` is the glb implementation. Each object is placed with
`TileObjectPlacement.LocalToWorld`, the transform the prop renderer draws with, and each mesh is loaded,
rasterized and sampled once per call. `TileWorldClearance.ResolveMeshRoot(worldDirectory, settings)` gives the
absolute mesh directory.

```csharp
TileWorldDocument doc = TileWorldFile.Load(worldDir);     // every region, the check reads loaded ones only
TileWorldCatalogs catalogs = TileWorldCatalogs.Load(catalogPaths);
var meshes = new GltfTileMeshGeometry(TileWorldClearance.ResolveMeshRoot(worldDir, doc.Clearance!));
foreach (TileWorldIssue issue in TileWorldClearance.Check(doc, catalogs, meshes))
    Console.WriteLine($"[{issue.Code}] {issue.Message}");
```

The codes are stable (`TileWorldClearance.OverlapCode`, `MeshCode`, `RuleCode`):

- `clearance.rule`: a rule's subject or obstacle tags match no archetype in the catalogs, so a typo cannot pass
  everything.
- `clearance.mesh`: a matched archetype has no `meshRef`, or its mesh cannot be read or built (including a solid
  above `ClearanceSolid.MaxCells` and a mesh source that reports success with no mesh). Reported once per archetype, and its objects are never silently passed.
- `clearance.overlap`: one per penetrating pair, at its deepest sample, naming the rule, both objects with their
  ids, archetypes, tiles and planes, and the depth in metres. `Region` and `Tile` are the subject's.
  `TileWorldIssue.Overlap` carries an immutable `TileClearanceOverlap` with `RuleName`, `SubjectObjectId`,
  `ObstacleObjectId` and the full sampled `Depth` in metres. Other issues leave `Overlap` null. The original
  four-argument `TileWorldIssue` constructor and stable `Code` remain available, so callers need no message
  parsing to identify a pair.

Issues come back rule issues first, then mesh issues by archetype id, then overlaps by rule order, subject id and
obstacle id. An object whose archetype the catalogs lack is skipped, because `Validate` reports it as
`archetype.missing`.

**The solid model and its limit.** An obstacle is solid from its mesh's lowest point up to its top surface in
every planar cell that surface covers, and a subject sample's depth is its nearest way out: up to the top, down
to the base or sideways to an empty cell. A thin piece therefore caps reported depth near half its thickness.
Planar depth is quantized to the cell size. A doorway, an arch, the space under eaves or a bridge deck over water
reads as filled, which leans toward reporting a contact a precise test would clear. A hollow piece (a bridge
deck, a balcony) must not carry an obstacle tag.

**The error band.** The solid is a raster, so a reading carries an error that scales with `cellSize` (figures
for the default 0.1 in brackets):

- A point outside the surface but inside a boundary cell of a curved or off-grid edge reads up to `cellSize / 2`
  inside (0.05).
- A cell whose only empty neighbour is diagonal reads about `(sqrt 2 - 1/2) x cellSize` inside (0.091).
- A cell top is the highest sample in the cell, so a point just above a sloped top reads up to about
  `cellSize x tan(slope)` inside, less its height above the surface. A point 1 cm above a 45 degree roof reads
  about 0.09, and about 0.16 at 60 degrees.
- The check can also under-report. A contact narrower than the subject's sample pitch (`cellSize`) can fall
  between samples and be missed, and an obstacle wholly inside a subject is never seen, because only the
  subject's surface is sampled.

Give each rule a `tolerance` of at least `cellSize / 2` to absorb the edge band, and use a smaller `cellSize` in
a world with steep roofs.

**Not part of `Validate`.** `TileWorldValidator.Validate` never runs the check, because it needs mesh files that
a head or a server opening a world never reads. Tools run it beside the validator, and `ke-tileedit` refuses a
save on any clearance issue. Design rationale: `docs/design/TILEWORLD-CLEARANCE-DESIGN-2026-10-16.md` in the
engine repo.

## Collision, derived and never authored

`TileCollisionFlags` is the per-tile bit set: `Blocked`, the four wall edges, the four corner bits, plus
`ProjectileBlocked` and `Decoration` reserved for later. A wall is ONE EDGE SHARED BY TWO TILES, so the baker
sets the edge bit on both tiles and a movement check never has to look at objects.

`TileCollisionBaker.Bake(doc, catalogs)` builds the whole map. Its overload taking
`Func<int, int, int, bool> groundBlocked` lets a game replace only the standable-ground rule. The arguments are
absolute world tile X and Z plus a zero-based plane, and the callback runs once for every tile and plane in each
loaded region. The baker applies the ordinary solid, diagonal, wall and wall-corner object passes afterward, so
an alternate ground topology does not erase placed-object or directional-wall collision. Missing regions remain
absent and read as blocked. Callback invocation order is not an API contract, so the rule must be deterministic
and independent of earlier calls.

`Rebake(map, doc, catalogs, dirtyRect, plane)` re-derives one rect through the ordinary authored-ground rule,
expanded by a tile for mirrored edges, ensuring and full-ground-baking any document region the cleared rect
touches that has no storage yet, dropping the storage of any it touches that the DOCUMENT no longer has (so a
deleted region reads blocked again rather than turning into walkable void), and gathering objects out to a margin
taken from the catalogs' largest footprint. THE CALLER MUST PASS A RECT COVERING THE FULL FOOTPRINT of anything it
removed, measured with `TileFootprint.Of` BEFORE the removal. `EdgeFlag` and `WallFacing` are the mapping helpers.

An archetype's `collisionBoxes` never reach the map. A boxed `Solid` blocks its whole footprint and a boxed
`Diagonal` its anchor tile, exactly as without boxes, for four reasons. The map is the tile-resolution model the
pathfinder, `is_walkable` and scatter tools read, and at that resolution a tile partly filled by a bench is not one
an agent can occupy. Edits rebake by footprint rects, and boxes may overhang their footprint, so a map derived from
boxes could fall out of step with those rebakes. Adding boxes then changes the physics shape only, so pathing and
every check built on the map keep their meaning. And `CanStep` already lets a body out of a blocked tile, so one
standing on a seat or in a footprint's empty strip still paths away.

`TileCollisionMap` is the storage, keyed by region and plane, never persisted. Reads outside storage answer
`Blocked`, so an unloaded region is a wall rather than a void, and an `Or` outside storage is a NO-OP.
`EnsureRegion` is the only allocator, so a footprint or a mirrored edge spilling into a region the document does
not have is dropped and that region stays blocked. `Get`, `Or`, `Clear`, `HasRegion`, `RemoveRegion`, `Regions`.

`TileCollision.IsBlocked` and `CanStep(map, x, z, plane, dir, agentSize = 1)` are the one movement primitive the
pathfinder and a tick mover share. A cardinal step needs no wall on the leaving edge, an unblocked target and no
wall on the entering edge. A diagonal additionally needs both corner bits clear and all four cardinal sub-steps
legal, the no-corner-cutting rule, and an NxN agent must pass on every footprint tile. `CanStep` deliberately
allows EGRESS from a `Blocked` tile, so an agent standing where the ground was blocked under it can walk out.

`TileCollision.CanStand(map, x, z, plane, agentSize = 1)` is whether an NxN agent anchored on its south-west tile
at (x, z) may STAND there: no tile of the footprint is `Blocked` (an unloaded region reads blocked, so it refuses
too) and no wall lies on an edge between two tiles of the footprint. For one tile it is exactly `!IsBlocked`. For a
size above 1, `CanStep` also requires `CanStand` at the destination, because the per-tile steps cross every internal
edge along the axis of travel but not the perpendicular ones, so a large body could otherwise straddle a fence and
walk along it. `FindPath` walks through `CanStep`, so every step of a size-above-1 route lands on a standable
footprint. Size 1 is unchanged.

## Pathing, raycast, prefabs

`TilePathfinder.FindPath(map, plane, start, goal, agentSize = 1, maxRadius = 64)` is a deterministic BFS over
the collision map by the rules of `CanStep` in the fixed direction order, bounded to a square window around the start,
so both heads replay identical paths. The search runs in C++. `maxRadius` must be 1..`MaxSearchRadius` (4096), each
window array being `(2r + 1)^2` entries. `TilePath` carries `Tiles` (the steps AFTER the start), `Reached` and
`End`. An unreachable goal yields the walk to the nearest reachable tile, nearest by SQUARED EUCLIDEAN distance
to the goal, then by BFS distance, then by scan order, and a start on a `Blocked` tile behaves like any other.
The window's near and exclusive far edges must fit signed 32-bit tile coordinates. A start and radius that would
cross that boundary throw instead of wrapping the search to the opposite extreme.
**Branch on `Reached`, never on `Tiles.Count`**: a partial walk and a reached one both carry steps.

`TilePathfinder.FindPathToAny(map, plane, start, goals, agentSize, maxRadius, scratch, out int goalIndex)` walks
to the NEAREST of a goal list in ONE search and names the winner through `goalIndex`. It answers what a `FindPath`
per goal answers, for the cost of one: the shortest walk wins, goals that tie on length fall to the LOWEST index
in the list, so the caller's own order is the tie rule, and each walk is the one that goal's own search would have
built, because a cell's parent is written once at first discovery and the discovery order does not depend on which
goal ends the search. It finishes the BFS level the first goal is found on, which is what makes that index tie
total. Both entry points run ONE expansion, so the step rules, the window bound and the direction order cannot
drift between them. The one difference from `FindPath` is that there is NO nearest-reachable fallback, since a
goal set has no single tile to measure nearness to: an empty list, and a list the window cannot reach, both answer
a not-reached empty path with a `goalIndex` of -1. `TileReach.TryNearest` is the caller it exists for.

`FindPath` takes an optional `TilePathfinderScratch` as its last argument. Without one it allocates the distances and
parents of the window per call, about 83 KB at radius 64, and borrows the queue and the step buffer of its thread for
a window up to the default radius. A scratch owns all of them across calls, about 163 KB at radius 64, so a caller that
paths on a tick allocates only the result: `new TilePathfinderScratch(64)` pre-sizes it, a bigger radius grows it once,
`Capacity` is the window it holds, and it is NOT thread safe, one per worker. A walk longer than the step buffer makes
the buffer grow and the search run a second time. A scratch-fed path is byte identical.

`TileRaycast.Pick(doc, plane, origin, direction, maxDistance = 2000f)` marches the lattice in XZ and returns the
first `TileHit(X, Z, Plane, Point, Distance)`, or null. The direction need not be normalised, a plane outside
the document throws as soon as the walk touches a tile, and world units are tiles times `TileWorldDocument.TileSize`
with z running the OTHER WAY from tile z, so the conversion goes through `TileWorldSpace` rather than a bare
divide. `HeightAt` reads its world position the same way.
The picker uses `TileGroundTriangles` for its cut, split and lattice positions. Document picking includes
underlay-bearing `NoDraw` tiles for editor inspection, while drawable ground descriptions and visible-surface
picking continue to exclude them.

`TileObjectPlacement` owns the anchor and yaw shared by the prop renderer, model picking and walk-surface queries. `AnchorPosition(doc, archetype, o)` is the centre of the rotated footprint at the document's ground height
there, so a mesh is authored centred on its own footprint with its base at y 0. `YawRadians(archetype, rotation)`
is `-(rotation * DegreesPerRotation + YawOffsetDegrees)` in radians, negative so rotation about +Y turns clockwise
seen from above with north up. `LocalToWorld(doc, archetype, o)` builds the model matrix at scale 1 from correctly
rounded sine and cosine in the .NET Y-rotation layout, then applies the anchor translation. The prop renderer uses
the same anchor and yaw through `TileObjectProps.AnchorPosition`, `YawRadians` and `DegreesPerRotation`, and turns
with the same sine and cosine.

The anchor height is ONE bilinear sample at the footprint centre, on purpose. A footprint wider than a tile on a
slope therefore sinks at its uphill corners and stands clear at its downhill ones. The highest lattice corner under
the footprint would stop the sinking and was rejected for what it floats. A one-tile prop on a slope would hang
above the ground by up to half the tile's rise: reeds on a river's sloped rim by tens of centimetres, a tree on a
2 m step by a full metre. A deck whose footprint spans a carved channel from rim to rim would rise by the whole
carve, walk surface with it, because the deck is authored against the centre sample. A piece that has to meet
sloped ground carries its own skirt or foundation below y 0.

`TileWorldInteriors(detached, catalogs, meshes)` implements the Primitives `IInteriorSource` seam.
`Collect(window)` returns simple rectangle volumes, source-wide encoding and issue strings, with structured
issues also on `LastIssues`. The cell size divides `TileSize`, at most 25 cm (`CellSizeFor`). Indoor columns
keep only their lowest contiguous run of retained indoor planes, never bridging an outdoor gap or a storey
excluded by a wall check. Roofs apply only if that run reaches the column's highest indoor plane.
`TileInteriorRoofSamples` uses `ClearanceSamples.Build(mesh, cellSize / 2f)`, not the clearance distance field.
The core clips the retained source mesh triangles to each field cell and takes their exact minimum height.
`CeilingY` is the fallback where no roof triangle intersects, including unreadable roofs and courtyards.
On the highest plane the fallback ceiling is the corner height plus `PlaneHeight`. Inner-edge and diagonal
boundary walls leave affected tiles uncut and report `interior.wall-inner-edge` or `interior.diagonal-wall`.
Unreadable roofs report `interior.roof-mesh`, and coarser vertical encoding reports `interior.step` at
collection. No world validation integration is implied ([#1473](https://github.com/APKiwiOrg/KhaozEngine/issues/1473)).

The optional walk-surface `acceptPoint` predicate is `Func<TileObject, Vector3, bool>`. Native hits reach it
from nearest to farthest until one is accepted. `include` runs once for an object, when its nearest candidate
is reached. If a filter edits the world, the remaining candidates are read again.

`TileWalkSurfaces` answers the walk surfaces two ways. `TryHeightAt(doc, catalogs, worldX, worldZ, plane, out
height)` takes world metres, as `HeightAt` does, and reports the HIGHEST surface covering the point on that plane,
edges inclusive, as the anchor height plus `Height`. It allocates nothing and does not consult the terrain, so a
surface buried under the ground is still reported and the caller takes the higher of the two.
`Raycast(doc, catalogs, plane, origin, direction, maxDistance, include?, acceptPoint?)` returns the nearest `TileHit` on a surface
TOP. Only a descending ray can land on one, the direction need not be normalised, the distance is world metres,
the maximum is inclusive, and the tile is the floor of the hit point in tile coordinates. The native height and ray
queries read the live document and catalogs on every call, so an edit shows up on the next frame. They use the
same placement as `TileObjectPlacement`, with quarter turns taken on exact axes so a point on a deck edge stays on it under
every rotation. The search covers every anchor that could reach the point, a radius built from the farthest rect
corner over the archetypes that carry a surface plus the largest footprint side, so it holds under any yaw offset.
A catalog without a surfaced archetype answers before touching a region. Only loaded regions are searched, an
object whose archetype the catalogs do not define is skipped, and a surface covers every body on its plane under
it, so anything meant to pass beneath a deck belongs on another plane.

`TileTriangulation` is the ONE tile triangulation, shared with the ground mesher in
`KhaozEngine.TileWorld.Render3D` so a click lands on the triangle that is drawn, and the raycast hits a SHAPED
tile at the surface that was actually drawn rather than at the plain pair. `SplitSwNe(h00, h10, h01, h11, shape,
rotation)` is the shared split choice: a `DiagonalHalf` overlay forces the diagonal, otherwise the one whose
corners differ least in height wins. `Triangulate(shape, rotation, splitSwNe, into)` is the shared shape
triangulation, writing up to `MaxTriangles` (4) `TileLatticeTriangle(A, B, C, Overlay)` records over the eight
`TileLatticePoint` lattice points (four corners plus four mid-edge points), two for a plain tile or a diagonal
half and four for a corner cut. `Local(point)` places a lattice point in tile-local 0..1 and `Ends(point, out
first, out second)` names the two corners a mid-edge point averages, a corner being its own pair so a caller maps
every point the same way. Every triangle comes back wound the SAME way (counter-clockwise on x and z), so a
pass that culls a face direction keeps or drops all of them together rather than half of them. Pass the shape
the tile actually draws with, so a shape whose overlay material is missing is passed as `Full`.

`TilePrefab` is a rect of tiles lifted out of a world (every layer, corner heights relative to the rect's SW
corner, objects and markers in prefab-relative coordinates) that can be stamped elsewhere with a rotation.
`TilePrefabFile.Save`/`Load` are its JSON form (base64 layers, indented for git, atomic replace).
`Load` requires native worlddata and returns independent, editable arrays and rows.
`Load` and hand-built `Place` share the size, plane-list and object/marker plane reasons in the
[refusal table](#refusals). `PrefabName` is the authored name, including an empty unnamed label.
`Load` also carries the file path in `SourceName`, while hand-built admission leaves it null. Empty,
malformed and unreadable files have no admitted prefab value, so `PrefabName` remains null.
File admission additionally checks positive plane counts and object/marker footprints. Serialized dense-layer
errors retain `LayerBase64Malformed` or `LayerByteCountMismatch`, while hand-built layer lengths use
`PrefabLayerCountMismatch`.

Prefab files are limited to 128 MiB, 256 planes and 16,777,216 corner samples per plane.
`PrefabFootprintTooLarge` carries `Width`, `Height`, `PrefabName`, `Actual` and `Limit`.

- `Extract(doc, catalogs, rect, planeFrom, planeCount, includeObjects, includeMarkers, name,
  includeDerivedHeights)` lifts it, stamping each object's UNROTATED `SizeX`/`SizeZ` so a rotation later needs no
  catalog. `includeDerivedHeights: false` omits unauthored higher-plane height lattices, so those planes derive
  from the destination ground after placement. Explicitly authored height layers remain in the prefab even when
  their values match the source derivation. The default is true for compatibility.
  Tile layers and captured height grids are limited to `Array.MaxLength` entries. A larger grid throws
  `ArgumentOutOfRangeException` for `rect`. A plane count larger than `Array.MaxLength` throws
  `ArgumentOutOfRangeException` for `planeCount`.
- `Rotate(prefab, rotation)` turns a copy, bumping overlay rotations with the tiles and re-basing every plane's
  heights by the shift that puts the rotated SW corner on plane 0 at height 0, so the inter-plane offsets
  survive, then re-trimming, so a rotated prefab is shaped exactly like a fresh `Extract` of the same content.
  A nonzero turn validates the prefab shape before transforming any layers. An unrepresentable grid throws
  `ArgumentOutOfRangeException` for `prefab`. An unrepresentable anchor reports
  `PrefabObjectOutsideBounds` or `PrefabMarkerOutsideBounds`.
- `Place(doc, prefab, x, z, plane, rotation)` checks the input shape and the turned copy, then checks the required
  tile regions, the base plane, the touched rect and the rows it will place. A refusal during these checks preserves
  the world's content. Missing regions at the far corner edges are skipped because the document
  extends the corresponding heights from the tile rect. The prefab's SW corner lands at the destination height.
  Object ids advance through the placed rows. An occupied id gives `ObjectIdDuplicate` and moves the allocator
  past it, as `AddObject` does, so a retry gets on. An occupied `long.MaxValue` leaves the allocator where it is,
  and a retry meets the same refusal. Using a free `long.MaxValue` gives `OverflowException`.
  Markers replace loaded markers with the same name. The result is the touched area for a collision rebake.
  After these checks only a resource of the process can still fail, such as memory. A direct stamp then keeps
  the part that it has written, so load the world again or stamp through the editor. There a stamp is part of
  a step, through `TileEditOps.PlacePrefab` or inside a command of the game, and the step takes all of it back.
  A translated anchor outside the signed coordinate range reports `PrefabObjectOutsideBounds` or
  `PrefabMarkerOutsideBounds`. Objects and markers above the world's plane count skip destination checks.

The anchor refusals carry its relative `Tile`, `Width` and `Height` as supplied by the file, just before
the failing turn, or after rotation and before translation for a stamp. `SourceName` is present for
file admission.

A stamp is ADDITIVE per layer: a null layer is skipped rather than zeroed, so pre-existing overlays or settings
under the stamp survive it. Clear the rect first if you want a replace.

## Ground triangles and water bodies

The ground the renderer draws and the water it lays over that ground are decided here, GPU-free, so a server, a
physics bake or a test reads the same surface as `KhaozEngine.TileWorld.Render3D` without a renderer.

`TileGroundTriangles` is the full-detail ground triangle rule, and the ground mesher draws exactly its triangles.
None of its members takes catalogs.

- `IsDrawable(doc, worldX, worldZ, plane)` is true when the tile has an underlay and is not marked
  `TileSettings.NoDraw`. Every drawability check in the render package, the water rule and the visible-surface
  pick included, calls it.
- `TryDescribe(doc, worldX, worldZ, plane, out cell, triangles)` writes the tile's triangles in
  `TileTriangulation.Triangulate` order into a span of at least `TileTriangulation.MaxTriangles`, and returns false
  with nothing written for a tile that does not draw. The `TileGroundCell(Cut, Rotation, SplitSwNe, TriangleCount)`
  it hands back carries the cut shape, which is the authored overlay shape when the overlay id is not 0 and `Full`
  otherwise, and the split, which always comes from the authored shape. An overlay id the catalogs do not define
  still cuts the tile, because the renderer paints that cut with its missing-material slot.
- `LatticePosition(doc, worldX, worldZ, plane, point, originX, originZ)` places one `TileLatticePoint` relative to a
  tile corner. A corner is taken as it stands and a mid-edge point is the midpoint of its two corners, so every copy
  of a shared corner is bit-identical across tiles and regions.
- `TileGroundHeight.TrySample(doc, worldX, worldZ, plane, out height)` samples those triangles at a world position
  in metres and returns false where the tile draws no ground. `TileWorldDocument.HeightAt` supplies bilinear
  lattice heights for callers such as prop placement and presentation over undrawn tiles.
- `Build(doc, region, plane)` returns a `TileGroundMesh` of one region-plane: `Region`, `Plane`, region-local
  `Positions` with three fresh points per triangle, and `Indices` running 0, 1, 2 and on. A region-plane with no
  drawable tile has both arrays empty. Tiles marked `FeatherOverlay` draw smaller triangles in the mesher, on this
  same surface.

`TileWaterBodies` is the water body rule. `IsWater(doc, catalogs, worldX, worldZ, plane)` is true for a drawable
tile whose UNDERLAY material has `GroundMaterialKind.Water`. An overlay in a water material is never water.
`Collect(doc, catalogs, region, plane)` returns the region-plane's `TileWaterBody(Rects, SurfaceY)` list: the water
tiles grouped into 4-connected bodies clipped to the region, each cut into disjoint world tile rects, with its still
surface `SurfaceDropMetres` (2 cm) under the highest corner the body touches. `Components(mask)` and
`Rectangles(mask)` are the body search and the greedy row-run rectangle cut on their own. The order of bodies and
rects is a pure function of the document. `TileWaterPlanes` in the render package turns these bodies into
`WaterPlane` requests.
