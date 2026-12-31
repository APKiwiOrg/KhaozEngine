# KhaozEngine.TileWorld.Render3D

The render arm of [KhaozEngine.TileWorld](../KhaozEngine.TileWorld): meshes a tile world's ground into
`Render3D` meshes for the tile-ground pipeline, builds that pipeline's material set from the ground catalog,
places its objects through the `Terrain.Render3D` prop and shared cluster paths, puts its water bodies through the
engine's water pass, and owns full or coarse ground, gameplay or decor residency, per-region scene handles,
background builds and headless snapshot capture on top. Kept separate from the
render-free document so a server or tool never drags in `Render3D`. In the `Game3D` umbrella. Design:
[docs/design/TILE-WORLD-DESIGN-2026-08-15.md](../docs/design/TILE-WORLD-DESIGN-2026-08-15.md), extended by
[docs/design/TILEWORLD-LARGE-WORLD-LOD-DESIGN-2026-09-08.md](../docs/design/TILEWORLD-LARGE-WORLD-LOD-DESIGN-2026-09-08.md).

## Static interior cuts

Set `TilePropLayerDefinition.CutInsideInteriors = true` only for static rigid layers such as trees, then give
`TileWorldViewOptions.InteriorMeshes` a dedicated `ITileMeshGeometry`. The constructor seeds the view's
`InteriorMeshes` from it. A `GltfTileMeshGeometry` reader is single-threaded, so do not share it with another
view, capture, job or view-thread read. No reader or no opted-in layer means no cut.
After an edit, a load, an unload or a window move, the scene thread takes a lease of the published world and reads
one generation number. One background worker then makes the field in the native library from that version,
through the [`producers`](../native/README.md#producers-area) doors, and asks `InteriorMeshes` again for every
roof mesh. The number moves with every edit and every loaded region, also when no room changed, so the worker
compares its field with the applied one and only a different one is published. A moved window
supersedes a build under way. An edit waits until that build has landed, so a world that is edited in every frame
shows its cut in steps. `SettleForCapture` does not wait and shows the newest world. A build that failed throws from
`Draw` once and is tried again after the next edit, load or capture. Publication sets the scene's
field and `AppliedInteriorCut` together, so picture and picks share it. Before the first result both are
uncut.
Replacing `InteriorMeshes` or changing layers clears stale fields. Re-centres retain the previous field
until replacement.

Snapshot callers pass that same options object to `TileWorldSnapshot.CaptureTopDown`, `CapturePerspective`
or `CapturePerspectiveSequence`. Captures finish and publish the interior build before drawing, including
the first sequence frame and a camera re-centre within an unchanged region ring. Settling completes actual
work without frame-count waits. `TileWorldViewOptions.RoofMode` seeds the roof rule and defaults to
`RoofVisibility.Interior`. Use `AlwaysHidden` or `AlwaysVisible` for comparison captures. Runtime changes
still use the view's `InteriorMeshes` and `RoofMode` setters. Unset options preserve existing capture output.

The window covers 512 m, snapped to the cell lattice, and re-centres after 64 m along either focus axis.
Cells are at most 25 cm and divide `TileSize`. A 4096-cell cap logs `interior.window` once if it reduces coverage.
`TileWorldViewOptions.Log` receives each source issue once, including wall, roof and `interior.step` diagnostics.
`ITileWorldScene.SetInteriorCut` defaults to a no-op, with forwarding in `Scene3DTileWorldScene`.

The field has the texels of `InteriorHeightFieldBuilder.Build` over `TileWorldInteriors.Collect`, except for these:

- Roofs and walls follow the live catalog, as ground does.
- A room whose ceiling is below its floor, or whose two sides round to one value far from zero, is left out and logs
  `interior.room`. The managed builder throws when such a room touches the window, and otherwise counts its heights.
- A roof with a placed triangle that is not finite is unreadable. Its room keeps the ceiling and it logs
  `interior.roof-mesh`. The managed builder throws when a room in the window takes that roof.
- A world that only the managed collector can read has no cut and logs `interior.managed-only` once. That is a tile
  size outside 0.001 to 1,000 m, a region that lacks a plane or has a short layer, or a roof on a plane that the
  world lacks. A field from before the change is dropped.

The internal `CutArchetypeIds` is the union of opted-in layer archetypes, refreshed when `PropLayers` change.
It drives object picks, walk-surface point rejection, camera probes and individual highlights. Full and authored
LOD parts take the cut path only when their drawn bounds can reach an interior, including both shadow kinds.
Outlines share the models' cached zero-margin relevance query. Stable submissions reuse the stored flag.
Silhouettes cache a separate answer with their world-metre hull width added to the bounds and cache key.
Reaching instances stay contiguous within each mesh. Missed models preserve their original rendering, and picks keep
the archetype-set route. Merged HLOD, roofs, unflagged ordinary props, grass, ground cover,
animated foliage and skinned meshes stay uncut. This changes presentation and picks, not physics or authoring.
MapDoc adoption remains [#1474](https://github.com/APKiwiOrg/KhaozEngine/issues/1474), and world validation remains
[#1473](https://github.com/APKiwiOrg/KhaozEngine/issues/1473).

## World z is minus tile z

The document's convention is x east, z NORTH, y up. The engine renders right handed with y up, where a camera
facing +z has +x on its LEFT, so mapping north straight onto +world z draws the world mirrored against a compass.
`TileWorldSpace` (in `KhaozEngine.TileWorld`) is the one seam that negates it: **world z is minus tile z**, so
north is -z, which is also a right-handed camera's default forward, and (east, north, up) = (+x, -z, +y) stays a
right-handed triple. That is what lets one top-down view have north UP and east RIGHT at once instead of trading
one for the other. Every conversion here goes through `TileWorldSpace.WorldX/WorldZ/ToWorld`, and two consequences
fall out: a region-local ground mesh runs from 0 to MINUS 64 tiles on z, and an object's yaw is NEGATIVE per
quarter turn.

## Ground (`TileGroundMesher`, `ITileGroundSlotMap`, `TileColors`)

`TileGroundMesher.Build(doc, catalogs, region, plane, options)` returns the full `GltfMesh` of one region-plane,
or null when the region-plane has no drawable tile (underlay 0, or `TileSettings.NoDraw`). The overload taking a
`TileGroundLod` selects `Full` or `Coarse4`. Which tiles draw, how each is cut and split, and where its lattice
points sit come from `TileGroundTriangles` in `KhaozEngine.TileWorld`, the GPU-free rule a server or a physics bake
reads, so the full-detail triangles here are exactly its triangles. The one exception is a tile marked
`TileSettings.FeatherOverlay`, which draws more, smaller triangles that subdivide the same surface without moving
it. This package adds the slots, weights, normals, jitter and the coarse level of detail on top. The mesh is
REGION LOCAL, so draw it at `TileGroundMesher.WorldMatrix(doc, region)`, a pure translation to the region's
lowest tile corner with Y left at 0 because the vertices already carry absolute corner heights. Vertices are the
existing `ModelVertex`, with its fields repurposed for the tile-ground pipeline (`Scene3D.LoadTileGroundMaterial`),
so nothing in the upload path moves.

`Build` meshes in the native library, so it needs one that holds the `render` and `worlddata` domains. A catalog with a
null entry cannot be handed over and throws `InvalidOperationException`. It hands the
document to its native side first and therefore runs on the thread that owns the document. Nothing checks that. Two
builds of one document at the same time, or a build beside an edit, race with an undefined result, so a worker needs
a document of its own. A view's background build
takes a share of the published world on the scene thread and meshes on a worker, which also makes the outline
normals, merges the equal vertices and narrows the indices, so the scene thread only copies. `ITileGroundSlotMap.SlotOf`
is asked on the thread that meshes, for every material id of the region and of the ring of tiles around it, and for 0,
so it can be asked about an id that no vertex names.

- **Four material slots per TILE, weights per vertex.** Every triangle of a tile carries the same four slots, one
  per corner in SW, SE, NW, NE order, as floats in `Uv.x`, `Uv.y`, `Tangent.x` and `Tangent.y`. `Color` is that
  vertex's four weights over them: one-hot at a corner, 0.5 and 0.5 at a mid-edge point of an overlay cut.
  `Tangent.z` is the brightness jitter. `Tangent.w` is 0 for ordinary ground or the optional overlay slot
  plus 1 for feathered overlays. Slots per tile rather than per triangle keep the ground continuous: a corner shared by four tiles is one-hot on the same material from all of them, and a
  shared edge interpolates the same pair from either side.
- **The corner material is the most-shared visible underlay.** `TileGroundMesher.CornerMaterial(doc, x, z,
  plane)` counts the up-to-four tiles sharing a lattice corner and takes the id most of them carry, ties broken
  by the LOWER id so every tile touching the corner picks the same one. Void tiles and underlays hidden by an
  unmarked full overlay are excluded, which keeps an exact overlay edge from grading into its hidden material. A
  `NoDraw` tile still contributes its underlay, so the ground does not step at the edge of a hole punched for an
  object floor. `TileGroundMesherOptions.Slots` (an `ITileGroundSlotMap`) turns the id into the
  material set's layer slot, and an id the set does not carry lands on its reserved `MissingSlot`, whose layer is
  the magenta `TileGroundMesher.MissingMaterialColor`, so a dangling id is visible rather than invisible. The
  default `IdentitySlotMap` maps every id to itself, for a caller that has not built a set yet.
- **Jitter is per vertex, averaged at the corner.** `TileGroundMesher.CornerJitter` is the mean of
  `TileColors.Jitter` (a deterministic multiplier hashed from the world tile coordinate, plus or minus 4 percent
  by default, `JitterAmplitude` 0 disables it) over the same visible underlays, so the OSRS brightness variation stays soft
  across a corner instead of stepping per tile. It is a MULTIPLIER: no jitter is 1, and a vertex carrying 0
  renders black.
- **The colour path stays, and nothing in the mesh path reads it.** `TileGroundMesher.CornerColor` still blends
  the up-to-four sharing visible underlays' jittered material colours (`TileColors.Blend`, all-void blends to
  `TileColors.Void`), and `TileColors.Parse` still reads `#rrggbb` or `#rrggbbaa` and throws
  `TileWorldException` on anything else, selecting `TileWorldRefusal.ColourNull`, `ColourShapeInvalid` or
  `ColourDigitInvalid`. Malformed strings carry `ColourText`, and a bad digit also carries `CharacterIndex`
  and `Character`. A null colour carries no identifiers. That pair is the GPU-free
  colour surface, for a caller that wants a tile's colour without the textured pipeline behind it: a minimap, a
  2D painter, a tool query. The vertices do not carry it any more, and the mesher itself only calls
  `TileColors.Jitter`.
- **Hard overlays use exact authored triangles.** The tile is cut by the shared
  `TileTriangulation.Triangulate` (two triangles for a plain tile or a diagonal half, four for a corner cut) and
  each triangle either names the overlay's slot in all four lanes at weight (1, 0, 0, 0) or is left to the tile's
  own corner materials. An overlay keeps the per-corner jitter, so a paved tile still varies softly rather than
  reading as one flat patch. The raycast in `KhaozEngine.TileWorld` calls the same function with the same inputs,
  so a click lands on the triangle that was drawn. A shape with no overlay material meshes as the plain pair.
- **Narrow overlay edges are authored per tile.** Set `TileSettings.FeatherOverlay` on the selected overlay
  tiles, leaving the surrounding ground as their underlay. `ke-tileedit` accepts `settings: "FeatherOverlay"`
  or a comma list including existing flags. Only marked tiles blend, so another use of the same material can
  remain hard. The width is the overlay material's own `feather.widthMetres` when its catalog row declares one,
  else `TileGroundMesherOptions.OverlayFeatherWidthMetres` (0.2 metres by default), so a dressed-stone apron can
  stay crisp beside a soft dirt track. Either caps at half a tile, because an overlay one tile wide must still
  reach full strength along its centre line. A width the catalog rules refuse, which only an in-memory edit after
  load can carry, takes the option instead. The blend runs inward from exposed edges of the connected overlay shape, including diagonal and
  quarter cuts. It never reaches into neighbouring tiles: a vertex carries one overlay slot, so a tile beside two
  different overlays could not carry both, and the underlay tiles' meshes, coarse cells and raycast surfaces stay
  untouched by overlay authoring. The material's `feather.breakup` and its height map make the inward edge read
  naturally instead. The [bundled relief programs](../docs/SHADERS.md#lit-ground) vary the edge by world-space
  noise and let the higher surface win along it. Adjacent same-material overlays and uncovered same-material
  ground count as continuations.
  Mark the whole intended connected transition to avoid an abrupt change back to a hard edge.
  Feathered full overlays expose their underlay to the corner-material vote. The four underlay slots retain
  their normal weights, scaled by the inverse overlay coverage, and `Tangent.w` names the overlay slot plus
  one. The shader assigns the remaining weight to that fifth layer. A road painted over itself cannot fade.
  The mesher samples the transition on subdivisions of the original surface triangles, with no displacement,
  additional pass or collision change. It uses a bounded power-of-two grid, at least two samples per width
  up to 64 divisions per triangle edge. At the default width on one-metre tiles, an affected full tile has
  up to 512 triangles. Triangles safely inside the overlay keep their original three vertices. Very narrow
  widths below a 64th of a tile are limited by this sampling resolution. Global neighbour queries keep the
  fade consistent at loaded region boundaries. Load neighbouring regions before meshing their shared edge.
- **Seamless by construction.** Normals come from the GLOBAL height lattice by central differences
  (`TileGroundMesher.CornerNormal`), which reads ACROSS region borders, so two regions meeting at a corner compute
  the identical normal and a border has neither a crack nor a lighting step. Set `SmoothNormals = false` for one
  flat normal per triangle instead. Vertices are never shared between triangles, because two triangles of one tile
  can carry different slots and weights (an overlay paints some of them and not others), so the mesher emits
  per-triangle vertices.
- **`TileGroundLod.Coarse4` preserves authored boundaries.** Each compatible four by four cell becomes one coarse
  triangle pair from retained global lattice corners. A cell stays full when any tile is void or `NoDraw`, when
  water and ground would mix, when it carries a bridge, overlay or shaped cut, or when the visible material is
  not uniform. Roads, river edges, bridge approaches, material changes and void edges therefore retain their
  authored per-tile triangulation. A compatible cell beside an incompatible or differently surfaced cell adds
  canonical edge points so the two representations meet without a crack. Every region perimeter also retains its
  one-metre lattice points, so a Coarse4 region meets a Full same-material neighbour exactly even on a non-linear
  shared edge. The extra triangles stay on the perimeter and compatible interior cells remain one pair. Positions,
  central-difference normals, material slots, weights and brightness still come from the global lattice.

## Ground materials (`TileGroundMaterials`, `TileGroundMaterialSet`)

`TileGroundMaterials.Build(catalogs, load?)` turns a ground catalog into the `TileGroundMaterialSet` the meshes
are drawn with: one albedo layer per material in ASCENDING id order, then one reserved layer LAST filled with
`TileGroundMesher.MissingMaterialColor`. The set IS the `ITileGroundSlotMap` the mesher wants, so `SlotOf` answers
a catalog id with its layer and `MissingSlot` is that trailing layer, which is where a dangling id goes.

- **Textured or flat, one pipeline either way.** A material with a `Texture` is decoded (`load`, defaulting to
  `ImageRgba.Load`) and takes a WHITE tint, because the texture is the colour. A material with none becomes a flat
  layer of its catalog `Color` at the same size, so a colour-only world renders through the same textured pipeline
  and the same goldens, just without texture detail. The catalog colour stays what the headless readers use.
- **Paths resolve against the catalog FILE.** A relative `Texture` is combined with the directory of the catalog
  the material was declared in (`TileWorldCatalogs.MaterialSource`), the same rule `world.json` uses for its
  catalog paths. An absolute path is taken as written. A catalog built in memory has no directory to resolve
  against, so a relative texture on one throws a `TileWorldException` with
  `TileWorldRefusal.GroundMaterialTextureSourceMissing`, `MaterialId`, `MaterialName` and `TexturePath`.
- **One size per array, two arrays.** Every layer is one slice of ONE albedo array, and the height map rides in
  that array's alpha, so albedo textures and height maps share one size: the first decoded (ascending id, texture
  before height) decides it. Normal and roughness maps go to the separate surface array and share their own
  size, which may differ, so normal detail can run finer or coarser than the albedo. A map of another size in its
  class throws `TileWorldException` with `TileWorldRefusal.GroundMaterialTextureSizeMismatch`. It carries
  `MaterialId`, `MaterialName`, `Field` (`texture`, `heightTexture`, `normalTexture` or `roughnessTexture`),
  `Width`, `Height`, `ReferenceMaterialId`, `ReferenceMaterialName`, `ExpectedWidth` and `ExpectedHeight`, rather
  than resampling behind your back. The rule stays because a texture array has one size per mip level, per-size
  arrays would multiply bindings and need non-uniform array selection, and resampling would hide memory and blur.
  With nothing textured the flat fills are 1x1.
- **Maps.** A height map's GREEN channel becomes its layer's albedo alpha, on a copy, so the loader's image is
  never changed, and `HeightMapped` is set. A normal map's rgb and a roughness map's GREEN channel become the
  layer's `SurfaceRgba` at the surface size, with (128, 128, 255) and 128 for the half a material does not author,
  and `NormalMapped` and `RoughnessMapped` say which. `HeightBlendSharpness`, `FeatherBreakup` and `AntiTiling`
  come from the catalog row. A material without maps keeps its albedo bytes exactly, so a catalog without any of
  this builds the same set it always did and draws through the plain program. `TileGroundMaterialSet.SurfaceWidth`
  and `SurfaceHeight` are 0 then. The reserved missing layer stays plain, so the magenta that marks a dangling id
  never takes relief.
- `TilesPerMetre` is the material's own value or `TileGroundMaterials.DefaultTilesPerMetre` (0.5, a 2 m repeat).
  A catalog larger than `TileGroundMaterialConfig.MaxMaterials - 1` materials throws `TileWorldException` with
  `TileWorldRefusal.GroundMaterialLayerLimitExceeded`, `MaterialCount` and `MaximumMaterialCount`: the set is
  one uniform buffer, and splitting a catalog across several sets is not built.

Hand-build a `TileGroundMaterialSet` directly when the layers come from somewhere other than a catalog. The
constructor takes the size, the material id of each leading slot, and one layer per id PLUS the trailing reserved
one, and it refuses a layer that is not the size the set declares. The overload that also takes `surfaceWidth` and
`surfaceHeight` accepts layers carrying `SurfaceRgba`, refuses surface texels of another size, a non-positive
surface size and relief on the reserved layer, and runs `TileGroundRelief.Validate`, so a refusal names its slot.

**A slot past the last layer clamps to the last real layer.** The tile-ground params carry the set's layer count,
and the fragment clamps each corner slot to `min(63, layerCount - 1)` before reading the uniform block or texture
array. A hand-built mesh naming a slot the set does not carry therefore shows the final material instead of
sampling a nonexistent array slice. Sets built by `Build` do not normally need the guard because the mesher only
emits slots supplied by the set.

**What a game does to get textures on the ground.** Two catalog fields and one rule about where the files live:

1. Give the material a `texture` in the catalog JSON. A relative path resolves against the DIRECTORY of the
   catalog file, so `"texture": "ground/grass.png"` beside `catalogs/ground.json` is
   `catalogs/ground/grass.png`. That means the catalog has to have been read from disk through
   `TileWorldCatalogs.Load(paths)`: one built by `LoadJson`, `Merge` or `Greybox` has no directory to resolve
   against and a relative texture on it throws.
2. Optionally give it a `tilesPerMetre` (texture repeats per world metre, floored at 0.01 by the schema). Omit it
   for `TileGroundMaterials.DefaultTilesPerMetre`, 0.5, which is a 2 m repeat and two tiles inside one copy of
   the texture.
3. Make every albedo and height file the SAME pixel size, and every normal and roughness file the same size as
   each other. Each class is one texture array, so its first file fixes the size for the whole catalog and any
   other of a different size throws rather than being resampled.
4. Optionally give a material relief: `normalTexture`, `roughnessTexture` and `heightTexture` (the same path rule,
   glTF normals, GREEN for the single-channel maps), `heightBlendSharpness`, a `feather` and `antiTiling`. A height
   map is what makes its edges break up along stones and dirt fill their joints. See the
   [catalog fields](../KhaozEngine.TileWorld/README.md) for each one's rule and reason.
5. Optionally give a material a `steep` companion, `{ "material": 14, "fromDegrees": 40, "toDegrees": 55 }`, so
   it blends toward that material as the ground under it steepens. `Build` turns the companion id into the slot
   that id occupies and the omitted band ends into `GroundMaterialSteep.DefaultFromDegrees` (40) and
   `DefaultToDegrees` (55). This is how a cliff whose foot corners voted for the grass below renders rock on the
   face: the corner vote is untouched, and every grass tap on the face becomes rock instead.

**Steep ground is drawn from the side.** Independently of any companion, a fragment whose ground normal is past
45 degrees adds two side projections to every material it samples, fully weighted by 60 degrees, so a cliff
carries its texture up its height rather than one row of it smeared into vertical streaks. Below 45 degrees the
projection is the single top-down tap it always was. That is the projection only: a material with a `steep`
companion starts blending toward it at its own `fromDegrees`, 40 by default, so its ground can change below 45.
Materials without one are unchanged there. Both read the interpolated lattice normal, so they are
continuous across tiles and regions. The shading lives in Render3D, see `TileGroundSteepShading` in that package's
README. The set refuses a companion on its reserved missing-material layer or one naming it, so the magenta that
marks a dangling id is never hidden or spread.

**Every layer costs that size, textured or not.** A flat colour layer is a full-size fill, because a texture
array's slices all match, so one 1024x1024 texture in a catalog makes each of its untextured materials a 4 MB
layer. Keep the ground textures modest (256 is plenty at this grain) or expect a 13-material catalog to cost tens
of megabytes for two real images. Relief adds less: a height map costs nothing (it is the albedo alpha), and the
surface array holds only the materials with a normal or roughness map, 1.33 MiB each at 512 px with mips.

**The relief cost is paid where it is painted.** Each region-plane mesh draws with the cheapest program its slots
need, so a region that paints no relief material draws through the plain program even when the set carries
relief. The measured costs are in the Render3D README's `TileGroundRelief` section.

## Water (`TileWaterPlanes`, `TileWaterLooks`)

Water is the engine's existing `Scene3D.DrawWater` pass laid over ground the author carved. Under the default
`TileWorldViewOptions.WaterDepthMode`, `TileWaterDepthMode.SceneDepth`, the depth tint, the shore foam band and
the waterline feather read the resolved scene depth, which is the first opaque surface and can be a creature or
a prop. `TileWaterDepthMode.AuthoredBed` instead binds each body to its actual rendered bed, described under
[Authored optical beds](#authored-optical-beds). Either way this package decides WHERE the planes go.

**Water is authored as ground.** A tile is water when its UNDERLAY material carries `GroundMaterialKind.Water`,
and the bed is sunk by lowering the corner heights, so the material's texture is the river BED and the surface is
computed rather than placed. Only the underlay counts: an overlay drawn in a water material is a puddle-shaped
decoration on ordinary ground and gets no surface, because an overlay cuts a fraction of a tile and a fraction of
a tile has no rim to take a height from. A `NoDraw` tile is not water either, since water over a hole has no bed
to darken against. That body rule, which tiles are water, the body search, the rectangle cut and
the rim, is `TileWaterBodies` in `KhaozEngine.TileWorld`, GPU-free, and this package turns its bodies into planes.
Collision, pathing, the raycast and the top-down painter are all unchanged:
`TileRaycast.Pick` still lands on the bed, which is what an editor click wants.

`TileWorldView.PickSurface(plane, origin, direction, maxDistance?)` is the picture-side tile pick for a game.
The native picker compares drawable authored terrain in Gameplay regions with the exact prepared `WaterPlane`
rectangles the view draws and the walk surfaces, then returns the nearest `TileHit`. Unloaded and `NoDraw` terrain are
not targets. This makes an oblique click on a river name the tile under the visible water crossing rather than the
farther tile where the ray reaches the carved bed. A third candidate is the walk surfaces
(`TileObjectArchetype.WalkSurfaces`) of objects anchored in Gameplay regions, the same residency rule `PickObjects`
applies. A ray aimed at a bridge deck names the tile under the point on the planks. Those read the document live and
use the authored archetype, not an override.
Direction does not need normalising, distance is in world metres, the maximum is inclusive, and the nearest candidate
wins. Authored terrain wins an exact depth tie with water where it hides the plane, and a walk surface wins an exact
tie with either, because the prop carrying it draws on top. The call does not flush pending edits. A cached water
surface moves only after its region-plane mesh is rebuilt or its water look changes, the same invalidation rules
used by the draw path.

**What a pick costs.** `PickSurface` looks at every water rectangle of the regions in play, so its price grows slowly with
them: 3.6 us with 9 regions and 4.7 us with 225 on an Apple M2 Max. The size of the world behind them does not count.
`PickObjects` looks at every object of the regions under its ray, however many regions are in play: 8 us for a ray of 64 m
over about 1,200 objects. A few picks in a frame are cheap. Do not ask one for each row of a list.

`TileWaterPlanes.Collect(doc, catalogs, region, plane, look?)` returns every `WaterPlane` one region-plane
contributes, one per rectangle of each body `TileWaterBodies.Collect` returns, in the same deterministic order.

- **One surface height per body.** Water tiles are grouped into 4-connected components, discovered row by row from
  the region's south-west corner. Each component's surface is the MAXIMUM corner height over its tiles, which is
  the rim it shares with its bank, minus `SurfaceDropMetres` (2 cm). So a bed dug 70 cm down does not move the
  surface, and the bank sits 2 cm proud of it and stays dry. A river that DESCENDS is authored as separate bodies
  with a drop between them, the way OSRS does it, because one component is one height.
- **Volume floor on every emitted plane.** `TileWaterPlanes.Collect` sets `WaterPlane.FloorY` from the lowest
  resolved bed corner under each rectangle, after expanding the rectangle outward to the 4-tile `Coarse4` grid,
  then subtracting the `FloorMarginMetres` rounding margin (`0.0001 m`). It caps the result at the body's surface
  when the snapped footprint has no submerged bed. This conservative slab is derived from the document rather than
  the rendered mesh LOD, so the floor stays stable across LOD changes and per-plane look changes.
- **Disjoint rectangles, not one box.** Each component's tile mask is cut into maximal axis-aligned rectangles
  (row runs merged upward while their span is identical), one `WaterPlane` each. Rectangles rather than one plane
  per TILE because the pass draws a fixed 97 by 97 grid per plane whatever it covers, so a straight 3-wide river
  has to be one plane and a bend a few. Rectangles rather than one bounding BOX per component because a box
  over-covers at a bend, and the pass discards only once the ground is at or above the surface, so a ditch, a cave
  mouth or a sunk road cut inside that box would render as water. `Collect` asserts pairwise disjointness over
  everything a region-plane emits (two overlapping planes double-darken, the blend is depth-write off) and logs
  once past `PlaneCountWarnThreshold` (16), which is the signal that a river was drawn as a staircase of short
  runs where a few long ones would read the same. `Components`, `Rectangles` and `SurfaceDropMetres` stay public
  as forwarders to `TileWaterBodies`, which owns them, and `ToPlane` turns one rectangle into a plane.
- **Region borders are safe by construction.** A component is clipped to its region and region rects are disjoint,
  so planes from neighbouring regions never overlap. A body crossing a border is two planes meeting at it, at the
  same height when the banks agree, and a mismatch shows as a 2 cm lip rather than being hidden.

`TileWaterLooks.River` is the shipped per-plane `WaterLook`: procedural waves off the shared FFT ocean, no swell,
a small normal strength, no surf, foam only in a narrow shore band, silty colours and a 0.8 m `ShallowDepth` so a
60 to 80 cm bed still darkens. Its legacy controls are modelled on the reference consumer's inland lake, with
differences in scale (the sea's 1.6 m foam band and 2.5 m ripple wavelength would each consume a river whole).
Its column inputs are linear RGB `WaterColor = (0.28, 0.30, 0.18)` and `Clarity = 1.5` m, chosen by the owner
from synthetic daylight renders for a sunlit silty river close to the current tone, with an attached column
shadow and physical depth fade. `WaterColumnLight` remains null, so consumers must explicitly opt in through
their scene settings or a copied look. River sets `CausticStrength = 4` from the owner's engine contact sheets and
leaves the caustic opt-in inherited, so consumers still opt in explicitly. Grimhollow chooses its own final tuning
at adoption.
**It is one shared instance of a class of public fields, so do not mutate it**: copy it, or pass a look of your
own through `TileWorldViewOptions.WaterLook`.

### Authored optical beds

`TileWorldViewOptions.WaterDepthMode` is captured when the view is constructed. The default `SceneDepth` is the
unchanged legacy path and needs no optical scene capability. Its water planes are still collected lazily, once per
region-plane mesh at its first draw or pick, so loads, flushes and profile builds scan no water and a
region-plane without a mesh is never scanned. `AuthoredBed` requires a scene implementing
`ITileWorldWaterTriangleOpticsScene`: `LoadWaterOpticsTriangles`, `UnloadWaterOpticsField` and
`TryGetWaterOpticsPadding`. `Scene3DTileWorldScene` implements it. Any other scene is refused with
`NotSupportedException` at view construction, before any upload.

A test or recording scene that implements the interface must return well-formed handles that its
`UnloadWaterOpticsField` accepts exactly once, and a certified padding from `TryGetWaterOpticsPadding`. A false
return withdraws the water, as an FFT look does. `TryResolveWaterLook(look, into)` is optional. It states every
field of `into` as the scene draws `look` at that moment, scene settings included, and its default body returns
false. **One look for the whole view** below says what a view does with the answer.

- **Actual rendered triangles.** Each region-plane and water level binds one immutable `WaterOpticsTriangleField`,
  shared by that level's planes over its domain and built from the accepted or same-transaction candidate ground
  snapshots, the same `Indices32` mesh instances uploaded for drawing, including neighbour regions at their actual
  LOD. A diagonal, corner cut, feather, coarse block or transition fan therefore shades exactly as it renders,
  rather than as the bilinear `HeightAt` interior, which keeps its own contract. TileWorld builds no bilinear
  field.
- **Certified coverage.** Each certificate is a drawable row-run rectangle widened by the effective swell
  displacement and the positional budget `min(0.0001 m, TileSize / 1024)`. Source conversion and the field's
  `ReconstructionErrorBoundMetres` share that one budget. Binding origin X and Z are the binary64 floor of the
  minimum consumed vertex, in whole metres. Origin Y is the exact datum 0, not the water level. Each vertex stores
  rest depth `q = -y`, an exact binary32 negation, so depth conversion adds no error and collinear drawn heights,
  such as a sloped corner cut's mid-edge vertex on its neighbour's long edge, stay collinear. The shader's `max(0,
  restDepth + displacedY - referenceY)` with reference 0 gives the same physical depth below the plane's water
  level. `WorldFrame` anchors are multiples of 128 m with magnitude at most 2^22 m, so a whole-metre origin below
  2^23 m minus any such anchor stays an integer below 2^24 m and is exact in binary32. Render-origin reduction is
  therefore charged nothing for the default quantized render origin and for any `WorldFrame` anchor. An origin
  whose X or Z magnitude is at or beyond 2^23 m is refused as `UnrepresentableSurface`. An explicit off-grid
  `Scene3D.RenderOrigin` override rounds the reduced origin like all other submitted geometry and is outside the
  certificate. Only regions whose triangles support a certificate participate. Packing doubles the bin axes from
  one bin per tile up to 1024 and never drops, downsamples or merges triangles. A domain spans at most 1024 tiles
  on each axis. A region absent from the world manifest is a defined edge. Outside that edge only, synthetic
  triangles continue the consumed in-world ground with clamped edge profiles and a continuous corner fill.
  A shared exterior grid includes every consumed boundary breakpoint. Straight edges extrude perpendicularly,
  convex corners keep their vertex height, and concave corners share vertices instead of overlapping strips.
  Source triangles and drawable water rectangles are unchanged. Absent regions remain availability dependencies,
  so making one known or loaded invalidates the continuation and rebuilds against its real ground.
- **Strict refusal, no fallback.** Opted-in water never falls back to scene depth, zero or deep water. A refusal
  withdraws the whole region-plane request, the water at every level, and keeps its terrain. It is reported in
  `TileWorldView.WaterOpticsFailures` as a `TileWaterOpticsFailure` with its region, plane, the water level in
  `ReferenceSurfaceY`, `Kind`, blocking `MissingRegion`, tile `Domain` and the last attempted bin axes.
  `TileWaterOpticsFailureKind` is `MissingHeightData` for a strict height-read fallback, `FieldTooLarge` for an
  oversized or unaddressable domain, `MissingSurfaceData` for a missing, mismatched or stale source snapshot in
  a region present in the manifest,
  `IncompleteSurfaceCoverage`, `AmbiguousSurface`, `SurfaceCapacityExceeded` when every packing exceeds 32
  candidates per bin or the 1024 by 1024 atlas, `UnrepresentableSurface` when the error budget or a backend-safe
  scalar cannot be met, and `UncertifiedDisplacement` when the effective look has no certified displacement
  envelope. A neighbour region file that fails to load while its water sources are materialized never costs
  terrain: the failure is remembered until that region's availability changes, the neighbour stays unloaded and
  the strict reads refuse the water as `MissingHeightData` or `MissingSurfaceData` naming it. Nothing throws out of
  `Flush`, `LoadRegion` or a profile build for an optics-only source.
- **Content must supply a bed.** A certificate reaches past its water tiles, so its in-world ground must emit
  triangles throughout that coverage and reach any manifest edge it crosses. Empty or `NoDraw` edge tiles and
  zero underlay supply no bed to continue and still refuse as `IncompleteSurfaceCoverage`. The clamped
  continuation exists only beyond the manifest and is part of the certified field, never a fallback inside the
  world. A known-unloaded neighbour still refuses as `MissingSurfaceData` or `MissingHeightData`, at every water
  level, until its current ground is available. Keep known neighbours resident, with a resident ring wider than
  the draw distance so visible water never sits on a streaming edge.
- **Looks.** Opted-in water needs a look with a certified displacement envelope. `TileWaterLooks.River` qualifies.
  The view resolves the look once per flush through `ITileWorldWaterTriangleOpticsScene.TryGetWaterOpticsPadding`,
  which `Scene3DTileWorldScene` forwards to `Scene3D.TryGetWaterOpticsPadding`. The interface member has no
  default body, and its `reason` is meaningful only when it returns false. An uncertified look, such as FFT water,
  withdraws the `AuthoredBed` water and records one diagnostic per region-plane with water, of the kind mapped from
  the scene's `reason`. `UncertifiedDisplacement` maps to itself, as do the other `WaterOpticsSurfaceFailure`
  values to their TileWorld kinds, and a reason without a TileWorld kind reports `UncertifiedDisplacement`. No
  neighbour source is read while the look is uncertified. Terrain keeps building and publishing, and nothing
  throws. When the look becomes certifiable again the
  water is prepared and republished. A colour-only look change reuses the uploaded optical bytes.
- **One look for the whole view.** A field is proven for the swell displacement of the look it is drawn in, and every
  authored plane of a view is drawn in the same look. A look that the drawn fields cover, such as another colour or a
  calmer swell, applies at once and needs no proof. The wider fields and their memory stay until their ground or a
  neighbour's changes, so a swell that calms and picks up again hides no water. A wider field also reads more ground.
  When a region unloads that only the wider field reads, the water of that field is off the screen for at least one
  frame, until the proof for the present waves lands. For wider waves the view keeps drawing the last look while the
  worker proves the fields for the new one, two at a time, and changes to it in one frame when every drawn field
  covers it. Edits and arrivals meanwhile wait for those two and not for all. A look that changes again waits for its
  turn, so water follows a look that widens in every frame some frames late. A field whose wider proof is refused is
  withdrawn and reported, and no longer holds the others back. New ground whose proof is refused for wider waves than
  the view asks for by then is proven once more for the present ones, and the old ground and its water stay until
  then. That second answer counts whatever it is, so changing weather cannot hold ground back. When waves calm only
  part of the way, to a width that the drawn fields do not cover, `Draw` still waits for the wider proof that is on
  its way. When that is refused, that water is off the screen until a proof for the present waves succeeds. With
  `Draw` alone that takes some frames and has no fixed limit, a `Flush` in between can finish it sooner. The view
  keeps the last look as the scene stated it through `TryResolveWaterLook`, because null fields inherit scene settings
  that change too. The view of a scene that cannot state its look hides water whose waves outgrow its proof until the
  wider proof lands. A look that widens in every frame keeps it hidden until it stops widening.
- **Publication.** New ground and every field that reads it are captured over the ground on the screen, uploaded
  together, compared with their live sources once and swapped in one frame. An upload failure rolls the whole
  group back. No frame pairs a new mesh with an old field. Unrelated fields keep their handles. Nothing is rolled back
  after the swap, also not when the scene throws while it releases what was replaced.
- **`Draw` never proves a bed.** Whatever it finds changed goes to the build worker, for a region of a residency
  profile and for one loaded through `LoadRegion` alike: the ground, its own water and every field that reads it.
  The old ground and its water stay on the screen until the proven ones replace both, so an edit shows some frames
  later, and a stroke that marks its region in every frame shows in steps. A first arrival has no earlier picture
  and shows nothing until it lands. A frame does at most one capture or one swap, and changes that read ground from
  one another take turns by age. A `SceneDepth` view, and a change of a directly loaded region that no authored
  water reads, still rebuild inside `Draw`.
- **Calls that prove in place.** `LoadRegion(region)`, `Flush`, `TileRegionResidency.PrimeAround` and
  `SettleForCapture` prove on the calling thread and also finish every waiting change that overlaps with what they
  changed, so with an authored bed each of them may take long. Call `Flush` after an edit of a directly loaded
  region to have it at once. `Flush` takes back from the worker only what its budget lets it rebuild, the oldest
  first, and the rest keeps its place there. A region of a residency profile that `Flush` rebuilds still lands through
  the worker, and its next mark stays queued until then. A call whose own uploads keep changing its sources ends with
  an `InvalidOperationException` that names the region and plane.
- **Calls from a scene callback.** While ground is uploaded and swapped, `LoadRegion(region)`, `Flush`, `Draw`,
  `TileRegionResidency.PrimeAround`, `SettleForCapture` and `SettleInteriorCutForCapture` throw
  `InvalidOperationException` before they change anything, in a `SceneDepth` view too. In an authored view that holds
  for the whole `Draw`.
- **Frame and lifetime.** Bound water follows the scene's preparation rule: call `Scene3D.PrepareFrame(width,
  height)` after `Draw` and before recording. Handles belong to the view's scene. A recreated scene needs a new
  view, which prepares its own fields. `WaterOpticsSourceBytes` returns `TileWaterOpticsSourceBytes(Resident,
  Pending)`, the owned snapshot bytes of loaded regions and of ground results awaiting their water proof or publication, and
  is zero under `SceneDepth`. The fields themselves are counted by the scene's `WaterOpticsStats`.

## Objects (`TileObjectProps`, `ITileMeshResolver`, `GreyboxMeshResolver`, `GltfMeshResolver`)

`TileObjectProps.Build(doc, catalogs, region, plane, archetypeOverride)` turns a region-plane's `TileObject`s into
`TileRegionProps(Ground, Roofs)`, two `PropPlacement` lists for the existing prop path, split so the roof rule can
hide one and keep the other, plus `RoofFootprints`, the world tile rect each roof covers in the same order and
the same length, and `GroundObjectIds` / `RoofObjectIds`, the `TileObject.Id` behind each placement in the same
order again. Those id lists are what makes a per-object change findable at all: a placement names an ARCHETYPE
and carries nothing that says which object it came from. `archetypeOverride` is optional and is covered under
the view below. A placement carries a position and no extent, and the roof rule has to know which TILES a roof
sits over to tell whose building it is, so the footprints ride alongside. The property is init-only and empty by
default, so a record built by hand still compiles: a roof the list does not reach is never hidden by the interior
rule. Objects on another plane, and objects whose archetype the catalogs do not define, are
skipped rather than thrown on, because content outlives a catalog edit. `AnchorPosition` puts a placement at the
centre of the ROTATED footprint at the document's ground height there, so a mesh is authored centred on its own
footprint with its base at y 0. `YawRadians` is NEGATIVE per quarter turn
(`-(rotation * 90 + YawOffsetDegrees)` in radians). That sign is what makes the turn about +Y run
CLOCKWISE seen from above with north up, the tile-world rotation convention (0 west, 1 north, 2 east, 3 south),
and the archetype's yaw offset folds in under the same sign. Both forward to `TileObjectPlacement` in
`KhaozEngine.TileWorld`, so a GPU-free head uses the same anchor and yaw as the prop renderer. A drawn prop, its
merged mesh, its outline and silhouette and its animated foliage all take the turn of the document's `LocalToWorld`
matrix, whose correctly rounded sine and cosine have the same bits on every system.

`ITileMeshResolver.Resolve(archetype)` is where a game hands over its own meshes, keyed off the archetype's mesh
reference. Returning null means "no mesh for this archetype", which the view answers with a placeholder box (one
upload shared by every unresolved archetype) and one log line rather than a throw. `Resolve(meshRef)` is the same question for everything a game draws that is NOT
a tile object (a player avatar, an NPC, a dropped item), so reaching a resolver's cache and its fallback no longer
means synthesizing a fake archetype at the call site. It has a DEFAULT implementation that does that wrap once, so
an existing implementer gains it without changing, and a resolver that can do better overrides it. `GreyboxMeshResolver` is the shipped stand-in: one procedural vertex-coloured
box per archetype, sized from the footprint and shaped by the collision kind (a wall hugs the west edge, a corner
wall adds the north edge, a diagonal stands a post, a roof is a slab over the whole footprint), coloured from a
deterministic grey/brown/green palette by archetype id. Only the footprint extent scales with the tile size: every
thickness is absolute metres. It caches per archetype in a plain dictionary, so resolve on one thread.

Every greybox shape is PLANE-LOCAL: y 0 is the floor of the plane the object stands on, because `AnchorPosition`
already lifts a placement to that plane. A roof is placed on the plane ABOVE the walls it covers (that is what the
roof rule keys on), so its slab starts at y 0 too and the PLANE supplies the height, which is why
`GreyboxMeshResolver(float tileSize = TileWorldDocument.DefaultTileSize, float wallHeight = TileWorldDocument.DefaultPlaneHeight)`
makes a wall exactly one plane tall. Pass `doc.PlaneHeight` for `wallHeight` whenever a document is at hand, so a
world with a non-default plane height still has its walls meet its roofs.

### Picking the models (`TileObjectRaycast`, `TileObjectBoundsCache`)

`TileObjectRaycast.Pick(doc, catalogs, plane, origin, direction, maxDistance, bounds, hits)` names every
object whose drawn MODEL a ray passes through, nearest first (exact ties to the lower object id), so what a
player can click is what they can see, a well's roof included. It is the picture-side counterpart of
`TileRaycast` (the ground) and the footprint join (the tiles): the placement is derived through
`TileObjectProps.AnchorPosition`/`YawRadians`, the same transform a prop draw uses, and the native picker slab-tests
the box in the object's local frame using the drawn model's portable yaw. It decides nothing about clickability: hits
carry the archetype id so the caller applies its own gates (a hidden roof, a non-interactive archetype). `TileObjectBoundsCache` is the
`BoundsSource` to hand it: the per-archetype vertex AABB measured once from the SAME `ITileMeshResolver` the
view draws through, greybox fallback included.
Reuse the hit list and bounds cache between picks. Each pick asks the bounds source once for each archetype near the
ray, in the order in which its search meets them, and uses that box for all objects of the archetype. A pick answers for
the document as it was when the pick began, so what a bounds source edits counts from the next pick on. A bounds source
may itself pick.
`view.PickObjects` checks the Gameplay residency of each hit after that, so a region that the bounds source loads or
unloads counts at once.

The overload with trailing `TileObjectCut(field, archetypeIds)` clips each opted-in object's OBB interval
against the field's represented cell and height boundaries. A wholly cut interval is omitted, and a partial
interval reports its first visible point. The original overload is inactive. `view.PickObjects` supplies the applied field and
opted-in union itself. `PickSurface` rejects an opted-in walk-surface point inside the same field, allowing
farther terrain, water or walk surfaces to win.

### Camera boom probe (`TileWorldCameraProbe`)

`new TileWorldCameraProbe(view, bounds, blocks)` is the `ICameraBoomProbe` for a tile world. Hand it to
`FollowCamera3D.BoomProbe` and the camera boom stops at what the view draws instead of passing through walls and
roofs. `bounds` is normally `TileObjectBoundsCache.TryGetBounds` over the resolver the view draws with. `blocks`
is the consumer's rule for which archetypes stop the camera. Tags are game content, so the engine names none.

The probe tests opted-in object intervals against the applied cut after expanding their OBBs by its radius.
Cut branches cannot shorten the boom, including when its origin starts inside the inflated box.

- **Terrain.** `PickSurface` on the observer's plane, so drawn terrain, water and walk surfaces stop the boom and
  undrawn tiles do not. The hit distance is reduced by the sphere radius. Planes above the observer are not tested
  for terrain, and the camera's `GroundHeight` clearance stays the guard against grazing hits.
- **Pivot on the ground.** The ground pick counts both faces, so a pivot standing on the ground reports a hit at
  distance 0 for any boom. A hit within a millimetre of the pivot is that touching start, and the probe skips it by
  picking once more from a centimetre above the pivot. A boom rising away from the ground keeps its length. A
  downward boom stops at the pivot when `0.01 / sin(angle)` is within the radius, about 2.3 degrees at the default
  0.25 m radius. Shallower downward booms can extend, but the eye stays within a centimetre of the surface. Lift
  the pivot clear of the ground with `FollowCamera3D.PivotHeight`, which is the intended setup and saves the
  second pick.
- **Objects.** `PickObjects` on the observer's plane and the plane above it, where roofs stand, against every
  model box grown by the radius on each axis, which gives the boom a sphere's clearance rather than a ray's. Hits
  are presented to `blocks` in distance order across both planes. The first eligible hit stops the boom. A box that
  already contains the origin is skipped, so a subject pressed against a wall does not collapse its own boom. One call
  reads the document once, the ground, both planes and the roofs together, before it asks the bounds source or
  `blocks`. What these edit counts from the next call on, and both may call the probe themselves. Only the residency of
  a region is asked after the bounds source, as in `PickObjects`.
- **Roofs.** A roof `IsRoofHidden` reports hidden never stops the boom, whatever `blocks` says, because an
  invisible ceiling must never stop a camera. The authored archetype decides, as in object picking, not a look
  override.
- **Result.** The nearer of the terrain and object distances, capped at the requested length.
- **Cost.** One surface pick, two when the pivot touches the ground, and up to two object picks per call, and the
  camera calls once per computed eye. The probe keeps its arrays, so a call allocates no
  managed memory once they and the model bounds cache have warmed. Only a call from inside the bounds source or
  `blocks` makes arrays of its own. Object candidates walk resident region lists
  without iterator allocations. Not thread-safe, like the view it reads.

### Camera inside fade (`TileWorldView.CameraFade`)

A camera the world does not stop, through trees and props for instance, can end up inside a model and see nothing
but its faces. Set `view.CameraFade = new TileCameraFadeOptions { Eligible = archetype => ... }` and call
`view.UpdateCameraFade(eye, dt)` once a frame, after the camera has settled and before `Draw`. Every eligible
object whose drawn triangles contain the eye fades out of colour over `FadeSeconds` (default 0.15 s) and fades
back the same way once the eye leaves. Null, the default, turns it off and clears every fade, and a view with it
off submits exactly what it did before. `Eligible` is the consumer's rule, because tags are game content.

- **Inside.** An object contains the eye when the generalized winding number of any one of its shells there is at
  least 0.5 in magnitude, which tolerates the open, overlapping and inside-out shells low-poly models are made of,
  or
  when its nearest triangle is within `ClipRadius` (default 0.25 m), the near plane slicing a face from just
  outside. It keeps containing the eye until both fail by a further `ExitMargin` (default 0.15 m), so an eye
  resting on a surface does not flicker the object. An eye under a canopy, inside the model's box but outside its
  triangles, leaves it drawn.
- **Candidates.** Gameplay-resident objects on every plane, around the eye, through the effective archetype, so
  an override is tested as the mesh it draws. A point the applied interior cut removes from an opted-in archetype
  is not inside it, the rule picking applies. Animated foliage is never a candidate, because the ground-cover path
  it draws through does not honour the fade.
- **Geometry.** The triangles come from the resolver the view was built with, the parts its props draw, flattened
  once per archetype and grouped into shells, the triangles connected through shared corners welded by position.
  Judged as one sum, a shell exported inside out would cancel a correctly wound one it overlaps. The broad-phase box is measured from the same vertices, so box and triangles agree. Only an
  object whose box, grown by `ClipRadius + ExitMargin`, holds the eye is tested against its triangles, and
  `CameraContainmentTests` counts those tests. After an archetype's first test the per-frame path allocates
  nothing.
- **Drawing.** Prop layers, ungrouped ground props and ungrouped roofs all honour the fade. A partly faded
  placement queues its colour through the dissolve, without a shadow, and queues its shadow separately at the
  ordinary floor, because the dissolve threshold also discards in the shadow pass and would thin the shadow. A
  fully faded placement is shadow-only. A roof the roof rule hides stays hidden. In a prop layer a fade forces a
  mixed merge back to resident individuals, and a merge with no resident individuals ignores the fade rather than
  blanking every placement it carries. The target outline and the silhouette skip an object while it is faded.
- **Seams.** A configured fade makes prop-layer clusters require visibility-aware submission, so an owner that
  cannot honour it refuses at the first draw. `ITileWorldScene.DrawColourOnlyProps` defaults to drawing nothing,
  so an older scene seam hides a fading prop rather than drawing it solid.

### Real meshes (`GltfMeshResolver`)

`GltfMeshResolver(string rootDirectory, ITileMeshResolver? fallback = null, Action<string>? log = null)` is the
content-backed resolver. It maps an archetype's `MeshRef` and optional `LodMeshRef` to
`Path.GetFullPath(Path.Combine(rootDirectory, meshRef))`. Full and authored-LOD parts load through
`GltfLoader.LoadPartsWithMaterials`. Flattened HLOD sources load through `GltfLoader.LoadFlattenedAlbedo`.
Full, LOD and flattened results have separate caches per mesh reference. The two full `Resolve` overloads share
their entry, so an avatar drawn through `Resolve(meshRef)` and an archetype pointing at the same glb parse it once
between them, as do two archetypes sharing one `MeshRef`.
A `MeshRef` is authored RELATIVE with forward slashes (`kit/wall.glb`), normalized to the platform separator
here, and an already-absolute one is used as it stands. `PathFor(meshRef)` is public, for a tool that wants to
check a kit before a world is built. The cache is a plain dictionary, so resolve on one thread, as with the
greybox resolver.

Chain it over the greybox one and a half-authored kit still renders:

```csharp
var resolver = new GltfMeshResolver(kitRoot, new GreyboxMeshResolver(doc.TileSize, doc.PlaneHeight), log);
```

- **A missing full mesh or a loader throw falls back.** The line names the archetype (the path alone
  through `Resolve(meshRef)`, which has no archetype behind it), the resolved path and the reason, and then the
  answer is `fallback?.Resolve(archetype)`: the greybox box where the glb is not there yet, the real mesh
  everywhere else. With no fallback the answer is null, which the view already draws as its placeholder box with a
  line of its own.
- **Optional LOD and HLOD failures keep a visible representation.** `ResolveLod(archetype)` returns null for a
  blank, missing or malformed `LodMeshRef` without consulting the required-mesh fallback, so that archetype keeps
  LOD0. `ResolveFlatForHlod(archetype)` prefers flattened LOD1, falls back to flattened LOD0, and returns null only
  when neither loads. Available flattened sources remain usable by other archetypes in the layer. HLOD eligibility
  is decided per region-plane cluster from its detached placements. A cluster that places an unresolved type stays
  on individual geometry in both Gameplay and Decor, while another cluster using only resolved types still merges.
- **Failures are cached and diagnostics are bounded.** A failed cache entry does not probe disk again.
  Diagnostics deduplicate by load purpose and normalized path, so full parts, LOD parts, flattened LOD1 and
  flattened LOD0 can each explain their own fallback once without repeating for later archetypes or path aliases.
  What is not cached is the required full mesh fallback's answer, which belongs to the archetype rather than the
  reference. Both shipped fallbacks cache, so the same list still comes back.
- **An empty `MeshRef` is not a failure.** It goes straight to the fallback, silently, without building or
  probing a path, because an archetype nobody has modelled yet is an ordinary authoring state.
- **A `MeshRef` no path API will accept falls back too.** `Path.GetFullPath` throws on an embedded NUL, which a
  JSON catalog can carry, so the path mapping runs inside the same guard as the load. Nothing about bad content
  throws out of `Resolve`. `PathFor` is the unguarded form, for a tool that wants the exception.
- **There is no eviction, and kit textures are shared.** Cached parts live for the resolver's lifetime and a glb
  regenerated while the app is running is never picked up. Their material images are shared by identity across
  every piece that names them: an external image file is one image however many glbs reference it, and so is the
  same PNG embedded in many glbs. The resolver keeps each distinct image's encoded bytes once and its decoded RGBA8
  pixels only until a scene has uploaded them. The view's uploads go through the scene's material residency, so a
  kit uploads one texture per distinct image and `TileWorldView.Dispose` releases them. A game can assert this
  headlessly with `Scene3D.ResidentMaterialTextureCount`, or without a scene by counting distinct
  `DecodedImage.Identity` values across its resolved parts.

**A glb is drawn exactly as authored: nothing here scales, rotates or re-centres it.** So a kit piece has to meet
the same local-space contract `GreyboxMeshResolver.BuildMesh` builds to:

- **The origin sits at the footprint CENTRE, on the piece's own floor.** `AnchorPosition` puts the placement at
  the centre of the rotated footprint at ground height, so a mesh is centred in x and z with its base at y 0. A
  piece modelled with its origin at a corner lands half a tile off. That height is sampled once, at the centre,
  so a piece wider than a tile sinks at its uphill corners on a slope. Give it a skirt or foundation below y 0.
  The `KhaozEngine.TileWorld` README explains why the anchor is not the highest corner.
- **x is east, minus z is north, and 1 unit is 1 metre.** World z is minus tile z (`TileWorldSpace`), which is
  why the north face of a footprint is at `-z`.
- **y 0 is the floor of the piece's OWN plane, not the ground.** A wall is one plane tall (`doc.PlaneHeight`) so
  it meets the roof above it, and a roof sits at y 0 on its own plane, which is the plane above the walls it
  covers.
- **A wall hugs the `-x` face of its footprint at rotation 0**, and a corner wall adds the `-z` face, matching
  the greybox shapes, so a kit and the greybox stand-in read as the same world.

Colours come from the glb's own materials, or from per-vertex `COLOR_0`, which `GltfLoader` multiplies into the
material base colour. So a palette-painted kit needs neither textures nor a material per shade.

### Clearance meshes (`GltfTileMeshGeometry`)

`GltfTileMeshGeometry(string rootDirectory)` is the glb `ITileMeshGeometry` that
`TileWorldClearance.Check` reads archetype geometry through. A `meshRef` maps to a path exactly as
`GltfMeshResolver.PathFor` maps it for drawing, and the geometry is `GltfLoader.Load`'s, which needs no GPU, so
node transforms are baked and the mesh sits in the archetype's local metres the way it draws. It reads `MeshRef`
only, never `LodMeshRef`. Nothing throws over bad content: a blank or path-rejected reference, a missing file, a
loader throw and a load `ClearanceMesh` refuses each return false with a reason naming the reference and, once
there is one, the full path. Each load is cached per reference with the file's last write time and length, and
every ask re-stats the file and reloads when either differs, so an unchanged glb is parsed once and a re-export is
seen at the next ask. A missing file is probed again on every ask rather than cached. Only a reference that names
no usable path stays cached as a failure, since that depends on the reference alone. Only the named file is
stamped, so a `.gltf` whose external buffers or images change on their own keeps its old load. The cache is a
plain dictionary, so load on one thread.

## The scene seam (`ITileWorldScene`, `Scene3DTileWorldScene`)

Coverage creation, equipment staging and full-descriptor outlines forward to the same
`Scene3DAttachmentScene` delegate used for uploads. `CoverageResourceOwner` is the wrapped `Scene3D`.
A cache and binding over this wrapper, or two wrappers over that same scene, therefore share one owner.
Equipment loaded through another scene is refused. Custom tile-world adapters can remain ordinary
`IAttachmentScene` implementations without the coverage capability.

It also implements `IAttachmentDisplacedViewScene`, which extends `IAttachmentViewScene`. Both kinds of skinned
mesh view forward to the same delegate, so an [outfit](../KhaozEngine.Attachments.Render3D/README.md#outfits) can
hide covered triangles and lift parts when bound through this wrapper. Create them through the two
`CreateSkinnedView` overloads and release either through `ReleaseSkinnedView`. The wrapped scene owns
retirement at the next frame boundary.

`Scene3DTileWorldScene` also implements the optional `IAttachmentCoverageScene` capability from
`KhaozEngine.Attachments.Render3D`. `UploadAttachment(parts)` delegates transactional upload to
`Scene3DAttachmentScene`, returns an owning `IAttachmentMeshLease`, and retains the full-descriptor
`DrawMesh` path. `UploadSkinnedAttachment(parts)` returns an owning `ISkinnedAttachmentMeshLease`.
The capability forwards complete skinned descriptors, including material, dissolve, shadow flags and
motion keys, directly to Scene3D rather than using the legacy tile-interface fallback. Rigid and
skinned dissolved outline calls add to a caller-created `MeshOutlineGroup` through the existing
Scene3D paths. Headless scenes may implement the same optional capability with recording leases.
`ITileWorldScene` does not require it. Mixed sets use `loaded.Bind(map, hostMesh)` and either `Queue`
or `Span<AttachmentDraw>` descriptors. Consume borrowed garment palettes synchronously before the
bound view's next preparation or submission. The same caller-created outline group can hold the
body, rigid parts and garments. Dispose attachment caches or leases before disposing the scene.

Everything the view does to a scene goes through `ITileWorldScene`: `LoadMesh`, `UnloadMesh`, `DrawMesh`,
`DrawOverlayMesh`,
`LoadPropMeshes`, `UnloadPropMeshes`, `DrawProps`, plus the ground-material trio `LoadTileGroundMaterial`,
`UnloadTileGroundMaterial` and the `LoadMesh(mesh, material)` overload that binds a mesh to the tile-ground
pipeline, `LoadGround(prepared, material)` for a ground that a build finished (by default it uploads `prepared.Mesh`
through that overload, and the shipped scene copies the finished streams), `DrawWater(in WaterPlane)` for the water surfaces, and `DrawMeshSilhouette(handle, world, color,
widthMetres)` for the per-entity highlight rim (18.3.0). `BeginMeshOutline(color, widthPixels)` plus
`DrawMeshOutline(group, handle, world)` submit a multipart selected object as one screen-space union.
`DrawMeshDissolved(handle, world, dissolve, edgeWidth,
edgeColor)` queues a rigid mesh through `Scene3D`'s existing dissolve path with a white tint and opaque material.
`DrawOverlayMesh(handle, world)` reaches `Scene3D`'s translucent, unlit overlay pass. Its default implementation
throws `NotSupportedException`, so a legacy scene reports that it cannot provide translucency instead of silently
drawing an opaque mesh.
Tile-world body presenters share the seam's two `LoadSkinnedMesh` forms, `UnloadSkinnedMesh`, `DrawSkinned` and
`DrawSkinnedDissolved`. They expose `Scene3D`'s existing plain and glTF-material-map loads, solid and dissolved
draws, and unload. Every skinned default throws `NotSupportedException`. A legacy scene still compiles, then
refuses the call clearly because neither a rigid fallback nor a no-op can preserve a skinned body.
`DrawMesh(in RigidInstanceDraw)` and `DrawSkinned(in SkinnedInstanceDraw, boneMatrices)` carry a full draw descriptor,
motion key included, so a moving body reports its own motion to temporal rendering. The shipped adapter forwards them
whole. Their defaults fall back to the older draws, so an older scene keeps compiling and draws what it drew before.
The rigid default drops the key, the tint, the material, `ShadowMobility`, `CastsShadows` and `InvertShadowDissolve`, and does not
forward `DissolveComplement`. It draws nothing for a shadow-only descriptor. It also draws nothing for a complement
phase above one half with no dissolve. `Scene3D` shows no body for that draw, at most a shadow, so the fallback treats
it like a shadow-only draw. A shadow-only descriptor with `CastsShadows = false` throws
`DrawAdmissionArgumentException` with `DrawAdmissionRefusal.ShadowOnlyWithoutCasting`, `ShadowOnly`,
`CastsShadows` and `ParamName` set to `draw`. The scene's instance queue uses the same shared reason.
The skinned default keeps the tint, drops the key, the material and the shadow opt-out, and
still refuses the call on a scene without skinned meshes.
`CreatePropClusterOwner()` is the opt-in cluster seam. Its default throws `NotSupportedException`, so a custom
scene can continue to host an ordinary view and fails clearly only when `PropLayers` asks it for large-world
clusters. `Scene3DTileWorldScene` adapts the shared Terrain.Render3D `PropClusterRenderer` directly.
`ITileWorldPropClusterOwner.DrawWithVisibility` adds generation-aware visibility and placement counts. Its default
keeps the old `Draw` path for uncontrolled layers and returns no counts. Roof layers require the new capability
and throw on an older adapter instead of exposing hidden geometry.
The older optional members remain default interface implementations, so an implementation written before
textured ground, water, silhouettes or rigid dissolves existed keeps compiling. It draws untextured ground, no
water, no rims, and a solid body where a dissolve was requested. The view's own door is
`TileWorldView.SetSilhouettedObject(long objectId, Color color, float widthMetres = 0.05f)` /
`ClearSilhouettedObject()`: the flagged object's parts re-draw as hulls at the exact prop transform every
frame, resolved by id per frame from the loaded regions, and an id nothing loaded holds is a quiet no-op that
self-corrects when its region streams in. The hull reads the per-object archetype override below, since one built
on the authored archetype while the prop draws an overridden one sits on a different anchor and floats beside the
mesh it is outlining. Individual outlines and silhouettes also forward the layer's cut flag and applied
field, so their border follows visible geometry. Merged outlines explicitly remain uncut. The new trailing
cut-flag overloads on `ITileWorldScene` forward to the existing methods by default for compatibility.
`TileWorldView.SetOutlinedObject(long objectId, Color color, float widthPixels = 1.25f)` and
`ClearOutlinedObject()` use the pixel-width grouped path. Every active part shares one group, so part overlap
cannot produce interior borders. Clustered objects follow the same full-to-LOD1 dissolve decisions as the
ordinary prop renderer. During the HLOD handoff, an on-demand mask mesh comes from
`PropHlod.BuildPlacementMesh`, which runs the canonical cluster weld over every placement before retaining the
selected placement's triangles. The selected border therefore follows the live merged geometry without adding
object IDs to the retained HLOD draw. The live mesh comes from the native merge, whose sums never fuse, so the two
can differ by the last bits of a position, and by the averages of two cells where a vertex lies on their border.
It is shaped exactly on what `Scene3D` and the prop renderer
already offer, because its job is to let the view's bookkeeping run without a device, not to add an abstraction of
its own. `Scene3DTileWorldScene` is the shipped implementation and forwards straight through, and a test drives a
recording fake, which is how every view and residency rule is covered headless.

## The view (`TileWorldView`, `TileWorldViewOptions`)

`new TileWorldView(scene, doc, catalogs, resolver, options)` uploads the ground material set and one mesh set per
catalog archetype up front, so a region load is placements alone.

- **The ground material set is uploaded once and shared.** `TileWorldViewOptions.GroundMaterials` is the hook, and
  null builds one from the catalogs with no texture loader, which is every material as a flat colour layer. The
  view points `Options.Mesher.Slots` at whichever set it ends up with, because the slots a vertex names only mean
  anything against the set the mesh is drawn with, and it reads back as `GroundMaterials`. Every mesh is then built
  from a copy of `Options.Mesher` taken at construction, so a later change to it reaches no mesh of that view and
  cannot leave a seam against an older one. Build a new view to change it. Every region-plane mesh
  goes up bound to it, and `Dispose` frees it.
- **Large-world prop layers are opt-in and disjoint.** `TileWorldViewOptions.PropLayers` defaults empty, preserving
  ordinary `PropDrawRadius` submission. Each `TilePropLayerDefinition` names a stable `Id`, a non-empty set of
  `ArchetypeIds`, `DrawRadius`, `LodDistance`, `LodCrossfadeWidth`, `HlodDistance`, `HlodCrossfadeWidth`,
  `HlodWeldCell`, and `CastsShadows` (default true). Construction rejects missing archetypes, duplicate layer IDs,
  duplicate archetype selection, non-finite or negative tuning, and a LOD or HLOD distance past
  the draw radius. A layer selects either only catalog roofs or no roofs. Mixing them fails before upload.
  `TilePropLayerArgumentException` carries `TilePropLayerRefusal.RoofAndOrdinaryMixed`, `LayerId`,
  `RoofArchetypeId` and `OrdinaryArchetypeId`. Roof layers cannot enable `CutInsideInteriors`.
  When HLOD is enabled, its positive distance must also be greater than `LodDistance`.
  A selected object leaves the ordinary prop list and enters exactly one `TilePropLayerSnapshot`, so it cannot
  double-submit. `TileRegionProps` publishes these detached, object-ID-ordered batches with region, plane and
  content generation. Worker builds never read the live document, override table, resolver cache or scene.
- **Roof layers keep the roof rule at every distance.** Layer snapshots retain object IDs, planes and footprints.
  `RoofMode` and the observer's connected interior drive the same predicate as ordinary roofs. Visible individuals
  use the layer's LOD and HLOD fades. Hidden individuals keep the same transforms and fades as shadow-only
  casters when `CastsShadows` is true. An all-visible cluster draws its merged colour handle. An all-hidden cluster
  draws its merged handle shadow-only. A partly hidden cluster uses resident individuals without the HLOD fade
  floor, or merged shadow-only if individuals are unavailable. Merged colour never exposes hidden roofs.
  Roof clusters survive Decor residency, and neither pass queues anything beyond the layer's `DrawRadius`.
  Selected outlines share the draw's effective representation decision, source generation and fade floor,
  including the individual fallback after a failed HLOD rebuild. Only colour-submitted roofs receive outlines.
  Non-roof snapshots carry no roof footprints, and warmed layer
  visibility checks allocate no managed memory per frame.
  Use separate structures and roof layers with `LodDistance = 0`, `HlodDistance = 192`, `HlodCrossfadeWidth = 32`,
  `DrawRadius = 576` and `HlodWeldCell = 0` to merge buildings without welding their straight edges.

- **Water is queued every frame, collected once per mesh.** `Draw` calls `DrawWaterPlanes()` after the ground and
  the props unless `TileWorldViewOptions.DrawWater` is false, and
  `TileWorldViewOptions.WaterLook` (default `TileWaterLooks.River`, null for the scene's own water settings) is
  the look every plane carries. Both knobs are on the OPTIONS rather than on the view, so a caller that never sees
  the view (`TileWorldSnapshot`, the `ke-tileedit` render verbs) can still set them. The planes of a region-plane
  are collected once and cached against the MESH handle they were collected with, so a frame that changed nothing
  is a walk over the loaded regions and one submit per plane: a remesh always comes back under a fresh handle
  generation, and every edit that can move a water tile or a corner height is exactly an edit that remeshes. Turn
  `DrawWater` off and call `DrawWaterPlanes()` yourself to put the surfaces at another point in your frame.

- **Authored foliage is cached per resident region.** `TileFoliageSurface` bilinearly samples a layer's
  world-metre density raster. Height and normal come from the same `TileTriangulation` triangle and interpolated
  lattice values as the rendered ground, then the surface rejects absent regions, disallowed visible materials,
  water, configured interiors and upper roofs, same-plane solid footprints and same-plane tagged door clearances.
  Shaped overlays use `TileTriangulation`, so only the painted part changes the visible material. Non-solid
  decorative objects remain eligible. `LoadRegion` builds `GroundCoverInstance` values once in a
  `GroundCoverBatch` with cached range bounds. Dirty flushes rebuild affected caches and `UnloadRegion`
  drops them. Distant ranges are rejected before individual placements are visited. `GeneratedCoverCount` and `LastDrawnCover` expose the
  cached and submitted counts.
  Under a residency profile the cover is built off the frame thread, so it can appear some frames after its ground.
  The native library expands the plants from the published world. Where only the managed rules serve a region, the
  frame thread captures the ground around it and the build runs those rules. A rebuild whose plants are the ones
  already shown keeps them, with their uploaded batch. With `UseGpuBatches` the worker also lays out and packs the
  draw batch, and a batch whose models, motion or policy changed meanwhile is built again instead of shown. Live `TileWorldViewOptions.GroundCover` settings control distance, quality,
  distant thinning, fade mode, per-instance fade width and shadow policy without regenerating positions. A world with no foliage performs no
  distribution work.

- `LoadRegion` / `UnloadRegion` build and free every plane of one region. Loading a region that is already loaded
  rebuilds it, so it doubles as a whole-region refresh. `LoadedRegions` is a snapshot, safe to walk while loading
  or unloading, and `LoadedRegionCount` is the count. The snapshot allocates on every read, so a per-frame caller
  uses `CollectLoadedRegions(into)`, which fills a reused `List` or `HashSet` and allocates nothing once warm.
- `MarkDirty(region, plane)` queues one region-plane. `MarkDirty(worldRect, plane)` is the edit-facing overload: it
  grows the rect by `DirtyRegionMargin` (2 tiles) before turning it into region marks, because a corner height is
  shared by four tiles, a lattice normal is a central difference reading one corner further, and a corner colour
  averages the tiles meeting there, so an edit one tile inside a border genuinely changes the NEIGHBOUR's mesh.
  Active same-plane door clearances extend the ground-cover reach beyond that fixed mesh margin when needed.
  Marks coalesce, so a stroke that touches the same tiles a hundred times remeshes each region-plane once.
- `Flush()` rebuilds queued region-planes oldest first, up to `MaxRebuildsPerFlush` (default 16) of them, and
  `PendingRebuilds` counts what the budget deferred to the next call, and with an authored bed also the marks that
  wait for the ground of an earlier mark. `Flush(int)` overrides the budget for one call, and `int.MaxValue` is the
  settle-now form a loading moment wants for directly loaded regions. The budget bounds UPLOADS, not mesher CPU: a
  rebuild that produces no mesh does not spend it. A rebuild that THROWS is dropped along with everything completed
  ahead of it, so that region-plane keeps its previous mesh instead of being retried every frame. These rebuilds run
  on the calling thread only for directly loaded regions. A region kept by `TileRegionResidency` is never
  meshed in `Flush`. Each mark submits detached ground to the background queue and spends one unit of budget. A
  gameplay region also requests its cover once per region per drain, while a decor region submits coarse ground only.
  The previous mesh and cover keep drawing until their replacements apply. So `Flush(int.MaxValue)` no longer settles
  profile ground. Only `TileRegionResidency.PrimeAround` and explicit offline `SettleForCapture` calls build profile
  work on the calling thread. With an authored bed `Flush(int.MaxValue)` does not drain the marks of such a region
  either. The next mark waits in `PendingRebuilds` for the ground of the mark before it, which lands in `Draw`, so
  calling `Flush` again and again cannot empty the queue. Keep calling `Draw` for progress, or call `SettleForCapture`
  offline.
- Under a residency profile, one `Draw` takes over finished ground and cover up to about 8 MiB of upload, ground
  first, and always at least one piece, which is the planes of one region's ground or one region's cover. The rest
  applies in later frames, so a border crossing with dense cover takes several, and cover waits while new ground
  keeps arriving. `SettleForCapture` applies everything, and `PrimeAround` applies the ground it settles without
  this limit.
- `Draw(focus)` flushes, then queues every loaded region: each plane's ground mesh at its world transform, that
  plane's ground props, and its roofs. `focus` is the point the prop draw radius (`PropDrawRadius`, 96 m) is
  measured from, which is the camera subject rather than the observer tile.
- **The roof rule, one building at a time.** `Observer` is the tile the rule is judged from and `ObserverIndoors`
  reports whether that tile carries `TileSettings.Indoors`. Standing indoors hides the roofs that sit on a plane
  ABOVE the observer's own AND cover the observer's own INTERIOR, which is the 4-connected flood fill of indoor
  tiles seeded from the observer's tile. So the storey the observer is on keeps its props, the ceiling between
  them and the camera goes, and the building next door keeps its roof. `IsRoofHidden(footprint, plane)` is the
  roof predicate. `IsObserverInterior(tile)` exposes the same read-only, plane-aware set for ambience, minimaps,
  path rules and lighting without depending on `RoofMode`. `InteriorTileCount` reports the size of the set.
- **A hidden roof still CASTS.** Whatever `RoofMode` takes off the screen is queued through
  `ITileWorldScene.DrawShadowOnlyProps` instead of dropped, so it writes depth for the key light and draws no
  colour and the room under it stays shaded. `LastShadowOnlyProps` counts those, apart from `LastDrawnProps`,
  which stays the visible total. Both counters include roof layers, and a merged handle counts its represented
  placements once even during a complementary transition. Ordinary roofs cull on the same focus and
  `PropDrawRadius`, and a hidden roof still
  draws no silhouette and no target outline.
- **`RoofMode`** picks between `RoofVisibility.Interior` (the default above), `AlwaysVisible` (nothing is ever
  hidden, the map-authoring view) and `AlwaysHidden` (every roof on every plane goes, the OSRS "roofs off"
  setting, and the pre-18.10.0 indoor behaviour applied unconditionally). Wire it to the player's setting.
- **The interior fill is bounded** at `MaxInteriorTiles` (4096). A world that flags a whole region indoors by
  mistake would otherwise cost tens of thousands of settings reads on the frame the observer walks into it, so
  the walk stops there and every tile it did not reach is outside the interior: the failure direction is a roof
  left visible, never a stalled frame and never a throw. `InteriorTruncated` says it happened and
  `TileWorldViewOptions.Log` gets one line for the view's life.
- The interior is refilled lazily when the observer's TILE changes, when the indoor flag under a stationary
  observer flips, or when a same-plane dirty area touches the current set or its one-tile growth edge. A truncated
  fill conservatively refills for every same-plane mark because its omitted bounds are unknown. `MarkDirty` is the
  only edit channel the document has, so an editor painting `Indoors` gets the new interior on the next draw.
- **Per-object archetype overrides.** `OverrideArchetype(objectId, archetypeId)` draws one placed object as a
  different archetype, `ClearOverride(objectId)` puts it back, `ClearOverrides()` drops the lot,
  `TryGetOverride` reads one and `ArchetypeOverrideCount` counts them. The DOCUMENT is untouched, which is the
  point as much as the cost is: a client that swapped the archetype on its own world copy would answer every
  later pick, reach test and save out of the edit. Wire it straight to
  `TileWorldClient.ObjectStateChanged` / `ObjectStateCleared` to draw a chopped tree as a stump, and note it is
  not woodcutting-shaped: a damage state, a seasonal or day-night look and an editor's preview of a swap all
  ride it.
- **An override rebuilds one placement, never the ground.** `TileObjectProps.TryReplaceObject` recomputes the one
  object's anchor and splices it into the region-plane's placement list, with no remesh and no upload, because an
  archetype swap moves no vertex and no height. On a 931 object region-plane that is 0.016 ms, against 0.58 ms
  for a full prop rebuild and 31.6 ms for the region-plane remesh a `MarkDirty` plus `Flush` would have paid. It
  falls back to rebuilding that region-plane's PROPS (still no remesh) for the three ORDER questions it cannot
  settle: the object has no entry in this region-plane, the new archetype does not resolve, or the swap changes
  whether the object is a roof. A selected-layer override also replaces that region-plane snapshot, increments
  its generation and invalidates the cluster. A stale worker result is rejected before GPU upload, so a chopped
  tree cannot replace a newer stump with its old HLOD.
- An override for an object no loaded region holds is RECORDED and applies when the region streams in, the
  `SetSilhouettedObject` contract, so a server message that beat its region is not lost. One naming an archetype
  the catalogs do not hold draws nothing for that object, the same answer an unresolvable authored archetype
  already gets.
- **An override changes what is DRAWN and nothing else.** The document is untouched, so the server's target
  resolution and its baked collision map still read the AUTHORED archetype: an object drawn as a stump still
  answers an `Interact` as the tree and still blocks what the tree blocked. Refusing the action server side and
  suppressing the menu row client side are the game's,
  https://github.com/APKiwiOrg/KhaozEngine/issues/823 is the engine follow-on.
- The splice is O(placements on the region-plane) and copies the affected list, so N changes in one snapshot
  cost N splices rather than one. Fine at the rate a game depletes resource nodes, worth knowing before driving
  a whole-region seasonal swap through it: call `TileObjectProps.Build` once instead. There is no batch door.
- `Dispose` cancels and drains the background queues, releases region ground, cover and cluster state, frees the
  optional LOD uploads and every archetype mesh set, and disposes the shared cluster owner. The scene is not owned.
  With `Scene3DTileWorldScene`, it is safe to dispose the view after the scene, including after a snapshot capture.
- The view tries each queued release of a handle once, whatever another one throws. When only releases throw, the call
  completes and then throws the first of these failures. So the region is gone after `UnloadRegion`, the new region is
  loaded after `LoadRegion` unless a scene callback has unloaded it, and `Draw` has submitted the whole frame. A
  failure of the upload of new ground or water comes out instead, and so does any failure of a `LoadRegion` that no
  scene callback started. Any other failure can be replaced by the one of a release.
  - A `LoadRegion` that fails while it prepares or uploads the new region leaves it unloaded. One that fails in
    overlapping work after the swap does not undo the swap.
  - The merged mesh of a prop cluster that a rebuild replaces is not covered. It is released where the finished build
    is applied, and a throw there ends the call, in `Draw` before any ground is drawn. Do not load a region from a
    release either, because the meshes of that load can be lost. https://github.com/APKiwiOrg/KhaozEngine/issues/2457
    tracks both.

## Animated authored foliage

`TileWorldViewOptions.GroundCover.UseGpuBatches` enables persistent GPU cover with
`FadeMode = GroundCoverFadeMode.HeightScale`, including casting cover. `GroundCover.MotionProfiles`
and `GroundCover.ModelCastsShadows` are model-keyed overrides for short cover. Missing entries use
Blade motion and global `GroundCover.CastsShadows` (false by default). The CPU fallback ignores these
maps. The view releases retained batches on rebuild, unload and disposal through
`ITileWorldScene.ReleaseGroundCover`, whose default is a no-op for existing scene implementations.

`AnimatedFoliageArchetypes` selects authored ground-prop archetype IDs for the same foliage shader.
It remains the only selection, and is empty by default. Selected props keep their authored transforms,
ordinary `PropDrawRadius` and full density. Turning short cover off does not hide them. Wind settings,
including `WindFadeBladePixels`, and up to four `GroundCover.Interactors` are shared with short cover.
The host advances `Scene3D.EffectTimeSeconds`.

`AnimatedFoliageStyles` maps exact authored IDs in that selection to
`AnimatedFoliageStyle(FoliageMotionProfile Motion, bool CastsShadows)`. It starts empty and refuses
null. A selected archetype without a style uses `FoliageMotionProfile.Blade` `(1, 0.65, 1, 0)` with
casting off, independently of short cover's global casting. A style outside the selection or not
exactly naming an authored selected archetype throws `AnimatedFoliageStyleArgumentException` with
`Reason = AnimatedFoliageStyleRefusal.StyleOutsideSelection` and `ArchetypeId`. Selected
archetypes sharing a catalog mesh reference or any resolved multipart mesh handle must have the same
effective motion and casting style, including omitted defaults. A conflict carries
`AnimatedFoliageStyleRefusal.SharedMeshStyleConflict`, `FirstArchetypeId` and `SecondArchetypeId`.

```csharp
options.AnimatedFoliageArchetypes = new HashSet<string> { "grass_tall", "bush" };
options.AnimatedFoliageStyles = new Dictionary<string, AnimatedFoliageStyle>
{
    ["bush"] = new(new FoliageMotionProfile(0.3f, 0.15f, 0.4f, 0.035f), CastsShadows: true),
};
```

Use IDs from your own catalogs. Styles are detached snapshots, validated before submission and
compared by value each draw. Changing the selection or a style, including mutating a supplied map,
invalidates only the cached splits that draw a changed archetype. Other splits keep their retained
batches. Removing a style restores Blade motion and casting off. Overrides
and dirty rebuilds also invalidate affected splits. Short-cover motion/casting maps do not override
selected props' styles. This changes presentation only, with picking and collision left to world data.

Feed `FoliageInteractor.Agitation` from one retained `FoliageAgitation.Update(position, deltaTime)`
tracker per actor. Agitation defaults to 0 and accepts finite values in `[0, 1]`. The helper defaults
are 2 m/s reference speed, 0.6 s settle time and 5 m teleport reset distance. Shiver runs at 14 rad/s
and uses the strongest single interactor, settling to rest when movement stops. Profiles and their
coefficient ranges are in [Render3D's foliage reference](../KhaozEngine.Render3D/README.md#persistent-grass-and-foliage).
Retained instances use 96 GPU bytes each, with 288-byte uniform payloads in 512-byte slots.
Casting cascade shadows follow animation and alpha cutout. Point-light shadows draw at the authored
rest pose, lazily allocating 128 GPU bytes per casting instance for the caster-only proxy stream when
point shadows need it. Non-casting foliage allocates no such stream.

## Streaming (`TileRegionResidency`, `TileRegionResidencyProfile`)

`TileRegionResidency(source, view, profile)` keeps a square ring of REGIONS resident around one observer tile,
materialising each through a `TileWorldSource` and handing it to the view.
`TileRegionResidencyProfile(GameplayRadius, DecorRadius, UnloadRadius, MaxLoadsPerUpdate = 2)` tunes it. Its radii are
inclusive and count regions at Chebyshev distance, so a radius of 1 is the 3x3 block around the observer's own region.
A square ring reaches equally far in every direction, while a round one of radius 1 leaves out the diagonal neighbour,
which the observer can stand right against.

A resident region is in one of two states. `Gameplay` carries full ground, ordinary props, LOD0 and LOD1, picking
bounds, water and the existing interactive view behavior. `Decor` carries
`TileGroundLod.Coarse4` and selected far prop clusters without ordinary prop batches, cover or picking. `Unloaded`
retains no region snapshot or GPU handle. `GameplayRadius < DecorRadius < UnloadRadius` is required, and
`MaxLoadsPerUpdate` is at least 1. An already resident region remains `Decor` through `UnloadRadius`. That band is the
hysteresis that stops an observer pacing a border from loading and unloading the same column on alternate frames.
The two states have no such band between them, so a region past `GameplayRadius` turns to decor at once. The source
still materializes whole authored regions. These states choose only the client representation and do not change the
world format, collision, navigation, simulation, replication or hashes.

- `Update(observer)` drops what has fallen past `UnloadRadius`, moves regions between the two states, then loads up to
  `MaxLoadsPerUpdate` of what is missing inside `DecorRadius`, nearest first with a deterministic tie-break. A settled
  update allocates nothing. `Resident` snapshots the resident set and `CollectResident(into)` fills a reused buffer
  instead.
- `PrimeAround(observer)` loads the whole ring ignoring the budget, which is what a teleport needs. It then settles
  synchronously only what would otherwise draw a hole: full ground for the regions it loaded from `Unloaded` straight
  into gameplay, and for the already gameplay neighbours whose borders any arrival dirties (the `DirtyRegionMargin`
  ground reach). A neighbour promoted by the same prime is not settled. A prime with no arrivals builds nothing on the
  calling thread. Promotions, coarse ground, HLOD and every cover build, arrival cover included, stay on the budgeted
  background path. A teleport therefore restores the interactive ground immediately, and arrival cover lands a few
  frames after its ground.
- **Promotion.** A `Decor` region that moves into the gameplay radius, through
  `Update` or `PrimeAround`, builds its full ground and its cover in the background. Its coarse ground and far
  clusters keep drawing until the full ground replaces them, so a promotion never shows a hole. A promotion
  marks no neighbour for remeshing. With `AuthoredBed`, the worker proves the promoted ground's water and the
  beds that read it before they switch together, and a demotion keeps the full ground and its water until the
  coarse ground replaces both. A synchronous load, a settled prime arrival and an offline capture finish their
  proofs before returning.
- Ground, cover and HLOD CPU work runs on background workers. Ground is meshed from a leased version of the
  world, which the view publishes first unless an edit step runs. Cover reads a lease too, or a detached snapshot where
  only the managed build serves the region, and HLOD reads detached snapshots. A world
  the hand-over refuses, such as one whose loaded regions have another plane count than `PlaneCount`, throws a
  `TileWorldException` before the view changes. Completed generations are
  applied on the scene thread, with ready water proofs first, cover behind all ready ground, and the nearest region first
  within each priority. Full ground, cover, coarse ground and HLOD have independent caps. Water proofs share the apply budget
  of full ground. A generation stamp rejects a result whose region was demoted, unloaded or reloaded since it was asked
  for. A pure focus move reuses accepted clusters. Replacement failures keep the last accepted HLOD handle.
  Initial failures retry three times, log once, and keep individual geometry where it is resident.
- With `WaterDepthMode.AuthoredBed`, ground CPU results pair the uploaded mesh with an internal immutable
  `TileGroundSurfaceSnapshot`. It copies position-only vertices and original 32-bit indices, retaining the actual
  LOD and world transform. Strict height provenance and topology inputs belong to emitted tile or coarse-block
  index ranges, including feather children and zero-output decisions. Overlapping topology footprints share one
  immutable coordinate grid. Detached optical builds preserve known-unloaded manifest entries, and admission
  validates captured inputs against live state. Default `SceneDepth` builds create no optical payload or audit,
  and retain no accepted optical source. Their detached requests carry the same fixed choice as synchronous
  builds. The depth mode is captured at construction. Changing it requires disposing and recreating the view.
  An opted-in null mesh has a known-empty snapshot. In a region present in the manifest, a missing snapshot is
  unavailable or unprepared ground, never a manufactured empty source. Audit ranges use widened exclusive edges and
  retain the complete required footprint. Any portion outside signed tile coordinates makes that range optically
  unrepresentable, while valid interior ranges and legacy mesh construction remain usable. Check representability
  before interpreting missing-region diagnostics, then check availability separately from currentness.
  `HeightAt` retains its bilinear contract.
- The `AuthoredBed` field contract, its refusals and its diagnostics are under
  [Authored optical beds](#authored-optical-beds).
- **Streaming a region dirties its dependants** in both directions. Ground meshes rebuild across their fixed
  border reach. Ground-cover caches also rebuild where a streamed solid footprint, upper roof or tagged door can
  change eligibility, including regions reached by the door clearance.
- A DIRTY region is never dropped: unloading one with unsaved edits would throw, so it stays resident as decor past
  the ring and says so through `Log`, once for each stay out there. Regions the manifest does not list are skipped and
  do not spend the budget.
- A torn region file throws `TileWorldException` straight out of `Update`, with
  `TileWorldRefusal.RegionHashMismatch`, `Region`, `SourceName`, `ExpectedHash` and `ActualHash`. A world whose
  files no longer match what wrote them is not something a streaming loop should paper over by drawing a hole.

The first shared one-metre-tile profile is:

| Stage | Range | Representation |
|---|---:|---|
| LOD0 | 0 to 56 m | Full textured parts |
| LOD crossfade | 56 to 72 m | Complementary LOD0 and LOD1 dissolve |
| LOD1 | 72 to 176 m | Authored simplified parts |
| HLOD crossfade | 176 to 208 m | Individual LOD1 to region HLOD |
| HLOD | 208 to 544 m | One welded mesh per region and layer |
| Exit fade | 544 to 576 m | HLOD dissolve to empty |

Configure it with draw radius 576 m, LOD distance 64 m with 16 m crossfade, HLOD distance 192 m with
32 m crossfade, HLOD weld cell 1.5 m, gameplay radius 4 regions, decor radius 10 regions and unload radius
12 regions. Without prop layers, props keep their ordinary 96 m draw radius. HLOD never supplies a
pick identity. Picks use individual authored objects inside the gameplay ring, with the applied interior
field filtering opted-in object and walk-surface hits. Collision and interaction retain full authored data.

## Headless capture (`TileWorldSnapshot`)

**Consumer-owned scenes.** Call `TileWorldView.SettleForCapture(RegionCoord focus, Vector3? interiorFocus = null)`
on the view's scene thread before the first offline frame and again after loading or unloading regions or
announcing edits. It blocks until queued ground (Gameplay and Decor), Gameplay ground cover, selected prop
layers and their HLOD meshes, and the opted-in interior cut have built and applied, ignoring the windowed
apply budgets. It uses the currently loaded regions and does not load or unload a region, move the camera,
change its field of view, set `Observer` or render a frame. `focus` orders result application by region proximity.
`interiorFocus` is the world-space camera subject for the interior-cut window, defaulting to the centre of
`focus`. Repeating the call without changes retains the applied meshes and cover.

For a camera move within the same loaded region set, use `SettleInteriorCutForCapture(Vector3 focus)` before
each offline draw to synchronously publish any required interior-cut recentering without rebuilding ground,
cover or selected props. It does nothing when interior cutting is disabled. Both calls are for offline and
headless captures only. Never call either from a windowed frame loop. Ordinary residency `Update`,
`PrimeAround`, `Flush` and `Draw` retain their existing background and budgeted behavior.

```csharp
using var view = new TileWorldView(scene, doc, catalogs, resolver, options);
foreach (RegionCoord region in captureRegions)
    view.LoadRegion(region);
view.SettleForCapture(focusRegion, cameraTarget);
// In the offline capture callback, after updating the camera target:
view.SettleInteriorCutForCapture(cameraTarget);
view.Draw(cameraTarget);
```

Two single-image RGBA8 captures over `Render3DSnapshot`, both building a throwaway view, loading the regions the shot can see,
flushing ground rebuilds before the first frame, and rendering `CaptureFrames` (2) frames so nothing that
warms up over a frame is read back cold. Needs a headless GPU device.

- `CaptureTopDown(doc, catalogs, resolver, rect, plane, pxPerTile, options, configureScene, drawFrame)` is the orthographic
  map shot: the image is exactly `rect.Width * pxPerTile` by `rect.Height * pxPerTile` and one tile is exactly
  that many pixels square, set outright rather than framed, because a fit margin turns an exact scale into an
  approximate one. North is UP and east is RIGHT (`TopDownAzimuth` 0). `plane` chooses whose corner heights size
  the clip band, not what is drawn: every plane of every loaded region is drawn, and the observer stands on the
  top plane so the roof rule shows every roof.
- `CapturePerspective(doc, catalogs, resolver, eye, target, width, height, observer, options, configureScene, drawFrame)`
  shoots from an eye toward a target in world metres at a 60 degree vertical field of view, loading every region
  within `PerspectiveRegionRadius` (3) of the target's region. `observer` defaults to the tile under the target on
  plane 0, so a shot aimed inside a house hides that house's roof.
- `configureScene` runs LAST inside the capture's setup, so a caller's lighting, post or camera changes win over
  everything the helper set.
- `drawFrame` runs after the tile-world view on every captured frame, after `Scene3D.Begin` has cleared transient
  draw queues. Use it for actors, debug geometry and other caller-owned scene draws that belong in the snapshot.
- Both need the document's regions MATERIALISED first, through `TileWorldFile.Load` or
  `TileWorldSource.EnsureLoaded`. A region the document does not hold is skipped rather than loaded, so a lazily
  opened world captures only the regions resident at the time and the rest come out as void.

`CapturePerspectiveSequence(doc, catalogs, resolver, eye, target, width, height, frames, onFrame, ...)`
reuses one scene and view for the whole sequence. `frames` includes `warmupFrames`, whose readbacks are
skipped once at the start, and both callbacks use the rendered frame's zero-based index.
`onFrame(frame, capture)` receives independent RGBA8 bytes, dimensions and backend.
`configureScene` runs once and `drawFrame(scene, frame)` adds transient actors after the world on every frame.
For a moving camera, supply `cameraFrame: frame => (eye, target)` in world metres. It runs once per frame,
including warm-up, before the world draws. It updates the camera and prop focus, retains overlapping regions,
unloads regions outside the ring and settles newly visible materialised regions before capture.
Selected prop-layer builds settle too, so their ordinary frame apply budget cannot leave capture gaps.
The roof observer follows the target on plane 0 unless a fixed `observer` was supplied.
Keep the document and catalogs unchanged during capture. Camera poses must be finite and distinct.
Without `cameraFrame`, the initial pose is fixed and `configureScene` can still replace the camera. Use `CapturePerspectiveSequenceWithGpuTime` for per-frame GPU execution time when available.

## Tests and goldens

CPU tests and the four `[GpuFact]` goldens both live in `KhaozEngine.Render.Tests/TileWorld/`, the repo norm
(`GoldenCompare` is internal to that assembly). `tileworld_greybox` is the perspective shot with the observer
INSIDE the house, so it locks the roofs-hidden half of the rule, and `tileworld_topdown` is the map shot with the
observer above the world, so it locks the roofs-drawn half. `tileworld_textured` is the greybox world again under
a generated two-colour checker set, which is what holds the texture array, its mip chain and the per-layer tiling
rate, and `tileworld_river` is a carved channel with dirt banks, which holds the water pass (with `DrawWater` off
the same shot renders the channel as a flat blue ground strip). All four pass a flat background through
`configureScene`
(no starfield, no outline), so the comparison grid spends its cells on the tile renderer rather than on a
procedural sky. Golden images live in `KhaozEngine.Render.Tests/Gpu/goldens/`, one file per backend, and a new or
rebaked golden must be baked on Metal and Vulkan through the `cross-platform-gpu.yml` `bake=true` dispatch before
it can gate, or a Metal-only bake turns `main` red on every other backend.

Cut-aware object and walk-surface picks use `ITileWorldScene.InteriorCutFrame` from the current picture.
`Scene3DTileWorldScene` supplies the live scene origin. A custom scene supplies the same frame it used for
its interior cut uniforms. The default frame and the frameless core query overloads use origin zero.

## TileWorld render refusals

`AnimatedFoliageStyleArgumentException`, `TileGroundMaterialSetArgumentException` and
`TilePropLayerArgumentException` derive from `ArgumentException`. `TilePropLayerRangeException` derives from
`ArgumentOutOfRangeException`. Each carries a non-null `Reason` and preserves `ParamName` and any `ActualValue`.
Optional identifiers are null when that reason does not use them. Messages remain developer prose.
Shared steep-band rules forward `TileGroundSteepArgumentException` from Render3D without translation.
Catalog companion and relief checks in `TileGroundMaterials.Build` delegate to `GroundMaterialSteepRules` and
`GroundMaterialReliefRules` and throw `TileWorldException` with the core `TileWorldRefusal` reason, `SourceName`
equal to `ground material set`, `MaterialId`, `MaterialName` and the applicable companion, band, `Field` and
`Value` identifiers, before any map decodes. See the [core refusal table](../KhaozEngine.TileWorld/README.md#refusals)
for the seven steep and five relief reasons. A hand-built set forwards `TileGroundReliefArgumentException` from
Render3D without translation.

| Reason | Refused input | Identifiers |
|---|---|---|
| `TileWorldRefusal.GroundMaterialLayerLimitExceeded` | a catalog with too many materials for one set including its reserved layer | `MaterialCount`, `MaximumMaterialCount` |
| `TileWorldRefusal.GroundMaterialTextureSizeMismatch` | a map whose dimensions differ from the first map of its size class (albedo and height, or normal and roughness) | `MaterialId`, `MaterialName`, `Field`, `Width`, `Height`, `ReferenceMaterialId`, `ReferenceMaterialName`, `ExpectedWidth`, `ExpectedHeight` |
| `TileWorldRefusal.GroundMaterialTextureSourceMissing` | a relative map path on a catalog with no source file | `MaterialId`, `MaterialName`, `TexturePath`, `Field` |
| `TileWorldRefusal.ColourNull` | a null authored colour | none |
| `TileWorldRefusal.ColourShapeInvalid` | a colour without the `#rrggbb` or `#rrggbbaa` shape | `ColourText` |
| `TileWorldRefusal.ColourDigitInvalid` | a non-hex character in a correctly shaped colour | `ColourText`, `CharacterIndex`, `Character` |
| `AnimatedFoliageStyleRefusal.StyleOutsideSelection` | a style key that does not exactly name a selected authored archetype | `ArchetypeId` |
| `AnimatedFoliageStyleRefusal.SharedMeshStyleConflict` | selected archetypes sharing geometry with different effective styles | `FirstArchetypeId`, `SecondArchetypeId` |
| `TileGroundMaterialSetRefusal.LayerCountMismatch` | layers not matching material count plus the reserved layer | `MaterialCount`, `ActualLayerCount`, `RequiredLayerCount` |
| `TileGroundMaterialSetRefusal.LayerLimitExceeded` | a hand-built set above the material layer limit | `LayerCount`, `MaximumLayerCount` |
| `TileGroundMaterialSetRefusal.LayerByteLengthMismatch` | a material layer with the wrong RGBA byte length | `LayerIndex`, `ActualByteLength`, `ExpectedByteLength`, `Width`, `Height` |
| `TileGroundMaterialSetRefusal.DuplicateMaterialId` | a material id assigned to more than one render slot | `MaterialId`, `FirstSlot`, `DuplicateSlot` |
| `TileGroundMaterialSetRefusal.MissingLayerHasCompanion` | a steep companion on the reserved missing-material layer | `LayerIndex` |
| `TileGroundMaterialSetRefusal.CompanionIsMissingLayer` | a steep companion referencing the reserved missing slot | `LayerIndex`, `CompanionSlot`, `MaterialSlotCount` |
| `TileGroundMaterialSetRefusal.SurfaceByteLengthMismatch` | surface texels that are not the set's surface size | `LayerIndex`, `ActualByteLength`, `ExpectedByteLength`, `Width`, `Height` |
| `TileGroundMaterialSetRefusal.MissingLayerHasRelief` | a relief member on the reserved missing-material layer | `LayerIndex` |
| `TilePropLayerRefusal.DefinitionNull` | a null prop-layer definition | `LayerIndex` |
| `TilePropLayerRefusal.LayerIdMissing` | a prop layer without an id | `LayerIndex` |
| `TilePropLayerRefusal.LayerIdDuplicate` | duplicate prop-layer ids | `LayerId`, `LayerIndex` |
| `TilePropLayerRefusal.SelectionEmpty` | a prop layer selecting no archetypes | `LayerId` |
| `TilePropLayerRefusal.ArchetypeMissing` | a prop layer naming an unknown archetype | `LayerId`, `ArchetypeId` |
| `TilePropLayerRefusal.ArchetypeSelectedTwice` | an archetype selected by multiple prop layers | `ArchetypeId`, `FirstLayerId`, `SecondLayerId` |
| `TilePropLayerRefusal.RoofAndOrdinaryMixed` | a layer mixing roof and ordinary archetypes | `LayerId`, `RoofArchetypeId`, `OrdinaryArchetypeId` |
| `TilePropLayerRefusal.RoofInteriorCutEnabled` | a roof layer enabling interior cuts | `LayerId` |
| `TilePropLayerRefusal.DistanceOrderingInvalid` | aggregate LOD HLOD and draw distances with an invalid ordering | `LayerId`, `LodDistance`, `HlodDistance`, `DrawRadius` |
