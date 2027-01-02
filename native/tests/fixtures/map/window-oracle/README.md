# Window oracle

The narrow answer comes from the normal scene acquisition. The whole answer walks the pinned storage
directory and index to hold every patch and merges every resource owner before resolving. The two
answers use the same final surface search for the requested window. The whole path raises the
selection, traversal and preparation allowances. It retains the same product for water dependency
windows and uses complete geometry to prepare the foliage chunks selected for the original window.

| Answer | Rows compared |
|---|---|
| Scene status | Complete or the reported refusal. Narrow capacity refusals have their own count and appear in diagnostics |
| Surface records | Final held records and their poses, in search order |
| Ground and walls | Canonical triangles that the final view exposes. Ground acquired only as a dependency does not draw |
| Links | Matched link records with an opening, a portal interval or owned geometry touching the physical window |
| Paint | Rendered mesh parts first. When they differ, clip ground triangles to the exact window. Compare covered area by material and sample both blend and height on a grid |
| Rooms and roofs | Point queries at the bounds, one float inward, and the midpoint on both axes, at five heights. Roof rows belong to placements in the draw rectangle |
| Linked roofs | Whether a roof hides for somebody inside, at the edge of and beside each of its rooms, halfway up the room and at three heights around the height of its link. The room can lie in another window than the roof |
| Placements, lights and markers | Ordered answers whose resolved positions lie in the draw rectangle. Seats include the selected support and resolved pose |
| Water | Visible cells, their regions and exact triangles |
| Paint floors of the map | The material of every ground face that lies under a raw paint cell |
| Foliage | Prepared chunks and their ordered plants, including their position, support, rank and transform |

Each complete answer must resolve the patches, surfaces and records named by its returned records.
A footprint's space and opening references name records. Its lattice names a surface frame and a
slot origin. Its lower and upper surfaces and bound patches are needed only for cells that
touch the physical window, including a shared edge. The check walks posed cells and bound patch
corners from the complete map. A room's parent and alias name records. Its wall, portal and link
lists describe incidence rather than additional records that the room acquires.
The check also acquires the same window for each requested surface role alone. The filtered records
must appear in the combined answer with the same anchors, poses, payloads and resolved dependencies.
These checks run on both acquisition paths before the product comparison.

Before comparing the two final views, check independently which raw wall strips, links, room
rings, footprint cells and opening cells cross the physical window. Chains take their points from the referenced floor with
its pose applied. A link's openings, portals or geometry owners give it a position. Two portals
outside a window give no position between them by themselves. Both posed edges of a seam can carry a
stair. A posed room ring can also carry one. The opt-in
`--test-suite=map_window_oracle_map_ring_stair` requires and counts a standalone stair carried
only by its ring. Its shared omission is tracked in #2605.

A wall or stairs belong to every window that their lines touch, whatever floor stores them and whatever lies under them.
The seven opt-in format 9 windows ask for that where the window reads no patch of the record (#2585), and all seven are
red today. A window of format 9 finds such a wall only when it also reaches the ground of the patch that stores it. Format 10
stores the real position and brings every one of them that any ground touches. It still misses the wall over no ground.

| Map in `solid/` | What lies under the wall or the stairs |
|---|---|
| `seed-unseen-strip.json`, `seed-neither.json` | Ground of a still floor. The corners of its lines belong to two moved floors |
| `seed-unread-moved-wall.json` | Nothing |
| `wall-beside-ground.json` | Nothing. Ground of a still floor ends where the wall starts |
| `wall-over-other-floor.json` | Ground of a still floor, along the whole wall |
| `wall-over-storing-floor.json` | Ground of the floor that stores the wall, in another patch than the one that stores it |
| `stairs-over-other-floor.json` | Ground of a still floor, along the whole line that carries the stairs |
| `wall-over-floor-of-lines.json` | Ground of the floor of its lines. Every window finds this wall, so the ordinary run asks for it |

Only the floor of the lines counts as the wall's own. Ground of the floor that stores the wall does not bring it, because
the window then reads that floor's patch under the wall and not the one far away with the record.

From the CTest build directory, run the C++ cases with
`./src/worlddata/khaoz_native_map_seed_tests --test-suite=map_window_oracle_unread_walls`.
From the repository root, run the C# cases with
`KE_NATIVE_TESTS=1 KE_MAP_WINDOW_ORACLE_UNREAD_WALLS=1 dotnet test KhaozEngine.WorldData.Tests -c Release --no-build --filter FullyQualifiedName~ItAcquiresUnreadWallsInTheWindow`.

The family sweep requires at least five physical wall comparisons each
for the far-wall, far-strip and plants families, and at least five link comparisons for portal-link.
The crossed-floor family requires wall and stair comparisons. It includes a moved floor whose
slot crosses the window while its ground sits beside it, and whose wall or stair uses a line
from another moved floor. The stair and wall cases at that boundary also run in the directed suite.
The crossed-floor sweep and mixes containing it can count one #2585 omission in a window when both answers lack a wall or
stairs that the map itself stores, the narrow view never read the patch of the record, and no record in a read patch names
that floor. Two groups are counted apart. "Wall over no ground" has no floor or ceiling cell at its real box. A longer sweep
accepts it. "Wall or stairs of the map at ground of another floor only" has such a cell, and none of the floor of its lines.
No made map gives it, so every sweep asks for zero and only the saved maps in `solid/` show it. A wall with a cell of the
floor of its lines stays red, and so do stairs over no ground. What a placed building loses is red in a group
of its own, because a window finds a building by the box around its floors, rooms, objects and lights, and not by its
lines (#2603). The other answer checks still apply to that window.

`--test-suite=map_window_oracle_long_fractions` has the only far rings and grids on cells with a long fraction, such as
0.33333333 m or five nanometres. The edge of such a patch can lie less than 0.1 mm beside a multiple of 128 m, and the
quotient of that edge and the cell size then has more digits than an exact number holds. The family sweep and the mixes
make no such cells. Four windows at each such edge have
borders 0.0000001 m beside the multiple.
A refusal that both answers share is a fault there, with two exceptions. The windows of its three grids also ask for a
border at the float next to zero. No exact number holds a border closer to zero than 2^-62 m, so both answers have to
refuse exactly those windows. Six windows ask only for the rooms over cells of five nanometres, which neither side can prepare.
No other suite asks for a border next to zero on a grid. The grids of the family sweep and of the
mixes take borders 0.0625 m and 0.125 m beside zero, and the sweep requires that every window of a grid is compared.

Run a crossed-floor-only range with `KE_MAP_WINDOW_ORACLE_KIND=crossed-floors` and
`KE_MAP_WINDOW_ORACLE_FAMILY_INDEXED=1`. The first seed and count then index maps within
that family. `KE_MAP_WINDOW_ORACLE_MIN_COMPARED_WINDOWS` sets a floor on successful comparisons.
Each family reports matching refusals by reason and their share of the windows. Matching
missing, invalid or corrupt answers fail the comparison.

What both answers refuse isn't compared, so it never counts as equal. It is counted with its reason, and the other answers of
the window are still compared. A named case accepts no such refusal, unless it asks for exactly that one. The ordinary sweeps
ask for the exact number of windows of each refusal, which is none for the single families. A window whose plant chunks are
refused for several reasons counts once for each of them. A chunk inside the draw box that the window does not plan is a
fault, also when the whole map refuses it.

| Refused by both | Why a valid map gives it |
|---|---|
| Plants `Ambiguous` | Two floors of the same height lie over each other, so no one floor carries the plant. A mix lays its maps over each other |
| Plants `Unavailable` | A room lies outside of its parent room (#2620) |
| Rooms `NotRepresentable` | The floor of the room has cells of five nanometres (#2638). Two cases ask for it, in one window of `fine-ring.json` and in six of `seed-long-fraction-21.json`. Every sweep asks for zero, however long it runs |
| Scene `NotRepresentable` | A border of the window lies closer to zero than an exact number can |
| Anything else, such as terrain | No made map gives it, so it is red in every sweep |

A limit that only the narrow window meets is counted and listed when a side of the window is longer than 200 m.
Up to 200 m in both directions it fails the comparison.
Both sweeps end with one line for each group of findings, with its windows, its seeds and whether it is accepted. A group that is not accepted has to be empty. What both
answers refuse has groups by its reason there. The last lines give the amount of each kind of content that was compared.
When matching refusals leave both acquired views intact, the sweep
continues comparing the other requested answers and marks that window as partly compared.
Roof presence is required for placement requests. For a seat bound to a named floor,
the raw check compares the selected face and height from that floor's authored corners.
The two acquired seat answers still compare their complete support metadata.

The normal narrow window uses a 128 page read allowance. A separate window checks its own lower
limit. Page reads, work, acquisition digests and facts about what was read are outside the
answer comparison.

| Answer | Presence check independent of the last search |
|---|---|
| Rooms | A raw ring or footprint cell touching the window requires its record. Named room and parent records follow from closure. |
| Walls | Raw posed chain coordinates require the strip by name. Independently compiled wall faces must be in the canonical and drawn results. |
| Links and openings | Raw openings, portal intervals and geometry owners locate links. An opening also gets a raw check without a link. |
| Seats | The full layout supplies the authored support binding and placed position. The support selector queries a raw view before comparing the two scoped answers. |
| Lights | The whole product resolves all authored lights before its surface query. Compare the lights at their posed positions. |
| Markers | The whole product resolves all authored marker placements and bindings before its surface query. Compare the markers at their posed positions. |
| Paint floors of the map | The cells of every paint floor without a transform are laid on its floor, also when that floor is moved. Each ground face in the window under such a cell needs its material in both answers. Paint that buildings bring is compared in the drawn mesh only. |
| Other placements | The complete layout supplies their posed locations independently of the scoped product. |
| Roofs | The whole intent supplies the IDs of roofs whose placements are visible. Require those IDs in both evaluated answers. |
| Linked roofs | The raw rings of the whole map give the places to ask, and its raw view says in which room somebody stands there. The roof links of the map then decide, without the code that evaluates roofs: a roof hides while a link names that room, itself or through a roof group, and the observer is below the height of the link. Every room of a group counts. A room inside a linked room hides the roof only when a link names it too. |
| Water | The geometry of every body is compiled from the raw view. For each room, the area that it wets inside the window has to be exactly the area of the returned cells, in both answers and both ways. The surface of a lake runs on under higher ground beside it, where nobody sees it and nobody gets wet, so that area counts as returned and not as a fault. |
| Plants | The whole generator receives the complete authored floor, terrain and room view directly at each chunk's support scope. Compare emitted instances, including chunks the narrow plan omitted. |
| Drawn ground | Raw present cells with positive area require their patch and canonical faces. The mesh must cover the drawable material area of each of those faces. |

A suspected rim-only patch must be absent from the narrow view or held there only as a dependency.
The bounds of the whole patch must also be outside the exact physical window. Ignore the patch's
rim-only ground, paint mesh parts and its own footprints when checking the rest of the answer.
Walls in the exact window or its rim, seating, room, roof, visible paint, water and vegetation differences still fail. A mismatch
limited to these rim-only patches fails by default. Set `KE_MAP_WINDOW_ORACLE_ALLOW_RIM_ONLY=1` when
measuring an older implementation and the suite reports these mismatches separately.

A terrain comparison checks the area that each mesh draws inside the physical window against
the ground partitions that carry a drawable material. A cut with no triangles fails when a
drawable partition covers part of the window. The raw inventory also requires patches with present ground
cells of positive area inside a terrain window. The check uses the requested roles, authored patch height
range and space associations. Terrain and rooms both acquire topology. A rooms-only query still needs its
wall records, and a terrain-only query still needs its footprints. Partitions with neither a base material nor a
covering overlay account for material-hidden ground. The suites report cut checks and nonempty cuts. A partial cut also fails when a drawable face loses
area beyond the rounding bound from its local vertex coordinates.

The full family sweep and strict mixed sweep require a positive count of matched rooms, roofs, walls,
links, plants, seats, lights, markers, water bodies, still and moved paint floors, hidden roofs, roofs hidden from beside
the window, drawn cells of linked roofs, and drawn triangles. These counts come from actual
comparison inside the window. Retained records, refusals and limited windows give no coverage.
The family report names kinds a family does not exercise. The fixed list applies to the complete
sweep independently of those declarations.

The solid geometry fixtures pair saved maps with exact windows and expected record IDs in
`solid/windows.tsv`. They cover translated chains, far and near stair storage, and porch
windows on each building side. Point and short line windows wholly inside a cell or room ring
exercise closed containment independently of edge crossings. Cases where the strip's patch was never read have a separate
suite and count.

`MapWindowOracle` also requires the window-crossing wall on a patch reached through another
wall's line. A second map also reaches that patch as a ceiling bound. Both windows require the
exact strip record and its drawn faces.

> A window may lack only the paint of things that lie wholly outside of it, and only on ground that lies outside of it. Everything else has to be equal.

Compare the visible material areas and every height, blend and normal at the corners of the
clipped meshes. A plain floor face that changes tessellation because of removed outside paint
has a height allowance derived from half a float step at each of its local coordinates and the
exact floor slope. The corresponding allowances of the two pieces are added. Material-edge
allowances use the local endpoint half-steps and the length of the edge.

Position allowances must stay below 0.1 mm and height allowances below 1 mm, including the
slope contribution. Mesh vertices store floats relative to each part's submission anchor, as
set in `terrain_mesh.cpp`. The cut reconstructs world coordinates from the integer anchor and
local float. Spacing between world-origin floats at 2 km therefore does not set the allowance.
The mixed suite includes a turned painted building and plants around x = 2048 m. Reports give
the largest allowed position and height roundoff that was actually needed in each sweep. Feathered pieces,
unchanged cuts and floor faces unrelated to the removed paint stay exact.

The slanted soft-outline case crosses three patch joins on a diagonal, with an unturned and a
posed floor. The broad window and each join window must contain actual fractional blend values
from multiple patches. The comparison checks the bits of those values.

The placed-geometry cases require the exact world points from the saved transforms for a
turned and scaled building, a model's attached support floor and an unpacked building.
These coordinates are fixed independently of prefab expansion.

The test measures the box of the painted thing from its posed parts. An unpacked paint surface
and the topology records it names or that name it form one thing. Remove only the eligible
omitted paint from the whole answer and require an exact mesh match. The report counts affected faces that are cut, touching, held with no emitted triangle, or
disjoint. It reports the number of omitted unpacked paint surfaces and the number of windows
whose plain ground changed tessellation separately.

A window looks for the paint of a moved floor at the place where the paint was drawn and not where its floor lies now
(#2601), so it can miss it. The `scaled` family has such a paint floor close enough to be found. The maps that show the loss
are red until that is repaired and run on request with `--test-suite=map_window_oracle_moved_paint`:
`seed-turned-paint.json`, which the suite makes, and `paint-on-moved-floor.json` with the three moved windows of
`moved-paint-windows.tsv`. They cover translated, turned and scaled floors and finer paint grids. A second case reads the
material at one point of six windows, with the complete raw terrain view as the reference.

The window that holds a roof says whether it hides, also for somebody in a room of the next window. There are two ways to ask.

| Roof | Who answers | What is required |
|---|---|---|
| Its layer has merged distant models | Its placement cell, which brings the linked rooms along | The answer of the whole map at every point |
| Any other | The scene of the window, which knows no room beyond its rectangle | The answer of the whole map at every point inside the window. Outside of it the roof may stay visible (#2637), which is counted in a group of its own |

Three windows that show #2637 are red until it is repaired and run on request with
`--test-suite=map_window_oracle_roofs_from_beside`. A cell is a kilometre wide and can meet the normal patch limit, as it
does in C# (#2550), so the cells are asked with raised limits.

To be drawn, a cell also needs every room in it to lie wholly on the ground of its parent, and no two rooms in the same place.
The map editor checks both on every change, and saving a map does not (#2620). One such room keeps every merged roof of
its cell from being drawn, and with it the whole window. C# refuses the same cells for the same reason. The made maps give two
reasons for it, and both are counted in a group of their own, with the roof and its reason once for each map:

| Reason | Where it comes from |
|---|---|
| A room past its ground | One of three made houses is scaled until its room reaches 4 cm past the ground of the map. The side room of a split ceiling reaches past its yard, which matters in a mix with a roof |
| Rooms over each other | A mix lays several maps over each other |

Such a refusal is accepted only when the whole map refuses its rooms too. The roof is then still compared, without the rule.
Cells that are drawn have a count of their own, which has to be positive in the full sweeps, in the ordinary mixes and in every
named window over a linked roof. The ordinary single maps have no cell that is refused.

Product CI runs `worlddata.MapWindowOracle`, `worlddata.MapWindowOracleSeeds`,
the mixed sweep and focused plant and paint cases. For a longer run on a
hosted Linux runner, build `khaoz_native_map_seed_tests` and use its CTest working directory.

```sh
KE_MAP_WINDOW_ORACLE_FIRST_SEED=0 KE_MAP_WINDOW_ORACLE_SEEDS=1000 ./src/worlddata/khaoz_native_map_seed_tests --test-suite=map_window_oracle_seeds
```

For pair coverage on a hosted runner, set `KE_MAP_WINDOW_ORACLE_SAVE` to an existing private
directory and export exactly the maps the runner will compare. Pair mode puts one map per
unordered pair first and uses random mixes for the remaining seeds.
`KE_MAP_WINDOW_ORACLE_PAIR_MATRIX=1` uses the same order without the receipt and without asking for every pair.

```sh
KE_MAP_WINDOW_ORACLE_EXPORT_ONLY=1 ./src/worlddata/khaoz_native_map_seed_tests --test-suite=map_window_oracle_seeds
KE_MAP_WINDOW_ORACLE_EXPORT_ONLY=1 KE_MAP_WINDOW_ORACLE_REQUIRE_PAIR_COVERAGE=1 KE_MAP_WINDOW_ORACLE_MIX_SEEDS=200 ./src/worlddata/khaoz_native_map_seed_tests --test-suite=map_window_oracle_mixed
```

Validate those documents using the built Release WorldData test assembly and its native library.
The optional receipt contains the digests of documents that C# opened, saved and reopened.
A rejected map is reported and its digest is absent from the receipt.

```sh
KE_NATIVE_TESTS=1 dotnet "$WORLD_DATA_TEST_DLL" map-window-oracle-validate "$KE_MAP_WINDOW_ORACLE_SAVE" "$KE_MAP_WINDOW_ORACLE_SAVE/accepted.txt"
KE_MAP_WINDOW_ORACLE_RECEIPT="$KE_MAP_WINDOW_ORACLE_SAVE/accepted.txt" KE_MAP_WINDOW_ORACLE_REQUIRE_PAIR_COVERAGE=1 KE_MAP_WINDOW_ORACLE_MIX_SEEDS=200 ./src/worlddata/khaoz_native_map_seed_tests --test-suite=map_window_oracle_mixed
```

The default seeded run visits each family once. There are grids, far walls, third-floor chains,
seats, paint gaps, strips, room rings, filled ground, transformed floors, portal links, plants, water
two placements of the same building, a cave with a ceiling across two patches, and floors whose
large local coordinates cancel with their world translation. The cancelled floors cover powers of
two in local offset and scale, including a 45-degree turn. Their windows probe the local float
rounding midpoint and the edge of the posed patch. At world zero the probe uses finite fractional
steps that the lattice can represent. The grid varies floor widths, cell sizes, channels and the
patch layout. Its chosen patch corner gives five edges in x, z and the corner together, from
half a cell before to half a cell after the border. The other families move the corresponding
border or support point and vary the channel. For each family the output gives the number of
maps and windows checked, the limits and rim-only cases, and the first differing row.

The mixer selects two to five ingredients for each seed and checks their boundaries in the same
map. Its table counts windows that reach a pair of ingredients. Narrow limits and unavailable whole
answers are counted separately from pair coverage. The sweep keeps going and gives the map and
window counts for each whole refusal and the number of mixes whose plant and water floors were
separated. Only maps listed in the C# receipt contribute pair coverage. The hosted coverage switch
makes gaps and rejected maps fail the run.

The ordinary run compares the fixed seeds of `ordinary_mixes`. Together they hold every family, and one of them has a
window over a placed building and crossed floors. In another one the floors below a linked roof lie apart, so its cells are
drawn. A family that none of them compares makes the run red, so choose the
seeds again after a new family, which changes what each seed holds. Every mix prints its families, also with
`KE_MAP_WINDOW_ORACLE_EXPORT_ONLY=1`. `KE_MAP_WINDOW_ORACLE_MIX_SEEDS` takes a row of seeds instead of the list.

Use `KE_MAP_WINDOW_ORACLE_KIND` to run only one family and `KE_MAP_WINDOW_ORACLE_SAVE` with an
existing output directory to save the generated documents. The managed console command
`map-window-oracle-validate DIRECTORY` validates and saves the generated samples again.

The directed maps are authored by `MapWindowOracleFixtures` in `KhaozEngine.WorldData.Tests`.
Its console command `map-window-oracle-fixtures DIRECTORY` saves and reopens the fixtures. The
`rim-ground.json` case came from seed 0. The managed tests open and validate these documents with
the managed validator, then compare its window path to complete expansion at the same window.

The replay case accepts `KE_MAP_WINDOW_ORACLE_FILE`, `KE_MAP_WINDOW_ORACLE_ASSETS`, and, optionally,
`KE_MAP_WINDOW_ORACLE_WINDOW` as four world coordinates in minimum x, minimum z, maximum x,
maximum z order. `KE_MAP_WINDOW_ORACLE_DRAW` supplies the draw box as minimum x, y, z followed by
maximum x, y, z. `KE_MAP_WINDOW_ORACLE_HEIGHTS` supplies the physical minimum and maximum
height, with `null` for an open bound. `KE_MAP_WINDOW_ORACLE_CHANNELS` supplies the channel mask.
