# Native tile world reads

Status: production file reads and saves use native versions. Public queries in the comparison tables still run in C#.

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
| Storage of the document | The layers of a region. With a native version also packed rows of the objects and markers, which stay C# objects in the document | Saves hold a version while the native planner prepares its files |
| Load, save and edit | Native readers load worlds, regions, prefabs and catalogs. The native save planner and publisher write worlds and prefabs | C# owns the editing session and acknowledges committed receipts |

C# owns edit steps, undo records and changes to individual objects, markers, regions and foliage layers.
Bulk computation over many tiles belongs in C++, with the C# document applying the resulting blocks and placements.
If C++ needs an individual edit operation, move that operation there and remove its C# implementation.

The comparison tests hold each answer against C#, down to the bits of a float. The few cases with another outcome are
in the [TileWorld README](../../KhaozEngine.TileWorld/README.md#compared-products), for example a rebake that is refused.

## Why public functions stay in C#

A native read needs a native version of the document. The document counts the time of each change, on the region or on the
part of the world that changed. So opening a read compares two times, and after a change it
[hands over what changed](../../KhaozEngine.TileWorld/README.md#what-a-hand-over-sends). A version takes shares of the
layers and copies none of them.

| Opening a read of the whole document | 30 regions, Linux | 30 regions, Windows | 700 regions, Linux | 700 regions, Windows |
|---|---|---|---|---|
| Nothing changed | 0.06 us | 0.05 us | 0.05 us | 0.05 us |
| One tile changed | 7 us | 17 us | 22 us | 33 us |
| One object changed | 17 us | 33 us | 20 us | 34 us |
| One catalog field changed | 0.26 ms | 0.50 ms | 0.27 ms | 0.51 ms |
| First read after a load | 0.5 ms | 0.8 ms | 2.0 ms | 3.7 ms |

A changed catalog is packed and compared as a whole, so its cost follows the size of the catalog and not that of the
world. Foliage is a part of its own, so a large raster costs time only after an edit of a foliage layer.

A public function that asks for one height stays in C#, over the native memory of the layers, because a call into native
code costs more than the read of one value. Loops over many tiles belong in one native call or in a region table.

These numbers are medians of five processes on hosted runners with four logical processors, taken on 28 December 2026 at
`515955805`. The world with 30 regions has 224 objects in each, the one with 700 regions has 16.

## What the queries cost

| Query, per call | C# | Native, version held |
|---|---|---|
| Corner height | 16 ns | 202 ns |
| Bilinear height | 68 ns | 247 ns |
| Drawn ground height | 285 ns | 338 ns |
| Walk height | 1.6 us | 2.4 us |
| Whether a tile is drawn | 21 ns | 191 ns |
| Placement of an object | 127 ns | 507 ns |
| Ground mesh of a region | 1.1 ms | 551 us |
| Water of a region | 134 us | 102 us |
| Bake of all collision | 3.1 ms | 1.7 ms |
| Rebake after an edit of one tile | 15 us | 172 us |
| One step | 59 ns | 269 ns |
| Path, near | 4.0 us | 7.0 us |
| Path, far | 666 us | 1.2 ms |
| Ground ray | 5.1 us | 2.6 us |
| Walk ray | 12 us | 14 us |
| Clearance check | 4.0 ms | 3.9 ms |

"Version held" is a call on a version that is already open. Opening one comes on top, with the cost above. Steps and paths
read a native collision map instead, which is cheap to open.

The numbers of this table and of the region tables are of the world with 30 regions, taken once on 25 December 2026 at
`f5df699d3` on a busy Apple M2 Max. Objects and markers have moved to packed rows since. They show the size of a cost and
are no limit.

The ground of `KhaozEngine.TileWorld.Render3D` takes a lease on the scene thread for each region and plane that it
builds, so a region that crosses the border pays this there:

| Ground capture on the scene thread | Cost |
|---|---|
| First capture of a world | 54 us |
| World unchanged | 28 us |
| After an edit of one tile | 28 us |
| After a region arrived | 29 us |
| Of each, the scan for the material ids of the region | 25 us |

The lease itself is under 1 us. The capture before it copied nine regions, which shares their layers and cost 3 us.
These are the smallest of 15 rounds in a world of nine regions, with tiered compilation off, on an Apple M2 Max on
30 December 2026.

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
- **A region that lacks a plane of the world refuses the whole read.** Only code that raises `PlaneCount` after the
  regions exist can make one. The refusal names the region. C# may still answer there, except for the ground of a view,
  which has no managed mesher and passes the refusal on.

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

The document and its native versions share the layers until the document writes one, and then only that layer exists twice.
The world with 30 regions has 1.4 MB of layers. The first version adds 0.3 MB of packed rows for its objects and markers
and 0.1 MB in C#. With 700 regions it is 11.5 MB of layers, 0.5 MB of rows and 0.3 MB in C#. The document keeps the
packed rows of a region until an object or a marker in it changes. The header, foliage and catalog that a version holds
are not in these numbers.

Versions share the blocks that did not change. So an older lease that is still held keeps its own list of blocks and
those that have been replaced since. The [TileWorld README](../../KhaozEngine.TileWorld/README.md#renderer-lease) says
which ones that are. The cache of tables has no limit of its own.

## What comes next

Each family of public queries can switch to native code, one by one, where it is measured to be at least as fast in the
place that calls it.
