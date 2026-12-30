# KhaozEngine.Render3D

Stylized 3D rendering through `KhaozEngine.Gpu`, with `System.Numerics` math.

The package carries no ECS edge. Entity rendering (`Transform3D`, `MeshInstance`, `Scene3DBinder.Submit`) lives
in the `KhaozEngine.Render3D.Ecs` arm under the same namespace, so a render-only consumer does not pull `Ecs`,
`Simulation` and `Serialization`. The `Game3D` umbrella carries both.

Custom GPU factories and decorators used by `Render3DSurface`, `Render3DPreview` or `Render3DSnapshot`
must implement or forward `IGpuResourceFactory.CreateShaders(GpuShaderProgram)` for the bundled graphics
programs. Scene construction loads bundled shaders for lit models, splat and
plain tile ground, shadow casters, the silhouette hull, target outline masks and composite, and `water.surface`.
Relief and hex tile ground, clipmap, triangle-optics and bounded water, and caustics load on demand.
See the [compiled shader bundle contract](../docs/USING-KHAOZENGINE.md#compiled-shader-bundles).
The [shader guide](../docs/SHADERS.md#engine-programs) lists the bundled Render3D passes, including effects,
  overlays, ground decals and AO blob shadows.

### Renderer selection

The native renderer draws 3D by default, through the C++ Vulkan and Metal devices. It needs a native token from the
GPU device. A device without one, such as a test double, draws with the managed renderer and logs
that once per process. This selection is separate from the GPU backend choice.

An explicit `KhaozEngine.Gpu.RendererKind` wins, followed by `KE_RENDERER=managed|native` (case-insensitive).
An unrecognized value is ignored and logged once per process. `RendererKind.Managed` and `KE_RENDERER=managed` are
the way back to the managed renderer. An explicit `Native` request on a device without a token raises
`NativeRendererException` with `Reason == NativeRendererRefusal.ProviderNotNative` and the GPU backend. The scene
keeps its renderer for its lifetime.
`GameApp3D.CreatePreview` uses the app's selected renderer. An independent `Render3DPreview` can take
an explicit renderer. The original preview constructor and `Render3DSnapshot` use `KE_RENDERER`
and the default. The [consumer guide](../docs/USING-KHAOZENGINE.md#moving-to-the-native-renderer) lists what a game
sees differently.

`GameApp3D` includes its selected renderer in the crash report. Native refusal messages also include
the feature, asset kind and field, program identifiers and native reason code when available.
Callers can inspect the typed properties on `NativeRendererException`.

`DebugReadSplatAlbedoMip` raises `NativeRendererException` with
`SplatAlbedoReadbackRequiresManaged` when the native renderer is selected.

A native scene owns its native renderer, CPU scene state and a host retirement queue. Meshes, skins,
images, ground materials, water domains and plants use native GPU resources, including assets published
by admitted uploads. Shared images and ground materials are uploaded once for their dependent meshes.
The retirement queue acquires a fence and an empty command list when it first seals a standalone batch.
A preview owns its output texture, framebuffer and command list.

The native path sends the scene inputs through the [native packet contract](../native/README.md#render-domain).
The facade supplies main-pass visibility using the scene's frustum culling.
With culling enabled, offscreen casters keep their instance rows and skip main-pass draws.
Stale meshes also keep their instance rows and skip draws.
Overlays, silhouettes, outlines and foliage require live meshes to contribute feature bits.
Equipment coverage reports `CoverageFailureCode.UnsupportedAdapter` on native scenes. An attachment binding
accepts empty equipment and prepares an empty coverage token for the ordinary host draw.
Rigid and skinned draws take clustered point lights and point shadows natively through both HDR and LDR.
Point shadow requests carry their map from the next `Begin`, after a warm-up frame. `PointLightClusters`
reports the last recorded grid and `ResolvedPointShadows` reports the live atlas layout and any degradation.
`DrawMeshSilhouette` and target outlines of rigid and skinned parts draw natively in every output the renderer admits.
Blob shadows and ground decals draw natively in HDR, LDR, 4x MSAA, atmosphere fog and motion frames.
`WaterPlane` surfaces draw natively in every output the renderer admits, with procedural waves or as the FFT ocean, each
with its own look and as a flat quad, through the camera-focused grid or on the clipmap. `LastWaterStats` reports the
clipmap grids the last recorded view with water built, as the managed renderer does, so a preparation that is
never drawn and a refused draw leave it alone. A native scene on a lost device empties it.
`WaterSurfaceMesh` surfaces draw natively after every `WaterPlane` and are never culled, as on the managed renderer. A
queued surface whose mesh was unloaded raises the managed renderer's `InvalidOperationException` when the frame is
prepared, while a managed scene raises it at the draw. A mesh unloaded between the native preparation and the draw
leaves its surface out of that frame. A surface on an admitted mesh draws as one from `LoadWaterMesh` does.
The native FFT ocean is evolved for `EffectTimeSeconds` of the frame that draws it, in that frame's command list. It never
waits for the GPU, so `LastWaterStats` reports no stall. The managed renderer evolves the waves of a frame one frame
ahead and assumes that the last step repeats, but at most 0.1 s. At even steps up to that length they draw the same sea,
except that the second managed frame of a run repeats the waves of the first, because no step is known yet. After an
uneven step and at longer steps the managed waves can be up to 0.1 s off. The foam grows only with recorded views, so a
view that is prepared and never drawn leaves it alone. The managed renderer counts such a view as a step.
Both kinds of `WaterPlane.Optics` draw natively, on every grid. The renderer makes the texture when the field is
loaded, and a plane whose field was unloaded raises the managed renderer's `ArgumentException` when the frame is
prepared or recorded. `WaterOpticsStats` counts as on the managed renderer, except that a load the GPU refuses leaves
no retired bytes. The recording draws the inputs that `PrepareFrame` captured, so a water or output setting changed
after it waits for the next frame and is not refused. `Post.Water.Bathymetry` is uploaded natively at the preparation
that first sees it, and again when its `Revision` or the object changes. An edit uploads a new texture and retires the
old one after the first recorded view that carries the new one, so it never waits for the device. Switching the same
field off and on again uploads nothing. Procedural waves read no bathymetry, so shoaling and surf show only on the FFT ocean.
A changed `SeaState` is baked and uploaded under the same rules, except that the values which only shape the drawing,
such as the choppiness, the foam and the sampling frame, need no new bake.
`WaterColumnLight` and `UnderwaterSunlight` draw natively, over a bed or without a floor. Rigid and skinned receivers
inside such a body take the refracted and attenuated key light with its wider shadow edge.
`UnderwaterCaustics` draws natively for bodies with procedural waves, on up to four layers, and the bands reach the bed
that column light composites. The native renderer sizes the caustic atlases while it draws and the managed one in
`PrepareFrame`, so a view that is prepared and never drawn enlarges only the managed ones.
`WaterColumnLightDiagnostics`, `WaterVolumeClusters` and `WaterCausticDiagnostics` report what the managed renderer
reports, and a refused draw leaves them at the last recorded view. A native scene on a lost device empties them.
Contact ambient occlusion draws natively in the lit and MotionVectors views and on frames that resolve
temporally with either history detail. The native renderer creates its GPU resources while it records, so a refusal shows in
`EffectiveAmbientOcclusion` after the draw and not after `PrepareFrame`. A later view that does not record
leaves the status, failure and texture bytes alone.
Rigid draws dissolve natively on every one of these outputs, with their edge colour and complement, and their
key and point shadows dissolve with them, inverted or not.
Skinned draws and their shadows dissolve natively on these outputs too.
`Scene3D.InteriorCut` cuts rigid draws natively on these outputs, dissolving or not, in colour, motion, both shadow maps,
silhouettes and rigid target outlines. A field that the GPU refuses fails `PrepareFrame`, and the last recorded one stays
loaded with its window.
A `FoliageBatch` draws and casts natively on these outputs, motion included, and `LastFoliageStats` reports the same
workload as managed. A batch that the GPU has no room for is logged and left out of the frame, and the next
`PrepareFrame` tries it again. `DrawPreparedFoliage` does the same with foliage from a published resource, which went up
with the updates of its upload. An upload that the GPU refuses throws, and the host prepares it again.
Call `PrepareFrame(width, height)` before opening the host command list, then record against that viewport.
The first sized native preparation of a `Begin` captures the view, settings and queued inputs and
sets `Camera.AspectRatio`, matching managed sizing. It hands `IRenderOriginAware.RenderOrigin` on
the active camera back as it found it, and the record applies the origin before it draws, as a
managed draw does. A preparation that throws leaves the aspect, the origin and the frame's latches
unchanged. Until that view records, another call at the same size keeps the packet and a different
size raises `NativeRendererRefusal.FrameNotPrepared`.

Once a view has recorded, `PrepareFrame(width, height)` only notes the viewport of the next view,
as the managed renderer's repeat call does. It reads no camera, captures nothing and does not need
a closed command list. Drawing that view captures the scene as it stands at the draw, prepares
and records in one step, so a camera or queue change made after `PrepareFrame` is drawn. A repeat
draw at the noted size needs no further `PrepareFrame`, and a draw at any other size raises
`FrameNotPrepared`. Several views of one `Begin` can record into the same open command list. A
later view keeps the primary temporal state and diagnostics. Only the first view of a `Begin` can
hold water. Drawing a later one raises `NativeRendererRefusal.LaterWaterView` before it captures
anything, and the managed renderer throws there too, because its water state advances once per frame.
Queue both forms of `DrawWater` before `PrepareFrame`. A native scene refuses a `WaterSurfaceMesh`
queued after it with the `InvalidOperationException` a late `WaterPlane` raises on either renderer.

A native view asks its camera for the matrices, the eye and the direction once, when it is captured, and draws
from that answer. A getter must not change the scene, because each renderer asks at its own moments. The setter
of `RenderOrigin` may, and what it changes after the capture, a `CameraCut` included, counts for the next view.

A draw that throws or that the renderer refuses restores `Camera.AspectRatio`, the camera's
`RenderOrigin`, the frame view and the latches, and delivers nothing. It cannot undo what a
camera did when its matrices were read, such as a follow camera's boom response, which a managed
draw of that view causes too. If the camera's origin setter throws during that restore, the scene
still restores its own state, logs the second failure and reports the first. Calling
`PrepareFrame()` without a size does nothing for a native scene. On a lost device a native scene
draws nothing and its frame results read empty.

`SceneDebugView.MotionVectors` displays the motion of rigid and skinned draws after the final blit and before display lines.
It activates jitter and a single-sample motion target. An MSAA request then resolves to FXAA. The first
view fixes the jitter sequence, debug mode and primary dimensions. Each later view uses its own camera
and internal size with that frame's previous view. `LastTemporalDiagnostics` reports the first view's
jitter, submitted keys, collisions and reset state. A dropped preparation or a refused draw leaves
camera history intact. Eligible draws still supply the previous transforms at the next active `Begin`,
even if motion turned off after submission. A view fixes the frame's temporal request for later
draws only once it records, as the managed renderer fixes it at its first render. A successful
motion-off record releases the GPU motion buffers. The motion view needs no resolve history textures.

`AntiAliasing.Temporal` resolves natively with either `Post.Temporal.HistoryDetail`, at every
`Post.Temporal.Upscale` preset and with sharpening and the material mip bias. A Fine grid the device
refuses falls back to Display and is held as with the managed renderer. A frame that is not drawn
neither starts nor ends that hold. The `History`, `Disocclusion`, `Reactive` and `Shimmer` views replace
the image of the view that resolved. A native view captures its settings when it is prepared, so a
`RequestTemporalCounts()` made between `PrepareFrame` and the draw waits for the next frame. The managed
renderer still samples that draw. A request ends when its frame records, and the counts arrive at the
next `PrepareFrame`, whether or not that frame is drawn. The host must have submitted the list that
sampled them by then, because reading waits for submitted work alone. Counts read from a list that was
dropped or is still open are undefined. A dropped, refused or throwing view leaves the
resolved history, its jitter and `LastTemporalDiagnostics` as the last recorded frame left them. A later
view of a resolving frame draws unresolved and changes none of them.

Create, prepare, record and dispose the native scene on the same thread. A custom host queues draws and
calls `PrepareFrame(width, height)` before opening the command list. After recording native 3D, rebind the
window framebuffer before recording later passes. Each pass binds its own pipeline, buffers and resource sets.
`GameApp3D` passes the frame size to preparation, and `Render3DSurface.Render` rebinds the window framebuffer.
On the C++ Metal candidate, the first scissored
draw uses the rectangle set after that bind, or the full target if no rectangle was set.

With the native renderer selected, `LoadTexture` uploads RGBA8 textures with the same mip count as
managed for `Full`, `None` and `AtlasGrid`. Rigid `LoadMesh` accepts a single albedo, `SurfaceMaps` or decoded
`GltfMaterialMaps`. At `Begin`, real maps adopt `Post.Quality.MaterialAnisotropy` together.
A replacement allocation failure keeps the previous sets and logs once. Check
`Scene3D.EffectiveMaterialAnisotropy` and `Scene3D.MaterialAnisotropyFailure` for the active
setting and refusal. Changing the request clears the refusal, even when returning to the
active setting. Missing slots use linear sampling of white albedo, flat normal, zero roughness
or white emissive. A material can glow with just an emissive factor. A positive alpha cutoff
also masks directional shadows when the mesh has an albedo map. A finite cutoff above one
discards even fully opaque texels.

`LoadSurfaceMaps`, the decoded material overload and admitted uploads share one native texture per
resident image identity within a scene, whichever came first. It keeps its dimensions and pixels
if the file changes while the texture is resident.
A mesh loaded from decoded maps owns its references. A mesh
loaded with `SurfaceMaps` borrows its maps, so unload the mesh before releasing that bundle.
The last reference retires the native texture through the host-aware queue.
A native mesh unload removes its packet key on the renderer's owner thread. A native unpublish
refusal leaves the mesh handle and any shared cache key available for retry.
A native scene also refuses `PrepareResourceUpload`, `SceneResourceUpload.Advance` and `Dispose`,
`ReleaseResource`, `LoadSurfaceMaps`, `UnloadSurfaceMaps`, `UnloadSharedSkinnedMesh`,
`SkinnedLimb.Dispose` and the unload of a material texture on another thread. Nothing has changed when
it refuses, so the owner thread repeats the call, with the same reservation where there is one.
Texture unload removes its packet key immediately. A texture unloaded ahead of its dependent meshes
stays resident until those meshes retire, and with it
the reservation of the admitted upload that made it. The managed renderer queues such a texture for retirement at once.

`LoadSkinnedMesh` uploads a native skin with its maps. Both `CreateSkinnedMeshView` overloads share
the source material. A plain view shares its vertices too. A load that native refuses
leaves nothing behind, so it can be tried again.
Native draws skinned meshes through GPU skinning and, with `UseGpuSkinning` false, through CPU skinning, in HDR,
LDR, 4x MSAA, supersampling, temporal anti-aliasing at every preset and ambient occlusion. They receive key and point shadows and cast into both, a fading
one with holes and a shadow-only one unseen. The flag can change between two frames and between two views of one.
`DrawnSkinnedInstances`, `CulledSkinnedInstances`, `LastFrameStats` and the skinned counts of
`LastShadowPassDiagnostics` are those of the managed renderer. As there, any skin that casts makes the cascades
redraw every frame.

A skin with a `MotionKey` moves from the pose and place of its last submission in the frame before, also when that frame
was never drawn. Without a key, or when the key was on a mesh with another bone count, only the camera moves it.
`LastTemporalDiagnostics` counts keyed skins and the keys used twice as the managed renderer does.

The counts and refusals are those of the prepared frame. A skin unloaded before that never refuses it, and one
unloaded between prepare and record draws nothing and still counts.

Native deforms on the calling thread while it prepares the frame, and that writes the same vertex bytes as
managed. A weighted vertex whose bone index is below 0 or above 127 cannot pose. Managed throws
`IndexOutOfRangeException` for it, and native raises `SkinBoneIndex` with the vertex in `DescriptorValue` and the
bone limit in `Expected`. GPU skinning checks no index in either renderer, so keep them below the mesh's bone count.
An outline treats a bone between that count and 127 as an identity on native. Managed does so with GPU skinning and
throws with CPU skinning.

Native keeps a copy of every skinned vertex stream in host memory for this, 96 bytes a vertex, whichever way the
scene skins. CPU skinning also keeps the deformed vertices of the last two prepared frames, 64 bytes a vertex for
each skin drawn or outlined. With GPU skinning an outlined skin keeps 8192 bytes in each of them. In frames that
write motion it also keeps the submitted bones of every keyed skin until the next frame has read them.

`LoadProp` and `LoadPropMeshes` upload every part as a rigid mesh with its own maps, its index width and the outline
normals joined across the parts. The parts draw, cast, dissolve and take silhouettes and target outlines as in the
managed renderer. When native refuses a part, the parts before it are unloaded and the call throws, so it can be tried again.

`LoadTileGroundMaterial` uploads the layers, surface maps and packed params. The GPU generates the smaller levels.
A mesh draws with the program its slots need, plain, relief or hex-tiled. A mesh whose material was unloaded
keeps casting and draws nothing on either renderer.

`LoadSplatMaterial` uploads its five albedo and normal layers and packed params with the supplied sampler
or the shared one.


The native frame draws rigid and skinned meshes with material maps and directional cascaded shadows,
and supports solid, starfield, stylized sky and physical atmosphere backgrounds. Atmosphere refreshes
the key, ambient and fill colors at the absolute camera altitude and uses the same sky-view LUT for
the background and the fog of the meshes. Directional indirect lighting uses all nine irradiance coefficients.
With atmosphere disabled and no authored irradiance it uses the scene ambient color in every
direction. Fog samples the directional key-shadow atlas when aerial shadow
samples are enabled. `Scene3D.LastShadowPassDiagnostics` reports the directional
atlas decision and workload on either renderer. HDR orders bloom, tonemap with optional display colour grade,
palette with optional dither, edges and FXAA. LDR orders palette, edges, bloom and FXAA.
On a resolving frame the edges are drawn ahead of the resolve instead, and sharpening follows the
tonemap in HDR and precedes the palette in LDR.
The native path supports scene MSAA and supersampling. FXAA can run after MSAA or replace an
unsupported MSAA request. The final post source generates mips before the blit when mip-filtered
downscale is active. With queued `DrawDistortion` sprites the renderer accumulates a depth-faded
offset field and applies it before the other post filters on either route. The field uses half the
internal dimensions at Full quality and a quarter at Reduced, rounded down to at least one texel.
Display lines draw over the blit. An active `ScreenTransition` covers the lines and the post image.
`FrozenCrossfade` captures the previous resolved scene before post on activation, even at zero
cover. Starting without a resolved source uses black at the same cover. Changing bloom
while the frame does not resolve, MSAA sample count, mip allocation, internal size, HDR format or the motion attachment of temporal
rendering (temporal anti-aliasing or the MotionVectors debug view) at activation replaces that
source. Once captured, the snapshot survives changes to bloom, sample count, mip allocation and the
motion attachment.
A change of internal dimensions or color format invalidates it. The first sized preparation of a
frame applies these rules whether or not the frame is recorded, because the managed renderer
replaces its targets while preparing. A prepared frame the host drops ends the source or the
snapshot as a recorded one does. A later view of the same frame applies them only when its draw
records, because the managed renderer sizes that view while rendering it.
The native renderer follows the same history and keeps its images until a record succeeds. A
refused target binding keeps a snapshot of the same size and format usable. After a size or format
change the snapshot stays invalid while its replacement binding retries at the next prepare or record. A scene target allocation refused inside a resize has already ended the capture source and
a snapshot of another size or format, and the next sizing pass rebuilds the incomplete targets
before anything binds them. `ClearScreenTransition` lets a new crossfade capture again without an
intervening inactive frame.
An unresolved grade key or failed optional grade resource uses ordinary tonemap. Read
`Scene3D.ColorGradeFailure` for the reported failure. A failed look is retried after a different look
is requested or grading is bypassed and enabled again.
The grade key comes from the look's samples, so it never depends on which views were prepared or
recorded. The atlas and the reported failure follow recorded views only, because the managed
renderer changes its grade while rendering. A first view that is prepared and never recorded, or
a later view whose draw is refused, builds its look beside the recorded one. The next capture
reuses that atlas for the same look, retries it when the build failed and discards it for any
other look. A record the renderer refuses
publishes no grade failure.
A first preparation that throws fixes nothing for its frame. The next successful preparation
becomes the first view and consumes a `CameraCut` request once. A later view whose draw throws
keeps the first view's latch.
The host framebuffer must match the color formats, depth format and sample count declared when
the scene was created. A mismatch raises `NativeRendererRefusal.HostTargetMismatch` before
recording and identifies the field and host target token.

Record raises `NativeRendererException` with `Reason == FeatureUnported` and the lowest id in the
frame's set of unported features, including packet settings and gaps reported by live mesh assets, also
when only an overlay, silhouette or target outline draws the mesh.
Prepare can succeed for a frame that record refuses. The default `Post` settings are native with
temporal anti-aliasing, with and without ambient occlusion, and no temporal setting is refused.
What a frame contains is refused only for lit visibility and for the one asset gap left, a live mesh or
skin whose material maps name a texture the scene does not hold. A mesh, ground or foliage from an
admitted upload is no such gap.
Display fills, depth-tested debug lines, both kinds of billboards, beams, trails, overlay meshes,
ground telegraphs, particles and screen-space distortion draw natively. Procedural and flipbook particles
share the same blend and depth rules, including optional motion sheets. A since-unloaded atlas or motion
sheet binds the corresponding neutral texel and preserves the sprite's flipbook playback.
A textured billboard whose texture is
unloaded before recording is skipped by native. Managed throws if its queued draw reaches that texture.
`Scene3D.LastFrameRenderer` starts at null and identifies the latest recording attempt, including a
native refusal. Native final-image snapshots record at least two frames and read the last one. A 3D
golden bake requires the managed renderer.

### Cameras and scene features

- `IsoCamera3D` provides orthographic projection, `ScreenToRay` and `ScreenToGround` picking, and
  `Frame` to fit bounds. At the default azimuth and elevation, each ground axis rises about 0.447
  pixels per horizontal pixel. Set `Elevation = MathF.PI / 6f` at the default 45 degree azimuth
  for a 2:1 ground grid.
- `FlyCamera3D` / `FlyCameraController` - free-fly editor camera: `FlyCamera3D` implements `IIsoCamera3D` (a
  world `Position` plus `Yaw`/`Pitch`, no orbit target, pitch clamped short of vertical) so it drops into
  `Scene3D.CameraOverride` exactly like `FollowCamera3D`, and carries the same `ScreenToRay`/`ScreenToGround`/
  `WorldToScreen` picking methods. `FlyCameraController.Update(InputState, dt)` drives it off the raw snapshot:
  hold `LookButton` (default right mouse) to mouselook (drag right looks right, drag up looks up,
  `InvertX`/`InvertY` flip either axis), WASD to fly along the view direction (true flight, not ground-locked),
  E/Q to rise/sink on world +Y, hold `Key.LeftShift` to sprint (`SprintMultiplier`), and the wheel to scale
  `MoveSpeed` (clamped `MinMoveSpeed`..`MaxMoveSpeed`). No smoothing (dt-scaled direct integration), no input
  statics touched (the snapshot is handed in), allocation-free per frame.
- `FollowCameraController` gestures (since 20.17.0, off by default). Set `OrbitGesture` and `LookGesture` to a
  `PointerGesture` each and `OrbitButton` is ignored. The camera orbits while a gesture drags, or by its pending
  `DragDelta` when that gesture opts into `LivePendingTravel`. It applies at most one delta per frame, even with
  both buttons live. Live motion takes precedence over a default crossing's replay.
  A press begun while the game's `UiBlocked` is set never taps, and above a zero threshold never
  orbits. `TurnBodyActive` is true while `LookGesture` drags, for `MoveCommand.FaceCamera`, and
  `WantsPointerCapture` while either drags, for `SetPointerCaptured`. `OrbitTap` and `LookTap` report taps after
  `Update` or `UpdateInput`. A gesture's own live pending travel preserves its tap. A turn from the other gesture
  voids it, including on the release frame. Both live buttons moving together void both taps. A simultaneous
  release of both gestures also suppresses both taps when either gesture is live, even without motion. Default-off
  stationary taps retain their existing behavior. Pending live travel
  changes neither body turning nor capture timing. `UpdateInput` is
  `Update` without the target and boom clocks, for a game that advances those itself later in the frame, and it
  still needs the real frame time for a tap tolerance. Gesture replay and continuing motion use
  `MouseDeltaPoints`, so sensitivity stays in window points before and during capture. Tap origins keep
  framebuffer coordinates. Gate `UiBlocked` on `GuiSurface.HoverCaptured`. Scroll zoom, damping and boom recovery
  are unchanged, and with neither gesture set the controller behaves exactly as before. See
  docs/USING-KHAOZENGINE.md.
- `FollowCamera3DPresets.CreateMouseLook()` returns a fresh mutable camera with pitch stops at -80 degrees and
  1.36 radians (about 78 degrees), distance stops at 1.5 and 22 metres, and initial pitch/distance of 0.75 radians
  and 12 metres. It orbits a pivot 1.5 metres above `Target`, with zero eye-only `HeightOffset`, 0.3 metre ground
  clearance and boom recovery rate 4 per second. Bind the target, ground sampler and `Occlusion` or `BoomProbe`
  to the game. For a capsule-centre target, subtract its half-height from `PivotHeight` to keep the same aim above
  the feet. Gesture policy, target damping and frame-clock binding remain caller-owned. `new FollowCamera3D()`
  retains its legacy defaults.
- `FollowCamera3D.Warp(target)` / `SnapToTarget()` (since 10.65.0) - hard-cut the third-person follow camera onto a
  point with no ease (the 3D counterpart of `Render2D.CameraFollow.Warp`), for a teleport/respawn so the smoothed
  camera does not "fly" across the jump.
- `FollowCamera3D.Eye` is computed once per frame, not once per read (since 17.37.0). With the `Occlusion`
  spring-arm on, every read used to issue its own broadphase sweep, and `Forward`/`View`/`ViewProjection`/
  `WorldToScreen`/`ScreenToRay` all funnel through it. The cache is keyed on the inputs the last computation read,
  so writing any knob mid-frame recomputes, and it is bounded by `IIsoCamera3D.BeginFrame()`, a no-op default
  interface member `Scene3D.Begin` calls on the active camera so a world that moves between frames (a wall slides
  in, terrain deforms) is never answered with last frame's eye. Drive the camera without a `Scene3D` and you call
  `BeginFrame()` (or `FollowCamera3D.InvalidateEye()`) once a frame yourself. `OcclusionSweepCount` /
  `EyeComputeCount` are cumulative-since-construction counters for watching the load.
- `FollowCamera3D.FrameClock` (since 20.14.0, off by default). A per-frame id (`() => Clock.FrameCount` over a
  `GameApp`) that stamps each computed eye. A read reuses the eye only under the same id and inputs, and
  `BeginFrame` keeps an eye computed earlier in the same frame, so a game that reads the eye in update after moving
  the target, and again through the render, pays one computation and one `BoomProbe` call a frame instead of two.
  A camera read in update BEFORE it moves pays two computations a frame with a clock, where it pays one without, so
  leave the clock null for that shape. A clock that advances once per frame, before the frame's first camera read,
  never returns an eye from an earlier frame, so a still camera still recomputes once a frame and sees the world
  move behind the probe. A clock ticked between update and render instead lets the next update read reuse the
  previous render's eye, and one that stops advancing can hand the next latch an eye from before the stall. Null
  keeps the previous behaviour. See docs/USING-KHAOZENGINE.md.
- `FollowCamera3D.PivotHeight` / `Pivot` / `PitchLimit` (since 20.13.0). The camera orbits and looks at `Pivot`,
  which is `EffectiveTarget` raised by `PivotHeight` (default 0). `HeightOffset` still raises only the eye. A
  negative `MinPitch` puts the eye below the pivot looking up, and `Pitch` clamps to `[-PitchLimit, PitchLimit]`
  (85 degrees) after `[MinPitch, MaxPitch]`, so the view never degenerates against world up.
- `ICameraBoomProbe` / `FollowCamera3D.BoomProbe` (since 20.13.0). Any probe can stop the boom. The camera asks
  `Reach(origin, direction, length, radius)` once per computed eye, from the pivot toward the geometric eye, and
  places the eye at that reach less `OcclusionSkin`, floored at `MinOcclusionDistance`. The `Occlusion` physics
  sweep runs through the same path, the shorter reach wins, and `GroundHeight` clearance still runs last.
  `BoomProbeCount` counts probe calls cumulatively. `KhaozEngine.TileWorld.Render3D` ships `TileWorldCameraProbe`.
- `FollowCamera3D.BoomRecoveryRate` / `AdvanceBoom(dt)` (since 20.13.0). A pull-in stays instant and the boom
  eases back out as `AdvanceBoom` multiplies the held shortfall by `exp(-BoomRecoveryRate * dt)`.
  `FollowCameraController.Update` calls it. `Warp` and `SnapToTarget` clear the shortfall. The `Distance` setter
  shifts it by the change in distance, so a zoom in during recovery never moves the eye outward, a zoom out
  continues the ease, and a zoom in the open is instant. The default rate of 0 follows the probe both ways at once.
  Reading `Eye` with both `Occlusion` and `BoomProbe` detached clears the shortfall, so reattaching a clear seam
  keeps the full boom length.
  See docs/USING-KHAOZENGINE.md.
- Teleport transitions (`ITransition` + `HardBlink` / `CameraDissolve` / `CharDissolve`, since 10.65.0) - a phased
  cover -> swap -> optional streaming hold -> reveal state machine (pure timing) that masks a teleport swap +
  destination pop-in. A teleport is a hard cut, so `HardBlink` defaults to an instant, reveal-only cover (opaque on the
  cut frame) and `CharDissolve` materializes the avatar IN at the destination (no unachievable origin dissolve-out).
  Screen-space effects (`IScreenTransition`) render over the final image via `Scene3D.ScreenTransition` (the scene
  captures the [previous resolved frame](#renderer-selection) when available). The world-space
  `CharDissolve` rides the `Scene3D.DrawSkinned(..., dissolve, edgeWidth, edgeColor)` overload through a dedicated
  pipeline variant. `Scene3D.ClearScreenTransition()` / `Transition.Reset()` cancel a transition on teardown. Remote
  teleports cut for observers automatically (see `KhaozEngine.NetWorld`). Byte-identical when none is active. See
  docs/USING-KHAOZENGINE.md.
- `Scene3D.RenderOrigin` / `RenderOriginActive` / `IRenderOriginAware` - camera-relative rendering, so a world
  100 km from the origin renders as cleanly as one at it. `Scene3D` subtracts a quantized render origin (default
  `WorldFrame.Nearest(camera.Eye).Anchor`, a 128 m grid point, so the subtraction is exact) from every world
  position on its way to the GPU, which removes the large operands before the matrix concatenation ever meets
  them. **Adoption: none** - every entry point still takes ABSOLUTE world coordinates, `WorldToScreen` and
  `ScreenToRay` still speak absolute. Frustum culling, the terrain cull fast path and the transparency sorts
  still run in absolute space. Shadow cascades fit from the unjittered render-relative frustum, and caster
  tests subtract the render origin from absolute bounds before evaluating that same relative fit. The
  origin-zero fit remains bit-identical. The origin is LATCHED at `Begin()`.
  `RenderOrigin = Vector3.Zero` opts out exactly.
  The three engine cameras implement `IRenderOriginAware`. A consumer camera that does not falls the WHOLE
  pipeline back to the absolute path (never half an origin) and `RenderOriginActive` reports `false`.
  `DrawAnchored(in RigidInstanceDraw, RenderAnchor)` additionally accepts a matrix local to an integer world
  anchor. The renderer retains that anchor through grouping, shadows and previous-frame motion, reducing it
  against the render origin in binary64 before one binary32 rounding. This avoids an absolute float translation
  for geometry already authored in local coordinates. CPU culling still uses an approximate absolute matrix.
  Frozen capture shadow domains keep absolute receiver and caster bounds, with their centres reduced into the
  render frame before cascade fitting. Finite capture caster eligibility still tests the absolute bounds.
  `AddLightAnchored(localPosition, anchor, colour, radius, intensity, shadow)` likewise retains a local light
  through receiver buffers, cluster classification and point-shadow binding. Shadow exclusion box corners use
  the same anchor-local space. Existing absolute light overloads remain unchanged.
  `Transform3D.ToMatrix(Vector3 renderOrigin)` (in `KhaozEngine.Render3D.Ecs`) builds a reduced matrix for a
  consumer that wants one, which `Scene3D` itself never requires. Terrain chunk vertices, terrain texturing at range and depth precision are
  explicitly NOT fixed by it. See docs/USING-KHAOZENGINE.md.
- `Scene3D.CameraCut()` / `Scene3D.DebugView` / `Scene3D.LastTemporalDiagnostics` / `Post.Temporal` - the temporal
  rendering foundations. Each render draws from one latched view and the previous frame's view is kept, rebased
  across the one-cell steps the automatic render origin takes. Nothing changes until something asks for temporal
  rendering: `AntiAliasing.Temporal` (the anti-aliasing bullet below), or `SceneDebugView.MotionVectors` as a
  development aid. The `History`, `Disocclusion`, `Reactive` and `Shimmer` views show the resolve's decisions and
  take effect only under `AntiAliasing.Temporal`. `Shimmer` tints blue the still pixels the resolve scores as only
  swinging with the jitter, which take a wider luma clip and longer history. Call `CameraCut()` on a teleport, a loading screen or a cutscene cut.
  A camera that moves further than `Post.Temporal.CutDistanceMetres` (16 m) or turns more than
  `Post.Temporal.CutAngleDegrees` (60 degrees) in one frame is a cut automatically, and so is a render origin jump the
  previous view cannot be rebased across. See docs/USING-KHAOZENGINE.md.
- `GltfLoader` / `GltfMesh` / `MeshPrimitives` / `MeshBuilder` - runtime glTF load through the native reader + procedural meshes.
- `Scene3D` + `Render3DSurface(AppWindow)` - multi-instance mesh draw (`LoadMesh`/`LoadTexture`/`Begin`/`Draw`
  with per-instance tint + `Material`, plus a per-instance dissolve overload `Draw(handle, transform, tint,
  material, dissolve, edgeWidth, edgeColor)` - the rigid mirror of the skinned `DrawSkinned` dissolve, folded
  into the shared model pipeline so it stays one instanced draw per mesh), per-mesh albedo textures, lighting, camera-facing billboards, an
  immediate-mode debug-draw overlay (line/ray/box/grid/axes/circle) plus depth-tested debug wire volumes
  (sphere/dome/cylinder/circle), composited into the window. **No unload call drains the device any more**
  (since 17.38.0, [#383](https://github.com/APKiwiOrg/KhaozEngine/issues/383)). `UnloadMesh`, `UnloadSkinnedMesh`,
  `UnloadTexture`, `UnloadSplatMaterial` and `UnloadTileGroundMaterial` all RETIRE their GPU resources through the
  seam's `GpuRetireQueue`, which destroys them a few frames later, once a fence (or the frame count on a backend
  with none) says the GPU is done. `UnloadProp` forwards to `UnloadMesh`, so it behaves the same. That is what
  took the per-chunk stall off the terrain streaming path and, for the skinned one, the per-despawn stall off an
  MMO client. Scene unloads are no-ops after `Dispose`, including water optics and surface-map releases.
  The rule the old
  per-call `IGpuDevice.WaitForIdle` existed for is unchanged: a queued upload or draw may still reference the
  resource, so nothing is destroyed in the frame it was retired in. The unload bodies live in `Scene3D.Unload.cs`,
  and `Scene3D.RetiredResourceCount` is the observable: a healthy streaming world shows a small number that returns
  to 0 shortly after a burst. The same scene queue owns geometrically replaced buffers and resource sets from the
  model, shadow, decal, particle, distortion, water and overlay renderers. Those renderers keep no private retired
  lists, so a grow survives until the same fence or frame boundary and teardown drains the queue once before GPU
  resources are destroyed. Cascade and point-shadow replacement, MRT attachments and their pipelines, post
  bindings and temporal display targets use that queue too. This includes cached depth bindings for decals,
  particles, distortion and water. `BeginFrame(frame.Submission)` shares the host
  completion fence in its prepare phase, avoiding the standalone `Begin()` queue's extra submission.
  `GameApp3D` uses the window frame's existing owner automatically, so coverage can be queued from
  `OnDraw3D`. Shared retirement defers when completion capacity is full, with the
  [queue's drain bound](../KhaozEngine.Gpu/README.md), rather than terminating the host frame.
  Model and shadow replacements check device readiness and keep the working draw path on refusal.
  [Render resource creation failures](../docs/RENDER-PIPELINE.md#render-resource-creation-failures)
- Shared material textures: `Scene3D.LoadSurfaceMaps` uploads each present glTF material map, or takes a
  reference to the texture already resident for its `DecodedImage.Identity` (`file:` absolute path for an external
  image, `sha256:` of the encoded bytes for an embedded one), so one image is one texture per scene however many
  parts, glbs or archetypes name it. A later upload failure releases what the call took and retires what it
  created. `UnloadSurfaceMaps(in maps)` releases one reference per slot, and the last reference retires the texture
  through the same deferred queue. The turn-key glTF uploads (`LoadProp`, `LoadPropMeshes`, `LoadMesh(mesh, maps)`,
  `LoadSkinnedMesh(mesh, maps)`) hand the references to their mesh, which releases them on unload. An admitted
  upload holds one reference per map from preparation until it is cancelled or its resource is released, so MapDoc
  props share the same textures (see "Admitted resource publication"). Unload the meshes that reference a map bundle
  first. All-absent bundles neither upload textures nor release scene defaults. `ResidentMaterialTextureCount` and
  `ResidentMaterialTextureBytes` report the residency. An ordinary load decodes each identity once while its parts are
  referenced, and a concurrent miss on the same identity joins the decode in flight instead of decoding again. It
  holds the pixels until the first upload and keeps the encoded bytes after that
  (`Scene3D.MaterialTextureResidency.cs`, `Models/MaterialImageCache.cs`). A strict load shares pixels only between
  its own parts and keeps them as long as the parts live.
- Material sampling and emissive: real material maps sample through a wrap anisotropic sampler at
  `Post.Quality.MaterialAnisotropy` (16 by default, 1 is the device's linear sampler), while each absent map's 1x1
  default keeps the linear sampler so untextured meshes never change. glTF `emissiveFactor`, `emissiveTexture` and
  `KHR_materials_emissive_strength` arrive in `GltfMaterialMaps.Emissive` / `EmissiveFactor` and `SurfaceMaps`, and
  the model fragments add the glow after lighting as HDR light that lights and shadows never scale, on top of the
  per-instance `Material.Emissive` (`Rendering/ModelRenderer.MaterialSampling.cs`).
- `RigidInstanceDraw` / `SkinnedInstanceDraw` / `MotionKey` - draw descriptors and motion keys. A descriptor carries
  every knob of one draw (mesh, absolute transform, tint, material, dissolve and edge, shadow casting, the
  shadow-only flag, inverted shadow dither and complement phase) plus a `Motion` key, for rigid and skinned draws.
  `Scene3D.Draw(in RigidInstanceDraw)` and `Scene3D.DrawSkinned(in SkinnedInstanceDraw, boneMatrices)` queue one.
  Every older `Draw`, `DrawShadowOnly` and `DrawSkinned` overload builds a descriptor with no key and forwards, so
  existing callers queue exactly what they did, and a new draw knob becomes a descriptor property rather than another
  overload. The constructor sets a white tint, `Material.None` and casting shadows (the plain rigid overload's), and
  shadow-only without casting throws `DrawAdmissionArgumentException` with
  `DrawAdmissionRefusal.ShadowOnlyWithoutCasting`. `MotionKey` is a stable 64-bit identity for a draw that moves:
  `MotionKey.From(id)` wraps an id the game owns and `MotionKey.Combine(key, part)` derives one key per part of a
  multi-part body. While temporal rendering is active (see the `Scene3D.CameraCut()` bullet above) the scene
  remembers each keyed draw's previous world transform and, for a skinned draw, its previous bone palette. A draw
  with no key is static and gets camera-only motion, which is right for terrain, tile ground and placed props. Two
  draws of the same kind with one key in a frame collide, the last wins, and `LastTemporalDiagnostics.KeyCollisions`
  counts it. A rigid and a skinned draw never collide, and a shadow-only draw is never recorded. `CharacterAvatar`,
  `SkinnedLimb`, `Scene3DBinder.Submit` and `Scene3DTileWorldScene` key or forward keys themselves. See
  docs/USING-KHAOZENGINE.md.
- `Scene3D.GetOrLoadMesh` / `GetOrLoadSkinnedMesh` / `GetOrLoadTexture` - keyed, idempotent loads for a scene that
  outlives what it draws ([#250](https://github.com/APKiwiOrg/KhaozEngine/issues/250)). Each takes a key plus a
  loader and runs the loader only the FIRST time that key is seen, returning the cached handle after that, so a
  renderer that rebuilds its asset set on every run restart stops re-uploading it. The plain `Load*` calls are
  unchanged and still upload every time. Ownership does not change: a cached handle is owned by the scene exactly
  as the underlying `Load*` left it, `Dispose` frees it with everything else, and the key tables die with the
  scene. Eviction is explicit and by key: `UnloadSharedMesh` / `UnloadSharedSkinnedMesh` / `UnloadSharedTexture`
  unload through the matching `Unload*` and forget the key (`false` when nothing was cached under it), so the next
  `GetOrLoad*` uploads again. There is no refcount and nothing evicts on its own. Calling the plain `Unload*` on a
  cached handle directly leaves the key pointing at a freed handle, so pair the two.
  `Scene3D.SharedAssetCount` is the diagnostic.
- `Scene3D.PrepareFrame(width, height)` and `Scene3D.PrepareFrame()` - the frame's pre-recording phase. Call it
  once per frame, after the frame's `Draw*` calls and BEFORE opening the command list the scene is recorded into.
  Subsystems whose per-frame GPU work cannot go in the frame's list (the FFT ocean's priming dispatch, which needs
  a submit + device wait of its own) run there instead: opening a second command list while the frame's is
  recording is a nested recording, which the device refuses (issue #423). The
  viewport-aware `PrepareFrame(width, height)` also fixes the frame's render targets and prepares bound optical
  water. The no-argument form is the legacy form and throws when bound water is queued. `GameApp3D` prepares with
  its frame size. `Render3DPreview.Capture` and the `Render3DSnapshot` captures call `Begin` themselves and
  prepare with their own target size, so bound water needs no preparation in their draw callback, and a callback
  that also calls `PrepareFrame` with that size is a latched no-op. Since the record entry point is internal,
  those hosts and `Render3DSurface.Render` are the only ways a scene is rendered. A custom host calls
  `PrepareFrame(width, height)` after queueing and before recording. Recording consumes the prepared frame, so a
  bound-water frame needs a second `Begin` for another viewport. Only a managed frame that queues bound
  water freezes its inputs at preparation. On the managed renderer, a frame with no bound water keeps the legacy
  late binding on either form, so its targets may still resize and its clipmap program may still be created while
  recording. A native scene captures its first view at the first sized preparation of a `Begin` and each
  later view when it is drawn, as the [Render3D renderer contract describes](README.md#renderer-selection). The
  no-argument form costs nothing on a frame that queues no water. The viewport form always sizes the targets and
  opens `device.water.prepare`. `Render3DSurface.Render` records inside the frame's open list and calls the
  no-argument form, so bound water must already be prepared at the frame's size. On a WINDOWED host,
  `Render3DSurface.Render`'s own
  call is a safety net rather than the effective one - the frame's list is already open by then - so queue and
  prepare the scene in `AppWindow.Run`'s `onPrepare` callback instead (`GameApp3D` does, in `OnPrepareWorld`, see
  issue #429). A native scene refuses the draw of a host that does neither with `FrameNotPrepared`. On the managed
  renderer such a host no longer gets a silently corrupt frame on one backend: every scene path
  that opens a list of its own goes through the seam's open-recording register, so the nesting is a
  `GpuNestedRecordingException` naming both sides on every backend (issue #424). That refusal is the whole of the
  residual since 18.0.0, and the pre-record phase it points at was KEPT rather than retired with the Veldrid leg
  it was built for ([#690](https://github.com/APKiwiOrg/KhaozEngine/issues/690)). Existing producers still
  use their own lists, which cannot be opened inside the frame's recording. Dependent buffer dispatches
  themselves can now share one list without a drain. The calls that refuse mid-frame
  are a mipped `LoadTexture`, `LoadSplatMaterial`, a mipped `LoadTileGroundMaterial`, `DebugReadShadowMap`,
  `DebugReadSplatAlbedoMip` on the managed renderer,
  `Render3DPreview.Capture`, `Render3DPreview.ReadbackRgba`, and `Scene3D.Begin` on a device with GPU completion
  fences (its retire barrier submits). Every one of them frees whatever it had already built before it was
  refused, so catching the exception and moving the call costs nothing. **`Scene3D.Begin`'s refusal is
  data-dependent and the others are not**: the retire barrier only runs when something was retired since the
  previous `Begin`, so a mis-phased host boots clean and throws on the first mesh unload, which can be minutes
  into a session rather than on frame one.
- `TextureMipPolicy` - an optional trailing argument on both `LoadTexture` overloads choosing how much of the mip
  chain to build. `Full` (the default, and what `default(TextureMipPolicy)` is, so every existing call is
  unchanged), `None` for level 0 only, and `AtlasGrid(columns, rows, minCellTexels = 4)` to stop at the coarsest
  level where a grid cell still holds `minCellTexels` texels on its shorter side, which keeps a bilinear tap from
  reaching into the neighbouring cell. `LevelsFor(width, height)` is the pure arithmetic behind it.
- Splat terrain materials: `Scene3D.LoadSplatMaterial` uploads exactly five tileable albedo and normal layers
  with full mip chains and returns a `Scene3D.SplatMaterialHandle`. Bind it with `LoadMesh(mesh, material)`
  to blend the layers by the mesh's per-vertex splat weights. The scene owns the shared material until
  `UnloadSplatMaterial` or scene disposal. Load outside frame recording because mip generation uses its own
  command list. [KhaozEngine.Terrain.Render3D](../KhaozEngine.Terrain.Render3D/README.md) provides the layered
  material recipes and terrain mesh builder.
- Tile ground (`Scene3D.LoadTileGroundMaterial` / `TileGroundMaterialHandle` / `LoadMesh(mesh, material)` /
  `UnloadTileGroundMaterial`, `TileGroundLayerImage`, `TileGroundMaterialConfig`, since 17.38.0) - the N-layer
  sibling of the splat terrain pipeline, for a ground surface whose material palette is a CONTENT catalog rather
  than five fixed layers. `KhaozEngine.TileWorld.Render3D` is the shipped consumer, and any mesher that follows the
  vertex contract below can drive it. The splat pipeline could not be widened for it: its layer count is a
  `const 5`, four weights ride in `ModelVertex.Color` and the fifth is the remainder.
  - **The set.** `LoadTileGroundMaterial(width, height, layers, baseSpecStrength = 0.15f, sampler = null)` uploads
    1 to `TileGroundMaterialConfig.MaxMaterials` (64) tileable albedo layers, all the same `width` x `height`
    RGBA8, into ONE texture array with a full mip chain, plus a params UBO carrying each layer's `Tint` and
    `TilesPerMetre`. A layer's INDEX in the list is the SLOT a mesh vertex names, so the caller owns the
    material-to-slot mapping. A non-positive size throws `ArgumentOutOfRangeException` with `ParamName`
    (`width` or `height`) and `ActualValue`. Unsupported layer counts carry
    `TileGroundUploadRefusal.LayerCountOutsideRange` with `LayerCount`, `MinimumLayerCount` and
    `MaximumLayerCount`. Wrong RGBA slice sizes carry `TileGroundUploadRefusal.LayerByteLengthMismatch`
    with `LayerIndex`, `ActualByteLength`, `ExpectedByteLength`, `Width` and `Height` on
    `TileGroundUploadArgumentException`. A plain layer is albedo only: its specular exponent is a constant 28
    (what the splat pass reaches at roughness 0.5) with `baseSpecStrength` as the whole set's strength, because it
    carries no roughness. Relief layers add maps through the overload that takes a surface size, see Relief below.
    A set of exactly ONE layer is a one-layer array, not a padded two-layer one: between 17.38.0 and 17.39.0 it was
    duplicated into a second slice, because the GPU seam could not express a one-layer array and the fragment
    declares `texture2DArray` (#666, fixed by `GpuTextureDescription.IsArray`).
  - **Upload reuse.** Tile-ground upload shares only complete byte-identical vertex tuples, including the outline
    normal stream. Index remapping preserves triangle order, winding, input values and index count. CPU meshes,
    bounds and their canonical geometry hashes stay unchanged. Ordinary model uploads retain their existing path.
  - **The vertex contract, for this pipeline only.** `ModelVertex` is unchanged, but the fields are repurposed: `Color` is the vertex's four weights, `Uv.x`, `Uv.y`, `Tangent.x` and
    `Tangent.y` are four material SLOTS as floats holding integers (constant across a triangle, so interpolation
    cannot smear them), `Tangent.z` is a per-vertex brightness multiplier and `Tangent.w` is 0 for the ordinary
    four-layer path. A positive value names an optional overlay slot plus one, whose weight is one minus the
    sum of `Color`. The fragment reads a slot as `int(x + 0.5)` clamped to 0..63, takes up to five `textureGrad`
    top-down taps at `worldXZ * TilesPerMetre[slot]` (plus side taps on steep ground, see Slope below),
    renormalises ordinary weights by their own sum (or preserves the
    opted overlay remainder) and
    multiplies by the slot tint and the jitter. **The jitter is a MULTIPLIER, not an offset, so `Tangent.z` of 0
    renders that vertex BLACK**: write 1 for none. A mesh built for the model pipeline, where `Tangent` is a
    tangent frame, is not a tile-ground mesh.
  - **Slope (since 20.36.0, #1289).** The fragment reads the slope off the interpolated vertex normal, so it needs
    no vertex data of its own and is continuous wherever the normal is. Two things follow from it, both owned by
    `TileGroundSteepShading`. TRIPLANAR: past `TriplanarStartDegrees` (45) every material's tap adds two side
    projections, one along world X (u = world Z) and one along world Z (u = world X), each with v running down world
    Y so a texture keeps its up. They fade in to their full share at `TriplanarFullDegrees` (60), weighted by the
    normal's axis components raised to `TriplanarSharpness` (4), and a projection whose weight falls to 0.001 or
    less is dropped and the rest renormalised. Below the start the projection is the one top-down tap it always
    was and costs nothing extra. That holds for every material. STEEP COMPANION, for layers that carry one only:
    `TileGroundLayerImage.Steep` (`TileGroundSteepLayer`: `CompanionSlot`, `FromDegrees`, `ToDegrees`) names
    another layer of the set. Wherever a tap of that layer is taken, in any corner slot or the overlay slot, it
    becomes `mix(layer, companion, s)` with `s` a smoothstep over the band on the normal's Y component. The
    companion's own companion is never followed. `TileGroundMaterialConfig.BuildParams` refuses a companion that
    names its own layer, names a slot outside the set, carries a band that does not rise strictly inside
    (0, 90) degrees, or carries one whose two ends pack to the same cosine. `TileGroundSteepShading` checks and
    packs companion bands using the same correctly rounded cosine as TileWorld catalog validation. A configured
    steep companion needs `khaoz_native` with the `worlddata` domain. Plain layers use fixed, correctly rounded
    triplanar cosines and pack without a native library. `Scene3D.LoadTileGroundMaterial` packs the params before
    it creates any GPU resource, so a refused set leaks nothing. World-position derivatives are taken before the
    material branches, and each projection samples with explicit gradients.
    Repeated active corner or overlay roles reuse the complete sample for their clamped slot ID, including its
    steep companion. Each role keeps its original weight threshold and ordered weighted addition. Equal-slot
    weights are never combined, so the optimization preserves rounding and output pixels.
  - **Relief (`TileGroundRelief`, since 23.13.0).** A layer can carry surface maps, a height map, a feather breakup
    and hex-tiling, on `TileGroundLayerImage`: `SurfaceRgba` with `NormalMapped` and `RoughnessMapped`,
    `HeightMapped`, `HeightBlendSharpness`, `FeatherBreakup` and `AntiTiling`. Load them with
    `LoadTileGroundMaterial(width, height, layers, surfaceWidth, surfaceHeight, baseSpecStrength, sampler)`.
    - **Sets with only plain layers.** `TileGroundRelief.UsesRelief` is false. These sets use the plain material
      layout and draw through `ground.tile` or `ground.tile-motion`.
    - **A mesh draws with the cheapest program its slots need.** A relief set also keeps a plain-program resource
      set, and `LoadMesh(mesh, material)` reads every slot the mesh names in its five lanes (map-less lanes
      included, read the way the fragment reads them) and picks the plain program when it names no relief layer,
      the relief program otherwise, and a separate relief program with hex-tiling compiled in only when it names a
      hex-tiled layer. A steep companion raises its layer to the companion's need. A tile world's region meshes are
      separate meshes, so a region that paints no relief material costs what it always did. Hex-tiling is its own
      program because its registers, allocated for every fragment of a program that contains it, measured as about
      half of the relief program's overhead on fragments that never take it.
    - **Packing.** The height rides in the ALBEDO alpha, so a height map costs no memory and no tap. Normal (rgb)
      and roughness (alpha) go into a second RGBA8 array, the surface array, holding only the layers that carry
      `SurfaceRgba`, in slot order, at the set's surface size, which may differ from the albedo size. A relief set
      with no surface texels binds a one-texel flat surface array. One size per array is kept because a texture
      array has one size per mip level, per-size arrays would multiply bindings and need non-uniform array
      selection in the shader, and resampling behind the caller would hide memory and blur.
    - **Tangent frames.** The ground's uv is a world-axis projection, so each projection's frame is its own uv axes,
      orthonormalised against the interpolated lattice normal: top-down u = +X with the image top (-v) along -Z,
      the side along X u = +Z with the top +Y, the side along Z u = +X with the top +Y. The frame is therefore the
      same on every tile, region and ground LOD, and the perturbed normal is seamless wherever the lattice normal
      is. Normal maps use the glTF convention (+x right, +y toward the image top), the same as the model pass, so
      one texture pipeline authors both. Lighting, indirect light and the specular term read the perturbed normal.
      The shadow normal offset, the shadow slope bias and the edge pass keep the geometric one, so a bumpy map
      cannot open acne on flat ground.
    - **Roughness.** Until physically based lighting takes the same value, roughness r drives the existing
      Blinn-Phong: strength `baseSpecStrength * 2 * (1 - r)` and exponent `mix(48, 8, r)`. At r = 0.5 that is
      exactly the plain program's strength and 28, which is also what a layer without a roughness map takes.
    - **Height blend.** Where materials meet, at corner blends and feathered overlay edges, the weights resolve by
      height. Map-less materials join one flat group at `NeutralHeight` (0.5) whose members keep their linear
      split. The group and each height-mapped material take the logit `ln(weight) + HeightInfluence * height`, and
      the resolved weights are their softmax scaled by the fragment's sharpness, the weight-mean of the mapped
      materials' `HeightBlendSharpness` (1 soft to 64 crisp, default 8). A weight of 0 stays 0, so a shared corner
      keeps its one material and a shared edge depends only on its two materials and the world-anchored heights:
      the blend is seamless across tiles, regions and LODs. With no mapped material in play it is exactly the
      linear blend, which is why map-less neighbours never sharpen against each other. `HeightInfluence` is ln 10,
      so a full height difference moves a boundary to a 10:1 weight ratio and the largest blend a role can win at
      the 0.001 weight below which its taps are skipped is 1 percent, so a corner never pops. The steep companion
      stays a slope blend and takes no part.
    - **Feather breakup.** A feathered overlay's weight o becomes `o ^ (1 + 6 * FeatherBreakup * m)`, m a
      deterministic two-octave world-space value noise (wavelength `BreakupWavelengthMetres`, 1.6 m) in [0, 1]
      from an integer hash, the same bits on every backend. The exponent never drops below 1, so the overlay never
      reaches further out than the straight feather: an exponent below 1 would steepen the fringe at the tile
      boundary into a visible line along the grid, which the breakup is there to hide. The visible edge wanders
      inward instead, as deep as the ramp's 0.9 contour at full breakup, and 0 and 1 stay fixed points.
    - **Hex-tiling.** `TileGroundAntiTiling.Offset` or `Rotate` hex-tiles the layer's top-down taps (Mikkelsen
      2022): three randomly offset (and, for Rotate, turned) copies from a hex lattice of about half a repeat,
      blended by barycentric weights sharpened to the 7th power. A height-mapped layer's weights are multiplied by
      exp(4 h), so where two copies meet the higher stone wins outright and the seam runs along joints rather than
      through stones. A layer without a height map takes Mikkelsen's mild brightness bias instead. Hex-tiling suits
      stochastic textures (grass, dirt, gravel, rough rock) and SHATTERS a mosaic of discrete stones (cobble, setts,
      flagstones): its copies overlap stone on stone, so a seam cuts through stones however it is weighted. Hide a
      mosaic's repeat with a larger, more varied texture instead. Rotated taps turn their gradients and their tangent-space normal back. Side projections on steep
      ground stay single taps. Offset keeps a directional texture's orientation, Rotate hides the repeat best on an
      isotropic one.
    - **Cost.** A 512 px RGBA8 layer with its mip chain is 1.33 MiB. The albedo array is unchanged, the surface
      array adds 1.33 MiB per layer with a normal or roughness map, and a relief params block is 4144 bytes against
      2080. Measured on an Apple M2 Max (Metal) at 1920x1080 with 512 px layers, pass medians over 360 frames
      from `TileGroundReliefCostDiagnosticTests`, transition-heavy ground then single-material ground: plain
      0.60 and 0.48 ms, a relief set's plain-program mesh within the run's noise of plain (it is the same program),
      the relief program without maps 0.93 and
      0.76 ms, with height, normal and roughness maps 0.98 and 0.77 ms, and with hex-tiling as well 2.18 and
      1.34 ms. The maps themselves are cheap, and the relief program's cost is mostly the state it keeps for five
      roles. These are one machine's numbers, so measure your own target with the same Diagnostic test.
  - **Constraints worth knowing.** Entries past the layer count are zeroed, while the shader clamps every mesh slot
    to the last real texture layer before reading either resource. A hand-built mesh naming an invalid slot
    therefore shows the set's last material instead of sampling a nonexistent array slice. The pipeline binds TWO
    sets, the same split the splat pipeline has: set 0 is the shared frame block both stages read, and set 1 is the
    material's own `TileGroundParams` buffer (`vec4 TintTiling[64]`, a `Misc` vector carrying base specular
    strength and layer count, a `Triplanar` vector and `vec4 SteepBand[64]`, 2080 bytes written once at load),
    then the albedo array, its sampler, and the shadow map and its sampler LAST, which is the binding-order
    convention the terrain pass established. A relief material's block appends `vec4 Surface[64]`,
    `vec4 Blend[64]` and one `vec4 Relief` (4144 bytes), and its relief set puts the surface array after the albedo
    array, the splat material's order. The plain block is the relief block's prefix, which is why a relief
    material's plain-program set binds the same buffer. Until 18.1.0 the frame block and the params rode in ONE buffer per
    material, re-uploaded whole every frame, which is what #727 unfolded. Tile ground CASTS shadows, like a model
    mesh and unlike the splat terrain.
  - **Lifetime.** The material is owned by the scene, shared by every mesh drawn with it, and unloading a mesh does
    not free it. A mipmapped `LoadTileGroundMaterial` builds its chain on a command list of its own, so it
    refuses inside recording with `GpuNestedRecordingException`. A one-level load opens no command list.
    Every argument and relief refusal is raised before allocation. If the backend refuses a resource partway,
    the native scene sends the resources it created to its retirement queue. A managed scene frees those
    resources before the refusal propagates. The caller owns nothing after the throw and can retry.
    `UnloadTileGroundMaterial` retires the whole bundle (the arrays, UBO, resource sets and any owned sampler) as ONE
    resource through the scene's `GpuRetireQueue`, so it never drains the device.
- `Render3DPreview(AppWindow, width, height)` - live render-to-texture: render a model into a sampleable
  `Render2D.Texture2D` on the same device and draw it inside a 2D `SpriteBatch`/Gui panel (unit inspectors, shop
  previews, item icons). Load meshes + frame the camera once via `.Scene`, then call `Capture(drawFrame)` each
  frame (target reused, no per-frame allocation). Transparent background by default
  (`PixelPostProcessSettings.TransparentBackground`) so it composites cleanly. `Resize` drains the device
  before disposing the old target/framebuffer, since the previous frame's queued render may still reference
  them.
- `Render3DSnapshot.Capture` returns the final RGBA8 frame. Native one-shot capture runs at least two frames
  for warm-up. `CaptureWithBackend` returns `Render3DCapture`, whose `Rgba`, `Width`,
  `Height` and `Backend` identify the pixels and the exact device that produced them. A golden caller passes
  `capture.Backend` to `GoldenImage.Check` instead of resolving or guessing a backend separately.
  `CaptureSequence(width, height, setup, drawFrame, frames, onFrame, warmupFrames, shadows)` streams frames
  from one device, scene and render target. `setup` runs once. `drawFrame(scene, frame)` runs after `Begin`
  for every zero-based frame, including warm-up. `frames` includes the skipped `warmupFrames` prefix, so
  `onFrame(frame, capture)` first receives index `warmupFrames`. Each `Render3DCapture` owns independent
  top-to-bottom RGBA8 bytes and carries the dimensions and actual backend. Readback fences the GPU and
  invokes the callback synchronously. The engine retains no frame collection. TAA history survives between
  frames, and a callback exception stops capture and disposes its resources. Use stable motion keys on moving
  draws for TAA, as in a windowed scene.
- `PixelPostProcessSettings` / `Palette` / `Palettes` - palette quantization, Bayer dither, depth/normal
  edge outline, cel bands, all independently toggleable (the smooth look is the default).
- Anti-aliasing: `PixelPostProcessSettings.Quality.AntiAliasing` (a `RenderQuality` container) is the AA dropdown
  most games ship - `AntiAliasing.Off` / `.Fxaa` / `.Msaa(2|4|8)` / `.Ssaa(factor)` / `.Temporal`. Validate a menu
  choice against the device with `AntiAliasing.ResolveFor(caps)` (selects the largest member of
  `GpuCapabilities.SupportedMsaaSampleCounts` no greater than the request, or falls back to FXAA). Default `Off`,
  so the low-level `RenderScale` / `Supersample` fields still govern.
  SSAA supersamples the whole image (geometry AND shaded interiors, the only one that kills high-frequency terrain
  shimmer) and now downsamples correctly at ANY factor via a mip-filtered blit. FXAA is a cheap one-pass edge
  smoother. MSAA multisamples geometry edges only. `.Msaa(2, postFxaa: true)` keeps the FXAA post filter
  after the multisample resolve without increasing internal resolution. `UsesFxaa` reports both forms,
  and the post-filter choice survives device sample-count clamping. The one-argument MSAA factory keeps
  its existing unfiltered behavior. `RenderQuality` is the extension point for further quality knobs.
  `RenderScale.FixedInternal` (the default) keeps a single bilinear tap on its final downscale for byte-stable
  goldens, which under-samples on a window smaller than the fixed internal target. Opt into the same mip-filtered
  blit machinery there too with `PixelPostProcessSettings.MipFilterFixedInternalDownscale` (default `false`), or
  switch to `RenderScale.MatchViewport` outright. FXAA reads only the current base mip of intermediate post
  targets. The final downscale generates and samples their mip chain after FXAA has finished.
  `.Temporal` renders at a `Post.Temporal.Upscale` preset from `Native` through `UltraPerformance` at or below
  the window, jitters each frame and resolves a stable full-resolution image from history, with a light contrast
  adaptive sharpen (`Post.Temporal.Sharpness`) and a material mip bias (`Post.Temporal.MipBiasOffset`). It is
  single-sample and never combines with MSAA. Moving draws
  pass a `MotionKey` through `RigidInstanceDraw` or `SkinnedInstanceDraw`, camera jumps call `Scene3D.CameraCut()`,
  and `Scene3D.DebugView`, `Scene3D.RequestTemporalCounts()` and `LastTemporalDiagnostics` show what the resolve did.
  Resolve, Fine history, debug, probe and sharpen use the embedded [temporal shaders](../docs/SHADERS.md#temporal-resolve).
  `Post.Temporal.HistoryDetail` defaults to `TemporalHistoryDetail.Fine`. It takes effect on resolving frames within
  the limits below. Set `Post.Temporal.HistoryDetail = TemporalHistoryDetail.Display` to use the display-sized history.
  Fine keeps an extra RGBA16F colour pair at twice the display on each axis. Moving pixels can read its four
  reprojected texels, retain bounded sub-pixel deviations and preserve the resolved mean. Still and distrusted
  pixels use the original display history and replicate the resolved colour. The same fine-grid update copies
  the resolve's children every frame, so the replicated children seed history after a reset. A pixel is still
  when its stored motion is below a 128th of a display pixel. A still surface can store a few least motion
  steps of rounding. With camera-relative rendering in force the most measured is a quarter of that gate at the
  default budget's 2560 by 1440, and it can reach the gate only on a display above about 7,000 pixels a side.
  With the render origin opted out, a still view about 1,000 m or more along a horizontal axis from the world
  origin can store more than the gate at 2560 by
  1440, and nearer in proportion on a larger display. Where it does, the still guarantee does not apply, as
  Display's own reprojection carries the same residual. The measurements are in the
  [resolve design](../docs/design/TEMPORAL-RESOLVE.md#the-still-gate). A still frame runs Display's expressions
  through a different compiled program, so its colour and state are byte for byte Display's wherever the device
  computes the two programs alike.
  The suite asserts that exactly on every hardware device, and on the software rasterizer it follows the rules Display's own program
  pairs keep there: llvmpipe's entry pair rules for colour and the shimmer record.
  Fine has run on Apple Metal hardware and on hosted software rasterizers only.
  Both paths present the resolve directly, before
  distortion, bloom and tonemapping. `Scene3D.TemporalHistoryDetailInEffect` reports the selection
  latched on the frame's first render. Fine requires the temporal resolve, at least six colour attachments,
  a device texture dimension that fits twice the display, and a display pixel count within
  `Post.Temporal.HistoryDetailPixelLimit` (default 3,686,400). A resolving frame uses Display if the device or
  pixel limits refuse Fine. At 3840 by 2160 the resolve uses Display under the default budget. At 2560 by 1440,
  Fine adds 341.02 MiB of mode-specific targets (97 bytes a display pixel): 225 MiB for the pair and 116.02 MiB
  of display-grid scratch. Nonpositive budgets disable Fine and unknown enum values mean Display.
  A change of the latched mode resets history once, reported as `TemporalResetReason.HistoryDetail` unless a
  higher-ranking reason such as a resize applies to the same frame. Later renders and captures leave the pair
  untouched. If creation of the Fine pair or pass fails, the frame resolves with Display.
  `Scene3D.TemporalHistoryDetailFallback` reports why Fine was refused, including `CreationFailed`.
  Fine retries when the display size changes, Display is requested for a frame or the resolve stops for a frame.
  The 2026-11-16 UTC capture on an Apple M2 Max at 1440p measured Fine's validity, resolve and fine-grid store,
  and Display split's prepare and accumulate, at Native and Quality, fully lit and shadowed. It omitted Fine's
  then-separate depth and visibility stores and Display split's visibility copy. Fine's median sums of those
  intervals were about 7.6 to 8.3 ms higher, or 2.9 to 3.5 times Display split's. Sun shadows use the shadowed
  case's checked path. The suite asserts its moving-detail protocols in both modes. Fine takes Display's bounds
  except on the few cells it measures outside them, which carry
  [limits of Fine's own](../docs/design/TEMPORAL-RESOLVE.md#fine-limits-on-the-moving-protocols). Those
  limits are proven on Apple Metal hardware and the hosted software rasterizers only.
  The passes, their measured times and the precision reasons for their structure are in the
  [resolve design](../docs/design/TEMPORAL-RESOLVE.md#cost-capture).
  Lit rigid/skinned, foliage and ground paths export final key-shadow visibility to an R8 attachment. Transparent
  writers preserve it and cutout/dissolve discards expose the receiver below. Depth-qualified current/history
  means use relative tolerance 0.02 and finite reference/sample depths. A stored R8 difference strictly above 0.1
  releases the thin-feature lock and hold without changing accumulated weight or display share. This applies to
  either sign at every preset, independently of the existing colour-based shading release. The threshold is on
  stored values. Under round-to-nearest UNORM conversion, an exact input 0.1 stores as 26/255. A driver that
  truncates stores 25/255 instead, so the exact boundary case differs because release compares stored values.
  No public tuning API is added.
  Certified fully lit current and read-index frames use a separate compiled program without the visibility check.
  R8 storage and copies remain. Shadowed and uncertified frames keep the ordinary check.
  The signal and two R8 histories cost three bytes per internal texel, plus a 16-byte previous-jitter buffer.
  Histories follow colour indices, resets and target generations, copy once per resolving frame, and retire with
  TAA off or scene disposal. Repeated renders retain read history and jitter. Standalone resolves without lit
  input bind a fully lit fallback. Motion plus visibility needs five colour attachments. Below five, the engine
  logs the capability once and keeps bilinear filtering without visibility release on its supported layout.
  See docs/USING-KHAOZENGINE.md for the presets, the edge outline, cost, memory and known limits.
- Shadows: `PixelPostProcessSettings.Quality.Shadows` (a `ShadowSettings`) picks the shadow tier via `Shadows.Mode`
  - `ShadowMode.Off` (default, byte-stable), `ShadowMode.Blob` (soft dark ground blob under each caster), or
  `ShadowMode.ShadowMap` (key-light directional PCF shadow map). For the blob tier the scene submits one request per
  caster per frame with
  `Scene3D.AddShadowBlob(new ShadowBlob(position, groundY, radius, strength, heightAboveGround))` (cleared each
  `Begin`, like the ground-decal queue); the blob is drawn as a dark `Circle` `GroundDecal` through the existing
  depth-reconstructed ground-decal projection, BEFORE the skinned character pass so a caster's own body occludes its
  own blob (ground-receiver-only: terrain and rigid props receive the blob, characters do not - the Y-band never
  repaints a character's legs). Radius follows the caster footprint. Strength fades with height above ground
  (`ShadowSettings.BlobFadeHeight`) so a jumping caster's blob shrinks + lightens.
  - `ShadowSettings.ForDetail(ShadowMapDetail)` creates the full directional shadow-map profiles below. Every profile
    selects `ShadowMode.ShadowMap`.

    | Detail | Per-cascade resolution |
    | --- | ---: |
    | `ShadowMapDetail.Low` | 1024 |
    | `ShadowMapDetail.Default` | 2048 |
    | `ShadowMapDetail.High` | 3072 |

    ```csharp
    ShadowSettings shadows = ShadowSettings.ForDetail(ShadowMapDetail.Default);
    var game = new MyGame(options, shadows);
    ```

  - `ShadowMode.ShadowMap`: a depth-only pass renders the instanced casters (models cast, and splat terrain receives
  only unless `Scene3D.TerrainCastsShadows` is set) into
  a CASCADED ortho light-space depth atlas - `ShadowCascadeCount` cascades (default 3) side by side in one R32F
  texture, each fitted to the bounding sphere of its own slice of the camera's ACTUAL view frustum (frustum-slice CSM,
  not a fixed-radius circle around a focus point, so shadow sharpness no longer depends on where the camera looks and
  there is no gaze-ground-ray jump on a pan), texel-snapped per cascade to kill shimmer. The slices run from the tight
  near cascade (`ShadowNearDistance`) out to `ShadowMaxDistance`. The shared lighting block picks the tightest cascade
  per fragment and samples it with bilinear 3x3 comparison PCF plus slope-scaled bias to shadow the KEY light's diffuse+spec only for BOTH
  models and terrain, cross-fading toward the next cascade inside a `ShadowCascadeBlend` UV border band so a cascade
  hand-off is invisible instead of a visible square seam, and fading the outermost cascade's term to lit at its border
  so the coverage limit is invisible (no hard box, no sliding coverage). Caster visibility for the shadow pass unions
  ALL cascade frustums (a caster camera-culled from the main pass but still inside any cascade still casts its
  shadow). Every drawn mesh casts automatically, unless the draw opts out: `Draw(handle, transform, tint, material,
  castsShadows: false)` (and the dissolve overload's `castsShadows` argument) keeps that instance out of the depth
  pass while it still draws and still RECEIVES shadows - the per-instance policy a consumer sets on dense decorative
  geometry whose hundreds of small cast shadows cost more than they read. A caster carrying a rigid dissolve is drawn
  through a dissolve-aware depth pipeline instead, so its SHADOW erodes with the same world-space noise mask that
  erodes the mesh: a prop fading out at its draw radius no longer casts a fully solid shadow under an almost-invisible
  caster, and across an HLOD crossfade the props' shadow thins out as the merged mesh's thins in rather than both
  casting at full strength. A MASK caster (a mesh loaded with an alpha cutoff and an albedo, such as a leaf card)
  is drawn through an alpha-cutout depth pipeline, so its shadow is its silhouette rather than the solid quad. That
  pipeline culls nothing, so a single-sided card casts whichever face it turns to the sun. Only those spans sample
  the albedo: an opaque caster keeps the depth-only pipeline with no texture sample and no discard. Skinned draws follow the same policy: `DrawSkinned(..., material, castsShadows: false)` (and the
  dissolve overload's `castsShadows` argument) keeps a character out of the depth pass, and a dissolving skinned
  draw sheds its shadow with its body on both skinning paths. Both descriptors default `ShadowOnly` and
  `InvertShadowDissolve` to `false` and `DissolveComplement` to `0f`. `ShadowOnly` suppresses colour and motion
  while retaining key and point shadows. A skinned shadow-only draw without casting is refused before palette
  or queue mutation. `DissolveComplement = 1f` keeps the opposite noise samples in colour and ordinary shadow
  dissolve, including no colour coverage at threshold zero and complementary coverage at threshold one.
  HLOD handoffs use `DissolveComplement` with the individuals' threshold for both colour and shadow. They do not
  use the independent shadow-only inversion. `InvertShadowDissolve` selects the inverted shadow dither, leaving colour
  coverage unchanged. These policies work with CPU and GPU skinning. `DrawShadowOnly(handle, transform)` is the opposite
  of the opt-out: the instance records depth for the key light and never draws in the COLOUR pass, so a view can
  hide geometry from the eye and keep the shadow the world still throws (a tile world's hidden roof), counted by
  `ShadowOnlyInstances` and by neither `DrawnInstances` nor `CulledInstances`. The per-draw ones are inert at
  their defaults (no dissolve, casting on, not shadow-only), a MASK mesh is the only one that takes the cutout
  pipeline, and a frame with none of them is byte-identical to before. `Scene3D.TerrainCastsShadows` (default
  `false`) is the scene-wide policy: leave it
  off and splat terrain stays receive-only as it always was, set it and terrain chunks join the caster list through
  the same per-cascade cull, which is what a SCULPTED world with real hills wants (a 49 m mountain otherwise throws
  no shadow while the trees standing on it do). A degenerate camera makes
  `ComputeShadowCascades()` return `0` and disables shadows for that frame rather than throwing. Knobs on
  `ShadowSettings`: `ShadowCascadeCount` (default `3`, `1..4` via `ResolvedCascadeCount`), `ShadowNearDistance`
  (default `16`, the near cascade's view-depth reach - smaller packs texels onto the near action) and
  `ShadowMaxDistance` (default `130`, the far reach, `ResolvedMaxDistance` clamps it `>= ShadowNearDistance`).
  `ShadowCascadeBlend` (default `0.15`, the cross-cascade blend band width as a UV fraction, `0` restores the hard
  cut). `ShadowMapResolution` (default `2048`, the PER-CASCADE resolution, so the atlas is `ShadowCascadeCount *
  ShadowMapResolution^2 * 4` bytes). Seed `ShadowMapResolution` and `ShadowCascadeCount` through the `ShadowSettings`
  construction seam: `new Render3DSurface(window, shadows)` / `Render3DPreview` /
  `Render3DSnapshot.Capture(..., shadows)` / `GameApp3D` `base(options, shadows)`. To change an existing scene, call
  `Scene3D.RequestShadowMapDetail(ShadowMapDetail)` for the standard Low, Default, and High profiles, or
  `Scene3D.RequestShadowMapLayout(resolution, cascadeCount)` for a custom layout. Requests validate immediately and
  the latest request wins when several arrive before the next `Scene3D.Begin()`. That frame boundary applies the
  request before any command list begins. An unchanged layout allocates nothing. A changed layout builds the
  replacement atlas and every receiver binding as one transaction, then swaps them together without a device drain. If the
  device rejects the replacement, the scene logs one error for that request and keeps the old drawable layout.
  Requests change only the atlas layout. The current shadow mode and the other live shadow settings stay unchanged.
  Direct writes to either committed property still throw. The explicit request methods are the only live resize path.
  Requests follow the rest of `Scene3D` and originate on the scene thread. No cross-thread mutation lock is added.
  A request after disposal throws `ObjectDisposedException`. Disposal clears an unapplied request and frees only
  the current resource graph and queued retirements. A successful swap retires the old atlas and receiver sets
  until the GPU completes the frames that may still read them.
  `ShadowStrength`, and
  the acne biases `ShadowNormalOffset` (default `2.5` texels, the extent-aware normal-offset bias, scaled PER CASCADE
  so far cascades do not acne and near ones do not detach) plus the tiny residual depth biases
  `ShadowConstantBias`/`ShadowSlopeBias` (defaults `0.0004`/`0.0015`). On a device without depth-sample support
  (`GpuCapabilities.SupportsShadowMaps` false) it degrades to `Blob`. The atlas persists across frames, so the pass
  **dirty-skips**: it re-renders only when a shadow-relevant input changed (ANY cascade's fitted matrix, the rigid
  caster set/transforms, dissolve threshold or `DissolveComplement` flag, interior-cut state, the resolution,
  any animated skinned caster present, or the skinned casters the last rendered pass drew having all gone)
  and otherwise reuses the prior atlas,
  so a mostly-static scene stops repainting it every frame. The key-light threshold comparison stays exact,
  and the complement flag is set above `0.5f`, matching the point-light signature and shader. A complement flip
  alone therefore re-renders the atlas, while an otherwise unchanged frame reuses it.
  A skipped pass adds zero shadow draw calls to `LastFrameStats`. Read `Scene3D.ShadowPassSkippedLastFrame`
  for a simple diagnostics signal, or
  `Scene3D.LastShadowPassDiagnostics` (a `ShadowPassDiagnostics`) for the whole last-frame decision: `Rendered` /
  `Skipped` / `HadPrevious`, one bit per dirty reason (`AnySkinnedCaster`, `SkinnedCastersCleared`,
  `ResolutionChanged`, `LightMatrixChanged`,
  `CasterDataChanged`), `SkinnedCasterCount` / `CascadeCount`, and what the pass actually recorded, namely
  `RigidSpanCount(cascade)` / `TotalRigidSpanCount` plus the raw `RigidDrawCalls` / `SkinnedDrawCalls` /
  `TotalDrawCalls`. Same last-frame shape as `PassTimingsMs`, always on and allocation-free, so a game can sample it
  every frame into a telemetry line. The counts are what THIS frame recorded, so a skipped frame reports zero of them
  (the `ShadowCascadeSpanCount` / `ShadowCascadeCasterCount` properties keep reporting the last rendered pass instead).
  - **Underwater key light**. Every lit receiver inside an opted-in water slab queries the shared cluster grid
  once, then selects the lowest surface above it, keeping submission order on ties. Rectangle minima and
  `FloorY` are inclusive, rectangle maxima and the surface are exclusive. The key-shadow lookup moves to the
  refracted surface entry with the receiver's normal offset and slope bias and selects cascades there.
  For receiver `P` at depth `h`, Snell refraction at the still-water surface uses the constant index `1.333`.
  With refracted travel direction `t`, the path is `L = h / cos(theta_water) = h / -t.y` and the entry is
  `E = P - t * L`. Only key diffuse and specular receive `exp(-attenuation * L)`. Attenuation is the resolved
  `AbsorptionPerMetre` for legacy bodies or derived extinction from `WaterColor` and `Clarity` for
  `WaterColumnLight` bodies. Ambient, indirect, fill, point lights, emissive and fog keep their values.
  The surface handles the view path through legacy vertical-depth tint or the opted-in column composite.
  Reducing only the key light lets shadow contrast fade against unchanged ambient.
  Attenuation also applies with shadows disabled, while
  exported key visibility remains exactly one for non-positive shadow strength. Empty water counts skip
  buffer reads, and depth zero meets the dry result. Four jittered depth slices along the refracted segment
  also test submerged casters. Each fetched atlas texel reconstructs its stored caster's height and counts it
  only below the water surface and inside that slice's height band. Reconstruction divides by the squared
  lengths of the cascade basis rows, so horizontal and near-horizontal light rays remain finite. A separate
  light-space depth comparison rejects casters beyond horizontal slice ends. Other slices share fixed
  unbiased world-height boundaries along `E` to `P`. Normal offsets vary with cascade texel size, so applying
  them to internal boundaries can leave a gap through a thin roof at a far-to-near cascade transition.
  Normal offsets and widening affect each tap's reconstruction only. The final limit is the
  receiver's geometric plane on each offset ray, retaining the normal offset and depth bias. Its signed
  comparison needs no division by light elevation or plane slope, so tilted receivers also avoid self-shadow.
  The outer coverage fade applies at the real receiver,
  so virtual slice points near the atlas border do not brighten a covered cave floor. For outward CCW opaque
  meshes with orientation-preserving transforms, the clockwise-front culling pipeline stores the sun-facing
  near side. The glTF loader preserves that winding, so the entry lookup already shadows a straddling box's
  above-water face. The march supplies
  the fully submerged rock and cave-roof shadows on every backend. The atlas retains one caster per texel,
  so a submerged caster behind a nearer above-water caster in the same light texel is invisible to the march.
  Resolving that needs depth layers. Within each slice, shadow displacement error is bounded by its vertical
  depth span times `tan(theta_air) - tan(theta_water)`, apart from atlas quantization and receiver bias.
  The shared per-pixel jitter moves internal boundaries by up to half a slice, without gaps. The widest end
  band is at most `1.5 * h / 4` deep and the final end stays on the biased receiver. TAA resolves the jitter.
  The entry kernel spreads the dry bilinear 3x3 filter's weighted 4x4 footprint, retaining 16 point comparisons
  at every radius before cascade blending. Its radius is
  `min(8, 1 + L * UnderwaterPenumbraPerMetre / texelWorld)` in each lookup cascade.
  Over the first texel of widening, positions and weights morph into a centred, stratified equal-weight pattern.
  Noise-driven rotation and positional jitter grow from zero, preserving the exact dry kernel at zero.
  Entry taps compare the stored caster's height with the original biased dry tap's height on the horizontal
  entry plane, at the actual snapped and clamped texel. The inverse orthographic basis's Y coefficients use
  squared basis lengths as denominators, with no reciprocal of light elevation or unbounded depth gradient
  near horizontal light. Exactly horizontal rays use the downward-light height limit. Equal heights keep the
  ordinary depth comparison, including when a tiny height coefficient underflows. The original bias and
  zero-widening result are preserved, and outer rays cannot pass above shallow casters. The four march rays
  spread with the same radius and keep one comparison per slice. This is one kernel family. Blending separate dry and
  disc kernels would double the cost in shallow water, where most submerged pixels are.
  Submerged fragments add four slice comparisons to that
  entry kernel. Native timing remains a separate measurement.
  - The fit's light-rotation budget comes from `Post.Temporal.ShadowLightHoldTexels` while temporal anti-aliasing
  resolves the frame. Its default `0` follows the sun every frame, removing held shadow steps under the resolve.
  Other AA modes keep `Post.Quality.Shadows.ShadowLightHoldTexels` (default `1`). Both use
  `ShadowLightHoldCasterHeight` (default `12`). A positive budget holds the direction the cascades were last fitted
  from until the sun has turned far enough to drag a worst-case caster's shadow by that many shadow texels.
  Following re-records the atlas whenever the sun moves, including a fully static scene that could otherwise reuse
  it. Set `Post.Temporal.ShadowLightHoldTexels = 1f` to restore that saving under TAA. Fractional holds beat against
  the jitter cycle and are not recommended. The threshold is elevation-corrected
  and recomputed per frame (`budget * (2r/res) * sin^2(e) / h` on the tightest active cascade), because a low sun
  throws shadows far: it is about 43x tighter at a 5 degree dusk than a 35 degree afternoon, and stands down near
  the horizon. That standdown elevation falls out of the same formula rather than being a constant, so it scales as
  `1/sqrt(r)` with cascade 0's camera-derived radius: about 2.6 degrees on a wide outdoor framing where `r` is
  around 60 m. Only the shadow FIT is held, so `Post.LightDirection` still drives diffuse, specular, sky and
  water live, and a caster that moves under a held sun still re-records via `CasterDataChanged`, so no shadow can
  ghost. Zero, negative and NaN budgets disable the hold. The motion-vector debug view and forced temporal
  rendering without the resolve keep the non-temporal budget. The remaining Native jitter-cycle catch-up is a
  [known resolve limit](../docs/design/TEMPORAL-RESOLVE.md#sun-shadow-following).
  - Validate a menu choice with `Shadows.ResolveFor(caps)` and read `.Effective`/`.Degraded`/`.Reason` (same
  `ResolveFor`-clamps-a-request pattern as AA, never throws). With `Off` the blob queue is ignored and the shadow tail
  sits at strength 0 (never tapped), so existing scenes are byte-stable.
  - POINT lights get their own omnidirectional maps out of a second pass, so a lantern stops at a wall instead of
  pooling through it. `Scene3D.AddLight(pos, color, radius, intensity, LightShadow)` carries the request:
  `LightShadow.None` (the default, and what the four-argument overload forwards, so a scene queuing none of the others
  is byte-identical), `LightShadow.Static(key)` for a CACHED map re-rendered only when the light moves, its radius
  changes or the rigid casters inside its radius change, and `LightShadow.Dynamic` for one rebuilt every frame. The
  atlas is one R32Float texture of six face columns and enough rows for the static set plus its dynamic reserve,
  storing LINEAR distance over radius,
  so the receiver picks a cube face analytically and needs no matrices. Nothing is allocated until a frame has carried
  a request, and the allocation and every rebind happen at the FRAME BOUNDARY, so the first frame to ask renders
  unshadowed and the frame after it carries the map. Knobs on `ShadowSettings.PointShadows` (a `PointShadowSettings`):
  `Enabled`, `FaceResolution` (default `256`, `64..1024` via `ResolvedFaceResolution`), `MaxShadowedLights` (default
  `8`, `1..256` via `ResolvedMaxLights`, the configured capacity floor and dynamic-effect budget),
  `MaxStaticRebuildsPerFrame` (default `2`, ordinary base refreshes), `MaxDynamicLightsPerFrame` (default `4`, nearest-eye-first), and the
  radius-normalized `Bias`/`SlopeBias` (defaults `0.01`/`0.02`, clamped
  `0..MaxBias` via `ResolvedBias`/`ResolvedSlopeBias`).
  Every submitted point light reaches a growable shared structured buffer. CPU-built conservative 3D frustum
  clusters select per-fragment indices in the common lighting shader. Perspective depth is logarithmic and
  orthographic depth is linear. An overflowing cluster evaluates the full list, so capacity pressure does not
  remove light. The shader rejects lights outside their radius before shading, and the host no longer picks
  a camera-nearest subset. Keyed static shadows
  reserve rows independently of camera distance. Atlas resolution falls before static capacity when a larger
  set needs space, and an unsupported layout remains visible as an allocation refusal. Dynamic effects cannot
  evict static rows merely because the camera moves closer to them.
  A light placed INSIDE closed geometry, which is every lamp model, is fully shadowed by its own fixture unless
  `LightShadow.NearRadius` clears it: set it past the fixture's farthest part from the flame and short of the nearest
  surface that must still block, through `LightShadow.Static(key, nearRadius)`, `DynamicWithNearRadius(nearRadius)` or
  `WithNearRadius(metres)`, and `0` (the default) is the pass exactly as it was.
  A sphere cannot clear a WALL-MOUNTED fixture, whose parts reach further from the flame than the wall stands, so
  `LightShadow.Static(key, exclusionMin, exclusionMax)` or `WithExclusionBox(min, max)` leaves a world-space box out
  of that light's map instead: pass the fixture's own world bounds and the wall a centimetre outside still casts.
  The edge is SOFT by default (`PointShadowSettings.Filter`, a `PointShadowFilter`): a contact-hardening filter
  whose penumbra is `LightSizeMetres` (default `0.15`) times the receiver to blocker gap over the blocker
  distance, capped at `MaxPenumbraTexels` (default `6`), sampled by direction so it crosses cube faces without a
  seam. `PointShadowFilter.Hard` is the original four-tap edge, unchanged.
  A `Dynamic` light has no identity across frames and its row lives for one frame, so a dynamic light whose map was
  not redrawn on a given frame renders UNSHADOWED for that frame rather than sampling an older one. Stay at or
  under the budget, raise it, or prefer `LightShadow.Static(key)` for anything that does not move.
  `PointShadowSettings.AtlasBytes` estimates the configured base-atlas floor (27 MiB at the defaults).
  `ShadowSettings.ForDetail` seeds the same three profiles (`Low` off, `High` 384 by 12 at about 91 MiB).
  `Scene3D.RequestShadowMapDetail` carries a profile on a
  live scene and `Scene3D.RequestPointShadowSettings` requests a custom one at the next frame boundary.
  `Scene3D.DrawSkinned` and its dissolved variants cast by default through CPU or GPU skinning. Static lights keep
  Static rigid casters (`DrawShadowOnly` included) in cached base rows. Set
  `RigidInstanceDraw.ShadowMobility = ShadowCasterMobility.Dynamic` for moving rigid geometry. It shares the
  current-frame transient atlas with skinned poses and stays outside the cached static signature. Static is the
  constructor and zero default. Motion keys do not select mobility, and unsupported mobility values are refused
  before queue mutation. Key-light and color behavior stay unchanged. Dynamic lights clear and redraw rigid and
  skinned casters together in their selected base row.
  `castsShadows: false` excludes a skinned draw from point work. The transient atlas grows to exact demand at a
  frame boundary, keeps high-water capacity within a compatible base layout, and never exceeds its base row count.
  Receiver hard and soft taps compare the nearer of the base and transient depths. An unassigned transient row
  takes the original base-only sampling path.
  <a id="point-shadow-atlas-refusals"></a>
  `Scene3D.ResolvedPointShadows` reports the live base layout in `Enabled`, `FaceResolution` and `MaxShadowedLights`.
  `BaseAtlasBytes`, `TransientAtlasRows`, `TransientAtlasBytes` and `TotalAtlasBytes` describe the allocated
  colour and depth storage, including any retained transient capacity. `Degraded` and `Reason` report a refusal.
  If growth or a resolution-only change fails, the live layout or the initial white fallback stays bound,
  preserving any cached maps. When the base row count falls, a refused transient allocation leaves the smaller
  base bound with zero transient rows and the white transient default. If the smaller base cannot be built or
  bound, the oversized pair is released once both defaults bind. A change to either requested shape allows a retry.
  On an established layout, a refused increase in scheduled face rows defers writes and keeps cached base maps
  available. A different scheduled row count allows a retry. The scene logs each new refusal once. For a native
  frame-face refusal, the log arrives with the first successfully recorded frame that reports it.
  Disabling clears the face growth refusal at the next frame boundary, even if the frame skips recording.
  The same boundary stops sampling and releases both atlases when the defaults bind. If that bind is refused,
  the textures stay allocated to keep the receiver sets valid. The bind refusal stays latched until a different
  pair is attempted.
  Read `Scene3D.PointShadowedLights`, or `PointShadowedLights`/`PointStaticRebuilds`/
  `PointDynamicRenders`/`PointTransientDemand`/`PointTransientRowsRendered`/
  `PointDynamicSkinnedDrawCalls`/`PointStaticTransientSkinnedDrawCalls`/`PointFaceDrawCalls`/`PointSlotsInUse` on
  `ShadowPassDiagnostics`. `PointStaticRebuilds` counts ordinary budgeted base rebuilds only.
  `PointStaticTransientRigidDrawCalls` reports moving rigid transient face draws.
  `PointRigidFallbackRowsRendered` counts complete current base redraws when a moving rigid caster has no
  transient row. `PointRigidTransitionRowsRendered` counts mandatory pure-base cleanup before split sampling,
  after fallback removal, or when a changed static signature meets current or previous moving rigid demand.
  Both bypass the ordinary static budget, deduplicate with ordinary work, and render each owned base row at
  most once per frame. Existing mandatory rows leave the ordinary allowance available for independent dirty
  rows and new admissions. First admission still spends an ordinary selection, including when it uses fallback.
  Refusal can cost a full scenery redraw, preserving current character and scenery shadows.
  `PointStaticFallbackSkinnedDrawCalls` counts skinned face draws into fallback bases. `PointFaceDrawCalls`
  includes every caster draw in these categories. See [caster layers](../docs/design/POINT-SHADOW-CASTERS.md).
  Point-light MASK alpha testing remains [#1098](https://github.com/APKiwiOrg/KhaozEngine/issues/1098).
  Skinned colour and outline cutouts are available, while key-light skinned cutout remains
  [#1097](https://github.com/APKiwiOrg/KhaozEngine/issues/1097). No draw overload or point-shadow quality
  field was added.
- Frustum culling: `Scene3D.FrustumCulling` (on by default) skips any queued mesh instance whose world-space
  bounding sphere is entirely outside the camera frustum, so off-screen terrain chunks and props cost nothing to
  draw. Pixel-neutral by construction (only provably-offscreen geometry is dropped), so existing renders stay
  byte-stable. Explicit `CastsShadows = false` instances are culled before packing and GPU upload,
  compacting visible instances without changing mesh submission order. Counters include these early rejects.
  Set culling `false` to force everything drawn. The shadow depth pass is never camera-culled (an off-screen
  caster still writes the shadow map, so its shadow lands on-screen). Read the win from `Scene3D.DrawnInstances` /
  `Scene3D.CulledInstances`. Mesh-local bounds (`MeshBounds`, computed once at `LoadMesh`) feed the pure plane math
  `FrustumPlanes.Extract(camera.ViewProjection)` + `IntersectsAabb`/`IntersectsSphere` (headless, allocation-free).
  Skinned draws (`DrawSkinned`) get the same treatment BEFORE they are recorded, so an off-screen character skips
  its skin or palette upload entirely, not just its draw call: a camera-culled draw is kept only if it casts and is
  ALSO inside the active shadow map's own ortho volume (so an off-camera caster still throws an on-screen shadow -
  the shadow pass is never camera-culled, matching the rigid contract). Rest-pose bounds are inflated by a safety
  factor (`Scene3D.SkinnedCullSafetyFactor`) to cover a pose swinging a limb outside the rest silhouette. Read the
  win from `Scene3D.DrawnSkinnedInstances` / `Scene3D.CulledSkinnedInstances`.
- GPU skinning (`Scene3D.UseGpuSkinning`, default ON): the vertex shader blends the bone palette instead of
  the CPU (`SkinningMath.SkinVertex`), so the rest-pose vertex buffer uploads once at load and only the per-draw
  palette + matrices upload each frame - the win at MMO crowd scale. Pixel-parity with the CPU path, same culling +
  shadow pass. Set it `false` for CPU skinning, which stays supported and is flippable per frame. Set 0 binding 0 is
  the shared frame block both stages read, binding 3 the per-draw `{ Model; P }`
  the vertex reads at its dynamic offset, material maps at set 1, and the per-CASTER bone palette at set 2. It was
  one combined buffer with the frame block copied into every draw's slot until issue #604 unfolded it, and it kept
  the palette per draw until issue #407 gave it a buffer of its own that the shadow pass binds too, so a caster's
  bones upload ONCE a frame instead of once per pass per cascade. All three packed buffers upload whole and once. It shipped off while a windowed swapchain corruption on the Veldrid
  Metal backend was open, and that backend was deleted in 18.0.0. The Showcase 3D room's F key flips the path live
  for a windowed A/B. See `docs/USING-KHAOZENGINE.md`.
- Optional pass tracing: `Scene3D.PassObserver` accepts `IRenderPassObserver` from
  `KhaozEngine.Render3D.Diagnostics`. `RenderPassKey(Id, Occurrence)` identifies each logical interval.
  Begin/End callbacks enclose the existing commands, `SkipPass` records inactive or cached work, and
  `FusedMotion` tags motion already written by the geometry MRT draw without a second GPU interval.
  CPU phase callbacks cover grouping, visibility and upload packing, including work before the older timing
  buckets. Null is the production default and adds no allocation, marker, submission, barrier or target bind.
  The observer must preserve rendering state and must not submit or wait. CPU callbacks emit no GPU work.
  The first callback exception invalidates profiling and is exposed by `Scene3D.PassObserverFailure`.
  Recording continues and a successful frame then throws with that failure as its inner exception. An original
  rendering failure propagates unchanged. Attach observers before recording and keep them stable for the frame.
  Attach before `Begin` for scene-boundary work. The failure latch resets there and preserves preparation
  failures through rendering. CPU-only device leaves own scene begin, water geometry setup and bathymetry
  updates without GPU markers. A native scene reports only its scene begin. The complete geometry, shadow,
  water, effect, temporal, post and display registry and occurrence rules are in `docs/USING-KHAOZENGINE.md`.
- Per-pass timing: `Scene3D.EnableTiming` records CPU wall time for shadows, model and terrain, transparents,
  and post processing. Native timings cover each pass's preparation and command recording. Managed timings
  follow the recorder's brackets. Both put blob shadows and their depth resolve in the model group.
  `PassTimingsMs` describes the last successful timed view. Refused or untimed
  views retain it, except on a lost device, where a native scene reads zero. Timing is off by
  default and adds no clock read or allocation when off.
  A timed view that draws water reports the ocean stall from `LastWaterStats.OceanStallMs` as `WaterSyncMs`.
  A dry view reports zero. The native renderer has no ocean sync wait and reports zero.
  Feed the samples into a `KhaozEngine.Diagnostics.PassTimings` meter for the overlay's rolling averages.
  For GPU execution time, use `Render3DSnapshot.CaptureWithGpuTime` or `CaptureSequenceWithGpuTime`. The result includes the scene renderer and nullable `GpuTimeMs`.
- Per-frame draw counters: `Scene3D.LastFrameStats` gives always-on draw, instance, triangle and upload
  totals. Read it after rendering. The [migration guide](../docs/USING-KHAOZENGINE.md#moving-to-the-native-renderer)
  explains the differences between native and managed counts. Add it to a 2D batch's `FrameStats` to
  aggregate both surfaces.
- Background: `PixelPostProcessSettings.Background` (a `BackgroundMode`: `Solid`, `Starfield` (default), `Sky`) is
  the one knob for what fills a pixel no scene geometry drew. It is a derived view over `Starfield`,
  `Sky.Enabled` and `Atmosphere.Enabled`. Either sky flag resolves to `Sky`, ahead of `Starfield` and `Solid`,
  with the physical atmosphere taking precedence over the legacy sky. Selecting `Solid` or `Starfield` disables
  atmosphere. Selecting `Sky` enables the legacy sky without opting into atmosphere.
  The sky and starfield draw fullscreen triangles at the far plane. Their read-only `Equal` depth test selects
  pixels still at the cleared depth and leaves opaque geometry untouched. They write alpha 1 before ground decals.
  The stars then flow through the post chain, including palette dithering, bloom, distortion and HDR tonemapping.
  The internal renderers load the [compiled background programs](../docs/SHADERS.md#engine-programs) during
  scene construction. With `TransparentBackground`, a
  non-`Solid` background always paints alpha 1, so a transparent composite needs
  `Background = BackgroundMode.Solid` set explicitly. `Render3DPreview` already forces `Post.Starfield = false`,
  which resolves to `Solid` through the derived getter.
- Ground decal void fallback: `GroundDecal.VoidFallback` (default `false`) projects a flagged decal
  onto its own horizontal plane wherever its usual depth-reconstructed paint surface is missing,
  instead of truncating at the geometry's edge (a range ring overhanging a floating island's edge
  reads as a complete ring instead of vanishing at the cliff). The decal still CONFORMS to any
  surface that is its ground (inside `YTolerance`/`MaxStep` and near-horizontal). The plane is a
  fallback only for background and for a surface outside that band, and there it paints only where
  a depth comparison says it is genuinely visible, so it paints across a cliff it overhangs but is
  occluded (not x-rayed) by a wall standing on its own ground. `GroundDecal.VoidDim` (default `0`)
  scales alpha on plane-projected pixels only, so they can read as projected rather than as
  standing on ground (0 = no dim, 1 = fully transparent). Default `false` keeps the legacy
  depth-only behavior byte-for-byte, with zero extra draws and no new pipeline bound. See
  `docs/USING-KHAOZENGINE.md`.
- Dynamic-geometry reject (since 14.0.1, automatic): the main ground-decal pass conforms to the
  static world but skips skinned characters, so a decal with a tall Y-band no longer paints onto a
  character standing in it. The model pass tags skinned meshes (CPU- and GPU-skinning) in the normal
  target's alpha and the decal pass discards those pixels. Rigid geometry still receives decals and a
  scene with no skinned geometry is byte-for-byte identical. The early blob-shadow pass is unaffected.
- Molten cracks + edge erosion (since 13.4.0, both opt-in and byte-neutral when unset):
  `DecalFillPattern.MoltenCracks` is an animated Voronoi crack web in decal-local XZ - a near-white
  core at each cell border falling off through a `GroundDecal.AccentColor` glow into the dark
  `FillColor` field between cells. Field alpha rides `FillColor.A` (near-opaque scorch), crack
  alpha rides `AccentColor.A` independently, `FlashAdd` stays the global brightness lift.
  `PatternScale` = cells per world unit, `PatternSpeed` = slow per-cell breathing (drift + heat
  swell, not a scroll), `GroundDecal.PatternParam` = crack width in cell units (0 = 0.22 default).
  Deterministic per position, and `GroundDecalQuality.Reduced` swaps the exact two-pass Voronoi border
  distance for a cheaper single-pass approximation. `GroundDecal.EdgeErosion` (0..1, default 0)
  breaks the analytic silhouette into stable organic fingers for every shape and pattern (value
  noise thresholded against a margin rising toward the edge, biting inward up to ~35% of the
  shape's half-thickness), then `FeatherWidth` feathers the survivors. See
  `docs/USING-KHAOZENGINE.md`.
- Legacy palette sky: `PixelPostProcessSettings.Sky` (a `SkySettings`, **default off**) draws an opt-in procedural
  sky behind all geometry, a vertical `HorizonColor`->`ZenithColor` gradient plus an optional sun disc and halo (`SunColor`,
  `SunRadius`, `HaloStrength`, `HaloFalloff`). Rendered as a far-plane background pass into the lit colour + read-only
  scene depth, so it fills only where no mesh drew, never touches the MRT normal/depth the outline pass reads, and
  costs nothing when off (`Sky.Enabled == false` and atmosphere off, existing scenes byte-stable).
  The sun direction **defaults to the key light** (`Post.LightDirection`) so sky and lighting agree
  (sun opposite the shadows). Override with
  `Sky.SunDirectionOverride`. `Sky.Horizon` (a `SkyHorizon`, default `Screen`) chooses where the horizon is: `World`
  anchors the gradient to the world horizon and paints `Sky.GroundColor` below it (blend depth
  `Sky.HorizonSoftness`), so a finite world runs on to the horizon and the sun disc sets through that line. It needs
  a perspective camera and `SunAnchor.World`, and the water's reflected sky follows it. `Sky.ExtraDiscs` (a list of
  `SkyDisc`, up to `SkySettings.MaxDiscs` = 8 with the primary) adds further bodies, each with its own direction,
  colour and shape, drawn in order and reflected by the water. `Sky.Anchor` (a `SunAnchor`, default `SunAnchor.World`) chooses how the disc is placed:
  `World` anchors it to the world-space sun direction via a true point-at-infinity projection through the camera (the
  disc stays fixed over the world direction the sun lies in as the camera orbits, and is hidden when the sun is behind
  the camera - correct for the perspective `FollowCamera3D`/`FlyCamera3D`. It degenerates under the orthographic
  `IsoCamera3D`, where a directional sun has no finite screen position, so pick `StylizedBackdrop` there).
  `StylizedBackdrop` keeps the legacy
  camera-relative placement (view-space right/up read as screen NDC, visible above the view horizon), which works
  under both cameras and is the pick for the iso look. The pure math is `SkyMath` (gradient + sun falloff +
  `ProjectSunToNdc`, which dispatches on the anchor to `ProjectSunWorldToNdc` / `ProjectSunStylizedToNdc`).
- `SunCycle` - a pure day/night mapping from a caller-supplied normalized time of day to the sky and lighting
  above. The palette and disc-slot descriptions here apply with atmosphere off.
  `SunCycle.Evaluate(timeOfDay, SunCycleSettings)` walks a latitude/declination/heading sun arc and
  returns a `SunCycleState` blended between `SunCycleSettings.DayPalette`/`DuskPalette`/`NightPalette`
  (three `SunCyclePalette` anchors) keyed on sun elevation, not time, so the same settings work at any
  latitude or day length. `SunCycle.Apply(state, scene.Post)` writes it onto `Post.LightDirection`/
  `LightColor`/`AmbientColor`/`FillLightColor` and `Post.Sky.HorizonColor`/`ZenithColor`/`SunColor`/
  `SunEnabled`/`GroundColor`, plus `Post.Sky.SunDirectionOverride`. `SunCycleSettings.DiscSetElevationDegrees`
  (default 0) keeps the disc alive that far below the horizon so it can set through a `SkyHorizon.World` sky.
  The night key follows `SunCycleSettings.NightKey`
  (`NightKeyMode`, default `AntiSolarMoon`): `AntiSolarMoon` is the historical virtual moon opposite the sun,
  dipping to zero across the crossing so the direction flip is invisible; `None` is a keyless night (black key,
  the sun's true direction held); `Moon` is a real decoupled moon body (own `MoonHourOffset`/`MoonDeclinationDegrees`/
  `MoonKeyColor`/`MoonDiscColor`/`MoonHorizonKeyDipDegrees`) that owns the key + single disc slot while it is up,
  with an independent disc color so a decorative moon can cast a black key. The moon keeps its own visibility and
  horizon dip, then takes the minimum of that dip and the solar-horizon handover envelope. Source changes therefore
  pass through black for unequal days and offsets without squaring coincident equatorial fades. A zero solar dip
  keeps the 0.001-degree numerical floor, making the transition effectively instantaneous outside the exact black
  crossing. `SunCycleState` exposes `MoonElevationDegrees`/`MoonDirection`/
  `ActiveSource` (`KeyLightSource`)/`DiscDirectionOverride`. The night ambient floor stays above black so scenes
  remain playable. The engine owns no clock: feed it your own game time (an MMO replicates it from the server)
  each frame.

  ```csharp
  var cycle = new SunCycleSettings();
  scene.Post.Sky.Enabled = true;
  // each frame, timeOfDay in [0,1) comes from YOUR game clock:
  SunCycle.Apply(SunCycle.Evaluate(timeOfDay, cycle), scene.Post);
  ```
- Directional indirect diffuse (21.13.0): the public field `PixelPostProcessSettings.IndirectDiffuse` defaults to
  `IndirectDiffuseMode.Uniform`, preserving flat `AmbientColor`, directional fill and existing pixels. Set it to
  `Directional` to evaluate the public `AmbientIrradiance` field at each surface normal in the six lit model and
  terrain fragments. The field defaults to `IrradianceSH.Zero` (`default`). `IrradianceSH` holds nine pre-convolved
  RGB coefficients in a Y-up real L2 basis. `Evaluate(Vector3 unitNormal)` returns irradiance in ambient units,
  clamped to zero per channel, without another `1/pi`. `Uniform(Vector3 irradiance)` builds an isotropic value,
  and `SkyAndGround(Vector3 skyIrradiance, Vector3 groundIrradiance)` takes upward and downward hemisphere
  irradiance. Its span constructor requires nine coefficients, `Coefficient(index)` reads indices 0 to 8,
  `Scale(Vector3 rgb)` scales channels and `+` adds coefficients. Without the atmosphere, `SunCycle.Apply`
  clears the field to `Zero` with its palette ambient and fill writes. Set custom `AmbientIrradiance` after
  `SunCycle.Apply`. An unset or `Zero` value falls back to `Uniform` of `AmbientColor` RGB. Fill remains independent,
  so zero `FillLightColor` RGB if your ground hemisphere already represents it. Water, particles, decals,
  billboards, outlines and silhouettes are unchanged.
- Physical atmosphere: `PixelPostProcessSettings.Atmosphere` (`AtmosphereSettings`, **opt-in, default off**)
  replaces the palette sky with Hillaire 2020 scattering, derives key and indirect lighting on the CPU,
  reflects the same sky in water and applies analytic height fog to terrain, models and effects.
  `AtmosphereSettings.Earth()` returns the default preset, also disabled. Use the camera-aware returning overload:

  ```csharp
  var cycle = new SunCycleSettings { NightKey = NightKeyMode.Moon };
  scene.Post.Atmosphere.Enabled = true;
  SunCycleState state = SunCycle.Apply(
      SunCycle.Evaluate(timeOfDay, cycle), scene.Post, scene.ActiveCamera.Eye);
  scene.Post.Water.HorizonColor = state.HorizonColor;
  ```

  `SunCycle.Apply(in SunCycleState, PixelPostProcessSettings, Vector3 cameraWorldPosition) -> SunCycleState`
  uses absolute camera Y for lighting and returns the physical horizon colour. The void overload remains and
  evaluates at world height zero. Both require an evaluated state in physical mode, throwing
  `InvalidOperationException` for a manually constructed one. Palette colours, `MoonKeyColor` and `MoonDiscColor`
  are ignored. The primary disc remains the true sun and the moon uses an extra disc. `Moon` keeps its independent
  track, `AntiSolarMoon` supplies an opposite-sun source, and `None` disables moon illumination.

  Earth defaults are planet radius 6360 km, atmosphere height 100 km, Rayleigh scattering
  `(0.005802, 0.013558, 0.0331)` per km with an 8 km scale height, Mie scattering/extinction
  `0.003996`/`0.004440` per km with a 1.2 km scale height and anisotropy 0.8, ozone absorption
  `(0.000650, 0.001881, 0.000085)` per km in a tent centred at 25 km with width 30 km, and ground albedo 0.3.
  Calibrated `SunIlluminance = 2.7` keeps noon blue, `MoonIlluminanceFraction = 0.04` keeps the moon visible,
  `NightAmbientFloor = 0.05` keeps receivers readable, `NightSkyFloor = 0.09` keeps moonless sky above black,
  and `NightTint = (0.45, 0.65, 1)` keeps night dark blue at the existing fixed exposure. Eye adaptation is
  [#1365](https://github.com/APKiwiOrg/KhaozEngine/issues/1365).

  Day and dusk tints default to white. The blended tint applies once to sky, fog and lighting. The floors always
  carry night hue, including at twilight, with per-channel `max(S * pi * L * Tint, NightSkyFloor * NightTint)`
  for sky and `max(S * E * AmbientScale * Tint, NightAmbientFloor * NightTint)` for ambient. `L` and `E` include
  sun and moon, with `E` the upward sky irradiance. Ambient and fill scales default to 1 and affect lighting only.
  In `Uniform`, ambient and directional fill retain their existing behavior. In `Directional`, `SunCycle.Apply`
  and scene recording write `AmbientIrradiance` and zero `FillLightColor` RGB because ground bounce is already
  in the SH. `AmbientColor` and the returned `SunCycleState` retain their original values. The sky follows both
  source azimuths with `AmbientScale`, the ground uses `FillScale` and both receive the frame tint.
  `Evaluate(up)` equals `AtmosphereLighting.Ambient`, including its floor, and `Evaluate(down)` equals
  `max(Fill, NightAmbientFloor * NightTint)` at every elevation within floating-point precision. Each pole's
  floor shortfall is added as its own hemisphere without raising the other pole. Switching back to `Uniform`
  restores fill and clears the SH. Directional indirect light does not yet include interior occlusion.
  `WorldUnitsPerKilometre = 1000` maps absolute Y = 0 to the planet surface. Lighting interpolates physical
  altitude across eight cached quadratic slices. `AerialDistanceScale = 20` compresses fog distance and endpoint
  heights together, without changing sky or lighting altitude. Zero disables fog. `AerialOnsetDistance = 0`
  keeps the linear distance, and a positive onset `s` uses `d * d / (d + s)` so near geometry stays clear while
  distant fog loses at most `s`. `HazeDensityPerKm = 0` defaults to no extra mist, with
  `HazeScaleHeightKm = 0.25`. Downward fog rescales the horizon sky sample to the view's true scattering angle,
  so a low sun's aureole stays on horizontal rays. Physical sky follows world view rays regardless of
  `SkyHorizon`. The [compiled atmosphere passes](../docs/SHADERS.md#atmosphere-and-backgrounds) draw
  half-float transmittance (256 by 64), multi-scattering (32 by 32) and sky-view (192 by 108) LUTs.
  Sky view rebuilds each enabled frame with separate horizon endpoints for sky and ground.

  `AerialShadowSamples = 8` estimates the key light's visibility along lit model, terrain, tile-ground and
  foliage fog segments with point taps of the key shadow atlas. Valid values are 0 through 16, with 0 disabling
  this correction. Taps have equal in-scatter weight under a uniform-density grey approximation and follow the
  aerial onset. Occlusion scales only the selected sun or moon's direct in-scatter at the view's eased true
  angle. The other body, multiple scattering and the night floor remain. Fully lit segments are byte-identical
  to disabled fog shadows. Taps outside cascade coverage count as lit. Decals, effects, water and water columns
  retain their unoccluded fog colour.

  `AtmosphereModel` is GPU-free. `CreateFrame` consumes a `SunCycle.Evaluate` state and returns `AtmosphereFrame`,
  with body directions, moon fraction, tint and key visibility. `EvaluateLighting(heightKm, frame)` returns
  `AtmosphereLighting` with `Key`, `Ambient`, `Fill`, `Horizon` and untinted source transmittances.
  `EvaluateIrradiance(float cameraHeightKm, in AtmosphereFrame frame)` returns directional `IrradianceSH`.
  Its separate table builds lazily in about 250 ms in the measured Earth fixture and rebuilds on physical
  settings changes. Warm frame evaluation allocates nothing. `SkyValue`
  supplies controlled sky values, while `SkyRadiance` exposes unit-source radiance. The model snapshots settings,
  so call `UpdateSettings` after edits. `AtmosphereFog` is the CPU height-fog oracle, exposing transmission and
  composition with alpha-aware and additive handling. CPU fog samples sky-view texels directly at the same UV
  as GPU fog, with bilinear filtering and periodic azimuth. Sky texel membership prevents a rounded tangent
  from entering the ground branch. Fog samples only the sky hemisphere. Its final sky texel
  eases into the geometric-horizon colour with zero slope, without changing the sky or reflection LUT
  mapping. Below the horizon the phase ratio eases in from one with zero slope as well. Additive effects
  attenuate without adding fog glow. The `Shade` overload with `keyVisibility` accepts a finite value from
  0 through 1 and mirrors the key-only correction before the night floor. Existing calls retain full visibility.

  Fog beyond key-shadow coverage and fog on water and effects can still be too bright in deep valleys under
  a low sun. The aerial perspective volume remains
  [#1364](https://github.com/APKiwiOrg/KhaozEngine/issues/1364). Diffuse sky light reflected off the transport's
  ground boundary and its feedback into multi-scattering are omitted. Scene receivers get sky ambient and
  directional fill in `Uniform`, or directional sky irradiance and a ground hemisphere in `Directional`.
  Clouds, cloud shadows and stars under atmosphere remain phases 2 to 4 (#1367, #1368, #1369).
  The one-shot completed-frame timing was inconclusive, with an on-minus-off delta of -3.752200 ms.
  It does not establish the 0.3 ms target. See the [consumer guide](../docs/USING-KHAOZENGINE.md) for controls
  and [phase 1 evidence](../docs/design/PHYSICAL-ATMOSPHERE-PHASE-1-EVIDENCE.md) for calibration, timing and
  pending hosted validation.
- `EnvironmentPresets` + `EnvironmentPresetKind` (17.6.0) - ready-made legacy sky and lighting bundles for a
  look dropdown. `EnvironmentPresets.Apply(kind, scene.Post)` writes one coherent group of fields for
  `Day`/`Sunset`/`Night`/`Starfield`: the sky palette (`Sky.HorizonColor`/`ZenithColor`/`SunColor`/`SunEnabled`),
  the background mode (`Sky.Enabled` + `Starfield` + `BackgroundColor`), and the five lighting fields
  (`LightDirection`, `LightColor`, `AmbientColor`, `FillLightDirection`, `FillLightColor`). `Starfield` pulls the
  sky palette DOWN to its near-black background on purpose, because water reflects `Sky.HorizonColor`/`ZenithColor`
  whether or not the sky pass is on (see Water below), so leaving the palette at its bright defaults paints a
  jagged bright horizon into water against a black background. Distinct from `SunCycle`: these are fixed snapshots
  for a menu, `SunCycle` is a continuous arc off a caller-owned clock, and the two are not meant to be mixed on the
  same scene. `EnvironmentPresets.SunLightDirection(azimuthDegrees, elevationDegrees)` is the sun-angle helper a
  slider pair drives: it returns the key light's normalized TRAVEL direction (so an elevation above the horizon
  gives a downward-pointing vector) in the same Y-up, north = `-Z`, east = `+X` convention
  `SunCycle.SolarDirection` uses, and matches `SkySettings.ResolveSunDirection`'s sign convention exactly, so the
  sun disc, the key light and the water glint all move together off one pair of angles. `Apply` throws
  `ArgumentNullException` on a null `post` and `ArgumentOutOfRangeException` on an undefined kind.
- Bloom: `PixelPostProcessSettings.Bloom` (a `BloomSettings`, **default off**) is an opt-in threshold +
  separable-blur bloom - beams, emissive materials, and bright billboards read as a glow instead of flat. A
  bright-pass thresholds the lit colour (soft smoothstep knee, `Threshold`/`Knee`) into a HALF-resolution target,
  blurs it separably (horizontal then vertical, `Radius` taps per side, gaussian weights via `BloomMath`), and adds
  it back onto the full-resolution image at `Intensity` strength. In HDR mode (the default) it runs FIRST, on the
  float16 scene BEFORE the tonemap (hot cores over 1.0 halo then desaturate through the filmic curve). In legacy
  mode it runs AFTER palette quantize + the edge outline (so the glow composites on top of, and is never itself
  posterized/outlined by, the stylized chain) and BEFORE FXAA. Costs nothing when off (`Bloom.Enabled == false`, no
  extra passes, no half-res targets allocated, existing scenes byte-stable), the half-res pair is lazily allocated
  the first frame it is enabled and freed the frame it is disabled, re-derived from the CURRENT internal target size
  on every resize (works under both `RenderScale.FixedInternal` and `.MatchViewport`). Respects
  `TransparentBackground` (the composite pass preserves the source alpha unchanged, so bloom never resurrects an
  alpha-0 background pixel into an opaque one). HDR-aware threshold: in HDR mode the target is float16
  (`R16G16B16A16Float`) and the bright-pass reads the PRE-tonemap scene, so `Threshold` sees luma over 1.0 (set it at
  or above 1.0 to bloom only genuinely over-range content). In legacy mode the target is `R8G8B8A8UNorm` with no
  over-1.0 headroom, so it thresholds the already-clamped-to-[0,1] colour (lower `Threshold` for a softer cutoff).
  Headless tests cover `BloomMath` for half-resolution sizing, the bright-pass knee curve and Gaussian
  weights for the [bundled bloom passes](../docs/SHADERS.md#engine-programs).
- **Contact ambient occlusion.** Set `scene.Post.AmbientOcclusion.Enabled = true`. The starting
  radius is `RadiusMeters = 1.05f` and `Strength = 0.5f` caps the local loss at half of the
  opaque indirect diffuse light. It uses device depth and geometric normals at internal resolution,
  so an occluder must be visible in the frame. Direct and emissive lighting and fog in-scatter keep
  their contribution. The [bundled AO passes](../docs/RENDER-PIPELINE.md#opaque-ambient-occlusion)
  compute loss at half resolution and apply it before Native TAA resolves the shaded opaque scene.
  AO requires HDR, a single-sample scene target and a spare MRT attachment. Read
  `scene.EffectiveAmbientOcclusion`, `AmbientOcclusionFailure` and `AmbientOcclusionTextureBytes`
  for the effective path, resource failure and texture payload. A refused request is held until the
  internal size or the attachment count changes or the request is switched off. Off by default.
- **Display colour grade.** Set `scene.Post.ColorGrade.Look = new ColorGradeLut(samples)` and
  optionally set `Strength` from 0 to 1. Supply 32 cubed normalized display RGB samples
  (`Vector3`), with red changing fastest, then green, then blue. The renderer trilinearly samples
  the cube after the HDR operator and blends in display RGB before palette quantization. It preserves
  alpha and passes the same output to everything after the blit, including GUI. A null or identity
  look, zero strength or disabled HDR bypasses the lookup. `scene.ColorGradeFailure` reports a
  failed GPU resource request. See [the consumer example](../docs/USING-KHAOZENGINE.md#ambient-occlusion-and-colour-grading).
- HDR + filmic tonemap: `PixelPostProcessSettings.Hdr` (an `HdrSettings`, **on by default**) renders the internal
  colour chain at float16 (`R16G16B16A16Float`) so shading carries values above 1.0, blooms the over-range
  highlights BEFORE tonemapping, then maps the float scene back to LDR with a filmic `TonemapOperator` (`AcesFilmic`
  default, `Reinhard`/`Clamp` alternates) modulated by `Exposure`. Hot cores desaturate toward white and roll off
  instead of hard-clipping at the UNorm boundary, so every glowing feature (emissive, beams, particles, sky, water
  glints, telegraphs) reads hotter at once. Authored via unclamped `Color` (a `new Color(4f, 2f, 1f)` emissive
  carries four units of energy), no new per-material field. The retro passes (palette quantize, pixelation) and FXAA
  run AFTER the tonemap, so a per-game retro look survives on top of HDR. Default behaviour changed: every consumer's
  render shifts on repin. `Hdr.Enabled = false` restores the exact legacy UNorm chain and pass order BYTE-IDENTICAL
  to the pre-HDR output (golden-proven via `scene3d_hdr_off`). Formats: only the colour targets flip, the
  encoded-normal/linear-depth MRTs, the swapchain, and everything post-blit stay LDR.
  `Hdr.ChromaPreservation` (`0..1`, default `0.75`) controls how much highlight colour survives the roll-off: `0`
  applies the operator per channel (the historical look, hot cores desaturate toward white), `1` maps luminance only
  and rescales RGB so hue is fully preserved (a coloured glow stays chromatic into its core), in between blends. The
  `0.75` default is the user-approved balance from the look-evidence ladder review: saturated preset colours stay
  legible against the filmic roll-off while the hottest cores still read as hot. At `1`, a luminance-mapped vector
  past the display ceiling is uniformly scaled down until its largest channel is 1. This preserves exposed linear
  RGB ratios while allowing some luminance reduction near the gamut boundary. At `0` the tonemap short-circuits to the exact per-channel expression, byte-identical to the pre-chroma
  output. `Internal.TonemapMath` mirrors the [bundled tonemap](../docs/SHADERS.md#engine-programs) for headless use.
- Water: `Scene3D.DrawWater(in WaterPlane)` (a per-frame request: centre XZ + surface height + XZ half-extents) plus
  `PixelPostProcessSettings.Water` (a `WaterSettings`, **default no request queued = no pass, no cost**) draws an
  opt-in stylized ocean surface. `WaterSettings.WaveSource` picks where the DISPLACEMENT, NORMAL and WHITECAPS come
  from - `WaterWaveSource.Procedural` (the default, everything below) or `WaterWaveSource.FftOcean` - and the
  shading stack is identical either way. Five layers of the procedural path, each independently reachable at zero so
  the previous release's look stays one knob away:
  - **Gerstner swell** (`SwellAmplitude`/`SwellWavelength`/`SwellDirectionDegrees`/`SwellSpreadDegrees`/
    `SwellSteepness`/`SwellSpeed`/`SwellSeed`/`SwellComponents`): a stack of up to eight trochoidal components
    displacing the surface grid in the VERTEX stage, so crests pinch and the surface has a real silhouette. The
    whole stack is generated from those wind scalars, on the CPU (`Internal.GerstnerWaves`) and in the shader,
    rather than uploaded per component. The swell's NORMAL is evaluated per pixel at the fragment's still-water
    position rather than interpolated from the grid, so a coarse grid (a clipmap's outer rings, the far cells of a
    large camera-focused plane) cannot shade it as flat triangle facets (#381). The whitecap fold is evaluated the
    same way, so those grids no longer draw whitecaps as triangles (#1100). The grid is a fixed 97x97 vertex budget
    concentrated toward the camera by `GridFocusBias`
    (1 = uniform), since a consumer plane can be 1200 units across.
  - **Analytic sky reflection** (`SkyReflectionStrength`/`SkyReflectionSunStrength`): the fresnel term blends
    toward the sky evaluated along the reflected view ray. With atmosphere off, `Internal.SkyMath.ShadeDirection`
    uses `PixelPostProcessSettings.Sky`'s gradient and sun even when the legacy sky pass is disabled. With atmosphere
    enabled, water samples the same physical sky-view LUT as the background, mirrored by `AtmosphereModel` on the
    CPU. Feed the returning camera-aware `SunCycle.Apply` horizon to `Post.Water.HorizonColor`.
    `SkyReflectionStrength = 0` restores that flat horizon colour.
  - **GGX sun glint** (`GlintStrength`/`GlintRoughness`/`GlintDistantRoughness`): a peak-normalized GGX lobe held
    at or above a roughness floor that widens toward `GlintDistantRoughness` wherever the surface is under-sampled,
    by camera distance over `DetailFadeDistance` OR by the pixel's world footprint against the ripple wavelength,
    whichever is worse. The floor sits under the variance transfer below rather than adding to it, so the ripple
    detail both respond to is counted once (#308). `GlintRoughness = 0` selects the legacy Blinn-Phong lobe on
    `GlintExponent`.
  - **Legacy depth grading** (`WaterColumnLight` disabled, `AbsorptionPerMetre` over
    `DeepColor`/`ShallowColor`): per-channel Beer-Lambert
    transmittance, so the ramp bends through green-teal rather than running straight between two colours. All-zero
    coefficients restore the two-stop smoothstep over `ShallowDepth`. For bodies without `WaterColumnLight`,
    the same resolved coefficients drive underwater sunlight, where all-zero absorption means no attenuation.
  - **Foam** (`FoamColor`/`FoamStrength`/`FoamCrestCoverage`/`FoamShoreWidth`/`FoamPatternScale`): procedural, no
    texture assets. Whitecaps from the determinant of the swell's horizontal Jacobian (steepness-normalized, so
    coverage means the same at any steepness) and a shoreline band from the plane's depth source, both broken up by
    a scrolling pattern thresholded into graphic lobes. The fold eases toward 73% of itself as the pixel footprint
    on the still-water plane grows, which keeps distant whitecap coverage where the old per-vertex fold left it
    rather than whitening the horizon to the near field's density.

  Underwater sunlight opts in per water body through `UnderwaterSunlight`, `WaterColumnLight` or
  `UnderwaterCaustics` with positive strength and effective procedural waves (all scene defaults `false`).
  The latter two imply sunlight without changing the `UnderwaterSunlight`
  setting. A column body's sunlight uses extinction derived from its resolved `WaterColor` and `Clarity`,
  with mean extinction `3 / Clarity`, instead of legacy `AbsorptionPerMetre`.
  `UnderwaterPenumbraPerMetre` defaults to `0.03` metres of extra penumbra radius per metre of in-water path.
  The value must be finite and non-negative. The penumbra rate is an art control for sun size and surface-slope
  scatter. It is available on any plane, procedural or FFT, bound or unbound.
  A frame with no opted-in water renders exactly as before. The water refractive index is the fixed constant `1.333`,
  not a setting. Refraction uses the body's still-water plane, without wave-displaced normals, and models only
  that body's light path. The surface entry can lie beyond the rectangle, where the bank can shadow it.
  How submerged receivers are lit is described under key shadows.

  Caustic authoring uses `UnderwaterCaustics` (scene default `false`) and `CausticStrength` (default `1`).
  Their nullable `WaterLook` fields inherit the scene, and an explicit `false` opts a body out.
  Strength is a dimensionless multiplier of refracted focus offsets from the still-water ray, with `1`
  representing physical focusing. Frame preparation checks that resolved strength is finite and non-negative
  only when a procedural body opts in, throwing `ArgumentException` with `ParamName` equal to `CausticStrength`.
  FFT bodies ignore the opt-in and strength. FFT and disabled bodies leave strength unvalidated.
  A participating body draws into a 64 m window that follows where the view meets the water, and lit receivers
  under it read moving bands from the caustic map. `scene.WaterCausticDiagnostics` reports `OptedInPlanes`,
  `DrawnPlanes`, `FftPlanes`, `OverflowPlanes` and `Layers` for the latest rendered frame. A frame with no participating
  body runs no pass and creates no atlas. Known limits: FFT bodies have no caustics, four map layers (a body past them
  renders without caustics and is counted), the window's outer 4 m fades the term to 1 and receivers outside it read
  1, and bodies sharing a layer can exchange light across a gap narrower than its deflection. The pipeline is in
  [Water caustics](../docs/RENDER-PIPELINE.md#water-caustics).

  Water-column authoring uses `WaterColumnLight` (scene default `false`), `WaterColor` (linear RGB, neutral
  default `(0.10, 0.13, 0.10, 1)`, alpha ignored) and `Clarity` (neutral default `2` metres of vertical depth
  for about 5% bed visibility when seen straight down). These are authoring defaults, not tuned river values.
  Their nullable `WaterLook` fields inherit the scene, a value overrides it and an explicit `false` opts out.
  `DrawWater` validates the resolved values before enqueue only when the column is enabled. Clarity must be
  finite and at least 0.001 metres, and each RGB channel must be finite and in [0, 1]. Rejections throw
  `ArgumentException` naming `Clarity` or `WaterColor`. Disabled columns leave those inputs unused and
  unvalidated. The column path bypasses `AbsorptionPerMetre`, `ShallowColor`, `DeepColor`, `ShallowDepth` and
  `Opacity`, while shore fade and foam retain their settings. These fields resolve and validate at admission
  and supply underwater sunlight's extinction. Enabled planes also shadow glint and the sun-lit foam term
  through the scene's cascades, leaving foam's ambient term unshadowed. Disabled planes keep the original
  surface shading. Enabled columns apply view-path extinction, four shadowed sun samples, analytic unshadowed
  ambient single scattering and an H-function multiple-scattering estimate that dims with mean sun visibility.
  The refracted view path works with perspective and orthographic cameras. It uses the original pixel's pre-water
  colour, with no bent image lookup. The copy includes everything before water, so farther water seen through
  another column surface is omitted. Wholly submerged casters shadow the bed but not the column.
  Foam coverage includes `FoamColor.a`. Shore fade mixes toward the copy, and enabled output has alpha 1.
  Fog applies to water's own radiance without fogging the copied bed twice. Temporal sample noise advances only
  on the render that resolves temporal anti-aliasing. See [the pipeline](../docs/RENDER-PIPELINE.md#water-column-composite)
  for the displaced-surface integral, finite-depth approximation and shadow budget.
  The viewport form prepares the colour source inside its one `device.water.prepare` root, before the water
  sets that bind it. The no-argument form prepares it at render after final sizing and opens no device phase.
  Render repeats the preparation without a phase, which does device work only when late-bound targets changed.
  Bounded native surfaces participate in the same column-light validation, colour copy and temporal noise phase.

  `TileWaterLooks.River` supplies the owner-selected linear RGB `(0.28, 0.30, 0.18)` and `Clarity = 1.5f`,
  with `WaterColumnLight` left null. See [the TileWorld reference](../KhaozEngine.TileWorld.Render3D/README.md)
  for preset ownership and explicit opt-in. The remaining bent-view design is
  Landing 2 in the `water-optics` program design. Release waits for the owner's measured-cost ruling
  recorded in the `water-optics` program in the owner's program store.

  <a id="water-column-coefficients"></a>
  **Water column coefficients.** For authored linear RGB `c`, the CPU derives
  `w_rgb = 1 + 0.5*(mean(c)-c_rgb)` and `sigma_t_rgb = (3/Clarity)*w_rgb` in inverse metres.
  The weights stay positive and sum to three. Thus `mean(sigma_t_rgb) = 3/Clarity`, and mean-extinction
  transmission at the clarity depth is `exp(-3) = 0.04978707`, about 5%. The RGB channels can differ.
  For albedo `a` in [0, 1], `sigma_s = a*sigma_t_rgb` and `sigma_a = sigma_t_rgb-sigma_s`, conserving
  energy per channel. Darker authored channels have greater extinction.

  Albedo independently inverts the deep reference function `F(a) = a*H(a,1)^2/4` through 32
  double-precision bisections, with `H(a,mu) = (1+2*mu)/(1+2*mu*sqrt(1-a))`. The reference is a
  straight-down view, zero Fresnel, unit white `LightColor` at zenith and unit white `AmbientColor`.
  Engine irradiance is pi times `LightColor`, and ambient is sky radiance, so each reference source's
  single scattering is `a/8`. `F(0) = 0` and `F(1) = 2.25` make every authored channel reachable without
  a colour cap. The fill light does not reach the column. The Hapke H-function estimates multiple
  scattering in a homogeneous semi-infinite medium, omitting opposition and particulate-packing terms.
  Sky is one unshadowed effective zenith source. This is an analytic estimate, not an exact transport
  solution. The `Clarity >= 0.001` m admission domain keeps shader intermediates finite in float.

  On top of that the ripple normal field is a generated SLOPE SPECTRUM (14.26.0): `RippleComponents` cosines with
  golden-angle headings (no two parallel, no dominant ribbon direction) laddering by `RippleLacunarity` over about
  five octaves, amplitudes renormalized to a fixed slope variance so `NormalStrength` keeps its meaning, sampled at
  a domain-warped position (`WaveWarpStrength`). Each component is band-limited out of the normal once it falls
  below `FootprintSamples` pixel footprints, and the removed slope variance is transferred into the GGX lobe
  (`VarianceToRoughness`, Toksvig-style, widening `GlintRoughness` up to or past the glint's floor) so distant water
  becomes a rougher surface rather than stripes or glass, and
  the swell's shading contrast fades on the same measure. `DetailFadeDistance`/`DistantDetailScale` remain as an
  artistic extra layered on top. Plus the
  depth-driven shore fade (`ShoreFadeDistance`) and, for legacy columns, `Opacity`.
  **No bent image lookup, no screen-space reflections, no submerged view** (all out of scope) - a stylized
  surface with analytic sky reflection. Drawn after the sky + ground decals, before the final MRT resolve,
  one draw per plane, with depth test ON
  (`Less`, so geometry above the surface occludes it) but depth WRITE OFF (so the resolved normal/linear-depth the
  outline pass reads is untouched - matching the ground-decal/beam/textured-billboard depth-interleave convention).
  Time is driven by the same `Scene3D.EffectTimeSeconds` clock the beam pulse/scroll uses (freeze it for a
  deterministic frame). On an UNBOUND plane the depth grading, the shore foam and the shore fade reconstruct the
  first opaque surface under each water pixel from resolved scene depth. Water and ground decals both
  reconstruct from pixel centres with the raw inverse view projection. That surface can be a creature or a prop as
  well as the bed. A plane bound to an optical field reads its own bed depth instead, described in the next item.
  Either measurement is taken under the DISPLACED surface, so a passing crest carries the waterline and the foam
  line up the beach for free. The pure math is `WaterMath` (the ripple
  normal, domain warp, distance detail fade, grid layout and focus warp, absorption, reflection blend, GGX and
  legacy glint, roughness widening, foam), `RippleSpectrum` (the ripple spectrum, the footprint band-limit and the
  variance transfer) and `GerstnerWaves` (the swell, whose offset the vertex stage mirrors and whose normal and
  fold the fragment stage mirrors). The bundled water surface programs share this math.
- Water volume (`WaterPlane.FloorY`, default `null` = unbounded below): set the optional trailing constructor
  argument to the lowest world Y of the body's volume under the plane rectangle. Receivers below that floor are
  outside the body. This is a conservative slab rather than exact local containment, so a dry space inside the slab
  under a higher part of the bed can still count as submerged. Only its key path changes, and the bed above it already
  shadows that path, so it stays dark. `DrawWater` refuses a non-finite floor or one above `SurfaceY`. Render-origin
  rebasing carries the floor with the plane, and stacked bodies resolve to the nearest surface above a receiver.
- Per-body optical beds (`WaterPlane.Optics`, a `WaterOpticsBinding`, default unbound, or
  `WaterPlane.WithOptics`). A bound plane drives depth grading, ordinary shore foam and `ShoreFadeDistance` from
  its own signed bed depth, `max(0, restDepth + displacedY - referenceY)`, rather than from the first opaque
  surface. Scene depth still depth-tests the plane, so geometry above the surface occludes it and a submerged
  object is never read as the bed. FFT crest foam, shoaling and surf keep their existing inputs, and
  `Post.Water.Bathymetry` is not reinterpreted. Unbound planes keep the legacy scene-depth source, with no optical
  preparation or upload. Two immutable resource kinds share one generation-checked `WaterOpticsHandle`:
  - **Bilinear direct field**: `WaterOpticsField(width, height, restDepths)`, a row-major lattice of finite
    signed depths with 2 through `MaxDimension` (1024) samples per axis, loaded with
    `Scene3D.LoadWaterOpticsField`. The shader reads it through four bounded R32Float texel fetches, so it does
    not depend on float linear filtering, and the final row and column carry weight one at the outer edge. The
    lattice spans the whole binding. Interpolation softens a vertical step across one lattice cell, so a
    producer with steep drops must sample densely enough that one cell of softening is acceptable.
  - **Triangle field**: `WaterOpticsTriangleField(size, binColumns, binRows, triangles, certifiedRectangles)` over
    `WaterOpticsTriangle` vertices in local metres, ordered X, signed rest depth, Z, loaded with
    `Scene3D.LoadWaterOpticsTriangles`. Pass the actual rendered triangles, for example `GltfMesh.Indices32` over
    its `Vertices` positions, without clipping or welding them. Each world vertex `(x, y, z)` becomes `(x -
    origin.X, reference - y, z - origin.Z)`, where `origin` is the binding origin and `reference` its Y, so the
    middle component is the signed rest depth. The constructor proves that the projected triangles cover every
    `WaterOpticsRectangle` certificate with no hole and no disagreeing overlap, then packs one R32Float atlas.
    Exact coverage and depth arithmetic use the internal Primitives fraction. Exact edge tests bypass clipping
    for separated and continuous contacts, and a triangle that covers an entire
    bin's certified rectangle proves that part of the certificate directly. Bin axes range from 1 through 1024,
    atlas texture axes from 2 through `MaxDimension` (1024), and a bin holds at most `MaxTrianglesPerBin` (32)
    candidates. The shader selects the containing triangle with exact integer predicates and interpolates its three
    depths. Refusals throw `WaterOpticsSurfaceException`, an `ArgumentException` whose
    `Reason` is `IncompleteCoverage`, `AmbiguousSurface`, `CapacityExceeded` or `UnrepresentableSurface`. The
    appended `UncertifiedDisplacement` reason is reported by the padding preflight below, not by the constructor.
    Map the typed reason rather than the message. `TrySampleDepth` returns false outside every certificate and
    `SampleDepth` throws there. No sample value means missing data. Upload also refuses nonzero subnormal atlas
    scalars and non-normal inverse extents as `UnrepresentableSurface` before allocating a texture.
    `ReconstructionErrorBoundMetres` is the field's upward-rounded reconstruction bound, which a producer counts
    with its own source and render-origin conversion error inside its single budget. It also includes the measured
    depth discontinuity of coincident shared edges and T junctions. Positive-area disagreement still refuses as
    `AmbiguousSurface`.
  - **Binding and coverage**: `WaterOpticsBinding(handle, origin, size)` uses the plane's absolute frame. Origin XZ
    is the field minimum. Origin Y is the reference the rest depths are measured from, the still-water surface or
    any datum the producer subtracts exactly. TileWorld binds datum 0 and stores `-y`. A triangle binding requires
    the field's exact `Size`. `DrawWater` refuses a bound plane whose rectangle, widened by the effective procedural
    swell displacement, leaves the field or, for triangles, does not fit one certificate. Triangle coverage must extend
    beyond each certificate by a rasterization margin. An edge fragment that rounds a few binary32 steps outside an
    exact-fit certificate finds no triangle and is discarded by the invariant guard. TileWorld fields meet this because
    their triangles extend at least one tile beyond every certificate. The enforced margin is tracked in
    https://github.com/APKiwiOrg/KhaozEngine/issues/1581.
    `Scene3D.GetWaterOpticsPadding` reports that displacement for producer preflight and throws
    `NotSupportedException` for FFT water, because FFT has no certified displacement envelope.
    `Scene3D.TryGetWaterOpticsPadding(look, out padding, out reason)` is the non-throwing form. It returns false
    with zero padding and `UncertifiedDisplacement` for FFT water and for a swell whose inputs or reach are not
    finite, where `GetWaterOpticsPadding` throws `ArgumentException`, and `reason` is meaningful only when it
    returns false. `Scene3D.ResolveWaterLook(look, into)` states every field of `into` as the scene draws `look` now,
    so a producer can keep drawing a look that its fields cover while the live one changes, and
    `WaterLook.CopyFrom(settings)` does the same from a `WaterSettings`.
    Bound FFT water throws `NotSupportedException` at `DrawWater`. A stale, foreign or released
    handle throws. No bound fragment falls back to scene depth, zero or deep water. With an active render origin the
    scene subtracts the frame origin from the binding origin as it does from the plane centre, so texture mapping
    never carries large absolute world coordinates and rebasing changes the mapping, not the samples.
  - **Preparation**: queue every plane, then call `Scene3D.PrepareFrame(width, height)` with the viewport size
    before opening the frame's command list. `GameApp3D` forwards its frame size automatically. The no-argument
    `PrepareFrame()` remains the legacy form and throws when bound water is queued. A changed viewport, target or
    water input after preparation is refused at recording. `WaterRenderer` reports
    `WaterFrameRefusal.OpticsInputsChangedOrUnprepared` on `WaterFrameStateException`, with `Prepared`,
    `PreparedPlaneCount` and `ActualPlaneCount`. Only a frame with bound water freezes those inputs. Preparation revalidates coverage from the absolute queue, the rectangle
    `DrawWater` admitted, so an explicit off-grid `RenderOrigin` cannot refuse an admitted plane.
    Native bounded surfaces contribute ocean demand and reserve their shared uniform slots before optical sets
    are created. They remain separate from the optical plane queue and its coverage certificates.
  - **Lifetime**: reuse the handle across frames. `UnloadWaterOpticsField` invalidates either kind at once and
    defers texture destruction through the scene's retirement queue. On a live scene, foreign, stale and
    double-released handles throw `ArgumentException`. Unloading after scene disposal is a no-op, while loading
    fields or drawing bound water still throws `ObjectDisposedException`. `WaterOpticsStats` counts live fields,
    padded live and retired texture bytes, uploads, and live and retired retained CPU payload bytes until actual
    retirement. Device recreation means a new scene: handles from another or an older scene are invalid, so the
    producer explicitly loads its retained CPU fields into the new scene.
  See [consumer use](../docs/USING-KHAOZENGINE.md) for a worked binding and
  [TileWorld](../KhaozEngine.TileWorld.Render3D/README.md) for the triangle producer.
- Underwater volume uploads (`scene.WaterVolumeClusters`). Queued planes whose resolved
  `WaterSettings.UnderwaterSunlight` or `WaterColumnLight` is true contribute render-relative records.
  `UnderwaterCaustics` also contributes when strength is positive and the effective waves are procedural.
  FFT bodies gain no record from caustics alone. Records include their optional `WaterPlane.FloorY`, attenuation
  and penumbra. All three opt-ins default to false and `WaterLook` can override them per plane.
  The retained absorption fields hold legacy absorption or derived column
  extinction without a layout change. Diagnostics expose `RecordCount`, `DroppedRecords`, `ReferenceCount`
  and `OverflowedClusters`.
  Each record is 48 bytes, packed as three `uvec4`: `(minX, minZ, maxX, maxZ)`,
  `(surfaceY, floorY, absorptionR, absorptionG)` and `(absorptionB, penumbraPerMetre, causticLayer, causticDepth)`.
  The last two words hold layer plus one and slice depth as float bits, or exactly zero without a planned layer.
  All positions are render-relative. A null floor encodes `float.MinValue`. A frame retains at most 4096
  records in submission order and drops the
  tail. Each of the `16 x 9 x 24` clusters holds 32 indices. An overflow header makes its fragments scan all
  retained records, preserving containment at increased query cost. Headers and indices precede the records,
  and only the used prefix is uploaded. The 652816-byte buffer reserves a final `uvec4` at vector 40800
  (byte 652800) for `(windowMinX, windowMinZ, 1 / 64, atlasLayers)`, all as float bits.
  `atlasLayers` is the map atlas's capacity, not the layers this frame used, because the read addresses the atlas by its width.
  The renderer uploads that block separately only on a participating frame, when `atlasLayers` is positive and a record prefix uploads.
  A record's caustic words stay zero unless its body holds a layer in the frame's plan.
  Water-only frames prepare the same camera grid as point lights. A failed light assignment keeps that grid
  valid for water, with full-list fallback headers for the lights. Empty and opted-out frames set the count
  in `ClusterCamera.w` to zero and skip water uploads, so retained buffer contents cannot be read next frame.
  Every lit receiver reads that scene-owned buffer in shared key shading. Set 0 appends binding 15 for rigid,
  foliage and CPU-skinned receivers, 7 for GPU-skinned, and 6 for splat and tile ground, with `CausticMap` and
  `CausticSampler` on the next two bindings. Every lit set binds a 1x1 placeholder holding 1 until a real map
  replaces it, and only a winning record with a caustic layer reads it. Lit fragments require
  three storage buffers, checked at renderer creation against `GpuCapabilities.MaxFragmentStorageBuffers`.
  Scene and standalone lit renderer construction throw `LitReceiverNotSupportedException` before GPU allocation
  for reports below three, with `LitReceiverRefusal.FragmentStorageBufferLimitInsufficient`, `RequiredCount`,
  `AvailableCount` and `CapabilityName` (`maxPerStageDescriptorStorageBuffers`). The buffers are point-light
  records, point-light clusters and water volumes. A buffer joins a layout with its first shader reader:
  optimization removes unread declarations and would shift the emitted HLSL material registers away from the C#
  layouts. The [shader guide](../docs/SHADERS.md) describes how the bundle preserves the binding contract.
- Per-plane water look (`WaterPlane.Look`, a `WaterLook`, since 17.7.0, **default `null` = the scene's look, byte-
  identical**): the optional `look` constructor parameter on `WaterPlane`, so every ordinary call written before this
  existed still compiles and still packs from the caller's own `WaterSettings` object unchanged. Every field on
  `WaterLook` mirrors a `WaterSettings` field and is itself nullable - `null` inherits the scene, a value overrides
  it for that plane alone, leaving every other queued plane on the scene's look, which is what lets a calm inland
  lake and a rough FFT sea share a frame. The overridable fields are `WaveSource`, the swell group, the ripple/
  detail group, body colour including `AbsorptionPerMetre`, `UnderwaterSunlight`, `UnderwaterPenumbraPerMetre`,
  `UnderwaterCaustics`, `CausticStrength`, `WaterColumnLight`, `WaterColor` and `Clarity`, foam,
  the four `Glint*` scalars, `ShoreFadeDistance` and the two
  depth-response strengths `ShoalingStrength`/`SurfStrength`. Scene-wide and NOT on a look at all: `SeaState`
  (one FFT bake - two sea states a frame does not
  make two oceans, it makes the one producer rebake on every call for both and corrupts the persistent foam
  accumulator), `Bathymetry` (one depth texture), the grid group (`GridMode` and the `Clipmap*` knobs, which pick
  the pass's pipeline and vertex layout before the draw loop starts), reflection weights (read the one sky),
  the `Surf*` shape knobs, and the sample-count knobs. `WaveSource = WaterWaveSource.Procedural` on a look is the
  inland-body case: the plane leaves the shared ocean, so it loses the sea's swell, whitecaps and (shoaling/surf
  ride the same gate) its breaking surf. The shared ocean itself now runs on DEMAND - it bakes when any queued
  plane's effective wave source is `FftOcean`, rather than off the scene's own default, so a `Procedural` scene
  with one ocean plane still gets a real ocean. Look overrides add no per-plane resources or pipelines.
  The water UBO payload is 1136 bytes inside the unchanged 1280-byte slot, binding range and dynamic-offset
  stride. Overrides themselves cost zero new UBO bytes: each plane already owned its slot in the water pass's
  uniform buffer, so an override changes numbers in a slot that was being written anyway. Every
  procedural plane whose effective swell does not displace (an amplitude or a wavelength that is zero or negative)
  draws one quad of a shared, grow-only buffer of 48 bytes per plane over one six-index buffer, in either grid
  mode, and the frame uploads every such quad in one write before the water pass opens. Per-body sea states,
  bathymetry and grid modes stay deferred to [#275](https://github.com/APKiwiOrg/KhaozEngine/issues/275).
  Rationale, including why a per-plane sea state is refused rather than deferred:
  `docs/design/WATER-PER-PLANE-LOOK-DESIGN-2026-07-27.md`.
- FFT ocean (`WaterSettings.WaveSource = WaterWaveSource.FftOcean`, `WaterSettings.SeaState`, a `WaterSeaState`):
  a Tessendorf inverse-FFT surface computed on the GPU, replacing the Gerstner swell and the ripple spectrum as the
  displacement/normal/foam source while reusing the whole shading stack above. A TMA (JONSWAP + Kitaigorodskii)
  directional spectrum is baked once per sea-state change on the CPU from wind speed, fetch, depth, spreading and
  swell. Every frame it is evolved by the finite-depth dispersion relation and inverse-transformed into
  displacement, slope and Jacobian-foam maps over two or three octave-separated cascades whose wave-number bands
  PARTITION (never overlap), so the cascades sum additively with no double counting. Foam accumulates and
  dissipates over time rather than being a per-fragment fold test. Wave height follows from the sea state and is
  deliberately not a knob, so `Procedural` remains the right answer for a small body of water. Requires
  `GpuCapabilities.SupportsCompute` and degrades to `Procedural` silently without it. On the managed renderer priming
  costs one GPU stall and steady frames consume the previous frame's row results without one. The native renderer
  evolves each frame's sea in its own list and never stalls. `Internal.OceanSpectrum` bakes the
  spectrum. `Rendering.OceanFftProducer` selects the bundled Slang row and column variants at 32, 64, 128 or
  256 points. The column pass writes the array sampled by the water surface programs. Custom factories serving
  this path forward `CreateComputeShader(GpuComputeProgram)`.
  See the [FFT ocean design](../docs/design/FFT-OCEAN-DESIGN-2026-07-26.md) and [attribution](../NOTICE.md).
- Water surface grid (`WaterSettings.GridMode`, a `WaterGridMode`): `CameraFocused` (the default) is the fixed
  97x97 budget warped toward the camera by `GridFocusBias`. Each displaced plane gets its own slice of one shared,
  grow-only vertex buffer, and every slice uploads before the water pass opens. `Clipmap` is a WORLD-LOCKED alternative -
  concentric square rings, each at twice the previous ring's cell size, every vertex snapped to its own ring's
  lattice in world space, so the mesh does not slide through the wave field as the camera moves. That slide is a
  measured artifact rather than a theoretical one: on the FFT ocean a 0.10 m camera step at frozen wave time
  changed the rendered height field by about 85 per cent of the sea's own per-frame motion, and the clipmap cuts
  it 3.3x at a walk and 15.6x at a sprint. Ring boundaries are closed by stitch vertices (the fine side's
  off-lattice boundary vertices evaluate the surface at both coarse neighbours and average onto the coarse edge
  segment), never by skirts - the pass is alpha-blended - and never by collapsed quads. Sized by
  `ClipmapCellSize`, `ClipmapRingCells` and `ClipmapLevels` (0 = derive the ring count from the plane), and it
  band-limits each ring to its own Nyquist against the mipped cascade maps (`ClipmapBandLimitSamples`).
  `GridFocusBias` is inert under it. At the defaults it draws FEWER triangles than the grid it replaces and only
  rebuilds its buffers when a ring snaps (per plane: each plane owns a slice of the buffers, so one plane's rebuild
  never invalidates another's). A plane whose effective look is procedural with a `SwellAmplitude` or
  `SwellWavelength` of zero or less has no vertex displacement, so it skips the lattice, as it skips the
  camera-focused grid, and draws one six-index quad through the regular water pipeline. FFT planes and procedural
  planes with any swell keep their grid. Before any geometry is built, a procedural plane whose rectangle, grown by
  how far its swell can move the surface, lies wholly outside the view frustum is skipped. FFT planes are never
  culled. The clipmap's snap lattice is decided in ABSOLUTE world space and only then reduced by the
  camera-relative `RenderOrigin`, so an origin rebase moves no ring. Since 17.3.0 `ClipmapGeomorphBand` (0.5, `0`
  restores the 16.12.0 grid exactly) fades each ring's outer band toward the next ring out's evaluation - sampled
  displacement and band-limit spacing both - instead of swapping level at the boundary; it subsumes the stitch
  (which is its `Morph = 1` case) and its weights are static per grid build, so a frame where no ring snapped
  still does no work. Measured on the #296 acceptance metric it takes the ring-boundary residual from 0.00086 m
  RMS to 0.00047 m at both a 0.10 m and a 0.50 m camera step. The layout math is `Internal.WaterClipmap` (pure,
  headless-tested); rationale: `docs/design/WATER-CLIPMAP-DESIGN-2026-07-27.md` and
  `docs/design/WATER-SHORE-DESIGN-2026-07-27.md`.
- Bathymetry, shoaling and breaking surf (since 17.3.0, `WaterSettings.Bathymetry`, **null by default = the
  16.12.0 surface, byte for byte**; needs `WaterWaveSource.FftOcean`): a `WaterBathymetry` is water depth in
  metres over a world-space XZ rectangle, supplied as a plain `float[]` the consumer writes (`FillFromGround` fills
  it from any ground-height function) and re-uploaded only when the field is replaced or its `Revision` moves.
  Assigning a different field is a plain assignment and always re-uploads, whatever its `Revision` reads: before
  17.37.0 a same-resolution replacement was silently ignored and the old depths stayed bound (#645). With one
  bound, each cascade
  is scaled by `tanh(k d)` against its own energy-weighted mean wave number, so the long swell calms in metres of
  depth while the chop rides in untouched (`ShoalingStrength`, `ShoalingDepthScale`); and where the depth falls
  below `Hs / SurfBreakerIndex` the surface foams, gated on the incoming wave's CREST PHASE so the white surges up
  the beach with each wave rather than glowing in place (`SurfStrength`, `SurfBandWidth`, `SurfCrestBias`,
  `SurfTrailWidth`, `SurfAmplitudeCollapse`). `SurfStrength` controls that breaking band independently from
  `FoamStrength`, which controls whitecaps and the ordinary shoreline band, so overdriven whitecaps cannot flatten
  surf into a white slab. The surge direction is the DEPTH GRADIENT, not the wind heading, so
  anything shallow - a rock, a bar - breaks around itself with no authoring. Outside the rectangle the surface
  reads as deep open water, so a coastal strip can be baked at a useful resolution instead of an ocean at a
  useless one. The headless-tested `Internal.WaterShoaling` mirrors the compiled water shaders. See
  `docs/design/WATER-SHORE-DESIGN-2026-07-27.md`. `WaterSeaState.DepthMetres` is a separate bake-time reference
  depth for the whole FFT spectrum. Choose it from the broad water body, while bathymetry describes local shelves
  and shore. Different values are often intentional.
- FFT ocean sampling frame (since 16.5.0, all opt-in, all defaulting to the exact identity): `OnshoreFocusPoint` /
  `OnshoreFocusStrength` / `OnshoreFocusSectors` aim the local wave heading at a world point, so an island gets
  surf running at it from every azimuth instead of a sea running past it; `CascadeRotationDegrees` turns each
  cascade's lattice so their repeats stop stacking along the same world axes; `DomainWarpMetres` /
  `DomainWarpWavelengthMetres` bend the sampling domain at a wavelength several times the largest tile, which is
  the only lever that reaches the largest cascade's OWN repeat period. None of it touches the spectrum, the
  kernels or the maps - it is all in how they are sampled - so it costs no extra dispatch and no memory. The focus
  is a two-tap blend over a ring of fixed lattice rotations rather than a per-position rotation of the sampling
  coordinate, because the latter is degenerate (it maps the whole plane onto one ray of the map and renders a
  bullseye); above strength 0 the surface takes two cascade samples per stage instead of one, and the sector count
  is free. The headless-tested `Internal.OceanFocus` mirrors the compiled surface shaders. Rationale:
  `docs/design/WATER-SAMPLING-FRAME-DESIGN-2026-07-26.md`.
- `OceanPresets` + `OceanPresetKind` (17.6.0) - the `EnvironmentPresets` idea applied to the sea.
  `OceanPresets.Apply(kind, post.Water)` writes one coherent group of `Calm`/`Moderate`/`Rough` values: the
  Gerstner swell (`SwellAmplitude`, `SwellWavelength`, `SwellSteepness`, `SwellSpeed`), `NormalStrength`, the
  whitecap foam (`FoamStrength`, `FoamCrestCoverage`) and the sun glint (`GlintStrength`, `GlintRoughness`).
  `OceanPresets.ApplyToLook(kind, look)` applies that whole bundle to a `WaterLook`, including glint. It keeps
  `WaveSource` unchanged, so the caller explicitly chooses whether a lake leaves the shared FFT ocean.
  It deliberately leaves `GridMode`, the clipmap fields, `Bathymetry` and the surf fields ALONE: those describe
  the water body's geometry and shoreline rather than its weather, so a preset pick never undoes a consumer's
  clipmap or bathymetry wiring. `Moderate` is closest to `WaterSettings`' own defaults. Throws
  `ArgumentNullException` on a null `water` and `ArgumentOutOfRangeException` on an undefined kind.
- Modern particle pass: `Scene3D.DrawParticle(in ParticleSprite)` / `DrawParticles(ReadOnlySpan<ParticleSprite>)`
  queue procedural particle sprites that render as ONE premultiplied-alpha instanced draw after the water pass and
  BEFORE the post chain, so additive sprites feed bloom and every sprite flows through the pixel post like meshes.
  A `ParticleSprite` carries position, velocity, size, rotation, colour, a `ParticleShape`, its shape param, life
  norm, seed, velocity `Stretch`, `BillboardBlend`, a `ParticleOrientation`, and a per-sprite `SoftFadeScale`. The
  six procedural shapes are SDF/noise in the fragment shader (no atlas): `SoftGlow` (soft gaussian disc, a premium
  take on the legacy blob), `Ember` (hot core + warm halo with a subtle flicker), `Spark` (streak along local X,
  pairs with velocity stretch), `Wisp` (noise-eroded smoke that dissolves at its edges with life instead of fading
  uniformly), `Ring` (soft annulus for shockwaves and impact rings), `Star` (four-point glint for sparkles). A sprite can
  instead play an authored flipbook: set `ParticleSprite.Flipbook` (a `ParticleFlipbook` naming an atlas
  `TextureHandle`, its `Columns` x `Rows` grid, an optional motion-vector sheet + `MotionStrength`, `Loop`, and the
  `FlipU`/`FlipV` UV mirrors) and a continuous `FlipbookFrame` (integer part = cell, fractional part = blend to the
  next, motion-vector warped when a motion sheet is bound, else a plain cross-fade). A flipbook cell samples with
  its origin at the BOTTOM-LEFT (the same convention as `BillboardGeometry.Triangles`, whose `(u0,v0)` is the
  bottom-left corner), while the 2D `SpriteBatch` path samples the same file top-left, so a sheet packed by a
  top-left tool (PIL, most packers) renders with every cell VERTICALLY INVERTED until you set `FlipV: true`. The
  flips apply within a cell only, so the cell the frame index selects never moves. `Columns`/`Rows` cap at 127,
  since the grid, the quantized motion strength, and the two flip bits share one 24-bit packed float (8192px at a
  64px cell is already past most GPUs' max texture size). Flipbooks are additive over the procedural shapes,
  selected per-sprite, and a sprite that leaves `Flipbook` default renders byte-identically to the procedural path
  (a 1x1 dummy atlas + neutral motion sheet keep procedural runs in the same one pipeline). Atlas and motion taps
  go through an explicit sampling LOD capped at the coarsest mip level where a cell still holds 4 texels on its
  shorter side, so a distant sprite stops averaging its cell together with the ones around it. The cap is derived
  in the shader from the packed grid and the texture dimensions.
  `ParticleOrientation` is `CameraFacing` (default) or `FlatGround` (the quad lies in the XZ plane, for shockwave
  rings and ground glows). The whole queue sorts back-to-front and BOTH blend modes interleave in the one stream,
  because the fragment premultiplies colour and zeroes the alpha lane for additive sprites. Depth state is test
  LessEqual / no write against the resolved scene depth, and a soft depth fade (`Scene3D.ParticleSoftFade`, world
  units, default 0.35, 0 disables the fade and its texture work) dims a sprite as it approaches geometry, scaled
  per sprite by `SoftFadeScale`. The fade is skipped for flat-ground sprites (they lie coplanar with the floor the
  fade measures against, so it would erase a ground ring's near/far arcs at a grazing angle; `SoftFadeScale` is
  ignored there). `Scene3D.ParticleQuality` (`Full`/`Reduced`, host-set, not cleared by `Begin`) drops the second
  noise octave and the ember flicker on weak GPUs. The bundled pass uses per-sprite vertex attributes and a
  set-0 frame uniform at binding 0. Scene depth and its sampler are at 1 and 2, followed by the motion texture,
  atlas and atlas sampler at 3 through 5. The atmosphere uniform, sky-view texture and sampler follow at 6
  through 8. The untextured `DrawBillboard(Vector3, float, Color, BillboardBlend)` overlay draws after post
  for crisp markers without depth occlusion. The textured `DrawBillboard(TextureHandle, ...)` overloads
  remain the artist-texture path. The turn-key `ParticleSystem`/`ParticleEffectPlayer` mapping lives in
  `KhaozEngine.Particles.Render3D`. See `docs/USING-KHAOZENGINE.md`.
- Screen-space distortion: `Scene3D.DrawDistortion(in DistortionSprite)` / `DrawDistortions(ReadOnlySpan<DistortionSprite>)`
  queue heat-haze / refractive-shockwave / splash-lens sprites that WARP the pixels behind them instead of drawing
  over them. The queue accumulates a signed screen-space offset field (a lazily allocated half/quarter-res
  `R16G16Float` target) as ONE instanced draw with the modern particle pass's quad-expansion + depth-occlusion
  recipe, and the post chain's FIRST pass re-samples the resolved scene colour through that field, so the warp
  precedes every camera-response pass (bloom halos follow the warped sources, the tonemap and retro palette see the
  warped image). Three `DistortionShape`s (`Ripple` shockwave rings, `Heat` upward-scrolling wobble, `Lens` radial
  bulge, sign chooses magnify/pinch). `DistortionSprite.Strength` is the magnitude dial, converted to a UV
  excursion and clamped to a small maximum so stacked sprites cannot smear the whole screen. The apply pass
  preserves each pixel's own alpha, so the transparency background marker never warps. The starfield stopped being
  that marker: since 11.9.0 stars are ordinary scene content drawn before the post chain (see Background above),
  so a ripple over the void now warps the stars behind it too. `Scene3D.DistortionQuality`
  (`Full`/`Reduced`, host-set, not cleared by `Begin`) drops the second heat noise octave and renders the offset
  field at quarter res instead of half. Zero cost when unused: a frame that queues no distortion sprite allocates
  nothing, runs no extra pass, and is byte-identical to before distortion existed. The turn-key `ParticleLook.Distortion`
  mapping lives in `KhaozEngine.Particles.Render3D`. See `docs/USING-KHAOZENGINE.md`.
- Glowing beams: `Scene3D.DrawBeam(a, b, width, color, style)` queues a camera-facing additive strip between
  two world points, with a bright core and soft halo. `BeamStyle.Default with { ... }` adjusts core/glow colours,
  end taper, pulse and scrolling, driven by `Scene3D.EffectTimeSeconds`. Width is the full world-space width.
  Beams are depth-tested without writing depth, so nearer geometry occludes them. Submit each frame after
  `Scene3D.Begin`, which clears the queue. Coincident endpoints or non-positive width draw nothing.
- Motion trails: `Scene3D.DrawTrail(ReadOnlySpan<TrailSample>, TrailStyle)` (since 10.41.0) queues an immediate-mode
  tapered ribbon traced through an ordered list of recent world-space samples (oldest-first) - weapon swings,
  thruster streaks, projectile tracers. Each `TrailSample` carries a world position, per-sample ribbon half-width,
  and alpha (a fading tail is decreasing alpha toward the oldest sample), plus an optional `Facing`: zero =
  camera-facing (`cross(viewDir, tangent)`, like a beam), non-zero = twist-following (`cross(Facing, tangent)`, so
  the ribbon holds a fixed plane, e.g. a blade's sweep). `TrailStyle` (`TrailStyle.Default with { ... }`) carries the
  tint (its alpha multiplies each sample's alpha), `Blend` (`TrailBlend.Additive` default, or `Alpha`), and
  `SoftEdge` (across-width feather). Each sample's across-direction is the bisector (miter) of its two adjacent
  segment tangents, computed once, so the two segments meeting at a sample share the same corner pair and joints
  stay continuous (no gap/overlap). Drawn INTO the model pass with depth test ON (no write) right after the beams,
  so a nearer mesh occludes it. The strip math is the pure, headless-tested `TrailGeometry` (taper/fade/miter);
  timed-sample bookkeeping is the pure `TrailSampler`/`TrailPoint` in `KhaozEngine.Primitives`. Fewer than 2 samples
  is a no-op, samples are copied at call time, and no `DrawTrail` call = no pass (existing scenes stay byte-stable).
- Transparency ordering (since 10.18.2): alpha-blended draws (colour and textured billboards, translucent
  overlay meshes) sort back-to-front by view-space depth within each batch, so overlapping alpha composites
  correctly no matter the submission order. Additive paths (beams, additive billboards) are order-independent
  and skip the sort. Cross-pass order between renderers is fixed. No public API involved.
- `Scene3D.DrawOverlayMesh(MeshHandle mesh, Matrix4x4 world)` - queues a translucent, unlit,
  depth-tested-but-not-depth-writing, alpha-blended draw of an already-loaded mesh, colored by the mesh's
  per-vertex color. A general overlay primitive, not collision-specific: drawn after the meshes/beams and
  before the pixel post.
- `Scene3D.InteriorCut` accepts an immutable `InteriorHeightField`, uploaded once at the next render.
  Null binds the zero default and disables the field. `RigidInstanceDraw.CutInsideInteriors` defaults false.
  Only opted-in static rigid draws whose cull bounds can reach an interior take the cut path. Colour, shadows
  and outlines share a cached zero-margin query, invalidated by field, world transform or render origin changes.
  Stable submission slots reuse the flag without transform-cache lookups. Reaching instances are packed
  contiguously within each mesh to preserve instancing. Silhouettes cache a separate answer with their
  world-metre hull width added to the bounds and included in the key. Missed models keep the
  original rendering and depth-only caster route with no cut texture read.
  Reaching draws discard only inside the field, in colour and temporal motion together and in
  both cascaded and point-light shadows. A field version change invalidates the shadow caches. Ordinary
  unflagged draws, roofs, skinned meshes, animated foliage, grass and ground cover keep their existing path.
  `InstanceData` stays 128 bytes, with `SpecParams.xyz` unchanged and `w` the 0/1 cut flag.
  The shared frame UBO is 1536 bytes, with interior vec4 tails at 1344 and 1360 and the appended 160-byte
  indirect tail at 1376. Model set 0 binding 14 follows atmosphere bindings 11 to 13 and reuses sampler 6,
  with six dynamic uniform descriptors unchanged.
  Cascade slots remain 256 bytes with tails at 96/112, point slots at 144/160. Rigid outline and silhouette
  payloads are 192 bytes in 256-byte slots, tails at 160/176, flags in `Params.w` and `Params.y` respectively.
  `InteriorCutBinding` shares the texture/sampler set per renderer and rebuilds it only on texture identity changes.
- `Scene3D.DrawMeshSilhouette(MeshHandle mesh, Matrix4x4 world, Color color, float widthMetres)` - the
  per-entity highlight rim (the RuneLite look): re-draws the mesh as an inverted hull, vertices pushed along
  angle-weighted geometric normals built by the native assets library and shared by exact-coincident positions.
  Hard shading, UV seams, and material parts therefore stay closed while the ordinary model keeps its authored
  normals and flat lighting. Each rigid mesh owns a compact 12-byte-per-vertex outline-normal stream.
  `LoadProp` and `LoadPropMeshes` compute that stream across the complete part list before uploading its material
  parts. Front faces are culled, the flat
  alpha-blending color is depth tested without writing, and nearer scene geometry still occludes the rim. Draw
  the model as usual and queue its silhouette the same frame. The normal push assumes a UNIFORM world scale
  (bake a nonuniform scale into the mesh). The
  whole-scene edge post keeps the Outline name on `PixelPostProcessSettings`.
- `Scene3D.BeginMeshOutline(Color color, float widthPixels)` plus
  `DrawMeshOutline(MeshOutlineGroup group, MeshHandle mesh, Matrix4x4 world)` queue one screen-space target
  border across any number of independently transformed parts. The group is valid for its scene and current
  frame only. Warm frames reuse group and part storage, with growth reserved for new population or part peaks.
  Occlusion validation compares supported values directly so collection does not rebuild enum metadata in the queue.
  Its full alpha-cutout-aware projected union rejects interior strokes, while opaque scene depth
  suppresses occluder cuts and border leaks onto nearer geometry. Width is 0.5 to 8 physical output pixels and
  stays fixed across model size, camera distance, MSAA and render scale. The one-part `DrawMeshOutline(mesh,
  world, color, widthPixels)` overload creates its own group. Mask targets allocate lazily. The older
  `DrawMeshSilhouette` metre-width hull remains available for world-space expansion effects.
  `DrawMeshOutlineDissolved(group, mesh, world, dissolve, dissolveComplement)` shares rigid LOD coverage.
  `DrawMeshOutlineAnchored(group, mesh, local, anchor, dissolve, complement)` retains native anchor precision.
  Union masks reject strokes around dissolve holes. The trailing `bool cutInsideInteriors` overload applies
  the field to both coverage masks in either occlusion mode. `DrawMeshSilhouette` tests its extruded hull.
  Existing overloads forward false. Skinned outlines remain uncut.
- Posed skinned target outlines use the grouped `DrawSkinnedOutline(MeshOutlineGroup, SkinnedMeshHandle,
  ReadOnlySpan<Matrix4x4>, Matrix4x4)` and `DrawSkinnedOutlineDissolved` methods. The two convenience overloads
  start a group for one part, with the five-argument form using scene-depth occlusion and the six-argument form
  accepting `MeshOutlineOcclusion`. A group may mix rigid and skinned parts and produces one outer projected
  silhouette. `Scene3D` copies the composed pose during each submission, and the group is valid only for the
  scene and frame that created it. An outline can be submitted without an ordinary `DrawSkinned`, and an ordinary
  draw with another pose does not change the outline pose. `UseGpuSkinning` selects the outline deformation path
  when the frame renders. The GPU and CPU paths consume the same copied pose. The full mask applies geometry and
  alpha cutout while ignoring partial dissolve. The visible mask follows the ordinary or complement dissolve
  keep rule. `SurfaceMaps.AlphaCutoff` reaches plain and dissolved ordinary skinned colour draws and both target
  outline masks. `Scene3DTileWorldScene` forwards the grouped methods, while the `ITileWorldScene` defaults keep
  older implementations compiling and make dissolved submission fall back to plain submission. Cascaded
  key-light skinned alpha cutout remains follow-up [#1097](https://github.com/APKiwiOrg/KhaozEngine/issues/1097).
- Debug wire volumes: `Scene3D.DebugWireSphere` / `DebugWireDome` (hemisphere, flat side down) /
  `DebugWireCylinder` (vertical, `radius` + `halfHeight`) / `DebugWireCircle`, each `(..., Color color, float
  opacity = 1, DebugDepthMode depth = DepthTested, int segments = DebugWireSegments)`. Immediate-mode (cleared each
  `Begin`), for visualising gameplay volumes in-world (an NPC's aggro sphere / attack dome or cylinder). Default
  `DebugDepthMode.DepthTested` draws into the lit colour + read-only scene depth before the post chain, so terrain
  and props occlude the buried parts. `DebugDepthMode.AlwaysOnTop` routes to the crisp post-pass line overlay
  instead. Geometry lives in `DebugShapes.Sphere/Dome/Cylinder/Circle` (pure, headless-testable endpoint builders).
  The depth-tested draw is `Rendering.DepthLineRenderer` (line-list, depth-test-less-equal-no-write, alpha blend
  into `ColorDepthFB`).
- `KhaozEngine.Render3D.Debug` - the collision-shape debug overlay, the first consumer of `DrawOverlayMesh`:
  `CollisionShapeOverlay` (build once from an `IReadOnlyList<CollisionStatic>`, `Enabled`-gated `Draw`,
  `Palette`, `PresentKinds`, `IDisposable`), `CollisionShapeMesh.Build(PhysicsShape, CollisionOverlayPalette)
  -> GltfMesh` (headless shape-to-mesh conversion, recurses into `CompoundShape`), `ConvexHull3D.Triangulate`
  (dependency-free 3D convex-hull triangulation for `ConvexHullShape` proxies), `CollisionOverlayPalette` /
  `CollisionShapeKind` (per-kind color + name lookup) / `CollisionStatic` (the `PhysicsShape`+`Pose` input
  record). See `docs/USING-KHAOZENGINE.md`, "Collision-shape debug overlay".
- Asset manifest categories: `AssetEntry.Category` (an optional `"category"` manifest field, e.g. `"trees"`,
  `"rocks"`, `"buildings"`) tags a prop-kit entry for palette or browser grouping. Null when the manifest
  declares none, in which case a consumer such as `KhaozEngine.MapEditor.ViewportWorld.KindCategories` falls
  back to the declaring manifest's own file-name stem (`props.manifest.json` maps to `props`),
  first-manifest-wins on a duplicate id across manifests.
- Manifest relative paths resolve to the native separator: manifests author forward-slash paths
  (`"sub/rock_a.glb"`), and `AssetManifest`'s internal `ResolveFile` normalizes that segment to
  `Path.DirectorySeparatorChar` before combining with the base directory, so a resolved path is never a
  mixed `\`/`/` form on Windows.
- Textured props: `PropLoader.LoadPropWithMaterial(AssetEntry, PropValidation?) -> (GltfMesh Mesh, GltfMaterialMaps
  Maps)` loads + normalizes a prop like `LoadProp`, AND auto-reads its glTF's first textured material's
  baseColor/normal/metallicRoughness textures (via `GltfLoader.LoadWithMaterial`). A prop whose glTF has no
  textures yields an all-absent `GltfMaterialMaps` (`GltfMaterialMaps.IsEmpty`), never a throw, so it renders
  exactly as `LoadProp`. Upload the result with `Scene3D.LoadMesh(GltfMesh, GltfMaterialMaps)`. Opt in per-asset
  via the manifest `"textured": true` flag (`AssetEntry.Textured`, default false: renders with the flat
  per-material base colour as before).
- glTF index validation: every rigid, material-part, skinned and animation load rejects a triangle index outside
  its primitive's position count with `MeshIndexStateException` and
  `MeshIndexRefusal.SourceIndexOutsideVertexCount`. `Identity` is the raw asset path or supplied identity,
  `Index` is the bad index and `VertexCount` is the primitive's vertex count. Manifest and LOD loads through
  `PropLoader` preserve that refusal as `InnerException` of `PropLoadRefusal.AssetLoadFailed`, with `EntryId`
  and `Path` on the wrapper and the raw `Identity` and `EntryId` on the inner index refusal. Direct `Normalize`
  and `NormalizeParts` apply the same check to caller-supplied `GltfMesh` values before transforming them.
  Direct normalization uses `Identity = "prop"` and null `EntryId`, and a material part also carries `PartIndex`. The raw `GltfMesh` constructor remains permissive for live
  containment paths that must degrade safely when handed malformed data.
- Multi-texture-per-primitive props: a prop whose parts are separate materials (a tree with a bark material +
  a leaf material, a signpost with a wood post + a painted sign) renders each part with its own texture instead
  of one flattened mesh. `GltfLoader.LoadPartsWithMaterials(path) -> IReadOnlyList<GltfMeshPart>` splits the glTF
  into one welded `GltfMeshPart` (`{ GltfMesh Mesh, GltfMaterialMaps Maps }`) per source material, in stable
  first-use order; a single-material asset yields exactly one part byte-identical to `Load` /
  `LoadWithMaterial`, and primitives with no material form their own untextured part.
  `PropLoader.LoadPropParts(AssetEntry, PropValidation?) -> IReadOnlyList<GltfMeshPart>` normalizes all parts by
  ONE shared transform over the whole prop's combined bounds (scaled to `HeightMeters`, base dropped to y=0),
  so the parts stay aligned exactly as authored (never per-part). Upload with `Scene3D.LoadProp(parts) ->
  Scene3D.PropHandle`, draw as a unit with `Scene3D.Draw(PropHandle, world[, tint])` (each part is a normal
  instanced mesh sharing the transform, so drawing a prop at several transforms batches as instances), and free
  with `Scene3D.UnloadProp`.
- Material parts from bytes: `GltfLoader.LoadPartsWithMaterials(ReadOnlyMemory<byte> glb, string identity)`
  imports the same welded geometry, baked node transforms and decoded maps as the path overload, in
  the same first-use material order. A byte slice reads only that slice. The source is read without
  mutation, and `identity` is the raw `MeshIndexStateException.Identity` for malformed indices. Attachment consumers apply
  `AttachmentGlb.ValidateRigidEmbedded` before import through `KhaozEngine.Attachments`.
  `KhaozEngine.Attachments.Render3D` supplies the skeleton binding and ships in Game3D.
- Path and byte loads report malformed glTF as `GltfImportDataException` with
  `GltfImportRefusal.MalformedModel`, raw `Identity` and the reader diagnostic as `InnerException`.
  Validation and reader limits use `GltfImportStateException`. Limit refusals carry `Found` and `Bound`.
  Path loads preserve `FileNotFoundException`, `DirectoryNotFoundException`, `IOException` and
  `UnauthorizedAccessException` from opening the model or an external file.
  For every path overload, null raises `ArgumentNullException` and empty or whitespace raises
  `ArgumentException`, with parameter name `path`. Byte overloads require a nonblank identity, and
  strict metadata admission can refuse earlier with `GltfDecodeRefusal`.
  External resources use bounded reads of regular files. Their image identity is the normalized
  absolute request path, including when the request goes through a symbolic link.
  The ordinary material-reading overloads (`LoadWithMaterial`, `LoadPartsWithMaterials` and their skinned and
  flattened forms) load a texture whose image data is corrupt or unsupported as an absent map. Each load
  preflights up to 1 GiB of distinct encoded image ranges and 1 GiB of decoded RGBA8. A range shared by
  multiple image rows counts once. Exceeding either limit raises `GltfImportRefusal.LimitExceeded`.

  Loading a model requires the native library with the `render` domain. The library ships for
  `win-x64`, `linux-x64`, `linux-arm64` and `osx-arm64`. An unavailable or incompatible library
  makes ordinary loads, including geometry, clips and skeletons, throw `ImageDecodeException` with
  `ImageDecodeStatus.BackendUnavailable` and a `NativeImageBackendFailure` record. The record carries
  the reason, runtime identifier, expected ABI and actual ABI. Strict loads throw `GltfDecodeRefusal`
  with `GltfDecodeStatus.BackendUnavailable` and the same record.
  `GltfImportDataException` derives from `MalformedDataException` in Primitives. Catch the base to handle
  malformed data across engine families, or the concrete type to inspect `GltfImportRefusal`.
  Strict validation, missing triangles, missing skins and invalid skin joints carry `GltfImportRefusal` on
  `GltfImportStateException`, which derives from `InvalidOperationException`. Bad mesh indices use
  `MeshIndexStateException`, also derived from `InvalidOperationException`.
- Skinned material parts: `GltfLoader.LoadSkinnedPartsWithMaterials(path)` and its
  `(ReadOnlyMemory<byte> glb, string identity)` overload return one `GltfSkinnedMeshPart(Mesh, Maps)` per
  source material in first-use order, including an untextured group for primitives without a material.
  Parts share one `Skeleton`, inverse binds and rest poses in skin joint order. Vertices stay in skin
  model coordinates, with no mesh-node transform bake, and retain aligned joints, normalized weights,
  tangents and material-factor times vertex colour. Maps contain decoded RGBA8 albedo, normal and
  metallic-roughness images plus each material's alpha cutoff, exactly as the rigid importer reads them.
  Byte imports need no temporary file and leave the source unchanged. Attachment consumers call
  `AttachmentGlb.ValidateSkinnedEmbedded` before import. `GltfLoader.LoadSkinned(glb, identity)` also
  imports a flattened mesh from bytes.
- Flattened skinned mesh, maps and clips from one GLB snapshot:
  `GltfLoader.LoadSkinnedWithMaterial(glb, identity)` keeps the path overload's primitive order, skin
  choice and first-textured-material selection. `GltfLoader.LoadAnimations(glb, identity)` reads the same
  clips as its path overload. The byte overloads accept images in the GLB buffer or in data URIs and
  refuse any other image URI anywhere in the GLB, including unused images, because it needs a resource
  outside the snapshot. Use the path overloads for assets with external images.
- Mixed attachment sets: the [attachment renderer arm](../KhaozEngine.Attachments.Render3D/README.md)
  binds garments with `loaded.Bind(map, hostMesh)` against actual host inverse binds. It queues one
  `DrawSkinned` per material group using borrowed joint model palettes. CPU and GPU skinning preserve
  tint, material maps, dissolve and complement, casting, shadow-only and inverted shadow dissolve,
  motion history and both outline presentations. Use one scene-created outline group for the body
  and its attachments. Consume mixed descriptors before their bound view's next preparation or
  submission. Steady-state attachment submission allocates no managed memory.
- Named nodes and sockets: `GltfLoader.LoadNamedNodes(path) -> IReadOnlyList<GltfNamedNode>` returns every logical
  node with a non-empty name, empties included, in logical-node order. Each `GltfNamedNode(Name, WorldTransform)`
  carries the node's world matrix exactly as `Load` bakes a mesh node's vertices, so an empty named `socket_nose`
  in a hull glb gives the attachment transform in the hull mesh's space. Unnamed nodes are skipped but still
  place their named descendants, duplicate names are all returned, and the asset needs no geometry.
- Per-vertex colour: `GltfLoader` reads the glTF `COLOR_0` attribute (rigid and skinned paths alike, normalized
  ubyte/ushort or float, vec3 or vec4) and MULTIPLIES it into the vertex's material base colour, which is what
  the spec says it is. So a kit piece painted from a palette in Blender keeps its authored colours with no
  texture and no material per shade, and a white `COLOR_0` changes nothing. A per-vertex colour also enters the
  rigid weld key, so two coplanar faces in different shades stay two vertices at their shared edge instead of the
  first shade winning. Flat material colours also enter the rigid weld key, using exact float identity so
  distinct material factors stay split when flattened for HLOD. Equal flat colours still weld, and per-vertex
  paint retains its existing quantization. A colour seam splits the
  smooth-normal and tangent accumulation too, so a mesh with no source `NORMAL` gains a shading crease where two
  shades meet, exactly as a UV seam has always done.
- Alpha cutout (foliage / leaf cards): `GltfLoader` reads each material's glTF `alphaMode` into
  `GltfMaterialMaps.AlphaCutoff` - `0` for OPAQUE (the default when absent, no clip), else the material's
  `alphaCutoff` (default 0.5 per spec) for MASK. glTF BLEND is out of scope for the mesh pass and treated as
  MASK. The value flows through `Scene3D.SurfaceMaps.AlphaCutoff` and the loaded mesh's material state, and the
  model fragment discards any texel whose sampled baseColor alpha is below it, so an alpha-cutout leaf-card
  texture renders as its silhouette instead of a solid (and, for the Quaternius kits, black-fringed) quad. An
  OPAQUE mesh (cutoff 0) is byte-identical to the pre-cutout render. The key light's cascaded shadow pass applies
  the same test to a MASK caster that has an albedo, so the leaf card casts its silhouette. For skinned meshes,
  `SurfaceMaps.AlphaCutoff` reaches plain and dissolved ordinary colour draws and both target outline masks, so
  their albedo cutout coverage stays in parity. Point-light shadow maps do not alpha-test yet and record the full
  quad. Baked kits pair this with a bake-time RGB dilation (alpha bleed)
  in `tools/kit-bake` so mip/bilinear averaging pulls leaf colour, not the black stored under the leaves.
  - `MeshOps.WithTangents(GltfMesh) -> GltfMesh` computes a per-vertex tangent from UV + position (Lengyel
    accumulate, then Gram-Schmidt against the normal) so a UV-mapped primitive mesh (e.g. `MeshPrimitives.Box`)
    can be normal-mapped. A vertex whose faces have no UV gradient keeps a zero tangent, which the shader reads
    as "no TBN" (falls back to the geometric normal).
  - `MeshOps.ScaleUv(GltfMesh, float scale) -> GltfMesh` multiplies every UV by `scale` so a material tiles
    `scale` times across the original 0..1 span (denser texels read crisp instead of one stretched, blurry
    copy). Apply before `WithTangents` when you want the tangent basis derived from the tiled UVs.
  - `PropMaterialPresets.Procedural(int size = 256, int seed = 1337) -> GltfMaterialMaps` generates a
    deterministic, asset-free mossy-stone albedo + derived tangent-space normal (raw RGBA, no PNG encoder, no
    asset file) for samples and tests, mirroring `TerrainMaterialPresets.Procedural`.
- Load-time flatten: `GltfLoader.LoadFlattenedAlbedo(path) -> GltfMesh` is what `PropLoader.LoadProp` calls.
  `LoadFlattenedAlbedo(glb, identity)` parses a binary glTF already in memory the same way, naming `identity` in
  errors and following the byte import exception contract above. It has no directory to resolve a relative
  external URI against, so a caller that must read nothing beyond
  its bytes, like `NativeMapAssetLoader`, refuses external URIs first.
  When a source material carries a `baseColorTexture`, it decodes the texture and folds
  `GltfLoader.AverageAlbedo`'s alpha-weighted average colour (texels with alpha >= 0.5, falling back to a
  plain average when fully transparent) into that material's flattened `baseColorFactor`, so a textures-ON
  kit still renders a sensible flat colour through the flat single-mesh path. **The average is computed on
  the decoded gamma-space (sRGB-encoded) texel bytes directly - do NOT linearize first**, the result feeds
  the same gamma-space `baseColorFactor` slot a hand-authored flat material uses. A material with no texture
  is untouched, so an existing untextured prop is byte-identical to before.
- Manifest-driven textured opt-in: `PropLoader.LoadPropAuto(AssetEntry, PropValidation?) ->
  IReadOnlyList<GltfMeshPart>` reads the entry's `AssetEntry.Textured` flag so a call site never has to
  branch itself. `Textured == true` returns `LoadPropParts`' multi-material part list (one textured
  sub-mesh per source material). `Textured == false` returns the flat `LoadProp` mesh wrapped as a single
  part with all-absent `GltfMaterialMaps`, rendering untextured exactly as `LoadProp` would. Either way the
  result is a uniform `IReadOnlyList<GltfMeshPart>` a caller uploads the same way regardless of mode.
  `Scene3D.LoadPropMeshes(IReadOnlyList<GltfMeshPart>) -> IReadOnlyList<MeshHandle>` uploads that list and
  returns the raw per-part handles (rather than bundling them into one `Scene3D.PropHandle`) - this is the
  shape the multi-part **scatter** path wants (`KhaozEngine.Terrain.PropLayer` / `Scene3DChunkSink` /
  `PropRenderer.DrawProps`, in `KhaozEngine.Terrain.Render3D` - see that package's README). A single-part
  list uploads to one handle, identical to a plain `Scene3D.LoadMesh(GltfMesh, GltfMaterialMaps)`.
- Far LOD variants (author-supplied): a manifest entry may declare an optional `"lodFile"`
  (`AssetEntry.LodFile`, resolved against the manifest dir like `file`, null when absent), a hand-authored
  low-poly glTF for the prop. `PropLoader.LoadPropLodAuto(AssetEntry, PropValidation?) ->
  IReadOnlyList<GltfMeshPart>?` loads it exactly as `LoadPropAuto` loads the full mesh (the `Textured` flag
  chooses textured parts vs a flat part), normalized to the SAME `HeightMeters` so the runtime swap is
  size-stable, and returns **null** when no `lodFile` is declared (the kit then has no variant and keeps its
  full mesh at every distance). Upload the returned parts like the full mesh into a parallel LOD set that
  `KhaozEngine.Terrain.PropLayer` carries (`LodMeshes`/`LodPartMeshes` at `LodDistance`), where
  `PropRenderer` swaps to them past the distance. **The engine ships no mesh decimator, so `ke-propbake` does
  NOT generate this** - the far mesh is authored by hand and placed beside the full one.
- `PropCollisionBake` - offline bakes a `PhysicsShape` from a normalized prop mesh for the `.coll` format.
  Classification: trees -> `BakeTrunkCylinder` (a thin trunk cylinder, `BakeTrunkHull` retained but no longer
  the default); buildings -> `TriangleMeshShape`; rocks/short solids -> `BakeConvexHull`. `PropBakePlan.For`
  single-sources the per-prop bake decision. `HullFromPoints` is the shared hull builder.
  - `BakeProxy(renderRaw, heightMeters, proxyGroups)` bakes a building's SEPARATE simplified collision proxy: an
    authored `<id>_collision.glb` of convex blocks (one per object) becomes a `CompoundShape` of convex hulls,
    normalized into the render mesh's frame. Convex pieces never wedge the capsule, unlike a building's full
    one-sided render mesh. `GltfLoader.LoadGroups(path)` loads the proxy one `GltfMesh` per logical node (object
    boundaries preserved); `PropBakePlan.ForProxy` keeps the surface rule. See `tools/proxy-authoring/`.

- World-space overlays drawn screen-space in the 2D pass after the 3D scene (project a world point via
  `IIsoCamera3D.WorldToScreen`, distance-cull, not depth-tested). `WorldToScreen` and every `Draw`/`Resolve`
  below have two overloads: framebuffer ints for a framebuffer-space pass, and an `IDesignViewport` overload
  for a design-space HUD pass (a `SpriteBatch.Begin(IDesignViewport)`). The `IDesignViewport` overload remaps
  NDC onto `WindowBounds` (the whole window, letterbox bars included), exact on any window aspect. Calling
  the int overload with design dims instead is only correct when the window happens to match the design
  aspect, which is the defect the `IDesignViewport` overloads exist to close:
  - `WorldLabel.Draw(...)` - a single centred name floating above a world point (text only). `WorldLabel.ShouldCull`
    exposes the distance predicate render-free.
  - `NameplateRenderer.Draw(...)` - the MMO-style plate that supersedes `WorldLabel`: a rounded panel (`DrawRounded`
    on a white texture) holding a centred title and stacked `NameplateBar`s (health/resource meters). Data-driven
    via the `Nameplate` model (title + `Bars` list, add more bars without a rewrite) and styled by `NameplateStyle`
    (`.Default` = the opaque unified plate, `.TextOnly` = the panel-less name-only preset for the `Text` tier).
    `NameplateLayout.Measure` is the pure, GPU-free panel-size math (headless-testable); `NameplateBar.Fraction` is
    clamped 0..1 at draw; `NameplateRenderer.ShouldCull` shares `WorldLabel`'s cull. Warmed styles with up to four
    bars draw without heap allocation. Larger plates build an uncached template.
    In a point-space `UiViewport` pass the panel origin snaps to a device pixel and every component is placed
    from its offset to that origin with a whole device pixel size and border, so the plate moves as one rigid
    block and a border stays steady while its plate follows a moving anchor.
    Opt-in edge-aware placement via `NameplateStyle.EdgeBehavior` (a `NameplateEdgeBehavior`: `None` is the
    default, byte-identical to before):
    `Clamp` insets the plate into the viewport by `EdgeMargin` on both axes, `Deflect` also moves it beside the
    anchor on top overflow instead of clamping down over the anchor's face, with an `EdgeHysteresis` band so a
    plate near the threshold never flips between above and beside frame to frame. `NameplatePlacement.Place` is the
    pure, GPU-free placement math behind both modes (headless-testable, like `NameplateLayout.Measure`), and the
    stateful `Draw` overload threads a caller-held `NameplatePlacementState` (one per plate) so `Deflect`'s
    hysteresis survives across frames (both the framebuffer-int and `IDesignViewport` `Draw` overloads carry a
    stateless and a stateful form). Opt-in presentation tiers via `NameplateTiers.Resolve(focusPixel, onScreen,
    distance, viewportWidth, viewportHeight, in config, pinned, ref state)` (or the `IDesignViewport` overload, its
    focus ellipse normalized over `WindowBounds`), a pure per-entity resolver picking
    `NameplateTier.Hidden` / `.Text` / `.Full` from a `NameplateTierConfig` distance ladder (`FullDistance`,
    `TextDistance`, both with a derived hysteresis band) and a normalized centre-ellipse look-at gate
    (`FocusRadius`, also derived), with a caller `pinned` override forcing `Full`. Same enter-at-edge, exit-past-band
    stability contract as the placement hysteresis above. `NameplateTierState` is the caller-held per-entity state
    (one per plate, exposing `Tier`). `.TextOnly` pairs with `NameplateTier.Text`: zero panel alpha, zero border,
    zero `MinBarWidth`, a black `TitleShadow`, drawn against a `Nameplate` carrying no `Bars`.
  - Component nameplate templates (20.35.0), the modular form of the plate above. A `NameplateTemplate` is an
    ordered list of components, each bound to a `NameplateSlot` (`Name`, `Level`, `Health`, or any string key):
    `NameplateTextComponent` (font scale, optional eight-way outline, optional shadow, its own `MaxWidth`
    ellipsis cap), `NameplateBadgeComponent` (padded text on a rounded base fill, washed by the content's
    optional tint) and `NameplateBarComponent` (inner track width and height, zero width meaning the template's
    content width, border outside the track). Each component after the first carries a `NameplateAttach` rule
    (`Self` point, `Target` id, `TargetPoint`, `Offset`) that pins it to an earlier component or, with a null
    target, to the root. The constructor validates unique ids and backward-only targets. The template also
    carries the panel look, content width bounds and the same `EdgeBehavior`, `EdgeMargin` and `EdgeHysteresis`
    as `NameplateStyle`. Per-entity values live in a reusable `NameplateContent` (`SetText`, `SetBar`, `Clear`)
    whose `Opacity` multiplies every colour of the plate, so a fade needs no new template. A component whose slot
    is empty or holds the wrong kind does not draw. `NameplateTemplateLayout.Measure` is the GPU-free panel
    size, `NameplatePlacement.Place` has a template overload, and `NameplateRenderer.Draw` takes a template and
    content in a framebuffer-int and an `IDesignViewport` overload, both with a caller-held
    `NameplatePlacementState`. Warm template draws allocate nothing. The legacy `Nameplate` and `NameplateStyle`
    API is now a built-in template with unchanged draw calls. A legacy panel capped narrower than the "..."
    glyphs grows to fit them. The legacy cache keys on geometry, so a colour fade keeps its template, but a style
    whose geometry changes every frame rebuilds its template each frame, so animate that through a template
    instead. The point rules come from
    `AttachPoint` and `Attach` in Primitives, the outline from `TextOutline` in Render2D. Template files, an
    editor and a mod surface are tracked in https://github.com/APKiwiOrg/KhaozEngine/issues/1378.
  - Opt-in nameplate stacking (20.41.0). Keep one `NameplateStacker` for the lifetime of the plates. Each
    frame calls `Begin()`, `Add(long id, Vector4 rect, float rank, bool pinned)` for each natural panel,
    `Resolve(float dt)` once, then `RectOf(long id)` and `ReadOnlySpan<long> DrawOrder { get; }` to draw.
    `NameplateStacker(float topMargin = 4f)` accepts a finite non-negative margin, otherwise throwing
    `ArgumentOutOfRangeException`. Match it to `NameplateTemplate.EdgeMargin`. The public constants are
    `Gap = 2f`, `RankBand = 0.5f` and `TimeConstant = 0.12f`. Rects `(x, y, width, height)`, gap and margin
    use framebuffer pixels or, for a design pass, design units consistently. Rank is finite distance,
    larger meaning farther away. Retained ranks swap only beyond the 0.5 band. Equal initial ranks place
    by ascending id and draw by reverse id. Pins stay exact and are obstacles first. Other panels move
    upward only, preserving X, width and height even when wider than the viewport. Overlapping pins stay
    overlapped. A panel stops at the top margin, or its natural Y if already above it, so top saturation
    can leave overlaps. Solved panels otherwise clear each other by 2 units when room exists.
    Non-finite coordinates or rank, non-positive dimensions and overflowing edges are ignored by `Add`
    and never become obstacles. The last valid submission for an id wins, including rank and pin flag.
    `Begin` invalidates public results but retains private history until `Resolve` prunes missing ids.
    `RectOf` throws `KeyNotFoundException` before resolution or for an absent id. `DrawOrder` is borrowed
    until the next `Begin`, farthest first in sticky rank order with pins last and nearer pins on top.
    New plates start at the solved spot. Retained upward offsets ease exponentially with time constant
    0.12 seconds, independently of frame rate. Non-positive or non-finite dt does not advance retained
    offsets, while new plates still start solved and pins reset immediately. Easing follows solving,
    so a rank reversal or new collision can temporarily overlap. Collision-safe animation is not promised.
    Warm submissions, resolution, span traversal, rect lookup and drawing allocate nothing.
  - Caller-resolved template drawing and shared anchor projection (20.41.0) expose these overloads:

    ```csharp
    // NameplateStacker
    public NameplateStacker(float topMargin = 4f);
    public const float Gap = 2f, RankBand = 0.5f, TimeConstant = 0.12f;
    public void Begin();
    public void Add(long id, Vector4 rect, float rank, bool pinned);
    public void Resolve(float dt);
    public Vector4 RectOf(long id);
    public ReadOnlySpan<long> DrawOrder { get; }

    // NameplateRenderer
    public static bool DrawAtRect(SpriteBatch batch, SpriteFont font, Texture2D white, Vector4 panelRect,
        NameplateTemplate template, NameplateContent content, int viewportWidth, int viewportHeight);
    public static bool DrawAtRect(SpriteBatch batch, SpriteFont font, Texture2D white, Vector4 panelRect,
        NameplateTemplate template, NameplateContent content, IDesignViewport designViewport);
    // NameplateAnchorProjection, now public
    public static bool Project(IIsoCamera3D camera, Vector3 worldPos, Vector3 offset,
        int viewportWidth, int viewportHeight, out Vector2 pixel);
    public static bool Project(IIsoCamera3D camera, Vector3 worldPos, Vector3 offset,
        IDesignViewport designViewport, out Vector2 pixel);
    ```

    `Project` uses body-column X and head-point Y with the renderer's head-only fallback. `DrawAtRect`
    returns false for missing resources, non-positive viewport dimensions, invalid panel geometry or
    empty content. Geometry must be finite with positive size and finite edges. It does not project,
    distance-cull, clamp, deflect, resize components or call `NameplatePlacement.Place`. Keep the measured
    dimensions and matching template/content until drawing. The design overload takes a rect already in
    design space and uses the batch pass's existing transform without another screen-to-design conversion.
    Existing `Draw` calls remain unchanged. See the
    [canonical stacking example](../docs/USING-KHAOZENGINE.md#opt-in-nameplate-stacking-20410) for the complete
    project, cull, measure, place, stack and draw sequence with retained per-id content.

- Animation (`Animation/`, pure + GPU-free, driven off a `Skeleton` + glTF `AnimationClip`s):
  - `BoneSocket.Compose(local, jointModel, model)` attaches a rigid piece with the row-vector order
    `local * jointModel * model`. `ComposeRigid` uses the same order after removing scale and shear from the joint
    basis while keeping its translation. Use the rigid form for props that must follow a posed joint without
    inheriting non-rigid animation data. It keeps a reflected basis reflected. A non-finite, collapsed, or
    linearly dependent basis throws `ArgumentException` because no rigid orientation can be recovered.
  - `GltfLoader.LoadSkinned` retains each skeleton node's glTF name in `Skeleton.NodeNames` with an empty string for
    an unnamed node. `Skeleton.IndexOf` and `TryIndexOf` resolve those names, while `BoneIndexOfNode` maps a skeleton
    node back to its skin bone or returns `-1` for a non-joint ancestor. The skeleton includes every `skin.joints`
    node and the ancestors needed to compose it. A child outside `skin.joints` does not reach `Skeleton`, so an
    authored socket that needs name lookup remains a zero-weight skin joint.
  - Sampling, playback and layering run in C++ inside `khaoz_native` when the loaded library has the animation
    exports, and in C# otherwise. The choice is made once for each new player or stack and for each sampler call.
    It depends on no scene, renderer option or GPU device. An ABI mismatch or a partial set of exports throws
    `InvalidOperationException`, and nothing switches to C# after a native failure.
    - The native code takes `acos` and `sin` from the portable math library. A blended rotation can differ in its
      last bits from the C# code, which keeps the runtime's `Quaternion.Slerp`. `JointPose.Lerp`, `PoseBlend` and
      the blend step of `SampleBlendInto` are value helpers and always use the runtime's.
    - Native evaluation advances and poses in one `Update` call. It poses what was read since the previous update,
      and a read of an unchanged pose costs no crossing.
    - For unblended playback, a caller-built clip whose channels each hold one key can be sampled and composed in
      C# with the same pose bits. Its playhead advances in `Update` and the read uses the current keys directly.
      A nonfinite scaled step, playhead or duration uses the native path to preserve the playhead's exact bits.
      A clip that has ever been observed with a different key count stays on the general path. Crossfades, loaded
      clips, and clips containing loader-created channels use native evaluation when available.
    - Native evaluation compares the `ParentIndices`, `RestLocal` and `JointToNode` of a `Skeleton` and caller-built
      keys on use. A write to any of them is seen by the next read. A write to `NodeLogicalIndex` after the first
      lookup is not.
    - An additive layer takes its reference pose at the first read that composes it and keeps it until `SetClip`,
      also when its keys change later.
    - A track that `GltfLoader` made counts as fixed after its first use. Replacing a channel, a track or the list
      of tracks is still seen. A write of single values into its `Times` or `Values` can go unnoticed, so build a
      track of your own to edit keys.
    - A node whose parent does not stand before it is refused with `SkeletonRefusal.InvalidParent` when composed.
  - `AnimationSampler` / `AnimationPlayer` - one-shot pose sampling and a stateful single-clip player with a
    crossfade (`Play(clip, crossfade)` -> `Update(dt)` -> `GetBonePalette(buffer)`). `Play` loops the clip; `PlayOnce`
    plays it ONCE and CLAMPS the playhead at the clip duration, holding the final frame (a death / knockdown pose that
    must settle and stay) - switching back via `Play` restores looping. `AnimationSampler.SampleInto`
    is the allocation-free sample into a reused per-node pose buffer; `AnimationPlayer.GetLocalPoses(buffer)` writes
    the composited LOCAL poses (the crossfade result before hierarchy composition) so a `LayeredAnimator` can take
    the locomotion crossfade as its base layer.
  - `AnimationSampler.SampleBlendInto(skel, samples, into, scratch)` samples a weighted set of `ClipSample(Clip, Time,
    Weight)` values, with `Time` in clip seconds, into one per-node local pose. It is a running normalised lerp
    through `JointPose.Lerp`, so the weights need not sum to one, and one positive-weight sample is bit-identical to
    `SampleInto`. Zero-weight samples are skipped, and when every weight is zero `into` keeps what it held. `into`
    and `scratch` are distinct buffers of `Skeleton.NodeCount` entries. A negative or nonfinite weight, or a missing
    clip on a positive weight, throws before anything is written. The call allocates nothing.
  - `Animation.Inspection.PoseProbe` samples a clip without a GPU and exposes each skeleton node's model-space
    matrix or position by node index or retained name. `SampleClip` takes a closed normalised phase, with phase `1`
    preserving the authored end key. `SampleClipAtSeconds` clamps to the authored time range. `SetLocals` inspects
    a caller-supplied local pose. Composition covers every node in the supplied `Skeleton`, including non-palette
    nodes in a code-built skeleton. A glTF-loaded child socket survives only when it is a zero-weight skin joint,
    which places it in the bone palette. The loader otherwise retains only skin joints and their ancestors.
  - `Animation.Inspection.FootPlant.Measure` samples one or more named feet over looping phases and returns the
    lowest sole height, its first phase, and the largest horizontal slide within a circular stance run. Supply the
    clip's forward `+Z` stride in metres so an in-place backward-moving foot is inspected in travel space. All-stance
    clips anchor their single run at phase `0`.
  - `Animation.Inspection.SegmentClearance.Min` samples a node-mounted segment against named-node `Capsule` axes
    over the closed phase range. Its signed result is positive for separation, zero for contact, and negative for
    penetration. Segment endpoints, capsule radii, and results are model-space metres. Both measurements require
    finite geometry and at least two samples, and run without a mesh, graphics device, or test framework.
  - `Animation.Inspection.ClipHygiene.Check` checks allowed nodes, translation policy, scale channels, raw
    quaternion units, key-time order, key density, loop continuity, and unresolved targets. Findings have stable
    rule identifiers, invariant details, and deterministic track, rule, key, and loop ordering.
  - `Animation.Inspection.ClipReport.Write` emits a canonical LF-terminated text snapshot in caller clip and phase
    order. Each phase contains every node's sampled local rotation in skeleton order, followed by requested
    model-space positions. Phase `1` preserves the authored end key. Names are escaped and floats use invariant
    fixed-six precision, making repeated UTF-8 encodings byte-identical.
  - `Animation.Inspection.PoseBlend.BlendInto` blends one caller-owned local pose buffer toward another. Its finite
    global weight is multiplied by an optional `BoneMask` per node and clamped to `[0, 1]`. Zero effective weight
    leaves the destination exactly unchanged, unit effective weight copies the source exactly, and intermediate
    weights lerp translation and scale while rotation follows the normalized shortest spherical arc. Warmed calls
    allocate no managed memory and need no mesh, graphics device, or test framework.
  - `Animation.Inspection.PoseBlend.AddInto` layers an additive pose onto a caller-owned local pose buffer. Each
    node adds its sample's offset from its reference in the joint's local frame. Rotation composes
    `destination * slerp(identity, inverse(reference) * sample, w)` along the shortest arc, and translation and
    scale add `(sample - reference) * w`. The finite weight, optional `BoneMask`, and `[0, 1]` clamp follow
    `BlendInto`. A destination equal to the reference at unit weight reproduces the sample. `LayeredAnimator`'s
    additive layers compose in the same order. Warmed calls allocate no managed memory.
  - `SkeletonContract` / `ContractJoint` state a skinned body's named joints, each with its parent and whether it
    deforms the skin, the root first and each parent before its children. Construction refuses an empty table, an
    unnamed or repeated joint, a first joint with a parent, a second root and a parent declared after its child.
    `SkeletonContractArgumentException.Reason` and its joint identifiers describe the refusal.
  - `ContractJointMap(skeleton, contract, stance, stanceClipName)` checks a loaded skeleton against a contract. It
    refuses more nodes than `SkinningMath.MaxBonesPerDraw`, two nodes of one name, and a contract joint that is
    missing, misparented or, other than the root, outside the skin. Unnamed nodes are left alone. The base is an
    optional one-key stance clip or the bind rest. A stance must carry `stanceClipName` (`stance` by default), key
    each track once, animate contract joints only and carry no scale track. `BaseLocal`, `BaseWorld`,
    `ParentBaseInverse` and `BodyAlignment` expose the base frames, and the frame accessors refuse a node outside
    the contract. `BodyAlignment` pairs with `BoneSocket.ComposeRigid` to seat a piece authored in the body's axes.
    Its homogeneous component stays exactly one when general inversion rounds it for oblique base axes.
    `SkinAtBase` deforms a skin to the base on the CPU and allocates, so call it at load. The three
    `ContractJointMap` exception types share `ContractJointMapRefusal` and carry node, joint, parent and clip
    identifiers. See [Animation refusals](#animation-refusals).
  - `ClipRefusals` words a skin loader's clip refusals one way, naming the clip, the rule and the joint. `Only`
    throws `ClipAdmissionArgumentException` with `DuplicateClipName` and `ClipName` on a second clip of one name.
    `NoLength`, `Unkeyed`, `Uncovered` and `Breach` return null for a clean clip and a message otherwise, so a
    loader chains them with `??` and throws the first. They cover a clip of no
    length, a required rotation or translation left unkeyed, a stance channel left unkeyed on the nodes a filter
    takes, and the first `ClipHygiene` finding. `Unkeyed` throws `ClipAdmissionArgumentException` with
    `RequiredJointMissing` and `JointName` for a required joint the skeleton lacks.
  - `SkinnedGrounding.MinimumY(vertices, inverseBind, palette, model, scratch)` returns the lowest world y of the
    DEFORMED skin, so a crouched or striding body can be set down on its ground. The caller lends one `Vector4`
    scratch entry per bone and the call allocates nothing. An unweighted vertex draws through the model alone, as
    the shader does. An empty skin returns positive infinity.
  - `MomentSchedule` / `MomentScheduleOptions` / `MomentFamily` / `Moment` / `MomentSide` schedule a standing
    body's idle moments as a pure function of its id and the clock. The clock is cut into slots that each hold
    one moment or none, with quiet ends, an empty share, a cap on empty runs and a salt. A family is drawn by
    weight, and a mirrored family plays left or right with even odds. `At(seed, seconds)` allocates nothing, and
    `At(seed, seconds, stoppedAt)` skips a moment that began before the body last stopped. `Moment.None` is the
    default value. Construction throws `MomentScheduleArgumentException` with `MomentScheduleRefusal` and
    option or family identifiers. See [Animation refusals](#animation-refusals).
  - `LayeredAnimator` / `AnimationLayer` / `BoneMask` / `LayerMode` - N animation layers composited into one final
    skeleton pose: a base locomotion layer below, masked `Override` / `Additive` action layers above (attack while
    running). Each `AnimationLayer` is a clip + its own looping playhead + a blend weight + an optional `BoneMask` +
    a `LayerMode`. `BoneMask` is per-node weights 0..1 (`BoneMask.Full`/`.Empty`, `BoneMask.Subtree(skel, root, w)`
    for "this bone and all descendants at weight w" - the upper-body-action shape). The root may be a node index or
    a retained glTF name. `BoneMask.ForJoints(skel, jointNames, w)` weighs a named joint group without its
    descendants and refuses a name the skeleton lacks with `BoneMaskArgumentException`,
    `BoneMaskRefusal.JointNameMissing` and `JointName`. Override lerps toward the layer
    pose by `weight x mask`. Additive applies the clip's delta from its first frame (the reference), scaled by
    `weight x mask`: the rotation delta is both EXTRACTED and APPLIED in the joint's LOCAL frame
    (`delta = inverse(reference) * sample`, applied as `base * delta`), so a base equal to the reference reproduces
    the clip's authored pose exactly. Translation and scale add componentwise (scale as an offset, so unit scale is
    a no-op). `SetBaseLocals` sets an external base (the locomotion
    crossfade) the stack composites over instead of the rest pose. Zero layers is the rest pose and a single
    full-weight unmasked Override layer is byte-identical to the single-clip path, so existing skinned rendering is
    unchanged until a game adds a layer. Rotation blending matches the crossfade (shortest-arc slerp +
    re-normalize). Steady-state `Update`/`GetBonePalette` allocate nothing.
  - One-shot and held actions - `LayeredAnimator.PlayAction(clip, mask, fadeIn, fadeOut, speed, mode, hold)` ->
    `ActionHandle` plays a clip as a masked action over the base: fade in, then (default `hold: false`) play through
    and fade out overlapping the clip tail and auto-retire, or (`hold: true`) stay at full weight looping the clip as a
    persistent masked pose (a drawn-weapon arm idle) until `Cancel`. `Cancel(handle)` fades an action out early from its
    current weight (no pose pop) and retires it. Slots pooled + reused, so repeated actions allocate nothing. A held
    action played first sits below later one-shot actions, which composite over it and fall back to it as they retire.
    `AnimatedCharacter.PlayAction` / `CancelAction` wrap this over the locomotion base (the byte-stable single-player
    path when no action is live). Callable on a remote character's brain too (no ownership state) -
    `ReplicatedCharacterAnimators.BrainFor(id)` reaches it.

Render3D references the GPU seam and uses the engine's native glTF reader. The application selects a GPU
backend. [Dependency seams](../docs/DEPENDENCY-SEAMS.md)

## Host coverage sidecars

`HostCoverageMapJson.Read(utf8, identity)` reads strict host coverage format 1 or 2. `HostCoverageMap`
owns the exact host GLB SHA-256, welded surface topology, region triangle roles and strengths,
fixed refinement levels from 1 to 4, and authoring labels. Map and region collections are immutable
snapshots in canonical order, so their contents stay consistent with the map's cached digest.
Limits are 32 regions, 65536 source render vertices and 65536 referenced triangles.
Regions are disjoint, and a surface may have positive strength in only one region. Source-dependent
checks, including core and collar strength requirements, belong to the binding layer with the GLB.

A region built with the `childRoles` overload holds `CoverageChildRole` overrides, exposed sorted by
source triangle and cell as `ChildRoles`. Each gives the opposite of its parent range role to one cell
of a triangle the region owns. `CoverageChildCells` is the only definition of cell numbering: a
triangle at level `n` has `n * n` cells, and `Get(level, cell)` returns their corners as integer
barycentric weights over 12 in the source corner order. A level must equal the triangle's effective
refinement level, which is 1 when no refinement range names it. Overriding every cell of a triangle
refuses, because the parent role should change instead, so a triangle takes at most 15 overrides and
a region or map at most 65536. The rules refuse with `ChildRoleCapacity`, `ChildRoleOutsideRegion`,
`ChildRoleLevelMismatch`, `ChildRoleCell`, `DuplicateChildRole`, `ChildRoleSameAsParent` and
`ChildRoleCoversTriangle`, with the declared `Level` and `Cell` among their identifiers. The
three argument constructor means no overrides.

Format 2 is format 1 plus an optional region member `childRoles`, written after `strengths`. Each
entry groups the cells of one source triangle:
`{"mesh":0,"primitive":0,"triangle":2,"level":2,"cells":[1,2],"role":"core"}`. The reader accepts
entries in any order and a triangle split over several entries, and refusal paths name the source
entry and cell position, such as `$.regions[1].childRoles[0].cells[1]`. A well formed `childRoles`
in a format 1 document refuses `UnknownMember`, and preflight bounds and shape checks on its contents run
first. An empty `childRoles` or `cells` array refuses `ChildRoleCapacity`
with `Count` 0, and preflight bounds a region at 65536 entries and an entry at 15 cells. A format 2
document with no child roles refuses `UnnecessaryFormatVersion`, because it would write back as
format 1. `FormatVersion` stays 1 and `ChildRolesFormatVersion` is 2.

`Write(map)` emits canonical UTF-8 with fixed member order and normalized signed zero. It writes
format 1 unless some region has child roles, and then format 2 with one `childRoles` entry per
triangle in ascending order, cells ascending. `SemanticSha256(map)` hashes
`KhaozEngine.HostCoverageMap/1\n` or, for format 2, `KhaozEngine.HostCoverageMap/2\n`, followed
by the canonical bytes, independently of source whitespace, member order or array order. A map
without child roles keeps its format 1 bytes and identity. A map with child roles has a different
identity from the same map without them, so a recession table or equipment companion pinned to one
does not bind to the other.

`HostCoverageDataException` derives from `MalformedDataException` and exposes the public
`HostCoverageRefusal Reason`, caller `Identity` and rooted JSON `Path`. Count refusals include
`Count` and inclusive `Limit`. Region, surface and source-ordinal identifiers accompany the
relevant refusal, and wrappers preserve those fields and their typed inner reason. Paths name
source JSON positions even when the model sorts its entries. Streaming preflight bounds arrays
before DOM allocation and refuses duplicate or unknown members before reading their values.
Core strength, collar strength, refinement level, overlap and each capacity rule have distinct
reasons. Null arguments and a blank caller identity retain BCL exceptions.

Unknown names of at most 64 decoded UTF-16 code units retain their complete `MemberName` and
member `Path`, independent of UTF-8 or Unicode-escaped spelling. Longer names have null `MemberName`,
`MemberNameOmitted = true` and the actual containing-object `Path`. Diagnostic decoding uses a fixed
buffer and never publishes a fabricated name or a partial name.


`GltfLoader.LoadSkinnedPartsWithMaterials(glb, identity, hostCoverageMap)` authenticates the exact
host bytes and binds the map to immutable `CoverageSourceTopology`. Source mesh, primitive, vertex
and triangle ordinals survive material grouping. Each mesh's optional `Coverage` is a
`HostCoveragePart` with its source material slice, source triangles and a fingerprint of decoded
vertices, indices, inverse binds, rest transforms and skeleton data. `Matches(mesh)` detects changed
source data and a different skeleton owner. Programmatic sources bind through `HostCoveragePart.Create`,
which requires a bijection from source vertices to decoded material-slice vertices.
The coverage importer supports linear-blend skinning and requires one compatible skin.

Annotated `Scene3D.LoadSkinnedMesh` uploads retain independent copies of vertex, index, bind,
rest-pose and skeleton arrays. Later caller mutations cannot change the uploaded CPU skinning
source, bounds or coverage identity. Individual upload overloads remain available. Complete-host
binding uses the internal `GltfSkinnedMeshPart.ValidateCoverageParts` admission helper and must
include all material slices from one source/map owner and one skeleton owner. Its
`MissingMaterialSlices` refusal carries an owned, ascending slice inventory plus `Count` and
inclusive required `Limit`. Duplicate and mixed-source slices, changed meshes and incompatible
skeletons have separate host refusal reasons. Empty submissions require the expected host evidence
so the same helper can name every missing slice.

`CoverageRefinement.Build(source, map)` compiles a fixed conforming surface. It validates affected
source topology, full core strengths and zero region-boundary strengths, then unions canonical
rational edge splits across material seams. Refinement levels are 1 through 4. Both predicted final
totals must be at most 65536 before final render arrays are allocated. Immutable vertex, triangle,
material-range and position-recipe views retain source ownership. Skin original vertices first,
then use `Interpolate` or `TryInterpolate` on that posed source. Original attributes copy exactly,
including protected vertices. Shared position groups use one canonical recipe. A refused
`TryInterpolate` leaves its destination untouched and returns `CoverageFailure`. The checked
`Interpolate` wrapper throws `CoverageInterpolationStateException` with the same `Failure` and
public `Reason`, preserving its `InvalidOperationException` base.

Each refined triangle starts as one cell of its source triangle's level lattice. `GetChildCell(t)`
returns that origin cell in `CoverageChildCells` numbering. A conforming split from a finer
neighbour cuts a cell into pieces, and every piece keeps its origin cell. A refined triangle takes
its origin cell's child role when the region overrides that cell, and its parent range role
otherwise. Overrides change only these role words. Vertices, indices, position recipes and edge
splits are those of the same map without overrides, and a map without overrides keeps its
refinement identity. Each source corner contributes nonzero barycentric weight to at least one vertex
of every lattice cell, so a core cell has full interpolated strength only when all three corners have
strength exactly 1. Binding refuses a core child role on any other parent with `ChildCoreStrength`,
naming the region, the first such corner's `SurfaceId`, the triangle ordinals, `Level` and `Cell`.

The internal headless `CoverageCarryReference.TryCarry` applies a selected recession table row to
the current source-skinned, fixed-refinement surface. `CoverageCarryUniforms` composes inverse
binds with the current palette and derives each current command's model-space recession direction
from the coverage frame and inverse actor frame. This preparation evaluates no posed geometry.
Commands retain their structured host, equipment and command refusal context. No exact
conformation, face correction, runtime membership check or certificate workspace is involved.

Carry uses the retained scalar binary32 graph. Every operand and result at or below the smallest
normal magnitude is flushed to signed zero, including the smallest normal itself (inclusive B38).
Scalar multiplication and subtraction round separately. At full transition weight the stored
scalar is applied directly. Other nonzero weights multiply the stored scalar once. Active aliases
use the selected representative's current position. Protected vertices, inactive regions, zero
recessions and either zero weight sign retain their own current before records. Numeric position
equality also preserves the entire before record. Moved records regather current normals and
tangents in frozen corner order, preserving absent authored directions and tangent W.

`CoverageCarryScratch` reserves all source, refined and gather storage cold. Warm palette
preparation, carry and holes allocate no managed storage. Entry `-1` successfully publishes the
current uncovered pose. Other application refusals leave caller output untouched. `TableHole` is
the preparation refusal for a missing state row, allowing explicit submission of the ordinary host.
`TableIdentityMismatch` distinguishes an incompatible table layout. The internal carry entry point
checks group counts and representative ownership. Complete digest authentication belongs to host
binding before application, including the configuration, refinement, arithmetic and state schema.

`GltfLoader.LoadCoverageSource(glb, identity)` records the rigid importer's displayed, welded
positions for every node occurrence without decoding texture pixels. Rigid triangle-corner records
are distinct from final refined host vertices and may outnumber them. Their snapshot is bounded by the supplied position count,
while the 65536 output limits belong to fixed host refinement.
`CoverageSupportSurface.Compile(source, inwardFaces,
coverageLocal)` validates a single-valued convex support sheet with at most 1024 inward triangles
and 256 boundary edges. Its immutable source and bounds trees support cold height and boundary
queries. Offline construction and certification live in [Coverage.Verify](../tools/Coverage.Verify/README.md),
distributed as the `KhaozEngine.Coverage.Tool` dotnet tool with command `ke-coverage`.
Its `version` command records the engine and carry arithmetic contract versions used by verification.
A queryable open sheet is distinguished from an inward sheet of a closed displayed solid.
Approximate compatibility queries do not certify clearance. An uncertifiable finite
`NearestBoundary` query throws `CoverageGeometryArgumentException` with `Reason`, source `Identity`
and query `X` and `Y`, preserving its `ArgumentException` base.

`CoverageGeometryDataException` derives from `MalformedDataException`. Its public
`CoverageGeometryRefusal` distinguishes invalid source provenance, source ownership, triangle
ranges, final refinement capacities and support validation rules. `Identity` names the caller's
source. Capacity reasons carry observed `Count` and inclusive `Limit`. Source-vertex and triangle
checks carry the relevant ordinals. Binding refusals use `HostCoverageDataException`, with region,
surface, source ordinals or `MaterialSlice` where relevant. Existing typed glTF and index refusals
keep their original families. Caller parameter checks remain BCL exceptions.

## Recession table assets

The living [equipment coverage guide](../docs/EQUIPMENT-COVERAGE.md) owns the end-to-end consumer,
offline verification and acceptance contract, with a directly compiled public example. Verification at
samples is not a continuous proof. The native correctness and cost units have accepted evidence, and
that guide records it with its limits.

`CoverageRecessionTable.Create(identity, representatives, entryMajorRecessions, states)` owns deep
copies of its spans, sorts the state index by unsigned `CoverageStateKey.Value` and refuses duplicate
keys. `Entry(index)` borrows one immutable binary32 row. Every row shares the same representative
array. Scalar storage is four bytes per group per entry, before other table and runtime storage.
Representatives may be -1, and host binding
validates their upper bounds and group ownership against actual topology. At least one group is
required. Zero entries and an empty state index are valid.

`TrySelect(key, out entryIndex)` performs an allocation-free binary search. Key zero is valid.
Both a missing key and an explicit entry -1 return false with output -1. The consumer owns the
state schema. The engine does not evaluate geometry or infer animation bins during lookup.

`CoverageRecessionIdentity` carries six lowercase SHA-256 digests in this order: exact host bytes,
semantic host map, complete authored equipment configuration, fixed refinement, carry arithmetic
and consumer state schema. Configuration covers sorted authored part and command IDs, exact
attachment and companion identities, command values, static local/socket/body-alignment transforms
and host contract bindings. Actor incarnation IDs, frame IDs, current palettes and world/model poses
are excluded, allowing actors to share a table. Refinement covers source ordinals and recipes.
Arithmetic identifies the carry algorithm. Contract version 2 keeps position arithmetic and its actor
failure decisions exact. Direction operations are native with precise cancellation-sensitive math.
Bad normals and tangents recover per vertex from the finite uncovered current-pose direction, then
the authored direction, then unit Z (normal) or unit X (tangent). Generated vertices use the first source
corner for recovery inputs. Handedness and tangent absence retain their rules. A rare degenerate case
shows a locally odd shaded spot instead of changing the whole character. Covered positions remain.
The `2e-5` direction tolerance is conditional on the well-conditioned forward-error envelope in the
[equipment coverage guide](../docs/EQUIPMENT-COVERAGE.md#assets-and-shared-identity), not universal.
Degenerate-band CPU/GPU directions need only be finite, with identical positions.
CPU non-degenerate arithmetic stays exact and uses the same local recovery policy. Sample verification
no longer creates holes solely for direction problems. Exact geometry certification, whole-skin depth,
table layout, five stages, slots and overflow preflight are unchanged. The cost limit is at most 1.3 ms
added GPU time at 32 actors on a Tesla T4. Earlier descriptor identities require rebuilding. None have
shipped.
Digest producers hash numeric inputs explicitly in
little-endian order, never as native-layout struct bytes. This asset codec stores digests rather
than deriving or verifying them against source content.

`CoverageConfigurationIdentity.Compute(items, inverseBind)` is the shared cold producer for runtime
and offline tooling. Each `CoverageConfigurationItem` carries exact attachment and companion digests
and `CoverageConfigurationPart` values. It sorts items by those ordinal digests and parts by unsigned
ID. The versioned domain, length-prefixed UTF-8 strings, explicit little-endian counts and IDs, and
row-major binary32 matrix words preserve authored socket, body alignment and inverse-bind values.
Paths, configuration JSON formatting, current poses, incarnations and transition weights are excluded.

`Scene3D.CreateHostCoverage` admits a complete uploaded annotated host before returning an actor-owned
`SkinnedHostCoverage`. It calls the shared complete-material validator against immutable upload evidence
and checks the table digests, group count, representative upper bounds and group ownership. Equipment
binding also checks the representative activity vector against the complete configured command regions.
Host admission uses `HostCoverageDataException`, including missing-slice inventories and
`HostHandleOwnershipMismatch` with `HandleIndex` and `HandleGeneration`. Table admission uses
`CoverageTableDataException` with `HostIdentityMismatch`, `GroupCountMismatch`,
`RepresentativeOutsideTopology` or `RepresentativeGroupMismatch` and the applicable group/value.

Scene-issued `SkinnedMeshHandle` values carry an opaque process-unique scene stamp. Default value
equality includes it. The two public constructors produce unowned handles. Ordinary draw paths keep
their existing slot/generation behavior, while coverage admission requires the exact issuing stamp.
`SkinnedInstanceDraw.Coverage` and `RigidInstanceDraw.Coverage` carry opaque borrowed preparation tokens.
Forward those descriptors with the captured palette and transforms. Altered or stale tokens throw
`CoverageFrameStateException` with `StaleFrame` before any queue or palette write. The optional
[attachment coverage adapter](../KhaozEngine.Attachments.Render3D/README.md#table-coverage-preparation)
provides complete equipment snapshots and the explicit uncovered-current-pose fallback contract.

The internal `CoverageCarryBatch` records five [compiled compute dispatches](../docs/SHADERS.md#coverage-carry)
with the precise position policy: current-pose skinning,
frozen refinement and scalar transport, face basis construction, ordered attribute gathering,
then final publication with tight bounds. Uncovered records are complete before refinement reports a
failure. Gathering writes private complete candidates and actor error flags. The final dispatch reads the
completed actor-wide position decision, so a position failure selects uncovered records for every vertex.
Normal/tangent failures remain local and cannot write that flag.
It cannot mix moved and uncovered output or publish stale scratch words. Actors sharing a table share one immutable topology,
representative vector and entry-major scalar upload. Warm recordings upload current frame uniforms,
selected row offsets and reset bounds/error words. No runtime recession constructor, exact correction,
filtered policy, certificate, membership check or synchronous readback participates.

CPU preparation first applies a conservative overflow preflight to the composed palette. A cold source envelope
and the actual maximum absolute weight sum bound each bone's skinned coordinates in double precision, with
rounding headroom and a fixed `2^20` ceiling. It does not assume the four weights sum to exactly one. Raw
directions and unchanged attributes also remain bounded, so normalization and generated-record intermediates
stay finite. Nonnegative barycentric coefficients sum to twelve before division and cannot expand the exact
coordinate envelope. `UnsupportedTransform` refuses an unsafe palette before carry dispatch and takes the
existing ordinary-current-skin route. This can conservatively refuse a finite CPU-reference result. No clamp
or substitute pose is applied. GPU error publication is a defence over admitted finite uncovered records.

Output storage reserves `D + 2` equal slots per actor, where `D` comes from
`GpuRetireQueue.FramesInFlightFor(device)` at the first cold reservation. Pending output cannot alias
committed or retained output. Successful submission commits the pending slot and retains its predecessor
through the reader's completion. Abandonment releases only pending output. A later queue fence can prove
earlier submissions whose completion retention was unavailable. Polling never waits and never frees the
committed slot. Cold growth preserves the old buffer through a history lease and records a migration copy,
without changing submitted history when that recording is abandoned. The batch is one aggregate
`IGpuFrameCompletionConsumer`. `Scene3D.BeginFrame(submission)` joins the host recording.
Queue all descriptors, then call either existing `PrepareFrame` overload before opening the host list.
Coverage uses one scene-owned submission participant for every actor, so the default participant capacity
of eight admits 32 actor histories alongside other participants. Full participant storage selects ordinary
current skin and commits no actor history. Because that recording cannot report its outcome to the scene,
subsequent coverage conservatively seeds correspondence again. A full completion ring does not prevent
registration or logical history commit. Coverage polls completions at scene begin without waiting.
`Begin()` without a host submission retains the ordinary route.

Every material slice of an admitted actor reads one final indexed surface in colour/depth, temporal motion,
directional cascades, point shadows and full/visible outlines through the
[bundled pulled coverage programs](../docs/SHADERS.md#pulled-coverage). `UseGpuSkinning` continues to select the
ordinary route, while admitted coverage uses the common surface on either setting. Per-draw model, tint,
material, dissolve and complement stay with that actor and material slice. Ordinary GPU skinning and
coverage use disjoint header windows within one recording, so a later actor cannot replace an earlier
draw's model or material. Pulling bindings keep the slot assigned during preparation separately from
compacted instance data. Removing an earlier actor, material or outline part after preparation cannot
move a surviving draw onto another table group's index binding. Point shadows retain their
existing first-request frame without an atlas. `DrawSkinnedOutline(group, draw, palette)` forwards the frozen
coverage descriptor with its model and dissolve state. Preparation shares the existing once-per-frame latch
and bound-water target validation. Matching coverage draws after preparation refuse with `StaleFrame`. Expiring a borrowed token does
not rewrite or discard the snapshot already admitted for that frame. A removed host or equipment mesh is detected before
ordinary draw classification, so surviving ordinary slices can still render. Cascade culling reduces
coverage bounds by the render origin, while camera and point-light culling stay in absolute space.

An explicit or missing table key returns `TableHole` from preparation. Submit each ordinary current host
slice with the same actor motion key and exact scene-issued host handles. Only this frame's registered
actor/handle pairs enter the fallback publisher. The actual submitted palette and model are frozen and
preflighted again. Once a fallback draw is captured, later host preparations refuse `StaleFrame`
instead of replacing that pose. With a usable pipeline and safe slot, entry `-1` runs the same five kernels, with no CPU
skinned upload and no recession. Publication chooses every word of the uncovered current record, even if
the candidate path succeeds. Merely refusing preparation without subsequently drawing records no surface.

Actor history stores the selected entry or explicit raw entry, final slot, absolute model, view identity
and configuration correspondence together. Only successful host submission commits it. Abandonment and
submission failure discard pending history. A submission exception can follow partial device submission,
so its output slot remains quarantined until completion or a later queue proof. Explicit abandonment
releases it through the completion consumer's unsubmitted-discard callback. Without a retained fence,
that candidate is conservatively held for a later proof. Motion reads the previously submitted final surface across
entry changes and covered/raw transitions, never a surface reconstructed with the current entry. Missing
submitted frames, actor incarnation changes, configuration changes and view changes seed previous from
current. Origin rebasing keeps the absolute model and surface correspondence.

No compute, completion fences or precise pipeline support is a sticky device refusal. Such a batch never
publishes coverage, and ordinary drawing and ordinary motion history remain active. A transient or per-actor
refusal, including unsafe raw palettes or exhausted slots, draws ordinary current skin without waiting.
Only an actual ordinary main, cascade, point or outline draw records a discontinuity on successful
submission. Visibility retention by itself does not count. In particular, a shadow-only candidate for a
static point row whose rebuild budget schedules no row preserves its submitted history. After a submitted
discontinuity, the former slot
stays retained until completion is proven, and the next covered draw seeds previous from current for one
frame of camera-only motion. Abandonment preserves the former history. `CoverageFailureFor(actor)` exposes
the current scene-side typed refusal and its identifiers. Earlier binding-level refusal details remain on
the binding's returned failure. Actor disposal releases history through retirement, and completed actor
reservations can be reused by compatible cold replacements without growing surface storage.

Cold coverage preparation queues each complete compiler batch before an explicit CPU-only readiness join.
The graphics owners are all constructed before their joins, including shadows and outlines. Only then are
readiness and host publication advertised. New output variants follow the same transaction, after the
scene has queued every renderer for that output rebuild. For carry, the batch also realizes each
compute shader before committing its candidate. Failed or replaced owners are disposed before use
or retired behind completion when an earlier frame may reference them. Ready warm frames reuse their programs.
Graphics and carry use the same [coverage refusal policy](../docs/EQUIPMENT-COVERAGE.md#runtime-carry-refusal-and-history).
Capability and native pipeline refusals take the ordinary-skin route. Bundled source and layout
failures propagate with their diagnostics, including when deferred target sizing joins a variant.

Missing compute, completion fences or precise pipeline support returns `UnsupportedAdapter`. Exhausted
reservations or output slots return `CapacityExceeded` with counts and limits. Both select ordinary current
skin at the scene integration boundary. Headless layout and lifetime checks do not establish native device
output, synchronization or performance. In particular, reading the previous surface across submissions
still requires the separate Vulkan synchronization-validation proof.

`CoverageRecessionTableBinary.Read(bytes, identity)` and `Write(table)` use KERT format 1. The
212-byte header contains ASCII `KERT`, uint32 version 1, six raw 32-byte digests and uint32 group,
entry and state counts. The payload contains int32 representatives once, entry-major float32 words,
then sorted `(uint64 key, int32 entry)` records without padding. All numeric words are little-endian.
Either zero sign and positive subnormals roundtrip bit-for-bit. Nonfinite or negative nonzero
recessions refuse, including negative subnormals regardless of the CPU's denormal mode.

The reader checks managed count capacity and the complete checked byte length before allocating
table arrays, then validates all records before taking ownership. It rejects zero groups,
truncation, trailing data, invalid representatives, duplicate or unsorted keys and entry indices
outside `[-1, EntryCount)`. Programmatic creation additionally refuses incomplete scalar rows and
malformed identity digests. No partially validated table is published.

`CoverageTableDataException` derives from `MalformedDataException` and carries a public
`CoverageTableRefusal Reason`. Binary refusals include caller `Identity` and `ByteOffset`, which
names the offending field, first missing byte or first trailing byte. Applicable records carry
`GroupIndex`, `EntryIndex`, `Key`, `StateIndex`, `Representative` and exact `ScalarWord`.
Unbound table creation refusals have null `Identity` and `ByteOffset`. `MemberName` identifies malformed
digest or count fields, `FormatVersion` preserves an unsupported unsigned version, and capacity
refusals include `Count` when representable plus the inclusive managed `Limit`. State indices
from creation refer to canonical sorted order. Messages are developer prose, never the contract.

## Mesh import and prop refusals

Messages remain developer prose. Branch on `Reason` and read the structured identifiers below.
`MeshIndexStateException`, `GltfImportStateException` and `PropLoadStateException` derive from
`InvalidOperationException`. `PropLoadArgumentException` derives from `ArgumentException` and preserves
`ParamName`. `GltfImportDataException` derives from `MalformedDataException` in Primitives because
`InvalidDataException` is sealed. Catch `MalformedDataException` to handle malformed data across families.
Every constructor of these concrete family types requires a reason.

| MeshIndexRefusal | Refused input | Identifiers |
|---|---|---|
| `SourceIndexOutsideVertexCount` | A source index outside its primitive's vertex domain | Raw `Identity`, `Index`, `VertexCount`, optional `EntryId` and `PartIndex` |
| `RebasedIndexOverflow` | An index whose rebased value cannot fit an unsigned index | Raw `Identity`, `Index`, `VertexCount`, `BaseIndex`, optional `EntryId` and `PartIndex` |

| GltfImportRefusal | Refused input | Identifiers |
|---|---|---|
| `ValidationFailed` | Strict import validation after the index preflight | `Identity`, original `InnerException` |
| `MalformedModel` | Malformed imported model data, including truncated GLB bytes and invalid JSON | `Identity`, original reader or importer `InnerException` on `GltfImportDataException` |
| `NoTriangles` | A rigid import without triangle geometry | `Identity` |
| `NoSkinnedMesh` | An import without usable skinned geometry | `Identity` |
| `SkinJointLimitExceeded` | A skin above the renderer joint limit | `Identity`, `JointCount`, `MaximumJointCount` |
| `SkinJointIndexOutsideRange` | A vertex influence outside the imported skin joint count | `Identity`, `JointCount`, `BoneIndices`, `VertexIndex`, `PartIndex` |
| `ExternalImageInByteImport` | An image URI other than a data URI in a byte load of a flattened skinned mesh with maps or animation clips | `Identity`, zero-based `ImageIndex` on `GltfImportDataException` |

| PropLoadRefusal | Refused input | Identifiers |
|---|---|---|
| `AssetLoadFailed` | A prop source that cannot be loaded | `EntryId`, `Path`, original `InnerException` |
| `DeclaredHeightOutsideRange` | A declared height outside the validation band | Optional `EntryId`, `HeightMeters`, `MinimumHeightMeters`, `MaximumHeightMeters` |
| `NoMeasurableHeight` | Degenerate geometry with no measurable vertical extent | Optional `EntryId`, `RawHeight` |
| `ScaleOutsideRange` | An implausible raw-to-declared normalization scale | Optional `EntryId`, `Scale`, `HeightMeters`, `RawHeight`, `MinimumScale`, `MaximumScale` |
| `MaterialPartsEmpty` | Normalization without material parts | `PartCount`, `ParamName` on `PropLoadArgumentException` |

Direct normalization has no manifest entry, so its `EntryId` is null. Loader `Identity` values are raw paths or
caller identities, never the surrounding diagnostic prose. Skin `VertexIndex` is local to its decoded material
part, and `PartIndex` is zero-based. Plain null and identity parameter checks retain their BCL exceptions.

## Animation refusals

These exceptions carry a non-nullable `Reason`. Messages are developer prose. Argument-family types derive from
`ArgumentException` and preserve `ParamName`, including null where the original guard had none. Unrelated null
and scalar index checks keep their BCL exceptions.

`SkeletonArgumentException` and `SkeletonStateException` share `SkeletonRefusal`. The state type derives from
`InvalidOperationException` and is raised lazily by name lookup for duplicate non-empty names. `KnownNames` is
an owned read-only snapshot of the non-empty names, copied when set.

| SkeletonRefusal | Refused input | Identifiers |
|---|---|---|
| `NodeArrayLengthsMismatch` | Node arrays with different lengths | `ParentCount`, `RestCount`, `LogicalIndexCount` |
| `NameCountMismatch` | Name table length differs from node count | `NameCount`, `NodeCount` |
| `JointNameMissing` | Required name absent from the skeleton | `RequestedName`, `KnownNames` |
| `LocalPoseCountMismatch` | Compose pose buffer length differs from node count | `ActualCount`, `ExpectedCount` |
| `BonePaletteCountMismatch` | Compose palette length differs from bone count | `ActualCount`, `ExpectedCount` |
| `DuplicateNodeName` | Ambiguous non-empty name lookup | `NodeName`, `FirstNodeIndex`, `DuplicateNodeIndex` |
| `InvalidParent` | Composing a node whose parent does not stand before it | `NodeIndex`, `ParentIndex` |

`SkeletonContractArgumentException` carries `SkeletonContractRefusal` for the joint-table policy.

| SkeletonContractRefusal | Refused input | Identifiers |
|---|---|---|
| `EmptyJointTable` | No root joint | `JointCount` |
| `JointUnnamed` | Null or empty joint name | `JointIndex`, `JointName` |
| `FirstJointHasParent` | First joint has a parent | `JointName`, `ParentName` |
| `AdditionalRoot` | Another joint has no parent | `JointName`, `RootName` |
| `ParentNotDeclaredBeforeChild` | Parent has not been declared before its child | `JointName`, `ParentName` |
| `DuplicateJointName` | Repeated joint name | `JointName` |

`BoneMaskArgumentException` carries `BoneMaskRefusal` for named masks and explicit-name subtree admission.
The subtree overload using retained skeleton names forwards the `Skeleton` name-lookup refusal.

| BoneMaskRefusal | Refused input | Identifiers |
|---|---|---|
| `JointNameMissing` | Joint group names a missing joint, including null or empty names | `JointName` |
| `NameCountMismatch` | Explicit name table length differs from node count | `NameCount`, `NodeCount` |
| `SubtreeRootMissing` | Subtree root absent from the explicit name table | `JointName` |

`ClipAdmissionArgumentException` carries `ClipAdmissionRefusal`. `NoLength`, the normal `Unkeyed` finding,
`Uncovered` and `Breach` retain their returned diagnostic string contracts.

| ClipAdmissionRefusal | Refused input | Identifiers |
|---|---|---|
| `DuplicateClipName` | `Only` is given a clip when one was already taken | `ClipName` |
| `RequiredJointMissing` | `Unkeyed` requires a joint absent from the skeleton | `JointName` |

`ContractJointMapArgumentException`, `ContractJointMapKeyNotFoundException` and `ContractJointMapStateException`
share `ContractJointMapRefusal`. The lookup type derives from `KeyNotFoundException` and the state type from
`InvalidOperationException`. `Bone` forwards a missing name through the lookup type. Numerical base-frame
refusals can be reached by finite non-unit rotations and scale, so they carry joint and node identifiers too.

| ContractJointMapRefusal | Refused input | Identifiers |
|---|---|---|
| `NodeLimitExceeded` | A skeleton exceeding the skinned-draw node limit | `NodeCount`, `MaximumNodeCount` |
| `DuplicateNodeName` | Ambiguous skeleton node names | `NodeName`, `NodeIndex` |
| `ContractJointMissing` | A required contract joint absent from the skeleton | `JointName` |
| `ParentIndexInvalid` | A contract joint whose parent index is outside the skeleton | `JointName`, `ParentIndex`, `NodeCount` |
| `ParentNameMismatch` | A joint under a different parent than the contract declares | `JointName`, `ActualParentName`, `ExpectedParentName` |
| `ContractJointOutsideSkin` | A non-root contract joint outside the skin | `JointName`, `NodeIndex` |
| `ParentBaseFrameSingular` | An uninvertible parent base frame | `JointName`, `ParentNodeIndex` |
| `BaseFrameSingular` | An uninvertible rigid base frame | `JointName`, `NodeIndex` |
| `MeshSkeletonMismatch` | A mesh using a different skeleton instance | `ParamName` |
| `NodeOutsideContract` | A frame lookup for a node outside the contract | `NodeIndex`, `NodeName` |
| `StanceNameMismatch` | A stance with a different name than requested | `ClipName`, `ExpectedClipName` |
| `StanceNodeMissing` | A stance track targeting no skeleton node | `TargetNode`, `ClipName` |
| `StanceNodeOutsideContract` | A stance track on a non-contract joint | `TargetNode`, `JointName`, `ClipName` |
| `StanceScaleTrack` | A stance scale channel | `JointName`, `ClipName` |
| `StanceTrackKeyCountMismatch` | A stance channel with other than one key | `JointName`, `KeyCount`, `ExpectedKeyCount`, `ClipName` |
| `NodeNameMissing` | A name lookup absent from the joint map | `JointName` |
| `NamedNodeOutsideSkin` | A bone lookup for a named node outside the skin | `JointName` |

`MomentScheduleArgumentException` carries `MomentScheduleRefusal` for option and weighted-family admission.
`OptionValue` is a nullable double for every option, including the integer `MaxEmptySlots` limit.

| MomentScheduleRefusal | Refused input | Identifiers |
|---|---|---|
| `SlotSecondsInvalid` | A non-finite or non-positive slot duration | `OptionName`, `OptionValue` |
| `QuietSecondsInvalid` | A non-finite or negative quiet duration | `OptionName`, `OptionValue` |
| `EmptyShareInvalid` | An empty share outside the finite half-open unit interval | `OptionName`, `OptionValue` |
| `MaxEmptySlotsInvalid` | A negative empty-run limit | `OptionName`, `OptionValue` |
| `FamiliesEmpty` | A schedule with no moment families | `FamilyCount` |
| `FamilyWeightInvalid` | A non-finite or non-positive family weight | `FamilyName`, `FamilyIndex`, `Weight` |
| `FamilyLengthInvalid` | A non-finite or non-positive family duration | `FamilyName`, `FamilyIndex`, `LengthSeconds` |
| `FamilyDoesNotFitSlot` | A family longer than the space between quiet ends | `FamilyName`, `FamilyIndex`, `LengthSeconds`, `AvailableSeconds`, `SlotSeconds`, `QuietSeconds` |
| `WeightTotalNotFinite` | A non-finite sum of family weights | `TotalWeight` |

## Persistent grass and foliage

Create a `FoliageBatch` once from authored `FoliageInstance` mesh handles, transforms and stable thinning
ranks in `[0, 1)`. `Scene3D.DrawFoliage` submits it each frame with a focus and `FoliageRenderSettings`.
Creating a batch sorts and packs its instances in one call into the engine's native library, so it needs that
library with either renderer.
Transforms upload on first visibility and remain resident. CPU work selects spatial patch prefixes.
The native renderer uploads them while it prepares the first view that submits the batch, seen or not, and
`LastFoliageStats` still counts them in the first frame that shows a patch.
The vertex shader performs exact fading, wind and nearby actor bending with roots anchored at mesh minimum Y.

Wind strength is a fraction of blade height. Direction, speed and spatial frequency are configurable per
submission. `WindFadeBladePixels` stops wind on blades shorter than that many internal render target
pixels on screen and restores it fully at twice the value. It keys on projected size from the final camera
and render size, not on focus distance. A perspective camera calms distant blades first. The default
orthographic `IsoCamera3D` gives every blade the same pixel size, view height over render height, so equal
blades calm together at one zoom threshold. The height is world height over the pixel size at the root and
ignores view pitch, so the true on-screen height is about 11% lower at the default iso elevation. Zero, the
default, keeps wind at every size. Advance `Scene3D.EffectTimeSeconds` from the render clock. Supply up to
four `FoliageInteractor` positions, radii, strengths and agitation values for cosmetic bending and shiver.
Vertical separation prevents a different floor from pushing the foliage. Position must be finite, radius
finite and non-negative, and strength and agitation finite in `[0, 1]`. Strength defaults to 1 and
agitation to 0. All submission inputs are copied by value. Meshes with no material maps, zero alpha cutoff
and zero tangents on every vertex use an opaque no-map fragment. Lighting, fog, normal, depth, motion
and visibility arithmetic retain the ordinary foliage contract. Textured, MASK and tangent-bearing
meshes keep the generic fragment. The opaque resource set follows ordinary default-set replacements
when light buffers or shadow atlases change. Foliage is lit and supports material alpha
masks. It adds no collision or world state.

Ordinary and prepared foliage load their colour, motion and shadow programs from the embedded Slang
bundle. The renderer first prepares the pipelines when a draw or shadow pass needs them.
[Foliage shader layouts](../docs/SHADERS.md#foliage-colour)

`FoliageInstance(Mesh, Transform, ThinningRank, Motion = default, CastsShadows = false)` stores motion
and casting per instance. Both `default(FoliageMotionProfile)` and `FoliageMotionProfile.Blade` resolve
to the legacy coefficients, including when a profile is omitted:

| Coefficient | Meaning | Blade default | Inclusive range |
|---|---|---|---|
| `BendScale` | Interactor lean multiplier | 1 | 0 to 4 |
| `MaxLean` | Combined wind and lean cap as a fraction of instance height | 0.65 | 0 to 1 |
| `WindScale` | Wind sway multiplier | 1 | 0 to 4 |
| `Shiver` | Leaf shiver amplitude as a fraction of instance height | 0 | 0 to 0.25 |

`new FoliageMotionProfile(BendScale, MaxLean, WindScale, Shiver)` rejects non-finite or out-of-range
coefficients with `ArgumentOutOfRangeException` naming the field. Motion differences do not split
patches or add draws. Casting differences do. Each retained GPU instance is 96 bytes. Each foliage
uniform payload is 288 bytes in a 512-byte aligned slot, including current and previous agitation.
Colour, temporal motion vectors and cascade depth share one displacement function. Temporal resets
use the current state as the previous state.

Create one `FoliageAgitation` tracker per moving actor and retain it between frames:

```csharp
// Once per tracked actor, not inside the frame loop.
var agitation = new FoliageAgitation();
// Each frame, reuse the interactor array and advance the scene clock.
scene.EffectTimeSeconds += dt;
interactors[0] = new FoliageInteractor(playerPosition, 0.8f, 0.8f,
    Agitation: agitation.Update(playerPosition, dt));
```

The helper is allocation-free. Its configurable `referenceSpeed`, `settleTime` and
`teleportResetDistance` default to 2 m/s, 0.6 s and 5 m. Each must be finite and strictly positive.
Horizontal speed sets agitation, clamped to `[0, 1]`, with linear settling to rest once movement stops.
A full 3D jump beyond the reset distance resets to zero. The first sample seeds at rest. A zero frame
time rebases without changing agitation, and `Reset()` clears the value and sampled position.
`Update(position, deltaTime)` rejects non-finite positions and non-finite or negative frame times.
Shiver uses the strongest single interactor's `falloff * Strength * Agitation`, never their sum.
Its fixed angular frequency is 14 rad/s (about 2.2 Hz). It is added after the lean cap, varies across
vertices and uses the squared height weight so roots remain anchored. Zero agitation gives no shiver.

Casting is opt-in through `FoliageInstance.CastsShadows`. Cascade shadows follow animated displacement,
including the camera's wind-fade pixel scale and material alpha cutout. Casting patches are gathered
before camera culling, so off-camera foliage can shadow visible ground. An animated caster redraws the
cascade atlas every frame. Removing the last one causes one clearing render before static reuse.
Point-light shadows draw casting animated foliage at its authored rest pose through the rigid caster
path, preserving static point-shadow caching. A rest-pose proxy stream is created lazily only for
casting batches when point shadows need it, with 128 GPU bytes per casting instance. It uploads at
first use and after a render-origin change, and is retired when its batch is released. Non-casting
foliage pays no point-proxy cost.

Dispose the batch when placements change or unload. The scene owns GPU buffers and retires them safely.
Mesh handles remain caller-owned and must belong to that scene. `LastFoliageStats` reports workload and
upload counts. `CandidateInstances` includes instances the shader rejects, rather than exact visible blades.


## Admitted resource publication

`Scene3D.MeasureResourceUpload(SceneUploadData)` measures aligned vertex, outline-normal and index buffers,
full RGBA8 mip chains, water-domain bytes, expanded 96-byte foliage instances, anchor uniforms and preparation
and staging peaks. Measurement allocates the returned demand token, with no payload copies or GPU factories.
`SceneUploadDemand.RetainedCpuBytes` is a before-work upper bound for the independent survivor inventory.
`MeasureResourceUploadCapacity(description)` returns CPU and GPU capacity only. It can price unresolved foliage
mesh parts by their declared count, while the claimable `MeasureResourceUpload` path requires live mesh handles.
Capacity values cannot be used as upload claim tokens.
Detached inputs compute their digest when constructed. `PrepareResourceUpload(data, reservation)` verifies
that digest and the complete demand, then calls `ISceneUploadReservation.Claim` before preparing or allocating.
`Advance(bytes)` copies at most that allowance through bounded buffers and texture rows. A budget smaller
than the next aligned element makes no progress. A ground array writes every level of its chain, and its native mip
staging samples source texel centres bilinearly. Model material maps are the scene's resident textures (issue
#1776): the upload takes a reference per map at preparation, the first upload naming an image creates its texture,
and every upload naming it writes its level-0 rows after its own buffers, so an image a batch in flight shares is
written once. The first to finish generates the chain on the GPU in the recording its completion fence proves,
exactly as `LoadTexture` builds one. The chain counts once a submission carrying it is accepted, and not before: an
upload whose recording, End or submission fails is cancelled with the chain still owed, and the texture's next owner,
an upload or a convenience load, generates it before anything samples the texture. A convenience load counts its own
generation as soon as its submission is accepted, ahead of its drain, so a drain that fails afterwards cannot make an
upload sharing the texture generate it again. Measurement still prices every map as a full chain the upload creates,
so a demand never depends on what else is resident. A texture an upload created keeps its reservation charged until
the texture is destroyed (`SceneUploadLease`), and counts in its retained inventory. A glow
(`GltfMaterialMaps.EmissiveFactor`) owns a parameter block written with the buffers, and the material set binds the
emissive map and that block, so an admitted prop glows as the convenience upload of the same parts does.
`SceneUploadGpu` decides once, when the scene is made, what an admitted upload is made of. With the native renderer the
buffers of a mesh, its glow, its water domain and the maps it creates exist in the native renderer alone. They take the
same bytes in the same updates, and publication gives them their packet key, bounds and material as a load does. The
upload creates no managed buffer, texture or set, so the counts of the reservation describe the native objects. Ground
brings its layers with every level, its params and its sampler the same way, and its slot in the scene stays empty. Foliage
brings its plants, its patches and its anchor, and the renderer fills the block of the anchor itself.
`Ready` includes completion of the final GPU fence. Observing completion disposes the transfer-only fence and
command list, then calls `ISceneUploadReservation.TransferCompleted` to return GPU staging credit. Devices
without completion fences use the existing idle wait. Publication refuses until ready and succeeds once.
A foliage upload drops its plant rows at the end of preparation, once they are packed. `MapScene3DSink` therefore
lends its rows to preparation without a copy, while a `SceneFoliageSource` built by a caller always copies them, so
later changes to the caller's arrays do not reach the upload.
Completion releases detached inputs and all transfer-row backing storage before publication. `InputsReleased` settles CPU
to an independent inventory of surviving owner metadata, GPU wrappers, foliage arrays and both retained temporal
uniform snapshots. Compact value metadata preserves mesh bounds and material settings for publication. The ownership list
is sized for surviving objects and future publication bindings before returning credit. Preparation inputs, welding, mip workspace and CPU transfer staging do
not remain in that inventory. The original complete peak is still reserved before any preparation or factory.

Mesh publication also retains an immutable geometry authentication witness for equipment coverage. Legacy and
incremental uploads register it in the same transaction, keyed by mesh slot and generation. Publication failure,
resource detachment and legacy unload remove that entry. The resource inventory reserves a conservative 384-byte
CPU allowance per mesh for the witness, digest and index metadata. No source geometry arrays survive for it.
Its earlier position-copy hash workspace fits within the non-overlapping per-vertex preparation allowance.

`SceneResourceAccess(scene)` resolves published mesh handles through `MeshOf` and submits rigid descriptors
through `DrawResourceAnchored`. It replaces only the mesh. Water uses the same published mesh and its retained
original domain, whose data is uploaded before drawing. The native renderer initializes its shared neutral
colour texture in the first water pass. Frame uniforms remain dynamic.
`SceneGroundMaterialData` binds terrain through the shared tile-ground material and mesh path.
An empty light registration owns no mesh bytes and never resolves as a mesh. Unready, released, foreign-scene
and non-mesh handles refuse. A mesh returned by `MeshOf` is borrowed, so release it through `ReleaseResource`.
Cancellation before publication retains its unsettled reservation until actual destruction behind the scene's
retire queue. Published resources retain only their surviving CPU and GPU ownership until destruction.
Scene disposal also cancels pending uploads and releases published resources.
Shared material rebinding transfers disposal ownership to the replacement set. Released native terrain
material slots are reused by later uploads, while legacy material handles retain stable indices.

`SceneFoliageSource` freezes model/part indices, profiles and casting. World transforms subtract their integer
anchor once during preparation. `SceneFoliageTransformSpace.AnchorLocal` preserves already-local transform bits.
Absolute patch ownership, source-row correspondence and literal packed parameters survive sorting.
`SceneResourceUpload.PreparedFoliage` exposes the immutable production layout and packed bytes before publication.
`DrawPreparedFoliage` and Terrain.Render3D's `GroundCoverRenderer.DrawPrepared` take local focus and interactors
unchanged. They select existing patches with frame settings, without expansion, profile lookup or resource upload.
Native colour, motion and shadow shaders adjust their view-projection matrices by anchor minus render origin.
The managed renderer writes each prepared batch's anchor uniforms once per render recording. A second view
can use a different GPU uniform segment even when both views follow the same `Begin`.
Point shadows reuse the published 96-byte instance stream at rest, with no lazy proxy upload or origin rebuild.
Frame uniforms remain dynamic. The legacy `DrawFoliage` and `DrawGroundCover` paths retain lazy upload behavior.

### Strict decoder capacity

`GltfDecodeBudget.TryReserve(ownedBytes, temporaryBytes, out capacity)` preserves a refused peak's
limit name, aggregate requested amount and allowance without charging the reservation.
`GltfDecodeAdmission.Capacity` and `GltfDecodeRefusal.Capacity` retain byte, vertex, index and image
refusals as `GltfDecodeCapacity`. Keep the input bytes unchanged until
`LoadPartsWithMaterialsStrict` returns. `Measure` borrows the input and scans the JSON chunk and
the encoded image metadata it points to. It returns `Invalid` for duplicate JSON property names.
The strict loader checks the metadata allowance, snapshots the input and measures that copy.
After reserving the measured native and managed peak, it opens the native model once, builds
geometry and decodes maps from the snapshot.

Admission evaluates each referenced byte range once and records the demand for each selected image
index. Optional texture sources are considered in DDS, WebP, KTX2 order. A PNG or JPEG in the selected
extension takes precedence. Otherwise the core source is used when it contains an image. Strict
admission refuses required extensions and selected images outside PNG and JPEG.
An unavailable model reader or native image codec returns `GltfDecodeStatus.BackendUnavailable`.
`GltfDecodeRefusal.BackendFailure` carries the reason, runtime identifier, expected ABI and actual ABI.
The loader never switches to the managed codec after a backend refusal.

The clustered point-light receiver skips its shadow filter when banded NdotL is exactly zero. Both diffuse
and specular are already zero there, with specular gated by `step(0.0001, ndl)`. `AddLight` ignores non-finite
intensities, keeping attenuation finite. The directional cascade keeps its sampled R32F colour atlas. Without a pass
observer and without covered actors it declares its separate working depth and stencil dead. Those planes are cleared before every rebuild
and never sampled, captured or read back. See [attachment lifetime](../docs/METAL-FRAME-SUBMISSION.md#attachment-store-intent).

A registered pass observer keeps cascade working depth and stencil stored because timestamp markers can
end native encoders between caster families. This preserves capture output. Per-pass timing campaigns
include those stores. A frame that draws an actor with host coverage keeps them too, because Vulkan ends the
pass for the barrier between the carry dispatches and the first coverage draw.

Coverage cost schema 5 therefore keeps pass-timed observations separate from its primary scene pair.
The observer adds `coverage.carry`, `geometry.coverage-uploads`, `opaque.coverage` and
`shadow.cascade.coverage` scopes for admitted final surfaces. Point and outline draws use their existing
scopes. The cost unit reports GPU distributions from timestamp pools separately from `EnableTiming` CPU
recording buckets. See [coverage cost evidence](../docs/RENDERER-PERFORMANCE.md#equipment-coverage-cost-evidence)
for the internal Metal helper-inlining cost experiment, unavailable rows and the headless draw inventory.

Metal clear load actions can stay pending across scope markers and execute with a later draw. Schema 5
reports actual clear source and consuming scopes without forcing another render pass. Those annotations
qualify the native intervals, which also include load/store and encoder-state re-emission work.

## Draw admission refusals

`DrawAdmissionArgumentException` derives from `ArgumentException` and carries `DrawAdmissionRefusal`.
The rigid and skinned instance queues, Scene3D descriptor admission, the tile-world rigid fallback and
attachment submission enforce this one contract. Each preserves its own `ParamName`. Refusal happens
before palette, queue or motion publication.

| Reason | Refused input | Identifiers |
|---|---|---|
| `ShadowOnlyWithoutCasting` | A shadow-only draw with shadow casting disabled | `ShadowOnly`, `CastsShadows`, `ParamName` |

## Skinned mesh views

`CreateSkinnedMeshView(source, indices)` returns a plain view that draws `indices` over a loaded skinned mesh's vertices
with its materials, alpha cutoff, bounds and inverse binds. It draws, outlines and casts cascade and point shadows
through every skinned API, because every skinned pass draws an entry's whole index buffer and a view is an entry with
a filtered one. The index buffer takes the narrowest format that fits. `IsSkinnedMeshView` tells a view from a loaded
mesh. The design is in [Attachment regions and layers](../docs/design/ATTACHMENT-REGIONS-AND-LAYERS-DESIGN.md).

`CreateSkinnedMeshView(source, indices, restPositions)` creates a displaced view with one finite rest position
per source vertex. It owns its index buffer, vertex buffer and CPU rest copy, keeps the source's other vertex
attributes and shares its materials, alpha cutoff, inverse binds, rest pose and skeleton. It accepts the full
index list or a subset. All skinned passes use the displaced geometry. Its bounds add the largest vertex
displacement on every side of the source bounds and keep that margin when the source bounds grow. See
[Attachment lift](../docs/design/ATTACHMENT-LIFT-DESIGN.md#displaced-mesh-views) for the rationale.

`UnloadSkinnedMesh(view)` keeps the view drawable until the frame ends, because queued draws resolve their handle
when the frame is prepared. The next `Begin` frees its slot and retires its owned buffers. A source refuses to unload
while a view of it lives. A view already unloaded this frame is released with its source, and its draws this frame
are dropped with the source's own. Views count toward the live skinned mesh slots. A refused release changes nothing
it owns, so the same call succeeds once the view is gone. `UnloadSharedSkinnedMesh` keeps its key and
`SkinnedLimb.Dispose` keeps the limb. A skinned attachment lease and an `AttachmentSetCache` check every handle they
own before the first unload, through the internal `RefuseSourcesWithLiveViews`. Only a live view refuses early. A
handle freed elsewhere throws as it always did, after the key is forgotten or the owner is marked spent.

A view is the renderer's way to hide part of a skinned mesh without a shader mask. A mask would touch every skinned
shader variant and the CPU skinning path, and a pass that missed it would shadow or outline triangles the colour
pass hides. Both kinds of view use the existing shaders, pipelines and draws. Source bounds growth, including expansion for
[swinging attachment chains](../KhaozEngine.Attachments.Render3D/README.md#hanging-chains-and-wearer-motion),
propagates to both kinds of view.
CPU skinning deforms every vertex in the view's rest geometry, the same skinning cost as drawing the source.
A shadow, caustic, interior cut or sampler replacement rebinds each view to its source's rebuilt sets, and
`Dispose` frees each view's owned buffers. The attachment arm's
[outfits](../KhaozEngine.Attachments.Render3D/README.md#outfits) use views to hide triangles and draw lifted parts.
They acquire views when an outfit binds.

`SkinnedMeshViewArgumentException` derives from `ArgumentException`, which skinned unload threw for a bad handle
before, and carries `SkinnedMeshViewRefusal` with the source's `SourceIndex` and `SourceGeneration`. A refused call
creates nothing.

| Reason | Refused input | Extra identifiers |
|---|---|---|
| `SourceNotLive` | A default or stale source handle | |
| `SourceIsView` | A source that is itself a view | |
| `SourceHasCoverage` | A source with host coverage evidence, since coverage tables index the host's own triangles | |
| `IndicesEmpty` | No indices. A fully hidden mesh is the caller's to skip | |
| `IndexCountNotTriangles` | A count that is not a multiple of three | `IndexCount` |
| `IndexOutOfRange` | An index past the source's vertices | `IndexPosition`, `VertexCount` |
| `SourceHasLiveViews` | `UnloadSkinnedMesh(source)` while a view of it lives | `LiveViews` |
| `PositionCountMismatch` | The displaced view has the wrong number of rest positions | `VertexCount`, `PositionCount` |
| `PositionNonFinite` | A rest position has a non-finite component | `VertexIndex` |

## Post-chain and water-frame refusals

`PostChainArgumentException` derives from `ArgumentException`, and `PostChainStateException` derives from
`InvalidOperationException`. Both carry `PostChainRefusal`. A refused source-slot count preserves the previous
binding. Generation admission distinguishes never-bound targets (`BoundGeneration` is null), a different target
object (`TargetsMatch` is false), and a stale generation on the same targets (`TargetsMatch` is true).
Identifier members used only by another state reason are null.

| PostChainRefusal | Refused input | Identifiers |
|---|---|---|
| `SourceSlotCountUnsupported` | Targets outside the chain's supported source-slot range | `SourceSlotCount`, `MinimumSourceSlotCount`, `MaximumSourceSlotCount`, `ParamName` |
| `TargetsNotBoundAtCurrentGeneration` | Running targets without a binding at their current generation | `BoundGeneration`, `ActualGeneration`, `TargetsMatch` |
| `SourceSlotNotBuilt` | Selecting a source slot whose resource sets were not built | `SourceSlot`, `BoundGeneration` |
| `TemporalPingPairMissing` | Running the outline ahead of the temporal resolve without internal pings | `PingsAllocated` |

`WaterFrameArgumentException` derives from `ArgumentException`, and `WaterFrameStateException` derives from
`InvalidOperationException`. Both carry `WaterFrameRefusal`. The shared optics failure includes the pipeline
fallback and distinguishes a never-prepared or failed preparation from changed inputs through `Prepared`.
`PreparedPlaneCount` is the last successfully prepared count, or zero before the first success.
Identifier members used only by another state reason are null.

| WaterFrameRefusal | Refused input | Identifiers |
|---|---|---|
| `OceanDemandChanged` | Draw-time ocean demand differs from preparation | `PreparedOceanDemand`, `ActualOceanDemand` |
| `AbsoluteQueueCountMismatch` | The absolute queue and frame have different lengths | `AbsoluteCount`, `PlaneCount`, `ParamName` |
| `OpticsInputsChangedOrUnprepared` | Recording changed or unprepared optical inputs | `Prepared`, `PreparedPlaneCount`, `ActualPlaneCount` |

## Lit receiver refusals

`LitReceiverNotSupportedException` derives from `NotSupportedException` and carries `LitReceiverRefusal`.
Scene construction, standalone model rendering and water-volume construction share this preflight before GPU
allocation. This is a lit-pipeline requirement owned by Render3D.

| LitReceiverRefusal | Refused input | Identifiers |
|---|---|---|
| `FragmentStorageBufferLimitInsufficient` | The device reports fewer fragment storage buffers than lit receivers require | `RequiredCount`, `AvailableCount`, `CapabilityName` |

## Tile-ground render refusals

`TileGroundSteepArgumentException`, `TileGroundReliefArgumentException` and `TileGroundUploadArgumentException`
derive from `ArgumentException` and carry a non-null `Reason` with the identifiers below. Optional identifiers are
null when unused. `TileGroundSteepShading.Validate` owns companion and band checks and `TileGroundRelief.Validate`
owns the relief member checks, both shared by params packing, scene upload and TileWorld material sets. Upload
and params construction share `TileGroundUploadRefusal.LayerCountOutsideRange`. Numeric width and height checks,
the surface size included, remain `ArgumentOutOfRangeException` with `ParamName` and `ActualValue`. The scene
resource upload (`SceneGroundMaterialData`) carries plain layers only and refuses relief ones with an
`ArgumentException` naming `layers`.

| Reason | Refused input | Identifiers |
|---|---|---|
| `TileGroundSteepRefusal.CompanionIsSelf` | a layer using itself as its steep companion | `LayerIndex`, `CompanionSlot` |
| `TileGroundSteepRefusal.CompanionOutsideSet` | a companion slot outside the render-layer set | `LayerIndex`, `CompanionSlot`, `LayerCount` |
| `TileGroundSteepRefusal.BandOutsideRightAngle` | a steep band not rising strictly inside a right angle | `LayerIndex`, `FromDegrees`, `ToDegrees` |
| `TileGroundSteepRefusal.BandCosinesNotDistinct` | a steep band whose endpoints pack to the same cosine | `LayerIndex`, `FromDegrees`, `ToDegrees` |
| `TileGroundUploadRefusal.LayerCountOutsideRange` | a tile-ground upload or params pack with an unsupported layer count | `LayerCount`, `MinimumLayerCount`, `MaximumLayerCount` |
| `TileGroundUploadRefusal.LayerByteLengthMismatch` | an upload slice with the wrong RGBA byte length | `LayerIndex`, `ActualByteLength`, `ExpectedByteLength`, `Width`, `Height` |
| `TileGroundUploadRefusal.SurfaceByteLengthMismatch` | a layer's surface texels that are not the declared surface size | `LayerIndex`, `ActualByteLength`, `ExpectedByteLength`, `Width`, `Height` |
| `TileGroundReliefRefusal.MapFlagWithoutSurface` | a normal or roughness flag on a layer with no surface texels | `LayerIndex` |
| `TileGroundReliefRefusal.SurfaceWithoutMapFlag` | surface texels that neither map flag claims | `LayerIndex` |
| `TileGroundReliefRefusal.HeightBlendSharpnessOutsideRange` | a height-mapped layer's sharpness outside 1 to 64 or not a number | `LayerIndex`, `Value` |
| `TileGroundReliefRefusal.FeatherBreakupOutsideRange` | a feather breakup outside 0 to 1 or not a number | `LayerIndex`, `Value` |
| `TileGroundReliefRefusal.AntiTilingUndefined` | an anti-tiling value the enum does not define | `LayerIndex`, `Value` |
