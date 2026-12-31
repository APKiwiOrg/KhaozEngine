# KhaozEngine.Render2D

`Render2DTextures.White(surface)` and `Render2DTextures.White(context)` create the standard 1x1 opaque white
texture for solid panels, bars, primitives, and tintable sprites. `VfxTextures.White` remains as a compatibility
forward for existing effects code.

`SpriteBatch.Flush()` submits queued work inside an active `Begin`/`End` pass and leaves the batch open. Use it
to close a local `GroupByTexture` region before restoring strict painter order for later draws. Empty and repeated
flushes are safe. Calling it before `Begin` or after `End` throws `InvalidOperationException`.

2D rendering through the engine-owned `KhaozEngine.Gpu` abstraction, with `System.Numerics` math.

- `SpriteBatch` - batched textured quads, alpha blend + tint, submission-ordered runs (consecutive draws with
  the same binding and blend key coalesce into one draw call, and different keys split runs so painter's order
  is preserved). `DrawMasked` adds independent source and alpha-mask regions, flat tint or a vertical RGBA
  gradient. `Begin` overloads for screen / `Camera2D` (world) / `IDesignViewport` (design)
  space, each with an optional `SamplerMode` (`Linear` / `Point`) and an optional `Matrix4x4` model transform
  (tilt/scale a composed group as one). Both sampler modes are wrap-addressed, never clamped, so pad atlas
  entries or repeat their border texels when they draw at a fractional scale. `SetScissor`/`ClearScissor` DPI-aware clipping, which NESTS: an inner
  clip is intersected with whatever is already active and its `ClearScissor` restores that outer region rather
  than the whole framebuffer (`ScissorDepth` reports how many are active). `GroupByTexture` (opt-in,
  off by default, reset by every `Begin`) groups queued quads by the complete run key at flush regardless of
  submission order. Ordinary keys distinguish source texture and blend. Masked keys distinguish source texture,
  source sampler, mask texture, mask sampler and blend. Order stays intact within a key, so only enable grouping
  when correctness does not depend on order between keys. Quad corners are emitted in the batch's
  authoring space and transformed to clip space by the vertex shader (the `Begin`'s clip-corrected
  view-projection rides in a per-`Begin` uniform buffer), so there is no per-corner CPU `Vector4.Transform` -
  the transform is a single GPU multiply per vertex instead of four CPU transforms per quad. `FrameStats`
  exposes always-on per-frame draw counters (quads, draw calls, flushes, texture switches, vertex-upload bytes
  as a `Primitives.RenderFrameStats`), reset each `NewFrame` and read after the frame's draws. The batch caches one
  ordinary resource set per `(texture, sampler)`, aged by source texture use. Masked sets are cached and aged
  independently per `(source, source sampler, mask, mask sampler)` tuple, shared across blend modes. Entries
  unused for 600 frames are evicted, including both masked grouping keys, so using a source with a new mask
  does not retain its old masks. `TextureSwitches` counts source texture transitions, including the first bind.
  A mask-only switch can add a draw without changing that counter. **That sweep never stalls the frame thread** (since 17.37.0):
  evicted sets, and the buffers a grow replaces, go to a `Gpu.GpuRetireQueue` and are destroyed a few frame
  boundaries later instead of behind the `WaitForIdle` the eviction path used to take every time anything aged out
  ([#84](https://github.com/APKiwiOrg/KhaozEngine/issues/84)). Eligibility is unchanged, only the disposal moved.
- `Camera2D` - position/zoom/rotation 2D camera (headless, unit-tested) + the camera-feel layer (follow,
  look-ahead, eased blends, room cameras, parallax). `ScreenToWorld` cannot return NaN: a `Zoom` of exactly 0
  collapses the view matrix, which then has no inverse, so the conversion falls back to `Position` (the world
  point the whole viewport collapsed onto). `TryScreenToWorld(screen, w, h, out world)` is the same conversion
  with a bool for a caller that wants to detect that case
  ([#88](https://github.com/APKiwiOrg/KhaozEngine/issues/88)). A negative zoom is a mirror rather than a
  degeneracy and still converts exactly.
- `Texture2D` - GPU texture. Image loading uses `ImageRgba`. Dispose drains the device (`WaitForIdle`) before
  freeing the handle when the texture carries a device reference (every engine loader: `LoadTexture`,
  `RenderToTexture`, `SpriteFont`'s atlas), since a queued upload may still reference it. A texture obtained
  via the public `Wrap(...)` factory has no device to hand it, so it disposes immediately.
- `ImageRgba` - CPU-side RGBA8 image (no GPU): `Load`/`Decode`, `AlphaAt`/`IsOpaqueAt` for opaque-pixel masks.
- `SpriteFont` - runtime TrueType text (stb_truetype glyph atlas), `DrawString` / `Measure`. `Measure` has a
  `ReadOnlySpan<char>` overload alongside the `string` one (declared on `ITextMeasurer` as a default interface
  method, so any existing measurer implementation keeps compiling unchanged) - `SpriteFont`'s override measures
  the span directly with no intermediate string allocation, for a caller (e.g. word-wrap) measuring a candidate
  that may be thrown away. `DrawString` has a `float scale` overload (uniform scale about the top-left).
  `SpriteBatch.DrawStringRuns` accepts resolved `ColoredTextRun`s and advances one glyph pen across them,
  snapping the text block only once so a colour change cannot shift letter spacing. Its `opacity` scales
  each run's alpha without changing RGB. `ColoredTextLayout.Wrap` wraps those runs as one block, preserves
  interior space runs, and returns `ColoredTextLine` values whose run colours survive word and hard breaks.
  It is device-free over `ITextMeasurer`, so game-owned dialogue layout can be tested headlessly.
  `TextLayout.AlignedX`/`DrawAligned`/`DrawWrapped` take an optional `scale` so aligned/wrapped text stays
  correct when drawn scaled (`scale = 1` is unchanged). `TextLayout.Wrap(font, text, maxWidth, hardBreak)`
  word-wraps on spaces and is memoized (a bounded LRU cache PER MEASURER, keyed on text + maxWidth + hardBreak +
  mode), so a caller re-wrapping the same unchanged text every frame (a static label, an idle tooltip)
  hits the cache instead of re-running the wrap algorithm, and the returned list is always a fresh copy, so mutating
  it can never corrupt the cache. The cache hangs off the measurer weakly (a `ConditionalWeakTable`), so a font
  nobody references any more is collected together with its entries instead of being pinned, glyph table and all,
  in a process-static dictionary until 256 later wraps age it out
  ([#767](https://github.com/APKiwiOrg/KhaozEngine/issues/767)). Concurrent callers are safe, including off the render thread: the wrap runs
  outside the cache lock, and two callers that miss on the same key both compute it, then the second to finish
  adopts the first's entry rather than inserting a duplicate that would orphan a node in the LRU list
  ([#87](https://github.com/APKiwiOrg/KhaozEngine/issues/87)). The opt-in `hardBreak` (default off) additionally slices a single token longer
  than `maxWidth` at character boundaries so every returned line fits. The opt-in `preserveSpaceRuns` (14.9.0,
  default off, default path bit-identical) keeps interior space runs verbatim instead of collapsing each to one
  space: a run stays ONE break opportunity but is re-emitted intact when no break is taken there (a break taken at
  the run still consumes it), for wrapping user-authored content (chat) without silently rewriting it. The memo key
  includes the mode, and `DrawWrapped` / `MeasureWrappedHeight` forward it. A `\n` in the text is an explicit line
  break in either mode (`\r\n` counts as one break, a lone `\r` is not a break), so N breaks give N+1 lines before
  the width has any say: consecutive breaks keep their empty lines, a text ending on a break keeps its empty last
  line, and the whitespace touching a break is consumed with it
  ([#82](https://github.com/APKiwiOrg/KhaozEngine/issues/82)). Default baked coverage is
  U+0020..U+017F (printable ASCII + Latin-1 Supplement + Latin Extended-A), so accented Western/Central European
  text renders out of the box. Anything outside the coverage (or missing from the face) measures AND draws as
  the visible `SpriteFont.FallbackChar` glyph (`?`) instead of silently dropping. Control characters stay
  zero-width.
- `PrimitiveRenderer` - filled/outlined 2D primitives through a `SpriteBatch` (owns a 1x1 white pixel):
  rects, lines, circles/rings, filled circles, vertical gradients, progress bars, filled sectors/arc-bands, and
  partial-ring strokes `DrawArc` (a general arc outline) / `DrawRadialProgress` (a 0..1 countdown/cooldown ring).
- Convex polygons (18.48.0), in either winding, for screen-space shapes such as a projected tile marker:
  - `PrimitiveRenderer.FillConvexPolygon(batch, points, color, feather = 0)` draws a triangle fan.
  - `StrokeConvexPolygon(batch, points, thickness, color, alignment = Center, feather = 0, miterLimit = 4)` draws
    exactly one quad per edge between two mitred rings, so a translucent stroke never double-blends at its
    joins. `StrokeAlignment` is `Inside`, `Center` or `Outside`.
  - A stroke whose inward ring would reach `ConvexPolygon.InsetLimit` collapses to a fill of its outer ring.
  - `feather > 0` adds a fade strip that wide on every exposed edge. It fades to the same RGB at alpha 0, which is
    fringe-free under the batch's straight alpha blend.
  - Fewer than 3 points, zero area, a non-finite point or a non-positive thickness draws nothing. Neither call
    allocates: rings up to 64 vertices use the stack, and larger ones rent from `ArrayPool<Vector2>.Shared`.
  - `ConvexPolygon` is the pure geometry underneath: `SignedArea` (positive for clockwise on a y-down screen),
    `Offset` (mitred, either winding, miter clamped to `miterLimit * |distance|`) and `InsetLimit` (the vertex
    centroid's distance to the nearest edge line).
- `Render2DSurface(AppWindow)` - draw into a `KhaozEngine.Windowing` window; texture/font/`ImageRgba` loaders;
  `CaptureToTexture` / `CaptureToRgba` offscreen capture, and `Render2DSnapshot` captures headless. Both captures
  open, submit and drain a command list of their own, so they are NOT mid-frame calls: taken while the frame's
  list is recording they throw `GpuNestedRecordingException` with
  `Reason = GpuNestedRecordingRefusal.RecordingAlreadyOpen`, `Owner` and `Attempted`. Move the capture outside
  the frame recording to avoid corrupting the frame
  (the seam's one-open-recording-per-device rule, see `KhaozEngine.Gpu`). Capture from the frame's pre-record
  phase or outside the loop. `Render2DSnapshot.Capture`'s callback creates and forgets: every texture and font
  it makes through its `Render2DContext` is owned by the capture, which frees them once the submit has drained.
  The callback still must not dispose them itself, because the recorded command list names them until that
  submit.

The graphics backend stays behind `KhaozEngine.Gpu`. Windowing and input come from
`KhaozEngine.Windowing` (`AppWindow`, on SDL3 from the native library or on GLFW, both bundled per RID).

## Internal native canvas

Render2D's internal canvas stores fixed-size draw rows and reusable fill and picture tables for recording through
the native render domain. Its bundled shader draws boxes, images, nine-slice frames, arcs, triangles and soft
shadows. Affine transforms and nested rounded clips act on a group of rows. An offscreen layer can transform,
fade or mask a group as a single image.

Engine tests are the current canvas callers. Normal 2D drawing continues through `SpriteBatch` and
`PrimitiveRenderer`. The [native canvas contract](../native/README.md#canvas-area) describes resource ownership and
command list state.

The internal `NativeFont` measures text and breaks it into lines in C++, with kerning, letter spacing, figures of equal
width and an ellipsis. It needs no graphics card, and engine tests are its current callers. `SpriteFont` and
`TextLayout` stay the public way. The [text area](../native/README.md#text-area) holds its rules.

## Visual image decoding

`ImageRgba.Load` and `Decode` read JPEG, PNG, BMP, TGA, PSD, GIF and HDR into tightly packed, top-left,
straight RGBA8. The native stb_image codec is the default on `osx-arm64`, `win-x64`, `linux-x64`
and `linux-arm64`. Other RIDs default to StbImageSharp. Set `KE_RUNTIME_IMAGE_CODEC` to `managed` or
`native` before the first decode or codec-specific budget preflight. The selection freezes at that
point and is shared by texture, material, startup icon and
[report preview](../KhaozEngine.BugReports.Client/README.md#report-previews) paths, including decodes on
workers and before window or graphics initialization.
The native codec decodes flat and run-length encoded Radiance RGBE. The managed codec decodes
run-length encoded Radiance RGBE and reports `ImageDecodeException` with
`ImageDecodeStatus.Unsupported` for flat scanlines.

`DecodeBounded` checks PNG and JPEG headers, pixel counts and peak allowance before pixel decode.
For PNG it validates each chunk through a complete IEND. It returns `ImageDecodeStatus.Invalid` for
a chunk length beyond the available bytes or a missing IEND. Bytes after IEND are ignored.
The shared demand bounds both providers using PNG depth, colour type and interlace, or JPEG frame
type and component sampling. Native ignores data beyond the exact inflated PNG rows, even an
invalid DEFLATE remainder. The managed comparator counts the inflated length before decoding and
needs room for any surplus. Composed loads evaluate against their fixed ceiling and reuse that
demand after reserving it against the current balance. JPEG adds the fixed workspace reserve to the caller's allowance.
A budget below the demand returns `ImageDecodeStatus.CapacityExceeded`. A budget between the former
header estimate and this working-set bound now returns that status on both providers, because the
decoder's live allocations need that much. CgBI PNG and JPEG frame types
the decoder cannot read return `ImageDecodeStatus.Unsupported`, and so does a JPEG with more than 256 scans in
the native decoder. See
[decode gates](../docs/CAPACITY-DEMAND.md#decode-gates) for the byte model. An unavailable or
incompatible native library reports
`ImageDecodeStatus.BackendUnavailable` and structured `BackendFailure` details through `ImageDecodeException`
for `Load`, `Decode` and report JPEG previews, or `ImageDecodeRefusal` for `DecodeBounded`.
Three composed boundaries keep the same `BackendFailure` record. The ordinary glTF material loaders rethrow
the `ImageDecodeException` itself, as the byte import exception contract in the
[Render3D README](../KhaozEngine.Render3D/README.md) describes. The strict glTF loader carries it on
`GltfDecodeRefusal`, see [strict decoder capacity](../KhaozEngine.Render3D/README.md#strict-decoder-capacity).
The [map adapter](../KhaozEngine.MapDoc.Render3D/README.md) carries it on map material, tier, prepared-input
and residency results. Callers above those boundaries apply their own failure policy.

## `TextHelper` - pixel-snapped UI text

**Never call `SpriteBatch.DrawString` directly for UI text.** Use `TextHelper`: it floors every draw position
to integer pixels, so bitmap-font glyphs land on texel boundaries and stay crisp instead of blurring at
sub-pixel offsets. Static class, no instance. Colors are `KhaozEngine.Primitives.Color`, and the `alpha`
overloads modulate the color's alpha by an extra factor (fades).

| Method | Use for |
|--------|---------|
| `Draw(sb, font, text, x, y, color)` | Top-left at (x, y). `x`/`y` may be float, and are floored. |
| `Draw(sb, font, text, x, y, color, alpha)` | Same, alpha-modulated. |
| `DrawCentered(sb, font, text, centerX, y, color)` | Horizontally centered on `centerX`. |
| `DrawCentered(sb, font, text, centerX, y, color, alpha)` | Centered, alpha-modulated. |
| `DrawRight(sb, font, text, rightX, y, color)` | Right edge lands on `rightX`. |
| `DrawRight(sb, font, text, rightX, y, color, alpha)` | Right-aligned, alpha-modulated. |
| `DrawCenteredInRect(sb, font, text, rect, color)` | Centered horizontally AND vertically in a `Rect`. |
| `DrawCenteredInRect(sb, font, text, rect, color, alpha)` | Same, alpha-modulated. |
| `DrawWrappedCentered(sb, font, text, centerX, y, maxWidth, color, alpha)` | Word-wraps to `maxWidth`, each line centered on `centerX`, returns total height drawn. |

Pure positioning helpers (`CenteredX`, `RightX`, `CenteredInRect`, `MeasureWrappedHeight`) over
`ITextMeasurer` are exposed for headless layout math. Complements `TextLayout` (align/wrap within a width
region). This is the point-anchored API.

```csharp
TextHelper.Draw(spriteBatch, uiFont, "UPGRADES", x + 5, y + 8, Color.White);
TextHelper.DrawCentered(spriteBatch, uiFont, "HC: 1,234", vr.Width / 2, topBarY, Color.White);
TextHelper.DrawCenteredInRect(spriteBatch, uiFont, "Continue", buttonRect, Color.White, alpha);
```

## `PrimitiveRenderer.DrawVerticalGradient`

Draws a vertical gradient across a `Rect` as a single GPU-interpolated quad (`top` on the upper edge, `bottom`
on the lower edge, lerped per-pixel by the rasterizer). Useful for atmosphere gradients, panel scrims, and
background layers.

```csharp
void DrawVerticalGradient(SpriteBatch batch, Rect r, Color top, Color bottom, int bands = 12)
```

```csharp
renderer.DrawVerticalGradient(spriteBatch, new Rect(0, 0, viewWidth, viewHeight), fogTop, fogBottom, 12);
```

`bands` is unused (kept only for source/binary compatibility with existing call sites): a single GPU
-interpolated quad has no band count of its own and is smoother than any earlier CPU-banded approximation.

## `PrimitiveRenderer.DrawFilledCircle` row cap

`DrawFilledCircle` draws stacked horizontal rects, one row per pixel of diameter up to
`PrimitiveRenderer.MaxFilledCircleRows` (128) bands. Past that a very large radius steps by more than 1 pixel
per row (see `FilledCircleRowStep`) so it still draws a bounded number of (proportionally taller) bands instead
of one draw call per pixel row. A no-op change for any UI-scale circle (radius <= 63 stays exactly one row per
pixel, unchanged).

## `DpiFont` - crisp point-space text on HiDPI (since 10.12.0)

`DpiFont` is a logical-size font that stays crisp on HiDPI. It bakes its glyph atlas at the live device-pixel
density and re-bakes only when that density changes. Author at a logical `pixelHeight` (points). Each frame
call `font.For(uiViewport.EffectiveScale)` to include both OS DPI and user UI scale, and draw the returned
`SpriteFont` 1:1 in a point-space pass (a `UiViewport` `Begin`). `DpiFont` is `IDisposable` (it owns the
baked `SpriteFont`s).

Each factory takes an optional `cacheSlots` (default 1). Pass `cacheSlots` &gt; 1 when the SAME face is drawn at
several different effective scales in one pass and each must be texel-exact - e.g. a boot screen title and a
smaller step label from one font: call `For(titleScale * dpiScale)` and `For(labelScale * dpiScale)` and both
atlases stay baked (LRU eviction past the slot count), instead of thrashing a single slot (baking twice every
frame). The default of 1 keeps one atlas, re-baked only when the requested density changes.
`LiveCount` reports how many scales are baked right now (`BakeCount` the total (re)bakes over the font's life).

Retained controls can keep one `SpriteFont` reference with `dpiFont.Bind(() => uiViewport.EffectiveScale)`.
The borrowed view resolves current metrics, glyphs and atlas lazily, using one font snapshot for each text
draw. The provider must return a finite positive density and should be stable for the frame. Densities
below 1 keep the existing minimum bake density of 1. `Bind` does not bake until the view is used.
Keep and dispose the `DpiFont` owner. Disposing its view does not free the owner's atlas, and using a
view after the owner is disposed throws `ObjectDisposedException`. A disposed owner cannot create another
view or bake another font. If several bindings use different live densities, give the owner enough cache
slots to retain those atlases together.

Create one via `Render2DSurface`:

| Factory | Loads from |
|---------|-----------|
| `Render2DSurface.LoadDpiFont(path, cacheSlots)` | TrueType file path |
| `Render2DSurface.LoadDpiFont(byte[], cacheSlots)` | in-memory font bytes |
| `Render2DSurface.LoadDpiFont(FontManager, key, cacheSlots)` | a font already registered in a `FontManager` |
| `Render2DSurface.LoadDefaultDpiFont(pixelHeight, cacheSlots)` | the built-in default font at `pixelHeight` |
| `Render2DContext.LoadDpiFont(byte[], pixelHeight, cacheSlots)` | the offscreen snapshot path |
| `Render2DContext.LoadDefaultDpiFont(pixelHeight, cacheSlots)` | the built-in default font, offscreen snapshot path |

```csharp
var uiFont = surface.LoadDpiFont("fonts/Inter.ttf");  // logical points
// per frame, inside a UiViewport Begin:
var font = uiFont.For(uiViewport.EffectiveScale);
TextHelper.Draw(spriteBatch, font, "UPGRADES", x, y, Color.White);
```

## `SpriteFont` fractional bake density (since 10.12.0)

`SpriteFont` now bakes at a fractional bake `density`: the atlas is rasterized at `pixelHeight * density`,
`RenderScale` is set to `1/density`, and all layout metrics are still reported at the logical `pixelHeight`.
The integer `oversample` form delegates to this and is byte-identical at density 1. This is what lets a
`DpiFont` bake at an arbitrary DPI scale (e.g. 1.5) rather than a whole-integer oversample.

## `SpriteBatch` device-pixel snapping (since 10.12.0)

For DPI-aware UI, `SpriteBatch` exposes device-pixel snapping:

| Member | Meaning |
|--------|---------|
| `DeviceScale` (`Vector2`) | device pixels per authoring unit |
| `DeviceOffset` (`Vector2`) | device-pixel origin offset |
| `SnapRect(Rect)` | snaps a rect to whole device pixels |
| `SnapLength(float length, float minDevicePixels = 0)` | snaps a length to whole device pixels |

These are non-zero / active ONLY inside a point-space `UiViewport` `Begin`. A fractional design viewport,
world/camera space, screen space, or a transformed pass leaves `DeviceScale` at `Vector2.Zero`, so snapping is
a no-op there. Inside a point-space pass `SpriteBatch` also snaps each text block's origin (its ascent baseline)
to device pixels - once per `DrawString` or `DrawStringRuns` call, not per glyph - so text drawn with a `DpiFont` is crisp AND every glyph
of a word stays on one baseline (snapping each glyph independently used to wave the baseline at fractional scales).

## `SpriteBatch.DrawMasked`

The six overloads accept either `(x, y, width, height)` as a `Vector4` or a typed `Rect`. Region arguments are
independent normalized `(u0, v0, u1, v1)` endpoints, not origin and size. Either region can be reversed to flip
that input. The short forms use `(0, 0, 1, 1)` for both regions.

```csharp
void DrawMasked(Texture2D tex, Vector4 destRect, Vector4 srcUV, Texture2D mask,
    Vector4 maskUV, Color color, SamplerMode maskSampler = SamplerMode.Linear);
void DrawMasked(Texture2D tex, Vector4 destRect, Vector4 srcUV, Texture2D mask,
    Vector4 maskUV, Color top, Color bottom, SamplerMode maskSampler = SamplerMode.Linear);
void DrawMasked(Texture2D tex, Vector4 destRect, Texture2D mask, Color color,
    SamplerMode maskSampler = SamplerMode.Linear);
void DrawMasked(Texture2D tex, Rect destRect, Vector4 srcUV, Texture2D mask,
    Vector4 maskUV, Color color, SamplerMode maskSampler = SamplerMode.Linear);
void DrawMasked(Texture2D tex, Rect destRect, Vector4 srcUV, Texture2D mask,
    Vector4 maskUV, Color top, Color bottom, SamplerMode maskSampler = SamplerMode.Linear);
void DrawMasked(Texture2D tex, Rect destRect, Texture2D mask, Color color,
    SamplerMode maskSampler = SamplerMode.Linear);
```

The source uses the active `Begin` sampler. The mask sampler defaults to `Linear` independently, even in a
`Point` source pass. Source and tint use straight alpha. The gradient interpolates all four tint channels
vertically, including alpha. Mask RGB is ignored. Mask alpha multiplies tinted source alpha once before the
existing Alpha or Additive blend equation. Linear filtering needs authored alpha and padded atlas gutters.
Clamp addresses the full texture, so a region does not isolate adjacent atlas cells.

The caller owns both textures and keeps their handles alive until queued GPU work completes. Sampleable,
same-device render targets can be used as source or mask directly after their producer work completes, with
no copy or readback. Resolve MSAA inputs to a sampleable single-sample texture first. Sampling an attachment
while rendering into it is unsupported feedback. The batch owns only its binding sets and pipelines.

Masked pipelines are created lazily on first masked use, from the `sprite.masked` program of the assembly's shader
bundle ([docs/SHADERS.md](../docs/SHADERS.md#engine-programs)). Ordinary draws keep the `sprite` program,
two-resource texture/sampler binding, 64-byte vertices and 384 uploaded bytes per quad. Masked draws reuse
that vertex format, run builder, flush buffers and view-projection slots. Run dispatch and lazy-owner
bookkeeping add CPU work without adding mask sampling or bindings to ordinary draws.

## `SpriteBatch.DrawQuad`

`DrawQuad(tex, topLeft, topRight, bottomRight, bottomLeft, srcUV, color)` draws an arbitrary convex quad from
four corner points in the batch's authoring space, riding the same two-triangle path (and batching / z-order)
as the rotated `Draw` overload. The source UV corners `(u0,v0)`, `(u1,v0)`, `(u1,v1)`, `(u0,v1)` map to the
four corners in order. Corners need not form a rectangle, and two coincident corners are allowed (the quad
collapses to a triangle), which is how the Gui radial cooldown fan is built.

The overload taking `top` and `bottom` colors assigns them to the first two and last two corners respectively.
The GPU interpolates between those edges, retaining the same geometry, UVs, batching and blend behavior.

`PrimitiveRenderer.DrawFilledArcBandGradient` draws an annulus slice with separate inner and outer colors.
Each exact arc segment uses an interpolated quad, so neighboring segments share edges without translucent
overlap or flat shading bands. Angles, segment sizing and winding match `DrawFilledArcBand`.

## 2D particles + ambient fields (`Vfx`)

`Particle2DSystem` is a fixed-size, zero-allocation, deterministic (seeded `XorRng`) screen-space particle pool.
`Update`/`Draw`/`ActiveCount` cost is O(live particles), not O(`Capacity`): a sparse-set live-slot index means a
large pool that only ever holds a handful of simultaneously-live particles is not scanned in full every frame.
Per particle: velocity, acceleration (gravity), drag, sway, rotation + angular velocity, size/colour lerp over
life, a per-particle `BlendMode`, and an optional trapezoid alpha envelope (see below). Two lifecycles:

- **Burst pool** - `Emit(in Particle2DEmitterConfig, origin, count)` (+ tint overload) spawns emit-and-die
  particles (a ring buffer; a full pool overwrites the oldest). `Update(dt)`, `Draw(batch, texture)` (per-
  particle blend) or `Draw(batch, texture, BlendMode)` (forced), `Clear()`, `ActiveParticles()` snapshots.
- **Ambient field** - `EmitField(in cfg, Rect region, count)` (+ `tint` / `exitMargin` overload) fills a bounds
  region with particles that RESPAWN at a fresh random in-region position when they die or leave the region
  (past `exitMargin` pixels), so a persistent field (dust, embers, snow) holds a stable population with no
  emission pop. The initial fill randomizes each particle's life so the field starts mid-envelope.
  `SetFieldTint(fieldId, tint)` recolours a live field instantly (e.g. following a depth/biome palette);
  `FieldCount` reports registered fields. Size `Capacity` to the field's `count` so it owns its pool.

`Particle2DEmitterConfig` (immutable `record struct`; derive with `with`) adds `FadeInDuration` /
`FadeOutDuration` (the fade-in / hold / fade-out alpha envelope, both default 0 = no envelope) and `SizeJitter`
(per-particle +/- size variation, default 0). All three default to today's behaviour, so existing bursts are
unchanged. `VfxRenderer` (glow / ring / beam / white-pixel textures) is the convenience entry point.

`EnergyBeam` / `BeamParams` draw the additive A-to-B beam. `BeamParams.JitterShape` picks what the sideways
displacement looks like: `BeamJitter.Wave` (the default) is the coherent sine wobble, a wavy straight line, while
`BeamJitter.Jagged` displaces every segment boundary by its own signed noise under a mid-span envelope and tilts
each quad to run between its two displaced boundaries, giving a chain-lightning / tesla bolt. In jagged mode
`JitterAmount` is the peak mid-span displacement in pixels (both endpoints stay pinned on the axis) and
`JitterSpeed` becomes the re-roll rate in whole new bolts per second, with 0 holding one still bolt.
`JitterSeed` picks which bolt, so concurrent arcs need different seeds. The bolt is a pure function of seed and
time, so the beam stays stateless and every client draws the same one. `BeamParams.ElectricArc` is the tuned
preset. Wave is byte-identical to the pre-jagged behaviour.

## Floating world text (`Vfx`)

Game-agnostic floating text: experience drops and damage numbers beside a body, and a centre-screen banner that
zooms away toward a corner. Nothing here knows what the text says or where a body is, so a 3D game projecting
through its camera and a 2D game reading a sprite position use the same types.

`FloatingTextStyle` is the look and the death: `Color`, `LifetimeSeconds`, `DriftPerSecond` (design px/s, Y down,
so `(0,-40)` rises), `StartScale` / `EndScale`, `FadeInSeconds` / `FadeOutSeconds` (the fade-out is the LAST N
seconds), `MaxPerAnchor` (0 = unlimited), `StackSpacing`, and a drop shadow (`Shadow`, `ShadowOffset`,
`ShadowColor`). A bare `new()` is all-zero, which is a zero lifetime, which draws nothing. `Default` is the preset.

`FloatingTextStore` holds the live set, oldest first: `Add(text, anchorId, offset, style)`, `Age(dt)`, `Count`,
`CountFor(anchorId)`, `Clear()`, `Clear(anchorId)`, and `Live`, a `ReadOnlySpan<FloatingText>` a renderer walks
without allocating an enumerator. `Age` expires per entry (the style is per entry, so a store holding a half second
number and a three second line ages both correctly) and preserves order for the survivors. The per-anchor cap is
applied before an add, dropping that anchor's oldest, so it is a hard ceiling rather than one exceeded for a frame.
The backing array doubles when it fills and nothing else here allocates, so a store sized for its busiest frame
never allocates again.

The stack step separates a BURST. An entry's `StackIndex` is the number of its anchor's entries already live when
it was added, and it is never renormalized, so the oldest of a burst sits highest, entries born apart are separated
by the drift instead, and an older sibling expiring cannot make the rest jump.

`FloatingTextCurves` is the pure animation: `AlphaAt(age, style)` (fade in, hold, fade out, the smaller of the two
wherever they overlap), `ScaleAt(age, style)` and `OffsetAt(age, style, stackIndex)`. All three are unit-testable
with no GPU in sight, which is the whole reason the store carries an age and not a position.

`FloatingBanner` / `FloatingBannerStore` / `FloatingBannerCurves` are the screen-fixed half: a banner carries its
own start and end points instead of an anchor, `PositionAt` eases between them (ease-out cubic, exact at both
endpoints), and the scale and alpha are `FloatingTextCurves`'s own. A separate store rather than a mode, because an
anchored entry needs an anchor projected every frame and a stack step, and a banner needs neither.

`FloatingTextRenderer.Draw` takes either store. The anchored overload takes a `Func<long, Vector2?> anchorOf` that
turns an anchor id into a design-space screen point, where returning null SKIPS the entry for that frame without
dropping it (a body off screen comes back in the same column it left). Every line is centred on its point, the
optional shadow rides under it at the same scale, and a master `opacity` fades the whole layer. It ages nothing:
call `Age` once from the update, so a store drawn twice does not age twice.

## Baked VFX textures (`Vfx.VfxTextures`)

`BakeGlowPixels` / `BakeRingPixels` / `BakeArcBandPixels` return pure RGBA8 buffers (row-major, top-left origin,
white RGB with the shape in alpha) that need no device, and the `BakeGlow` / `BakeRing` / `BakeArcBand` / `White`
overloads upload one to a `Render2DSurface` or a snapshot `Render2DContext`. Nothing here is a shipped asset.

`BakeArcBandPixels(width, height, centre, innerRadius, outerRadius, startRadians, sweepRadians, featherPixels,
roundCaps)` is the anti-aliased one, for HUD arcs, gauges and health crescents. The exact triangles from
`PrimitiveRenderer.DrawFilledArcBand` keep the authored annulus footprint and avoid translucent overlap, but
their edges have no anti-aliasing, so a 5 px band reads pixelated. The bake adds a feathered edge because it is
one quad of one texture.

Everything is in PIXELS of the target image and the sample point for pixel `(x, y)` is its own centre
`(x + 0.5, y + 0.5)`, so `centre` (the centre of CURVATURE) may sit outside the image, which is what makes a
shallow arc off a large radius affordable. Alpha is a signed distance to the annulus sector, radial distance to
the two band edges combined with angular distance to the two end caps, run through a `smoothstep` over
`featherPixels` centred on the edge, so one pixel of feather gives a clean edge and a pixel exactly on an edge
comes out at half alpha. Angles are the rest of Render2D's: screen space with +y down, angle 0 along +x, positive
sweep clockwise on screen. Either sign of sweep describes the same sector from the other end, a sweep of a full
turn or more drops the caps and bakes a closed ring, and `roundCaps` rounds each end with a half disc of radius
half the band thickness.

`ArcBandImageSize(inner, outer, start, sweep, feather, roundCaps)` returns `(Width, Height, Centre)`: the tight
image that holds the band plus its feather, and where the centre of curvature lands inside it. Draw the baked
texture at `anchor - Centre`, where `anchor` is where that centre of curvature belongs on screen. A 10 px band at
radius 150 over 0.8 radians comes back around 120 by 30 rather than the 310 by 310 its whole circle would need.

**Bake once, draw twice, for a partial fill.** A gauge that empties does not need a fresh upload every frame:
bake the full band once, draw it in the track colour, then draw the SAME texture again in the lit colour through
`SpriteBatch.SetScissor` with a rect covering only the filled part, and `ClearScissor` after. The scissor is a
device state, not a new quad, so the whole gauge is two draws and zero uploads per frame however fast the value
moves. A radial wipe past a quarter turn wants the arc split into per-quadrant scissor passes, since a scissor
rect is axis-aligned.

SpriteBatch writes only the new Begin's 64-byte view-projection matrix at its disjoint dynamic slot. Earlier
slots are never rewritten, including when an offscreen batch precedes native Metal's drawable resolution.
This preserves [the committed-prefix CPU contract](../docs/METAL-FRAME-SUBMISSION.md#cpu-write-after-record-rule).
