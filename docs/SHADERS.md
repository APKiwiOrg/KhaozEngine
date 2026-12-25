# Shaders

Engine and custom programs are authored in Slang and compiled at build time. Each owning assembly
embeds a bundle with SPIR-V, MSL, HLSL and the reflected binding table. Load it with
`GpuShaderBundle.FromAssembly` and pass a typed graphics or compute program to the factory.
Port legacy GLSL to Slang and rebuild the assembly that embeds it. The shader build tool and its pinned
Slang compiler run on the build host. Vulkan loads the bundled SPIR-V, while Direct3D 11 and Metal compile
the bundled HLSL and MSL with their native compilers.

## Engine programs

| Assembly | Manifest | Programs | Owner |
|---|---|---|---|
| `KhaozEngine.Render2D` | `Shaders/programs.json` | `sprite`, `sprite.masked` | `SpriteBatch`, `MaskedSpriteBatchResources` |
| `KhaozEngine.Gpu` | `Shaders/programs.json` | `scaledCopy` | `GpuScaledCopy` |
| `KhaozEngine.Render3D` | `Shaders/post/programs.json` | `post.blit`, `post.tonemap` (default and `grade`), `post.fxaa`, `post.bloomBright`, `post.bloomBlur`, `post.bloomComposite`, `post.distortionApply`, `post.palette`, `post.edge`, `post.edgeTemporal` | `PixelPostProcess`, `ColorGradeTonemap` |
| `KhaozEngine.Render3D` | `Shaders/post/programs.json` | `post.transitionSolid`, `post.transitionCrossfade`, `post.motionVectorsView` | `TransitionRenderer`, `MotionVectorsView` |
| `KhaozEngine.Render3D` | `Shaders/ocean/programs.json` | `ocean.row`, `ocean.column` (each with `n32`, `n64`, `n128`, `n256`) | `OceanFftProducer` |
| `KhaozEngine.Render3D` | `Shaders/sky/programs.json` | `sky.transmittance`, `sky.multi-scattering`, `sky.sky-view` | `AtmosphereRenderer` |
| `KhaozEngine.Render3D` | `Shaders/sky/programs.json` | `sky.background` | `SkyRenderer` |
| `KhaozEngine.Render3D` | `Shaders/sky/programs.json` | `sky.starfield` | `StarfieldRenderer` |
| `KhaozEngine.Render3D` | `Shaders/ao/programs.json` | `ao.horizon`, `ao.composite` | `OpaqueAmbientOcclusion` |
| `KhaozEngine.Render3D` | `Shaders/decal/programs.json` | `decal.ground` (default and `ambient-blob`) | `GroundDecalRenderer` |
| `KhaozEngine.Render3D` | `Shaders/effects/programs.json` | `effects.line`, `effects.billboard`, `effects.particle`, `effects.distortion` | Line, fill, depth-line, billboard, particle and distortion renderers |
| `KhaozEngine.Render3D` | `Shaders/effects/programs.json` | `effects.beam`, `effects.textured-billboard`, `effects.trail`, `effects.overlay-mesh` and their `-motion` programs | `BeamRenderer`, `TexturedBillboardRenderer`, `TrailRenderer`, `OverlayMeshRenderer` |
| `KhaozEngine.Render3D` | `Shaders/foliage/programs.json` | [Foliage colour](#foliage-colour), [shadow casters](#shadow-casters) | `ModelRenderer`, `ModelMotionResources`, `FoliageShadowRenderer`, `PointShadowRenderer` |
| `KhaozEngine.Render3D` | `Shaders/ground/programs.json` | [Lit ground](#lit-ground) | `ModelRenderer` |
| `KhaozEngine.Render3D` | `Shaders/model/programs.json` | [Lit model and motion programs](#lit-models) | `ModelRenderer`, `ModelMotionResources` |
| `KhaozEngine.Render3D` | `Shaders/outline/programs.json` | [Silhouettes and target outlines](#silhouettes-and-target-outlines) | `SilhouetteRenderer`, `TargetOutlineRenderer` |
| `KhaozEngine.Render3D` | `Shaders/shadow/programs.json` | [Cascade and point shadow programs](#shadow-casters) | `ShadowMapRenderer`, `PointShadowRenderer` |
| `KhaozEngine.Render3D` | `Shaders/water/programs.json` | [Water surface](#water-surface) and [caustic programs](#water-caustics) | `WaterRenderer`, `WaterCausticRenderer` |

Each owner reads its assembly's bundle once, through a static `Lazy<GpuShaderBundle>`. Graphics owners call
`CreateShaders(bundle.Get(id, variant))`. The ocean producer calls `CreateComputeShader(bundle.GetCompute(id, variant))`
for each pass. `sprite` and `sprite.masked` share the sprite vertex stage through `khaoz.sprite`, so both programs
carry byte-identical vertex payloads. `Render3DShaderBundle` loads the single Render3D bundle for the post chain,
transitions, motion-vectors view, ocean FFT, atmosphere LUTs, backgrounds, opaque ambient occlusion, decals,
effects, lit ground and models, foliage colour, silhouettes and target outlines, shadow casters,
water surfaces and caustics.
The post programs import `khaoz.fullscreen` for their fullscreen triangle. The blit samples the chain output
with the orientation and transparency settings.
Both tonemap variants use the operator in `khaoz.tonemap` and preserve source alpha. The `grade` variant
defines `KHAOZ_COLOR_GRADE=1` to add the lookup texture at set 0, binding 3, and blends its result after tonemapping.
FXAA samples mip zero because the final blit generates the mip chain after FXAA. Both bloom blur axes share
one program with per-axis uniform buffers. The blur takes UV derivatives before the tap loop and uses them
for every sample because the tap offsets are draw-uniform. The composite flips the blurred texture vertically
to compensate for the three draws in the bloom branch. Distortion takes alpha from the unwarped source to preserve the
background marker. Palette dithering uses pixel position for its 4-by-4 Bayer threshold and keeps source alpha.
Both outline programs use `khaoz.edge` for normal creases, depth discontinuities and perspective distance fade.
`post.edge` uses the chain's flip parity to align its normal and depth samples with the colour image.
`post.edgeTemporal` uses internal pixel centres to keep both images upright for the resolve. One edge weight
outlines the lit colour and the opaque copy before the resolve, keeping the reactive estimate from classifying
the outlines as transparent content. Both programs preserve the alpha of each source image.
The solid transition blends its uniform fill over the final image. The crossfade samples the frozen previous frame
with the final blit's vertical flip and uses the transition's cover as its opacity. The motion-vectors view uses
the same flip to align its motion target with the final image and tests the background sentinel in the U channel.
The temporal resolve and its supporting passes use the shared bundled fullscreen vertex stage.

### Atmosphere and backgrounds

The three atmosphere LUT programs evaluate the shared transport in `khaoz.atmosphere` at top-left
pixel centres. `sky.transmittance` integrates without input textures. `sky.multi-scattering` samples
transmittance, and `sky.sky-view` samples both static LUTs. The static pair depends on physical atmosphere
settings. The sky-view LUT draws every enabled frame because it depends on the observer altitude and light directions.

`sky.background` and `sky.starfield` draw fullscreen triangles at the cleared far plane. A read-only
`Equal` depth test confines both passes to background pixels and preserves the depth buffer for later draws.
Both derive their coordinates from pixel position and write alpha 1. The sky selects the palette gradient
or the physical directional LUT lookup and solar disc in `khaoz.atmosphere`. In physical mode a fixed
eight-slot loop visits discs using draw-uniform count and type checks. The one-pixel feather derivatives
run before the planet-limb test rejects radiance. The starfield hashes a fixed grid of screen-space cells.
Both renderers load their programs at construction and reuse the shader sets when the output pipeline is rebuilt.

### Opaque ambient occlusion

`ao.horizon` and `ao.composite` share geometry reconstruction through `khaoz.aoGeometry` and use integer
mip-zero loads so depth, normal and diffuse coverage come from the same pixel. Both fragment layouts bind
device depth, geometric normals and diffuse at set 0, bindings 0 through 2. The point sampler stays at
binding 3 to match the runtime layout even though integer loads bypass it. The 160-byte frame block at
binding 4 stores the inverse jittered projection, view matrix, projection scale and AO parameters in that
order. The composite also binds the half-resolution loss texture at binding 5.
The [render pipeline](RENDER-PIPELINE.md#opaque-ambient-occlusion) describes the attachments, blend and scheduling.

### Ground decals

`decal.ground` expands each instance into a bounded quad using the target-safe index helper in
`khaoz.fullscreen`. The fragment reconstructs world position from top-left pixel centres and mip-zero
depth. Its layout binds depth, point sampler, the 96-byte dynamic frame block and normals at set 0,
bindings 0 through 3, followed by the atmosphere buffer, sky-view texture and sampler at bindings 4
through 6. The main and early blob passes bind separate frame slots so the early pass can skip the normal
gate before MSAA normals resolve.

The default writes colour at attachment 0 for ground decals and for early blob shadows on the ordinary
framebuffer. When AO is active, the early blob pass uses `ambient-blob` on a separate framebuffer with
colour and ambient diffuse. It writes the decal's alpha at attachment 1 with zero RGB, so the second
blend attenuates indirect diffuse by the same factor as the colour blend while keeping its coverage
alpha. This pass uses its own two-target layout and selects the variant directly.

### Effects and overlays

Line, fill and depth-line renderers share the default `effects.line` program and keep their own depth
tests and topology. The display billboard and modern particle pass use the defaults of `effects.billboard`
and `effects.particle`. The default `effects.distortion` writes the offset field for `post.distortionApply`.

Textured billboards, beams, trails and overlay meshes use the [model output selector](#model-framebuffer-outputs).
Each ordinary program has a default and `visibility3` variant. Each `-motion` program has a default and
`visibility4` variant. `model-preserve.slang` gives all four families the same fragment output shape. The
fragment writes colour and emits zero for the geometric normal, device depth, motion and lit visibility
outputs present in that shape. Their destination-preserving blends keep the opaque guides intact for
outlines and temporal resolve. These draws use the ordinary model framebuffer after AO composition, so
they require only its motion and visibility variants.

Billboards after post use `khaoz.tonemap` to map haze into display space before combining it with the
billboard's source colour. Particles use premultiplied fog and scale haze by coverage and the
non-additive fraction. Textured billboards, beams and trails use the shared linear fog composition.
Effect and decal owners follow the [construction rule](RENDER-PIPELINE.md#render-resource-creation-failures)
when loading shaders and replacing pipelines.

### Lit models

`model.rigid`, `model.rigid-dissolve`, `model.skinned` and `model.skinned-dissolve` use the existing
frame, material and instance data. The rigid layout binds those resources at set 0. The skinned layout
uses set 0 for frame and draw data, set 1 for material resources and set 2 for the current bone palette.
Ordinary CPU skinning uses the rigid programs with vertices already deformed on the CPU. `khaoz.material` takes the
material samples before cutout or dissolve discards so texture gradients stay defined. `khaoz.dissolve`
anchors the mask in world coordinates, applies the complement for crossfades and supplies the emissive
edge weight. The ordinary rigid program also applies the opted-in interior cut after sampling.

The motion programs are `model.rigid-motion`, `model.cpu-skinned-motion`,
`model.cpu-skinned-dissolve-motion`, `model.skinned-motion` and `model.skinned-dissolve-motion`.
Rigid motion reads keyed previous instance transforms at set 1, binding 1. CPU-skinned motion reads
previous world positions from a vertex stream. GPU-skinned motion reads the previous world matrix and
palette at set 3. The motion clips use unjittered transforms, and rasterization uses the same jittered
projection as ordinary model draws.

All model programs use the [framebuffer output variants](#model-framebuffer-outputs). The visibility
attachment records the same key-shadow sample used for lighting. The ambient diffuse attachment stores
albedo times indirect diffuse times fog transmission, with coverage alpha one, so AO subtracts only
the indirect contribution.

### Foliage colour

`foliage.lit` and `foliage.lit-motion` use the full model receiver layout at set 0. Eligible untextured
opaque meshes use `foliage.opaque` and `foliage.opaque-motion`. Their reduced set 0 binds the frame,
point lights and clusters, key shadow texture and sampler, base and transient point shadow textures,
atmosphere uniform and sky view pair, water volumes and caustic pair in that order. The first draw
after a receiver replacement builds the subset from the new default generation before retiring the old set.

Both routes use the same foliage placement and analytic displacement. Set 1 binds the 288-byte foliage
uniform block in a 512-byte dynamic slot. The vertex stage reads the model mesh and the 96-byte foliage
instance stream. Motion adds the frame uniform at set 2 and evaluates displacement with both frames'
inputs. The `foliage.prepared-lit` and `foliage.prepared-opaque` pairs append `SceneAnchor` at set 2
or at set 3 when motion uses set 2. They keep transforms, focus and interactors anchor-local, use
the absolute anchor for wind and shiver phase, and use the relative anchor for lighting and projection.
The previous view-projection is already rebased to the current frame origin, so both projections use
the same relative anchor. All eight programs use the [model framebuffer output variants](#model-framebuffer-outputs).
Preparation and drawing create the required pipelines on first use. Changes to active
opaque outputs rebuild the required pipelines before publishing the replacement.

The Windows FXC validation compiles all 32 colour keys and five caster keys from the embedded
bundle with their named entries. It checks both sides of the vertex and pixel register linkage,
including lane masks, output widths and floating-point endpoint types. The 16 opaque keys also check the material
sampling cut against their full variants with the same outputs. The [capture procedure](CROSS-PLATFORM.md#authoring-shaders-that-pass-on-all-three-backends)
records the optimized pixel listings and both stage payload pins for those keys.

### Lit ground

`ground.splat` and `ground.tile` load at model renderer construction. Their `-motion` programs load
when a temporal framebuffer needs them. All eight programs in the
[ground manifest](../KhaozEngine.Render3D/Shaders/ground/programs.json) use the
[model output variants](#model-framebuffer-outputs) and join the model pipeline transaction before
publication. Ground motion projects the same world vertex through both cameras and uses the current
clip when the previous camera is invalid.

Set 0 binds the shared frame UBO, light and cluster buffers, atmosphere at binding 3 and water volumes
at binding 6. Set 1 holds the fragment material UBO, albedo array, normal array for splat, material sampler,
key atlas and sampler, and the two point atlases. Motion adds the vertex MotionFrame UBO at set 2.
Splat uses a triplanar shading normal and writes the geometric normal to the normal target. Plain tile
interpolates weights and brightness while carrying the per-triangle material slots flat. Both take
world-position derivatives before branching and share the lit receiver's shadows, water and fog.
Tile relief adds a surface array after albedo for mapped normals and roughness. The
`ground.relief` and `ground.relief-hex` programs and their motion counterparts load on demand.
Every hex variant defines `KHAOZ_TILEGROUND_RELIEF_HEX`. Ambient occlusion prepares both relief pipelines
for the extended framebuffer when it activates.

### Silhouettes and target outlines

The [outline family](../KhaozEngine.Render3D/Shaders/outline/programs.json) supplies the inverted hull
through `outline.silhouette` and `outline.silhouette-motion`. The renderer selects the default or
`visibility3` / `visibility4` variant from the actual base model outputs. The hull blends its color
and preserves the normal, depth, motion and visibility destinations. Its dynamic draw block and
interior-cut texture and sampler sit in sets 0 and 1.

The target outline renderer requests `outline.rigid-full`, `outline.rigid-visible`, `outline.skinned-full`,
`outline.skinned-visible` and `outline.composite` on construction. Mask pipelines are built against the
actual mask framebuffers.
Rigid and CPU-skinned draws bind the interior-cut map at set 2. GPU-skinned draws bind the dynamic
linear palette at set 2. The rigid masks compute UV gradients before the interior cut and pass them
to the alpha sample after the cut. The skinned masks sample alpha in uniform flow before any discard.
Both visible masks compute the depth slope before discarding pixels. They store unbiased depth for
the composite and use the slope bias for the hardware depth test. The coverage masks use these same
rules with their [pulled vertex programs](#pulled-coverage).

The silhouette and target outline GPU parity tests draw through the production outline bundle and a separate
[test fixture bundle family](../KhaozEngine.Render.Tests/Gpu/Shaders/landing12Graphics/programs.json). The reference
compositor calculates its own fullscreen positions and UVs. The reference masks take the derivatives they need
before fragment rejection. The parity tests read back both renders.

The test build records resolved Slang dependencies for the outline references in `landing12Graphics`, the
gather helper in `landing12Scene`, and the classifier, gather, half-moment, precise-lock and fullscreen references
in `temporalVisibilityProbe`. The independence tests apply each module's fixture-only allowlist to its transitive
dependencies.

### Shadow casters

The cascade programs cover rigid solid, dissolve and cutout, and skinned solid and dissolve. The point
programs cover rigid and skinned solid and dissolve, plus the atlas row clear. Every dissolve route has
an inverted counterpart. Each id in `Shaders/shadow/programs.json` uses the empty variant. The cascade
sets load when the model renderer constructs its directional atlas. The point sets load when the point
pass is first created. Both follow the [atlas construction rule](RENDER-PIPELINE.md#render-resource-creation-failures).

Cascade casters write light-space depth to R32F. The vertex clamps raster depth at the near plane and the
fragment clamps the interpolated, unclamped depth before storing it. Raster clipping still rejects geometry
past the far plane. Solid casters write back-face depth for the receiver bias, and cutout cards write both faces.
The atlas uses point samples because the receiver filters depth comparisons.

Point casters write normalized linear distance to R32F and use perspective depth to resolve the closest surface.
The near radius and exclusion box remove the light fixture's own geometry. `shadow.point-clear` uses the
target-safe fullscreen triangle in `khaoz.fullscreen` to write far depth and distance under the row scissor.

The dissolve programs share the model noise function. They scale the world-anchored noise coordinate in the
vertex with the cascade or face slot's scale. The inverted programs keep the other half of the noise mask
during an HLOD transition. Rigid dissolve binds the interior-cut texture and sampler at set 1. Cascade cutout
binds albedo at set 1 and interior cut at set 2. Skinned casters use the model palette at set 1 for cascades
and set 2 for point shadows, with point casters reading their per-draw transform from set 1.

`foliage.cascade` and `foliage.cascade-cutout` use the same displacement as foliage colour, with
the camera projection for wind fade and the light projection for rasterization. The two dynamic
uniform blocks are at sets 0 and 1. The cutout programs sample material albedo at set 2 with implicit
LOD before branching on the varying alpha cutoff. `foliage.prepared-cascade` and
`foliage.prepared-cascade-cutout` also bind the scene anchor at set 3. The opaque prepared
pipeline leaves set 2 empty so both prepared routes keep the same anchor slot. Cutout and prepared
point rejection return from the fragment entry after discarding so Metal skips the depth write.

`foliage.prepared-point` draws the anchored instances at their rest transforms. It shares the
point caster's distance and clearance rules, with the dynamic face uniform at set 0 and the scene
anchor at set 1. Ordinary foliage point shadows use `shadow.point`. All five foliage caster ids
use the empty variant. Pass preparation queues the required pipelines before the cascade upload or
point atlas clear and joins native compilation at the first foliage draw. If culling leaves no
foliage draws, a successful pass finishes preparation at its end so later passes reuse the
pipelines.

### Pulled coverage

The [coverage family](../KhaozEngine.Render3D/Shaders/coverage/programs.json) draws the published
coverage surface in the model, cascade, point and outline passes. The model routes include dissolve
and motion and use the [model framebuffer output variants](#model-framebuffer-outputs). The cascade
and point routes each have plain, dissolve and inverted dissolve programs. The full and visible
outline masks have separate entries. Only the plain cascade fragment has no discard.
The model samples material textures in uniform control flow, then applies alpha and dissolve rejection
before clustered lighting. Surviving pixels use the saved dissolve mask and threshold for the emissive edge.

All routes use [precise vertex math](#precise-vertex-math) and share the carry's binary32 arithmetic
helpers for projection. The reducer rounds each product, then sums x, y, z and w in order. Metal
can contract within an expression even with fast math off. Its product helper rounds with FMA and
negative zero. Direct3D 11 uses `precise` for both products and sums. Fragments use default math.
These routes have no vertex streams. The vertex ID starts at zero and the shader adds the
draw's first corner to find the index. Pull set 1 on cascades and set 2 elsewhere carry the current
records, static indices, dynamic draw uniform and previous records in order. Vulkan allocates three
storage descriptors and one dynamic uniform descriptor for that set, even when a variant leaves a
binding unread. Uniform slots are 256 bytes apart with an 80-byte bound range. Model motion reads
the preceding submitted records using the previous base and matrix, or uses the current matrix when
seeding correspondence.

The device projection test pairs each of the seven shipped pulled vertex stages with its own bundled
flat readback fragment. It verifies the fixture key and both stage payloads at the backend factory.
The fragment consumes the full varying signature and stores interpolated depth and the relevant flat
depth and motion channels.

### Coverage carry

The coverage bundle provides five precise compute programs. Each dispatch uses groups of 64 threads
along X. The frame header supplies the stride in 32-bit words.

| Dispatch | Program | Frame stride word | Additional binding |
| --- | --- | --- | --- |
| Skin | `coverage.carry-skin` | 1 | |
| Transport | `coverage.carry-transport` | 3 | CarryTable at 4, read-only |
| Basis | `coverage.carry-basis` | 4 | |
| Gather | `coverage.carry-gather` | 3 | |
| Publish | `coverage.carry-publish` | 3 | CovCurrent at 4, read-write |

Set 0 holds CovStatic and CovFrame at slots 0 and 1, read-only, and CovWork and CovResults at slots 2
and 3, read-write. Vulkan allocates four storage descriptors each for Skin, Basis and Gather and five
each for Transport and Publish. The reflected layout includes every declared slot. An entry can omit
an unused slot from its emitted code and keeps the original indices of the remaining arguments. The
shaders declare byte-address storage, so Transport uses `t2` for its additional binding and Publish
uses `u2`.

The carry owner resolves all five bundle keys, creates layouts, shaders and pipelines, and joins
deferred shader creation before making any pipeline available to recording. Carry and pulled
graphics use the [coverage refusal policy](EQUIPMENT-COVERAGE.md#runtime-carry-refusal-and-history).
A failed candidate releases through the scene's retirement queue if setup cannot be drained.

Gather records position failures with an integer OR. Publish selects one complete surface per actor
and reduces its ordered unsigned bound words. The workgroup barriers include tail lanes. Native
direction math preserves the product rounding before each add or subtract, including on Metal.

### Ocean FFT

`ocean.row` and `ocean.column` are the two Slang translations of the ocean's inverse FFT. Both use
`computeMain` and select `n32`, `n64`, `n128` or `n256` through the manifest's `KE_OCEAN_N` define.
Each pass dispatches `(N, cascadeCount, 1)` groups of `(N / 2, 1, 1)` threads. The row pass evolves the
spectrum and transforms it along X. The column pass transforms along Z, accumulates foam and writes
the maps. Their shared `khaoz.oceanFft` module uses bit-reversed input and positive inverse twiddles
without normalization. Each lane handles one butterfly across four packed complex fields. The module
contributes no descriptor slots. Its workgroup-local scratch is 8 KiB at 256 points, and workgroup
barriers separate the reads and writes in each in-place stage.

All bindings are in set 0 and visible to compute. Both passes use the same 80-byte uniform block with
three cascade vectors followed by timing and foam vectors.

| Pass | Binding | Resource | Metal slot | D3D11 register |
|---|---|---|---|---|
| Both | 0 | `Params`, uniform buffer | buffer 0 | `b0` |
| Row | 1 | `H0Buf`, read-write byte-address buffer for 16-byte spectrum elements | buffer 1 | `u0` |
| Row | 2 | `WorkBuf`, read-write byte-address buffer for 8-byte complex row results | buffer 2 | `u1` |
| Column | 1 | `WorkBuf`, read-write byte-address buffer for 8-byte complex row results | buffer 1 | `u0` |
| Column | 2 | `FoamBuf`, read-write byte-address buffer for 4-byte foam values | buffer 2 | `u1` |
| Column | 3 | `OceanMap`, storage texture | texture 0 | `u2` |

The column shader uses store-only `WTexture2DArray<float4>` with `rgba16f`, so D3D11 needs no typed
UAV load. For `C` cascades, the array's first `C` layers carry displacement and its next `C` layers
carry slope, foam and Jacobian. `water.surface` and `water.clipmap` sample displacement in the vertex
stage and derivatives and foam in the fragment stage.
The column dispatch and sampling draw share the scene's command list. When water uses mipmaps, the
producer copies the output layers to a sampled array and builds its mip chain on that list before the draw.
A shape change installs a replacement after both native shaders, pipeline build, spectrum upload and
priming succeed. If preparation fails, the last completed bake stays live. Candidate textures and buffers
are released after any queued setup work completes.

### Water surface

`water.surface` uses the position-only vertex stream for flat quads and the camera-focused grid.
The renderer loads it during construction. `water.clipmap` adds the coarse-neighbour offset, cell
size and morph weight and loads when a frame prepares a displaced clipmap plane. Triangle fields
select `water.triangle` or `water.clipmap-triangle` with the same geometry. Their fragment stage
uses a 27-step unsigned restoring quotient and nearest-even binary32 rounding so target fast math
cannot change the ordered interpolation or its handling of signed zero and subnormal values.

All five surface programs use the same 17 bindings in set 0. Bathymetry, the FFT array and the dynamic
1136-byte Water block are visible to both stages. Each plane binds a 1280-byte range and advances
the dynamic offset by 1280 bytes. The fragment stage uses resolved scene depth, the atmosphere LUT,
the optics field, the shadow atlas, the 992-byte model frame prefix and the copied scene colour.
The model frame and atmosphere may be borrowed. A standalone water renderer binds a 1024-byte
frame buffer for neutral shadows. If pipeline creation or device readiness fails, output replacement
preserves all current pipelines for retry.

Only `water.bounded` uses set 1. Binding 0 holds local-to-render and render-to-local matrices in a
256-byte dynamic slot. Binding 1 reads original-domain triangles through a read-only byte-address
buffer, matching the raw Direct3D 11 view. The count is at byte 4 and each triangle has three
16-byte points starting after the 16-byte header. The fragment transforms the displaced position
back to the mesh domain before testing either winding, with shared edges included.

The entry binds the textures and hands them to the shared water modules for sky reflection, waves,
shore foam and surface lighting. A refused neutral colour upload drains queued device setup before
releasing the candidate. Preparation can then retry without changing borrowed shadow bindings.

### Water caustics

The first participating body loads `water.caustic-field`, `water.caustic-subtract` and `water.caustic-sheet`
from the Render3D bundle. The pipelines become device-ready before the scene takes ownership. Each entry
declares its own set 0. Binding 0 is the dynamic 192-byte `CausticBody` block in a 256-byte range. The
field reads it in both stages. Subtract and sheet read it in the vertex stage. Sheet also reads its
surface-field texture and sampler at vertex bindings 1 and 2 and takes one 12-byte instance per patch and
depth slice. The shared caustic module carries the block type and atlas coordinates without bound resources.

See [Water caustics](RENDER-PIPELINE.md#water-caustics) for pass order, blend and atlas lifetime.

## The manifest

A project lists its programs in a `programs.json` beside its sources:

```json
{
  "programs": [
    {
      "id": "post.tonemap", "source": "tonemap.slang", "vertex": "vertexMain", "fragment": "fragmentMain",
      "variants": [ { "name": "" }, { "name": "grade", "defines": { "KHAOZ_COLOR_GRADE": "1" } } ]
    },
    { "id": "reduce", "source": "reduce.slang", "compute": "computeMain" }
  ]
}
```

- `id` names the program in the bundle and is unique across the root manifest and all its family manifests.
- `source` is the program's entry file, a `.slang` file at a relative path inside the manifest folder.
- A graphics program names both Slang entry points with `vertex` and `fragment`. A compute program names
  its single entry point with `compute`. Each entry point is an identifier.
- Graphics programs may set `vertexPreciseMath` and compute programs may set `computePreciseMath`.
  Either field requires a boolean and defaults to false. [Precise vertex math](#precise-vertex-math)
  and [precise compute math](#precise-compute-math) describe the policies.
- `variants` is optional. Without it a program has one variant, the empty name. With it each variant has a
  unique name and optional `defines`, a map of identifier to string value that the build step passes to
  slangc as `-D NAME=value` for every stage and target of that variant. A nonempty name must match
  `[A-Za-z_][A-Za-z0-9_]*(?:-[A-Za-z0-9_]+)*` in full. Names are compared ordinally. A runtime caller
  picks one with `bundle.Get(id, variant)` for graphics or `bundle.GetCompute(id, variant)`. The empty
  name is the default.

A root manifest can list `include`, `programs`, or both:

```json
{
  "include": [
    "ao/programs.json", "decal/programs.json", "effects/programs.json",
    "model/programs.json", "ocean/programs.json", "post/programs.json",
    "shadow/programs.json", "sky/programs.json"
  ]
}
```

Each include uses `/` and points to a `programs.json` one folder below the root manifest. The family folder
name cannot contain a dot because the first dot in a program id separates its family from the rest of the id.
A family manifest lists its own `programs`. Each id starts with the family folder and a dot, such as `post.blit`.
A `source` path such as `blit.slang` is relative to the family manifest's folder. The build reads the root programs
followed by each listed family's programs. The bundle sorts by id then variant, so reordering the include
list preserves the bundle bytes. Render3D's root `Shaders/programs.json` lists only includes. Add each
family in its own folder and keep the include list alphabetical so parallel changes meet at the list.

The build step refuses an invalid manifest with `ManifestInvalid`, naming the manifest and setting
`ProgramId` when it has read the id. A repeated or invalid include path, or an include in a family manifest,
sets `Parameter` to the offending path when available. A duplicate id or an id outside its family prefix
sets both `ProgramId` and `Parameter` to the id. The stage shape must be complete. Each precision
field belongs to its own program kind, and compute variants cannot declare fragment target defines.

### Fragment target defines

A graphics variant may set `fragmentTargetDefines`, such as `{"metal":{"USE_HALF":"1"}}`. Its exact target keys
are `spirv`, `metal` and `hlsl`. Each maps macro identifiers to string values. A macro can appear for several
targets, but a target macro cannot also appear in the variant's shared defines. The build combines them in
ordinal macro order for that fragment target only, and uses those arguments for both slangc and the stage
cache key. Omitted and empty maps preserve the default compile arguments.
Use target defines for local shader math or sampling while keeping resource layouts and fragment inputs and
outputs identical. Use a separate variant for a different layout or signature.
The build checks the emitted color attachment indices and input interpolation as well as reflection.

An invalid `fragmentTargetDefines` map, including any such map on a compute variant, sets `Parameter` to the
offending property, target or macro name. A fragment signature mismatch across targets names the
`EntryPoint` and `Varying`.
If multiple emitted definitions could be the fragment entry, the build raises `AmbiguousFragmentEntryPoint`
with `ProgramId`, `Variant` and `EntryPoint`.

## Writing a program

- Every resource carries `[[vk::binding(binding, set)]]` and every user varying `[[vk::location(n)]]`, so a
  renderer's declared layouts mean the same set and binding on every backend.
- slangc reflects every global of the compiled file into the program's bindings, used or not, and the build
  step requires a graphics program's vertex and fragment reflection to agree. Each entry file declares
  exactly the resources its program binds. A variant that adds resources guards their declarations with its
  manifest define. Shared modules declare types and functions without bound resources, since slangc numbers
  imported resources after the entry file's own and would break the Direct3D 11 register rule.
- Declare resources in set then binding order, which keeps every register file in the order that rule needs.
- A vertex stage with user varyings returns one flat struct. slangc 2026.23 crashes emitting Metal for a
  vertex output that nests a struct of two or more varyings
  ([shader-slang/slang#8183](https://github.com/shader-slang/slang/issues/8183)).
- Slang lowers a scalar `?:` to a branch, so a derivative (`fwidth`, `ddx`, `ddy`) that feeds one is hoisted
  out of the select into its own statement, keeping it in uniform control flow.
- Fragment derivatives and implicit-LOD samples execute in uniform control flow before any discard or
  pixel-dependent return. Water measures the footprint and shades reflected sky discs before triangle
  depth and optics rejection, then carries the prepared reflection into surface lighting. The SPIR-V
  guard checks every graphics program and variant in all shipped bundles and all bundles embedded in
  `KhaozEngine.Render.Tests`. It excludes only the deliberate `landing12Readers.derivative-negative-*`
  fixtures. Core Vulkan `OpImageGather` reads the base level without derivatives when its six-word
  instruction has only the required operands. Gather forms with image operands and other gather opcodes
  still require uniform control flow.
- Each discard belongs in the fragment entry and immediately returns a zero-initialized target result.
  A shared helper returns its rejection decision to the entry. Metal can otherwise continue after the
  discard and leave stale attachment data. The emitted MSL guard checks every Render3D fragment variant
  against an independent roster, including variants that must emit zero discards.
- Write shifts and masks with unsigned literals (`1u`). A signed literal reaches the HLSL as a 64-bit `L`
  literal.
- A vertex stage that reads its vertex index takes `SV_VertexID` and, on SPIR-V, reads the `VertexIndex`
  built-in through a `__target_switch` (see `KhaozEngine.Gpu/Shaders/scaledCopy.slang`). On SPIR-V slangc lowers
  `SV_VertexID` to `VertexIndex` minus `BaseVertex`, which declares the `DrawParameters` capability the engine's
  Vulkan device does not enable, so Vulkan validation refuses the module.
  `khaoz.fullscreen` force-inlines its triangle, instanced quad and procedural vertex index functions so
  imported calls retain no `DrawParameters` capability.

### Model framebuffer outputs

`ModelShaderOutputs` derives the program and variant choices from the framebuffer shape. Motion selects
the motion program ID. Visibility follows motion when present, and ambient diffuse comes last. The
variant uses the decimal attachment slots, which gives each output a matching shader signature.

| Outputs after colour, normal and depth | Ordinary program variant | Motion program variant |
|---|---|---|
| No visibility or ambient diffuse | Default (`""`) | Default (`""`) |
| Visibility | `visibility3` | `visibility4` |
| Ambient diffuse | `ambient3` | `ambient4` |
| Visibility and ambient diffuse | `visibility3-ambient4` | `visibility4-ambient5` |

`CompiledModelOutputShaders` calls the owner's default factory for the empty variant so model and effect
owners can load ordinary defaults at construction and defer motion sets until needed. It loads other keys
from `Render3DShaderBundle.Source` and caches them by program ID and variant. Rebuilds follow the
[construction and retirement rule](RENDER-PIPELINE.md#render-resource-creation-failures). Both tile relief
modes and the ordinary and prepared foliage colour paths use this compiled selector. Each manifest lists the variants
its programs use. Pulled coverage selects the ordinary or motion program for the same output shape.

Set `KHAOZ_VISIBILITY_SLOT` and `KHAOZ_AMBIENT_SLOT` in the variant's manifest defines. An undefined
define or `-1` omits that field. In the fragment return struct, branch on the slot define and declare the
matching literal `SV_TargetN`. Visibility is a `float` at 3 or 4. Ambient diffuse is a `float4` at the
last colour attachment, 3, 4 or 5. For a preserving pass, emit zero for each preserved output and assign it
the destination-preserving blend attachment.

### Shared modules

Put shared types and functions in a named module under the root manifest folder. For example,
`khaoz/shared.slang` declares `module "khaoz.shared";` and a program in any family imports it with
`import khaoz.shared;`. Shared modules declare no global resources because slangc numbers an imported module's
globals after the entry file's own, which would break the Direct3D 11 register rule.

Render3D keeps its shared modules in `Shaders/khaoz/`. A compute module may own workgroup-local scratch
because it requires no pipeline binding.

| Module | Contract |
|---|---|
| `khaoz.aoGeometry` | `AoParameters` defines the AO frame block. Shared functions choose the full-resolution guide texel, reconstruct its view-space position and normal, and resolve its coverage. |
| `khaoz.atmosphere` | `AtmosphereParameters` mirrors the host's 384-byte uniform block. Geometry and transmittance integration need only that value. Single scattering takes the transmittance texture, and sky scattering takes both LUTs. Sky lookup and fog accept the caller's sky-view texture and sampler. `shadeAtmosphereFog` returns RGB and the transmission for the caller's other outputs. |
| `khaoz.billboard` | Shares the vertex shape, transform and fog blend parameters between the display and textured billboard entries. |
| `khaoz.dissolve` | Shares the world-space mask, complement test and edge weight between model and shadow programs. |
| `khaoz.edge` | `EdgeParams` defines the shared uniform layout. `linearizeDepth` converts perspective depth to view depth, and `edgeWeight` uses the caller's centre samples and neighbouring normal and depth taps to return the outline weight with the configured fade. Each entry binds its own textures and blends the result. |
| `khaoz.effectQuad` | Shares the instanced frame block and polynomial noise between particle and distortion entries. The hash avoids backend-dependent sine rounding. |
| `khaoz.foliage` | Defines `FoliageFrame` and `FoliageVertex`, shares placement and deformation between ordinary and prepared colour and cascade entries, and supplies current and previous clip positions to the colour motion variants. |
| `khaoz.foliagecaster` | Projects the shared deformed foliage pose into a cascade and applies its cutout threshold. |
| `khaoz.fullscreen` | `fullscreenTriangle` generates UV at `TEXCOORD0` before `SV_Position`. `instancedQuadUv` generates the six quad corners in draw order. Both use the backend-specific vertex index. |
| `khaoz.interiorcut` | Loads the cut interval at the render-relative cell with an integer texture load. |
| `khaoz.lighting` | Decodes point lights and clusters, evaluates direct lighting and selects indirect diffuse. |
| `khaoz.litpacking` | Declares the shared lit frame and material data and provides explicit packed lane selection. |
| `khaoz.material` | Samples model maps and combines direct light, indirect diffuse and shadow visibility. |
| `khaoz.motion` | Defines the motion frame block, previous-clip and bone transforms, and UV motion encoding. |
| `khaoz.oceanFft` | Defines the shared ocean uniforms, workgroup scratch and in-place butterfly transform. |
| `khaoz.pointcaster` | Defines the prepared point face uniform, the exclusion-box test and distance normalization. |
| `khaoz.sceneanchor` | Defines the two-vector prepared anchor block and composes its relative translation into view-projection matrices. |
| `khaoz.shadowcaster` | Shares caster vertex inputs, skinning and dissolve tests. |
| `khaoz.shadowvisibility` | Shares cascade projection and PCF between lit models and the water column. Evaluates shadow visibility and shadowed atmosphere fog. |
| `khaoz.tonemap` | `tonemapColour` maps RGB with the caller's exposure, operator and chroma preservation. The entry keeps source alpha and applies any grade after the operator. |
| `khaoz.watervolumes` | Decodes water volume records and evaluates underwater key lighting and caustics. |

Each post entry file defines its vertex wrapper alongside the fragment entry.

```slang
[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }
```

slangc looks for the selected entry point in the compiled file. Keeping both entry points there also
gives the vertex and fragment stages the same reflected bindings for each variant.

## The bundle

A UTF-8 JSON bundle has `format` (`khaoz-shader-bundle`), `version` (`GpuShaderBundle.FormatVersion`, 3),
`slangc` (the version that built it) and `programs`. Each entry carries `id`, `variant`, `kind` and
`bindings`. Every id has one kind across its variants and every id and variant pair is unique. The kind
chooses the remaining fields.

- `graphics` has a required `vertexPreciseMath` boolean and the `vertex` and `fragment` stages.
- `compute` has a required `computePreciseMath` boolean, `workgroupSize` (three positive 32-bit
  unsigned integers in X, Y, Z order) and one `compute` stage.

Each entry allows only the fields for its kind. A stage carries `entryPoint`, base64 `spirv`, `msl` and
`hlsl`. For compute, the loader verifies
that SPIR-V declares exactly one compute entry named `main` and that its single literal `LocalSize` matches
`workgroupSize`. It refuses a `BuiltIn WorkgroupSize` decoration because Vulkan gives it precedence over the
literal mode. Metal and Direct3D 11 use the stored Slang entry point name.

The bindings are the program's binding table, sorted by set then binding, which every backend reads in place of
reflecting the emitted code. Each binding names its Slang parameter and carries:

- `set` and `binding`, its Vulkan descriptor slot, which is also its pipeline layout position.
- `kind`, the `GpuResourceKind` member name for the reflected resource.
- `metal`, its index in the Metal argument table its kind selects. A buffer index above 15 is refused with
  `MetalIndexInStreamRange` naming the parameter, because the engine's vertex streams count down from buffer 30.
- `hlsl`, its Direct3D 11 register index in register space zero, in the file its kind selects.

| Slang resource | Kind | Metal table | HLSL file |
|---|---|---|---|
| `ConstantBuffer<T>` | `UniformBuffer` | Buffer | `b` |
| `ByteAddressBuffer` | `StructuredBufferReadOnly` | Buffer | `t` |
| `RWByteAddressBuffer` | `StructuredBufferReadWrite` | Buffer | `u` |
| Read-only 1D, 2D, 3D or cube texture, including array and multisample forms | `TextureReadOnly` | Texture | `t` |
| `WTexture*` or `RWTexture*`, non-multisampled 1D, 2D or 3D, including 1D and 2D array forms | `TextureReadWrite` | Texture | `u` |
| `SamplerState` | `Sampler` | Sampler | `s` |

Declare storage buffers as `ByteAddressBuffer` or `RWByteAddressBuffer` because Direct3D 11 binds
full-range raw views for both storage buffer kinds. Use byte offsets that match the host records, as
the lit and ocean FFT programs do.

Declare each binding as its own global shader resource. Before joining slangc's SPIR-V, Metal and HLSL
reflection, the builder checks globals and the selected entry point for structured storage. This includes
fields nested in structs or buffer containers and elements of descriptor arrays. `StructuredStorageUnsupported`
carries `ProgramId` and `Parameter`, with a dotted member path such as `Data.Storage` for a nested field.
For an array, `Parameter` names the declaration. Entry-point refusals also carry `EntryPoint`. An entry-point
parameter that would occupy a resource binding, including a uniform packed into a constant buffer, is refused
with `ResourcePlacementUnsupported`, `ProgramId`, `Parameter` and `EntryPoint`. A refusal raised while building a
variant also carries `Variant`, empty for a program without variants, because defines can select the declaration.

The join matches globals by name. Each target must describe the same kind and shape and assign one slot
in the table or file for that kind. Array textures occupy one slot. Combined samplers, feedback textures,
descriptor arrays, texel buffers and other shapes without a bundle resource kind are refused with
`ResourceKindUnsupported`, `ProgramId`, `Variant`, `Parameter` and `EntryPoint` when known.
Nested global resources and missing or conflicting slots are refused with `ManifestInvalid` naming the
global parameter. The vertex and fragment stages must reflect the same table.

Vertex attributes use 32-bit float scalars or vectors of two to four 32-bit floats. The build checks the
SPIR-V vertex entry's input variables that lack a built-in decoration. Slang can retain additional inputs in
Metal and HLSL under the same defines, so each target's structured reflection also supplies its varying
inputs. The check skips system values and outputs. A refusal carries `VertexInputFormatUnsupported`,
`ProgramId`, `Variant`, `EntryPoint`, `Target` and the input name or location in `Varying`.

`GpuShaderBundle.FromAssembly(assembly)` reads the `<AssemblyName>.khaoz.shaders.json` resource, and
`GpuShaderBundle.Load(stream, origin)` reads any stream. Every refusal is a `ShaderValidationException`:

| Reason | When | Identifiers |
|---|---|---|
| `BundleMissing` | The assembly embeds no bundle resource, a build misconfiguration. | `Label` (the resource name) |
| `BundleFormatUnsupported` | `format` or `version` is not the one this reader accepts. | `Label` (the origin), `FormatVersion` (the version read, null when absent) |
| `BundleCorrupt` | Malformed JSON, invalid entry fields, repeated keys, mixed kinds for one id, invalid compute workgroup metadata, or a gap or repeat in a set's bindings. | `Label` (the origin, or the program id for a binding gap or repeat, with its `Set` and `Binding`) |
| `BundleProgramUnknown` | The lookup names a program the bundle lacks. | `Label` (the program id) |
| `BundleVariantUnknown` | The lookup names a variant the program lacks. | `Label` (the program id) |
| `BundleProgramKindMismatch` | An existing key belongs to the other getter. | `Label` (the program id), `Stages` (the program's actual stage mask) |

The reader rejects duplicate JSON members at any depth, then checks the format and version before reading
program entries. Rebuild every assembly with an embedded v1 or v2 bundle for the v3 reader.

### Bundle hashes

`ShaderBundleHashTests` records the SHA-256 of the exact embedded bundle in
`KhaozEngine.Render.Tests/Gpu/shader-bundle-hashes/<assembly>.sha256.txt`. In the same directory,
`<assembly>/<family>.sha256.txt` pins every program, variant, stage and payload in a family. The family
name is the part of a program ID before its first dot, or the whole ID when it has no dot. The test checks
every embedding assembly and requires the family files to cover its payloads exactly. It also compares the
shipped assembly roster with declared shader manifests and available binaries from managed runtime package
projects, including projects outside the Render.Tests dependency graph.
A pass on macOS, Linux and Windows proves the bundles are byte-identical across hosts.
After a deliberate shader change, run the goldens on all three backends first, then
`scripts/update-shader-bundle-hashes.sh`, and read the diff: a moved line names the program, stage and
payload that changed.

## The build step

### Opting a project in

A project opts in with one property, a path relative to the project folder:

```xml
<KhaozShaderManifest>Shaders/programs.json</KhaozShaderManifest>
```

`Directory.Build.targets` imports [`build/KhaozEngine.Shaders.targets`](../build/KhaozEngine.Shaders.targets),
which does nothing for a project without the property. With it, the project gains:

- A build-only reference to [`tools/KhaozEngine.ShaderBuild`](../tools/KhaozEngine.ShaderBuild), so the tool
  builds first. The reference sets `ReferenceOutputAssembly="false"` and `PrivateAssets="all"`, so the owning
  assembly never references the tool and its package never lists it as a dependency.
  [DEPENDENCY-SEAMS.md](DEPENDENCY-SEAMS.md#shader-build-tool-a-build-only-edge) records the edge.
- The `KhaozBuildShaders` target, which runs `dotnet exec KhaozEngine.ShaderBuild.dll --manifest <manifest>
  --out <bundle> --pins build/slangc.pins.json --cache-dir <intermediate cache>` before the resource and compile steps.
- The bundle at `$(IntermediateOutputPath)khaoz.shaders.json`, embedded with the logical name
  `<AssemblyName>.khaoz.shaders.json`, which is the name `GpuShaderBundle.FromAssembly` reads.

### Incrementality

`KhaozBuildShaders` declares its inputs and its one output, so a build with nothing changed skips the tool
and embeds the existing bundle. The inputs are the root manifest, every `programs.json` under its folder
(`KhaozShaderManifestPart`), every `*.slang` file under the same folder (`KhaozShaderSource`, which a project
can extend), `build/slangc.pins.json` and the tool assembly. The target also depends on a list of those input
paths in the intermediate directory. MSBuild rewrites the list only when it changes, so adding or removing an
input reruns the tool even if the remaining input timestamps stay the same. The list also records the
strict diagnostics option. The explicit include and program lists determine bundle membership.

A tool rebuild rebuilds every bundle, and a tool change runs full Product CI. The tool writes the bundle
through a rename, so MSBuild never sees a half-written output. Design-time builds skip the target, and
`dotnet clean` removes the bundle, the input list and the project's stage cache. The shared stage cache stays.

Render tests stage their temporal probe manifest and entries with the other test shaders. The staging
target copies the canonical fullscreen and temporal modules into the test build directory through
explicit input paths. It normalizes every destination before deleting or copying any file. A shared
destination, a path outside the staging root or a link in the staging tree fails the build with the
involved paths. The target escapes literal paths for MSBuild so copying, rewriting and deleting
files use the same paths the target validated. The production manifest is outside that input set.

When the target reruns, two caches hold the code, reflection and diagnostics from individual entry point and
target compiles:

- The project cache, `$(IntermediateOutputPath)khaoz.shader-stages`, belongs to one project in one checkout.
- The shared cache, `khaozengine/shader-stages` under the user's local application data folder, serves every
  checkout on the machine, so a new worktree reuses the stages another one compiled.

The tool reads the project cache first, then the shared one, and runs slangc when both miss. A shared hit is
copied into the project cache, and a fresh compile goes into both. The tool reports how many stages it compiled
and how many each cache answered, which a build shows at detailed verbosity.

The key includes the cache format, the shader tool assembly identity, the pinned slangc version and verified
archive SHA-256, the host, the staged source paths relative to the manifest folder, the compiler arguments and
whether the SPIR-V output was validated. The archive digest covers the executable and its bundled libraries.
Temporary output paths are excluded and the temporary include root is represented by its fixed role as the
staging directory. Tracking source paths also invalidates entries when a newly added file can change how Slang
resolves an import.

No part of the key depends on where the checkout is. slangc only sees the temporary staged copy, so its code and
reflection never name the checkout. Diagnostics are stored with paths relative to the manifest folder, and a hit
reports them at the source files of the checkout being built. The tool assembly identity is its module version
ID, which covers the paths in its debug information, so the tool project maps its folder to a fixed path with
`PathMap`. Debug and Release builds of the tool, and builds by different SDK versions, still key apart.

slangc emits each compile's dependencies through `-depfile`.
A hit requires the same SHA-256 for each recorded, LF-normalized dependency and a matching hash for the entry
itself. The tool recompiles missing or damaged entries and replaces them through a rename. It reruns SPIR-V
validation when enabled, and runs the entry point, reflection agreement and Direct3D 11 linkage checks on cached
outputs too.
[Slang dependency file writer](https://github.com/shader-slang/slang/blob/v2026.23/source/slang/slang-emit-dependency-file.cpp)

One build at a time owns a project cache. It holds ownership through the atomic bundle replacement and prunes
the entries it did not use after the replacement succeeds. A build that finds the project cache owned reads and
writes the shared cache only.

The shared cache has no owner, so parallel builds in several worktrees read and write it together. An entry's
file name holds its key and a hash of its dependency contents. Checkouts with different shader edits therefore
keep separate entries, and two builds that compile the same stage write the same file. A build
that cannot read or write the shared cache compiles instead of failing. A shared hit marks the entry as used, to
the nearest day. A project cache hit does not. Once a day a build removes entries unused for 14 days, then the
least recently used ones above 1 GiB.

`KHAOZ_SHADER_STAGE_CACHE` names another folder for the shared cache by absolute path, and `off` disables it. Any
other value produces the `InvalidSharedCache` refusal. To time or check a full compile, run `dotnet clean` on the
project and build with `off`. The shared cache is also off when `CI` is `true` and the variable is unset, because
CI restores the project caches instead.

The tool compiles a stage afresh if slangc reports a dependency outside the staged tree or outputs that
refer to the temporary work folder. A direct invocation without `--cache-dir` uses neither cache. A
version-checked `SLANGC` override compiles without stage caching because its version string cannot identify the
executable and libraries.

### Compiling

The tool copies every `.slang` file under the manifest folder into a work folder with CRLF turned into LF, so a
Windows checkout with `core.autocrlf` builds the same bundle bytes as an LF checkout. Program variants compile
concurrently, with one slangc process at a time per variant. The default limit is four variants or the available
logical processor count, whichever is lower. Set `KHAOZ_SHADER_BUILD_JOBS` to a positive integer to change it.
A value of `1` builds serially. An invalid value produces the `InvalidParallelism` refusal.

The tool collects completed variants and their diagnostics in manifest order. The bundle writer keeps its
canonical program and variant order. If several variants fail, the tool reports the first refusal in manifest
order. Each stage that needs compilation runs slangc once per entry point and target, with each argument
passed separately:

- every call: `-I <staged root>` for imports, plus
  `-matrix-layout-column-major -line-directive-mode none -diagnostic-format vs -diagnostic-color never`.
  The last two change diagnostics only, never output.
- SPIR-V: `-target spirv -profile spirv_1_3`. Metal: `-target metal`. HLSL: `-target hlsl -profile sm_5_0`.
- a precise vertex stage adds `-fp-mode precise -O0`.
- For a compute entry, the build reads its `threadGroupSize` from each target's reflection. The three targets
  must report the same positive literal dimensions. The entry list, entry selection fields and matching
  entry's size must each occur once. A refusal carries `ManifestInvalid`, `ProgramId` and `EntryPoint`.

The bundle is the same bytes on macOS, Linux and Windows for the same commit and pin, which the bundle hash test
proves on every CI host.

The historical measurements for #1965 used the Render3D manifest at `0eb7c9206`. Four clean runs on
2026-11-30 used the same Release shader tool, four
parallel jobs, the digest-verified slangc 2026.23 archive and required SPIR-V validation on a shared Apple M2
Max. Each run wrote a new bundle. Runs 1 and 3 supplied an empty directory with `--cache-dir`, and runs 2
and 4 omitted the argument. The numbers are wall times from `/usr/bin/time -p` around the shader tool
invocation, with the load average recorded immediately before each invocation. [#1965](https://github.com/APKiwiOrg/KhaozEngine/pull/1965)

```sh
KHAOZ_SHADER_BUILD_JOBS=4 KHAOZ_REQUIRE_SPIRV_VAL=1 /usr/bin/time -p dotnet exec tools/KhaozEngine.ShaderBuild/bin/Release/net10.0/KhaozEngine.ShaderBuild.dll --manifest KhaozEngine.Render3D/Shaders/programs.json --out <bundle> --pins build/slangc.pins.json
```

| Run | Stage cache | Wall time | Load average (1, 5, 15 min) |
| ---: | --- | ---: | --- |
| 1 | Empty | 30.40 s | 35.55, 20.35, 16.85 |
| 2 | Disabled | 41.74 s | 48.33, 25.11, 18.71 |
| 3 | Empty | 37.87 s | 26.65, 22.66, 18.14 |
| 4 | Disabled | 41.41 s | 20.76, 21.85, 18.06 |
| Render3D clean | Empty, 828 distinct stage keys compiled | 262.03 s | 9.44, 11.89, 9.72 |
| One shader input edited | 6 stages compiled, 822 cache entries reused | 51.67 s | 11.81, 13.06, 10.88 |
| Same inputs again | Target skipped, 0 stages compiled | 2.46 s | 13.10, 13.14, 11.04 |
| Render3D with water, clean | Empty, 864 distinct stage keys compiled | 218.34 s | 9.04, 9.19, 8.78 |
| Render3D with water, one input edited | 6 stages compiled, 858 cache entries reused | 66.02 s | 7.60, 8.98, 8.80 |
| Render3D with water, same inputs again | Target skipped, 0 stages compiled | 6.12 s | 8.29, 8.88, 8.77 |

The two #1965 cache runs populated 282 entries. All four #1965 bundles matched their pin, and total process
CPU time was between 53.75 s and 55.29 s. The wall times reflect changing host contention.

The six MSBuild rows measured Render3D at `58b950b96` and `b468313ad` on 2026-11-30 UTC, on the same
Apple M2 Max. Both sets used four jobs, verified slangc 2026.23 and required SPIR-V validation with
SPIRV-Tools 2026.4. Wall times come from `/usr/bin/time -p` around the Release MSBuild target, with project
references already built.

```sh
KHAOZ_SHADER_BUILD_JOBS=4 KHAOZ_REQUIRE_SPIRV_VAL=1 /usr/bin/time -p dotnet msbuild KhaozEngine.Render3D/KhaozEngine.Render3D.csproj -p:Configuration=Release -p:BuildProjectReferences=false -t:KhaozBuildShaders -v:d -clp:PerformanceSummary
```

At `58b950b96` the clean tree requested 834 stages across three targets and populated 828 distinct cache entries.
Each rigid or skinned mask pair shares one vertex entry per target. A parallel cold build can launch
a duplicate compile if both requests arrive before the first publishes. The edited run appended a
newline to `outline/composite.slang` and republished its six stage entries. The remaining 822 entries
kept their file identity and timestamps. All three outputs matched the committed bundle digest.

With water, the clean target requested 882 stages across the three targets and populated 864 distinct
cache entries. Appending a newline to `water/caustic-subtract.slang` republished six entries, with 858
keeping their file identity and timestamps. The clean and edited target runs each validated all 294
SPIR-V requests, including cache hits. The next build skipped the target. All three outputs matched
the committed bundle digest.

When MSBuild reruns the target, a stage cache hit skips slangc. The tool still validates cached SPIR-V when
validation is enabled and assembles the bundle from the stage outputs. An unchanged build skips the target.
The expanded manifest's build cost is tracked in [#1980](https://github.com/APKiwiOrg/KhaozEngine/issues/1980).

### Failures

The tool exits 1 when slangc or spirv-val rejects a shader or strict diagnostics rejects a successful
compile. Other refusals exit 2. slangc diagnostics use the `file(line,col): error` form, so MSBuild
reports them as errors at the original source line in an entry file or an imported module.

`KhaozShaderStrictDiagnostics=true` also makes compiler diagnostics fail the build before the tool
publishes the bundle. Render tests set this property so warnings from a successful compile, including
warnings on cached stages, report `StrictDiagnostics` with the original diagnostic, `ProgramId`
and `Variant`.

### slangc: the pin, the override and the cache

[`build/slangc.pins.json`](../build/slangc.pins.json) pins one slangc version. For each supported host
runtime identifier (`osx-arm64`, `linux-x64`, `linux-arm64`, `win-x64`) it names the release archive URL, its
SHA-256 and the executable's path inside the archive. Every bundle records the slangc version that built it.

- `SLANGC` names a slangc executable to use instead of the download. The target passes it to the tool as
  `--slangc`. The tool checks that the override reports the pinned version before compiling.
- Without `SLANGC`, the tool downloads the pinned archive, verifies its digest, and extracts it into the cache.
  A first build with no network fails with a message that names `SLANGC` and the pinned version, and
  leaves no partial cache behind.
- `KHAOZ_SLANGC_CACHE` sets the cache root. The default is `khaozengine/slangc` under the user's local
  application data folder: `%LOCALAPPDATA%` on Windows, `~/Library/Application Support` on macOS and
  `$XDG_DATA_HOME` (else `~/.local/share`) on Linux.

The cache holds one folder per verified archive, `<cacheRoot>/sha256/<digest>/`. A download extracts into a
`.staging-*` folder under the root and is published under `<cacheRoot>/.publish.lock`, an exclusive file lock
that also serialises repairing a damaged folder. Concurrent builds into an empty cache may each download, but
the first to take the lock publishes and the others reuse its folder, and no build reads a half-extracted
folder. A build waits up to two minutes for the lock, then fails with a message naming `SLANGC`.

Windows moves no folder while a program holds one of its files, and a virus scanner opens files that were just
unpacked. The tool repeats a refused move for up to 30 seconds, then fails with a message naming `SLANGC`. If a
held file also stops the cleanup, its `.staging-*` folder stays under the root and can be deleted.

A shared cache root needs working file locking. The publish lock does nothing when
`DOTNET_SYSTEM_IO_DISABLEFILELOCKING` is set, or on a filesystem without working `flock`, such as some NFS
setups. Give each machine its own cache root in those cases.

### SPIR-V validation

The tool runs `spirv-val --target-env vulkan1.3` on every SPIR-V output when it finds a validator: `SPIRV_VAL`
when set, else `spirv-val` on `PATH`. Without one it skips validation, unless `KHAOZ_REQUIRE_SPIRV_VAL=1`, which
turns a missing validator into a refusal. A `SPIRV_VAL` that names a missing file is always a refusal.

### CI

The Product CI Linux job and the `ci` workflow's build job run the tool tests, so both install the distro
`spirv-tools` package and set `KHAOZ_REQUIRE_SPIRV_VAL=1`. The tool tests resolve the real slangc inside
the default test filter, so those jobs need network on a compiler cache miss.

Jobs that build shader bundles in this repository first use the
[`slangc-cache`](../.github/actions/slangc-cache/action.yml) action. It sets `KHAOZ_SLANGC_CACHE` to a
consistent folder under the runner's temp directory and keys the compiler download by layout, runner OS,
architecture and pin file hash. The shared manual stress workflow uses the normal pinned compiler download.

The [Shader stage cache workflow](../.github/workflows/shader-stage-cache.yml) builds stages for
every shader project and publishes the cache on main when shader build inputs change. A manual
dispatch on main can seed the cache. Queue landings reuse the merge group's verdict and skip the
shader build on main. GitHub scopes caches saved on pull request and merge-queue refs to those
refs, so the dedicated workflow supplies the cache other jobs can restore. It also runs daily,
because a .NET SDK update changes the shader tool's module version ID with no push. On Linux x64
it publishes SPIR-V stages both with and without `spirv-val`, since Product CI's Linux job
validates and the other Linux jobs do not. A build prunes the entries it did not use, so the
writer sets the unvalidated entries aside during the validated build and merges them back. Jobs
that add a validator elsewhere, such as the Windows window-system probe with the Vulkan SDK,
compile their SPIR-V stages.

The [`shader-stage-cache`](../.github/actions/shader-stage-cache/action.yml) action restores the
newest `khaoz.shader-stages` directories for the same runner OS, architecture and shader tool
inputs. Each stage still checks its cache context and dependency contents. The shader tool omits
the checkout revision and Source Link so an unrelated commit preserves the tool's module version
ID, locally and in CI. Stages compiled with a different validation mode miss. The workspace path does
not matter.

## Loading a program

`IGpuShaderProgramSource` resolves graphics with `Get` and compute with `GetCompute`, using exact id and
variant keys. A custom source that inherits the `GetCompute` default throws `NotSupportedException`.
`IGpuResourceFactory.CreateShaders(GpuShaderProgram)` produces a graphics shader set.
`CreateComputeShader(GpuComputeProgram)` produces a single compute shader that reports the program's three
validated workgroup dimensions. Factories implement or forward the creation method for each kind they serve.
Inherited factory defaults throw `GpuCompiledShaderUnsupportedException`, derived from
`NotSupportedException`, with `CompiledProgramsUnavailable`, `ProgramId`, `Variant` and `FactoryType`.
Backend factories can also supply `Backend` and `Command`.

- Vulkan hands each stage's effective SPIR-V to `vkCreateShaderModule` through the device's shared module cache.
  slangc names each SPIR-V entry point `main` unless `-fvk-use-entrypoint-name` is passed, and the build
  step omits that option.
  Default compute loads the validated module byte for byte. Both Vulkan providers declare float controls
  before creating a precise compute module. The shader reports the program's X, Y and Z workgroup sizes and the
  device retains the module until teardown. Compute pipeline creation checks the program's bindings against
  the declared layouts before obtaining the native pipeline layout.
- Metal compiles each stage's bundled MSL at runtime with `newLibraryWithSource`, with language 3.2, fast math by default
  and preserve invariance off. It resolves each function
  by its bundled Slang entry point name. macOS caches compiled libraries across processes, so the bundle
  contains source. `CreateComputeShader(GpuComputeProgram)` compiles one compute stage and retains the three
  baked workgroup dimensions for dispatch. Default compute enables fast math. Precise compute disables it.
  Each graphics binding occupies both graphics stages, and each compute binding occupies the compute stage
  alone. Buffer, texture and sampler indices are independent. Metal refuses a bundled buffer index outside
  0 through 15 with
  `MetalBundleBufferIndexOutOfRange` and two bindings sharing a slot in one argument table with
  `MetalResourceUseDuplicate`. Both refusals carry the program id as `Label`, plus `Set`, `Binding` and
  `ArgumentIndex`. Compute table refusals also carry `Stage`. The physical index collision refusal carries `Space`.
- Direct3D 11 compiles each stage's bundled HLSL at runtime with FXC (`vs_5_0`, `ps_5_0` and `cs_5_0`),
  from its Slang entry point name. Each stage's DXBC goes through the disk cache under its own key, which
  covers the stage's HLSL, entry point, profile and effective flags, so two programs with the same stage share
  one entry. The compiled vertex input signature must have contiguous `TEXCOORD` indices.
  `CreateComputeShader(GpuComputeProgram)` exposes the three baked workgroup dimensions. Default compute uses
  the ordinary FXC flags. Precise compute adds IEEE strictness. Shader creation queues the compile, and
  pipeline creation validates the layouts and registers without joining it. Sharing a queued compute result
  also requires the same workgroup dimensions, program id and variant, because the result carries the
  dimensions and FXC failures name the program.

See [precise compute math](#precise-compute-math) for how each backend applies the bundle's precision flag.

### The binding rule

A program's bindings and a pipeline's resource layouts match one to one on every backend. Layout element M of
the layout at set N is binding M of set N, so:

- In each set a program uses, its bindings run from 0 with no gap, and no two parameters share a set and
  binding. The build step refuses any other program with `ManifestInvalid` naming the parameter, and
  `GpuShaderBundle.Load` refuses a bundle carrying one with reason `BundleCorrupt`, the program id as `Label`,
  and the `Set` and `Binding` it stopped at.
- The exact check for bundled graphics and compute requires every binding to have an element of its
  `GpuResourceKind` at its set and binding, and every declared element to have exactly one binding. A set the
  program does not read is declared as an empty layout, and trailing empty layouts are allowed. Any other
  difference, such as an extra trailing element or a non-empty layout the program never reads, throws
  `ShaderValidationException` with reason `BundleLayoutMismatch`, the program id as `Label`, and the first
  unmatched `Set` and `Binding` in set then binding order. Compute refusals also carry `Stage`. On Metal this
  check runs before the layout-shape check, so a program's own refusal is the one a caller sees.

The rule is exact so a program and layout pair that creates a pipeline on one backend creates it on every
backend. Without it Vulkan would accept an unread element that Metal's layout-shape check refuses.

### Direct3D 11 registers

Writable bindings for textures and storage buffers are compute-only. Direct3D 11 graphics UAV binding is
tracked in [#490](https://github.com/APKiwiOrg/KhaozEngine/issues/490). The build refuses a graphics program
that declares a writable binding with `ManifestInvalid`, `ProgramId` and `Parameter`.

Direct3D 11 binds by register, and a program's HLSL names the registers slangc assigned, so a pipeline also
checks that they agree with the engine's register rule (`D3D11RegisterScheme`): each kind takes the next
register of its file in layout order, and set N's registers start after every register the layouts before it
use. After the binding check passes, any binding whose bundled HLSL register differs from the register its
position gives throws `ShaderValidationException` with reason `D3D11RegisterMismatch`, the program id as
`Label`, and the first such `Set` and `Binding` in set then binding order. Compute refusals also carry
`Stage`. Without the check the pipeline would bind the wrong resource with no error. Because the bindings
match the layouts one to one, the rule gives each binding its rank in set then binding order among the
bindings of its register file. Read-only textures and storage buffers share `t`, and writable textures and
storage buffers share `u`.

Use `pickPackedLane` for a runtime lane within a loaded vector, as in the point-light cluster header and slot
tables and the water-volume words. FXC rejects runtime component indexing of a vector read from storage.

slangc numbers each register file in declaration order, so a program declares each file's parameters in set
then binding order. Parameters from different files may interleave freely. The test fixture
[`tools/KhaozEngine.ShaderBuild.Tests/Fixtures/sprite.slang`](../tools/KhaozEngine.ShaderBuild.Tests/Fixtures/sprite.slang)
declares its set 1 buffer before its set 0 texture and sampler. The build step checks the rule and refuses a
program that breaks it with `ManifestInvalid` naming the parameter, so only a bundle the build step did not
write can meet the runtime refusal.

### Direct3D 11 varyings

A `.slang` program also follows the Direct3D 11 varying rules, because FXC matches input layouts by semantic
and packs each stage's signature into registers. Direct3D 11 links the stages by register. A user
varying is a vertex input, vertex output or fragment input that is not a system value (`SV_`).

- Every user varying carries the semantic `TEXCOORD<location>`, where the location is its Vulkan location.
  The input layout names vertex location N `TEXCOORDN`, and slangc emits no semantic for a field that declares
  none, which FXC rejects.
- The vertex output and the fragment input declare their user varyings in ascending location order. The same
  location then lands in the same register in both stages only when the fragment input declares all of the
  vertex output's user varyings, or a leading run of them. A fragment input that skips an earlier varying
  shifts every later one into a different register
  ([#1917](https://github.com/APKiwiOrg/KhaozEngine/issues/1917)).
- The vertex output and the fragment input declare `SV_Position` after their user varyings. With the position
  first in one stage only, FXC places the first varying in a different register in each stage.
  A fragment that only consumes the first UV may declare that varying alone. A uniform fill such as
  `post.transitionSolid` needs no fragment inputs. The sky and starfield read only pixel position, so
  their vertex entry points return only position. FXC can then link it in the same register in both stages.
- A vertex stage with user varying outputs declares every output, the position included, in its return value
  (a struct with the position as its last field). FXC's register order for outputs split between `out`
  parameters and the return value is unverified, so the build step refuses that shape, and a position `out`
  parameter beside any user varying output, instead of guessing.

FXC can pack a later scalar into a spare lane of an earlier `float3`. The shared tile ground signature
carries jitter and the flat overlay slot in `float4` fields. Every user field then needs at least three
lanes, so none fits in the one spare lane of an earlier register. The fragment reads both values from
their first lanes. [Direct3D 11 signature parameters](https://learn.microsoft.com/windows/win32/api/d3d11shader/ns-d3d11shader-d3d11_signature_parameter_desc)

`post.edgeTemporal` reads the interpolated UV with a negligible weight of `1e-30` while deriving its
sampling coordinate from pixel position. This keeps `TEXCOORD0` live before `SV_Position` in the
fragment signature, matching the fullscreen vertex register order under FXC. The temporal resolve family
uses vertex-index fullscreen entries and keeps fragment inputs specific to each pass.

FXC runs only on Windows, so the build step checks all four rules on every program and refuses one that breaks
any of them with `ManifestInvalid`, naming the entry point and the varying. Without the check a program that
passes on macOS and Linux would fail only on Direct3D 11. The check reads the SPIR-V reflection, because
slangc's HLSL reflection numbers varyings in declaration order and ignores `vk::location`. slangc gives a
system-value parameter no binding, so a bindingless `SV_Position` parameter counts as the vertex output or the
fragment input by stage.

### Temporal resolve

The Render3D bundle includes 20 temporal graphics variants for fused resolve, split prepare and
accumulate, depth and visibility stores, Fine history, debug views, the count probe and sharpening.
The renderer selects the pass and its checked or certified variant with the matching resource layout.
Certified Display passes omit current and previous visibility inputs. Fine resolve uses the checked
program and keeps those inputs in every certificate state. At matching grids Fine folds depth and
visibility into classification. Scaled grids use the combined depth and visibility store.

A program's `fragmentTargetDefines` map selects fragment-only defines while building the bundle.
Metal uses `KHAOZ_TEMPORAL_HALF` for narrow accumulation and `KHAOZ_TEMPORAL_CURRENT_LOADS` for
the checked decision. Vulkan and Direct3D 11 use single precision and gather the current block.
Both history blocks use gathers on all three targets. The build checks that target defines preserve
the entry's resource and stage interfaces. Device creation uses the stored program for the selected
backend. Temporal rendering no longer rewrites GLSL or invokes shader source or profile callbacks.

The temporal visibility Slang module takes the case, mask and texture handles as parameters. Its generated
fixed-index block keeps the current 3-by-3 and the two history 4-by-4 reads in the order used by the GLSL
decision. Run `python3 scripts/generate-temporal-visibility.py --check` to verify the checked-in LF bytes,
or pass `--update` to regenerate them after an authoring change.

The standalone render test fixture uses the same module. Separate test variants substitute point loads
for the previous visibility or stored-depth gathers. The frozen GLSL assets record the compiler inputs for
original D, D-prime, and pre-fold Fine. The renderer selects its temporal programs from the Render3D bundle,
including test substitutions by role. The live Fine test compares its submitted draws and stores against
the archive. Hosted run 47085417480 records the original-source qualification on all three backends.

The live form tests read the bundle's SPIR-V, MSL and HLSL. Vulkan preserves the rounded Lanczos angle and
its square with `NoContraction` for history confidence. The lock release keeps its twelve ordered barriers
in the qualified fallback. The depth store uses integer texture loads, so its declared sampler keeps its
layout slot even though the emitted fragment does not use it.

The Windows FXC step compiles both stages of each active temporal capture role with the stored HLSL entry
points and native optimized SM 5.0 settings. To capture the fragment listings, dispatch `cross-platform-gpu.yml`
with `legs=direct3d11-native` and `dumpDxbc=true`. The capture fact fails after printing the listings so the
test runner retains them. On that commit, run `scripts/recapture-taa-dxbc.py <run-id>` to preview the fixture
changes, then use `--write` after inspecting them. Each active listing has a `.hlsl.sha256` companion for
the exact fragment HLSL passed to FXC. Ordinary validation grades the bundled Vulkan and Metal stages as
well as native FXC and the captured listings. Historical GLSL-based listings keep their `.glsl.sha256` companions in
`KhaozEngine.Render.Tests/Fixtures/taa-visibility-dxbc`.

The raw shader corpus retains its historical temporal GLSL rows. Current temporal stage hashes and binding
layouts come from the Render3D bundle, which also supplies the renderer performance tooling's temporal identity.

### Precise vertex math

A manifest program with `"vertexPreciseMath": true` uses precise arithmetic in its vertex stage.

- The build step compiles that program's vertex stage with `-fp-mode precise -O0` for every target.
  The setting is scoped to that vertex stage, so the fragment stage and other programs keep their own
  compile settings and bytes.
- `-fp-mode precise` alone changes nothing in slangc 2026.23 output and emits no float-controls execution
  mode, so only `-O0` changes the compiled bytes. Vulkan therefore declares `SignedZeroInfNanPreserve 32` on
  the vertex entry point before module creation, through `SpirvPreciseMath.Declare`. The pipeline's construction identity digests those declared bytes as the stage artifact, since they
  are what the driver compiles, and keeps the bundled bytes as the stage source.
- A Vulkan device without float controls refuses the program with `GpuShaderPolicyUnsupportedException` and
  reason `FloatControlsUnavailable`.
- Metal compiles the precise vertex stage with fast math off.
  Metal can still contract operations within an expression. Pulled coverage uses FMA with negative
  zero to round each product before its ordered additions. The fragment stage keeps fast math on.
- Direct3D 11 compiles the precise vertex stage with the FXC `IeeeStrictness` flag. Pulled coverage also marks each product and sum `precise` so FXC preserves its
  operation boundaries. The flag is part of that stage's cache key.

### Precise compute math

A manifest program with `"computePreciseMath": true` compiles its compute stage with
`-fp-mode precise -O0` on all three targets. The v3 bundle carries the flag in
`GpuComputeProgram.PreciseMath` alongside the reflected workgroup dimensions and binding table.
An omitted manifest flag keeps the default compile settings.

- Both Vulkan providers declare `SignedZeroInfNanPreserve 32` before module creation. When the selected
  device lacks binary32 float controls, they refuse a precise compute program with
  `GpuShaderPolicyUnsupportedException`, reason `FloatControlsUnavailable` and stage `Compute`.
- Metal compiles the bundled MSL with fast math off for a precise compute stage. It uses the stored
  entry point and canonical Metal binding table, with the workgroup dimensions from the bundle.
- Direct3D 11 compiles the bundled HLSL at `cs_5_0` with FXC `IeeeStrictness` for a precise compute
  stage. The effective flags partition both in-flight compilation and the DXBC cache.

When the precise SPIR-V path encounters an invalid magic word, `ShaderValidationException` reports
`SpirvMagicInvalid` with `Label`, `ActualMagic` and `ExpectedMagic`. An instruction that overruns the
module or lacks required operands reports `SpirvInstructionMalformed` with `Label`, `WordOffset`,
`WordCount` and `ModuleWordCount`.

### Construction identity

Pipeline construction identity records the bundled source and the backend's effective input.
Vulkan records the bundled SPIR-V (`khaozengine.bundle-spirv/1`) as the source, the SPIR-V handed to the
driver (`spirv.bytes/1`) as the artifact. The managed control provider includes the program id and variant
in its compiler flags. The per-device module cache keys on the bytes passed to the driver, including declared
float controls for precise compute. The C++ backend also keys on the entry point and precision flag.
A bundled compute pipeline records a `compute` stage with entry point `main` and all three workgroup
dimensions. Its code-generation digest records the applied precision policy.

On Metal each stage's source digest is its bundled MSL (`khaozengine.bundle-msl/1`), the code-generation options
are `frontend=khaozengine.shader-bundle/1` and the `msl.compile` pin, including the effective fast math
setting for compute. The stage artifact stays
`Unsupported`, because the runtime compile retains no native artifact. A bundled compute pipeline records one
`compute` stage with the Slang entry point name, program id, variant and X, Y and Z workgroup dimensions.
Metal percent-escapes `%`, `,`, `=`, `;` and `|` inside bundle names in compiler flags. This preserves
the ordinal program and variant pair even when a name contains a field or stage separator.

On Direct3D 11 each stage's source digest is its bundled HLSL (`khaozengine.bundle-hlsl/1`), its artifact digest
is the DXBC handed to the device, its entry point is the Slang entry point name, and the code-generation
options are the FXC flags, profile and entry point with `frontend=khaozengine.shader-bundle/1`.
A bundled compute pipeline records one `compute` stage with its program id, variant and X, Y and Z
workgroup dimensions.

The frontend marker identifies the compiled source route. The JSON envelope has its own format version.

### Factory request observation

The managed Direct3D 11, Vulkan and Metal factories have an internal shader request observer for render
tests. Each compiled graphics or compute request goes through it once. Registration is scoped to the test and restored on exit. An active observer sees the
backend, compile policy, program id and variant, and the entry point and digest
of each target payload before the backend compiles, checks a cache or queues work. The observer is unset
by default, so ordinary factory calls do not calculate request digests.

The bundled-only trace checks the requested program key and target payload against shipped embedded
entries, including their precision policy. It records refusals before throwing, so a caller cannot swallow a trace failure. This covers
eager and discarded shader requests before they contribute to a pipeline's construction identity.
`Golden3D_TexturedMeshUsesOnlyBundledShaders` runs the textured mesh golden under this guard through
capture, device drain and disposal. Every request must use the resolved backend and match the key,
entry points and payloads of an expected Render3D graphics program. The test requires the full default
roster used by the scene, including eager terrain, outline and `water.surface` requests. A compute request or backend fallback fails the companion. The golden still compares the rendered grid.
