# Render pipeline: how C# becomes rendered triangles

A high-level (container / "Level 2") map of the path from a C# draw call to pixels on screen. Not line-by-line:
the boxes name the real types so you can jump into the code, but the detail stops at the layer boundaries. For
the GPU strategy rationale (the engine-owned backends, author-once shaders) see
[CROSS-PLATFORM.md](CROSS-PLATFORM.md), and for the Slang build step see [SHADERS.md](SHADERS.md).

## 3D renderer selection

Both renderers use the `Scene3D` front end for scene submission and the frame view. See the
[Render3D renderer contract](../KhaozEngine.Render3D/README.md#renderer-selection) for selection,
supported native features, post filter order, grade fallback and frame lifecycle. The
[native packet contract](../native/README.md#render-domain) covers the wire layouts, recording
order and diagnostics.

A native `Scene3D` owns its CPU submission state, native renderer and retirement queue. Its loads
and admitted uploads publish GPU assets to the native renderer. Standalone retirement creates its
command list and fence when it submits its first batch. The preview host allocates its own offscreen
output. Native equipment coverage reports `UnsupportedAdapter` before allocating carry resources or
staging equipment. The ordinary skinned host still draws.

The flow below describes the managed renderer. The native renderer draws water planes with procedural
waves or the FFT ocean, on either grid, at the same point of the frame, after the ground decals and before the scene color
resolve. It reads bound optics fields and the bathymetry, lights the water column with the same colour copy, dims the
lit receivers under water and throws the caustics of procedural bodies on them. Bounded water draws after the planes.
Rigid and skinned meshes write their motion natively, whichever way the skins are deformed.
Ground draws natively after the rigid meshes, as in the managed renderer: first splat terrain, then tile ground in all
three programs. Splat terrain casts into the cascades and the lamps only while the scene lets it, in both renderers.
Mesh silhouettes draw at the same point of the frame, after the opaque copy and before the depth and normal resolve.
Target outlines of rigid and skinned parts draw over the displayed image and under the lines, as in the managed renderer.
A prop is a rigid mesh per material part in both renderers, and a silhouette uses the normals joined across its parts.
An interior cut reaches the same draws in both: rigid colour and motion, both shadow maps, silhouettes and rigid outlines.
Foliage batches draw natively after the ground, one draw for each visible patch in the managed order. What casts of them
draws into both shadow maps as in the managed renderer: swaying into the cascades, and at rest into the lamps. Prepared
foliage of an admitted upload does the same from its anchor, in any order with the batches of the scene.

## The flow

```mermaid
flowchart TD
    subgraph game["Your game code"]
        GC["scene.Draw(mesh, world, tint)  (3D)<br/>spriteBatch.Draw(tex, rect)  (2D)"]
    end

    subgraph win["KhaozEngine.Windowing - AppWindow (SDL3, or GLFW through Silk.NET)"]
        LOOP["Run(onFrame, onPrepare): the per-frame loop<br/>pump input -> build Frame -> onPrepare(frame)<br/>-> open the frame's list -> onFrame(frame) -> Present()"]
    end

    subgraph r3["KhaozEngine.Render3D"]
        S3["Scene3D<br/>LoadMesh -> MeshHandle;  Begin / Draw accumulate instances"]
        MR["ModelRenderer: instanced DrawIndexed<br/>+ PixelPostProcess chain"]
    end
    subgraph r2["KhaozEngine.Render2D"]
        SB["SpriteBatch: batch quads into<br/>per-frame ring-buffered growable vertex buffers"]
    end

    subgraph gpu["KhaozEngine.Gpu - the backend seam (nothing above touches a graphics API)"]
        DEV["GpuDeviceContext<br/>opaque device / buffers / pipelines / command list"]
        SEL["GpuBackendSelector<br/>KE_GRAPHICS_BACKEND override > user preference > OS probe"]
        CAP["GpuCapabilities -> GpuClip<br/>clip-Y flip + depth range from the live device"]
    end


    subgraph back["Engine-owned backend, chosen at runtime"]
        MTL["KhaozEngine.Gpu.Metal (macOS)"]
        D3D["KhaozEngine.Gpu.D3D11 (Windows)"]
        VK["KhaozEngine.Gpu.Vulkan (Linux and everything else)"]
    end

    subgraph hw["GPU"]
        VS["Vertex shader: world x view x proj"]
        RAS["Rasterizer -> triangles -> fragments"]
        FS["Fragment shader: lit / cel / textured"]
        FB["Framebuffer -> swapchain"]
    end

    SCREEN(["Pixels on screen"])

    GC --> S3
    GC --> SB
    S3 --> MR
    LOOP -. drives each frame .-> S3
    LOOP -. drives each frame .-> SB
    MR --> DEV
    SB --> DEV
    SEL --> DEV
    CAP --> DEV
    DEV --> MTL & D3D & VK
    MTL & D3D & VK --> VS
    VS --> RAS --> FS --> FB --> SCREEN
    LOOP -. Present() .-> FB
```

## Two side-flows that feed it

**Geometry upload (CPU mesh -> GPU buffers), done once at load, not per frame:**

```mermaid
flowchart LR
    PRIM["MeshPrimitives / MeshBuilder<br/>(procedural shapes)"] --> GM["GltfMesh<br/>(CPU vertices + indices)"]
    GLTF["GltfLoader<br/>(runtime .gltf / .glb)"] --> GM
    GM --> LM["Scene3D.LoadMesh"] --> VB["GPU vertex + index buffers<br/>handle = MeshHandle"]
```

The owning assemblies embed the Slang bundles that slangc builds from the [shader manifests](SHADERS.md#engine-programs).
Factories load the bundled program and binding table for the selected backend.
The Render3D bundle supplies graphics programs for post processing, physical atmosphere LUTs,
sky, starfield, opaque ambient occlusion, ground decals, effects, lit models and shadow casters.
`OceanFftProducer` uses compiled compute variants for the row and column passes. The column pass
writes the map that the water draw samples on the same list. Its row pass writes the rows of the next frame into a second
work buffer, for a time it predicts from the last step, and the first frame waits for rows of its own. It has to,
because its schedule was built when no list could order a dispatch behind the one it reads, and it is frozen as it is. The
native renderer writes and reads its rows in the frame that draws them, with one work buffer: the row dispatch, the column
dispatch, the map levels and then the water, all in the frame's list and for the frame's own time. The C++ GPU library
derives the barriers between them, so nothing waits and an uneven step cannot show the waves of another time.

```mermaid
flowchart LR
    SLANG["Slang<br/>(authored once)"] -->|slangc at build time| BUNDLE["Embedded graphics and compute bundle<br/>SPIR-V + MSL + HLSL + bindings<br/>Workgroup size for compute"]
    BUNDLE -->|SPIR-V| BSPV["VkShaderModule (Vulkan)"]
    BUNDLE -->|Compile MSL| BMSL["MTLLibrary (Metal)"]
    BUNDLE -->|Compile HLSL with FXC| BHLSL["DXBC (D3D11)"]
```

## The same path in words

1. Your game calls `Scene3D.Draw(...)` (3D) or `SpriteBatch.Draw(...)` (2D) inside a `Frame` callback that
   `AppWindow.Run` invokes once per frame. The loop runs TWO callbacks per frame, in this order: `onPrepare`
   with no command list open, then `onFrame` with the frame's list open and cleared by default. The explicit
   `AppWindow.RendererInitializesSwapchain` opt-in omits the initial output bind and clear, so the renderer must
   initialize the full output before 2D draws and capture taps. Final 3D composition still binds, clears and
   overwrites the entire output. `GameAppOptions` forwards the same opt-in, default false. `GameApp` splits its own
   body across them (`OnUpdate` + `OnPrepareWorld` in the first, `OnRenderWorld` + the 2D passes in the second),
   so a 3D game's `OnDraw3D` runs in the prepare phase and its recording in the record phase.
2. `Scene3D` accumulates draws as instances keyed by `MeshHandle` (geometry was uploaded once via `LoadMesh`);
   `SpriteBatch` packs quads into per-frame ring-buffered vertex buffers (rotated so a frame's write never races
   the GPU still reading an earlier, in-flight frame's copy). Nothing here references a graphics API.
3. Before anything is recorded, `Scene3D.PrepareFrame(width, height)` runs the frame's pre-recording phase: the
   subsystems whose per-frame GPU work needs a command list of their OWN (the FFT ocean's priming dispatch, which
   is a compute read-after-write and so needs a submit plus a device wait) do it here, where no frame list is
   open. The viewport-aware form also fixes the frame's render targets and builds the resource sets for bound
   optical water. The legacy no-argument `PrepareFrame()` throws when bound water is queued. `GameApp3D` prepares
   with its frame size in the loop's prepare phase. `Render3DPreview.Capture` and every `Render3DSnapshot`
   capture entry point call `Begin` themselves and prepare with their own target size, so a draw callback needs
   no preparation and one that also prepares at that size is a latched no-op. `CaptureWithBackend` returns the
   backend from that same render alongside the pixels. `CaptureSequence` retains one scene and target, renders
   warm-up without readback, then delivers each frame's pixels and backend synchronously. `Render3DSurface.Render`
   records inside the frame's open list and keeps a no-argument safety net, which is a no-op after `GameApp3D`'s
   call (issue #429), so bound water must already be prepared at the frame's size. A custom host calls
   `PrepareFrame(width, height)` after queueing and before recording. Opening a second command list while the
   frame's is recording is refused by the seam's open-recording register on every backend, which is why the
   phase exists and why it stayed when the backend that used to corrupt the frame instead of refusing was
   deleted (issues #423 and #690).
4. At frame end, `Render3DSurface` / `Render2DSurface` flush through `ModelRenderer` / the sprite shader, which
   record commands on `GpuDeviceContext` - the opaque seam (device, buffers, pipelines, command list).
5. `GpuBackendSelector` picked the backend at startup (`KE_GRAPHICS_BACKEND` override, then the game's stored
   user preference, then the OS probe, with a fallback if that backend cannot create a device), and `GpuCapabilities`
   /`GpuClip` fold per-backend clip-Y and depth-range differences in so the renderers stay backend-agnostic.
6. The seam drives the chosen engine-owned backend (`KhaozEngine.Gpu.Metal` / `.D3D11` / `.Vulkan`). Bundled
   programs load the backend payload from the owning assembly. Vulkan consumes SPIR-V directly, Metal compiles
   the bundled MSL and Direct3D 11 compiles the bundled HLSL with FXC.
7. The GPU runs the vertex shader (world x view x proj), rasterizes to triangles + fragments, runs the fragment
   shader (lit / cel / textured), and writes the framebuffer. `AppWindow` calls `Present()` to put the
   swapchain image on screen.

## Model materials: shared textures, per-slot samplers and emissive

**Material texture upload (loaded image -> resident GPU texture), once per image per scene:**

```mermaid
flowchart LR
    GLB["GltfLoader<br/>(material channels)"] --> ID["DecodedImage<br/>Identity = file: path or sha256:"]
    ID --> LSM["Scene3D.LoadSurfaceMaps"]
    LSM -->|identity resident| REF["reference ++"]
    LSM -->|first use| UP["LoadTexture + mips<br/>pixels released after upload"]
    REF & UP --> SM["SurfaceMaps<br/>(bundle or mesh owns the references)"]
```

`GltfLoader` names every material image by identity (`file:` plus the absolute path of an external image, or
`sha256:` plus the hash of an embedded one's encoded bytes) and decodes each identity once through a process-wide
weak index (`MaterialImageCache`). `Scene3D.MaterialTextureResidency.cs` keeps one texture per identity per scene
with a reference count. A `SurfaceMaps` bundle holds one reference per present slot, and a turn-key glTF upload
(`LoadProp`, `LoadPropMeshes`, `LoadMesh(mesh, GltfMaterialMaps)`, `LoadSkinnedMesh(mesh, GltfMaterialMaps)`) hands its
bundle's references to the mesh, which releases them on unload. The last release retires the texture through the
scene's retire queue. Pixels are held from decode until the first upload, then only the encoded bytes are kept.

An admitted upload (`Scene3D.PrepareResourceUpload`) takes its references from the same table. The state machine in
`SceneResourceUpload` keeps the budgets, the reservation and the order of the writes, and hands every range of bytes to a
`SceneUploadStage`. `ManagedSceneUploads` writes managed buffers and textures. `NativeSceneUploads` stages the mesh, its
ground and its plants in the native renderer, where nothing draws them before their publication, and creates no managed
GPU buffer, texture or set. A texture or a ground material that such an upload made has no managed twin, so its slot in
the scene's list is empty and its native token stands for it.

**A model material set** binds the frame block, the albedo, normal and roughness maps with the albedo slot's sampler,
the shadow, atmosphere, interior-cut and water bindings, and then the material tail appended at the end of the rigid
layout (set 0 bindings 18 to 22) and of the skinned fragment layout (set 1 bindings 8 to 12): the normal, roughness
and emissive slot samplers, the emissive map and the `MaterialParams` block. Each slot's sampler is chosen when the
set is built (`ModelRenderer.MaterialSampling.cs`). A real map binds the material sampler, wrap-addressed and
anisotropic at `RenderQuality.MaterialAnisotropy`. A slot on its 1x1 default binds the device's built-in linear
sampler, which is what keeps the defaults exact on every backend and the default set (every untextured mesh)
byte-identical. Every map tap goes through `materialSample`, which carries the temporal mip bias as a scale on the
UV gradients, because a `bias` argument through the anisotropic sampler does not shift the LOD as it does through a
trilinear one on Apple GPUs (see `docs/CROSS-PLATFORM.md`). A change of anisotropy is applied at `Begin` by rebuilding every live textured set through
the same replacement transaction the shadow atlas uses. When native recording is selected, the scene prepares
the managed candidates first. Native replacement must succeed before the scene commits those candidates.
A recoverable refusal keeps both samplers and all sets at the previous setting until the request changes.
Appending the tail moved no existing binding number. It raised the
heaviest pipeline's Vulkan dynamic uniform count to 7 of the floor of 8, and later material factors join the same
block.

**Emissive.** `MaterialParams.MaterialEmissive.rgb` is the glTF emissive factor times its strength. The model
fragments (rigid, dissolve, GPU-skinned, skinned dissolve and the coverage and foliage programs built on them) add
`emissiveMap.rgb * MaterialEmissive.rgb` after lighting and after the per-instance emissive, before fog. Lights and
shadows never scale it, so it reaches the HDR target and bloom. A material without a glow binds the shared zero
block, so the term adds exactly zero.

## Opaque ambient occlusion

An optional final opaque colour attachment stores the fragment's indirect diffuse RGB after fog
transmission. Alpha marks coverage, including opaque surfaces with zero indirect light. Rigid and
skinned meshes, terrain, tile ground and foliage share the export. The diffuse attachment follows colour,
geometric normal and device depth, plus motion and lit visibility when present. It is colour attachment 3
in the base opaque layout with neither optional guide. Early blob shadows attenuate the same texture at
colour attachment 1 in a separate framebuffer with two colour targets, so they keep their own blend
layout. Direct lights, emissive and fog in-scatter stay in the main colour attachment.

After the opaque draws, `ao.horizon` reconstructs positions from R32F zero-to-one device depth and the
jittered projection. The depth colour clears to the background's red channel. Coverage distinguishes
geometry at that depth from the background. The pass integrates four horizon slices within a world-space
radius using geometric normals.
It stores loss in R8 UNorm at half internal resolution, rounded up on each axis. Each half-resolution
texel takes its guides from the bottom-right full-resolution pixel of its 2-by-2 footprint, clamped to
the full extent so odd dimensions retain their edge pixels.

`ao.composite` filters and upsamples that loss with the same guides to keep unrelated depths and normals
from bleeding into the result. At full-resolution HDR colour attachment 0 it reverse-subtracts the
occluded fraction of the already fog-transmitted indirect diffuse RGB and preserves destination alpha.
Uncovered pixels and pixels with zero indirect diffuse keep their stored colour. Composition completes
before the opaque temporal copy, later effects, water and the TAA resolve.
Bloom and the HDR operator receive the resulting scene. AO has no independent history. The
temporal resolve uses its existing motion, disocclusion and camera-cut handling on the composed
frame. A change in the active AO settings invalidates previously shaded history.

The AO path uses eight bytes per internal pixel plus one byte per half-resolution texel, with
each half dimension rounded up. At 1920 by 1080 this is 17,107,200 bytes of texture payload.
Driver alignment, framebuffer and pipeline overhead are separate. Off and zero strength use the
base pipeline and allocate no AO targets. The feature bypasses MSAA, the legacy UNorm chain,
and devices with no spare colour attachment. The UNorm chain can clip direct and ambient light
together before composition, so it cannot recover a reliable indirect-only reduction. The MSAA
path does not expose per-sample opaque guides for the same subtraction. If AO resource or pipeline
preparation fails, the scene keeps the ordinary opaque output and reports `ResourceUnavailable` with the
original `AmbientOcclusionFailure`. It retries when the requested layout changes or AO is turned off and
back on. Candidate cleanup and published retirement follow the [resource rules](#render-resource-creation-failures).

The optional display colour grade uses two bilinear reads into a 256 by 128 RGBA16F atlas plus
interpolation between blue slices. This is a trilinear lookup in the 32 cubed RGB lattice.
It uses 262,144 bytes of texels per active post chain and adds no framebuffer or fullscreen pass.
The tonemap selects its `grade` variant before the sharpener, palette and GUI. No atlas is built
by the identity and zero-strength paths. Replaced resources retire behind the scene's GPU work.

## Physical atmosphere fog

Lit models (rigid, dissolved and skinned), terrain, tile ground and foliage call
`atmosphereFogKeyShadowed` after lighting. It retains the analytic height transmission and sky-view lookup,
then scales only the shadow-casting sun or moon's direct in-scatter. The other body, multiple scattering and
the night floor remain. `AtmosphereSettings.AerialShadowSamples` defaults to 8, accepts 0 through 16, and
disables the correction at 0. The atmosphere UBO appends `FogShadow = (keySun, keyMoon, taps, 0)`.

The bounded 16-tap loop places each point at an equal share of the segment's in-scatter under a uniform-density
grey approximation. It inverts optical depth and the aerial onset, projects outward through the key cascades
without a surface normal offset, and compares one point depth at explicit LOD zero per covered tap. The
outermost cascade fades shadowed taps toward lit at its coverage border. Uncovered taps count as lit. Shadow
strength blends the mean visibility only when it is below one, so a fully lit segment returns exactly one
and uses the original fog arithmetic. Unoccluded output stays byte-identical.

Decals, effects, water and water columns keep the original unoccluded fog path, because they bind no key shadow
atlas. The decals are unlit telegraph overlays, so a binding for them would buy little. Each fogged lit fragment
pays up to `AerialShadowSamples` point fetches plus their cascade projections, next to the 16 fetches of its
surface PCF. The shadow atlas only covers the near air. The owner ruled against a terrain horizon profile for
the rest (issue #1411): air beyond the cascades waits on the aerial-perspective volume (#1364), and the river's
reflected sunset horizon under a ridge is reflection occlusion, owned by scene reflections in water (#1609).

## Point-shadow caster layers

`RigidInstanceDraw.ShadowMobility` classifies point-shadow participation independently of motion identity.
Static rigid draws enter keyed static lights' cached bases. Dynamic rigid draws share current-frame transient
rows with skinned poses. Dynamic lights redraw all relevant casters into their base rows. Both hard and soft
receiver filters compare the nearer depth from the two layers at each tap, before deciding visibility.

Transient allocation and rebinding happen at `Scene3D.Begin`, outside recording. Until a moving rigid caster
has transient storage, its light receives a complete current base redraw. Recovery clears that base back to
static content before sampling separate current depth. Mobility changes and removal clean stale depth when
needed. Mandatory fallback and transition rows bypass the ordinary static refresh budget, each owned base
rendering at most once per frame. Their row counters and caster draws remain visible in
`ShadowPassDiagnostics`. See [point-shadow caster layers](design/POINT-SHADOW-CASTERS.md) for ownership,
resource refusal and lifecycle details.

The native point-shadow pass follows this lifecycle for rigid and skinned casters, dissolving ones included, with
skins deformed on the GPU or the CPU. The pass commits the row cache and the next frame's atlas demand with the
successful recording. Its point depth work runs after directional shadows and before the point light and cluster
uploads.

## Terrain splat pipeline (second model-pass pipeline)

Terrain chunks rendered with a `TerrainLayeredMaterial` take a separate pipeline path inside `ModelRenderer`:
the bundled `ground.splat` program samples two `Texture2DArray` resources (albedo and normal, five layers) and blends them per fragment
using the splat weights baked into `ModelVertex.Color` (4 packed channels; the 5th is `1 - sum`). World-space
triplanar projection (`SplatProjection`) tiles each layer without seams across chunk borders. The two arrays
are created once per `TerrainLayeredMaterial` and shared by every chunk that uses it; a per-layer-scalar-roughness
params UBO provides roughness per layer. By default anisotropic filtering (16x) plus a `+1` mip
LOD bias (`GpuSamplerDescription.MipLodBias`) are applied where the device supports them - anisotropy covers
grazing angles, the bias biases distant ground to a blurrier mip so a high-frequency tiling albedo stops
shimmering as the camera moves. Anisotropy falls back to trilinear, and the LOD bias to 0, where the backend
lacks them (Metal has no sampler LOD bias). A material can override this per-material via
`TerrainLayeredMaterial.Sampler` / the `sampler` argument on `LoadSplatMaterial` (a `TerrainSamplerConfig`:
filter, max anisotropy, mip bias) - e.g. lower the anisotropy or switch to trilinear to blur the grazing floor
more where a noisy albedo aliases; null uses the shared default sampler and is byte-identical. Mipmaps are
generated at load time via
`IGpuCommandList.GenerateMipmaps`. A mesh with no splat material (`SplatMaterial == -1`) skips
the splat pass entirely and renders through the standard model pipeline, unchanged.

The per-layer blend skips weights at or below 0.001. The program takes world-position derivatives once
before that branch and passes each plane's derivatives, scaled by the material tiling rate, to
`SampleGrad`. This keeps the mip level and anisotropic footprint defined even when neighboring fragments
choose different layers. `SplatTerrainGridGoldenTests` checks the result near the camera and at a grazing
distance on each backend.

## Water depth sources

The water pass needs a depth below each water fragment for its colour grading, ordinary shore foam and shore
fade. Each `WaterPlane` selects its own source:

```mermaid
flowchart LR
    UNB["Unbound WaterPlane<br/>(default)"] --> SD["Resolved scene depth<br/>first opaque surface"]
    BIL["WaterOpticsField<br/>bilinear lattice"] --> LF["Scene3D.LoadWaterOpticsField"]
    TRI["WaterOpticsTriangleField<br/>certified triangles"] --> LT["Scene3D.LoadWaterOpticsTriangles"]
    LF & LT --> H["WaterOpticsHandle<br/>one R32Float texture"]
    H --> B["WaterOpticsBinding on WaterPlane"] --> DW["DrawWater<br/>coverage check"] --> PF["PrepareFrame(width, height)"]
    SD & PF --> WP["Water pass<br/>bed depth = max(0, rest + displaced Y - reference Y)"]
```

- **Unbound** planes reconstruct the first opaque surface from the resolved scene depth, which may be a creature or
  a prop. This is the unchanged legacy path, with no optical upload.
- **Bilinear fields** read four bounded texel fetches over an authored lattice. A vertical step softens across one
  lattice cell.
- **Triangle fields** read one bounded atlas: a bin of at most 32 candidate triangles, exact integer containment,
  then barycentric depth. TileWorld builds them from its actual ground meshes under
  `TileWaterDepthMode.AuthoredBed`.

Coverage is checked when the plane is queued, never per fragment. A bound fragment never falls back to scene depth,
and bound FFT water is refused until FFT has a certified displacement envelope. Scene depth still depth-tests every
plane, so geometry above the surface occludes it. The FFT shoaling and surf bathymetry is a separate scene-wide
input. API detail lives in the [Render3D package reference](../KhaozEngine.Render3D/README.md).

`UnloadWaterOpticsField` is a no-op after scene disposal, as are the scene's other unloads. A `TileWorldView`
created in snapshot setup can therefore be disposed after the capture releases its scene. Loading fields and
drawing bound water on a disposed scene still throw `ObjectDisposedException`. Foreign, stale and double-released
optical handles on a live scene still throw `ArgumentException`.

## Water surface shadows

An underwater bed shadow is correctly displaced below a floater and cannot by itself tie shade to the
waterline. The opted-in column supplies that attached shadow, fading with the same clarity as the bed.

Shadow cascades fit from the frame's unjittered render-relative camera frustum and eye. Near and far
depths, slice spheres and light-hold radii therefore avoid large absolute float coordinates for both
perspective and orthographic cameras. Each light matrix is fitted and texel-snapped once in render space.
Submission queues and caster bounds stay absolute. Rigid, skinned and foliage caster tests subtract the
render origin before evaluating the relative cascade, preserving the atlas's local precision. Composing
`T(-RenderOrigin) * relativeCascade` would restore large translation terms and can reject in-cascade casters
through cancellation. Absolute matrices remain diagnostic views only. Origin zero bypasses the subtraction
and preserves the original fitted bits and cull decisions.

Water appends fragment bindings `12=ColumnShadowAtlas`, `13=ColumnShadowSampler` and `14=WaterLitFrame` after
the optical bed resources. Scene water borrows the existing cascade atlas, its point-clamp sampler and the
complete model frame buffer. The `WaterLitFrame` declaration preserves the 688-byte prefix with `LitPrefix[43]`,
then four matrices (256 bytes) and three vectors at offsets 944, 960 and 976. Ambient is `LitPrefix[6].rgb`
at offset 96. Water makes no additional frame-buffer uploads for any number of planes, and its per-plane
slot remains 1280 bytes. Standalone water owns a neutral R32F texel containing 1 and a zero-strength 1024-byte
frame buffer, initialized once. The padded range contains the complete 992-byte shader prefix.

Water and lit receivers share parameter-only cascade projection, blend weights and coverage fade. Selection
uses each lookup point's matrix coverage, both depth bounds, a two-texel margin and the existing normal,
constant and slope biases. A surface lookup uses the existing bilinear comparison PCF. Column entry lookups
use one point comparison, with one neighbouring-cascade comparison inside a blend band. The column march
budget is four stratified samples, so the worst case is eight point comparisons plus the surface PCF lookup
at `S`. Column entries use the refracted surface point rather than the below-surface receiver march. Casters
wholly below the water do not shadow the column, while underwater receiver lighting can still darken the bed.
Both paths share the refractive index `1.333`. Water adds no storage buffers, and the device minimum remains
three fragment storage buffers.

Only planes with `WaterColumnLight` enabled shadow glint and the sun-lit foam term. Foam uses
`FoamColor.rgb * (ambient + LightColor.rgb * max(dot(N, Lsun), 0) * surfaceVisibility)`, leaving ambient
unshadowed. Disabled columns retain the original glint and foam arithmetic. Disabled scene shadows return
visibility 1. A committed shadow layout replacement invalidates and retires every bound and unbound water
set before retiring the old atlas graph. Failed replacements preserve the current sets. Preparation borrows
the current resources again, and atlas, sampler and frame-buffer identity independently invalidate stale sets.

## Display effects and depth lines

Both renderers draw depth-tested debug lines after water, then resolve scene colour. Lines use the
jittered view-projection at internal resolution, including on multisampled colour and depth.
They blend against scene colour and test scene depth without writing it. Display fills blend on
the host target after post-processing and before the display lines, at display resolution with
the unjittered view-projection. Colour-only billboards draw over display lines with the same
display matrix. Additive billboards draw first, then alpha billboards draw far to near. The
billboard basis is reused across views of one Begin, and fog uses the blend of each draw.

Textured billboards, beams, trails, overlay meshes and silhouettes draw in that order
after the temporal opaque copy. These draws use the jittered raster matrix, test hardware depth
and preserve the normal, linear depth and motion attachments. Textured billboards sort both
blends together and coalesce adjacent draws with the same texture and blend. Beam rows that
become degenerate after rebasing emit no geometry. Trails draw the additive batch before the
alpha batch. These three effects evaluate fog before the display post-process. Overlay meshes
sort by view depth and upload their 128-byte matrix pairs in separate dynamic-offset slots.
Native skips a stale mesh or texture key and drops resource sets for unloaded billboard textures
at the next successful record, even when the billboard queue is empty, or when the texture retires.

Particles draw after water and before depth-tested debug lines. Native sorts the instances
by view depth and blends them in one premultiplied stream, with depth testing and no depth
writes. Soft fades sample the resolved linear depth at every sample count. Each run of equal
flipbook atlas and motion-sheet keys shares a resource set. A since-unloaded texture supplies
its neutral texel. Resizing the depth target or retiring a named texture releases the affected
sets even if the particle pass does not draw.

## Water column scene colour

When any queued legacy plane or bounded native surface effectively enables `WaterColumnLight`, the scene captures
colour after sky and ground decals and before every water draw, including legacy water in the same queue. This source includes opaque
geometry, textured billboards, beams, trails, translucent overlays, silhouettes, sky and ground decals.
It contains no water. A water surface seen through another column-lit surface therefore shows the scene
behind it with the farther water omitted.

MSAA frames resolve the actual `MsColor` attachment into the existing single-sample `ColorTex` before water
with `preserveSource: true`. Every multisample survives for water to load and continue writing `MsColor`.
Metal uses `StoreAndMultisampleResolve` for this early snapshot. The existing final colour resolve still runs
after water, particles and depth-tested debug lines with its original store action.
Single-sample frames copy only `ColorTex` mip zero into a separate, same-format, single-mip, single-sample
texture. The earlier temporal opaque-only copy includes ambient occlusion when it is enabled.

Frames without effective opt-ins perform neither transfer and allocate no full-size column target. They expose
a stable initialized 1x1 placeholder. Source identity, target generation, dimensions, format and sample count
invalidate cached colour sources, including same-size HDR and MSAA changes. Replaced owned copies retire
through the scene's completion queue. The source borrows MSAA resolve targets without owning them.

`Scene3D.WaterColumnLightDiagnostics` reports `WaterColumnDiagnostics(OptedInPlanes, CopyRan, CopyPath)` for the
latest rendered frame. `OptedInPlanes` counts queued effective opt-ins, including culled planes. `CopyPath` is
`None`, `MsaaResolve` or `SingleSampleCopy`. An empty or disabled rendered frame resets all three fields.
`Begin` and preparation alone preserve the previous rendered result.

## Water column composite

Enabled columns append fragment bindings `15=ColumnSceneColor` and `16=ColumnColorSampler`, with a point-clamp
sampler and an initialized placeholder when off. Every water set carries both bindings. Source texture identity
and source generation independently invalidate prepared sets, including bound optical beds.
Scene water borrows the model's shadow atlas, sampler and frame uniforms at construction, without allocating
or retiring standalone shadow fallbacks. Standalone water owns initialized neutral shadow and colour resources.
Scene colour fallbacks and their sampler wait until the first water set needs them. The pre-water colour source is
created only for the first opted-in column frame, so scenes and frames without water create or upload no column
resources. Later replacements retain deferred retirement. The colour source is released in the existing water
disposal stage, after its water sets, preserving the later scene disposal stages.

If initialization of a neutral resource fails, rollback attempts to drain device setup before releasing the
candidate. A failed drain transfers the candidate to the retirement queue. Standalone water construction
releases its private queue during rollback. Standalone teardown retains setup resources for a later disposal
attempt after a failed drain, and releases independent samplers and pipelines immediately.

The compiled water column reads the model frame's shadow prefix. Both compiled receivers use the same
clip-space projection, Y flip, atlas margin and depth checks, and cascade PCF. Each receiver transforms
its own offset sample into clip space and rejects non-positive W before projecting.
The compiled receivers share the cascade coverage and blend policy. The water refraction module
provides the refractive index and sun-travel function. The [bundle hashes](SHADERS.md#bundle-hashes)
pin the SPIR-V, MSL and HLSL payloads for the delivered programs.
The point-shadow exact-zero banded-NdotL gate deliberately changes the lit fragments' source while preserving
every contributing term. GPU comparisons against the ungated arithmetic hold the atlas and all main
attachments byte for byte. Native Metal's [frame submission](METAL-FRAME-SUBMISSION.md) also defines the
CPU write boundary and per-attachment store intent.

Water reads the copy at the original pixel with a mip-zero texel load. It unprojects two depths
through `InvViewProj` to recover the incident direction for perspective and orthographic cameras, then refracts
through the upward surface normal with the shared index `1.333`. Vertical `opticalBedDepth` gives the path
`d = h / mu`, where `mu` is the downward refracted view cosine. The virtual endpoint is `S + v*d`.
Invalid homogeneous coordinates are rejected before division. Missing depth uses a finite far reconstruction,
with its path capped at `8 * Clarity / max(mu, 0.0001)` as an asymptotic numerical limit, retaining the copied colour.
Valid optical beds retain their exact depth-derived path.
The colour and scene-depth lookups stay unoffset. Bent image lookup and foreground rejection remain
unbuilt in Landing 2 of the `water-optics` program design. The copy permits per-channel extinction and
shadowed in-scatter in one physical composite. A scalar alpha blend could not carry those channel weights
or support the later bent lookup. The [coefficient reference](../KhaozEngine.Render3D/README.md#water-column-coefficients)
defines reference-light calibration, extinction spread and energy conservation. Column opt-in also supplies
those extinction coefficients to M2, so the copied bed already includes its direct sunlight's light path.

Four samples share scalar-mean equal-integral strata while each RGB stratum integrates its own exponential
weight exactly. Light depths use `h(s) = max(0, stillSurfaceY - S.y + mu*s)`, split exactly where a crest crosses
the still-water plane. The CDF uses those same two segments. Entries have `E.y = max(X.y, stillSurfaceY)`,
so an above-plane crest sample is its own entry. Small exponential integrals use a quadratic series.
Sun single scattering and analytic, unshadowed sky single scattering use `sigma_s / 4` in engine light units.
Four entries preserve spatial shadow support along the view path in clear and murky water, where a single
weighted-mean lookup would place the whole shadow at one depth.
The H-function estimate adds only multiple scattering, scaled by the four entries' mean visibility.
Its finite-depth extension for each source is
`exp(-sigma_t*h(0)/mu0) * (1-exp(-sigma_t*(d+(h(d)-h(0))/mu0)))`, with `mu0=1` for sky.
This displaced-surface extension and the effective zenith sky source are approximations.
Sun below the horizon contributes no sun scattering or glint. Ambient scattering remains.

Interleaved gradient noise uses the latched `FrameView.FrameIndex % 64` only on the render that runs temporal
anti-aliasing's resolve. Other renders use phase zero. The temporal reactive policy is unchanged.
Reactive water weakens temporal history wherever its weighted luminance differs from the opaque copy.
Convergence is therefore verified rather than assumed. `WaterColumnTemporalGpuTests` pins still-frame
noise with temporal anti-aliasing on and off. Without temporal resolve, the noise stays screen-fixed.

The copy already includes atmosphere fog and underwater sunlight's light-path extinction. With foam coverage
`q = foam * clamp(FoamColor.a, 0, 1)`, the copied share is `W = (1-q)*(1-fresnel)*exp(-sigma_t*d)`.
Water's own radiance includes in-scatter, reflection, shadowed glint and lit foam after Fresnel and coverage.
The inside colour is `copiedBed*W + ownRadiance*fogT + fogColor*(1-fogT)*(1-W)`, mixed toward the copy by
shore fade and written with alpha 1. The completed colour never passes through atmosphere fog again.
Disabled columns retain the legacy body, opacity, alpha blend and fog arithmetic.
As `d` tends to zero, transmission tends to one and in-scatter tends to zero, preserving the dry-bed
waterline. Fogged-space composition is exact there. Its distance approximation is bounded by the fog
change across the in-water path. Diagnostics and the absolute `WaterColumnGpuTests` cover copy demand,
legacy parity, AA paths, transport, shadow attachment, shallow beds and reference colour without rebaking
existing water goldens. Landing 1 awaits the owner's measured-cost ruling in
the `water-optics` program in the owner's program store before release.

## Underwater lit receivers

Underwater key lighting runs in every lit opaque receiver, independently of the water pass's depth sources.
`WaterSettings.UnderwaterSunlight` defaults to false, with nullable `WaterLook` overrides for each procedural
or FFT plane, bound or unbound. A plane also opts in when its resolved `WaterColumnLight` is true, or when
`UnderwaterCaustics` has positive strength and effective procedural waves, without changing its
`UnderwaterSunlight` setting. The query uses a render-relative slab bounded by the rectangle,
still surface and optional `WaterPlane.FloorY`, with an unbounded floor when null. Rectangle minima and the floor are
inclusive, maxima and the surface exclusive. Overlapping slabs choose the lowest surface above the receiver,
keeping submission order on ties. A slab can conservatively include dry space beneath a locally higher bed.
Only the key path changes there, and the bed's shadow keeps a cave dark. Exact local containment would need a
bed-field read in every lit receiver.

Before the opaque pass, water slabs are binned into the shared `16 x 9 x 24` point-light camera grid. This keeps
rectangle edges and stacked bodies exact without a finite map radius. A top-down level map would quantize edges
and collapse stacked surfaces. Relighting inside the water pass would require a separate sun term the forward
renderer does not retain, fail in fully dry-shadowed pixels and miss receivers seen from below or the side.
The shared froxel geometry supports both boxes and point-light spheres, with separate primitive tests. Each
fragment computes one cluster index for water and point lights, including orthographic cameras. Water-only
frames prepare the grid. Failed point-light assignment flags light headers for full-list fallback without
changing the camera-grid uniforms water reads. Point-light-only frames preserve their legacy uniform bytes.

One storage buffer holds 3456 uint headers, 32 fixed uint index slots per cluster, then up to 4096 records in
submission order. Each record is 48 bytes (three `uvec4`), holding rectangle min/max XZ, surface/floor Y,
attenuation RGB, penumbra per metre, caustic layer plus one and caustic slice depth, all positions render-relative.
The last two words are float bits and remain exactly zero without a planned caustic layer.
The retained `AbsorptionPerMetre` member
and its buffer offsets carry legacy absorption or derived extinction for a column body. Excess records are
dropped from the tail. A cluster overflow scans all retained records, preserving correctness at greater query cost. Only the used
buffer prefix uploads. The buffer is 652816 bytes, including a final `uvec4` at vector 40800 (byte 652800)
for render-relative window minimum XZ, inverse extent `1 / 64` and the atlas layer capacity, packed as float bits.
The capacity is not the layers this frame used, because the read addresses the atlas by its width.
That block uploads separately only on a participating frame, with a positive capacity, after a record prefix upload.
The frame builds the caustic plan before this upload, so a body holding a layer carries its words on that frame. See
[Water caustics](#water-caustics).
Caustics-only bodies still contribute sunlight records when their effective waves are procedural and their
resolved strength is positive. FFT bodies gain no record from that opt-in alone.
`ClusterCamera.w` carries the record count independently of point lights. Empty and
opted-out frames skip building and upload. A zero count skips shader buffer reads, leaving stale contents
unreachable and the old dry frame unchanged.

Set 0 appends `WaterVolumes` at binding 15 for rigid, foliage and CPU-skinned receivers, 7 for GPU-skinned,
and 6 for splat and tile ground, with `CausticMap` and `CausticSampler` on the next two bindings. The opaque foliage
subset closes its gaps, placing the three at 10, 11 and 12. Appending preserves existing binding numbers.
Direct3D 11 numbers registers across sets, so later sets' texture and sampler registers each move up by one.
Bundled models, ground, foliage and pulled coverage use `khaoz.watervolumes` for these reads across their variants.
Their visibility output uses the same `sampleKeyShadow` result as lighting.
Scene and standalone lit renderer construction require `GpuCapabilities.MaxFragmentStorageBuffers >= 3` before GPU allocation,
even without opted-in water.
Lower reports throw `LitReceiverNotSupportedException` with
`LitReceiverRefusal.FragmentStorageBufferLimitInsufficient`, `RequiredCount`, `AvailableCount` and
`CapabilityName` (`maxPerStageDescriptorStorageBuffers`). The three
buffers are point-light records, point-light clusters and water volumes.

For a submerged receiver `P` at depth `h`, Snell refraction uses the still-water surface and constant index
`n = 1.333`. With refracted travel direction `t`, the path is `L = h / cos(theta_water) = h / -t.y`, and entry
`E = P - t * L`. Refraction models the receiver's own body only. Its entry uses the infinite still-water plane,
without wave-displaced normals, and may lie beyond the rectangle where a bank can shadow it. The entry chooses
its own cascade with `P`'s geometric normal offset and slope bias. Refraction reduces the in-water part of a
floater's bed-shadow displacement from `h * tan(theta_air)` to `h * tan(theta_water)`. Key diffuse and specular multiply by
`exp(-attenuation * L)`, including with shadows disabled. For legacy bodies, attenuation is the resolved
`AbsorptionPerMetre`. For `WaterColumnLight` bodies it is the extinction derived from resolved `WaterColor`
and `Clarity`, with mean extinction `3 / Clarity`, ignoring legacy absorption. Ambient, indirect, fill,
point lights, emissive and fog retain their values. Underwater sunlight models the direct sun path. The
surface handles the view path through legacy vertical-depth tint or the opted-in column composite.
Key-only attenuation lowers shadow contrast with depth against unchanged ambient.

A winning record with a caustic layer multiplies that transmittance by one dimensionless term, read with one
bilinear `textureLod` at the entry's XZ. The map's four channels are slices at `D/8, D/4, D/2, D` below the
surface. The term interpolates linearly from 1 at depth 0 across the slices and holds the last below `D`, softens by
`1 / (1 + (L * penumbraPerMetre / 0.25)^2)`, fades over 4 m at the window edge and clamps at zero.
`computeLighting` and shadow visibility stay unchanged, so only key diffuse and specular move. A zero record count
returns before any of this, and a dry pixel or a winning record without a layer adds no texture read.

Every lit set binds a 1x1 `R16G16B16A16Float` placeholder holding 1 and a linear-clamp sampler until
`ModelRenderer.SetCausticMap` replaces the map. That transaction builds every rigid, splat, tile-ground and skinned-main
frame set, then commits them together, and a failed build keeps the current sets. It never waits for idle. A frame in
flight may still read the sets naming the previous map, so they go through the retire queue, and a drain would stall the
frame that first meets caustic water and each layer growth. The caller owns the map. The opaque foliage subset rebuilds
on its next draw and retires the set naming the previous map the same way. The scene replaces the placeholder at the
first participating body.

The opaque atlas retains the sun-facing near face of outward CCW meshes with orientation-preserving transforms
on every backend, with clockwise fronts culled. The glTF loader preserves triangle order. A straddling floater's
above-water face already shadows the entry lookup. Reversed winding can retain the opposite face instead,
which the same depth bands also test. Fully submerged rocks and cave roofs instead need a march
from `E` to `P`: four jittered depth slices, one point-depth comparison per slice before cascade blending.
A single lookup at `P` would follow the dry direction through the whole depth and restore the dry shadow offset.
Each texel reconstructs its stored caster's height on its own snapped light ray, counting it only below the
surface and in the slice's height band. Non-horizontal slices share unbiased heights `surfaceY - fraction * h`
along `E` to `P`. Both cascade-specific normal offsets and widened rays affect only each tap's reconstruction,
because shifting internal boundaries with either can open gaps through a thin roof at a far-to-near cascade
transition. Reconstruction divides by the orthographic basis rows' squared lengths,
which stay nonzero at every light elevation. Internal height-band endpoints are inclusive so horizontal rays
can occlude. A separate light-depth comparison excludes casters past horizontal endpoints.
The last slice ends on the receiver's geometric plane with its normal offset and depth bias.
For a ray parallel to that plane, the light-depth endpoint test still applies. The signed comparison divides
by neither elevation nor plane slope, so the march stays finite at horizontal light and tilted receivers avoid
self-shadow. Shared per-pixel interleaved-gradient-noise jitter moves internal
boundaries by up to half a slice, without gaps. The final end stays on the biased receiver and the widest end
band is at most `1.5 * h / 4` deep. TAA resolves the jitter.

Slices select and blend their own cascades. The outer coverage fade applies once at the real receiver,
preventing virtual points near the atlas border from brightening a covered cave floor. The entry coverage fade
applies only to the above-surface term. Within a slice, displacement error is bounded by its vertical depth
span times `tan(theta_air) - tan(theta_water)`, apart from atlas quantization and receiver bias. The atlas stores
one caster per texel. A submerged caster behind a nearer above-water caster in the same light texel is hidden
from the march, and resolving that needs depth layers.

The entry kernel uses exactly 16 point comparisons at every radius before cascade blending. It starts with
the dry bilinear 3x3 filter's weighted 4x4 footprint, using
`radiusTexels = min(8, 1 + L * UnderwaterPenumbraPerMetre / texelWorld)` in each selected cascade. Over the first
texel of widening, tap positions and weights morph into a centred, stratified equal-weight disc pattern.
This keeps all 16 comparisons useful. Rotating the dry filter instead leaves nine effective taps whose
phase-dependent variance can expose an otherwise shadowed hull edge.
The fully widened pattern stays inside its nominal radius rather than stretching the folded dry fringe beyond it.
Noise-driven rotation and positional jitter grow from zero. TAA jitters the receiver against this screen-fixed
pattern. Taps clamp within their cascade's atlas column, compare stored point depths first and weight afterward.
Entry taps compare the stored caster's height with the original biased dry tap's height on the horizontal
entry plane, evaluated at the actual snapped and clamped texel. The inverse orthographic basis's Y coefficients
have squared basis lengths as denominators, with no reciprocal of light elevation. This avoids an unbounded
depth gradient near horizontal light. Exactly horizontal rays use the downward-light height limit. Equal
heights keep the ordinary depth comparison, including when a tiny height coefficient underflows. The original
bias and zero-widening result are preserved. Without this entry-plane comparison, outer rays can pass above
shallow casters and erase their shadows. This is one kernel family. Blending separate dry and disc results
would double the cost over shallow water, where most submerged pixels are. The four march rays spread with the same radius, converted
per cascade, and keep one comparison per slice. Submerged fragments therefore pay one kernel plus four slice
comparisons before cascade blending. This comparison count is not a native timing result.

As `h` tends to zero, `E` tends to `P` with the same bias, transmittance tends to one, the march tends to fully
lit and the kernel matches the dry filter exactly. The waterline has no shading seam. Entry visibility and
submerged visibility multiply before the existing strength, fade and blend policy. The scalar R8 key-visibility
export remains valid, including exactly one for non-positive strength. Caustics reach the receiver as the
transmittance term above, produced by [Water caustics](#water-caustics). Underwater camera fog
and light shafts are separate effects. Receiver lighting does not change the surface pass. Its opted-in
refracted view path is described in [Water column composite](#water-column-composite).

## Water caustics

A body participates when its effective waves are procedural, its resolved `UnderwaterCaustics` is true and its
resolved `CausticStrength` is above zero. A frame with no participant builds nothing: no renderer object, program,
atlas or buffer, no draw, and no window block. The pass reports `water.caustics` as skipped.
`Scene3D.WaterCausticDiagnostics` reports `OptedInPlanes`, `DrawnPlanes`, `FftPlanes`, `OverflowPlanes` and `Layers`
for the latest rendered frame, and `Begin` and preparation preserve it.

`WaterCausticRenderer` owns a surface field atlas of `512N x 512` and a map atlas of `1024N x 1024`, both
`R16G16B16A16Float` with no depth, with N of 1, 2 or 4. That is about 10.5 MB per layer. Preparation sizes them beside
`EnsurePointLightCapacity` from every queued participant, ignoring the window, which can only over-allocate. Render
repeats the sizing, a no-op unless settings changed after preparation made another body participate, so a planned layer
always has a column. A larger atlas replaces the lit sets through `ModelRenderer.SetCausticMap`. A failed replacement
keeps the current sets, keeps the map they name alive and retries on the next frame. Replaced atlases leave through the
scene's retire queue. Rejected atlases drain creation-time texture setup before releasing their textures, or retire them
behind the queue if the drain fails. The renderer keeps any rejected atlas or slot resources whose release fails
and retries those releases at teardown. Atlases never shrink, including after every body opts out, and go in the
water disposal stage. Caustic teardown attempts all releases and keeps failed handles for retry. Sizing
ignores the window, so the frame can use fewer layers than the atlas holds. The window block and `CausticAtlas.y` carry
the capacity, because both address the atlas by its width.

The frame plans immediately before `opaque.light-clusters` on the unjittered view, because the records read each
plane's layer. `WaterSurfaceWindow` is one 64 m square of 512 cells of 12.5 cm, anchored in absolute world and snapped
to whole cells so the pattern never swims. It follows where the view meets the water rather than the eye. The reference
plane is the `SurfaceY` of the participating body nearest the eye. An orthographic camera centres on the forward ray's
hit. A perspective camera centres on the lower screen edge's hit plus up to 28 m along its heading, so the near field
stays inside. Bodies take the first of four layers holding no conflicting body. Two conflict when their rectangles
overlap, or when rectangles grown by one cell overlap and their `WaterPlane.Look` references differ. The same reference
resolves to the same waves, so every rectangle of a tile river shares one layer. Bodies are not frustum culled, because
an offscreen surface still lights onscreen receivers. A sun at or below the horizon skips the pass.

`Record` uploads one uniform image and one instance buffer before its first framebuffer, so a staging backend never
reopens a target for them. The [bundled caustic passes](SHADERS.md#water-caustics) share one uniform slot per body. Its wave vectors
come from `WaterWaveUniforms`, the helper the water pass packs through, so the bands track the visible ripple phase. It
clears the field to zero and the map to 1 once per frame, as whole targets, and draws each rectangle into its layer's
column with a scissor. It ends by restoring the full scissor. The blend on the map is one plus one on colour and alpha,
because the stock additive preset scales by source alpha, which would weight each slice by the deepest slice's value.

The field fragment evaluates `gerstnerEvaluate` at the texel's absolute still-water XZ and `waterSlope` at that XZ plus
the swell's horizontal offset, at `EffectTimeSeconds`, the same two positions the water pass uses. It writes
`(entryOffset.xz, N.xz / N.y)`, with `entryOffset = offset.xz + t0.xz * offset.y / -t0.y` carrying the crest to the still
plane. The field is world space, so detail is 1, the footprint is the lattice cell and the swell shading attenuation
does not apply. The clipped rectangle grows by one cell here, because sheets read bilinearly at an edge that need not
sit on the lattice.

Each map channel is one depth slice, at `D/8, D/4, D/2, D` below the surface. `D = clamp(3 / meanAttenuation, 1, 32)`
metres, or 32 at zero attenuation, so slices sit where direct sun survives. `D` comes from the look and never `FloorY`,
because rectangles of one river have different floors and would seam. The map starts at 1. Each rectangle draws one flat
quad that adds -1 to all channels, then one instanced draw over its 4 m patches, with the slice in the instance data. The
sheets draw without an index buffer: each 12.5 cm cell is six vertices, two triangles split along the same diagonal, and
a vertex knows its cell and corner from its vertex index. A corner reads the field at its lattice point, with the texel
clamped to `[0.5, 511.5] / 512`, because the window has 513 lattice points and 512 texels and an unclamped read at the +X
edge would land in the next layer. It refracts the sun through the surface normal and lands at
`S + entryOffset + strength * D_i * (t.xz / -t.y - t0.xz / -t0.y)`, with `-t.y` held at 0.1 or more. The still-water
position `S` is clamped to the rectangle. Every vertex lands all three corners of its triangle in the same order, so the
triangle's still-water area over its landed area, clamped at 16, is bit-identical at its three vertices. That ratio goes to
the fragment as a flat value and is added to its slice's channel. A landing collapsed to a line or a point reads exactly
16, and an overhanging patch whose still-water area clamps to zero adds nothing. The ratio is computed per triangle
because screen derivatives are not: on Metal a fragment's `dFdx` can take its neighbour from another triangle of the draw,
depending on how the draw is composed, so `abs(determinant(dFdx(S), dFdy(S)))` moved texels by up to 10% at the 1 m slice
when one body was cut into two rectangles. The vertex stage pays three field reads and refractions per vertex for it. No
culling or depth lets folded triangles add, so each sheet carries its still-water area exactly and the term's mean over
the map is 1 below the clamp. Strength `s` at depth `d` is exactly strength 1 at depth `s * d`, because strength scales
how far the ray lands and nothing extrapolates the ray.
Starting from 1 and subtracting matters because a receiver's entry can lie beyond its rectangle, and a map that only adds
would read black there.

Known limits. FFT bodies have no caustics, gain no record from the opt-in and are counted in `FftPlanes`. A body past
four layers renders without caustics and is counted in `OverflowPlanes`. The outer 4 m of the window fades the term to
1, and receivers outside it read 1. Deflected light can land a short way past a rectangle, which is physical, and bodies
sharing a layer can exchange it across a gap narrower than that deflection. The clamp discards what a fold exceeds, a
few percent of a slice past focus. Past focus a landed triangle is smaller than a map texel and counts only where it
covers a texel centre, so a deep slice's mean holds 1 only on average over the ripple's phase against the texel grid.
A ripple aligned with the grid measured 0.68 to 1.16 across phases at 8 m, and the moving phase can make deep bands
shimmer from frame to frame. The bands a river shows sit short of focus, where the mean measured within 0.4% of 1.

## Render resource creation failures

- Creation failures propagate when the frame needs the resource to draw.
- An optional quality tier or reconfiguration with a correct image available tries its own creation at
  one boundary. A refusal releases the candidate resources, keeps the working path and reports the failure.
- A refused request stays latched until the request changes, so a steady frame never retries it.
- The consumer can read the refusal, and the scene attempts to log it once.

The cascade shadow layout, point shadow atlas, material anisotropy sampler, fine temporal history,
opaque AO and display colour grading follow this rule. If a covered mesh's first-use AO variant fails,
its ordinary coverage path retries before the scene classifies the device. Fine can fall back while
allocating its colour pair or binding the Fine resolve and update passes. See the
[Fine colour store](design/TEMPORAL-RESOLVE.md#fine-colour-store) for the retry conditions. Each quality
feature defines which request changes allow a retry.

See [point shadow atlas refusals](../KhaozEngine.Render3D/README.md#point-shadow-atlas-refusals)
for the fallback and retry policy, and [point shadow resource lifecycle](design/POINT-SHADOW-CASTERS.md#resource-lifecycle)
for how atlas and face storage are staged.

Effect and decal replacements and required model pipelines reach device readiness before publication.
Direct3D 11 can defer native creation, so this check keeps a usable set bound until its replacements are
ready. An ordinary model rebuild defers joining compilation for optional pulled coverage, whose owner
can retire if that join is refused. An AO replacement requires coverage readiness before publication.
AO also prepares its extended graphics pipelines and blob pipeline before publishing the AO framebuffer.
A refused required replacement leaves the working set available for the next draw or a retry. During
scene construction, post shader preflight runs before the
late effect owners and the shadow atlas settings commit after they succeed, so a refused construction
leaves the caller's settings editable.

If a model rebuild fails, it restores the live output and motion state and detaches newly selected shader
sets. A candidate pipeline whose immediate release fails goes to the shared GPU retirement queue ahead
of the detached resources it references. A detached set whose own release fails also goes to the queue,
so the next attempt can select a fresh set. Switching away from ambient diffuse retires its cached variants. A
visibility-only output retains the non-ambient sets it can still use.

Cascade and point atlas replacements prepare the pass and receiver bindings before committing the new
atlas. A refused cascade replacement keeps the live atlas bound. Rollback attempts a device drain
before releasing rejected images because Vulkan may still have setup commands queued for them. After
a successful replacement the old atlas and its receiver bindings retire through the scene queue.

Failed constructors and unpublished candidates roll back their owned resources. After a failed setup drain,
rollback paths with a surviving retirement owner can defer setup resources to its queue. Rollback paths without
one still attempt to release their resources in reverse ownership order. A failed constructor also releases
the entries on any queue it created, using the same queue cleanup after either drain outcome. The Vulkan setup
batch hazard is tracked in [#1997](https://github.com/APKiwiOrg/KhaozEngine/issues/1997).
Effect construction also defers a failed release and the remaining rollback resources to preserve dependency
order. Cleanup reports secondary failures when possible and suppresses their propagation so the original
refusal reaches the caller or the optional AO fallback. The AO refusal stays available on the scene and the
ordinary frame continues if reporting fails. Scene teardown shares its completed drain with water.
Published effect, decal, atmosphere and AO teardown attempts every owned child and
rethrows the first release failure with its original stack. If a standalone pipeline replacement
cannot dispose an outgoing handle, the renderer keeps ownership for a later disposal attempt.

## Where to look in the code

| Box | Type / file |
|---|---|
| Frame loop + window + swapchain | `KhaozEngine.Windowing/AppWindow.cs` (`Run`, `GpuDeviceContext.CreateForWindow`, `Present`) |
| 3D submission API | `KhaozEngine.Render3D/Scene3D.cs` (`LoadMesh`, `Begin`, `Draw`) + `Render3DSurface.cs` |
| Water optical beds | `KhaozEngine.Render3D/Scene3D.WaterOptics.cs`, `WaterOpticsField.cs`, `WaterOpticsTriangleField.cs`, `Shaders/khaoz/wateroptics.slang`, `Shaders/khaoz/wateropticstriangles.slang` |
| Underwater key lighting | `KhaozEngine.Render3D/Scene3D.WaterVolumes.cs`, `Rendering/ModelRenderer.WaterVolumes.cs`, `Internal/WaterVolumeClusterBuilder.cs`, `Shaders/khaoz/watervolumes.slang` |
| 3D instanced draws + post | `KhaozEngine.Render3D/Rendering/` (`ModelRenderer`), `PixelPostProcessSettings.cs` |
| Model materials and texture residency | `KhaozEngine.Render3D/Scene3D.MaterialTextureResidency.cs`, `Scene3D.MaterialMeshes.cs`, `Scene3D.SurfaceMapUpload.cs`, `SceneUploadGpu.cs`, `ManagedSceneUploads.cs`, `Internal/NativeSceneUploads.cs`, `Rendering/ModelRenderer.MaterialSampling.cs`, `Models/MaterialImageSource.cs`, `Models/MaterialImageCache.cs`, `Models/GltfLoader.MaterialMapReading.cs` |
| Terrain splat pipeline | `KhaozEngine.Render3D/Shaders/ground/splat.slang`, `Scene3D.cs` (`LoadSplatMaterial`), `KhaozEngine.Terrain.Render3D/TerrainScene3D.cs` (`LoadTerrainMaterial`) |
| 2D batching | `KhaozEngine.Render2D/SpriteBatch.cs` + `Render2DSurface.cs` |
| The backend seam | `KhaozEngine.Gpu/GpuDeviceContext.cs`, `GpuBackendSelector.cs`, `GpuCapabilities.cs`, `GpuClip.cs` |
| Backend implementations | `KhaozEngine.Gpu.Metal/`, `KhaozEngine.Gpu.D3D11/`, `KhaozEngine.Gpu.Vulkan/` |
| Shader source | [Slang manifests and program sources](SHADERS.md#engine-programs) |
| Geometry sources | `KhaozEngine.Render3D/MeshPrimitives.cs`, `MeshBuilder.cs`, `GltfLoader` |
