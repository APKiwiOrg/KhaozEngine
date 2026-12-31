# Native tile world reads

The C# document owns authored edits. The native worlddata library computes the results that callers derive from it.
Short queries use the tiles ABI. Render builds use the native producers and the internal region reader. See the
[TileWorld README](../../KhaozEngine.TileWorld/README.md) for public use and the
[native reference](../../native/README.md#tile-region-read-interface-v1) for the region reader contract.

## What is native

| Caller | What C++ computes |
| --- | --- |
| Collision and netcode | Collision flags for a bake or rebake. Stand, step, path and reach answers on the live collision map. |
| Document and editor queries | Corner, interpolated and walk heights. Ground and walk rays, placed collision boxes, water bodies and rectangles, and clearance findings. |
| Tile world renderer | Ground meshes, supported batches of ground cover and the interior cut. The picker tests terrain, water and model bounds against the ray. |
| World map and physics | Terrain and water samples for the world map. The ordered collider rows, bounds, hash and captured ground for physics. |
| File loads and saves | Native readers load world, region, prefab and catalog data. Native code computes world and catalog identities and plans and writes world and prefab saves. The C# session applies committed save receipts. |

An object pick or clearance check holds the document as it was when the call began, including across calls to
game-supplied bounds or mesh sources. Edits made by those sources apply to a later call. A filtered walk ray can
refresh its candidate list when a filter edits the document. The world map holds terrain and water from the time
its source was created. Its object footprints and markers still come from the document.

## What a read costs to open

The first document read hands over the loaded world. After an edit the next read uses change clocks to send just the
changed parts, changed or departed regions and any changed catalog selection. A version takes shares of tile layers.
The next write to a shared layer copies only that layer. Versions also share unchanged packed object and marker rows.
See [what a hand-over sends](../../KhaozEngine.TileWorld/README.md#what-a-hand-over-sends).

Short queries such as corner heights retain a native query view. On an unchanged document with a matching catalog
selection, they reuse its pointer without taking the hand-over lock or looking up a native lease for each call. The
first read that needs a new view takes the lock. If the catalog selection has changed, the hand-over compares its
values and packs a replacement as a whole when needed. Foliage has its own block, so an edit elsewhere does not send
its raster data again. Use a batch when the caller needs a rectangle of heights.

| Question on an unchanged world | 36 loaded regions | 4,096 loaded regions |
| --- | --- | --- |
| Interpolated height | 0.08 to 0.26 us | 0.08 to 0.26 us |
| Height for a body, with walk surfaces | 0.11 to 0.32 us | 0.13 to 0.34 us |
| World and catalog hash after an edit | 0.19 to 0.31 ms | 2.3 to 3.7 ms |

| Pick | 9 regions in play | 225 regions in play |
| --- | --- | --- |
| Tile under the cursor | 8.7 to 13.3 us | 9.2 to 14.0 us |
| Objects within 64 m | 10.8 to 15.1 us | 11.2 to 15.3 us |
| Reach of the camera | 6.3 to 9.6 us | 6.5 to 9.8 us |

Each range holds the medians of five hosted Linux x64 machines, taken on 31 December 2026 at `58cd569ab0`. The
heights include the call from C#. They show the size of a cost and are no limit.

The live collision map uses a separate read path. Native movement, path and reach calls hold its region table for the
call and read the existing flag blocks. One writer can update flags while readers use the table, so a search may see
flags from several edits.

The view takes a [lease](../../KhaozEngine.TileWorld/README.md#renderer-lease) for a native ground build before
it goes to a worker. The save planner also holds a version while it prepares the files. Old leases retain the blocks
they still refer to, including regions that were unloaded or removed. Release a lease when the work that uses it
has finished.

## Region tables

A native reader requests tables by a bit mask. Height, Ground, Walk, Reach, Water and Objects describe a region
and plane. Cover and CoverFlat describe a region. Materials and Archetypes describe the catalog. Ground and
cover producers use this interface. The interior producer reads a separate world-wide product. The native reader
also exposes an indoor fill on a held version.

- A table's generation is the newest change of the blocks it depends on. Compare generations for the same table,
  document, region and plane. Equal generations mean equal rows. An edit can change a generation without changing a row.
- The generation and request check use the same list of inputs. Reach also searches the regions on that list. Other
  builders use their own kernels, which must stay within that bound. Extend the input list when a kernel looks farther.
- Walk, Reach and Objects use the surrounding regions when the request is
  [near](../../native/README.md#generations). Far coordinates, an oversized archetype footprint or a long deck can make
  them depend on every region. Even an unused archetype can widen that bound. An object anchored outside its storage
  region widens Reach everywhere and widens Walk and Objects for the region that stores it.
- The cover tables each hold a batch for all planes of a region, in foliage layer order. The view chooses smooth or
  flat normals. All batches depend on the foliage block, so editing a layer changes every cover generation. A setting
  the native cover builder cannot handle refuses cover for the whole world. A request without a cover bit can still
  read other tables.
- Interiors span regions and use one height encoding for the world. Their generation follows every region. Materials
  and Archetypes are catalog-wide. The world description has its own product.
- A region request checks the version, lineage, catalog binding and all inputs of the requested tables before it
  looks in the cache. An unreadable region refuses the whole request and identifies that region. Set the document
  plane count before adding regions. Public document queries also report a region plane-count mismatch.
- Reads on the same cache share a running build of the same table and version. The build runs outside the cache lock.
  Waiters get the same table or failure status. Failed builds can be retried. Builds from different versions do not
  wait for each other, and equal generations can share the cached product.
- The cache has no size limit of its own. `retire` drops its references to the requested tables, and held results
  keep their rows. Retire a region after its reads finish. A build already running returns its rows without putting
  them back, but an unfinished read can still start and cache its next table. Retire each plane for region-plane
  tables and any plane for cover. The catalog-wide bits affect every region. The world description and interiors
  have no region mask bit.

## What C# still calculates

- Drawn ground triangles and heights used by movement, including ground mesh rebuilds from a captured lattice.
- Plant placement for detached samples and inputs that the native cover producer cannot serve.
- Checks for catalogs, layers and prefabs created or edited in memory.
- Argument checks and game-supplied filters around native calls.
- Small helpers such as coordinate conversions, direction offsets and direct reads of individual layer values, where a
  native call costs more than the local operation.

Movement water and support, server and client simulation rules, editing and undo, the renderer's water proof, and
the tile view with its observer fill and build queue stay in C#.

When a rule exists on both sides, change both in the same commit. `TileCellsParityTests`, `TileDrawnParityTests`
and `TileMeshParityTests` compare the ground rules. `TileCoverNativeTests` compares native and managed cover.
`TileFormatParityTests` and `TilePrefabAdmissionTests` cover catalog and prefab admission.
`TilePlacementParityTests` checks placement. `TileProductCheckpointTests` checks that old reads keep their
answers across edits and saves. The native `test_tiles_contract.cpp` checks region table rows and generations.
