# KhaozEngine.Terrain.Render3D

The render arm of [KhaozEngine.Terrain](../KhaozEngine.Terrain): meshes chunks off the analytic field and
renders the PBR splat-material layer, over the headless streaming core that now lives in `KhaozEngine.Terrain`
itself (`TerrainStreamer`, `IChunkSink`, `ChunkBuildScheduler`, and friends - see that package's README).
Kept separate from the render-free field so a server/sim never drags in `Render3D`. In the `Game3D` umbrella.
The scene draws those materials with the bundled [terrain splat programs](../docs/SHADERS.md#lit-ground).

## Types

- **`TerrainChunkBuilder.Build(field, region, lod[, lodConfig][, skirtDepth][, splatRule])`** -> **`TerrainChunkMesh`** - samples the
  field on a LOD-chosen grid into a `Render3D` `GltfMesh` with edge skirts (mismatched-LOD neighbours
  stay crack-free), a per-vertex splat-weight array (grass/dirt/rock/sand/snow), a vertex-colour ramp of those
  weights, and an AABB (`TerrainChunkBounds`) for culling. CPU only, no GPU device. The `lodConfig` overload
  resolves the tier's resolution through a custom table; the plain overload uses `TerrainLodConfig.Default`.
  - **One native call per chunk.** The [terrain chunk producer](../native/README.md#producers-area) samples one
    version of the field and makes the whole mesh, bit for bit what the managed loop makes. A `splatRule` still runs
    in C#, after the call, once per surface vertex in row order. Without a rule no managed loop visits a vertex.
    Two cases stay on the managed loop and are chosen before any work: a field that needs managed sampling (a
    host's own `ITerrainFeature`, or a sculpt tile without deltas) and a region that is not one cell of its own
    size, with `OriginX` and `OriginZ` exactly `cell * Size` in `float`. `ChunkGrid.RegionOf` always is one.
  - **Nothing keeps samples.** The native call owns the `chunk_sample_cache` it reads through and drops it before
    it returns, so a long walk holds no sample of a chunk that is gone.
  - **`Scene3DChunkSink` with a splat material** gets the packed splat vertices from the same call, so the upload
    on the frame thread copies no mesh. A chunk from the public `Build` still packs in
    `TerrainSplatPacking.PackedMesh` at upload time, because its `Splat` and vertex arrays are public and a host may
    edit them first.
  - **`skirtDepth`** defaults to a flat 0.3 m, which is only right for the densest tier. The slit a skirt hides is
    the coarse neighbour's, bounded by how far the field departs from that side's chord across ONE of its cells, so
    it grows with the tier: on the default table's far tiers a 0.3 m skirt leaves daylight at the seam (issue #100).
    Anything streaming more than one tier passes `TerrainLodConfig.SkirtDepthFor(lod, chunkSize)`, which is what
    `Scene3DChunkSink` does for every chunk it builds. The parameter's default stays flat so a direct caller keeps
    meshing exactly what it did before.
  **Vertices are CHUNK-LOCAL in X/Z (absolute in Y), and so is `TerrainChunkBounds`.** The field is still sampled
  at the ABSOLUTE coordinate (it is authored in world space and stays that way), but what is stored is
  `x - region.OriginX`, so a chunk 100 km out has vertices of magnitude at most its own size instead of being
  quantized to that magnitude's 7.8 mm float32 lattice at bake time. The placement travels in the draw transform
  and in the collision static's pose. Offset the bounds by the region origin for a world-space box.
  - **The default mix** is `TerrainSplatWeights.FromBlend(height, slope01, field.SampleBiomeWeights(x, z),
    waterLevel, snowLine)`. The physical rules come first: steep ground is rock, ground near or below the water is
    sand, ground above the snow line is snow, and the rest is grass with a little mid-slope dirt. The biome then
    moves part of that GRASS share to its own channels, so it recolours open ground and never takes weight from a
    cliff, a shore or a peak:

    | Biome | Share of grass moved | Why |
    |---|---|---|
    | Meadow | none | the default biome, so an all-Meadow world bakes exactly its old mix |
    | Forest | 0.30 to dirt | leaf litter and bare humus under a canopy |
    | Marsh | 0.50 to dirt | waterlogged mud between grass tussocks |
    | Mountains | 0.30 to rock, 0.15 to dirt | thin soil over bedrock, so a ledge reads stony |
    | Desert | 0.80 to sand, 0.15 to dirt | open sand with hardpan patches |
    | Snow | 0.85 to snow | snow cover below the snow line, a little tundra showing |

    `SampleBiomeWeights` gives each biome's share off the same smoothstep band blend that shapes the height, so
    the tilt fades across a band's `BiomeBlend` window instead of switching along one triangle row where the
    dominant biome flips. `TerrainSplatWeights.From(height, slope01, biome, ...)` is the discrete form, bit-identical
    to `FromBlend` wherever one biome holds the whole share.
  - **`splatRule`** (optional, default null) is the consumer hook on the per-vertex material mix. Null bakes
    exactly the default mix above. The rule is handed a **`TerrainSplatContext`** (`Height`, `Slope01`, `Biome` =
    the dominant biome, ABSOLUTE `WorldX`/`WorldZ`, and `Default` = the engine's own weights for that vertex, biome
    tilt included) and returns the weights to bake. A rule that ignores `Default` bakes exactly what it returns,
    and one that wants the untilted mix calls `TerrainSplatWeights.From` with `BiomeId.Meadow`. This is how a
    world with a SECOND body of water gets a shoreline at all: the default derives its sand band from the field's
    single `WaterLevel`, which is the sea, so a lake edge otherwise bakes as grass meeting water. It is equally the
    seam for paths, trampled ground, and a game's own biome tuning. Handing over `Default` is what keeps a rule
    from reimplementing (and then drifting from) the engine's mix. Three constraints, spelled out on `TerrainSplatContext`: the rule must be
    **pure** (chunk meshes are cached per region + LOD and built off the frame thread, so an impure rule bakes
    neighbours that disagree at their shared edge), it is a **hot path** (once per vertex of every streamed chunk),
    and splat is **presentation only** (no field, collision, document, or world-identity impact, so a client may
    adopt a rule against a server that has never heard of it). **`TerrainSplatWeights.Normalized()`** restores the
    sum-to-1 invariant a rule that adjusts a weight has to hand back, since the splat shader reconstructs snow as
    `1 - sum`.
- **`TerrainScene3D`** extensions - `Scene3D.LoadTerrainChunk` / `DrawTerrainChunk(handle, region)` (chunk-local
  vertices placed by the region origin, a pure translation) and `LoadTerrainMaterial` (realize a layered material
  once, share the handle across every chunk). The old parameterless `DrawTerrainChunk(handle)` is obsolete: it
  stays correct only for a chunk whose region origin is (0, 0), and draws every other chunk at the world origin.
  A chunk drawn this way RECEIVES the key light's shadow and, by default, casts none. A sculpted world with real
  hills wants `scene.TerrainCastsShadows = true`, which puts chunk meshes into the shadow depth pass through the
  same per-cascade cull everything else uses (see the Render3D README, and the terrain-casting note in
  `docs/USING-KHAOZENGINE.md`).
- **Terrain collision placement.** A chunk's collision mesh is built from those same chunk-local vertices
  (`TerrainChunkCollision.Build`), so it is registered at the chunk's REGION ORIGIN rather than `Pose.Identity`.
  Chunk-local coordinates keep the mesh's cooking bounds small. Subtract `IPhysicsWorld.Origin`
  from the chunk's region origin to install the mesh in the rebased world's frame.
- **The streaming core lives in `KhaozEngine.Terrain` now.** `TerrainStreamer`, `StreamerConfig`,
  `IChunkSink`/`IAsyncChunkSink`, `ChunkCoord`/`ChunkGrid`/`ChunkRing`, `ChunkBuildScheduler<T>`/
  `ChunkBuild<T>`/`ChunkBuildException`/`IChunkBuildDispatcher`/`TaskChunkBuildDispatcher`, and
  `TerrainLod`/`TerrainLodTier`/`TerrainLodConfig`/`TerrainChunkRegion` all moved to
  [KhaozEngine.Terrain](../KhaozEngine.Terrain) (headless and server-usable, no GPU dependency) - see
  that package's README for the full API (hysteresis unload band, decor ring, async build budget,
  `Invalidate`/`FlushPendingBuilds`/`PrimeAround`, and the build-scheduler internals). This package keeps
  binary-compat type forwarders (`AssemblyForwarders.cs`) so an existing `using KhaozEngine.Terrain.Render3D;`
  reference to any of them still compiles. What stays here is the render side that actually implements and
  drives the seam, below.
- **`Scene3DChunkSink`** - the production `IReasonedAsyncChunkSink`: builds each chunk's mesh + scatters
  **`PropLayer`**s (each layer with its own config, mesh set, and draw radius) for a `Gameplay` chunk. A pure
  tier re-LOD reuses the loaded immutable placement snapshot and fixed collision meshes. An invalidate
  regenerates placements from the live field and adopts them in place. It draws every loaded chunk + in-range
  props per frame, and optionally
  adds baked prop collision statics to an `IPhysicsWorld` (the `physics` + `collisionShapes` ctor params). A
  **`Decor`**-ring chunk is render-only: the sink skips scatter, prop colliders, dynamics, and terrain
  collision for it. The `lodConfig` ctor param sets the tier table it meshes with (must match the streamer's),
  and `ReconfigureLod` updates that table after the streamer has drained old-profile builds.
  the `snowLine` ctor param (both ctors, default `60f`) sets the snow transition for every chunk, and the
  `splatRule` ctor param (both ctors, default null) threads a consumer splat rule into every chunk the
  sink builds. These settings are the seams a game configures, since games drive the streamer rather than calling
  `TerrainChunkBuilder.Build` themselves. See the builder bullet above for the contract. Both settings are fixed
  for the sink's lifetime. A snow-line or rule change needs a new sink or `TerrainStreamer.Invalidate` to rebuild the
  loaded chunks.
  CPU mesh builds run on background workers. The streamer's per-frame budget caps scene-thread GPU applies,
  not CPU builds. Dispose the sink when rebuilding streaming against a surviving scene to release the loaded
  ring and its props. The splat material remains caller-owned unless `ownsMaterial: true` was supplied.
  A game may also
  pass an **`IChunkDynamicsSource`** (`dynamicsSource` ctor param, requires `physics`) to spawn dynamic
  bodies per chunk: the source yields **`DynamicSpawn`**s (shape + pose + `DynamicBodyDescription`) for a
  chunk, the sink registers them on load and removes them on unload. Mechanism only - the game decides what
  spawns where; the engine just registers what the source returns. The **`collideTerrain`** ctor flag
  (opt-in, requires `physics`) additionally registers each gameplay chunk's SURFACE as a static triangle-mesh
  body, so the terrain surface is part of the unified physics query path (raycasts, capsule sweeps,
  dynamic-body rest all see it) instead of only the analytic `TerrainCollision` ground-follow delegate. Off by
  default: a game keeps the analytic delegate path exactly as before.
  - **Collision LOD is decoupled from render LOD.** The terrain collider registers at a FIXED tier
    (`collisionLod` ctor param, default 0 = densest), so a render re-LOD never rebuilds the physics
    triangle-mesh body. Prop static bodies are likewise KEPT across a pure tier re-LOD (placements are
    LOD-independent); both rebuild only on load, unload, a ring change, or an editor invalidate (field swap).
  - **`UpdateField(field)`** swaps the field every FUTURE chunk build reads (mesh height/splat plus prop
    scatter). An already-loaded chunk keeps its OLD field's shape until the caller invalidates or re-LODs it
    (`TerrainStreamer.Invalidate`); this call only changes what a build starting after it reads. In async mode
    the caller must flush in-flight builds first (`TerrainStreamer.FlushPendingBuilds`) before swapping, so a
    build already running against the old field cannot land after the swap. The map editor runs its streamer
    synchronously, so that ordering concern does not apply there. Swapping while a build is EXECUTING throws
    `ChunkSinkConfigurationStateException` with `ChunkSinkConfigurationRefusal.FieldChangeDuringBuild` and
    `BuildCount` naming the number of builds it caught (issue #105), because that build reads the
    field at several points and would otherwise mesh one chunk from two fields. A build that has already returned
    and is waiting to apply is the half `FlushPendingBuilds` covers, so the fix for that exception is to flush,
    never to retry.
  - **`UpdateLayers(layers)`** swaps the captured generation configs every FUTURE chunk build reads, under the same
    flush precondition as `UpdateField`. Its in-flight refusal is `LayersChangeDuringBuild`, with `BuildCount`.
    `ReconfigureLod` likewise refuses active builds with `LodChangeDuringBuild` and `BuildCount`.
    The list must pass the construction rules again
    and keep the sink's topology: the same count and, per index, the same kind and HLOD presence, with every
    placement layer unchanged. The placement buckets and the HLOD gate derive from exactly those parts, so they
    stay valid without a rebuild. A companion may name a different host, which is only safe when every loaded
    chunk is rebuilt afterwards (`TerrainStreamer.InvalidateAll`).
  - **`KeepsLayerShape(layers)`** is the stricter test for refreshing only SOME chunks after `UpdateLayers`
    (`TerrainStreamer.Invalidate(RectArea)` or `RefreshProps(RectArea)`). A chunk left alone keeps placements
    derived from the old companion hosts, and its prop clusters keep the old layer's meshes, radii and identity,
    so it is true only when each layer differs from the current one in nothing but its `Scatter` and
    `Companions` configs. The caller also owns the other half: the rect must cover every chunk whose placements
    the new configs change. For a scatter exclusion or override that means the shape bounds padded by the
    layer's jitter, since a candidate belongs to the chunk of its un-jittered cell centre while the shape test
    reads its jittered position.
  - **`RefreshProps(coord, handle)`** (its `IChunkPropRefreshSink`, reached through
    `TerrainStreamer.RefreshProps(area)`) re-serves every prop layer of a loaded chunk from the current configs
    and field, the same placements a fresh build of the chunk computes, and rebuilds its prop clusters, an HLOD
    layer's merged mesh and its prop statics. It never re-meshes the terrain or touches its collider, so a
    generation-config edit that leaves the field alone (the map editor's exclusion and scatter-override drags)
    costs scatter work instead of a chunk rebuild. A decor chunk with no HLOD layer carries nothing a config
    change can alter and is skipped.
- **`PropLayer`** - one scatter, companion, or placement layer's config + mesh set + draw radius, plus its
  dissolve fade band and optional far LOD variants. `PropLayer.ScatterLayer(scatter, meshes, drawRadius,
  fadeBandWidth = 0, lodMeshes = null, lodDistance = 0)` / `CompanionLayer(hostLayerIndex, companions, meshes,
  drawRadius, ...)` / `PlacementLayer(placements, meshes, drawRadius, fadeBandWidth = 0, lodMeshes = null,
  lodDistance = 0, colliders = true)` (issue #286) each have two overloads: the original
  `IReadOnlyDictionary<string, MeshHandle>` (one mesh per kit id) and a multi-part
  `IReadOnlyDictionary<string, IReadOnlyList<MeshHandle>>` (one-or-many mesh PARTS per kit id - a multi-material
  textured prop split into one textured sub-mesh per source material, from `Scene3D.LoadPropMeshes`). Exactly
  one of a layer's `Meshes`/`PartMeshes` is set, and its LOD set matches that representation
  (`LodMeshes`/`LodPartMeshes`). `FadeBandWidth` (default 0 = hard cut) dissolves props across the band just
  inside `DrawRadius`. A positive `LodDistance` with LOD variants swaps a kit to its far mesh past that
  distance. `WithLodCrossfade(width)` opts into a complementary LOD0 to LOD1 dissolve centred on
  `LodDistance`. Its default width of zero preserves the old hard swap. The colour and shadow paths use the same
  deterministic coverage phase, so the handoff does not double-brighten the body or double-cast its shadow. An
  overlapping draw-radius fade or HLOD dissolve floor carves one shared gap between the complementary LOD sets.
  The pair therefore cannot restore coverage that the independent fade already removed.
  `WithIdentity(identity)` retains a neutral producer-assigned layer identity for draw-time filtering.
  `CastsShadows` (default true) is the layer's shadow policy: pass `castsShadows: false` to ANY of the
  factories and the layer's props (and its merged HLOD mesh) stop writing into the key light's shadow depth pass
  while still drawing and still RECEIVING shadows - what a dense short-radius ground-cover or understory layer wants
  when hundreds of small casters pop on the draw-radius circle (issue #287). `Scene3DChunkSink.Draw` reads whichever
  mesh set is set and threads the fade band + LOD + the shadow policy through.
  `layer.WithHlod(sourceMeshes, hlodDistance, weldCell, crossfadeWidth = 0)` returns a copy with **HLOD** on: past
  `HlodDistance` the chunk cluster swaps its individual props for one merged coarse mesh (baked from `sourceMeshes`,
  see `PropClusterRenderer`), crossfading the two across `HlodCrossfadeWidth`. Defaults off, so a layer without `WithHlod`
  always draws its props. A placement layer carries a frozen, author-supplied `IReadOnlyList<PropPlacement>`
  instead of a `ScatterConfig`/`CompanionConfig` - `Scene3DChunkSink` buckets it by chunk coord once at
  construction and streams it through the exact same per-chunk path, so every knob above applies unchanged.
  `colliders` (default true) registers a static body for the layer's placements at ANY layer index. Pass
  `colliders: false` to keep it render-only when the game registers that zone's physics itself outside the
  sink. Every scatter and companion layer registers its shaped props regardless of layer index. A placement
  layer follows its `colliders` flag regardless of where it sits in the list.
  - **`PlacementLayer(source, meshes, drawRadius, ...)`** (both overloads) takes an
    `IPlacementSource` (`KhaozEngine.Terrain`) instead of a frozen list, exposed as `PropLayer.PlacementSource`.
    The sink then queries the source at EVERY chunk build rather than bucketing once at construction, which is
    what lets content arriving later reach the renderer at all: a frozen list is split into per-chunk buckets
    when the sink is built, so a placement added afterwards would never draw no matter how correct the layer
    above it is. Exactly one of `Placements` and `PlacementSource` is set, `IsPlacement` covers both, and every
    knob (fade band, LOD variants, `WithHlod`, `colliders`) applies unchanged. The query runs on the build
    thread. `MapTileResidency` (`KhaozEngine.MapDoc`) is one, so a game streaming a tiled map document writes
    `PropLayer.PlacementLayer(residency, meshes, drawRadius)` and no glue. A frozen-list layer is untouched by
    any of this. When the source changes but the field does not, `TerrainStreamer.RefreshPlacements(coord)`
    reaches `Scene3DChunkSink.RefreshPlacements` (its `IChunkPlacementRefreshSink`), which re-queries only the
    live-source layers and any companion layer they host, rebuilds their prop clusters (and an HLOD layer's
    merged mesh) and the chunk's prop statics, and never re-meshes the terrain or touches its collider.
- **`PropRenderer`** - `Queue` (against a raw `SceneInstances`, headless-testable) and the `Scene3D.DrawProps`
  extension instance every placement within a draw radius of a focus point, distance-culling the rest. Both
  overload the same way as `PropLayer`: a single-handle map queues one instance per in-range placement, and a
  multi-part map (`IReadOnlyDictionary<string, IReadOnlyList<MeshHandle>>`) queues every part of an id at the
  placement's shared scale/yaw/translation transform, so the whole prop instances as a unit. The yaw turns about +Y
  as `Matrix4x4.CreateRotationY` does, but with the native library's correctly rounded sine and cosine, so a
  placement's transform has the same bits on every system. The merged mesh of `PropHlod` and the prop's static
  collider take the same turn. A single-part
  list produces byte-identical submissions to the single-handle form (same `SceneInstances` path, no new
  per-instance shader indexing), so adopting the multi-part overload costs nothing for an untextured/flat
  prop. Two optional presentation knobs (both defaulting to today's exact behaviour): `fadeBandWidth` turns
  the hard cut at the draw radius into a **dissolve fade band** (issue #44) - each prop's rigid dissolve
  (the 14.5.0 opaque-noise-discard primitive, so overlapping fades never sort-fight) ramps deterministically
  0..1 by horizontal distance over `[drawRadius - fadeBandWidth, drawRadius]`, so props thin out instead of
  popping; and `lodMeshes`/`lodParts` + `lodDistance` swap a kit to an author-supplied far LOD mesh past
  `lodDistance` (per-kit opt-in, an id with no variant keeps its full mesh). `lodCrossfadeWidth` opts both
  overloads into the same complementary LOD0 to LOD1 handoff used by `PropLayer.WithLodCrossfade`. Zero keeps
  the hard swap. A third knob, `castsShadows`
  (default true), is policy rather than presentation: false stamps every queued prop as a non-caster (issue #287).
  Left true, a prop inside the fade band now also thins its SHADOW as it dissolves, instead of casting solid up to
  the cull radius. See
  `KhaozEngine.Render3D/README.md` ("Manifest-driven textured opt-in", "Far LOD variants") for `LoadPropAuto` /
  `LoadPropMeshes` / `LoadPropLodAuto`, the load-side half of this seam. Alpha-cutout foliage needs nothing here: the cutoff
  rides each part's material state (set at load via `LoadPropMeshes`), so a MASK leaf-card kit scatters and
  draws through this path with its silhouette carved, exactly like an opaque prop (see the Render3D README's
  "Alpha cutout" bullet).
  The filtered `DrawProps` overloads and the shared `Emit` paths accept a `PropDrawFilter` plus an optional
  layer identity. A null filter preserves the legacy all-visible path. The predicate runs before flat or
  multi-part submission and before blob registration.
  Static interior cuts opt in through `cutInsideInteriors: true` on `PropLayer` factories, exposed as
  `CutsInsideInteriors` on the readonly struct and preserved by its copy helpers. Individual full and authored
  LOD parts carry the flag only when their drawn bounds can reach an interior. Misses keep their original
  rendering and caster route. Merged HLOD never does. Set `Scene3D.InteriorCut` to the shared height field.
  Direct submission uses only the two terminal filtered `DrawProps` overloads, single-mesh or multi-part,
  with trailing `cutInsideInteriors = false` after `drawFilter` and `layerIdentity`. Pass `lodCrossfadeWidth`
  explicitly to select that overload. The four convenience overloads forward false, as do `Queue` and
  `DrawShadowOnlyProps`. This does not opt grass, ground cover or animated foliage into the cut.
- **`GroundCoverRenderer`** - queues precomputed `GroundCoverInstance` transforms through `SceneInstances`,
  with a `Scene3D.DrawGroundCover` convenience overload. `GroundCoverRenderOptions` carries draw radius, fade
  band, quality density, distant density and shadow policy. Optional `DensityRadius` bounds the dense
  area independently of the draw radius. Beyond it only `DistantDensity` remains, allowing a longer horizon
  without expanding the dense area. Quality and distance compare against each
  instance's stable thinning rank, so lower settings select nested subsets. `FadeMode` defaults to the
  original `Dissolve` and can select `HeightScale` for short rooted foliage. Height scaling smoothly lowers
  local up toward zero, keeps roots and footprints fixed on slopes, and avoids fragment cutouts.
  `InstanceFadeBandWidth` sets each thinning placement's transition width in metres (default 1), bounded
  by the layer fade band. Fully lowered cover is culled before a singular matrix reaches the shader.
  Multi-part meshes share one transform, shadows default off, and the warmed queue path allocates nothing
  per frame. Rank and distance rejection run before model lookup.
- **`GroundCoverBatch`** - an immutable copy of a cover list with cached bounds over consecutive ranges.
  The renderer rejects distant ranges before reading individual placements, preserving source order and
  exactly the same placement choices as a plain list. It also indexes model IDs so each needed model is
  resolved once per batch submission. Live mesh handles are refreshed every submission, including missing
  or replaced models, with no warmed per-frame allocation. Tile-world views build these batches once when
  foliage changes, with no scene or camera work during generation.
  Internal generated views borrow immutable instance columns through a live owner and retain only range bounds
  and controls. Public construction still copies its input. Public native cover snapshots use that copying path.
- **Retained GPU cover** - set `GroundCoverRenderOptions.UseGpuBatches = true` on an immutable
  `GroundCoverBatch`, with `FadeMode = HeightScale`. Casting is supported on this retained path.
  Transforms upload once, patch selection stays on the CPU, and the GPU handles exact rooted fading,
  wind and `Interactors`. Wind strength is relative to mesh height. `WindFadeBladePixels` stops wind
  on blades only a few internal pixels tall on screen, where sway reads as shimmer. Zero, the default,
  keeps wind at every size. Advance `Scene3D.EffectTimeSeconds` each frame. Other fade modes and mutable
  placement lists keep the CPU path described above.
  `MotionProfiles` maps ground-cover model IDs to `FoliageMotionProfile`. An absent entry uses `Blade`
  `(1, 0.65, 1, 0)`. `ModelCastsShadows` maps those same IDs to bools, falling back to the global
  `CastsShadows` value (false by default). Both maps start empty and refuse null. Policies are resolved
  before multipart expansion, so every model part receives the same motion and casting values.
  Effective policies and mesh bindings are snapshotted and compared by value each submission. Changing
  a value or removing an entry recreates the retained buffer as needed. Removal restores Blade motion
  or global casting. The CPU path ignores both maps and applies only global casting.
  `Interactors` support `Agitation` in `[0, 1]`, default 0. Retain a `FoliageAgitation` helper and feed
  `Update(position, deltaTime)` into it for movement-driven shiver. Defaults are 2 m/s reference speed,
  0.6 s settle time and 5 m teleport reset distance. Shiver takes the strongest single interactor at
  14 rad/s, with zero shiver at zero agitation. Profiles and their coefficient ranges are documented
  in [Render3D's foliage reference](../KhaozEngine.Render3D/README.md#persistent-grass-and-foliage).
  Retained instances cost 96 GPU bytes each, with 288-byte uniform payloads in 512-byte slots.
  Casting cascade shadows follow motion. Point-light shadows use the authored rest pose and lazily
  allocate a caster-only proxy stream, 128 GPU bytes per casting instance when needed.
  `scene.ReleaseGroundCover(batch)` retires retained data when that source is no longer needed.
- `PropRenderer.DrawNative` accepts `NativePropInstance` matrices with exact `RenderAnchor`s and every
  `NativePropLod` part. Caller distances select N tiers through the same boundary and complementary dissolve
  kernels as the released prop overloads. Empty distances preserve base-only rendering.
  The additive `PropLayer.PlacementLayer(instances, lods, drawRadius, lodDistances, ...)` overload freezes its
  `NativePlacements`, `NativeLods` and `LodDistances`. All value-copy methods preserve that inventory.
  `PropRenderer.DrawNative(scene, layer, focus)` and native typed recording consume the same frozen layer,
  including its casting policy. These native render-only layers do not enter the legacy analytic chunk sink.
  `NativePropClusterRequest` carries the same per-cell inventory to the internal CPU builder. The MapDoc adapter
  preserves the configured native `fadeBandWidth`, composed with the HLOD floor before LOD coverage. It
  validates routing, the bounded native region-cell domain, homogeneous effective roof roles and every binary64
  anchor-relative vertex coordinate before the builder enters. Admission and non-welded merging share the
  binary64 position kernel. Non-welded merges round anchor-local vertices only after certification and keep source
  topology and attributes. Positive-weld cluster requests freeze original binary32 placements in their
  member-aligned `WeldPlacements` inventory, independent of the anchor-local native rows. The MapDoc adapter
  admits this inventory before construction, validates every placement against its canonical source pose and
  refuses missing or mismatched provenance before merging. Ordinary and zero-weld layers retain their existing
  native-row charge. The inventory is retained and charged once with its CPU build or owning batch, then released
  with that owner's receipt. Welded merges construct the same scale, rotation and translation matrix
  as `PropHlod` and call `Vector3.Transform`, preserving multiplication and cancellation rounding at cell boundaries.
  Their normals turn by that placement's binary32 yaw, as `PropHlod` does, rather than the anchor-local row's
  binary64 rotation, which can differ when a composed yaw does not round exactly.
  Positive weld cells use the same absolute-world binary32 positions, division/floor lattice and
  centroid accumulation as `PropHlod`. Only final proxy and selected contribution vertices subtract the storage
  anchor, in binary64. Selected contributions share that lattice and the full cluster's averages.
  `ApplyNative` retains only publication metadata and an
  externally owned accepted mesh. Native typed recording consumes the shared HLOD coverage kernel.
  Native handles are never uploaded or freed by this owner. Legacy `Apply` retains its existing ownership.
- **`PropClusterRenderer`** - the shared runtime owner for terrain and TileWorld prop clusters.
  `BuildCpu(PropClusterBuildRequest)` accepts detached placements, a stable `PropClusterKey` (including its optional caller-defined `Cohort` partition), a content
  generation, a cluster area and its `PropLayer`. On a worker and with no GPU access it merges and thins the cluster
  by the rules of `PropHlod` in one native call, `khaoz_producers_prop_cluster`, which also makes the outline
  normals, the narrow or wide indices and the bounds. `Apply(key, build)`, `Draw(focus)`, `Draw(focus, filter)`,
  `Invalidate(key)` and `Unload(key)` belong on the scene thread. Apply only uploads the finished streams, and it
  discards stale generations and results completed after unload. `PropClusterCpuBuild.MergedMesh` is made from the
  streams when it is first read. The native merge fuses no sum, so its mesh is the same on every system. It differs
  from `PropHlod.BuildMergedMesh` by the last bits of a position or normal, and where those move a vertex over the
  border of a cell, also by the averages of the two cells. The merge needs the `render` domain of the native
  library, and a turned placement also its `worlddata` domain, for the merge as for the draw of the prop itself.
  Without them `BuildCpu` throws nothing: it logs one line and returns a failed build, so the merged mesh is missing
  and the individual props stay at every distance. Across the HLOD band, individuals and the merged handle share one threshold with opposite keep sets in colour and shadow through `DissolveComplement`.
  Selected outlines use the same threshold and phase. With one active handoff, coincident surfaces have no gaps
  or doubled coverage. Overlapping individual LOD and HLOD bands retain the existing three-way gap composition.
  If the draw-radius exit band overlaps the HLOD band, exit progress `e` reserves a shared gap in the noise
  coverage: individuals keep `mask >= e + t * (1 - e)` and the merged complement keeps `mask < t * (1 - e)`.
  The reserved gap has width `e`, but its location moves with `t`. Samples below `t * (1 - e)` can return on
  the merged mesh during an overlapping exit, a known limitation tracked in
  [#1810](https://github.com/APKiwiOrg/KhaozEngine/issues/1810).
  The individual emitter still takes the maximum of that floor and each placement's own exit fade. If the exit
  starts before the individual skip gate, the merged mesh keeps its complement phase past that gate and the
  crossfade end, reaching threshold `1 - e` at `t = 1` and fading to nothing at `DrawRadius`. This avoids a phase
  reversal when individuals disappear. Before the merged skip gate, only individuals draw, keeping `mask >= e`.
  The exit band cannot enable the merged mesh before `PropHlod.DrawsHlodMerged` admits the handoff
  ([#1807](https://github.com/APKiwiOrg/KhaozEngine/issues/1807)). A hard swap enables the merge at `HlodDistance`,
  where its ordinary exit fade keeps the same noise set as the individuals. Exits starting at or after the
  individual skip gate and separated bands retain their existing draw state. Colour and shadow-only submissions
  share these decisions.
  Different silhouettes still sample different world positions (#1296).
  `DrawWithVisibility(focus, IPropClusterVisibility)` routes hidden placements into shadow-only submission with
  the same transforms, LOD and fades. The visibility source retains metadata for both generations reported by
  `PropClusterDrawState`. A partly hidden merged cluster falls back to resident individuals without its HLOD fade
  floor, or merged shadow-only when individuals are unavailable. All-hidden merged geometry keeps its shadow,
  subject to `CastsShadows`. `PropClusterDrawState.HasIndividualGeometry` reports resident fallback availability.
  `PropClusterVisibilityDecision.Resolve` shares the effective representations, source generations, fade floor
  and per-placement colour eligibility between the draw and selected outlines, including failed rebuilds.
  The returned `PropClusterDrawCounts` counts represented placements, with each
  complementary individual and merged pair counted once. An initial HLOD failure retries three times,
  logs once for that key and generation, and retains individual props. A rebuild failure keeps the last accepted
  merged handle while adopting the failed request's current individual placements and layer. A successful
  replacement uploads first and retires the old handle after the new generation is accepted. `MergeStats` reports
  cumulative builds, uploads, bytes and malformed corners. `Unload` is idempotent,
  and `Dispose` frees every legacy-owned handle exactly once. `Scene3DChunkSink` delegates this ownership while keeping
  terrain, physics, water and chunk orchestration itself, so existing `PropLayer.WithHlod` callers need no format
  or game-code migration.
  A filter that hides part of a merged HLOD cluster suppresses the merged mesh and submits only the visible
  individual placements through the legacy backend method. The renderer reuses one filtered buffer, so a
  custom backend that implements only the original method remains compatible and cannot draw hidden kits.
- **`PropHlod`** - author-agnostic HLOD (hierarchical LOD) merge+weld for a chunk cluster's props.
  `PropHlod.Merge(placements, sourceMeshes)` transforms each placement's flat source mesh to world space and
  concatenates into one `GltfMesh` (per-kit opt-in, an id with no source mesh contributes nothing).
  `PropHlod.Weld(mesh, cellSize)` is a vertex-cluster decimator: vertices in the same cubic cell collapse to one
  averaged vertex (position, normal, colour) and degenerate triangles drop, cutting the triangle count while
  silhouettes and canopy colour hold at range (the spike measured a 41-prop cluster 139,608 -> 16,178 tris at a
  1.5 m cell). `PropHlod.BuildMergedMesh(placements, sourceMeshes, weldCellSize)` is the one-call bake (merge, then
  weld when the cell is positive), and `PropHlod.CrossfadeAt(distance, hlodDistance, crossfadeWidth)` is the 0..1
  distance crossfade curve. All pure and deterministic, so the bake reproduces byte-for-byte.
  `PropHlod.BuildPlacementMesh(placements, placementIndex, sourceMeshes, weldCellSize)` extracts one
  placement's exact surviving geometry from that same global weld, with unused vertices removed. This supports
  selected-object masks while preserving cell averages shared with neighboring placements. Missing or empty
  selected sources yield an empty mesh.
  `PropClusterRenderer` builds the clusters it draws in the native library by the same rules, and keeps the accepted
  generation until invalidation or unload. The functions here serve selected outlines, map clusters and callers of
  their own, and remain offline-ready if a future artifact bake wants them. A turned placement takes its sine and
  cosine from the `worlddata` domain of the native library, so an offline bake needs the library too. Without it
  `Merge`, `BuildMergedMesh` and `BuildPlacementMesh` throw `NativeLibraryUnavailableException`, an
  `InvalidOperationException`. The merged mesh keeps flat **vertex-colour** albedo (from the `PropLoader.LoadProp` source form), so it renders
  through the existing untextured `Scene3D.Draw` path with no atlas, no impostor card, and no new shader.
  Malformed source corners still collapse to a safe degenerate corner for live containment.
  `Scene3DChunkSink.MergeStats.MalformedCornersDropped` counts every contained corner exactly, alongside the
  existing merge build and upload totals, so a bad kit remains attributable without crashing a chunk build.
- **`TerrainChunkCollision`** - extracts a chunk's SURFACE triangles (skirts excluded, winding flipped so
  the collidable face points up) into a static `TriangleMeshShape`. `Build(TerrainChunkMesh)` or
  `Build(GltfMesh, surfaceVertexCount)`; returns null for an empty chunk. Render-free (no GPU), so terrain
  collision is headless-testable. Register it at the chunk's region origin
  reduced by `IPhysicsWorld.Origin`, because its vertices are chunk-local. This is what `collideTerrain` uses
  per chunk.
- **Splat materials** - **`TerrainMaterialLayer`** / **`TerrainLayeredMaterial`** (five tileable
  albedo + normal layers blended by the baked splat weights) and **`TerrainMaterialPresets.Procedural()`**
  (deterministic placeholder textures). Omit the material for the vertex-colour ramp fallback.
  **`TerrainLayeredMaterial.Sampler`** (`TerrainSamplerConfig?`, opt-in, default null) overrides how the ground
  filters its detail textures at a distance - anisotropy level, filter, mip LOD bias - to trade grazing sharpness
  for less distance "fuzz" from a high-frequency tiling albedo. Null keeps the tuned default (anisotropic 16x +
  a +1 bias).
- **`MapAssetManifestAdapter.ToAssetEntry(closure, assetId, resourceRoot)`** -> **`AssetEntry`** - the one-way
  compatibility adapter from a verified `KhaozEngine.MapDoc` native asset closure to the existing prop entry. The
  root must be explicit and absolute. The mesh and first declared LOD resolve through their resource references,
  never from asset or resource IDs, and are re-hashed against the verified digests, so a stale or missing file
  throws `MapDocumentException`. `HeightMeters` is the render bounds height times `SourceUnitsToMetres`. No mesh
  is loaded, no collider is fabricated, and collision, light, selection and further LOD references stay in the
  closure. Native source-scale mesh loading is not part of this adapter.
- **`NativeMapAssetLoader.Load(asset, closure)`** -> **`GltfMesh`** - native source-scale mesh loading. It parses the
  asset's verified mesh resource, which must be a self-contained binary glTF, from the closure's own bytes through
  `GltfLoader.LoadFlattenedAlbedo(glb, identity)`, and multiplies every vertex position by `SourceUnitsToMetres` once.
  A buffer or image naming an external URI is refused, since its bytes would come from outside the closure. Unlike `PropLoader.LoadProp` it never fits the mesh to a height,
  drops its base or recentres it, so the mesh keeps its authored origin and agrees with the collider
  `KhaozEngine.MapDoc.Physics` reads. The descriptor must be the closure's own, and a descriptor from another
  closure, a resource that is not a binary glTF, an external URI or a mesh that does not load throws
  `MapDocumentException`.

Native adapter refusals preserve `MapDocumentException` and share `MapDocumentRefusal` with MapDoc.

| Reason | Refused rule | Identifiers when known |
| --- | --- | --- |
| `AssetDescriptorMismatch` | A descriptor from another closure | `AssetId` |
| `ReferenceKindMismatch` | A native mesh reference with a different resource kind | `AssetId`, `ResourceId`, `ExpectedResourceKind`, `ActualResourceKind` |
| `SchemaMalformed` | An invalid GLB header, JSON chunk header or JSON payload | `AssetId`, `ResourceId`, JSON `FieldPath`, `LineNumber`, `BytePositionInLine` |
| `AssetGlbExternalUri` | An external buffer or image URI | `AssetId`, `ResourceId`, indexed `FieldPath`, `Uri` |
| `AssetPayloadUnreadable` | A mesh decode failure or a missing or unreadable adapter file | `AssetId`, `ResourceId`, `Path`, `ExpectedHash`, original `InnerException` |
| `DigestMismatch` | Adapter file bytes differing from their verified pin | `DigestKind` `resource bytes`, `SubjectKind` `resource`, `EntityId`, `ResourceId`, `Path`, `ExpectedHash`, `ActualHash` |

The loader preserves a known structured document refusal found in an external loader failure through
the shared context-copy method, keeping its identifiers and original cause. Other loader failures use
`AssetPayloadUnreadable`. Unavailable identifiers remain null.

R5's format-7 effective prefab resources retain this one-way leaf mesh loader. Prefabs have no mesh of their
own. Native partial paint, roof channels, local lights and residency live in the optional
[MapDoc.Render3D adapter](../KhaozEngine.MapDoc.Render3D/README.md). It shares the N-tier emitter,
complementary dissolve and cluster coverage. Profiles and casting belong to stable foliage registration,
while frame submissions carry local focus, wind, time, seed and interactors. Stable edits require replacement.
Consume the effective snapshot rather than re-expanding children in this leaf adapter. R8b retains interior
cuts and domain-aware camera/sky policy.
The native scene oracle checks original material maps for both explicit and generated foliage parts,
including albedo, normal, roughness and alpha cutoff. Native part references or geometry alone do not
prove those inputs. [Native verification](../KhaozEngine.MapDoc.Render3D/README.md#native-scene-verification)
also covers recycled mesh-slot ordering, origin-only precision and complete prepared foliage.

## Usage

```csharp
using KhaozEngine.Terrain;

var field = new TerrainField(TerrainPresets.Clearing());
var material = scene.LoadTerrainMaterial(TerrainMaterialPresets.Procedural());
var sink = new Scene3DChunkSink(scene, field, scatter, propMeshes,
                                chunkSize: StreamerConfig.Default.ChunkSize,
                                propDrawRadius: 120f, material: material);
var streamer = new TerrainStreamer(StreamerConfig.Default, sink);   // async build by default

streamer.PrimeAround(player.Position);  // loading moment: fill the first ring before the first frame

// per frame:
streamer.Update(player.Position, dt);   // request builds (off-thread) + apply up to MaxLoadsPerFrame
sink.Draw(player.Position);             // queue chunks + in-range props

streamer.Dispose();                     // teardown: frees the ring, the in-flight builds, and the sink
```

For a scatter layer of multi-material textured props (e.g. a re-baked pine/oak kit with a separate bark and
leaf material), pass `Scene3D.LoadPropMeshes` output through `PropLayer.ScatterLayer` instead of the plain
`propMeshes` dictionary above:

```csharp
var partMeshes = new Dictionary<string, IReadOnlyList<MeshHandle>>();
foreach (AssetEntry e in manifest.Props)
    partMeshes[e.Id] = scene.LoadPropMeshes(PropLoader.LoadPropAuto(e));
var layers = new[] { PropLayer.ScatterLayer(scatter, partMeshes, drawRadius: 90f) };
var sink = new Scene3DChunkSink(scene, field, layers, chunkSize: StreamerConfig.Default.ChunkSize, material: material);
```

Depends on `KhaozEngine.Terrain`, `KhaozEngine.Render3D`, and `KhaozEngine.Physics` (chunk collision
statics). See the 3D World room (`Room3D`) in `KhaozEngine.Showcase` for the walkable streamed overworld
(its foliage scatter uses this multi-part form so the re-baked textured pine/oak/rock kit renders textured).

Part of [KhaozEngine](https://github.com/APKiwiOrg/KhaozEngine).


`GroundCoverRenderer.DrawPrepared(scene, foliage, localFocus, settings, anchor, interactors)` submits a previously
published `SceneResourceHandle`. Stable model expansion, motion profiles, casting, patch layout and instance
packing belong to the admitted upload. The draw validates the anchor and carries focus and frame policy unchanged.
Release the handle through `Scene3D.ReleaseResource`. `DrawGroundCover` retains its existing ownership and behavior.

## Configuration refusals

`ChunkSinkConfigurationArgumentException` derives from `ArgumentException`, and
`ChunkSinkConfigurationStateException` derives from `InvalidOperationException`. Both carry
`ChunkSinkConfigurationRefusal` in the `KhaozEngine.Terrain` namespace. Construction keeps each argument's
`ParamName`. Flush or drain CPU builds before replacing their field, layer configuration or LOD table.
Topology checks remain owned by `PropLayerTopology`, and a negative `collisionLod` remains a BCL
`ArgumentOutOfRangeException` with `ParamName` and `ActualValue`.

| ChunkSinkConfigurationRefusal | Refused input | Identifiers |
|---|---|---|
| `DynamicsRequiresPhysics` | A dynamics source without a physics world | `ParamName` |
| `CollisionRequiresPhysics` | Terrain collision without a physics world | `ParamName` |
| `FieldChangeDuringBuild` | Replacing the field during CPU chunk builds | `BuildCount` |
| `LayersChangeDuringBuild` | Replacing captured layer configuration during CPU chunk builds | `BuildCount` |
| `LodChangeDuringBuild` | Replacing the LOD table during CPU chunk builds | `BuildCount` |
