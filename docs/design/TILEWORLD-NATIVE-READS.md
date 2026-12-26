# Native tile world reads

Status: implemented and tested. Only tests use it. The layers of a document are in native memory, and a read after a
change publishes only what changed. The next step is to switch public queries, where native is as fast.

`khaoz_native` can answer what a tile world derives from its document: heights, drawn ground, placement, collision,
movement, paths, rays, clearance and water. It can also build the tables from which a renderer draws a region. This
document says why the public functions still answer in C#, what a native read costs, and why the tables look as they do.
The rules for a caller are in [`native/README.md`](../../native/README.md#tile-region-read-interface-v1), the C# side is
in the [TileWorld README](../../KhaozEngine.TileWorld/README.md).

## What is native

| Part | Native | Caller today |
|---|---|---|
| Queries of one tile, one step, one path, one ray | Yes | Comparison tests |
| Ground mesh, water, bake, rebake, clearance check | Yes | Comparison tests |
| Ten tables of a region, the world description, the interiors of the world and an indoor fill (`tiles_read.hpp`) | Yes | Native tests. The native renderer will read them |
| Storage of the document | The layers of a region. Regions, objects and markers are C# objects | Every document |
| Load, save and edit | C#. Native readers exist for `world.json`, regions and catalogs, native writers for `world.json`, regions and prefabs. A writer gives the bytes of a file, for a region also their hash, and opens none | Tests call the native ones |

The comparison tests hold each answer against C#, down to the bits of a float. The few cases with another outcome are
in the [TileWorld README](../../KhaozEngine.TileWorld/README.md#compared-products), for example a rebake that is refused.

## Why public functions stay in C#

A native read needs a native copy of the document. The copy shares the layers, but a game writes them directly, and
regions, objects and markers are C# objects. So each new read compares the whole world with the last copy, and after a
change it [publishes what changed](../../KhaozEngine.TileWorld/README.md#what-a-publication-sends).

| Opening a read of the whole document | Time | Allocated in C# |
|---|---|---|
| Nothing changed | 43 us | nothing |
| One corner changed | 0.6 ms | 0.4 MB |
| One corner changed, in a world with the largest foliage raster | 3.7 ms | 0.4 MB |
| One region loaded | 0.6 ms | 0.4 MB |
| One region unloaded | 0.16 ms | 23 KB |
| First read of a document | 18 ms | 14 MB |

The header goes with each patch, and it holds the density of every foliage layer. That is why a large raster costs time
even when nobody touched it. Placing an object changes the header, because the next object id is in it. Beside the
largest raster, which has 16 million samples, that takes about 5 ms and allocates 34 MB.

A public function that asks for one height would pay the comparison for every call. Reads of a single tile stay in C#
anyway, over the native memory of the layers, because a call into native code costs more than the read of one value.
Loops over many tiles belong in one native call or in a region table.

## What the queries cost

| Query, per call | C# | Native, read held | Native, whole call |
|---|---|---|---|
| Corner height | 16 ns | 202 ns | 42 us |
| Bilinear height | 68 ns | 247 ns | 42 us |
| Drawn ground height | 285 ns | 338 ns | 43 us |
| Walk height | 1.6 us | 2.4 us | 46 us |
| Whether a tile is drawn | 21 ns | 191 ns | 42 us |
| Placement of an object | 127 ns | 507 ns | 44 us |
| Ground mesh of a region | 1.1 ms | 551 us | 598 us |
| Water of a region | 134 us | 102 us | 145 us |
| Bake of all collision | 3.1 ms | 1.7 ms | 1.8 ms |
| Rebake after an edit of one tile | 15 us | 172 us | 1.0 ms |
| One step | 59 ns | 269 ns | 232 ns |
| Path, near | 4.0 us | 7.0 us | 7.1 us |
| Path, far | 666 us | 1.2 ms | 1.2 ms |
| Ground ray | 5.1 us | 2.6 us | 45 us |
| Walk ray | 12 us | 14 us | 57 us |
| Clearance check | 4.0 ms | 3.9 ms | 22 ms |

"Read held" is a call on a copy that is already open. The whole call opens it as well. For the rebake that is a new
copy after the edit, and for the clearance check the first copy of a fresh document. Steps and paths read a native
collision map, which is cheap to open. The whole call of a short query is timed on every eighth question only, so for a
step it can come out below the call with the read held.

All numbers in this document are of one generated world with 30 regions, taken once on 25 December 2026 at `f5df699d3` on
a busy Apple M2 Max. They show the size of a cost and are no limit.

## Region tables

A renderer asks for the tables of one region and plane by a bit mask.

- **A generation is a version number and not a counter of rebuilds.** The generation of a table is the version of the
  newest change among the blocks that its rows rest on. In one document, equal generations of the same table of a region
  and plane mean equal rows. A new generation does not promise other rows, because an edit can touch a block without
  changing a row.
- **The list of inputs is one function** for the generation and for the check of a request, and Reach takes the regions
  that it searches from it. It is a bound for the other builders, which read the ground through kernels of their own.
  So a kernel that looks further needs a longer list. A test compares the rows and generations of many versions.
- **A wide object makes the list long.** Walk, Reach and Objects follow the regions around the requested one while the
  request is [near](../../native/README.md#generations): not too far from zero, a tile size, footprints and decks within
  the bound, and every object in its own region. Otherwise they follow all regions, and any change of a region then means
  a new build. One large archetype in the catalog is enough for that, whether it is placed or not. An object that stands
  outside its region does it to Reach everywhere, and to Walk and Objects only in the region that stores it.
- **Ground cover is one batch for a region and all its planes.** Layers of different planes can alternate in the
  document, and the C# view draws them as one batch in that order. So the plane of a request does not matter. There are
  two tables, with smooth and with flat normals, because a view chooses.
- **An edit of any foliage layer makes every batch new,** because the settings are one block. The new generations cost
  next to nothing. The batches cost what their plants cost.
- **The interiors are one product for the whole world.** A room can go over regions, and the height encoding of the
  renderer needs all rooms. So any edit of a region gives a new product, and a reader compares its tables before it
  builds more from them.
- **One bad foliage layer refuses the batches of the whole world.** C# throws at the first bad layer and then has no
  cover either. All other tables still answer, as long as the same request does not ask for cover.
- **Reads share a build when they ask one cache for the same table of the same version.** The second one waits, and no
  lock is held during the build. It gets the same table or the status of the failed build. A failure is not kept, so the
  next read builds again. Reads of two versions do not wait for each other. Both can build a table of the same
  generation, and the cache keeps one of them.
- **`retire` lets go of the named tables of one region and plane.** Handles keep their rows. A build that is under way
  when it is retired returns its result and does not store it, but the same read can still build its next table and store
  that one. So a renderer first lets the reads of a region end and then retires it, on each plane. Cover needs one call
  for the region. Materials and Archetypes belong to all regions, so it keeps those bits until the world goes. The world
  description and the interiors have no bit.
- **A value that C# would throw on refuses the whole read.** An array that is too short or an empty object slot can only
  come from code that writes into the document directly. The refusal names the region, and C# may still answer there.

What the tables cost, in one region and plane. Materials, Archetypes, the description and the interiors belong to the
whole world. "Built" is the builder alone. The first read of a version also proves it once, and it stores the table.
"Read again" is a whole call for a table in the cache.

| Table | Built | Read again |
|---|---|---|
| Height | 127 us | 709 ns |
| Ground | 604 us | 542 ns |
| Materials | 1.3 us | 375 ns |
| Water | 96 us | 584 ns |
| Walk | 10 us | 542 ns |
| Reach | 35 us | 542 ns |
| Objects | 51 us | 542 ns |
| Archetypes | 37 us | 375 ns |
| Ground cover, smooth, 3,598 plants | 2.2 ms | 625 ns |
| Ground cover, flat | 1.5 ms | 708 ns |
| Interiors of the world, 394 roofs and no room | 0.7 ms | 416 ns |
| Indoor fill of 4,096 tiles | 0.3 ms | not kept |
| World description | 417 ns | |

## Memory

The native copy holds the rows of all loaded regions. In the measured world the layers are 1.4 MB. The document and the
copy share them until the document writes one, and then only that layer exists twice. The other rows are 0.8 MB as bytes,
without header, catalog and canonical text. What the native blocks take in memory is not measured. The C# side keeps an
image to compare with. It shares the same layers and copies the objects, the markers and their tags. It also keeps the
bytes of the header, with the density of all foliage layers.

Versions share the blocks that did not change. So an older lease that is still held keeps its own list of blocks and
those that have been replaced since. The [TileWorld README](../../KhaozEngine.TileWorld/README.md#renderer-lease) says
which ones that are. The cache of tables has no limit of its own.

## What comes next

Each family of public queries can switch to native code, one by one, where it is measured to be at least as fast in the
place that calls it.
