# Native tile world reads

Status: implemented and tested. Only tests use it. The layers of a document are in native memory. The next step is to
publish only what changed.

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
| Load, save and edit | C#. Native readers and writers of the files exist | Comparison tests call the native ones |

The comparison tests hold each answer against C#, down to the bits of a float. The few cases with another outcome are
in the [TileWorld README](../../KhaozEngine.TileWorld/README.md#compared-products), for example a rebake that is refused.

## Why public functions stay in C#

A native read needs a native copy of the document. The layers are in native memory, but a game writes them directly, and
the copy does not share them yet. So each new read compares the whole world with the last copy, and after any change it
copies the whole world again.

| Opening a read of the whole document | Time | Allocated in C# |
|---|---|---|
| Nothing changed | 115 us | nothing |
| One corner changed | 37 ms | 24 MB |
| First read of a document | 25 ms | 24 MB |

A public function that asks for one height would pay the comparison for every call. That is why nothing is switched
before a read copies only what changed.

Reads of a single tile stay in C# after that too, over the native memory of the layers. A call into native code costs
more than the read of one value. Loops over many tiles belong in one native call or in a region table.

## What the queries cost

| Query, per call | C# | Native, read held | Native, whole call |
|---|---|---|---|
| Corner height | 18 ns | 203 ns | 123 us |
| Bilinear height | 69 ns | 248 ns | 116 us |
| Drawn ground height | 290 ns | 339 ns | 111 us |
| Walk height | 1.6 us | 2.4 us | 114 us |
| Whether a tile is drawn | 21 ns | 193 ns | 112 us |
| Placement of an object | 128 ns | 522 ns | 112 us |
| Ground mesh of a region | 1.1 ms | 557 us | 688 us |
| Water of a region | 136 us | 101 us | 214 us |
| Bake of all collision | 8.6 ms | 1.9 ms | 2.0 ms |
| Rebake after an edit of one tile | 53 us | 198 us | 34 ms |
| One step | 66 ns | 272 ns | 284 ns |
| Path, near | 4.2 us | 7.7 us | 8.2 us |
| Path, far | 668 us | 1.1 ms | 1.1 ms |
| Ground ray | 5.4 us | 2.7 us | 120 us |
| Walk ray | 12 us | 15 us | 126 us |
| Clearance check | 4.1 ms | 3.9 ms | 28 ms |

"Read held" is a call on a copy that is already open. The whole call opens it as well. For the rebake that is a new
copy after the edit, and for the clearance check the first copy of a fresh document. Steps and paths read a native
collision map, which is cheap to open.

All numbers in this document are of one generated world with 30 regions, taken once on 25 December 2026 at `1b1ab6486`
on a busy Apple M2 Max, those of cover, interiors and the fill at `eaef38de3`. They show the size of a cost and are no
limit. The layers were C# arrays then. Over native memory the bake of all collision takes 3.1 ms in C#, the rebake after an
edit of one tile 13 us, and a copy after an edit allocates 20 MB (`8ee01a8a9`, the same world and day).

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
| Height | 130 us | 708 ns |
| Ground | 628 us | 584 ns |
| Materials | 1.2 us | 375 ns |
| Water | 95 us | 458 ns |
| Walk | 10 us | 541 ns |
| Reach | 36 us | 584 ns |
| Objects | 52 us | 541 ns |
| Archetypes | 36 us | 417 ns |
| Ground cover, smooth, 3,598 plants | 2.1 ms | 0.7 us |
| Ground cover, flat | 1.5 ms | 0.6 us |
| Interiors of the world, 394 roofs and no room | 0.7 ms | 0.4 us |
| Indoor fill of 4,096 tiles | 0.3 ms | not kept |
| World description | 333 ns | |

## Memory

The native copy holds the rows of all loaded regions. Sent as bytes they are 2.1 MB in the measured world, without
header, catalog and canonical text. What the native blocks take in memory is not measured. The C# side keeps an image to
compare with: the encoded rows, a decoded copy and, where it can be written, the canonical text.

Versions share the blocks that did not change. So an older lease that is still held keeps its own list of blocks and
those that have been replaced since. The [TileWorld README](../../KhaozEngine.TileWorld/README.md#renderer-lease) says
which ones that are. The cache of tables has no limit of its own.

## What comes next

Publishing only what changed. The copy then shares the layers of the document, and a region that did not change is not
sent again. The [TileWorld README](../../KhaozEngine.TileWorld/README.md#layers) says how a layer is shared. Each family
of public queries can switch after that, one by one, where it is measured to be at least as fast in the place that calls
it.
