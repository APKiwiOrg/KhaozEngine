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
| Paint | Rendered mesh parts, ordered triangles, indices, and exact float bits of the vertices and blend values |
| Rooms and roofs | Point queries at the bounds, one float inward, and the midpoint on both axes, at five heights. Roof rows belong to placements in the draw rectangle |
| Placements, lights and markers | Ordered answers whose resolved positions lie in the draw rectangle |
| Water | Visible cells, their regions and exact triangles |
| Foliage | Prepared chunks and their ordered plants, including their position, support, rank and transform |

Page reads, work, acquisition digests and facts about what was read are outside the comparison.
A suspected rim-only patch must be absent from the narrow view or held there only as a dependency.
The bounds of the whole patch must also be outside the exact physical window. Ignore the patch's
rim-only ground, paint mesh parts and its own footprints when checking the rest of the answer.
Walls, seating, room, roof, visible paint, water and vegetation differences still fail. A mismatch
limited to these rim-only patches fails by default. Set `KE_MAP_WINDOW_ORACLE_ALLOW_RIM_ONLY=1` when
measuring an older implementation and the suite reports these mismatches separately.
`KE_MAP_WINDOW_ORACLE_CALIBRATE=78025f287b` also reports that head's known directed record and
refusal signatures separately. Other differences still fail the run.

Product CI runs `worlddata.MapWindowOracle` and `worlddata.MapWindowOracleSeeds`. For a longer
run on a hosted Linux runner, build `khaoz_native_map_seed_tests` and use its CTest working directory.

```sh
KE_MAP_WINDOW_ORACLE_FIRST_SEED=0 KE_MAP_WINDOW_ORACLE_SEEDS=1000 ctest --preset linux-x64 -R '^worlddata.MapWindowOracleSeeds$' --output-on-failure
```

The default seeded run visits the grid, far wall, third-floor chain, seat, paint, far strip, far
ring and filled-ground families once. The grid varies floor widths, cell sizes, channels and the
patch layout. Its chosen patch corner gives five edges in x, z and the corner together, from
half a cell before to half a cell after the border. The other families move the corresponding
border or support point and vary the channel. For each family the output gives the number of
maps and windows checked, the limits and rim-only cases, and the first differing row.

Use `KE_MAP_WINDOW_ORACLE_KIND` to run only one family and `KE_MAP_WINDOW_ORACLE_SAVE` with an
existing output directory to save the generated documents. The managed console command
`map-window-oracle-validate DIRECTORY` validates and saves the generated samples again.

The directed maps are authored by `MapWindowOracleFixtures` in `KhaozEngine.WorldData.Tests`.
Its console command `map-window-oracle-fixtures DIRECTORY` saves and reopens the fixtures. The
`rim-ground.json` case came from seed 0. The managed tests open and validate these documents with
the managed validator, then compare its window path to complete expansion at the same window.
