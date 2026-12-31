# Temporal resolve and upscaling

Status: implemented, including key-shadow visibility release and still-detail stabilization.
Release and consumer adoption remain separate gates.
Issue: [#1149](https://github.com/APKiwiOrg/KhaozEngine/issues/1149).
Builds on: [`TEMPORAL-FOUNDATIONS-DESIGN.md`](TEMPORAL-FOUNDATIONS-DESIGN.md), the shared
temporal foundations.
Consumer: a consumer game. Its adoption is specified at the end of this document.

## Outcome

`AntiAliasing.Temporal` joins Off, FXAA, MSAA and SSAA. It renders the scene at an internal resolution chosen as a
fraction of the display, jitters each frame, and reconstructs a stable image at the display's full resolution from
the jittered frames and their history. Thin, moving, sub-pixel detail such as distant grass holds still while the
camera moves, edges are anti-aliased without MSAA's per-sample cost, and the output is sharper on high density
displays than today's fixed 1600x900 stretched to the window.

The design choices recorded with the temporal foundations apply: upscaling included, stability over crispness with
a light sharpen, and a player quality setting. The foundations and the resolve ship as one engine release, and
the consumer game adopts them after it.

## Why the budget matters

On the development Mac, `MSAA 4x` took the consumer game from about 180 to about 120 frames per second, roughly 2.8 ms a
frame, five times the offscreen estimate. It removed most of the shimmer and left a trace under camera motion.
Temporal anti-aliasing replaces four samples per pixel with one resolve pass, and upscaling lowers the number of
shaded pixels, so the default preset has to beat MSAA 4x on both stability and frame time. That is an acceptance
line, not an aspiration.

## 1. Where the resolve sits in the frame

```
opaque passes (jittered, internal res)  -> colour, depth, motion, R8 key-shadow visibility
  copy colour                           -> opaque-only colour, for the reactive estimate
transparents, decals, water, particles  -> colour (internal res)
temporal resolve (internal -> display)  -> display-res HDR colour, new history
  copy key-shadow visibility           -> internal-res R8 history write texture
distortion, bloom, tonemap              -> display res
sharpen                                 -> display res
target outlines, overlays, final blit   -> display res, 1:1
```

Everything before the resolve runs at the internal size. Everything after it runs at the display size. Distortion
moves from the start of the post chain to just after the resolve, so heat haze bends the stable image rather than
being accumulated into history. Target outlines and overlays already draw onto a target of a different size from the
internal one, so they keep their current sampling. Pixelated mode and temporal mode are exclusive, and anti-aliasing
resolution refuses the pair.

## 2. Render size and presets

A new `RenderScale.Temporal` sizing mode, forced while `AntiAliasing.Temporal` is active in the same way SSAA forces
`MatchViewport`, sizes the internal target as the display framebuffer times a ratio on each axis, clamped by
`MaxRenderWidth` and `MaxRenderHeight`.

| Preset | Ratio per axis | Pixels shaded against display |
| --- | --- | --- |
| `Native` | 1.0 | 100% |
| `Quality` | 1 / 1.5 | 44% |
| `Balanced` | 1 / 1.7 | 35% |
| `Performance` | 1 / 2.0 | 25% |
| `UltraPerformance` | 1 / 3.0 | 11% |

`Post.Temporal.Upscale` takes a preset. `Post.Temporal.UpscaleRatio`, when set, overrides it with an explicit ratio
from 0.33 to 1.0. A change of the ratio in effect resets history, per the temporal foundations. Dynamic resolution,
which would change the ratio every frame without a reset, is out of scope, and the resolve's inputs are sized per
frame so it can be added later.

## 3. The resolve

The fused entry records a display-resolution resolve and an internal-resolution depth store. The split entry
records internal accumulation and display reconstruction. Each records two fragment draws. Both finish with the
same visibility copy, which adds no fullscreen draw (amendment 35). A Fine frame writes its depth and visibility
stores from draws it already records, as the [fine colour store](#fine-colour-store) describes.

The fused and split entries share preparation and accumulation code in the Render3D Slang bundle. The renderer
selects the bundled pass and its checked or certified role from the frame state. The graphics backend uses the
stored MSL, SPIR-V or HLSL for that role. The [manifest](../SHADERS.md#temporal-resolve) selects
target-specific fragment defines at build time and replaces runtime GLSL assembly and rewriting.
Fullscreen passes use upper-left pixel-centred fragment positions and
preserve the scene orientation for the post chain. The Slang parameter layouts match the C# uploads from
`TemporalResolveUniforms` and `TemporalDepthStoreUniforms`. `TemporalResolveTuning` and `TemporalResolveMath`
mirror the shader constants and helpers for CPU checks.

The bundle's Metal accumulation uses half precision for the selected 3x3 kernel work and range values. Vulkan and
Direct3D 11 use single precision for that work. The sums, moments, lock arithmetic, clip, depth tests and blend
stay single precision. Fused and split passes round their prepared values to the same half-float lattice on each
backend.

Inputs: the internal colour after transparents, the opaque-only colour copy, depth, motion vectors, the previous
frame's depth and the history, plus current and previous R8 key-shadow visibility and previous internal-pixel
jitter. Outputs: the display-resolution colour and the new history. Missing visibility uses a fully lit fallback.

1. **Motion with dilation.** For each display pixel, find the internal pixel under it and take the motion vector of
   the closest depth in its 3x3 neighbourhood. Edges of moving objects then carry the object's motion rather than the
   background's, which is the main cause of edge ghosting. Background pixels, marked by the foundations' sentinel,
   reproject from camera rotation alone. Beside a fast edge, where the nearer surface itself moved, a pixel on the
   farther surface keeps its own motion. Under that reach, beside a wide nearer surface that moved while the farther
   one moves more on screen, as under a camera following an avatar, the pixel keeps the dilated motion and marks its
   history as the edge's, and a pixel of the followed surface itself marks its history as that surface's own
   (amendment 23).
2. **History fetch.** Sample the history at the reprojected position with a 5-tap Catmull-Rom filter. Bilinear history
   sampling blurs a little more every frame, and a stability-first filter keeps history for many frames.
3. **Disocclusion.** Reproject the pixel's linear depth and compare it with the previous frame's depth at the
   reprojected position. Beyond a relative tolerance the pixel was hidden last frame, and its history weight drops to
   zero. A reprojected position off screen does the same. A moving surface skips the test (amendment 17). A mostly
   covered footprint counts as hidden unless a still narrow feature covered it or the pixel carries a lock a ridge
   refreshed on the last frame, with one extra frame at Quality for the slower still-flicker lock described below,
   and one a moving surface showed at counts as hidden unless it is whole. A
   depth-tested pixel whose nearest surface did not move in the world, ground panning under a follow camera included,
   drops a history marked as a followed surface's edge, and one the followed surface's own pixels marked where a
   surface moving otherwise on screen shows around it now (amendment 23).
4. **Current sample reconstruction.** Gather the 3x3 internal samples around the display pixel and weight each by a
   Lanczos 2 kernel on the distance from its jittered sample position to the display pixel centre, measured in
   internal pixels. That is what turns jittered low resolution frames into a higher resolution image, and at `Native`
   it reduces to plain temporal anti-aliasing. The kernel is separable (amendment 18). Below Native a pixel whose
   history is converged and still also takes the 3x3 reconstructed with the kernel sized in display pixels
   (amendment 26).
5. **Neighbourhood clipping.** Convert to YCoCg and build a variance box, mean plus or minus gamma times the standard
   deviation, over the 3x3 internal neighbourhood. Clip the history towards the box centre, not a clamp to its
   corners, which keeps colour. The shimmer record widens the final luma box and the still-pixel chroma
   precision floor prevents channel-rounding noise from moving valid luma, as described below. Gamma widens where the pixel's motion is small and tightens as it grows, so a still or
   slowly moving view keeps more history. That is the stability-first choice. Beside a fast narrow moving feature,
   the feature's share of a pixel's own history takes its current colour, save the share a held lock keeps
   (amendment 23).
6. **Thin feature retention.** A pixel whose luma has been stable in history but falls outside a box built from a
   single thin feature would be clipped away every frame, which is exactly distant grass. A per-pixel luma stability
   term, stored with the history confidence, holds such pixels against clipping while their reprojected history
   stays consistent, and releases them on disocclusion, reactive content or large motion, and at moving edges
   (amendment 19) unless the pixel reprojected by its own motion and kept its history (amendment 23). A pixel whose
   shading changed, still or moving, with its history luma past the box, no missed feature to explain it, and its
   reconstruction or its history's neighbourhood showing the change, both where the frame upscales, releases its hold
   and its accumulated weight for the frame at Native and Quality (amendment 33). A carried lock and a moving pixel
   release only where the neighbourhood shows it (amendment 34). Prior-record still-flicker evidence can veto
   this colour release when exported visibility did not move, as described below. Independently, a depth-qualified change in stored
   key-shadow visibility strictly above 0.1 clears the stored lock and clip hold at any speed and preset. This
   signal retains accumulation and display share (amendment 35). Still flicker with sufficient prior-record evidence
   loses lock at the jitter-cycle rate, as described below. Other pixels keep the ordinary one-eighth decay.
7. **Reactive estimate.** The luma difference between the opaque-only copy and the final colour marks pixels that
   transparent content changed: particles, billboards, beams, trails, decals and water. Those pixels take a lower
   history weight, so a smoke puff or a splash does not leave a trail. An explicit reactive input can override the
   estimate later without changing the pass.
8. **Accumulation.** Blend the clipped history and the reconstructed current sample in a luma-weighted space, dividing
   by one plus luma before and restoring after, so a bright firefly cannot ghost. The current weight follows the
   accumulated sample count stored as history confidence, from one on a reset down to a floor of about one in
   sixteen, or one in 64 where the still-pixel shimmer score allows the longer history. It is raised by the
   reconstruction weight of step 4, the reactive estimate and disocclusion, and reset where
   the independent colour-based shading rule detects a change (amendments 33 and 34). Key-shadow visibility release
   alone does not reset that weight or the display reconstruction share (amendment 35).

History is a display-resolution RGBA16F colour target and a display-resolution RGBA16F state target,
both double-buffered in the foundations' `TemporalHistory`. State holds confidence, the thin-feature lock
and motion mark, and the shimmer record's drift and swing. The previous frame's depth is an
internal-resolution R32F copy kept by the same owner. Two internal-resolution R8 visibility histories
follow that owner's read/write indices and target generation. A separate 16-byte buffer carries previous
jitter and readiness without changing the 256-byte resolve uniform contract. Amendment 35 specifies the
copy, invalidation and retirement rules.

### Fine colour store

`Post.Temporal.HistoryDetail` defaults to `TemporalHistoryDetail.Fine`. Set
`Post.Temporal.HistoryDetail = TemporalHistoryDetail.Display` to opt out. Fine adds a pair of colour
targets at exactly twice the display on each axis, in the history's RGBA16F format. `TemporalDetailStore`
belongs to `TemporalHistory`, shares its target generation and read/write indices, and exists only while
Fine is in effect. State, previous depth, visibility, jitter and internal size keep their original grids.
The resolve keeps its original reconstruction, clipping, releases and weights. Only its central history
colour fetch changes on admitted moving pixels. Display composes and runs the original shader programs.
The suite asserts the moving-detail protocols in both modes ([Fine's limits](#fine-limits-on-the-moving-protocols)).

The first render latches `Scene3D.TemporalHistoryDetailInEffect`. Fine requires the temporal resolve,
at least six `GpuCapabilities.MaxColorAttachments`, an extent within
`GpuCapabilities.MaxRenderTexture2DDimension`, and a display pixel count at or below
`Post.Temporal.HistoryDetailPixelLimit`. A resolving frame uses Display when the device limits refuse Fine,
when they are unknown, or when the display exceeds its pixel budget. A frame without a resolve reports Display
and allocates no fine store. The budget defaults to 3,686,400, so 2560 by 1440 can run Fine and 3840 by 2160
runs Display. The additional pair would cost 225 MiB and 506.25 MiB respectively.
Nonpositive budgets disable Fine. Unknown enum values resolve to Display.

Creation of the Fine colour pair, and binding of the Fine layout and pass (scratch, shaders, pipelines, sets
and framebuffers), absorb any exception except `OutOfMemoryException`. The GPU seam has no portable
creation refusal type, and a driver can refuse a descriptor or pipeline as well as an allocation. Display
history, post targets, ordinary resolve sets and entry-point objects still throw on creation failure.
Recording, submission, debug views and count probes are outside those boundaries. A lost device can still fail
in Display on the same device. Fine has run on Apple Metal hardware and on hosted software rasterizers only.

The frame releases the failed Fine store, resolves through Display using the display targets it already
created and records Display in the history key. Creation failure can reset history for that frame. The key
lets the next frame continue it. `Scene3D.TemporalHistoryDetailFallback` reports `CreationFailed` and the
scene logs the size and exception once per run of refusals. Fine retries when the display size changes,
Display is requested for a frame or the resolve stops for a frame. Device and budget refusals report their own
`TemporalHistoryDetailFallback` reason. This follows the
[render resource creation rule](../RENDER-PIPELINE.md#render-resource-creation-failures).

Fine computes validity on the display grid, resolves on that grid, and stores the fine grid immediately
afterward, before distortion, bloom or tonemapping. It presents the resolve's R directly. There is no new
presentation filter. Validity shares the resolve's reprojection, state, depth and strict finite-history
checks. Only its distrust bit crosses the pass boundary, so unreadable history leaves the pass before any
read, and a non-finite state or record refuses before the colour fetch. The finite colour check still
fetches the candidate history, including its format-maximum refusal, because neither the point bounds nor
the clamp neighbourhood decide the filtered mean at the format maximum. It performs no colour accumulation,
lock calculation or scene-colour neighbourhood work. The shared
resolve resource layout remains live through bounded texture-dimension queries and its readiness bit,
without extra colour samples. Their contribution is below float32 spacing at the biased R8 code.

The resolve gathers the one-pixel Chebyshev validity halo. No neighbour's decision is inferred from the
centre. A still or distrusted pixel takes the coarse path once. The gate denies a still pixel whatever its
halo holds, so a still pixel skips the halo reads, while a moving neighbour still reads its validity. Otherwise the resolve fetches its fine
candidate. Only motion above the still epsilon and no farther than the still interval needs a separate
candidate-lock evaluation before choosing fine or coarse. The shared lock prefix evaluates that
candidate without repeating neighbourhood preparation or the complete colour accumulation. The full
accumulation runs once. No candidate lock crosses the production pass boundary. R8 UNORM stores validity with a quarter-code
bias that preserves the code under truncating and nearest writes. Diagnostic gate variants and
attribution retain the complete observation replay without changing the production gate.

Display and Fine share the visibility decision and lock-release arithmetic. Fine uses one lock
evaluator for the candidate and final lock checks. The diagnostic programs export the selected
visibility result from the same decision.

Fine stores previous depth and visibility without passes of their own. Where the internal and display grids
match, as at Native, the validity pass writes previous depth and the visibility history as its second and
third attachments, so the frame records no depth draw and no visibility copy, and one draw fewer than separate
stores. Where they differ, as at Quality, the targets cannot share the display-sized validity pass, so the
depth draw also writes the visibility history as its second attachment. Previous depth comes from the same
`temporalViewDepth` expression over the same integer-site depth and motion, and the scene builds the resolve's
and the depth store's depth parameters from one projection. Visibility recovers the source R8 code q and writes
(q + 0.25) / 255, which a truncating and a nearest UNORM write both store as q, so the attachment holds the
byte the copy would. The previous jitter and certificate publication follow the store exactly as they
followed the copy. Display keeps the separate depth draw and the copy.

Fine retains its fused entry, with no unused ordinary split targets. Its resolve, debug views and count
probes run one compiled program, the checked one, in every certificate state, with the full input set.
The renderer still tracks the owned fully-lit certificate, because Display and the visibility history use
it, but Fine never skips the visibility decision.

One program is a precision contract, not a convenience. The retention reads the current reconstruction
and its current weight as float32 values, and a separately compiled certified program does not reproduce
those values bit for bit on every compiler. On Direct3D 11 WARP, hosted run 43844224166 (2026-11-16) found
the checked and certified resolves agreeing on the chosen UV and path flag at every pixel while the
retention differed on 13 to 1,338 pixels a frame. Its inputs already differed by one to two float32 steps:
the current weight (`sampleWeight / (accumulated + sampleWeight)`) and the current colour come out of the
shared accumulation that way. Display hides such differences because it stores only the rounded result.
Fine stores a function of them, and the retention's projection can turn one step into a half step in a
child or, where the projection is ill-conditioned, into a much larger change. Ordering the mode's own
arithmetic cannot make inputs exact that the shared accumulation produces, and ordering that code would
change Display. Quantising them only makes a flip rarer. One program for both certificate states is
exact by construction on every backend.

The price is the fully lit saving of a certified specialization, on fully lit frames only. In the capture
below the fully lit Native Fine resolve takes 8.663 ms. The certified program measured 6.400 ms for that fully
lit scene earlier the same day, in the last capture taken before the certified detail programs were removed,
on build `b240b4d52`, on the same shared machine with the same four warm and eight measured frames. A frame
with sun shadows takes the checked program in both modes. The lever back to that saving is one program that
skips the decision through a uniform rather than by compilation: it keeps a single compiled program and so
stays exact, but it changes the checked program's source, so it can move Metal values and needs
re-establishing the reference, it needs a slot in a uniform block the mode shares with Display, and it gains
nothing on a shadowed frame.

The resolve computes each display pixel's four children once, from the four fine fetches it already
holds. Hbar stays a float32 local through retention and transport. Rounding it to binary16 would move
three children by `-k e` and the remainder by `+3 k e` every frame for a mean error `e`. The
`mean-between-halves` row of `TemporalDetailUpdateGpuTests` guards this precision in the transport helper.
No mean or reprojection target crosses the production pass boundary.

The resolve writes six attachments: display colour R, state, and four display-sized RGBA16F child
textures. The fine-grid store selects one child by texel parity and point-loads it without transport
arithmetic. The copy keeps its interpolant live through a branch outside the nonnegative fullscreen UV
domain, leaving the stored child unchanged. Adding an epsilon would make an exact zero inexact, allowing a
different half under [Vulkan format conversion](https://docs.vulkan.org/spec/latest/chapters/fundamentals.html#fundamentals-fp-conversion).

A pixel that retains no detail sends the same float32 R to colour and all four child targets.
Their identical format conversion preserves exact replication without predicting the backend's rounding.
A pixel that retains detail explicitly truncates R toward zero to a representable binary16 value, in both
precision entries on every backend, and writes that value to colour and uses it to balance the children.
Every value the transport relies on is therefore stored unchanged. Retention keeps its original nearest-even
projection, which is a separate scalar limit.

On a backend whose attachment rounds to nearest, detail-bearing pixels truncate while their still neighbours
round to nearest. The paths can differ in tone by the half-float accumulation stall described by
[`TemporalFormats`](../../KhaozEngine.Render3D/Internal/TemporalFormats.cs). This consequence is measured rather
than hidden by another backend guess. The report-only `TemporalDetailResultGpuTests` row records the running
backend and device's attachment rule over normal and subnormal half boundaries. Replication and moving-mean
facts also select prebuilt fixture programs with explicit conversion rules, so neither contract relies on
that observation.
On 2026-11-16 every device it has run on truncated toward zero on all 4,096 boundary values: Direct3D 11
WARP, Vulkan llvmpipe (LLVM 20.1.2) and the hosted Apple Paravirtual device in run 43844224166, and an Apple
M2 Max on MetalNative. No measured device yet shows the nearest-rounding tone difference above.

The fine pair and scratch targets retain the history generation's lifetime. A test-only extra RGBA32F
output can observe the live chosen UV, retention and path flag when explicitly requested, so attribution
and path parity still compare against the actual resolve. Production draws have no full-float attachment.

Each display pixel takes one of two paths:

- Coarse fetches the display-sized colour history at the shipped position with the shipped expressions.
  Its four child outputs replicate stored R without deviation or remainder arithmetic.
- Fine fetches the four fine texel centres, a quarter display pixel either side of the pixel centre on each
  axis, shifted by the chosen reprojection. Each fetch uses the shipped five-tap Catmull-Rom and its
  nearest-four clamp, in fine coordinates. Their mean Hbar replaces the central history colour. Every
  downstream resolve rule is shared with Display. The resolve transports the surviving deviations around
  stored R once and the fine-grid store copies the completed children.

A pixel goes coarse for any of these reasons:

- Chosen motion below a 128th of a display pixel, the still gate (`TemporalDetailMath.StillEpsilon`, whose
  value the shader's `DetailStillEpsilon` is written from). See the still gate below.
- Invalid, reset, offscreen or disoccluded history at the pixel or within one display pixel. Such a footprint
  cannot transport trustworthy detail from the preceding frame.
- A positive lock with motion at or below the existing quarter-pixel still interval. This preserves the
  jitter-only thin-detail contract on slowly moving locked coverage. Removing this rule fails four Native
  Fine rows in `JitterOnlyVisibilityDoesNotReleaseThinDetail`.

Followed and band marks do not reject otherwise valid fine colour history. In the measured damped stop
(Native, perspective Away at pitch 0.35, one display pixel a frame, Apple M2 Max with MetalNative, 2026-11-15
UTC, every figure below measured again with the same value on 2026-11-17 UTC), the original mark rule sends
all 114 inner pixels coarse on the turn frame. The largest error margin, 0.23997294, arrives one frame later
while every inner pixel is fine again. Retaining the lock rule and removing mark rejection reduces that margin
to 0.00607964, against Display's 0.00915282 and the existing report-only control margin 0.01. Locks first send
54 of 120 inner pixels coarse at frame +6. These counts come from the live classifier and match the live
transport flags exactly, so the earlier mark rejection is observable rather than inferred from the later
error. Existing resolve rules still consume the marks.

Variance clipping, a visibility release and reactive state do not independently force coarse. They retain
their original effects on R, the current weight and state.

#### The still gate

A pixel whose stored motion is below a 128th of a display pixel a frame is still and takes the coarse path,
Display's own expressions. The threshold is set by what the coarse path loses, not by any residual: one
Catmull-Rom resample at that offset keeps 99.964 percent of a pattern that alternates every pixel, so nothing
the fine path exists for lies below it, and the gate stays far below the quarter-pixel still interval. The CPU
mirror holds the value (`TemporalDetailMath.StillEpsilon`) and the shader's `DetailStillEpsilon` is written
from it.

Whether a still frame is Display's then depends on what a still surface's stored motion holds, which is not
always zero. The motion target is RG16F, so it stores whole least steps of 2^-24 UV. A still surface's current
and previous clip positions come from two vertex products that can round apart by a few float32 steps of their
largest term, and then it stores that many steps or more. A step is a fixed share of the display, so in
display pixels it grows with the display, and the largest term grows with the scene's render-relative
coordinates. A gate of 2^-14 display pixels, which the mode first used, lies below a single step on any
display wider or taller than 1024 pixels. The residual cannot be removed at its source, since the motion
programs are Display's.

Measured with `TemporalDetailStillResidualProbeGpuTests` on an Apple M2 Max on Metal at 1591 by 1027
(2026-11-16 and 2026-11-17 UTC): with camera-relative rendering in force and the scene at its render origin,
the default isometric view of a box field stores one step an axis on 2,900 to 8,200 texels a frame, at the
world origin and 4,096 m along each horizontal axis from it alike, and the still identity fact's front
orthographic fence stage up to four on about 5,100 texels at Native. The engine's default origin is the frame
grid point nearest the eye, which can leave a scene well off it. With the box field 68 m and 95 m from that
point on both axes, the second being the farthest the default isometric eye offset allows, the same view
stores 12 and 13 steps an axis on 11,000 to 41,000 texels a frame, and 8 at 2560 by 1440, at most 0.0014
display pixels. A still perspective camera stores none, at its origin or 60 m to 70 m off it. On the hosted
devices of runs 43993423746 and 44013257225 (2026-11-17) WARP and Vulkan llvmpipe store none for the fence
stage either, while the hosted Apple paravirtual device stores the same four steps, so the residual depends on
how a compiler evaluates the two products. A consumer capture at 1591 by 1027 on the same machine
(2026-11-16), camera still for 120 frames with the effect clock frozen, measured stored motion from 0 to
0.000291 display pixels, three steps on one axis and one on the other. There 179,734 pixels were at or above
the 2^-14 gate and 110,638 took the fine path, and the presented still frame differed from Display by one or
two steps of 255 in 1,133 to 4,173 pixels against a repeat floor of one. Pixels below the gate differed too: a
pixel that took the fine path on an earlier frame keeps its slightly different R in the display history, and
later coarse frames and neighbouring Catmull-Rom fetches read it.

So the still guarantee holds under a condition: the stored steps stay below the gate. A 128th of a pixel holds
51 steps on an axis at the default budget's 2560 by 1440, sixteen at 8192, the largest extent admission
accepts on a device with 16384 texels a side, and eight at 16384, the largest on a device with 32768. With
camera-relative rendering in force, the default `Scene3D.RenderOrigin`, the most measured is 13 steps an axis,
a quarter of the gate at 2560 by 1440, where the measured 0.0014 display pixels is under a fifth of it.
Thirteen steps reach the gate at about 10,000 pixels a side on one axis and about 7,100 on both, so only a
consumer who raises `HistoryDetailPixelLimit` for a display above that can see a still orthographic view far
from its render origin take the fine path. With the render origin opted out (`RenderOrigin = Vector3.Zero`, or
a consumer camera without `IRenderOriginAware`) the largest term is the absolute coordinate. The probe's
opted-out isometric view (2026-11-17) stores 32 steps an axis 256 m along each horizontal axis from the world
origin, 64 at 1,024 m, 153 at 2,048 m and 309 at 4,096 m. At 1,024 m that is 0.0072 display pixels at 1591 by
1027, just under the gate, and 0.011 at 2560 by 1440, where about 8,800 texels a frame reach it. So from about
1,000 m on an axis, a still view opted out of camera-relative rendering can store more than the gate at 2560
by 1440, and the distance shrinks in proportion on a larger display: the 32 steps of 256 m equal the gate at
4,096 pixels a side. Where stored motion reaches the gate the still guarantee does not apply. The same
residual is in Display's own reprojection there, so the remedy is the one the consumer guide gives for
precision far from the origin: keep camera-relative rendering on. The threshold is not raised to chase either
configuration, since its reason does not depend on the residual.

`TemporalDetailStoreGpuTests.Fine_presents_every_still_fence_frame_identically_and_replicates_history` runs
the fence stage at 1591 by 1027 for six frames at Native and Quality, printing the motion target's still
residual each frame, beside its 96 by 64 rows. With the 2^-14 gate both large rows failed on Metal on the
first frame with history (2026-11-16). Those rows exercise the gate only where the motion target stores a
residual, so two more rows pan the 96 by 64 stage by a 256th of a display pixel a frame, real motion every
backend stores, and hold that frame to Display's as a still one, and
`Fine_takes_its_fine_path_for_a_pan_just_above_the_still_gate` pans it by three 256ths and requires the fine
path on every frame with history, read through the live path flags (a share of 0.33 to 0.84 at Native and
Quality on every backend of hosted run 44035806221, 2026-11-17), with every coarse pixel still replicating R.
On Metal (2026-11-17) the pan rows failed against a 2^-14 gate and the fine path fact against a 64th, each set
by a test-only shader seam. Raising the gate moved no value of the report-only capture: on 2026-11-17 all
5,134 protocol records and 36 rig cells matched the capture taken under 2^-14, so no value those scenes report
depends on a pixel whose motion lies between the two gates.
`A_measured_still_residual_takes_the_coarse_path_at_the_display_sizes_it_was_cleared_for` holds the gate
against the step patterns measured at the render origin at 96 by 64, 1591 by 1027, 2560 by 1440 and the
largest admitted square, and against those measured off it at the sizes within the default budget, and
`Adding_distrust_never_admits_a_fine_pixel` pins it inclusive at its threshold.

#### Bounded transport and the stored mean

The scalar retention is `clamp(dot(R-c,Hbar-c)/dot(Hbar-c,Hbar-c),0,1-w)` in history colour space.
For this scalar, R uses the resolve's original nearest-even binary16 projection, c is the current
reconstruction and w its current weight. The channel transport chooses a representable R by truncation
toward zero and writes it to the colour target. A zero denominator keeps `1-w`. Rejected history retains zero.
The quotient compares R, already rounded to binary16, with the current colour and Hbar. Where Hbar lies within
about half a binary16 step of the current colour, that rounding dominates the numerator and the retention lands
at either end of its clamp. A last-bit difference in the current colour or weight can then become a large
retention difference, which is how WARP's certified and checked programs came to store different detail. The
formula is left as it is, since changing it would move every stored value. For each channel, alpha included,
limit retention by `R / -deviation` for every negative deviation, and by
`(65504-R) / deviation` for every positive deviation. This is the greatest admissible retention up to the
scalar value that keeps the unrounded children inside the finite nonnegative binary16 range.

Float32 division can round the limiting quotient outward. When evaluating the four children detects that
case, retention takes the next smaller float. The fourth deviation implied by the first three is also
constrained: rounding the four-fetch mean can otherwise leave a residual in the independent deviations,
especially when the reconstructed R is very small. This extra constraint protects the actual remainder.
A non-finite R, fetch or Hbar, or R outside the store range, instead point-copies R to all four children.
Zero retention bypasses every multiplication. If no channel retains a deviation, preserve the original
float32 R for all five targets as on the coarse path.

Round the first three children to binary16, including subnormals. Store the fourth as rounded
`clamp(4*R-((a+b)+c),0,65504)`, using the three already-rounded values. No child can be negative or overflow.
The stored mean differs from stored R by at most one binary16 step at R, using the larger adjacent spacing
at powers of two. Both limiting directions matter. Limiting only below zero can still overflow the format
when R is bright. An unrestricted scalar projection can retain a large deviation in a channel the resolve
removed, making cancellation depend on the spacing of a much larger remainder.

For the bound, let U be the binary16 step at R and x the four nonnegative, finite unrounded children whose
sum is 4R. If the remainder q after the first three roundings is in range, the only remaining mean error is
`(round(q)-q)/4`. Since q is at most 4R, its spacing is at most 4U, so that error is at most U/2. If q falls
outside the range, clamping it moves it toward the original fourth child. The remaining sum error is at
most the sum of the first three rounding errors. Their spacings sum to at most 8U: for normal R, spacing is
a power of two and three children with a larger spacing sum would already exceed 4R. Subnormal spacing is
constant and satisfies the same bound. Half that spacing sum, divided by four for the mean, is at most U.
The float32 remainder constraint covers the computed-Hbar residual. The
outward-rounding guard keeps limiting arithmetic on the safe side of both endpoints.

Headless property checks cover the gate, scalar retention, per-channel bounds, subnormals, zero and removed
channels, the finite maximum and both cancellation/overflow regressions. Metal checks cover still colour
and state identity from cold prefixes, presented still frames, moving/recovery means, return to exact
replication after motion stops, thin-detail retention and a moving output that differs from Display.

On a still frame Fine runs Display's own expressions through a different compiled program: Fine's one checked
resolve for every certificate state, against Display's resolve in its own entry, and its certified program on
a fully lit frame. Stored colour and state are byte for byte Display's wherever the device computes the two
programs alike. Two facts assert it through one per-device comparison, `TemporalStillHistoryComparison`:
`TemporalDetailStillGpuTests` on the resolve rig's cold still prefixes, and
`TemporalDetailStoreGpuTests.Fine_presents_every_still_fence_frame_identically_and_replicates_history` on the
scene's still fence, its presented frame included. The comparison asserts exactly on every hardware device the
suite runs. On the software rasterizers it asserts what Display's own program pairs already keep there. On
llvmpipe that is the entry pair's rules of `TemporalEntryIdentityGpuTests`: the colour history within
`TemporalSoftwareCompileDivergenceRule` over the walk, drift and swing within `TemporalEntryStateComparison`'s
llvmpipe limits, confidence, locks and marks exact, and no presented frame, since the stored history is the
contract and the picture is a function of it. On WARP a certified frame, where Display ran its certified
program, follows the certificate pair's rule through `TemporalFullyLitHistoryOracle`: colour, confidence,
drift and swing within `TemporalSoftwareCompileDivergenceRule`, locks, marks, R8 and depth exact. Hardware
NVIDIA Direct3D 11 takes that oracle's reporting rule on a certified frame. Every child replicates stored R
exactly on every device and frame, since replication does not cross a program pair.

Equal values on a software rasterizer are measurements of a scene, not guarantees. Hosted run 43870310625
(2026-11-16) found WARP's drift one half step apart on certified still frames 2, 3 and 6 with colour equal.
Hosted run 43844224166 (2026-11-16) found llvmpipe's record at most 2 half steps apart on at most 0.0343% of
values, against limits of 9,100 and 500 steps and shares of 1.02% and 0.51%. Hosted run 44003391743
(2026-11-17) found llvmpipe's colour history 3 of 6,535,828 values one half step apart at Quality 1591 by
1027, on the reset frame where every pixel takes the coarse path. Which values differ depends on the scene and
its jitter phase, so `TemporalDetailSceneFixture.Reset` starts every row at phase 0 of its preset's jitter
cycle, and a row's inputs do not depend on the rows before it.

Fine debug views and sampled counts share the fine resolve core and its classification/read bindings.
Each builds the one checked pipeline over the full resolve layout, matching the full set the resolve
binds in every certificate state.
Each sampled pixel initializes its own transport context, including the count grid's sixteen samples per cell.
Their pipelines and staging snapshots belong to the renderer, while the borrowed fine sets follow the history
generation. This keeps pending count readbacks valid across a mode change or resize.

A change of the mode in effect resets history once with `TemporalResetReason.HistoryDetail`. Existing
settings and resize reasons outrank it, since they can cause the fallback. It outranks camera cuts. A mode
change, either size change or release retires the pair and its bindings through the history owner's queue
and bumps the same generation. A reset keeps targets. Invalid history makes every pixel coarse, so the
resolve writes the same colour to all four child targets and the regular fine-grid update seeds the write
side. The [three-backend proof](https://github.com/APKiwiOrg/KhaozEngine/actions/runs/44275447969) verified
bit-exact replication on Metal, Direct3D 11 WARP and Vulkan lavapipe. The Direct3D 11 and Vulkan legs
used software rasterizers. Local Metal validation ran on Apple hardware.

The next frame reads only the side that was written. A later render or offscreen capture leaves both sides,
indices, mode and generation alone. Turning the temporal resolve off retires the store with history.

#### Cost capture

The 2026-11-16 UTC MetalNative capture on an Apple M2 Max compared selected pass intervals. Fine counted
validity, resolve and the fine-grid store, omitting its separate depth and visibility stores. Display split
counted prepare and accumulate, omitting its visibility copy. Display fused counted the resolve alone.
The capture used two moving thin-field scenes over the same textured wall and followed wide box at a 2560 by
1440 display. Native rendered internally at 2560 by 1440 and Quality at 1707 by 960. The fully lit scene is
certified (`certifiedCurrent=True`). Display skips the visibility decision there and Fine runs its checked
program (`visibilitySkipped=False`). The shadowed scene adds a key shadow in view, with `certifiedCurrent=False`
and `visibilitySkipped=False` in every mode. Sun shadows use this checked path. Each case used four warm frames
and eight measured frames on a shared machine. The table predates the early validity exit, the state-first
refusal, the still halo skip and the folded stores. The on-demand `TemporalDetailCostPerfGpuTests` reports
native GPU timestamps and per-frame sums for its selected passes, including every store each mode records.

| Preset | Mode | Pass | Fully lit median ms (min to max) | Shadowed median ms (min to max) |
| --- | --- | --- | --- | --- |
| Native | DisplaySplit | `temporal.prepare` | 0.929 (0.880 to 1.389) | 0.791 (0.757 to 0.850) |
| Native | DisplaySplit | `temporal.accumulate` | 2.926 (2.520 to 3.168) | 3.320 (3.089 to 3.995) |
| Native | Display | `temporal.resolve` | 2.934 (2.861 to 3.110) | 4.517 (4.295 to 4.755) |
| Native | Fine | `temporal.detail-classify` | 1.885 (1.836 to 2.680) | 1.887 (1.833 to 2.188) |
| Native | Fine | `temporal.resolve` | 8.663 (8.390 to 9.563) | 9.343 (9.169 to 9.499) |
| Native | Fine | `temporal.detail-store` | 0.714 (0.673 to 1.137) | 0.751 (0.666 to 0.823) |
| Quality | DisplaySplit | `temporal.prepare` | 0.649 (0.568 to 1.124) | 0.518 (0.472 to 0.565) |
| Quality | DisplaySplit | `temporal.accumulate` | 2.638 (2.397 to 3.108) | 3.641 (3.417 to 3.924) |
| Quality | Display | `temporal.resolve` | 2.815 (2.785 to 2.947) | 4.532 (4.309 to 4.856) |
| Quality | Fine | `temporal.detail-classify` | 2.034 (1.949 to 2.186) | 1.865 (1.812 to 1.950) |
| Quality | Fine | `temporal.resolve` | 8.815 (8.636 to 9.042) | 9.332 (9.110 to 9.570) |
| Quality | Fine | `temporal.detail-store` | 0.676 (0.661 to 0.787) | 0.757 (0.656 to 0.812) |

Fully-lit Native's median of each frame's summed Fine intervals is 11.477 ms (10.938 to 12.275), against Display split's 3.860 ms. The difference is 7.617 ms.
Fully-lit Quality's median of each frame's summed Fine intervals is 11.609 ms (11.353 to 11.743), against Display split's 3.339 ms. The difference is 8.270 ms.
Shadowed Native's median of each frame's summed Fine intervals is 11.994 ms (11.853 to 12.338), against Display split's 4.155 ms. The difference is 7.840 ms.
Shadowed Quality's median of each frame's summed Fine intervals is 11.894 ms (11.739 to 12.292), against Display split's 4.179 ms. The difference is 7.715 ms.
Fine runs validity, the fine resolve with its candidate fetches and transport, and the fine-grid store.
Quality adds a draw that writes previous depth and visibility at the internal size, since those targets cannot
share the display-sized validity pass. Sharing the resolve's clamp texels changed stored and presented bytes.
Branching the store on texel parity, or copying the children into an array first, kept the bytes and did not reliably save time.
Cheaper kernels, fewer candidates, narrower formats and dropping the colour check would change the accepted
signal, so none was built. No timing assertion is added.

Payload remains 64 retained and 33 scratch bytes a display pixel: a fine RGBA16F pair, one R8
classification target and four display-grid RGBA16F child targets. At 1440p these are 225.00 MiB and
116.02 MiB, 341.02 MiB total. The source-derived payload excludes unchanged ordinary histories,
scene/post targets, optional diagnostics, retired generations and driver overhead. It is not residency.
Display split's existing preparation workspace is 24 bytes an internal texel.

The resolve now pays transport once per display pixel using its four held fetches. The fine-grid store
only copies a selected child. Classification leaves early on unreadable history, refuses a non-finite state or record
before its colour fetch, and keeps the strict finite-colour sampling without colour accumulation.
Only slow motion needs a separate candidate-lock prefix. The full accumulation runs once. Split
prepare also writes ordinary depth. Fine's validity pass writes both stores at Native and its depth draw writes
visibility at Quality, so no separate visibility copy remains. Markers end the active Metal encoder, and each interval includes its pass
switches. These small shared-machine blocks are not paired causal measurements, whole-frame times or
a steady-state residency proof. Native Vulkan, Direct3D 11 and consumer acceptance remain separate proof.

Fine resolve, debug and counts run the checked program in every certificate state. The validity pass retains its shared input ABI.

`TemporalDetailExactCostGpuTests` holds every byte the fine history stores and presents to the programs and
pass structure that came before its cost changes. Frozen copies of the validity, resolve, fine-store and
depth-store programs (`KhaozEngine.Render.Tests/Fixtures/taa-fine-frozen/`) supply the original GLSL that the
test device wrapper compiles at shader creation. A second reference view selects their prebuilt translations
by program role and checks the vertex and fragment identities on the submitted draws. Both reference views use
the separate depth draw and visibility copy (`TemporalDetailStores.SeparateForTests`) over the same inputs as
the shipped view. Native and Quality, fully
lit and shadowed, a moving field, a still camera, a pan of 0.08 pixel a frame and one of a third of a pixel
each run 12 frames with a camera cut, and every frame compares R, state, the presented frame, the fine atlas,
the four children, the classification, previous depth and the visibility history under the device comparison
rules, and records each view's pass structure. The six distinct frozen pins equal six rows of
`KhaozEngine.Render.Tests/Gpu/glsl-hashes/non-water-glsl.sha256.txt` at commit `6ecff564d`:
`TemporalDetailClassify.fragment` (`5240b7e3...`), `TemporalDetailClassifyHalf.fragment` (`30fd4288...`),
`TemporalDetailResolve.fragment` (`b49c1472...`), `TemporalDetailResolveHalf.fragment` (`0724a417...`),
`TemporalDetailUpdate.fragment` (`f00ddf16...`, both precisions) and `TemporalDepthStore.fragment`
(`9a6ae3c9...`, both precisions). `NonWaterShaderSourceEqualityTests` held that table to the same composers,
so the frozen programs are the programs shipped then, at both precisions.

## Shimmer record

The record distinguishes alternating jitter error from persistent lighting change. Before clipping and
blending, `lumaChange` is the current reconstruction's weighted-YCoCg luma minus its reprojected history
luma. Drift averages this signed difference and swing averages its absolute value. Both use an
exponential rate of one over the jitter phase count, so the window spans about one jitter cycle at each
preset. The count is 8 at a 1:1 resolution and `ceil(8 * displayOverInternal^2)` when upscaling, capped
at 128 and a ratio of 4. A render-size cap can make even the Native preset upscale. A still thin feature appears and disappears with jitter, giving swing with little drift.
One-way lighting change makes the absolute drift approach swing.

The prior record is bilinearly reprojected with the existing four state texels. Finite state is required.
The record starts empty when history is unavailable, off screen or disoccluded. Cuts, resizes and other
history invalidations therefore cannot seed it from uninitialized storage. A colour-based shading release
keeps stepping the record while discarding accumulated colour and clearing the hold. Its shimmer score is
forced to zero on that frame, so the wider luma clip and longer history do not apply. Retaining the record
lets repeated false releases build the evidence that can veto the next one.
Drift and swing occupy blue and alpha of the existing state targets.
Growing each state target from RG16F to RGBA16F costs exactly **8 bytes per display pixel** across the
pair, or 28.125 MiB at 2560x1440. There is no additional attachment. The chroma floor adds no memory.

The score is `clamp(1 - abs(drift) / max(swing, ShimmerFloor), 0, 1)`, evaluated after the record steps.
It is zero unless swing reaches the floor, motion is below the still limit, reactive input is zero and
this frame's absolute change is at most the configured number of swings. Where exported key-shadow
visibility changes, either through the existing depth-qualified neighbourhood release or the centre
texel comparison at the reprojected surface point, the score is also zero. The centre check reads only
while the score is positive and the neighbourhood has not released. It has no depth qualification,
because a miss only retains the luma record's score. A shadow crossing an already shimmering receiver
must not be mistaken for jitter.

| Constant | Value | Purpose |
| --- | ---: | --- |
| `ShimmerFloor` | 1/32 | Ignore small weighted-luma noise before classifying shimmer. |
| `ShimmerStillPixels` | 0.25 display pixel | Keep moving pixels on the original response and clip. |
| `ShimmerChangeBand` | 3 | Reject abrupt real changes larger than three swings. |
| `VisibilityShimmerGate` | 0.1 | Suppress shimmer retention where key-shadow visibility changes. |
| `LockShimmerGate` | 0.5 | Require prior-record flicker evidence for slower lock loss. |
| `LockShimmerChangeBand` | 1 | Keep the current change within one prior swing for slower lock loss. |
| `ShadingFlickerGate` | 0.25 | Veto a colour release with prior-record still-flicker evidence. |
| `ShimmerClipGain` | 0.35 | Extend each luma face by score times swing times this gain. |
| `MaxStillAccumulation` | 63 | Allow approximately one-in-64 current weight at full score. |
| `ChromaPrecisionFloorSteps` | 4 | Cover binary16 RGB rounding in nearly degenerate chroma intervals. |

**Clip set and release set.** Shading release judges the original, unwidened variance box. Only the
final clip uses luma bounds extended by `ShimmerClipGain * score * swing` on both sides. This keeps
jitter-missed detail without letting the widened interval hide real shading change. Chroma receives
the precision floor below, independently of the score. The accumulated-weight cap interpolates from
the existing motion cap to 63 with the score. Zero score retains the original cap exactly, while full
score lowers the current sample's sawtooth by roughly four times. Reactive content still reduces
accumulation, and a shading release that fires still clears it. The lock's ridge classification and its
motion, reactive, edge and visibility release gates stay the same.
`SceneDebugView.Shimmer` overlays blue in proportion to the final score against the dimmed
scene, under TAA only. Untinted pixels can still receive the chroma floor because it uses the still test.

**Still-flicker colour-release veto.** A still feature can alias with jitter far enough from its history
to trip the colour-based shading release. Before a candidate release takes effect,
`temporalShadingFlickerVeto` evaluates `temporalShimmerScore` from the prior `historyRecord`, passing zero
for luma change, and requires at least `ShadingFlickerGate`. Omitting this frame's change band is deliberate,
because a pixel the release judges usually has a large change. The score still requires motion below
`ShimmerStillPixels`, no reactive input and swing at least `ShimmerFloor`. In programs that read exported
visibility, the veto also requires both no neighbourhood visibility release and no centre-texel visibility
change at the reprojected surface point. A passing shadow therefore keeps the colour release available,
including a centre change too narrow for the neighbourhood release.

The veto only cancels a colour release that would otherwise fire. The original depth, ridge, variance-box
and ring tests, `ShadingMaxUpscale` and ordinary accumulation remain unchanged. Native and Quality can take
the veto. Balanced remains outside the colour release. Lock decay and hold keep their ordinary behaviour
on a vetoed frame. There is no timeout promising a release on a real light step over an already flickering
pixel. Ordinary variance-clip convergence protects that case, and the Native and Quality light-step facts
require settling no slower than the previous resolve. No storage, attachment or binding is added.

The veto may raise hardware Quality textured-shadow grain by at most 0.3 percent over its previous
bound. Metal measures `0.008050609225118865`, and its bound is `0.008051`, rounded upward to six decimals
from the previous `0.008032`. The ceiling is `0.008056`. WARP and lavapipe take per-driver
Quality grain allowances for this veto under the same 0.3 percent limit. WARP measures
`0.008026231982708597` with a bound of `0.008027`,
and lavapipe measures `0.00805979192662034` with a bound of `0.008060`. Each rounds its own measurement
upward to six decimals, within the ceilings of `0.008038` for WARP and `0.008064` for lavapipe.
Native's `0.0113` bound and every other design D bound stay unchanged. Balanced grain remains report-only.
The frozen D oracle undoes the whole veto and release-record change before its earlier rewrites, so D's
program hashes, behaviour and precision-floor comparison retain their original contracts.

**Still-flicker lock.** Before lock decay, `temporalStillLockLoss` evaluates the score using the prior
`historyRecord` and this frame's `lumaChange`. The slower loss requires a score of at least `LockShimmerGate`
and an absolute change no larger than `LockShimmerChangeBand` times the prior swing. The score already requires
motion below `ShimmerStillPixels`, no reactive input and swing at least `ShimmerFloor`. The tighter change band
belongs only to lock evidence. A ramp under a flickering line can retain an alternating record while its current
change grows beyond one swing, so that frame keeps ordinary decay. The clip and accumulation still use their
unchanged score and three-swing band.

Where this evidence holds, the lock loses `temporalShimmerRate()`, about 1/18 at Quality. Otherwise it loses
`LockDecay`, 1/8. In programs that read exported visibility, a centre-texel visibility change vetoes the slower
loss before decay, including a change that the neighbourhood release misses. This comparison runs only when
the selected loss differs from `LockDecay`. Ridge refresh and the motion, reactive, edge and visibility releases
then run as before. No storage, attachment or binding is added.

A global cycle-length decay was rejected because it trails moving unkeyed lines. Restricting it to still flicker
keeps that motion response. A 1:1 render is numerically unchanged because its eight-phase rate is already 1/8.
The rule follows the actual display-to-internal ratio, so Native under a render-size cap takes it when upscaling.
The existing half-`LockDecay` disocclusion threshold stays. At Quality the slower lock counts as refreshed for one
extra frame, while the narrow-crossing and passing-box facts retain their bounds.

### Still-pixel chroma precision

The final radial clip floors only its Co and Cg half-widths on still pixels. The still test is `motionPixels < ShimmerStillPixels`,
using the same display-pixel motion as the shimmer score in `temporalAccumulatePixel`. Moving pixels
retain the existing coupled clip to discard stale colour. A shadow moving over a still receiver does
not move that receiver's pixel, so it still takes the floor. Binary16 RGB history can carry independent
channel-rounding errors larger than a nearly degenerate weighted-chroma interval. A radial correction toward the
neighbourhood centre then moves already valid luma by far more than the chroma error. A shallow
coloured step with nearly equal nonzero Cg reproduces the eave failure without overlapping geometry.
The ridge lock correctly stays quiet on this monotone step, so extending its lock would hide the
precision defect and risk holding real lighting changes.

Let `u` be binary16 binade spacing at the largest nonnegative RGB history component, with a
`2^-24` subnormal minimum. Let `L` be Rec.709 history luma and `C` be weighted Co or Cg. Each
chroma half-width is at least `ChromaPrecisionFloorSteps * u * (1 + abs(C)) / max(1 + L - u, 1e-4)`.
`ChromaPrecisionFloorSteps` is 4. Each chroma row's absolute coefficients sum to one. The denominator
accounts for the weighting change caused by RGB rounding. The luma box, shimmer band,
history cap, release gates and hold interpolation remain. The floor adds scalar and vector arithmetic,
with no texture fetch, texture allocation or history memory. Its frozen-D undo restores the exact
original clip and removes its tuning declaration before comparing shipped-D source and compiled pins.

The random-frame visibility resolve A/B fact uses a separate D oracle with this still-pixel
floor. Its still receivers reproduce the floorless precision flash, so colour equality requires both
sides to use the floored clip. This oracle undoes every other post-D change,
preserves D's shading-release extent, and restores only the final clip plus its floor and still-gate
constants. The pure frozen D oracle, source hashes and compiled counts remain unchanged.

The precision-safe chroma floor removes the precision flash and costs these three measured Native
moving-shadow comparisons. Their bounds rise to the measured cost. Only the named comparison changes.
Original design D limits remain on every other comparison.

| Metal comparison | Original enforced maximum | Current parameter | Current maximum |
| --- | ---: | ---: | ---: |
| S 8 px advancing textured tail / 1 px tail | 1.5 times slow tail | multiplier 1.6110857276476138 | 0.004814718453646 at slow tail 0.0029884930212103486 |
| S 8 px retreating absolute textured tail | 0.007221576276167364 | baseline 0.007580620435507 | 0.007581120435507 |
| MS 2 leading textured rim error | 0.00352495 | baseline 0.003235554347737 | 0.003559659782511 |

The absolute-tail allowance remains `0.0000005`. The rim uses `(baseline + 0.0000005) * 1.1`,
with reference, temporal-error and other fields unchanged. The advancing multiplier applies only to
Native S 8 px advancing. Backend-specific values may rise only to that backend's measured cost and
only within 10 percent of its original design D bound. Any other failing design D comparison or any
increase above that ceiling requires owner approval. These limits are fixed independently
of later milestones. Each cost is measured on the shipped compiled shaders. A compiler change that
lowers the same arithmetic differently, such as fused against separate multiply and add, moves a cost
by single FP16 colour steps, and that cost is measured again under the same ceiling.

WARP and lavapipe use their own measured costs under the same rule. Only these software parameters
change. Lavapipe's Native MS 2 leading textured rim
error `0.00352189149420995` stays below its original `0.00359095` maximum, so its baseline remains
`0.003264`. All increases below are less than 10 percent of the corresponding original D maximum.

| Software comparison | Original enforced maximum | Current parameter | Current maximum |
| --- | ---: | ---: | ---: |
| WARP S 8 px advancing textured tail / 1 px tail | 1.5 times slow tail | multiplier 1.605790596957714 | 0.004802969203942 at slow tail 0.0029910308436487004 |
| WARP S 8 px retreating absolute textured tail | 0.007223297931709032 | baseline 0.007584627119477 | 0.007585127119477 |
| WARP MS 2 leading textured rim error | 0.00350955 | baseline 0.003238986111211 | 0.003563434722332 |
| lavapipe S 8 px advancing textured tail / 1 px tail | 1.5 times slow tail | multiplier 1.570065765107464 | 0.004799195509288 at slow tail 0.0030566843860575796 |
| lavapipe S 8 px retreating absolute textured tail | 0.007246004857927269 | baseline 0.007607362248486 | 0.007607862248486 |

## Sun shadow following

The sun shadow fit uses `Post.Temporal.ShadowLightHoldTexels` while temporal anti-aliasing is active. Its default
is 0, so a moving sun is followed every frame. Other AA modes retain `ShadowSettings.ShadowLightHoldTexels`,
default 1. Both budgets use `ShadowSettings.ShadowLightHoldCasterHeight`, default 12. A positive budget holds
the last fitted direction until the shadow has moved by the budget in shadow-map texels. Negative and NaN
values behave as zero. The first render latches the frame's resolve decision before its cascade fit, and every
render of that frame selects the budget from that decision. A live settings read could change the budget on
a later render that never resolves. The wider `TemporalActive` also includes the motion-vector debug view and
the temporal test seam, so it cannot select the budget either. Switching AA mode between renders applies the
other budget to the existing held state on the next frame.

Holding the light input avoids atlas re-records, but makes a slowly moving shadow jump on each re-fit. The
resolve must pass those real shading changes through. On the daylight rig at `0.2f / 60f` degrees per frame,
the one-texel hold re-fits every six frames and moves the edge 0.978 display pixels. Measured on Metal, its
largest pair change is 2.96 times the factor-4 spatial reference at Native and 1.98 times at Quality. Following
reduces those ratios to 1.73 and 0.85. Tracking RMS improves from 0.794 to 0.554 display pixels at Native and
from 1.150 to 0.935 at Quality.

Following adds no measured wobble to the shadow signal. The spatial AA control with hold 0 tracks the reference
to 0.014 display pixels RMS and has the reference's own spike ratio. A cross-fade is therefore not added. It
would smooth an already smooth shadow input without addressing the resolve limit below.

The saving matters in fully static scenes. In `ShadowRerecordBenchGpuTests` on Metal, a trace-shaped scene with
4593 instances, 1525 rigid casters and four 2048 cascades changes from 0 recorded frames out of 200 with hold 1
to 200 out of 200 with hold 0. Mean shadow recording time changes from 0.087 to 0.230 ms per frame. These are
wall-clock upper bounds, not GPU timestamps or timing gates. A scene whose animated casters already dirty the
atlas every frame adds no re-records. Set `scene.Post.Temporal.ShadowLightHoldTexels = 1f` when the static-scene
saving is needed under TAA. Fractional holds such as 0.5 and 0.25 beat against the jitter cycle, giving
non-monotonic pulses, and are not recommended.

`TemporalDaylightShadowGpuTests` guards the daylight behavior at Native and Quality, with Balanced printed only.
The plain following peak is at most 2.0 times the reference at Native and 1.25 times at Quality. The held
control must exceed that bound, so a fixture that stops stepping cannot pass silently. Following must also
track the reference no worse in RMS and add no outside-band sparkle. The ridged receiver's peak must be below
the held control's, with sparkle bounded by the held count plus 2 percent rounded up, at least two pixels.
The matched still-sun additive peak budget is reported only because its measured Quality headroom is 4.6
percent, too thin to assume across drivers. `ShadowLightHoldGpuTests` guards budget selection, disabled values,
debug requesters and mode switching without weakening the existing non-temporal facts.

**Known Native resolve limit.** A creeping shadow still catches up once per eight-frame jitter cycle. The
variance clip box is gathered over the jittered 3x3 sample lattice while current colour is reconstructed at the
display site. The box therefore moves with the jitter. On one phase, lagging history falls outside it and the
clip corrects at once. The colour release amplifies the correction by resetting accumulated weight. Following
removes the hold-cadence pulse, but leaves this separate resolve response. Quality spreads the decisions over
18 phases and stays within the reference's peak change on this rig. Centring the clip box on reconstructed
luma was rejected because it breaks 24 existing behavior facts, including still thin detail, drifting-line
trails, textured grain and ghosting. Fixing this limit needs its own resolve design, tracked in
[#1764](https://github.com/APKiwiOrg/KhaozEngine/issues/1764). No resolve or shader change accompanies shadow
following.

## 4. Sharpening

A robust contrast adaptive sharpen runs after tonemapping at display resolution. It limits each pixel's sharpening
by its neighbourhood's local contrast, so it cannot ring or reintroduce the shimmer the resolve removed.
`Post.Temporal.Sharpness` runs from 0 to 1 with a default of 0.25, which is light, in keeping with stability first.

## 5. Texture detail under upscaling

A texture sampled at the internal resolution picks a blurrier mip level than the display needs. Every material
sampling site applies a mip bias of `log2(internal / display) + Post.Temporal.MipBiasOffset` through a frame uniform,
by scaling both texture gradients by `exp2(bias)`. Metal samplers have no LOD bias, and on Apple GPUs the shader's own
`bias` argument through an anisotropic sampler does not shift the LOD as it does through a trilinear one, while a
gradient scale moves the isotropic and the anisotropic LOD alike on every backend. The offset defaults to minus 0.5,
tuned against a checkerboard golden, and the bias is zero when temporal is off, so today's output is
unchanged.

## 6. Public API

- `AntiAliasing.Temporal`, a new mode, and `AntiAliasingMode.Temporal`. Anti-aliasing resolution refuses it with
  Pixelated and never combines it with MSAA.
- `Post.Temporal.Upscale` (`TemporalUpscale.Native`, `Quality`, `Balanced`, `Performance` or `UltraPerformance`), the
  nullable `Post.Temporal.UpscaleRatio` that overrides it, `Post.Temporal.Sharpness` and
  `Post.Temporal.MipBiasOffset`, beside the foundations' cut thresholds.
- `Post.Temporal.HistoryDetail` and `Post.Temporal.HistoryDetailPixelLimit` select the
  [fine colour store](#fine-colour-store). The read-only `Scene3D.TemporalHistoryDetailInEffect` and
  `Scene3D.TemporalHistoryDetailFallback` report the selected grid and the reason Fine was refused.
- `Scene3D.LastTemporalDiagnostics` gains the internal and display sizes, the preset, and per-frame counts of
  disoccluded, reactive and clipped pixels, sampled on a coarse grid so reading them costs nothing measurable.
- `Scene3D.DebugView` includes `History`, `Disocclusion`, `Reactive` and `Shimmer`.

## 7. Testing and acceptance

GPU tests run on all three backends through the foundations' multi-frame fixture, with deterministic time and camera
paths.

1. **Convergence.** A static scene of thin geometry converges to within tolerance of an 8x supersampled reference
   after 32 frames.
2. **Stability.** A slow camera pan over thin geometry flickers less, by the grass probe's flip metric, than MSAA 4x
   on the same path. It turns the trace MSAA 4x leaves under camera motion into a test.
3. **Ghosting.** A keyed object crossing the view leaves no trail longer than one display pixel two frames after it
   passes. A particle burst over a moving background does the same through the reactive estimate.
4. **Disocclusion.** A revealed background shows no history from the object that covered it.
5. **Cuts and resets.** The frame after `CameraCut`, a resize or a preset change matches a from-scratch render.
6. **Upscaling.** At `Quality` a converged still frame is closer to a native reference than the same frame bilinearly
   upscaled, on a resolution chart golden.
7. **Mip bias.** A textured checkerboard at `Performance` keeps the native reference's detail within tolerance.
8. **Byte identity off.** With temporal off, every committed golden is unchanged.
9. **Display cost baseline.** On town and meadow paths on Apple silicon, the Display resolve and sharpen
   together cost under 1.0 ms at 2560x1440 display. At the default upscale preset, Display's whole-frame time
   was lower than MSAA 4x in the same probe. For Fine, see the [cost capture](#cost-capture).
10. **No steady allocation** with temporal active.

The current still-detail source is pinned like any other shader edit, by the composed-source and emission
tables [RENDER-PIPELINE.md](../RENDER-PIPELINE.md) describes. The pure D oracle and its pins are unchanged.

`TemporalMotionClarityGpuTests` compares Display and Fine on the same moving blades and textured panel,
against FXAA and a factor-four spatial reference. Translation and fixed-eye rotation cover 0.5, 1.37 and
3.3 display pixels per frame. Native and Quality require higher moving detail energy, lower luma RMS,
added change within the larger of Display and FXAA, and sustained stop recovery no slower than Display.
Balanced is reported. The shared scene has an aged-versus-fresh image parity check.

Fine also runs the existing absolute image limits in the ghosting, fast-edge, stability and zoom,
convergence, reset, sub-texel line and blade, follow-line, narrow-crossing and passing-box classes.
Shadow grain retention, ordinary fast-to-slow shadow tails and moving-object tails against their own
far region also assert in Fine with the same live image bounds.
The diagonal and shadow-lag matrices reuse lazy fixture scenes with cold history and aligned jitter,
and each has an aged-versus-fresh parity fact. A shadow fixture retains one renderer and selects prebuilt
programs for the current capture's gate by program role. Turning TAA off retires history and fine passes,
while retaining that renderer. The moving-shade parity fact crosses a wider gate back to production
before comparing complete images. Moving-shade assertions and reports use one evaluator.
Recovery captures return an unsettled result when the window ends, so a Diagnostic row still prints it.
Their Display rows keep their original bounds. The live fine-path export is compared with the decision
probe's count before that probe supplies a gate study.

### Fine limits on the moving protocols

The default mode asserts its own limits on the moving protocols, at the production gate only. Moving shade
lag, shadow edge lag, moving shade rim, diagonal detail, stable texture detail, stable peak, texture light,
textured shadow grain, follow camera, follow stop, follow phase and perspective follow each run Fine as a
theory row of the fact that asserts Display, on the same scene, cells and frames. Fine asserts on every
device class Display asserts on: hardware, WARP and lavapipe. Texture light asserts on hardware only and
reports on WARP and lavapipe, as Display does, since those classes have no paired controls. Long hold follow
stays report only in both modes, because Display asserts nothing there either. Its cells over their bounds
are an open finding, not a regression guard. Every asserted cell prints one
`REPORT|<family>|<gate>|<cell>|<mode>=<value>|bound=<bound>` line before its assertion, so a failing hosted
cell still shows its value.

Fine's limit in a cell is Display's own bound for that cell and device class wherever Fine is inside it. A
cell Fine measures outside it takes a baseline of Fine's own beside Display's, in the same test type and row
shape, with that table's unchanged tolerance rule, and Display's rows keep their bytes:

| Family | Cells | Device classes | Source |
| --- | --- | --- | --- |
| Diagonal detail, raw change | the twelve `pan0.3` cells | hardware, WARP, lavapipe | Metal on the measuring machine (2026-11-29), hosted run 46163068231 |
| Follow camera, trail pixels | Quality 2.5 px, near and past the reach | hardware | Metal on the measuring machine (2026-11-29) |
| Moving shade lag, absolute textured tail | Native S 8.0 px retreating | lavapipe | hosted run 46163068231 |

The diagonal rows keep Display's error, temporal error and reference for their class and take Fine's
measured raw change. Closer tracking of a panning line raises raw change while error falls. On hardware at
Quality 45deg 2h pan0.3, Display's baseline change is 0.001024 and error 0.005485, Fine measures change 0.001647
and error 0.003946, and the reference's own change is 0.003729. The follow camera rows apply the protocol's
own rule (acceptance 3 where the worst over the phases meets it, else that worst and about a quarter more, at
least 2) to Fine's worst of 4 pixels at phase 0. They hold on hardware only. Hosted run 46189832028 measured
Fine at 2 pixels in both cells on WARP and on lavapipe, inside Display's acceptance 3 (2 pixels of 510 near
and of 480 past the reach), so those classes hold Fine to Display's bound. The lavapipe tail measured
0.007607868416811184, 6e-9 above Display's recorded lavapipe baseline plus its allowance.

The fine history has run only on Apple Metal hardware and on the hosted software rasterizers, never on
Direct3D 11 or Vulkan hardware, so its limits are proven on those devices only. The software class rows were
recorded from hosted run 46163068231 and held again in run 46189832028.

### Gate study

The gate study compares the original gate (`TemporalDetailGate.Original`: untrusted history and the
followed and band marks, with the lock rule), untrusted-history-only admission (`Narrower`), that admission
with the lock rule (L, `Production`), that admission with followed/band marks (M, `MarksOnly`), and the
original gate plus clip, visibility-release and reactive observations (`Wider`). Every variant retains the
still epsilon. The test fixture selects the corresponding prebuilt shader variant for each program role.
`KE_TEMPORAL_DETAIL_TEST_GATE` selects a gate for asserting test processes, and the `REPORT|` lines name it,
so the moving protocols' asserting facts run the study one gate a process. `KE_TEMPORAL_DETAIL_REPORT_GATES`
selects the gate rows of the motion clarity and still detail Diagnostic facts without repeating earlier
captures.

The production gate is L. It passed all 347 focused Metal cases, including the restored live shadow
contracts, jitter-only thin detail, cold still identity and the stored mean (Apple M2 Max, MetalNative,
2026-11-15 UTC). The Native and Quality
report-only cells select it by the fewest new crossings of existing limits among admissible gates.
A new crossing means Display meets that row's old inequality and Fine does not. Fixed is the reverse.
The inequality's recorded direction is used explicitly. The five rows were measured on an Apple M2 Max
with MetalNative on 2026-11-15 UTC, 5,134 report records and 2,416 bounded Native and Quality cells a gate.
The study ran again for `Original` and `Production` on 2026-11-17 UTC and reproduced both rows: every L
record identical, every original-gate record identical but one follow-stop value that moved by 0.00016 on
the same side of its bound.

| Gate | New crossings | Fixed crossings | New direct follow-stop crossings | Admissibility |
| --- | --- | --- | --- | --- |
| Original, lock and marks | 69 | 6 | 33 | Pass |
| Narrower, neither lock nor marks | 27 | 9 | 0 | Fails four Native thin-detail rows |
| L, lock only, now production | 25 | 9 | 0 | Pass |
| M, marks only | 130 | 6 | 64 | Fails four Native thin-detail rows |
| Wider, original plus clip, visibility release and reactive | 71 | 4 | 34 | Fails rig energy/RMS orderings |

L and the original gate have identical rig energy, RMS, added change, recovery and fine-path share at
every measured quality. L retains all Native and Quality moving-detail orderings and existing absolute
image limits. The narrower and M gates lose the thin-detail contract, so their crossing counts cannot
make them admissible. The wider gate loses detail or RMS improvement in some rig cells, so its added
observations are not admission rules. The follow and diagonal-detail cells that still cross their recorded
limits under L carry the baselines of Fine's own listed under
[Fine limits on the moving protocols](#fine-limits-on-the-moving-protocols).

## Consumer adoption

The consumer game's adoption runs in that game on the released engine and has its own implementation plan.
Its design is set here so the foundations and the resolve serve it.

1. **Motion keys** on everything that moves. The avatar's rigid parts derive keys with `MotionKey.Combine` from the
   body's session id and the part index, for the local player and every remote body. Monsters, held items and any
   other body part do the same. Carcasses, ground drops and placed props are static and need none. Foliage and
   particles are handled by the engine.
2. **Settings.** `Anti-aliasing` gains `TAA`. A new `Render quality` row offers `Native`, `Quality`, `Balanced` and
   `Performance`, and applies only while `TAA` is selected. The grass wind fade keeps following the anti-aliasing
   choice, with its `TAA` value set by measurement.
3. **Default.** A moving-camera version of the shimmer probe measures `FXAA`, `MSAA 4x` and `TAA` at each preset on
   the town, forest and meadow paths, for flicker and for frame time. The recommended default is the cheapest `TAA`
   preset that beats `MSAA 4x` on flicker, and a played check of that preset against `MSAA 4x` on the same paths
   confirms it before it ships.
4. **Ledger and changelog.** `docs/ENGINE-INTEGRATION.md` records the adoption and the measured table, and the staged
   player changelog entry describes the new options.

## Out of scope

- Dynamic resolution. The resolve takes per-frame input sizes so it can follow.
- Machine-learned upscalers, and vendor upscalers such as MetalFX, DLSS or FSR. A `ITemporalUpscaler` seam is not
  added until a second implementation exists.
- Motion blur, screen-space reflections and temporal ambient occlusion, which reuse the foundations' parts later.

## Risks

1. **Thin feature retention is the hardest part to tune.** Too strong and moving grass smears, too weak and it
   shimmers. The stability test and the ghosting test pin both sides, and a played check of moving grass for smear and
   shimmer is the last word.
2. **History memory at high display resolution.** A 3456x2234 display holds two history colour targets and two
   confidence targets, plus internal-resolution previous depths, motion, opaque colour and visibility. The
   visibility attachment and history pair add three bytes per internal texel, excluding alignment and retirement
   overlap. See amendment 35 and the current consumer memory accounting in `docs/USING-KHAOZENGINE.md`.
3. **Moving distortion after the resolve** changes the look of heat haze slightly. The distortion goldens are rebaked
   with that cause named.
4. **Every material sampling site takes the mip bias.** A missed site shows as one blurrier material under upscaling.
   A test enumerates the material programs and requires the bias uniform in each.
5. **The shader list and hash table cost** of the foundations applies again for each new program.

## Plan amendments

Implementation review established the contract amendments below.

1. A fifth preset, `UltraPerformance` at 1/3 per axis (72 jitter phases), and `UpscaleRatio` from 0.33 to 1.0. At a
   3456x2234 display even `Performance` shades more pixels than a fixed 1600x900 target, so the frame-time line needs a
   cheaper preset.
2. History colour is RGBA16F with RGBA16F confidence, stability and the shimmer record (drift and swing), not
   R11G11B10, which is not a seam format, is not a guaranteed Vulkan render target, and whose mantissa stalls a 1/16
   blend. At a 3456x2234 display on `Quality` the history holds about 275 MB, plus about 155 MB of display-size post
   targets, against risk 2's estimate.
3. Previous depth is a pair of linear view depth targets. The dedicated depth pass, split preparation and
   Fine's folded stores use the same depth expression.
4. `PixelPostProcess` takes an `IPostChainTargets` interface so the chain runs at display size.
5. In temporal mode the background draws before the transparents that render into the model target. With temporal off
   the order is unchanged, and its existing sky-over-transparents bug is
   [#1153](https://github.com/APKiwiOrg/KhaozEngine/issues/1153).
6. History targets survive `Invalidate` and are released only when the resolve stops.
7. The mip bias rides the free `Params.z` and `Params.w` lanes of the frame block, and every material tap scales its
   gradients by the bias instead of taking a bias argument: the model taps from the UV inside `materialSample`, the
   ground taps from hoisted world-space derivatives.
8. Temporal counts are sampled on request through `Scene3D.RequestTemporalCounts()`, because every backend's readback
   drains the device.
9. A screen-fixed starfield background takes zero motion instead of the sky's rotation reprojection.
10. In temporal mode the toon edge outline runs on the internal images before the resolve, so its lines are
    accumulated rather than jittered. A non-black outline colour mixes before the tonemap there.
11. The consumer game's adoption keys carcasses, which move through their 0.9 s collapse.
12. The release version is chosen at release time by the ride rule: an untagged staged minor is ridden.
13. The distortion offset field keeps its internal-relative size. Only its apply pass moves to the display resolution,
    after the resolve.
14. A frame resolves on its first render only. A later render inside the frame, such as an offscreen capture, may use
    another camera or size while its motion pairs with the first render's previous view, so it is never resolved. It
    renders unjittered and runs the internal post chain, bloom included, on a post chain of its own, so it looks like a
    render without temporal anti-aliasing at the internal size. It leaves the history targets, their pair and their
    contents untouched, and neither post chain is rebound per frame.
15. Under the resolve the internal targets carry no bloom or ping pair, because the display chain has its own. The first
    later render at the same internal size adds both in place, never by recreating targets an earlier render in the
    frame still reads, and they stay until temporal anti-aliasing turns off, so a host that captures every frame at that
    size reallocates nothing per frame. A later render at another size resizes the internal targets, which recreates
    them ([#1167](https://github.com/APKiwiOrg/KhaozEngine/issues/1167)).
16. The frozen layer of the screen dissolve (`TransitionRenderer`) is captured from the internal colour before the post
    chain in every mode, so under the resolve it holds an unresolved internal frame
    ([#1166](https://github.com/APKiwiOrg/KhaozEngine/issues/1166)).
17. Step 3's depth test is one-sided and its expected depth assumes a static point, so it runs only where the dilated
    texel's motion carries its own sample within `MovingSurfaceInternalPixels` (half an internal pixel), plus
    `MovingSurfaceMotionFraction` (1/1024) of that motion, of the UV the camera alone gives that point. A surface that
    moved skips the test. Under a perspective camera so does a static point on or behind last frame's camera plane.
    Under an orthographic camera that point keeps the test and is rejected as disoccluded, because its expected depth
    is not in front. A surface moving out from behind a static occluder therefore keeps no disocclusion test and relies
    on neighbourhood clipping (step 5).
18. Step 4's kernel is the product of two 1D Lanczos 2 weights, one per axis, not a radial Lanczos 2 on the distance.
    The same product at display scale gives the current sample's weight.
19. Step 6's lock also releases at a moving edge, where the centre texel moves otherwise than the dilated nearest
    surface: it is scaled down by `LockEdgeRelease` per internal pixel of that difference. Where the difference passes
    `LockEdgeMotionFraction` of the dilated motion and `LockEdgeFloorInternalPixels`, and all four stored previous
    depths lie farther than the moving surface's expected depth by more than the disocclusion tolerance, the history
    there is a farther surface's, and the lock read with it is dropped before a ridge can refresh it.
20. The sharpen runs only on the display chain of a resolving frame. A later render inside the frame runs the internal
    chain and is never sharpened, and neither is a frame with temporal anti-aliasing off or with a sharpness of 0, so
    their output is byte-identical to a chain without the pass. `Sharpness` above 1 counts as 1, and a negative or NaN
    value as 0. The pass limits its lobe so that input in 0 to 1 stays there, and clamps its output to 0 to 1. In the
    HDR order it runs directly after the tonemap, whose three operators all leave colour in 0 to 1, so it reads the
    display-referred image RCAS expects and its clamp changes nothing. The legacy order has no tonemap, so there it runs
    first, after the distortion apply. Its scene colour is 8-bit and already display-referred, but the resolve writes
    half float floored at 0 and not clamped at 1, so it can leave a channel slightly above 1. The limiter gives no lobe
    to a pixel with a tap above 1 in its cross, and the clamp cuts that overshoot to 1, which the 8-bit ping the pass
    writes would cut anyway. In both orders it precedes palette quantize and the edge outline, so it never sharpens a
    palette step or an outline, and it counts in both flip parities.
21. Acceptance 1 is measured with HDR off, on the legacy chain, which has no tonemap. The resolve, MSAA and the 8x
    supersampled reference then all average the same display values, so the order of averaging and tonemapping cannot
    matter. The resolve blends in the luma-weighted space `c / (1 + luma)` as its firefly protection, so a high-contrast
    thin feature converges to the luma-weighted average of its samples, which is darker than their box average. A white
    bar a third of a pixel wide on black reads about 0.2 where the box average gives 0.33. That is by design. So the
    mid-contrast thin geometry gate compares with the plain box-filtered reference, and the high-contrast gate compares
    with a reference averaged the same way the resolve averages. Both gates hold on every frame from 32 to 48, not on
    one frame alone.
22. Acceptance 2 is not measured by the grass probe's flip metric, because raw flips reward blur: a thin feature
    crossing a pixel flips it under every mode, an ideal filter included, and only an image smoothed over time flips
    less. Stability is measured with HDR off against a per-frame supersampled reference sequence of the same camera
    path. The slow pan over thin geometry is asserted as added change, the frame-to-frame change the output makes and
    the reference does not, compared with MSAA 4x's. Sharpness floors guard the blur that added change cannot see, and
    a shimmer guard keeps the temporal error within 1.15 times a frozen image's. The default isometric camera's zoom is
    asserted as its temporal error after a 5 by 5 low-pass, against a one-frame-lag control (the reference sequence one
    frame late) and against no anti-aliasing.
23. Step 1's dilation and step 3's depth test give way beside a fast moving edge and around a revealed place. Where the
    dilated nearest surface moved (its depth test is skipped), the centre texel lies farther than it by more than the
    disocclusion tolerance, and the two move more than `DilationReachInternalPixels` (1.25 internal pixels) apart, the
    dilated motion carries the pixel onto another texel of the farther surface, so the pixel reprojects by its centre
    texel's own motion and depth. A still nearer surface keeps dilation, under a camera's translation and against the
    sky alike. Step 3 also disoccludes a pixel whose expected surface shows under `DisocclusionVisibleShare` (half) of
    the bilinear weight of its four stored depths, unless the nearest of them is narrow, its run of texels along a row
    or a column at most two long, as sub-texel blades alone or side by side are, and no moving surface showed there last
    frame, or the lock the pixel carries lies within half of `LockDecay` of whole, which a ridge refreshed on the last
    frame, or one frame earlier at Quality under the still-flicker decay. The stored lock records that fact: where the
    surface the pixel reprojected by moved, the dilated nearest or, beside a fast edge, the centre texel's own, the
    confidence and stability target holds minus one minus the lock, and minus three minus the lock where the pixel
    followed a nearer surface's edge (the band, below), and both read back unchanged. Any lock
    whose hold is whole also kept the history where a ridged, textured keyed box crossing the textured wall at 2 display
    pixels a frame left, since its motion releases only a third of its locks: 10 and 39 of 420 trail pixels at Native
    and Quality, against 3 and 4 now. Before, a keyed box crossing a textured wall at 4 display pixels a frame left the
    column behind its trailing edge holding a wall texel 4 pixels away at full confidence, and kept its own colour in
    the ring of pixels around its old place, whose footprints reached past its edge: 63 and 180 of 840 trail pixels at
    Native and Quality passed a freshly revealed wall's difference by more than 0.05, against 1 and 0 now. The cost
    falls on a moving object's edge pixels whose centre texel lies on the farther surface. They now read their own
    history, not the edge carried along. A keyed box tilted and crossing the flat wall at 2 internal pixels a frame
    averages a luma error of 0.00146 and 0.00173 over its edges at Native and Quality against 0.0008 and 0.0014, and the
    temporal error over the band it crosses rose from 0.00085 and 0.00168 to 0.00208 and 0.00260. A keyed line one
    internal pixel wide kept only 0.26 of its reference energy over its own coverage at both presets, where dilation
    kept 1.06 and 0.94 but smeared it to 2.09 and 1.28 over the band with an 8 pixel trail at Native, until the moving
    share's colour described below gave it back. The energy summed over the band is no measure of the line, because it
    also counts luma the pixels the line left keep, where the reference shows only background: while the narrow
    exception kept their history it read 0.69 and 0.43 against 0.26 over the coverage. At the moving edges of the 30
    pixel box on the flat wall fast flips rose from 0.0000 and 0.0007 to 0.0061 and 0.0071 at Performance and
    UltraPerformance, with UltraPerformance's added change rising from 0.0034 to 0.0042. A keyed line one or two
    internal texels wide that moved on at 2 internal pixels a frame is as narrow as a still blade the jitter missed, and
    while the narrow exception took any narrow feature it kept the line's colour where it left over the textured wall:
    128 and 177 trail pixels at Native and Quality for the line one texel wide and 50 and 136 for two, against
    acceptance 3's 2 and 3. The stored state's veto brought them to 11 and 23, and 0 and 3, and the moving share's
    colour to 0 and 8, and 0 and 0, passing a freshly revealed wall's difference by more than 0.05. The line one texel
    wide kept 8 at Quality because its colour reaches its neighbours through the reconstruction, and over a grey texture
    the clip, whose chroma range is nothing, pulls such a pixel's luma to the neighbourhood mean at full confidence
    ([#1186](https://github.com/APKiwiOrg/KhaozEngine/issues/1186)). It keeps 1 since a moving surface's footprint holds
    its history only whole, as below, and `TemporalNarrowCrossingGpuTests` holds it at acceptance 3 at both presets.
    Its table no longer prints the line at Quality as a known shortfall, 1 excess pixel of 630 then, since the fact's
    own line prints it. A pixel right behind a fast trailing edge that reprojects by its own motion was covered, so it
    restarts from the current sample, which the reconstruction tints with the object's colour on the jitter phases that
    put the object's edge texel within a pixel of it. The clip removes that tint over a flat or grey wall, but over a
    textured wall whose colour varies 6 and 10 of the 840 trail pixels of a keyed box crossing at 4 display pixels a
    frame keep it two frames after the box uncovered them at Native and Quality
    ([#1187](https://github.com/APKiwiOrg/KhaozEngine/issues/1187)). Beside a fast narrow feature the pixel's own
    history misses the feature. Where a pixel's centre texel misses a keyed line one internal pixel wide crossing the
    flat wall at 2 internal pixels a frame, the pixel reprojects by its own motion onto converged wall, the clip box
    spans wall and line so it keeps that wall, and the current sample adds the line at about a sixteenth, while a pixel
    whose centre texel is the line reads history along the line's motion from a pixel as dim on the frame before. The
    line kept 0.26 of its reference over its own coverage, against 0.999 under MSAA 4x at the display size. So where the
    pixel reprojected by its own motion and the nearer surface is at most two texels wide in this frame's depth, the
    share of the reconstruction weight on texels nearer than the pixel's own surface takes their current colour in the
    clipped history before step 8's blend, and the pixel stores `MovingShareConfidence`, no confidence, so it restarts
    once the feature has moved on. The line keeps 1.05 and 0.97 now, 1.054 and 0.969 of MSAA 4x's, and its band's
    temporal error is 0.00155 and 0.00202 against 0.00288 and 0.00376. Kept whole, the confidence left the two-texel
    line 7 of its 630 trail pixels at Quality, and scaled by one minus the share 6, against 0 now, because over a grey
    texture the clip pulls a pixel holding the line's colour to the neighbourhood mean at full confidence. Beside any
    moving surface rather than a narrow one, the colour raised the tilted box edge's fast flips at Native from 0.00058
    to 0.00112. The narrow test reads the run through one texel, so it also fires where a wide object is one or two
    texels across in this frame's depth, at a corner's tip or on a face seen at a grazing angle: it raised the tilted
    box's fast flips from 0.00058 to 0.00068 at Native and from 0.00168 to 0.00186 at Quality, within the bounds of
    0.00088 and 0.00273. The rule costs sixteen fetches for the narrow test, behind rule 1's branch and the band's,
    which share it, and inside the narrow moving branch alone a second pass over the 3x3 that sums the nearer texels,
    with the centre texel's own depth and motion read first. Summed in the 3x3 every pixel runs, those five accumulators
    made the whole program spill on Metal and cost every pixel about half a millisecond at 2560x1440 on an M2 Max. The
    emitted resolve grew from 33367 to 38149 bytes of HLSL with it and the kept lock below, to 41801 with the fast flag
    and the held share, to 42551 with the whole-footprint rule on every moving surface and the band, to 44650 with
    the nearer texels summed in the narrow moving branch alone, and to 44995 with the 3x3 read a texel ahead. Section
    7's cost acceptance measures its hardware cost with the rest of the resolve's. The line's fast flips are 0.019 and
    0.022, about MSAA 4x's 0.021 and 0.022. Each pixel shows the line for about one frame, so
    every flip of the reference is fast, and against half the reference's raw flips the reference itself, scaled to a
    share of its own contrast, stayed within the bound only up to 0.30 at Native and 0.20 at Quality. So the fast-edge
    facts bound fast flips by the larger of half the reference's flips and 1.25 times its fast flips, 0.022 and 0.024
    for the line, and `TemporalFastEdgeGpuTests` holds the line at 0.8 of its reference's and 0.85 of MSAA 4x's coverage
    energy. A pixel that reprojected by its own motion and kept its history also keeps its lock at a moving edge, where
    step 6 released every lock (amendment 19), since the history it holds is its own, a moving surface's footprint
    keeping its history only whole, as below. A still line three eighths of a texel wide, with a keyed 30 display
    pixel box sliding past one internal texel away at 2 display pixels a frame, fell on its worst frame to 0.01 of its
    energy without the box at Native and to 0.00 to 0.25 at Quality, and was still at 0.43 to 0.69 sixteen frames after
    the box passed. It keeps 0.99 now. The stored moved flag played no part there: storing it only where a pixel
    followed the moving surface changed nothing. A pixel that restarted still lets go, because the moving surface's
    colour can reach its ridge through the reconstruction, and keeping that lock too left the ridged keyed box 6 and 8
    trail pixels against 3 and 4. Where a moving surface left, its history could still be kept. A keyed box with ridged
    pixels walking across the textured wall at 2.5 display pixels a frame while the camera follows it, as a third-person
    camera follows an avatar, is still on screen while the wall pans under it, so each wall pixel it uncovers reprojects
    by its own motion onto the box's stored depths and state. The lock exception kept the box's history there, since its
    ridged pixels hold locks near whole, and a footprint half on the box kept a history half its colour, which the clip
    leaves over a textured background: 38 and 22 of 510 wall pixels at Native and Quality passed a freshly revealed
    wall's difference by more than 0.05. So where any texel carrying weight holds the moved mark, neither exception
    applies and any weight on a stored depth nearer than expected drops the history. The follow camera leaves 0 and 0
    there, and the box crossing the textured wall at 4 display pixels a frame 6 and 12 of 840 at Performance and
    UltraPerformance against 17 and 63. The rule first held only where the surface travelled past
    `DilationReachInternalPixels`, and at 1.5 display pixels a frame on Quality, 1 internal pixel, the follow camera
    kept 101 of 300 against 5 with it on every moving surface, where it holds now. Five printed lines of the lock and
    reset facts move with it, each within its fact's bounds. The keyed line at 0.9 display pixels a frame on Quality
    (the two keyed thin feature facts) trailed 1 pixel at 17 percent of its contrast, kept at least 59 percent of its
    still contrast and 74 on average, and now trails none and keeps 63 and 75, because the pixels it leaves drop a
    history it covered in part. The dark surface crossing a held line at 0.6 internal pixels a frame on UltraPerformance
    showed no ghost, peaking at 2 percent, and now shows one revealed pixel at 50 percent on its last frame, within the
    fact's bound of one: the line's first raw sample after the restart. The reset facts' mip bias and sharpness changes
    without a reset, whose keyed body drifts 0.8 display pixels a frame, move their mean from 13.2413 to 13.2596 and
    from 17.4340 to 17.4266 steps, and every reset case stays byte-identical.

    Under the reach the follow camera still trailed. The pixels beside the box's trailing edge take its motion by
    dilation and read their own spot's history every frame, which holds the box's anti-aliased edge over a mix of the
    wall that passed under it. The wall pixel just clear of the edge reprojected onto that history by its own motion,
    passed the depth test on the band's own wall depth, and carried the box's luma out with the pan for up to 8 frames.
    At 0.5 display pixels a frame on Quality the box travels 0.33 internal pixels, under `MovingSurfaceInternalPixels`,
    so it counted as still and stored no mark at all. Once every moving surface takes the whole-footprint rule the
    stored state's fast level says nothing the moved level does not, so minus three minus the lock now marks a band
    pixel: one that took by dilation the motion of a nearer surface that moved in the world, its own sample more than
    `WorldMotionMetres` (1 mm, widened by a share of the camera's travel, below) plus the rounding fraction from a
    static point's, that is wide by step 5's narrow
    test, and that moves less on screen than the farther surface its centre texel shows. A pixel of that surface itself
    whose travel in the world is more than twice its motion on screen is a band pixel too (below). The band still
    counts as moved. A depth-tested pixel whose dilated nearest surface did not move in the world and that carries the
    mark drops the history, unless every stored depth lies farther than expected, a nearer surface reading the band
    where its edge was. The follow camera, excess pixels of those checked, before and now:

    | Walk, display px a frame (checked) | Native | Quality | Performance | UltraPerformance |
    | --- | --- | --- | --- | --- |
    | 0.5 (90) | 20, 0 | 32, 0 | 35, 3 | 35, 36 |
    | 1 (210) | 45, 0 | 87, 0 | 109, 2 | 86, 35 |
    | 1.5 (300) | 0, 0 | 101, 0 | 168, 0 | 111, 15 |
    | 2 (420) | 0, 0 | 2, 2 | 213, 0 | 182, 35 |
    | 2.5 (510) | 0, 0 | 0, 0 | 172, 0 | 171, 23 |
    | 3 (630) | 0, 0 | 0, 0 | 0, 0 | 180, 23 |

    Native and Quality meet acceptance 3 at every walk, and `TemporalFollowCameraGpuTests` holds them there, Performance
    from 1.5 display pixels a frame. Below that Performance holds its measured 3 and 2 at 5 and 4, and UltraPerformance
    its measured 36, 35, 15, 35, 23 and 23 at 45, 44, 19, 44, 29 and 29, about a quarter over each. There the
    reconstruction spreads the box's texel over 6 display pixels of wall, which the bare-wall floor never shows, and a
    restarted pixel gathers display-scale sample weight slowly. At 0.5 display pixels a frame on UltraPerformance the
    band does no better than before, 36 against 35, and its bound cannot tell the rule apart. The box's own edges keep
    their anti-aliasing: the same tilted keyed box followed across the textured wall at 0.25, 0.5 and 1 internal pixel a
    frame (`TemporalFastEdgeGpuTests`, report only) averages an edge error against the 4x reference of 0.0173, 0.0175
    and 0.0115 at Native and 0.0216, 0.0222 and 0.0234 at Quality, against 0.0197, 0.0218, 0.0169, 0.0271, 0.0305 and
    0.0359 before, and its fast flips stay under the reference's but at 0.25 internal pixels a frame on Native, 0.0003
    against 0. Crossing the flat wall under a still camera at the same speeds it does not change. Set aside on the
    numbers: reprojecting such a pixel by its own motion under the reach, as past it, shimmers the followed box's edge,
    fast flips 0.0134 and 0.0275 at 0.25 internal pixels a frame against the reference's 0 and 0.0069. The band where
    the nearer surface moves more on screen, a keyed object crossing a still view, restarts a revealed sub-texel line on
    a frame the jitter hits it, so its raw sample shows brighter than its converged value in up to 3 display pixels
    against the lock fact's bound of one. Without the world-motion test the isometric zoom's lines move, since under a
    zoom the farther surface can move more beside a still object, and a still box under a perspective camera stepping
    sideways keeps dilation there too. A narrow nearer surface, a swaying blade or a thin line, is left to the lock. A
    keyed object crossing a still view under the reach keeps the trail it had.

    Beside a keyed passer one or two texels wide sliding past a held still line half a texel away, the moving share's
    colour and its missing confidence dropped the line's history on the frames the jitter missed it, so the line blinked
    out: 0.02 of its energy at Native and 0.00 at Quality on its worst frame. The colour now takes only the share the
    pixel's lock does not hold, and a pixel whose hold is whole keeps its own history and confidence: the line keeps
    0.91 and 0.94. Output with no anti-aliasing passes every other check of the fast keyed line: its fast flips of 0.012
    and 0.015 fall under the bound and its coverage energy is 1.00. Its temporal error, 0.00185 and 0.00154 against the
    resolve's 0.00155 and 0.00202, and its edge error, 0.00054 and 0.00052 against 0.00043 and 0.00073, do not tell the
    two apart: on a thin line moving 2 internal pixels a frame the resolve's error is no anti-aliasing's, where MSAA 4x
    holds 0.00072 and 0.00060. That is a finding for the motion-clarity check against MSAA 4x. The local contrast
    against the reference does tell them apart, 1.223 and 0.985 of the reference's against 1.707 and 1.551, and
    `TemporalFastEdgeGpuTests` holds the resolve's departure from 1 under half of no anti-aliasing's.

    Under the perspective follow camera a game uses the band did not hold. `FollowCamera3D`, 60 degrees of field of
    view, 1.2 metres up and 12 back, followed a keyed ridged box 0.8 by 1.8 by 0.5 metres walking over textured ground
    at 320 by 180 (`TemporalPerspectiveFollowGpuTests`). Neighbouring ground texels move apart on screen by their depth
    step, so every ground pixel read as a moving edge, and the drop, then keyed on a pixel off any moving edge, never
    fired on the ground. The walk away from the camera left a grey column along the box's whole path, and it was not
    the band's. The box's lower front face lies within the disocclusion tolerance of the ground it stands on. On the
    frame a ground point is uncovered its pixel's centre texel is still the box's, so it reads its own spot's history,
    the box's. On the next frame its nearest texel is ground, it is depth tested, and no stored depth lies nearer by
    the tolerance, so it keeps that history and pans it out at full confidence: a traced luma of 0.37 against the bare
    ground's 0.43 for 9 frames. The band never marked the box's own pixels, so nothing told the ground that the history
    was the followed surface's. A pixel of the moving surface itself, whose centre texel moves with the dilated nearest
    so that it is no moving edge, now stores the band mark where the surface travelled in the world more than twice
    its motion on screen, a followed surface rather than one crossing a still view, and the drop is keyed on the
    dilated nearest surface having moved in the world, the band's own world test, in place of a moving edge. At the
    boot pitch of 0.75 radians the walk away at half a display pixel a frame to 2.5 left 17, 50, 49, 21 and 8 trail
    pixels at Native and 18, 47, 55, 35 and 18 at Quality, and leaves none. The drop also spared a pixel whose 3x3 held
    a surface farther than its centre, for the nearer surface's own edge pixel on a frame the jitter centres it on the
    surface. At a grazing angle, 0.35 radians at 320 by 180, every ground texel lies farther than the one a row below
    it by more than the tolerance, so that spared every ground pixel, and the walk away at 1 display pixel a frame on
    Quality still left 22. The world test now covers that edge pixel, and the spare and the 3x3's farthest depth are
    gone.

    The world test was 0.05 internal pixels. A static surface's travel is the motion target's float error on positions
    relative to the render origin, up to about 90 metres from it with Y never rebased, and the depth's reconstruction:
    one distance in the world, seen through more pixels at a higher resolution or a nearer depth. Orbiting its target 3
    or 0.3 degrees a frame, strafing 0.15 metres a frame or creeping 0.4 millimetres a frame past crates and 12 metre
    towers whose side the eye passes 0.6 metres from, near the origin and 10 km out across a render-origin step, at 2560
    by 1440 and 3840 by 2160 (`TemporalStaticOrbitGpuTests`), it reached 0.075 internal pixels on a tower side 0.81
    metres away at 3840 wide. No fixed pixel threshold has three times that while the slowest follow, half a display
    pixel a frame on UltraPerformance, moves the box 0.167 internal pixels. In the world it was 0.211 millimetres at
    most at that pitch, 0.75 radians, whose ground ends 28 metres away. So the test compares the travel with
    `WorldMotionMetres` times last frame's `P00` times the internal width over twice the clip w, the internal pixels 1
    millimetre spans at the nearest texel's depth, clip w being that depth under a perspective camera and 1 under an
    orthographic one. That is 6 centimetres a second at 60 frames a second, 4.7 times that figure, and the slowest walk
    still stores 315 and 360 band marks on its measured frame at the two pitches. From the grazing pitch of 0.26
    radians, whose ground reaches the camera's 500 metre far plane, the static travel reached 0.508 millimetres, on the
    fast orbit near the origin at Native at a depth of 10.7 metres. Farther out, as a follow camera zooms to 22 metres
    in a game and 30 by `FollowCamera3D.MaxDistance`'s default, the fast orbit's eye moves faster: at 22 and 30 metres
    the static travel reached 0.374 and 0.466 millimetres from the boot pitch and 0.778 and 1.23 from the grazing one,
    and from a steep pitch of 1.36 radians 0.058 at most. At 3840 by 2160 from the grazing pitch 12 metres away it
    reached 0.368. So to 22 metres the millimetre is 1.3 times the largest static travel measured. At 30 metres from the
    grazing pitch the fast orbit, its eye moving 1.52 metres a frame, passes it on up to 0.24 percent of its texels,
    60898 of 25.3 million at Quality, all on one frame. The static travel grows with the camera's own travel, since only
    a translation carries a depth error across the view: 1.23 mm is 0.81 thousandths of the eye's travel that frame.
    Nothing else keeps a still edge from the band under an orbit, whose parallax moves the farther surface more on
    screen beside every still edge, and on WARP, Direct3D 11's software rasteriser, a crate's edge 30.5 metres away, on
    a face whose depth steps 0.51 metres a texel, travelled 1.44 mm, 0.95 thousandths of the eye's travel, with the
    ground behind it moving more on screen, and stored the band mark. So the test adds
    `WorldMotionEyeFraction`, 1/256, of the camera's travel since last frame to the millimetre, 6.9 mm on that orbit,
    which no still texel passes. A surface the camera follows travels as far as the eye, far past it, and with the
    camera still the test is the millimetre alone. On the orthographic wall it is 0.04 internal pixels at Native and
    0.013 at UltraPerformance. The error
    does not peak on the frames that cross a render-origin step, and no still run stores a band mark on any frame, so
    none drops a band history.

    Native and Quality meet acceptance 3 on 64 of the 72 walks at both pitches, away from the camera, sideways and
    towards it at half a display pixel a frame to 3, against 27 before, the worst 5 pixels against 55. The other 8 stay
    1 to 3 pixels over, on pixels the drop restarted on the measured frame, read against a floor restarted on the frame
    the box uncovered them over textured ground, and on the feet row behind a sideways walk: at the boot pitch 2 of 311
    sideways at 2 display pixels a frame and 2 of 60 towards at 1 on Quality, and at the low pitch 5 of 436 away at 2.5
    on Quality, 2 and 3 of 71 sideways at half a pixel and 3 and 3 of 160 at 1 at Native and Quality, and 2 of 92
    towards at 3 on Quality. Performance meets acceptance 3 on 21 of 36 walks, the worst 7 against 63, and
    UltraPerformance on 5, the worst 42 against 48, the reconstruction's spill. `TemporalPerspectiveFollowGpuTests`
    holds acceptance 3 where it is met and the measured excess and about a quarter more, at least 2, elsewhere. Of those
    54 bounds, 32 fail on the resolve before the band: 28 where it left more than the bound, and 4 set under what it
    left where that still leaves the measured value a margin. Three cannot, where it left one pixel more than this
    resolve, and 19 where it left no more, 15 of them on UltraPerformance. By default the fact holds six walks, the boot
    pitch walking away at half a display pixel a frame, 1 and 2, at Native and Quality, and the rest only with
    `KE_TEMPORAL_ACCEPTANCE_TABLE=1`. On UltraPerformance the whole trail mostly measures the reconstruction's spread of
    the box's texel, so the fact also holds the trail past its reach, 6 display pixels from the box, where only a kept
    history can leave its colour: 13 of the 28 walks with ground there fail on the resolve before the band, and the same
    13 with the band drop removed. The rule left 14 walks slightly worse: at the boot pitch on UltraPerformance away at
    3 from 2 to 4 and towards at 1.5, 2, 2.5 and 3 from 7, 13, 6 and 3 to 8, 18, 7 and 7, and at the low pitch away at
    2.5 and 3 from 0 and 0 to 4 and 6 on Performance and from 23 and 4 to 25 and 7 on UltraPerformance, sideways at half
    a pixel from 1 to 2 at Native and from 15 to 16 on UltraPerformance, at 1 and 2.5 on UltraPerformance from 24 and 10
    to 27 and 14, and towards at 3 from 0 to 2 on Quality.

    Still lines three eighths and a quarter of a texel wide on the walk's ground (`TemporalFollowLinesGpuTests`) keep
    at least 0.915 of their energy without the box on their worst frame under the orthographic follow, and the fact
    holds 0.85. Under the perspective walk the blades along the box's edge keep as little as 0.722 at Quality from 1 to
    2 display pixels a frame, with 3 to 9 trail pixels where the band left them from half a pixel to 2, and blades the
    box reveals trail 1 to 6 pixels of 16 to 45 at Native at 1 and 1.5. The two failures pull apart: dropping the
    band's history as a blade leaves the band shows its raw sub-texel sample, dark on a frame the jitter misses it and
    bright on one it hits, while keeping it carries the box's colour under the thin-feature lock. Deferring the drop to
    a frame the jitter hits the blade removed neither and brought back the grazing ground's trail. Keeping the blade
    and removing only the box's share needs the state to record which part of a pixel's history the box gave, which it
    does not ([#1191](https://github.com/APKiwiOrg/KhaozEngine/issues/1191)). On the orthographic wall the lines a
    quarter of a texel wide across the path keep 2 trail pixels of 18 and 16 at Quality at half a display pixel a frame
    and 1.5, where the pixel beside the band restarts every frame through the whole-footprint rule, since its
    footprint reaches the box's stored depth, so a line crossing it shows its raw sample.

    Printed lines outside the perspective facts moved only on the followed box's own edges (`TemporalFastEdgeGpuTests`):
    at 0.25 internal pixels a frame on Native its edge error from 0.01729 to 0.01728, and at 0.5 on Quality its
    temporal error from 0.01115 to 0.01114, its fast flips from 0.03913 to 0.03914 and its edge error from 0.02222 to
    0.02219. Every reset case, the reveal, and every still camera over still content are byte-identical. The emitted
    resolve fell from 44995 to 44851 bytes of HLSL, and to 42685 once the carried marks were read from one least state
    and the centre-farther test shared, which changed no output. At 2560 by 1440 on an M2 Max the twelve keyed boxes
    cost the same, about 2.00 ms at Quality, and the moving thin field about 0.05 ms more, 2.36 against 2.30 ms at
    Native and 2.26 against 2.21 at Quality, since the swaying blades the pan follows now pass the band's world test and
    run its narrow test.

    The followed surface's own pixels read the mark they stored when it stops. On the frame its travel falls under
    `WorldMotionMetres`, stopping with the camera or turning back through zero travel, its dilated nearest did not move
    in the world, the depth test passes and every stored depth equals the expected one, so the drop fired on every
    pixel of the avatar, which showed one jittered sample and settled over about 15 frames
    (`TemporalFollowStopGpuTests`). Its pixels farther inside its outline than the reconstruction's reach read up to
    3.7 and 3.0 times a kept history's error against the 4x reference at Native and Quality on the orthographic follow
    walk, and 1.2 and 1.5 times on the perspective one. Those pixels now store a mark of their own, minus five minus
    the lock, and a pixel whose nearest surface did not move drops a history that carries it only where one of the
    nine current texels around the history position moves on screen otherwise than the pixel reprojected, by more than
    `FollowedHistoryMotionFraction`, half, of that motion. The ground the avatar uncovers pans past the avatar, which
    stays put on screen, so it still drops the avatar's history. The avatar's own pixels read it in place when it
    stops, and where the same avatar shows moving with them under a camera that eases on after it, as
    `FollowCamera3D`'s target damping does, and keep it. The inner pixels read exactly the error of the same avatar
    standing still in the world on every frame after a stop or a reversal on hardware. On WARP the walk's box writes
    2^-24 UV of motion on up to 400 of its texels where hardware writes exactly zero, so up to four inner pixels read
    one 8-bit step apart from the control, 1.14 steps at most summed, and the fact allows two steps there against one.
    Under the damped camera, which resamples
    the history at fractional offsets, at most 0.3 percent more than they read over it while walking (below). Keyed
    only on the pixel having moved on screen, the stop and the reversal held, but the damped
    stop kept the drop, up to 1.43 times on its turn frame, and applied to the band beside an edge too, a still pixel
    kept a band history. Reading only the texel at the history position, or the four around it, left the ground the
    box's colour where it stood, up to 8 pixels at Quality, and the orthographic follow at Performance 18 of 90
    against 3. Every walk cell holds, and the low pitch walking away at 2.5 display pixels a frame on Quality goes
    from 5 to 4. The perspective blades beside the box move both ways, the worst share at Quality 1.5 along from 0.769
    to 0.722. Every reset case, the reveal, and every still camera over still content are byte-identical. The emitted
    resolve grew from 42685 to 44875 bytes of HLSL, most of it the fourth level's store and its four decodes, and fell
    to 43424 with the lock read back as the remainder over two of minus one minus the stored value, exact for a half
    float, in place of a branch per level.

    The nine texels were first read without the motion target's background test, so a background texel read as about
    60000 UV of motion, and an avatar stopping with the clear colour beside its outline dropped the outline's history:
    every pixel showing it read up to 1.39 times its error when the avatar's own pixels stored only the moved mark. A
    background texel is left out now, as it is never the followed surface. On a hard stop the pixel's own motion is
    exactly zero, so any texel with motion, as a second avatar walking past behind, dropped the outline beside it, up to
    1.12 times on the orthographic walk at Native. A pixel that moved on screen no more than
    `FollowedStillDisplayPixels`, a tenth of a display pixel, reads none of the nine and keeps the history. A floor on
    the share instead held nothing under the passer's speed and, at one internal pixel, brought back the ground trail
    the walks bound. Leaving out every texel farther than the pixel's nearest depth also held the damped passer, but
    would keep a followed history on a still pillar the avatar walks behind. A damped stop beside a passer still drops
    the outline where the passer shows, up to 6.1 percent over a still avatar's error at Quality on the orthographic
    walk, since the easing avatar moves on screen past the floor and the passer moves otherwise. Under the damped camera
    an outline pixel whose nine texels reach ground more than twice the avatar's depth drops too, that ground moving
    less than half the avatar's motion on screen.

    The floor was measured against the supersampled reference on the perspective walk at the boot pitch, 320x180. A
    walk away from the camera slower than the floor, 0.05 and 0.08 display pixels a frame, keeps the avatar's history
    on up to 31 pixels of the ground it uncovers, which read 12.8 to 22.4/255 from the reference where no floor reads
    10.1 to 13.2. The same walk sideways and an acceleration from standstill over 32 frames read nearer the reference
    with the floor, 6.6 to 9.7/255 against 8.7 to 19.3, and an acceleration over 8 or 16 frames changes no pixel. A
    walk at 1 m/s moves the ground 0.36 display pixels a frame away from a camera 30 m back at 1920x1080 and 0.47 at
    2560x1440, so only a walk under about 0.3 m/s at that distance falls under the floor. The floor stays at 0.1.

    The stop facts hold every pixel showing the avatar to a control rendered in the same run: the same walk with the
    avatar standing still in the world while the camera and the passer keep their paths relative to it, which keeps its
    own history by construction. Values measured on one backend did not hold on another, three NVIDIA legs reading up to
    3.3 percent over Metal's under the damped camera. The same run's frames before the turn are no reference either: the
    error still drifts up as the history converges, from 0.00437 to 0.00475 over 28 frames on the orthographic walk at
    Native, in the control too. Past the most they read over the control before the turn, the inner pixels read at most
    0.3 percent of its error more under the damped camera, and every pixel showing the avatar 0.8 percent after a stop
    or a reversal and 2.5 under the damped camera, where the ground or wall passes behind the outline during the walk
    and holds still in the control. The facts allow 1, 2 and 5 percent, and the gate covers the avatar over the clear
    colour and beside a passer too, except the damped stop beside a passer. Beside a passer the lead is what the walk
    read over its control on the frame before the turn, or the same walk's lead without the passer where that is more.
    The passer shows beside the walking avatar some frames before the turn, and the most read over the control since
    then had left the outline up to 16 percent of the control's error to drop after the turn, where this leaves at
    most 5.

    The ring of pixels beside the outline, on the ground or wall, drops the band's history when the avatar stops, since
    its nearest surface no longer moves. Kept on a pixel that moved less than the floor, the ring read 1.21 to 1.40
    times its error at worst over the turn frame and the 15 after on the perspective stops and 1.28 to 1.76 on the
    orthographic ones, and every pixel showing the avatar up to 1.028, and 1.057 beside a passer, while the ring's
    flicker fell from 0.00506 to 0.00219 on the orthographic stop at Native. The band's history holds the edge's colour
    over the ground that passed under it, so the ring restarts on a stop, nearer the reference.

    A footprint whose carrying texels stored both marks reads as the followed mark, which takes a fractional position
    across the outline under the damped camera. The emitted resolve grew from 43424 to 43661 bytes of HLSL.

    A pixel of the followed surface whose dilated nearest is a still surface in front of it, as the ground just in
    front of an avatar's lowest face under a low camera, reprojected as that still surface with no mark, so the ground
    it uncovered on the next frame read its history and kept the avatar's colour. Where its centre texel travelled in
    the world more than `FollowedTravelRatio` times its motion on screen, and past the band's world test at its own
    depth, it now stores the band mark, which that ground drops. Walking away at 1 display pixel a frame at the low
    pitch on Quality, the trail's worst over the jitter's start phases fell from 10 pixels to 1, and at half a pixel on
    Performance the phases over its bound from 16 of 32 to 7. It costs one more surface reprojection on a pixel at a
    moving edge whose nearest did not move: on the Apple M2 Max the split's first pass alone took -0.006 to +0.040 ms
    more over the eight cost scenes (alternated runs, medians of four), and on the Tesla T4 under Windows Vulkan, the
    split with and without it in one run (hosted run 36671837220), -0.060 to +0.015 once a per-frame offset of about
    0.23 ms that the switch itself carried, the same on the boxes, where the rule never fires, is taken out.

    The trail behind a followed edge below Native depends on the jitter phase a walk starts on
    ([#1207](https://github.com/APKiwiOrg/KhaozEngine/issues/1207)), and every follow fact started on one, the phase a
    16-frame hold ends on, among the kindest at each preset. `TemporalFollowPhaseGpuTests` runs each cell from every
    phase of its preset's sequence where the phase moves it most, and from four a quarter sequence apart elsewhere, by
    skipping renders before the first frame so only the phase moves. All walks share one device, and every picture of a
    walk shares one scene: the walk itself, the bare surface and the cold floors. A camera cut and skipped frames up to
    the start of the jitter sequence take the scene back to an empty history before each picture, and
    `A_restarted_scene_draws_the_pictures_of_a_new_one` holds those pictures equal to a new scene's, byte for byte. A cold
    floor only lowers the excess, so one is drawn only for an age with a pixel over the tolerance in either region. A walk
    over its bound and the full table draw them all. The worst over the phases per preset, before and
    after the mark above, near the edge (every pixel uncovered but those within one display pixel of the object):
    orthographic Native 5 and 5, Quality 12 and 12, Performance 23 and 23, UltraPerformance 57 and 57, perspective
    Native 5 and 2, Quality 10 and 7, Performance 12 and 11, UltraPerformance 47 and 47. Below Native that region lies
    within the reconstruction's reach, and the current frame's own spread of the object's texel lands in it at some
    phases: the orthographic walk rendered with no history reads up to 60 there at Performance and 1.5 display pixels a
    frame. Past the reach, 3 display pixels from the object at Quality, 4 at Performance and 6 at UltraPerformance,
    only a kept history leaves its colour: orthographic 2, 2 and 26, perspective 3, 10 and 27. After a stop the whole
    avatar reads up to 0.368 of the control's error over it at Quality and 0.035 at Native, where the first phase read
    within the 0.02 allowed, and its inner pixels read within the control's error from every phase, and within 0.008
    of it under the damped camera. The still lines keep at least 0.897 of their energy.

    The cause is a limit of one history. A pixel within the reconstruction's reach of a followed edge keeps either the
    edge's anti-aliasing in place or the ground or wall passing under it, and which it gets is set per frame, at
    internal-texel granularity, by the jitter: a column one to one and a half internal texels behind the edge falls in
    and out of the band as the jitter moves. Rules that keep that column's history only near the edge's samples, scale
    it by the nearer surface's share of the reconstruction, or leave the nearer texels out of its current each moved
    some cells and cost others, and every combination traded against the fast edge's shimmer, the crossing box's flips
    or the damped stop. A history for the edge's coverage apart from the surface under it is the fix
    ([#1191](https://github.com/APKiwiOrg/KhaozEngine/issues/1191)), deferred until a played check shows whether the
    remaining trail is visible. Until then the follow facts hold regression bounds from every phase run: acceptance 3
    where the worst over the phases meets it, else that worst and about a quarter more, at least 2, near the edge at
    every preset and past the reach at Quality, Performance and UltraPerformance, and on the whole avatar after a stop
    the worst share over the phases and about a quarter more where it passes 0.02 (0.05 under the damped camera).
    Those values are Metal's. WARP holds one bound of its own, set the same way from its own phases: the boot pitch
    walking away at 1.5 display pixels a frame at UltraPerformance, past the reach, reads 27 11 19 21 there with the
    16x material sampler, where the trilinear sampler read 25 11 24 20, on the Metal bound of 25 at the first phase
    ([#1776](https://github.com/APKiwiOrg/KhaozEngine/issues/1776)).

    Every rule above lives once, in shared shader functions, and the resolve has two entry points over them. The
    per-texel preparation derives what the resolve needs from one internal texel alone: its
    weighted YCoCg and reactive difference, the nearest surface of its 3x3, and the surface every display pixel centred
    on it reprojects by, with steps 1 and 3's tests, the reach, the band, the followed mark and the narrow test. The
    per-pixel accumulation gathers the 3x3 and runs steps 2 and 4 to 8. The fused entry point
    (`temporal.resolve`) runs once per display pixel, prepares its 3x3 inline and is followed by the depth store. The
    split entry point runs a first pass once per internal texel (`temporal.prepare`), which prepares each texel once
    into internal-size targets and writes the history's previous depth itself, so the depth store does not run, and a
    second pass once per display pixel (`temporal.accumulate`) that reads those targets. At the upscaling presets a
    texel lies in the 3x3 of several display pixels, so the split does that work once instead of once per pixel around
    it. At Native there is one texel a pixel, and the split's second pass and targets are pure cost.

    Both entry points apply every rule to the same values. The shared preparation rounds a texel's weighted Y, Co and
    Cg and its reactive difference to half float (`temporalPrepared`, `temporalHalf`), in the fused pass too, and the
    split stores every value exactly: those four in one half-float target, the expected depth and step 6's edge
    motion in single-float targets, the motion in a half-float target, the motion target's own format, beside the
    surface's eight flags as a whole number below 256 and, in the fourth channel, the visibility decision's current
    mask as a whole number below 1024, and alpha is read back from the scene colour. Moving the rules
    into functions changed no output: a hash of both history outputs after every resolved frame of every temporal fact
    on Metal, 2928 test fixtures and 63108 frames, matched the single-pass resolve they replaced, with each entry point
    forced in turn. It took the emitted resolve from 43661 to 42862 bytes of HLSL.

    The same rules over the same values make the two entry points identical only where both round alike, and
    packHalf2x16 with unpackHalf2x16 did not on Vulkan. On a Tesla T4, Windows and Linux, and on lavapipe the first
    frame differed in about 55 percent of the history colour values by one half-float step, and over the walk the colour
    differed by up to 316 steps as the history carried it on and the lock by a whole ridge, while the confidence and the
    marks matched. A probe that rewrote the programs found why on the Linux T4: the split's first pass rounding through
    the pair, the fused pass rounding through it inline and a round to nearest even gave three different values, and
    `precise` on the preparation changed nothing. So `temporalHalf` rounds in integer steps: the 13 low mantissa bits
    dropped with ties to even, and a value below the half's least normal value, 2^-14, flushed to zero of its sign by
    masks. Its result is a normal half or a zero, which the half-float target stores unchanged. Keeping the half's
    subnormals took a second rounding path that cost the fused pass up to 2.5 ms on Metal, and a comparison in place of
    the masks up to 1.8 ms. The flush moves no printed line of the temporal facts on Metal, on either entry point. It
    runs on the scene colour before exposure, which the tonemap applies after the resolve, so the values it cuts grow
    with the exposure: 2^-14 is about 0.2/255 in sRGB at an exposure of 1, and at 16 it becomes 2^-10 in linear light,
    about 3/255 in sRGB where the tonemap is near linear by black. A game that exposes a dark scene that far resolves
    those near-black values to black. On the M2 Max the rounding costs the split nothing measurable and
    the fused pass up to 0.28 ms at 3456x2234.
    `TemporalEntryIdentityGpuTests` is the check: two scenes render one perspective follow walk, still, walking and
    stopped, over still blades narrower than a texel, with a keyed pole an internal texel wide sweeping across the
    view at 3 internal texels a frame, one forced to each entry point, and after every frame their history colour and
    state are compared bit for bit. It reports the colour, the confidence, the lock under the same mark and the mark
    apart, so a rounding difference reads apart from a rule that decided otherwise, and it counts the marks and the
    moving shares the state stored, so the followed mark, the moving share and, at the upscaling presets, the band are
    shown to run. All 48 frames of Native, Quality and Performance match on Metal (Apple M2 Max), with up to 2096 band
    marks, 5073 followed marks and 974 to 19930 moving shares stored (the pole alone gives Native and Quality theirs),
    and without the pole on a Tesla T4 on Direct3D 11 and on Vulkan under Windows and Linux. Run 36543165854
    ran the integer rounding with the subnormals kept on all three, and run 36542189945 ran this rounding on Linux in
    another form that gives the same bits. CI run 36553987435 ran the committed rounding on WARP and on Metal (a
    hosted macos-26), identical. On lavapipe (Mesa llvmpipe, LLVM 20.1.2) the confidence, the locks and the marks
    match on every frame and the colour does not: its largest difference is 0.0049 at Native, 0.0154 at Quality and
    0.0439 at Performance, over 0.010, 0.052 and 0.118 percent of the values, since its compiler orders the two
    programs' arithmetic differently. So the fact holds the entry points bit for bit on hardware and on WARP, and on a
    software Vulkan device it holds the confidence, the lock and the mark identical and the colour within 0.0625 on at
    most 0.25 percent of the values. The shimmer record's drift and swing derive from the same luma arithmetic, so
    only on llvmpipe they take separate record-sized half-float-step and differing-share limits, owned by
    `TemporalSoftwareRecordDivergenceRule` and measured over complete walks. Each channel's limits add 25% to its
    measured worst half-step distance and differing share, rounded upward to 100 steps and 0.01 percentage point.
    The precision-floor Native perspective outline False walk measured shares of 0.809280960648148% drift and
    0.4017650462962963% swing. The same margin gives share limits of 1.02% and 0.51%. The existing worst-step
    limits remain 9100 drift and 500 swing. Drift crosses zero at its worst pair, so swing keeps its own smaller
    step limit. They do not take the colour's
    absolute bound. Confidence, lock, mark, R8 and depth remain exact. Drift and swing remain exact on Metal, WARP and hardware
    Direct3D 11 and Vulkan. This avoids production precision restrictions on every GPU solely for a software
    rasterizer's ordering. A claim of identity on a backend holds as far as that fact passes there. The
    per-frame hash over every temporal fact, 2931 fixtures and 63228 frames, was identical between the two entry points
    on Metal after the half-float rounding.

    The half-float rounding is the one output change of the two entry points. Holding the prepared colour at single
    float needed 32 bytes an internal texel, and on a Tesla T4 that bandwidth made the split slower than the fused pass
    on Direct3D 11 and on Linux Vulkan at Quality. Rounding moves 1166 of 2304 printed acceptance lines, by 0 to 2
    pixels in the pixel counts and small shifts in the errors, and fails one bound: the still box over the textured
    wall under a sideways camera leaves a trail of 14 pixels of 3968 at Quality, against 10 at single float, with Y,
    Co and Cg rounded. Holding Y at single float leaves 13, so it does not help. Holding Co and Cg at single float
    over a rounded Y leaves 9, at 28 bytes an internal texel, and is the measured way back if a played check finds
    the trail visible ([#1202](https://github.com/APKiwiOrg/KhaozEngine/issues/1202)). Rounding the reactive difference alone
    leaves 10. The bound is 16. The emitted resolve is 43622 bytes of HLSL, the split's first pass 13304 and
    its second 32791.

    The split's targets hold 24 bytes an internal texel: Y, Co, Cg and the reactive difference at 8 in RGBA16F, the
    motion and flags at 8 in RGBA16F, and the expected depth and the edge motion at 4 each in R32F. At 3456x2234
    Quality, 2304x1489 internal texels, that is 82.3 MB (10^6 bytes) beside the 274.5 MB the history and previous
    depth pairs hold. They live for one frame, so they have no pair. They are made at
    the history's internal size on the first frame that records the split, and a frame that records the fused entry
    point or no resolve retires them, so a device on the fused entry point holds none of them. The
    first pass writes five colour attachments, the four targets and the previous depth. Vulkan guarantees a device
    only four (`GpuCapabilities.MaxColorAttachments` carries the smaller of its `maxColorAttachments` and
    `maxFragmentOutputAttachments`, and Direct3D 11 and Metal allow 8), so a device that allows fewer than five
    records the fused entry point, even when the split is forced.

    `TemporalResolvePolicy` records the split on every graphics backend at every internal size. The fused pass runs
    only on a device that allows too few colour attachments for the split's first pass and under the diagnostic
    override below. Direct3D 11 at the display's size was the last place the fused pass was picked. Hosted run
    36553954502, on a Tesla T4 with both entry points rounding in integer steps, measured the resolve and the sharpen
    together, fused against split, in ms:

    | Scene | Preset | Display | Fused | Split |
    | --- | --- | --- | --- | --- |
    | Boxes | Native | 2560x1440 | 2.165 | 2.237 |
    | Field | Native | 2560x1440 | 2.802 | 2.663 |
    | Boxes | Native | 3456x2234 | 5.423 | 4.762 |
    | Field | Native | 3456x2234 | 7.056 | 5.818 |
    | Boxes | Quality | 2560x1440 | 2.107 | 1.695 |
    | Field | Quality | 2560x1440 | 2.640 | 1.959 |
    | Boxes | Quality | 3456x2234 | 4.925 | 3.686 |
    | Field | Quality | 3456x2234 | 6.320 | 4.373 |

    The Native rows at 3456x2234 render at 3342x2160 under the default render cap. The integer rounding slowed the
    fused pass, so the split is faster everywhere but the boxes at 2560x1440 Native, where the two are even. Vulkan on
    the same GPU was already faster or even split at every size (hosted runs 36517355602 and 36524126806): at
    2560x1440 Native by 0.70 and 0.36 under Windows and 0.03 under Linux, and at Quality by 0.46 to 2.05. Metal at
    half precision is faster split at every size (amendment 25). At the display's size the split's targets are
    display-sized, 88.5 MB at 2560x1440. With the exact 32-bit targets (run 36507108295) the split had been slower on
    Direct3D 11 at every size but the moving field at 3456x2234 Quality, which was even, and on Linux Vulkan at
    2560x1440 Quality, which is why the targets moved to 16 bits.
    `KE_TEMPORAL_RESOLVE` set to `fused` or `split` forces one entry point for the process. It is a diagnostic
    override, for tests, for measurement and to tell a fault in one entry point from the other on a player's machine,
    not a setting a game ships with.
    `TemporalResolveCostPerfGpuTests` times both entry points and each split pass alone in one run on any real GPU and
    prints the policy's pick beside them.

    Vulkan frees a disposed texture's image and memory only at the frame boundary, `Present`, or when the device is
    disposed ([#1199](https://github.com/APKiwiOrg/KhaozEngine/issues/1199)). The temporal fixture submitted and waited
    without presenting, so every target the scene replaced stayed allocated, and the cost measurement's flips between
    entry points and presets at 3456x2234 ran a 16 GB Tesla T4 out of device memory within one fact. The fixture now
    presents after each frame. `TemporalEntryFlipMemoryGpuTests` flips the entry point and the preset at 3456x2234 for
    four cycles and checks the split's targets exist only on a split frame. On every device that reports resource memory
    it checks the replaced targets leave the payload, and that payload and resource count stay at the first cycle's. On
    Vulkan the committed bytes stay there too, and on the managed Vulkan backend the live device allocations. Metal can
    still count memory of work that has just completed, so its committed bytes may grow over the last three cycles by
    less than one display-sized target.
24. Withdrawn. Step 6's lock was also released after a partial reveal, where a stored depth nearer than the one the
    pixel expects, and no thin feature, lay in last frame's 3x3 around it. It compared last frame's samples with this
    frame's, so it also fired in a still scene: a line narrower than a texel beside a still surface whose edge lies
    inside the next texel column lost its lock whenever last frame's jitter put that column's sample on the surface and
    this frame's did not, and averaged 5.1 and 3.3 percent of its contrast at Native against its coverage of 37.5. A
    release that also required the stored surface to stand nowhere in the current 3x3 around it, and to be wider than
    two texels, kept that line and the teleport's corners clean, but wherever step 3 kept the history it still wiped the
    lock of the right one of three still blades narrower than a texel side by side, which averaged 2.6 percent against
    41.8. The lock therefore keeps amendment 19's behaviour. A keyed object's 10 m jump leaves its partly covered
    corners holding their luma for about four frames, since a corner whose lock a ridge refreshed on the frame before
    the jump keeps its history through amendment 23's disocclusion: two frames after the jump 7 and 9 of the 144 pixels
    of its old place differ from the wall by more than 0.05 at Native and Quality, at most 0.110 and 0.098. Before
    amendment 23 and while its lock clause took any lock whose hold was whole, 8 and 12 did.
25. The original GLSL implementation measured half precision for the per-pixel 3x3. Its source compiled to two
    variants: a header after `#version` names the types of the 3x3's Lanczos kernels and their products, its colour
    and alpha range, its sample weight, its largest reactive difference and its lumas, and the conversions to and from
    them (`TemporalFullPrecisionGlsl`, `TemporalHalfPrecisionGlsl`). The full header emitted the existing HLSL, MSL
    and SPIR-V byte for byte. The half header used `GL_EXT_shader_explicit_arithmetic_types_float16`, emitted as
    `half` in MSL, `min16float` in HLSL and the `Float16` capability in SPIR-V. The benchmark selected the same
    precision for the fused resolve, the split's second pass, the debug views and the count probe.

    The prepared values the 3x3 gathers are half floats already, so its range, its lumas and its largest reactive
    difference are exact at half, and only the kernels and their products round. What runs at half was chosen by the
    acceptance facts. With the reconstruction's sums at half as well, as the measured variant of the split had them,
    the followed keyed box at 2 px a frame at Quality left an excess of 3 pixels against its bound of 2 (2 at single
    float). Single-float display kernels and sample weight left it at 3, and single-float kernels with half sums
    also 3. Single-float sums over the half kernels give 2, the single-float line exactly, so the sums stay single
    floats. The moments, the ridge that refreshes the lock, the clip, the depth tests, the history and the blend stay
    single floats as well. The emitted split second pass is 33512 bytes of MSL at half against 33161, the fused resolve
    44292 against 43950.

    On an Apple M2 Max, the GLSL half variant was measured alternately against the full variant (full, half, half,
    full, full, half, half, full, load average 6 to 18), medians of four, resolve and sharpen at most, split full
    against half: the boxes at 2560x1440 Quality 1.99 against 1.86 ms, the moving field 2.38 against 2.11, at Native
    2.21 against 2.05 and 2.84 against 2.74, at 3456x2234 Quality 4.18 against 3.73 and 5.17 against 4.66, at Native
    4.24 against 3.77 and 5.51 against 4.92. The second pass alone falls by 0.16 to 0.58 ms. The fused pass moves by
    -0.18 to +0.27 ms, within the spread, as the split measurement found: half pays only once the per-texel work has
    left the display pass. The policy records the split at every size (amendment 23), so the fused pass runs only as
    the attachment fallback or the diagnostic override.

    Hosted run 36567912437 forced the GLSL half variant on every backend on a
    Tesla T4. At 3456x2234 Native over the boxes the split cost more at half than at full, by 0.34 ms on Direct3D 11,
    0.66 on Vulkan under Windows and 0.97 under Linux, and the two entry points no longer agreed on any of the three
    (under Windows Vulkan the history colour differed by up to 218 half steps). That GPU runs half floats as scalars,
    so the variant adds conversions without packed arithmetic to pay for them.

    Every temporal fact passed on Metal at half in this comparison, with each entry point forced. The printed
    lines were identical between the two entry points, and 983 of 1873 differed from the full variant's, most by 0 to 2
    pixels in the counts and in the third decimal of the errors. The still box over the textured wall under a
    sideways camera leaves a trail of 7 pixels at Native against 4 at full precision, and 15 at Quality against 14,
    under bounds of 11 and 16. The Native bound is set by the Tesla T4, where the trail is 10 under Direct3D 11 and
    Windows Vulkan and 8 under Linux Vulkan (hosted runs 36553976825 and 36639533321), and Quality's by Metal at half.
    The 14 resets still match their from-scratch renders
    with no pixel differing, the reveal's comparison with the wall from scratch is unchanged, and the perspective walk
    cell that failed the earlier half variant (pitch 0.35, sideways at 2.5 px, Native) passes.

    Keeping the split's prepared chroma exact does not pay for its trail pixels, measured with the half 3x3 and the
    display-sized reconstruction (amendment 26)
    ([#1202](https://github.com/APKiwiOrg/KhaozEngine/issues/1202#issuecomment-5901509708)): Co and Cg in two R32F
    targets and Y and the reactive difference in RG16F, 28 bytes a texel against 24 and seven first-pass outputs against
    five, both entry points rounding only Y and the reactive difference. On Metal storing the chroma exactly changes
    nothing on its own, since the half 3x3 converts the colour it gathers to half floats: the still box over the
    textured wall stays at 7 and 15 trail pixels at Native and Quality. With the 3x3 also gathering the colour at single
    float it leaves 7 and 10. On the Tesla T4 (hosted run 36644627034 against 36644616620) it leaves 6 and 10 under
    Direct3D 11 and Windows Vulkan against 10 and 10, and 8 and 10 under Linux Vulkan against 8 and 10. The split,
    resolve and sharpen at most, costs more everywhere: on the Apple M2 Max 0.02 to 0.17 ms at 2560x1440 and 0.10 to
    0.26 at 3456x2234, on the T4 under Direct3D 11 0.21 to 0.26 and 0.35 to 0.45, and under Windows Vulkan 0.37 to 0.65
    and 0.94 to 1.56. The Linux leg failed at vkCreateInstance before its cost facts
    ([#1200](https://github.com/APKiwiOrg/KhaozEngine/issues/1200)). The targets grow from 39.3 to 45.9 MB at 2560x1440
    Quality and from 82.3 to 96.1 MB at 3456x2234 Quality. The layout stays at 16 bits, and the fact keeps its bounds.
26. Step 4's reconstruction is sized in display pixels for a converged pixel. The Lanczos 2 sized in internal pixels
    band-limits each frame's current sample to the internal Nyquist, a period of 4 display pixels at Performance, so the
    accumulated image stayed softer than its jittered samples allow
    ([#1188](https://github.com/APKiwiOrg/KhaozEngine/issues/1188)). Below Native, a pixel that kept its history also
    reconstructs the same 3x3 with the Lanczos 2 sized in display pixels, whose kernels the sample weight already
    evaluates, and takes its colour in place of the internal one's in proportion to a share (alpha keeps the internal
    reconstruction): none where the pixel restarts, rising as its carried confidence passes
    `DisplayKernelConfidenceStart` (half) towards whole, falling to none as it moves `DisplayKernelMotionPixels` (2
    display pixels) a frame, and cut by the reactive estimate. The display kernels' sum over the 3x3 is whole where a
    sample lands on the pixel and falls to zero where the jitter puts the pixel between samples, so the share also
    scales by that sum up to `DisplayKernelFullWeight` (a quarter). The result is held to the neighbourhood's range as
    the internal reconstruction is. The sample weight, the confidence and every other rule are unchanged, so a fresh or
    moving pixel resolves as before, and a frame at the display's own size, where the two kernels are one, is unchanged
    bit for bit. The 3x3 gathers the display-sized sum beside the internal one (`temporalGather`), from the same
    half-float values in both entry points, so they still write the same history. With every pixel that took it stored
    as a moving share in a local Metal run, the identity walk stored 116719 more at Quality and 63280 at Performance,
    with every tally still identical. Reading the 3x3 again for the pixels that take it, in a second loop behind the
    share, wrote the same output and cost more: on the Apple M2 Max the split's second pass at 3456x2234 Native, which
    the default render cap upscales from 3342x2160, took 2.69 and 3.38 ms over the boxes and the moving field against
    2.33 and 2.94 without the rule, where gathered it takes 2.50 to 2.54 and 3.04 to 3.05. The gathered form costs the
    second pass 0.10 to 0.22 ms at 3456x2234 at Native and Quality, and 0.03 to 0.07 at 2560x1440 Quality, against one
    run without the rule at a load of 8 to 13.

    On the Tesla T4 (hosted runs 36580778346 without the rule, 36639533321 with the second loop, 36644616620 gathered)
    the split, resolve and sharpen at most, costs 0.03 to 0.12 ms more at 2560x1440 and 0.15 to 0.32 at 3456x2234 under
    Direct3D 11 gathered, against 0.19 to 0.39 and 0.68 to 0.95 with the loop, and under Windows Vulkan 0.06 to 0.10 and
    0.15 to 0.23 against 0.08 to 0.22 and 0.47 to 0.55, at Native too. The Linux leg failed at vkCreateInstance before
    its cost facts (#1200). Both entry points still write the same history on both Windows legs, and on NVIDIA Vulkan
    the checkerboard and the chart keep what Metal keeps within 0.001.

    Where the internal size is the display's, the split's second pass is compiled without the rule
    (`temporal.accumulate-display`) and
    recorded on every frame whose ratio of display to internal size is not above 1, the test the share makes. The
    upscaling programs emit the same HLSL, MSL and SPIR-V as before, byte for byte. The fused resolve keeps the rule,
    so the identity walk at Native holds the new program to the rule's output bit for bit. Under the default render
    cap a 3456x2234 display at Native renders 3342x2160, a ratio of 1.03, so the rule runs there and its cost stays.
    On the Apple M2 Max at 2560x1440 Native (alternately without and with the program, load average 3.5 to 12.4) the
    split took 1.727 and 1.703 ms against 1.600 and 1.605 over the boxes, and 2.240 and 2.257 against 2.206 and
    2.206 over the moving field. Across hosted runs the Tesla T4 drifted by more than that (the unchanged fused pass
    took 7 to 10 percent longer in one run than in the last), so the cost measurement also times the split with its
    upscaling second pass in the same run where the internal size is the display's. At 2560x1440 Native the program
    compiled for the display's size saves, paired round medians over the boxes and the moving field, 0.107 and 0.051
    ms on the M2 Max, 0.120 and 0.188 under Direct3D 11, 0.364 and 0.335 under Windows Vulkan and 0.114 and 0.120
    under Linux Vulkan (hosted run 36652901713).

    Measured on Metal (half precision), 320x180, HDR off. On the mip bias checkerboard, local contrast as a share of
    native's: Quality 0.781 to 0.883, Balanced 0.741 to 0.806, Performance 0.747 to 0.768, and UltraPerformance
    unchanged at 0.827. With the share forced whole on every pixel with history Performance reached only 0.800 and
    UltraPerformance 0.836, so on this receding ground the reconstruction is not what holds them back. At
    UltraPerformance the carried confidence over the checkerboard's band stays under half through the test's 48
    frames (median 0.43, rising about 0.009 a frame) and crosses it at frame 56, where Performance crosses at 25.
    Past it the detail does not rise, 0.80 to 0.82 of native from frame 72 to 240 against 0.83 at 48. A start scaled
    by the square of the size ratio, 0.22 at UltraPerformance and half elsewhere, moved it by 0.002 at frame 48, so
    one start serves every preset. The chart's contrast kept per group, vertical and horizontal bars, at Quality:
    3 px 0.782 and 0.769 to 0.867 and 0.856, 2 px
    0.863 and 0.889 to 0.904 and 0.927, 1.5 px 0.698 and 0.702 to 0.764 and 0.779, 1.2 px 0.599 and 0.624 to 0.718 and
    0.719, 1 px 0.359 and 0.489 to 0.463 and 0.604, and its error 0.01974 to 0.01697 against the reference, 0.577 to
    0.496 of a bilinear upscale's. At Performance: 3 px 0.817 and 0.924 to 0.832 and 0.942, 2 px 0.841 and 0.844 to
    0.877 and 0.876, 1.5 px 0.650 and 0.624 to 0.679 and 0.650. Its 1.2 and 1 px groups lie past Performance's internal
    Nyquist, read as aliasing and move by 0.006 at most. The test floors rose with it: Performance on the checkerboard
    from 0.7 to 0.72, and the chart's per-group floors at about 0.7 of the new values. The chart's Metal grid moved by
    0.016 in its worst cell and was rebaked. The checkerboard's grid stayed within its tolerance.

    Every temporal fact passes forced split with the acceptance table, and the identity fact forced each way. 622 of
    2330 printed lines moved, none at Native. The keyed box crossing the textured wall leaves an excess of 2 pixels over
    its trail floor at Quality against 1, and 1 at Balanced against 0, both within acceptance 3's 4. The still thin
    fence keeps a sharpness of 0.368 against 0.322 at Quality, and the slow pan over it flickers no more (0.082 of MSAA
    4x's added error against 0.085). From a confidence of a quarter it kept 0.785 at Performance and 0.896 at Quality,
    and a ridged keyed box crossing the textured wall at Quality left an excess of 6 against 4, under a bound of 7, so
    the share waits for half. With neither the confidence nor the motion rule a followed keyed box at 2 display pixels a
    frame at Quality left an excess of 3 against its bound of 2, and a followed avatar on perspective ground 2 against 1
    at Quality and 14 against 1 at UltraPerformance.

    The stability facts end at frame 79 and the checkerboard at 48, before UltraPerformance's confidence reaches half,
    so `TemporalConvergedStabilityGpuTests` holds UltraPerformance from frame 120, where the fence's median stored
    confidence is whole. Under the slow pan the error is 1.003 of a frozen image's over the dark background and 1.014
    over the wall, the added change 0.014 and 0.041 of MSAA 4x's, and the still fence keeps a sharpness of 0.047,
    against 1.005, 1.012, 0.016, 0.037 and 0.045 with the share forced to none. The fence, a ninth of an internal
    texel wide there, loses sharpness as the history settles with or without the rule (0.077 from frame 64). After a
    hold of 96 frames in place of 16, measured and not held by a fact, every follow camera walk at UltraPerformance
    and every perspective follow walk keeps its bound with the rule, and the follow camera's excess lies within 2 pixels
    of the share forced to none either way. The one walk the rule took past its bound is Performance at 1 display pixel
    a frame, an excess of 5 against 3 without it under a bound of 4 set on the shorter hold, with the same worst channel
    difference, 0.063. Quality at half and at 1 display pixel a frame leave that hold's bound with or without the rule.
27. The `History`, `Disocclusion` and `Reactive` debug views and the sampled counts evaluate the resolve's own
    per-pixel accumulation over the inputs the resolve bound that frame, so they show its
    decisions rather than a second derivation that could drift. Both entry points write the same history, so the views
    read what either one decided.
28. Under temporal anti-aliasing the edge outline runs on the internal images ahead of the resolve, so the sharpen,
    which runs after the tonemap, reads the outline's lines with the rest of the image. The sharpen still precedes
    palette quantize in both orders, so it never sharpens a palette step, and in every other mode it still precedes the
    outline.
29. `post.edgeTemporal` draws once at the internal size ahead of the resolve. It reads the lit colour and the resolve's copy
    of the opaque image at the same texel, runs the edge test once and writes both, so the history and the reactive
    estimate see the same lines. It reads every image at its own pixel centre, so nothing flips. It writes into the
    internal ping pair, which the scene keeps on a resolving frame while the outline runs and releases when it stops:
    26.2 MB at a 2560x1440 display on Quality and 54.9 MB at 3456x2234 on Quality with HDR on, half that with it off.
    It runs before the display chain's distortion apply, so its lines warp with the scene, and with HDR on a non-black
    outline colour passes through the tonemap. A later render inside the frame runs the internal chain without a
    resolve and keeps its outline in that chain. At a 2560x1440 display on an Apple M2 Max it costs 0.04 to 0.08 ms
    at Quality and 0.10 to 0.16 ms at Native, against 0.06 to 0.12 and 0.12 to 0.17 for the display chain's outline it
    replaces, measured in the same session, and on a Tesla T4 0.09 to 0.14 ms and 0.30 to 0.32 ms under Direct3D 11 and
    Vulkan (`TemporalOutlineCostPerfGpuTests`, outline on against off). A form that drew once per image cost 0.24 to
    0.27 and 0.47 to 0.55 ms on the T4. `TemporalEntryIdentityGpuTests` repeats its walk with a magenta outline and
    finds it in 1918 history pixels on Metal against none without it, with both entry points identical.
30. Textured billboards and particle atlases take no mip bias. They are effect sprites outside the material programs,
    which `MaterialMipBiasShaderContractTests` finds by their frame block and material map, so under upscaling they
    sample the level the internal resolution picks.
31. Section 7's cost line of 1.0 ms for the resolve and the sharpen at a 2560x1440 display is not met on Apple silicon
    or on NVIDIA. `TemporalResolveCostPerfGpuTests` prints it beside each entry point and asserts nothing. Against
    anti-aliasing off at the same internal size, which also counts the motion target, the opaque copy and the post
    chain at display size, the split measures about 1.8 to 2.2 ms at Quality and 1.9 to 2.5 ms at Native on an Apple
    M2 Max, and about 1.8 to 2.4 ms and 2.1 to 3.1 ms on a Tesla T4 under Direct3D 11 and Vulkan, from the boxes to
    the moving field. At a 3456x2234 display the M2 Max measures about 3.5 to 4.3 ms at Quality and 4.0 to 5.0 ms at
    Native. The M2 Max figures are one run of all eight cases at the final code, taken at a load average between 13
    and 25. Most of it is the pass per display pixel, so an upscaling preset saves its time in the scene's
    shading rather than in the resolve. The whole frame against MSAA 4x stays the game-side measurement.
32. The band's world test is `WorldMotionMetres` plus `WorldMotionEyeFraction` of the camera's travel since last
    frame, which the resolve reads from its uniforms, because a still surface's static travel grows with that travel
    (step 1 above). Three temporal facts state a bound for WARP, the CI's Direct3D 11 device, apart from hardware, the
    way `TemporalEntryIdentityGpuTests` states llvmpipe's: the followed avatar's stop allows its inner pixels two luma
    steps of rounding summed there against one, and the ridged keyed box crossing the textured wall (#1187) allows 9
    trail pixels there against 7, having measured 8 at Quality against Metal's 4. Its excess pixels lie in the same
    columns as on Metal, five of them within 0.005 of the 0.05 tolerance. Every hardware bound is unchanged.
33. Steps 6 and 8 release a still pixel whose shading changed (#1427). Amendment 35 supersedes colour-only
    evidence as the complete solution for key-shadow changes. Its independent visibility decision clears stored
    locks and retains weight/display share. This colour-based shading rule and its historical measurements remain.
    A sun shadow sliding over a still surface
    under a still camera left a grainy band lagging behind its edge, wider the further the edge travelled a frame, so
    it showed at low frame rates such as the 15 Hz an unfocused window throttles to. On a textured receiver a ridge
    refreshed the lock every frame, the whole hold kept the history luma out of the clip, and the pixel converged only
    at the current weight's floor, about one in sixteen a frame. A clip alone still left up to the box's half-width
    behind the edge to fade at that floor. `TemporalShadowEdgeLagGpuTests` measures it, a tilted shadow edge over a
    half-textured, half-flat wall at 0.25 and 1 display pixel a frame each way, against a supersampled reference. On
    Metal the textured band (within 12 display pixels of the edge) and tail (12 to 48 behind) measured 0.067 and
    0.0094 at Quality at 0.25, and 0.111 and 0.095 at 1. Native at 1 measured 0.078 and 0.038. Forcing every hold to
    zero gave 0.031 and 0.0125 at Quality at 1 but raised the still light's textured band from 0.0058 to 0.0072, so
    the locks keep texture detail where nothing changed and stay.

    The rule. A pixel releases where it is still (below `LockMotionStartPixels`, superseded by amendment 34) at a
    preset whose internal texel is below `ShadingMaxUpscale` (1.6) display pixels, a ridge refreshed its lock this frame or it holds no lock over a
    box whose half-width exceeds the ridge step, and its history luma lies past the variance box by more than
    `ShadingResetExtents` (0.25) of the half-width. Then the history luma lies more than `ShadingChangeExtents`
    (0.85) half-widths per display pixel of internal texel from this frame's reconstruction, or the mean of four
    bilinear taps of last frame's output `ShadingRingPixels` (1.5) out on the diagonals lies more than
    `ShadingRingExtents` (0.25) half-widths from this frame's eight texels around the centre, on the history's side:
    either at Native, and both where the frame upscales. The ridge step is the ridge threshold
    (`LockRidgeAbsolute`, `LockRidgeRelative`) taken at the 3x3's mean luma, where the ridge itself takes it at the
    centre texel's, and the half-width in these tests is at least that step. The release drops the hold and the
    accumulated weight for the frame, shows the internal reconstruction with no share of the display-sized one (step
    4), and leaves the stored lock to the next frame's ridge. A carried lock with no ridge now is a thin
    feature the jitter missed and is exempt, and so is a lockless pixel over a flat 3x3, which missed a feature beside
    it. Amendment 34 extends the release to moving pixels and to carried locks.

    A first draft, on the pixel's own history against its own box alone, was rejected. An isolated stable
    peak one internal texel across, a bright texture dot or a lit pebble, ridges every frame, and one bright texel of
    nine leaves its converged history about 1.9 half-widths past its own box, so that rule released it every frame and
    showed the raw jittered reconstruction. `TemporalStablePeakGpuTests` measures 220 such peaks over the flat and the
    textured wall at Quality and Native: that rule raised their frame-to-frame change by 100 and 39 percent at
    Quality and 52 percent at Native over the flat wall, and their error by 17 and 11 percent at Quality. The
    reconstruction shows a stable peak and its ring agrees with its eight texels, so the final rule keeps it, within
    2 percent of the resolve before the release on every figure and device class. Rejected alternatives, measured on Metal: requiring
    the ring alone left the Native tail at 1 retreating at 1.75 times the tail at 0.25, because a pixel whose
    neighbours were released first reads its ring as agreeing, and the least of the four taps in place of their mean
    at 3.98. Releasing ridged pixels only left it at 2.1. Storing a zero lock on release kept every figure a little
    lower but moved other pixels' locks by a half-float step between the fused and the split entry points, so the
    stored lock is left alone. Without `ShadingMaxUpscale` the release regressed a checkerboard at Performance
    (`TemporalMipBiasGoldenTests`) by up to 0.022 of its golden: below Quality the jitter aliases detail between the
    internal and the display Nyquist as far from its history as a shading change moves it, so the lag there remains.

    A review then changed two details. A released pixel took the display-sized reconstruction by its carried
    confidence, so at Quality a converged pixel that released showed that kernel at full share with a current weight
    of 1, where a converged pixel blends it in at about one in sixteen. It now shows the internal reconstruction as a
    fresh pixel does. And `TemporalStableDetailGpuTests` measures a still wall of one and of half display pixel texels
    at Quality, detail at and past the display Nyquist, and the textured wall under a camera panning 0.3 and 0.8 display
    pixels a frame at Quality and Native, which the release reads as still. With either change test deciding, the one
    pixel texels at Quality measured 15 percent more error against the reference and 44 percent more temporal error
    than before the release, the half pixel ones 5 and 19: the jitter aliases texture finer than an internal texel,
    so a display pixel's accumulated detail lies past the box and apart from its reconstruction with nothing changed.
    Scaling both thresholds by the upscale left 7 and 18, and keeping two frames' weight on release instead of none
    raised the Native tail at 1 retreating to 2.3 times the tail at 0.25. Requiring both tests where the frame upscales
    measures 2 and 7, and 0 and 2, and every pan within 0.1 percent of the resolve before the release.

    Measured with the release on the hosted Metal, WARP and lavapipe legs: the textured tail at 1 is
    1.09 to 1.11 and 1.23 to 1.26 times the tail at 0.25 at Quality, advancing and retreating, and 1.22 to 1.26 and
    1.55 to 1.56 at Native. The Quality band at 1 is 0.029 and 0.035, against 0.027 and 0.033 with either test
    deciding. The still light's figures are unchanged, 0.0058 and 0.0052 for the Quality textured band and control on
    Metal. The test asserts the tail at 1 within 1.75 times the tail at 0.25 at both presets each way, comparing each
    backend with itself, the Quality band at 1 within 0.038, and the still textured band and control within a tenth
    of the figures before the release on the same device class, with output grain at least 0.9 of the reference's.
    The peak and detail tests hold each figure within a tenth of the figure before the release on the same device
    class, measured on the hosted Metal, WARP and lavapipe legs (`TemporalDeviceClass`), which agree within 2 percent.
    The resolve before the release fails six of the shadow bounds. The release adds one float to the 3x3's statistics
    and a chain of comparisons per pixel, and four bilinear history taps only where a still pixel's history
    (still-only scope superseded by amendment 34) lies past its box and, at Native, its reconstruction alone does not decide or, where the frame upscales, its reconstruction
    reads a change. `TemporalResolveCostPerfGpuTests` on the hosted NVIDIA Tesla T4 (`gpu-hosted-bench`, runs
    39000442514 before and 39000447833 after) moves the split's resolve and sharpen by -0.06 to +0.19 ms over all
    eight cases on Direct3D 11, Windows Vulkan and Linux Vulkan, a mean of about 1.5 percent and within the run to run
    spread of the paired rounds, since several cases measured faster after. At Quality 2560x1440 it is -0.02 to +0.08
    ms.
34. Steps 6 and 8 release a pixel whose shading changed at every speed, and a carried lock (#1448). Amendment 35
    adds a key-shadow visibility decision independent of these ridge/ring eligibility and preset gates, clearing
    stored locks without a weight response. The gates below still govern the independent colour-based rule.
    Amendment 33's
    release left three lags, which `TemporalMovingShadeLagGpuTests` measures on the shadow edge stage against a
    supersampled reference: S, the edge travelling 1 to 8 display pixels a frame under a still camera, C, a camera
    panning 1 to 8 across a still shadow, the control, M, keyed strips moving 0.5 to 8 into a still shadow, and MS,
    the strips moving 1 and 2 while the edge advances 1 over them. On Metal the 21.2.0 resolve measured these.

    - Still pixels under a fast edge. The textured band (within 12 display pixels of the edge) at 2, 4 and 8 measured
      0.040, 0.054 and 0.075 at Quality advancing, and its tail (12 to 48 behind) 0.0083, 0.015 and 0.032, against
      0.0052 at 1, with the band's output grain 0.032 to 0.049 against the reference's 0.015. Native measured tails of
      0.0054 to 0.041. A pixel that carried a lock with no ridge this frame was exempt, so it kept its whole hold
      while its neighbours released, which read as speckle.
    - Pixels moving 1 to 2.5 display pixels a frame. The release ran below `LockMotionStartPixels`, and with
      `LockHoldGain` at 2 the hold stays whole until 2.5, so the M textured tail at 2 measured 0.056 at Quality and
      0.022 at Native, and MS at 2 measured 0.074 and 0.031.
    - Pixels moving 4 to 8. The hold is gone there, but nothing dropped the accumulated weight a moving surface
      carries into a shadow, and the M tail at 4 and 8 measured 0.023 at Quality and 0.011 at Native, 0.014 and 0.007
      to 0.008 above the same run's control (32 display pixels ahead of the edge), whose error is the moving
      texture's own.

    The rule. The release reads the history where the pixel reprojected, so it now runs at every speed. A pixel is
    eligible where it ridged this frame, or its box's half-width exceeds the ridge step, or it carries a lock with no
    ridge now over a box wider than `ShadingLockFlatShare` (0.25) of the ridge step. A carried lock over a flatter
    3x3 is a thin feature on flat ground that the jitter missed and keeps its hold, as a lockless pixel over a flat
    3x3 does. A carried lock and a pixel moving at `LockMotionStartPixels` or more lie apart from their
    reconstruction with nothing changed, a missed feature by nature and a moving one by its resampled history. For
    them the reconstruction never decides alone. A moving pixel with no carried lock requires the ring's mean to
    lie `ShadingStrictRingExtents` (1) half-widths from the eight texels on the history's side. A carried lock requires
    the full ring's mean to lie that far and also `ShadingLockRingShare` (0.35) of the history's own distance from
    its reconstruction. Each opposite-corner pair's mean must also shift `ShadingLockPairExtents` (0.75) half-widths
    on that side. A missed diagonal blade can cross one opposite pair, so its spill and texture noise can move the full ring's mean past the share while the
    other pair still agrees. A shading change must move both pairs. Where the frame upscales the reconstruction must
    still read the change too. A missed feature's history spills into the ring by a small share of the feature, and a
    shading change that passed moves the ring as far as the pixel. Everything else is amendment 33's rule. A still
    pixel with no carried lock is released as it was, and the stored lock rule that keeps the fused and the split
    entry points bit for bit identical (`TemporalEntryIdentityGpuTests`) is unchanged.

    Measured on Metal with the rule. The S textured band at 2, 4 and 8 is 0.021, 0.020 and 0.024 at Quality
    advancing and 0.026, 0.024 and 0.025 retreating, and 0.014 to 0.019 at Native. The S tails at 2 to 8 are 0.0033
    to 0.0073, at most 1.4 times the tail at 1, which itself fell from 0.0052 and 0.0079 to 0.0031 and 0.0069 at
    Quality. The band's grain is 0.018 to 0.022 against the reference's 0.015. The M tail at 1, 2, 4 and 8 is 0.0029,
    0.0069, 0.011 and 0.013 at Quality and 0.0033, 0.0033, 0.0051 and 0.0066 at Native, at most 0.0038 above its
    control, and MS at 1 and 2 is 0.0033 and 0.0064 at Quality and 0.0033 and 0.0034 at Native. C's band and tail
    are unchanged to four decimals at both presets and every speed. `TemporalShadowEdgeLagGpuTests` at 1 display
    pixel a frame measures a Quality band of 0.021 and 0.025 against 0.029 and 0.035 before, and its still light is
    unchanged. `TemporalStablePeakGpuTests` and `TemporalStableDetailGpuTests` remain within their bounds, the still
    wall's temporal error 0.00112 and 0.00099 against 0.00112 and 0.00098. Every temporal GPU fact passes on Metal.

    The test asserts four bounds. The S textured tail at 2, 4 and 8 is at most 1.5 times the S tail at 1 of the same
    run, each way and at each preset, so the lag no longer grows with travel. The M and MS textured tail at 1 to 8 lies
    at most 0.0055 above the same run's textured control. The textured band's output grain in those cases and C is at
    most 1.5 times the reference's. And C's textured band and tail stay within a tenth of the 21.2.0 figures on the
    same device class (`TemporalDeviceClass`), from the hosted Metal, WARP and lavapipe legs, which agree within
    0.0003. The 21.2.0 resolve fails 40 of the bounds on each of the three legs, from S tails of 2.6 to 7.6 times the
    tail at 1, M and MS tails 0.0072 to 0.067 above their control, and band grain up to 3.5 times the reference's.

    Rejected alternatives, measured on Metal. Widening the motion gate to `LockMotionEndPixels` left the M tail at 8 at
    0.023 and 0.012. Capping the accumulated weight on release in place of dropping it measured worse on every case.
    Removing the exemption outright raised `TemporalStablePeakGpuTests`' Native flat change to 0.00150 against
    0.00134 and the still wall's temporal error to 0.00122 and 0.00117 against 0.00105 and 0.00096. Releasing a
    carried lock on its ring alone, at the ring's own 0.25, measured the same still wall. At 1 the wall held, but a
    sub-texel line the jitter missed spilled into its ring, and 14 cases of `TemporalResolveLockGpuTests` failed,
    the still line at Quality averaging 29.9 percent at its centre against a coverage of 37.5, and the Quality chart
    of `TemporalUpscalingGoldenTests` moved 0.045 from its golden. The ring's least tap, in place of its mean, with a
    share of 0.5 kept the lines but left a carried pixel near the edge's last position stuck once its neighbours
    released, and the S tails at 8 measured 2.4 to 3.3 times the tail at 1. A moving pixel under the still pixel's
    rule cost the still lines beside the orthographic follow walk at 1.5 display pixels a frame on Quality
    (`TemporalFollowPhaseGpuTests`) 830 thousandths of their energy at their worst start phase, against a bound of
    850, and holding back only ridged moving pixels left it at 831 and raised the M tail at 8 to 0.017. A share of
    0.5 measured the S band's grain at 1 and 2 retreating at 1.53 and 1.59 times the reference's, and 0.7 the Quality
    S tails at 4 and 8 at 1.9 to 2.8 times the tail at 1. A flat test at the whole ridge step read a textured wall in
    shadow as flat, and the S tails at 8 measured up to 2.9 times the tail at 1. Without a flat test, three sub-texel
    lines side by side and a line on a swaying surface at Native lost their hold.

    Review added `TemporalDiagonalDetailGpuTests`: 45 and 30 degree lines three eighths of an internal texel wide,
    over the same independent-grey panel as the shadow stage, with contrast about 2, 5 and 10 texture half-widths,
    at Quality and Native, still and panning 0.3 display pixels a frame. It warms 80 frames and measures 24 against
    a separate 16 by 16 box-integrated reference on each line's footprint, in weighted luma. It checks that missed
    centre samples carry unridged locks over non-flat texture. The four-tap mean alone regressed the still 45 degree
    line near ten half-widths: Quality error rose from 0.009786 to 0.012313 and temporal change from 0.002277 to
    0.003442, and Native temporal change from 0.001032 to 0.001178. Pair agreement at 0.75 restores those figures
    to 0.009786, 0.002277 and 0.001032. Every diagonal figure is at or below v21.2.0 at six decimals on local Metal.
    Requiring the own-shift share from each pair raised the Quality S band's grain at 2 retreating to 0.0232,
    and requiring each pair one half-width without that share to 0.0228, against reference 0.0150. At 0.75 it is
    0.0215. The full ring still takes its one half-width and 0.35 share. Each line's error, raw change and temporal
    error are bounded within a tenth of v21.2.0 on its device class.

    `TemporalMovingShadeRimGpuTests` makes the M and MS strips finite, 72 display pixels tall, and measures the
    one to six pixels inside their leading and trailing silhouettes separately on the textured and flat halves.
    The infinite strips in the interior test have no leading or trailing silhouette in view. It warms 80 frames
    and measures eight against a 4x reference, with all speeds from M and MS at both presets. The largest local
    Metal increase in error or temporal error is 4.2 percent, on Quality M 1's trailing textured rim. Native M 2's
    leading textured rim changes more because it follows the reference better: raw change moves from 0.056622 to
    0.064375 against reference 0.062212, while error falls from 0.013744 to 0.003089 and temporal error from
    0.018523 to 0.004923. MS 2's temporal error falls from 0.029795 to 0.005506. Rim bounds compare error and
    temporal error to v21.2.0 within a tenth per device class, and report raw change and reference change separately.
    [The Metal comparison](evidence/taa-moving-shading-review-metal.csv) records every case before the moving
    release, at the reviewed rule, and with pair agreement. The shared rim fixture has a fresh-scene parity fact.

    Balanced and below remain outside the release (`ShadingMaxUpscale`, #1431). At Balanced on Metal the S textured
    tails measure 0.109 to 0.259, the M tails 0.026 to 0.111 and MS 0.079 and 0.171, while C's tails measure 0.0035
    to 0.015. The release now evaluates the history ring on moving pixels and carried locks too, four bilinear taps
    where their history lies past the box. `TemporalResolveCostPerfGpuTests` on the hosted NVIDIA Tesla T4
    (`gpu-hosted-bench`, runs 39068635433 before and 39071519186 after, at the final diagonal pair rule) moves the
    split's resolve and sharpen by -0.15 to +0.27 ms over the eight cases on Direct3D 11, Windows Vulkan and Linux
    Vulkan, a mean of about zero. The largest rise is the moving field on Direct3D 11, +0.15 ms at 1440p Native and
    +0.27 ms at 3456x2234 Quality, where the ring now runs on moving pixels. Both Vulkan legs measure the same case
    flat or lower.

35. Key-shadow visibility releases held shadow-edge locks (21.11.0, [#1501](https://github.com/APKiwiOrg/KhaozEngine/issues/1501)).
    Amendments 33 and 34 remain the independent colour-based shading rule. Their colour-only evidence is no
    longer the complete key-shadow policy. For the new
    key-shadow decision only, stored-lock preservation, ridge/ring eligibility, the Quality preset ceiling and a
    coupled accumulation/display reset are superseded by the visibility contract below. The old measurements and
    non-shadow decisions remain historical evidence and active regression guards respectively.

    **Filter and lit signal.** The key shadow uses nine bilinear comparison taps in the existing 3x3 PCF footprint.
    Compare four point depths before interpolating each tap, never interpolate depths before comparing. The shared
    4x4 footprint uses 16 explicit point comparisons per cascade, with separable weights `[1-f, 1, 1, f]` and division
    by nine. Cascade-local clamping, bias, normal displacement, strength, coverage and handoff remain. A handoff
    can use two footprints. This ships the explicit-fetch path, without a gather optimization or point-light change.

    Lit rigid, GPU-skinned, CPU-skinned, foliage, splat and tile-ground variants export the already evaluated final
    `keyShadow` to `R8UNorm`, including motion, cutout and applicable dissolve/complement variants. There is no
    repeated shadow lookup. Clear to 1, and write 1 for disabled or uncovered shadows. Discard writes nothing.
    Transparent models, billboards, beams, trails, overlays and silhouettes preserve the opaque signal through
    `PreserveDestination` at its actual slot. Colour-only passes bind colour-only framebuffers. Visibility occupies
    slot 3 without motion and slot 4 with motion. Layout detection distinguishes R8 from motion's `R16G16Float`.
    Matched-sample MSAA visibility-only layouts explicitly resolve R8 before sampling. Ordinary TAA remains
    single-sample. Non-temporal frames allocate no visibility target unless a test explicitly requests that layout.

    **Depth-qualified means.** Let `c` be the current internal centre, `a = clamp(c+o, 0, S-1)` for each
    `o` in `{-1,0,1}²`, `S` the internal size, `J` current jitter and `Jp` previous resolved jitter in internal
    pixels, `u` display UV and `up` the existing reprojected UV. Each history position is
    `h(o) = up + (a + 0.5 - J) / S - u + Jp / S`. Use the resolve's existing expected previous surface depth.
    Both current-centre and expected-history reference depths must be finite or there is no visibility decision.
    A current depth contributes only when finite and within `0.02 * max(currentCentreDepth, 1e-5)` of its reference.
    For each such offset, expand history bilinear sampling into four corners. Each corner contributes only when
    its stored depth is finite and within `0.02 * max(expectedDepth, 1e-5)` of the expected depth. Reject before
    interpolation. Integer exponent tests enforce finiteness even under optimized FXC.

    Sum current visibility and its accepted count separately from previous visibility times accepted bilinear
    weights and their total weight. Divide each sum by its own denominator. Preserve clamped duplicate offsets
    and bilinear multiplicity. Do not average separately normalized history offsets or use a maximum of nine
    differences. Empty current count, zero history weight, invalid/unseeded history, offscreen reprojection and
    background make no visibility decision.

    **Release rule D.** Set `d = meanCurrent - meanPrevious`. Strict `abs(d) > 0.1` clears the stored
    lock before hold is computed and makes clip hold zero, for either sign at any ridge status, speed or preset.
    The threshold applies to means of stored R8 values, not the unquantized lighting variable. R8 steps by `1/255`,
    with round-to-nearest conversion error at most `1/510`. Under round-to-nearest UNORM conversion, an exact
    input 0.1 stores as `26/255`, so its comparison against stored zero exceeds 0.1 and releases. A driver that
    truncates stores `25/255` instead. Release compares stored values, so that exact boundary case differs.
    An exact difference of 0.1 in the comparison domain does not release.
    R8/R32 evidence preserves that format distinction rather than promising decision equality at quantization
    boundaries. There is no new public tuning API.

    Visibility release does not change accumulated weight or display reconstruction share, even for large changes.
    The independent colour-based shading release can still reset them under its existing rule. D ships
    because in real-scene clips the response-enabled candidates added ground shimmer without removing more held
    white dots. In the four-candidate round, Native/Quality ground change fell from A's `0.006519368 / 0.007835931`
    to D's `0.003688205 / 0.003739381`, while back dots stayed `364 / 759` versus A's `364 / 760`.
    No rising-only reset, multiplier, experimental branch or tuning switch ships.

    **Exact visibility execution.** Direct3D 11 and Vulkan use twelve gathers for current/history
    footprints. Metal keeps nine current loads and eight history gathers, because replacing its
    current loads changes subsequent arithmetic despite exact raw readback. Large binade-boundary
    footprints retain the reference path where reassociation would change coordinates. Gather count
    is not a measured transaction count or speedup.

    Cost optimization preserves the frozen release-only reference under the device comparison rules
    below. Approximation requires a separate look decision. The cost target is at most 0.5 ms
    resolve growth at 2560x1440 on each T4 backend, relative to the pre-visibility benchmark reference.
    Correctness does not establish that timing target. Further billed measurement needs fresh approval.

    After lock decay and ridge classification, an incoming positive-zero lock with finite release
    arguments bypasses the twelve ordered barriers. Negative zero, nonzero locks and nonfinite
    arguments retain the same helper. The fallback selection uses dont_flatten so the compiled HLSL
    keeps a real branch, without changing the helper's arithmetic or precise markings.

    **History and lifetime.** `TemporalResolveInputs.KeyShadowVisibility` participates in `SameInputs` and both
    entry binding caches. `TemporalVisibilityHistory` owns two internal-resolution R8 textures following the colour
    owner's `ReadIndex`, `WriteIndex`, device, identity and target generation. A shared finish path uses
    `CopyTexture` once per resolving frame to store current visibility into the write index, except on a Fine
    frame, whose validity pass or depth draw writes the same bytes as an attachment. The read texture
    remains unchanged for debug/count re-evaluation. Both entries use the same helper, inputs and reduction order.
    Stored visibility bytes, jitter and state decisions are exact across entries. Hardware and WARP colour remain
    exact. Software Vulkan retains the colour exception and the separately calibrated drift and swing
    limits described in amendment 23. The shared carried-lock precision
    boundary repairs #1501 without changing half-rounding or adding an entry-specific rule.

    Save jitter only after the copy is recorded. The 16-byte visibility buffer leaves the 256-byte resolve buffer
    unchanged. A repeated render does not copy, advance jitter or change the history indices. First use, resets,
    camera cuts, owner/device changes, target recreation/resize, AA and preset changes invalidate with colour.
    A newly created or unseeded visibility generation is invalid independently of colour readiness. Standalone
    resolves without a lit signal bind an owned fully lit R8 fallback and copy it through the same path. Release
    binding sets before their textures and retire through `GpuRetireQueue`. TAA off and scene disposal retire the
    histories. Steady frames create no resources and allocate zero managed bytes.

    **Certified fully lit frames, Task 7h K.** The actual shared receiver upload certifies the scene's R8 only
    when its key-shadow strength is nonpositive. StoreVisibility publishes that certificate with the copied write
    index. When the current and ready read-index certificates both hold, a separately compiled accumulation sets
    visibility release to false, removing both decision helpers and footprint loads. Colour release, carried-lock
    classification and barrier-ordered lock release are unchanged. Fused, split, Native, precision and debug/count
    paths cache matching programs and binding sets. R8 storage and copies remain. Both transitions and every
    uncertified frame retain the ordinary check. Synthetic R8 stays unknown and the owned all-white fallback can
    certify. This is no timing claim for shadowed frames. The
    [measurement records](../../KhaozEngine.Render.Tests/Gpu/measurements/taa-shadow-visibility/benchmark-request.md)
    retain the exactness and lifecycle evidence.

    Certified-versus-check comparisons have their own device rules. Exact hardware and llvmpipe
    compare every channel exactly. Hardware NVIDIA Direct3D 11 keeps locks, marks, R8 and depth
    exact and preserves colour, confidence, drift and swing nonfinite classes, reporting finite differences.
    WARP keeps those same state channels exact but bounds colour, confidence, drift and swing separately by
    worst absolute difference 0.0625 and differing share 0.0025. TemporalSoftwareCompileDivergenceRule
    owns that constant pair. These rules do not change production fused/split identity, whose only
    exceptions are llvmpipe colour and the record-sized drift and swing rule above. Confidence, locks, marks, R8
    and depth remain exact across production entries on every backend. Saved atlas presence, requested shadow
    mode and skipped shadow updates cannot certify a frame.

    **Capability policy.** Motion plus visibility requires five colour attachments. A device below five keeps the
    four-attachment lit layout and the existing supported fused resolve without visibility evidence. Bilinear PCF
    still applies and the existing capability log reports the missing visibility path once. There is no unsupported
    framebuffer or silent device-floor increase. Metal and Direct3D 11 allow eight, as do the tested desktop Vulkan
    devices including lavapipe. A companion geometry pass and packing into occupied colour/depth/normal/motion
    channels were rejected. The four-attachment readback matches the filter-only resolve.

    **Memory.** Logical non-MSAA payloads at a 2560x1440 display are below, excluding alignment, retirement overlap,
    the optional fully lit fallback and the 16-byte previous-jitter buffer. MSAA test layouts also hold a matched
    multisampled R8 attachment. Existing two-draw resolve counts do not change.

    | R8 resource | Native MiB (2560x1440) | Quality MiB (1707x960) |
    | --- | ---: | ---: |
    | Lit signal | 3.515625 | 1.562805 |
    | One history | 3.515625 | 1.562805 |
    | Both histories | 7.031250 | 3.125610 |
    | Signal plus history pair | 10.546875 | 4.688416 |

    **Baseline and measured costs.** The signal is judged against bilinear PCF with the frozen 21.4.0 resolve,
    not against the changed point-PCF input or its own output. Re-captured spatial references and per-driver rim
    controls preserve `(baseline + 0.0000005) * 1.1`, reference tolerance `0.000001`, masks and case inventory.
    The [rim GPU test](../../KhaozEngine.Render.Tests/Gpu/TemporalMovingShadeRimGpuTests.cs#L37) applies that
    reference tolerance through [TemporalReviewBaseline.Check](../../KhaozEngine.Render.Tests/Gpu/TemporalReviewBaseline.cs#L283)
    as `2 * Rounding`, with `Rounding = 0.0000005`.
    Historical point-PCF measurements remain history. The bounds below take D's measured costs.
    WARP and lavapipe take their own bounds from hosted run 39215298727, where they showed the
    same lock-release costs. Each driver's own measurement sets its bound, never another driver's result.

    The previous enforced tail bounds already include the paired control plus `0.0000005`, as applied by
    the [absolute-tail check](../../KhaozEngine.Render.Tests/Gpu/TemporalMovingShadeLagGpuTests.cs#L415).
    The [recorded paired controls](../../KhaozEngine.Render.Tests/Gpu/measurements/taa-shadow-visibility/owner-release-only.md#L14)
    are `0.007138470657410495` for hardware and
    [`0.007152403227222303 / 0.00716773283842791`](../../KhaozEngine.Render.Tests/Gpu/measurements/taa-shadow-visibility/owner-release-only.md#L35)
    for WARP/lavapipe. Previous rim bounds also include their unchanged allowance and tolerance through
    `(baseline + 0.0000005) * 1.1`.

    | Driver and comparison | Measured D | Previous enforced bound | Current bound |
    | --- | ---: | ---: | ---: |
    | Hardware Native 8 px retreating textured tail | 0.007221076276167364 | 0.007138970657410495 | 0.007221576276167364 |
    | WARP Native 8 px retreating textured tail | 0.007222797931709032 | 0.007152903227222303 | 0.007223297931709032 |
    | lavapipe Native 8 px retreating textured tail | 0.007245504857927269 | 0.00716823283842791 | 0.007246004857927269 |
    | Hardware Quality textured grain | 0.008031049526854536 | 0.008 | 0.008032 |
    | WARP Quality textured grain | 0.008013324991270224 | 0.008 | 0.008014 |
    | lavapipe Quality textured grain | 0.008039903208144449 | 0.008 | 0.008040 |
    | Hardware Quality M 1.0 leading textured rim error | 0.0030106876217401947 | 0.00271205 | 0.00331265 |
    | Hardware same rim temporal error | 0.004819472651560228 | 0.00432135 | 0.00530145 |
    | WARP Quality M 1.0 leading textured rim error | 0.003134108234483462 | 0.00278355 | 0.00344795 |
    | WARP same rim temporal error | 0.004831370554127536 | 0.00428835 | 0.00531465 |
    | lavapipe Quality M 1.0 leading textured rim error | 0.0030749369871157866 | 0.00286275 | 0.00338305 |
    | lavapipe same rim temporal error | 0.0047599525602309255 | 0.00438845 | 0.00523655 |

    The reason for these bounds: visibility lock release removes held shadow sparkle,
    and these synthetic values are its measured cost. No large-change response ships. Only the Native 8 px
    retreating textured tail per driver takes measured D plus the unchanged `0.0000005` allowance. Quality grain
    rounds each driver's exact value upward to six decimals. Native grain stays `0.0113` and Balanced remains
    report-only. Only error and temporal error in the single Quality M 1.0 leading textured rim row change,
    using six-decimal baselines and the existing formula. Rim change/reference fields and all other bounds stay.

    **Measured proof.** [Filter baseline](../../KhaozEngine.Render.Tests/Gpu/measurements/taa-shadow-visibility/filter-baseline.md)
    pins the unchanged resolve and driver-specific controls. [Reset tuning](../../KhaozEngine.Render.Tests/Gpu/measurements/taa-shadow-visibility/reset-tuning.md)
    preserves the rejected eight-arm history. [Release-only costs](../../KhaozEngine.Render.Tests/Gpu/measurements/taa-shadow-visibility/owner-release-only.md)
    records D, its full-precision rows and per-driver bounds. [Real-scene acceptance](../../KhaozEngine.Render.Tests/Gpu/measurements/taa-shadow-visibility/real-scene.md)
    records the real-scene clips and shipping-source confirmation: back15 character grain/dots improve from bilinear-only
    `0.008027197 / 851` to `0.005474607 / 364` at Native and from `0.011052578 / 1166` to `0.008704202 / 759` at Quality.
    [Entry identity](../../KhaozEngine.Render.Tests/Gpu/measurements/taa-shadow-visibility/entry-identity.md) preserves
    the precision repair. [Non-finite depths](../../KhaozEngine.Render.Tests/Gpu/measurements/taa-shadow-visibility/non-finite-depths.md)
    records optimized FXC behavior and explicit finite qualification. Earlier red results remain in those records
    with their original scope. Vulkan zero-message counts without a debug messenger do not prove validation coverage.
    This batch's GPU timing and bandwidth cost remain unmeasured. Measuring them is a separate benchmark that needs
    owner approval.
