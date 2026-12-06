# KhaozEngine.Gpu.Metal: native Metal backend design (2026-08-09)

> Historical design. The runtime GLSL route described here was retired. See the [current shader path](../SHADERS.md).

**Status: ALL NINETEEN ROWS LANDED IN `17.35.0`, so the program is BUILT and this document is history rather
than a plan.** The package skeleton and its three verification spikes, the provider and its machine probe, the
`GpuBackendKind.MetalNative` append with its three silent sites, the Objective-C interop layer with a real device
and queue, the shared-event timeline, the resources, the command list and its submit path, the uniform ring, the
shader path, the pipelines, the bind flush, the draw, dispatch and transfer paths, the windowed
`CAMetalLayer` swapchain, the capability, counter and diagnostics reads, MM6's measurement, the #531 extraction
(row 18) and the `metal-native` CI leg (row 19). **What is NOT done is the ROLLOUT**: the five gates of section
17 are PENDING with their instruments built, none has been read, and the `ProbeOS` flip waits on them at three
sites that say so in their own doc comments. Phase 4 of the staged native GPU backend program
([#420](https://github.com/APKiwiOrg/KhaozEngine/issues/420)), specified by
[#566](https://github.com/APKiwiOrg/KhaozEngine/issues/566), following the shipped phase 2
(`docs/design/D3D11-NATIVE-BACKEND-DESIGN-2026-08-02.md`) and phase 3
(`docs/design/VULKAN-NATIVE-BACKEND-DESIGN-2026-08-05.md`). This document is the phase 4 deliverable.
Implementation is a numbered issue list in section 18.

**Three things HAVE now run on a device, one of them overturned a ruling, and the ruling has since been
re-taken.** The interop spike is green on real hardware (3.1), the `MTLCompileOptions` measurement is taken
(12.4), and **the MSL name-join spike REFUTED M-B1's join outright** (2.2a). A join keyed on the SPIR-V ID
rather than on names was measured afterwards and reaches 159 of 159, and **2.2b rules that this is what rows 9,
10 and 13 build**: the table is still read off the emission, the key moved from the name to the id, the
fallback section 2.2 named is NOT taken, and [#586](https://github.com/APKiwiOrg/KhaozEngine/issues/586) is
closed with that reasoning. A reader picking up rows 9, 10 or 13 should read 2.2, then both halves of 2.2a,
then 2.2b, which is the operative ruling. Section 16 lists every decision that still rests on reasoning rather
than measurement, each with the measurement that settles it, the switch that turns it off, the criterion that
retires the switch, and a deadline.

Written against engine `17.34.0` (`Directory.Build.props`). The incumbent this design replaces and must reach
parity with is **`Veldrid 4.9.103`**, the vendored fork package `Directory.Packages.props` pins.

**Provenance.** Two complete competing drafts were written independently from opposite priors: a reuse-first
draft (the shapes phases 2 and 3 proved are the default, every departure earned) and a Metal-idiomatic draft
(design from Metal's own model outward, every inheritance argued). This document adjudicates them. Where a
draft won outright it is recorded in the Origin column. Where the adjudication produced something neither
proposed, the column says so and section 2 argues it. Section 20 lists what was rejected from both.

**Section 2 is the one to read**, and 2.1 first, because it corrects the evidence base. Eleven things were
contested. Four are ruled AGAINST BOTH drafts, and three of those four are corrections of a factual claim a
draft made about code in this repository or in the fork. Two of the biggest rulings turn on facts neither
draft checked: the reuse-first draft's central claim that the MRT clear defect is unreachable by shipped code
is FALSE (`KhaozEngine.Render3D/Rendering/ModelRenderer.cs` reaches it and carries a comment about it), and
the Metal-idiomatic draft's central mechanism for owning the MSL numbering does not exist
(`libveldrid-spirv` exports three C entry points and none of them can pin a resource index).

**Every citation into the incumbent names a MEMBER, never a line number** (V-I6). Phase 2's cited line numbers
went stale inside one release and `GpuBackendKindAppendAuditTests` records it.

---

## 1. Decisions

| # | Area | Decision | Origin |
|---|---|---|---|
| M-P1 | Package | New `KhaozEngine.Gpu.Metal`, opt-in, outside every umbrella, `net10.0` (NOT `net10.0-macos`) with `[SupportedOSPlatformGuard("macos")]` entry points and `NoInlining` bodies behind `OperatingSystem.IsMacOS()`. That is P1's apparatus, which V-P1 did not need because Vulkan is not an OS-specific API and Metal is. The assembly compiles and its device-free tests run on the Linux `ci.yml` leg and both Windows legs | Both, converged |
| M-P2 | Binding | An ENGINE-OWNED Objective-C interop layer, `[LibraryImport]` with blittable-only signatures over `objc_msgSend`, source-generated with no marshalling stub (which is also what the SYSLIB1054 analyzer requires under this repo's warnings-as-errors rule). No maintained managed Metal binding exists to take, so the Vortice and Silk.NET precedents have nothing to point at, and vendoring `Veldrid.MetalBindings` is rejected by name. Reading it as the reference implementation is a different act and is what this document does throughout | Both, B's mechanism |
| M-P3 | Layering | References `KhaozEngine.Gpu` and `KhaozEngine.Diagnostics` only, with NO third-party package at all, which makes it the first backend whose `ArchitectureTests.ThirdPartyHomes` row is empty. The no-Veldrid pair (csproj read plus IL reference walk) is extended in both forms, and the walk is the load-bearing one | Both, converged |
| M-P4 | Shared home | **#531's extraction is TAKEN and it is FIVE things**: the `DeviceLiveness` latch, the counter accumulators, the diagnostic rate limiter, the shader-cache KEY and file discipline, and the completion TIMELINE's bookkeeping. Each is three implementations writing the same thing, and the fifth is only extractable because M-F1 makes Metal's timeline the same primitive the other two have. Section 2.8 walks every candidate. (**Corrected in place at row 18: it is TWO things, one of them only in part.** The latch extracts whole and absorbs a fourth copy, the counters extract at the CARRIERS and refuse at the sites, and the rate limiter, the shader-cache key and the timeline bookkeeping are all refused. Two of those three refusals overturn a FACT this row asserted rather than a judgement it made: Metal has no rate limiter and no disk shader cache, and cannot have either. See the row 18 addendum in 2.8) | Judge, merged from A's list and B's |
| M-P5 | Shared home | The ring's CODE does not extract and its POLICY already did, into tests. `KhaozEngine.TestSupport.Gpu`'s shared ring semantic tests gain a THIRD adapter, so section 9.4's inventory becomes an assertion about three implementations. The record-then-flush SCHEDULE, the dirty MODEL and the generic EMITTER interface are all refused in writing, per candidate | B, A's reasons on the schedule |
| M-P6 | Shared home | The extraction lands AFTER rollout gate 3, never interleaved with the backend, and every candidate carries a written exit: a candidate the third implementation does not fit closes as NOT PLANNED with that reason. Refactoring two shipped backends inside the phase whose gate is a golden family is how a golden failure stops being attributable | B's trigger, A's exit |
| M-I1 | Identity | Append `GpuBackendKind.MetalNative = 6` with an explicit ordinal and the append-only comment. New tokens `metal-native` and `mtl-native`, added to `RecognizedTokens` | Both, converged |
| M-I2 | Identity | The append audit is a TEST (`GpuBackendKindAppendAuditTests` and its Vulkan sibling), walked a third time in section 4.2. **Three sites answer differently from the Vulkan append and all three degrade SILENTLY**: `FrameCap.Resolve`, `DisplaySettings.RequiresFrameCapWarning`, and `VeldridGpuDevice`'s Metal frame-capture gate | Both, A's third site |
| M-I3 | Goldens | GUEST in the committed `metal` family through `GoldenBackendToken`, which throws on an unmapped kind and is pinned by the audit test. `BakeRefusal` derives guest-ness generically already. **And the asymmetry is named: the `metal` family is the FLEET's cross-backend reference**, so a metal-family disagreement is a fleet event rather than a leg event | B's asymmetry |
| M-I4 | Identity | A missing provider registration THROWS and never falls back. An incapable machine is answered by `IsSupported()`'s functional probe and reported through `AfterFallback`. `PreflightProvider` already fixes the order | Both, converged |
| M-I5 | Identity | Add `GpuBackendKinds.IsMetal()` beside `IsDirect3D11()` and `IsVulkan()`. It has real readers on day one, unlike `IsVulkan()`, and two of them are the frame-cap pair whose arm this phase cannot decide by reasoning (2.9) | Both, reason corrected |
| M-N1 | Device | `MTLCreateSystemDefaultDevice()` as the DEFAULT, reproducing the incumbent, with `KE_METAL_DEVICE=<index>|<substring>|discrete|integrated|low-power` explicit selection over `MTLCopyAllDevices()` and any substitution LOGGED. Phase 3's 2.9 argument is unchanged: changing which GPU the engine runs on is a user-visible change unrelated to swapping the backend, and it breaks `DeviceName` parity under a zero-difference bar | Both, converged |
| M-N2 | Queue | ONE `MTLCommandQueue`, created once, documented thread-safe. Command buffers execute in ENQUEUE order and `commit` enqueues if the buffer was not already enqueued, so committing under the submit lock makes SUBMIT ORDER the observable order by construction. No second queue and no async compute: #534's argument transfers with the FFT ocean as the same named consumer | Both, B's enqueue reasoning |
| M-N3 | Device | New capability questions use `supportsFamily:` (`MTLGPUFamilyApple*`, `Mac2`, `Metal3`). The incumbent's `supportsFeatureSet:` enumeration is not reproduced for new questions: it has been deprecated since macOS 10.15 and `MTLFeatureSupport.MaxFeatureSet` feeds two fragile reads. **PARITY surfaces are the exception** and reproduce the incumbent's own question (M-C3, section 14) | B |
| M-N4 | Device | `IsSupported()` is a functional probe with real content: a device exists and reports a name, `supportsFamily:` answers at or above the floor, the device's minimum constant-buffer offset alignment is at or below 256 (which M-M3's stride depends on), and `supportsTextureSampleCount:` answers for at least 1. It must never throw. The incumbent's `MTLGraphicsDevice.GetIsSupported` is the FLOOR of that probe rather than the whole of it | A |
| M-N5 | Lifecycle | `NSAutoreleasePool` discipline is a stated rule with an architecture test rather than a habit: every public entry point that can create an autoreleased object wraps its body. The incumbent wraps four sites and not others, which is the shape that accumulates under a frame loop | B |
| M-R1 | Recording | `MetalCommandList` implements `IGpuCommandList` and encodes DIRECTLY into a per-list `MTLCommandBuffer` through the three encoder kinds at RECORD TIME. No engine-owned op stream, no second driver, no `KE_METAL_RECORD`, no M1 analogue. Metal's encoders ARE the deferred command buffer phase 2 had to build in managed memory | Both, converged |
| M-R2 | Recording | **NO command-buffer ring, and V-R2 does not port.** An `MTLCommandBuffer` is single-use: there is no reset, no pool object and no allocator to choose between. `Begin()` takes a fresh buffer from the queue. The `FramesInFlight` depth survives and lives on the uniform ring's acquire ALONE, so `BackpressureStallCount` means one thing here where it means two on Vulkan | Both, converged |
| M-R3 | Recording | N lists record concurrently and genuinely, because each owns its command buffer and its encoders and this design has no shared record-time state at all (no layout tracker, no barrier tracker, no device state cache). The PORTABLE seam contract is unchanged at one open recording per device, and `IGpuCommandList.Begin`'s XML doc gains a Metal sentence naming the property that makes it true | Both, converged |
| M-R4 | Recording | **Encoder state is PER ENCODER, and that is the API's rule rather than a design choice.** Ending a render encoder discards the bound pipeline, every argument-table entry, the viewport, the scissor, AND every vertex stream. The incumbent's `EndCurrentRenderPass` forgets the last of those and is saved only by a second defect, so this is stated explicitly and tested (2.1) | Both, A's second-order finding |
| M-R5 | Recording | TWO-state per-slot dirty records, not three. The reason differs from both neighbours: `DynamicOffsetsOnly` exists on D3D11 to skip textures and samplers, and here the offsets-only path is a DIFFERENT CALL (`setVertexBufferOffset:atIndex:`) rather than a cheaper variant of the same one | Both, B's reason |
| M-R6 | Recording | **A full activation emits ONE ARRAY CALL per (kind, stage)**: `setVertexBuffers:offsets:withRange:`, `setFragmentTextures:withRange:`, `setFragmentSamplerStates:withRange:` and their siblings. The incumbent emits one call per element per stage, which is the #418 fan-out defect on a second API, and the fork's `MTLRenderCommandEncoder` binding does not declare a single array setter | B |
| M-R7 | Recording | The offsets-only rebind is ONE `setVertexBufferOffset:atIndex:` or `setFragmentBufferOffset:atIndex:` per visible stage. No buffer rebind and no argument-table write, an integer into the encoder's stream. This is the Metal occupant of `*SetConstantBuffers1`'s first-constant and of `pDynamicOffsets`, and it is cheaper than both | B |
| M-R8 | Recording | `SetPipeline` gains an IDENTITY GUARD the incumbent lacks. `MTLCommandList.SetPipelineCore` unconditionally sets the changed flag and clears the whole active-set array, so a redundant pipeline bind costs a five-call state re-emit plus a full re-activation of every set. **Verified**, and it is one of two places a draft asserted the incumbent already had the guard | B, A's claim corrected |
| M-R9 | Recording | A pipeline switch invalidates a recorded slot only where the incoming program's INDEX TABLE maps that slot's elements to different indices than the outgoing one did. Metal's argument tables are absolute and per encoder, so a bound resource survives a pipeline switch. Content-deduplicating the per-program index table makes the comparison a handle compare, so two pipelines sharing a table invalidate nothing. This is the Metal occupant of R5's clause 5 and V-R6, existing for a third reason again (absolute index arithmetic, not register numbering and not binding validity) | Judge, B's shape over A's index source |
| M-A1 | Passes | `MTLRenderPassDescriptor` per pass with NATIVE `loadAction` and `storeAction`, and the begin DEFERRED to the first draw so a clear recorded after `SetFramebuffer` folds into `loadAction = Clear`. On Vulkan that was an adaptation of a general API. Here it is the API's own model | Both, converged |
| M-A2 | Passes | **PER-ATTACHMENT clears. The incumbent's `colorAttachments[0]` collapse is a DEFECT, it is REACHED by shipped engine code, and it is not reproduced.** `KhaozEngine.Render3D/Rendering/ModelRenderer.BeginModelPass` clears three attachments of `ModelFB` and carries a comment describing the collapse. Kill switch `KE_METAL_CLEAR=attachment0` for the A/B, removed at gate 1 | B, A's premise refuted |
| M-A3 | Passes | The clear-only case is reproduced DELIBERATELY: framebuffer plus clear plus `End` with no draw must still clear. The incumbent forces it at two sites (`SetFramebufferCore` and `End`) and a golden depends on it | Both, converged |
| M-A4 | Passes | `storeAction` is explicit per attachment. Store is the default. A pass owner may declare dead colour, depth or stencil contents through `GpuAttachmentStoreActions`, mapped to `DontCare`. Only unread contents may be discarded (2.5) | Both, A's magnitude |
| M-A5 | Passes | Any command illegal inside a render encoder (dispatch, blit, copy, mip generation, resolve) ENDS the encoder first. One invariant, one helper, one device-free test. On Vulkan that was a chosen discipline and here it is the API's rule | Both, converged |
| M-A6 | Viewport | `SetFramebuffer` emits the full viewport and the full scissor ON A FRAMEBUFFER CHANGE ONLY, reproducing W6's identity guard exactly, and the scissor flush stays gated on the bound pipeline's `ScissorTestEnabled` the way the incumbent gates it, because that is the seam's own rasterizer state and D3D11 honours it too. `ClipSpaceYInverted` is false with no viewport trick at all | Both, converged |
| M-A7 | Viewport | The plural `setViewports:count:` and `setScissorRects:count:` forms are used unconditionally rather than behind the incumbent's `macOS_GPUFamily1_v3` feature-set test, at a count of 1, because the seam has no multi-viewport concept. One code path and no deprecated-enum read on the hot path | B |
| M-B1 | Binding | **AUTHORED AT `18.0.0` (2026-08-23, #693): the engine STATES each resource's MSL index through `spvc_compiler_msl_add_resource_binding` and BUILDS the table from that scheme, so the parse and the id join below are DELETED. See the addendum at the head of 12.2.** The ruling as it stood: **THE BINDING TABLE IS READ OFF THE EMITTED MSL, per program and per stage, and NOT counted on the CPU.** At shader-set creation the backend parses each stage's entry-point signature for its `[[buffer(n)]]`, `[[texture(n)]]` and `[[sampler(n)]]` attributes and its entry-point NAME. Resource-set activation binds through that table. Owning the numbering by pinning it into the emission is the better design and is NOT AVAILABLE: section 2.2 establishes that `libveldrid-spirv` exports no entry point that can pin a resource index. **ROW 1's SPIKE REFUTED THE NAME JOIN THIS RULING RESTS ON** (2.2a), and **2.2b RE-ADJUDICATES THE ROW ON THE SPIKE'S SECOND MEASUREMENT: the join is keyed on the SPIR-V ID, not on the name**, read out of each stage's own module through its `DescriptorSet` and `Binding` decorations, which survive the debug-info stripping that removes the names. 159 of 159 arguments resolve, with zero disagreements against the incumbent's arithmetic over the shipped set. The ruling's SHAPE is unchanged (the table is read off the emission, per program and per stage) and its KEY is what moved. #586's fallback is not taken and that issue is closed | A, B's route refuted on a fact, A's key refuted by measurement, then the ruling restored on a second key by measurement (2.2b) |
| M-B2 | Binding | **Vertex STREAM buffers are pinned at the TOP of the buffer space (30 downward), not at `NonVertexBufferCount + i`.** `ResourceBindingModel.Improved`'s arithmetic assumes the CPU knows where the resource buffers landed, which is exactly the assumption M-B1 removes, so reproducing it would be unsound. Top-pinning cannot collide with any MSL index growing from 0, is invisible to the emitted MSL and therefore to every golden, and a pipeline declaring more than 31 combined bindings on one stage throws at creation with a named exception. **This row's argument depends on M-B1's table being the authority, so the fallback would have voided it and nobody re-adjudicated it at the time. 2.2b restores the row rather than changing it**, and its no-collision assertion is checkable in the form 8.3 states it | Judge, B's scheme forced by A's M-B1, restored by 2.2b |
| M-B3 | Binding | `ResourceBindingModel` leaves the engine's vocabulary entirely. Its only reader in the vendored fork is the Metal backend, it exists to manage a collision M-B2 removes, and nothing in `KhaozEngine.Gpu.Metal` names the concept | Both, converged |
| M-B4 | Binding | The one-uniform-buffer-per-pipeline shader invariant **STAYS IN FORCE**, and this phase does not lift it, weaken it, or ship a shader change on the strength of a hypothesis about it. What this phase adds is a MEASUREMENT (MM6) whose result is recorded either way, and a named seat from which a later change could lift it. Section 2.3 | Judge, B's discipline, A's over-claim rejected |
| M-B5 | Binding | The "sample all textures up front in binding order" shader discipline STAYS, and so do S5's holed-signature sinks, because the Veldrid Metal and Veldrid D3D11 legs ship alongside until the closing act. Both are written down because a Metal seat is exactly where each looks pointless | Both, converged |
| M-B6 | Binding | NO argument buffers, NO `MTLHeap`, NO indirect command buffers, NO bindless, NO tile shading, and NO `setBytes` as the uniform path. Section 8.4 argues each decline against the idiomatic grain and names the trigger that reopens it | Both, converged |
| M-M1 | Memory | NO allocator and NO `MTLHeap`. Metal owns device memory, `newBufferWithLength:options:` IS the allocation, and a heap's resources are hazard-UNTRACKED by default, which would trade away the automatic tracking this design rests on for a suballocator the workload has no use for. V-M1 through V-M4 have no analogue | Both, converged |
| M-M2 | Memory | Every buffer is `MTLStorageModeShared`, reproducing the incumbent, so on unified memory every buffer is directly CPU-writable with no staging path. Textures are `Private` and staging textures are a `Shared` buffer. `StorageModeManaged` with `didModifyRange:` for a discrete Intel Mac, and `Private` plus a blit for load-time static buffers, are follow-ups with named triggers | Both, converged |
| M-M3 | Uniforms | Every `UniformBuffer`-usage buffer is ONE `MTLBuffer` of `stride * FramesInFlight` in Shared memory, persistently CPU-visible through `contents()`, where `stride = align(size, 256)`. The device's own minimum is READ and ASSERTED at or below 256 by M-N4's probe. The incumbent reports 16 on macOS (`GetUniformBufferMinOffsetAlignmentCore`), and flooring at 256 is what makes one number govern all three rings. `FramesInFlight = 3` | Both, converged |
| M-M4 | Uniforms | The bind-time base rides `setVertexBufferOffset:` / `setFragmentBufferOffset:` (M-R7). There is no descriptor range to overrun and no 16-constant count to round, so V-M6's VUID invariant and D3D11's constant-count invariant both collapse to `frameBase + rangeOffset + callerDynamicOffset + size <= (frame + 1) * stride`, asserted device-free over every shipped set shape | B |
| M-M5 | Uniforms | #484's every-segment off-timeline rule is adopted WHOLESALE and unmodified, including the pending-patch queue and the never-wait property. It cost a consumer defect to learn once and this is its third implementation | Both, converged |
| M-M6 | Uniforms | U3's two creation-time invariants adopted VERBATIM: only `UniformBuffer` usage is ring-backed, and a ring-backed buffer that also declares a structured binding throws at CREATION as a documented **backend-divergent creation failure**, recorded in the package README rather than discovered by a consumer | Both, converged |
| M-M7 | Uniforms | **The ring is a CORRECTNESS change here and not only a cost change.** `MTLGraphicsDevice.UpdateBufferCore` is an ungated `memcpy` into `contents()` of a buffer a submitted command buffer may be reading, with no fence, no frame index and no diagnostic. Metal renames nothing under a write, so that is a plain data race, and the ring's completion gate is what closes it | Both, converged |
| M-M8 | Uploads | Record-time bulk payloads (vertex, index, texture) take a per-list Shared STAGING ARENA, sub-allocated and recycled at slot retirement, and one blit copy. The incumbent allocates a whole `MTLBuffer` per call and releases it immediately, and its own TODO says the buffers should be pooled | Both, converged |
| M-M9 | Uploads | Texture CREATION issues no command buffer, so V-M10 has no occupant. Device-level `UpdateTexture` on a NON-staging texture does create a command list and a whole queue submit today, and that moves onto a device-owned setup command buffer under a short setup lock, flushed lazily at the next submit OR at any device-level read | B |
| M-M10 | Views | Every texture view a resource set can name is created at RESOURCE creation from the declared usage bits, following the incumbent's rule that a view object exists only when the description narrows the target. NO view factory is reachable from the recording type, asserted by an architecture test over the type graph, so a draw-time view is a compile error | Both, converged |
| M-F1 | Timeline | ONE device-wide `MTLSharedEvent` as the monotonic timeline. Every submit encodes `encodeSignalEvent:value:` with the next value before committing, `IGpuFence` holds a target, and `Signaled` is a non-blocking `signaledValue >= target` read. That is the same primitive the other two backends have, which is what makes M-P4's fifth extraction possible | B |
| M-F2 | Timeline | **The completion HANDLER survives, and its only job is M-G4's error latch.** A shared event replaces the fence dictionary, the `ManualResetEvent` per fence, the lock inside a driver callback and the AOT static-callback path, but it does NOT remove the need to read `MTLCommandBuffer.status` and `.error` at completion, which M-G4 requires. The handler therefore carries no ordering responsibility at all, which is the answer to the observation that completion callbacks arrive on an arbitrary internal thread in no guaranteed order | Judge, against both |
| M-F3 | Timeline | The block is `[UnmanagedCallersOnly]`, with no delegate, no `Marshal.GetFunctionPointerForDelegate` and no process-global dictionary. If row 1's spike finds the block layout does not work that way, the named fallback is the incumbent's delegate-and-dictionary shape, and the design loses AOT-cleanliness on the completion path and says so. **Row 1's spike RAN it: a global block literal with an `[UnmanagedCallersOnly]` invoke fires on a real command buffer, so the fallback is not needed** | A |
| M-F4 | Timeline | The monotonicity makes the seam's documented fence ordering a THEOREM rather than a convention, which is V-F2's argument reaching the same conclusion because it is the same primitive under a different name. `SupportsCompletionFences = true` is PARITY, which `VeldridMap` already reports for Metal, so nobody should look for phase 2's C5 win here | Both, converged |
| M-F5 | Timeline | `WaitForIdle` is `waitUntilSignaledValue:timeoutMS:` on the last submitted value, counted into the existing `DrainCount` and `DrainMs`. Not `waitUntilCompleted` on a retained last command buffer, which is what the incumbent does and which needs the buffer kept alive under a lock to be read. There is no C6-style bet: the incumbent's drain is already real | B |
| M-H1 | Hazards | **AUTOMATIC HAZARD TRACKING IS KEPT.** Every resource is allocated tracked, which is Metal's default and the incumbent's configuration. Untracked resources plus explicit `MTLFence` and `memoryBarrierWithScope` are DECLINED, and so is every route that would import untracked resources through a side door (`MTLHeap` is the one that matters) | Both, converged |
| M-H2 | Hazards | **The decline is CONDITIONAL and the condition is the inverse of V-M1's.** V-M1 declined VMA on the condition that a synchronisation validator EXISTS to catch what it gives up. Metal has no synchronisation validator: `MTL_DEBUG_LAYER` is API validation and `MTL_SHADER_VALIDATION` is in-shader bounds checking, and neither tracks read-after-write hazards across encoders. So an untracked backend would carry that hazard class with no detector anywhere in the net, on the ONE leg whose real hardware really reorders. Reopened by a named instrument existing, not by a preference | A, condition sharpened |
| M-H3 | Hazards | **NO barrier tracker, NO layout tracker, NO resting layouts, NO transition table, NO retire list.** V-F6 through V-F9 and C1's SRV-versus-UAV auto-unbind all have no occupant, which #531 predicted by name. Stated as decisions so a reader does not go looking for a tracker and conclude it was forgotten. An `MTLCommandBuffer` retains every resource it references until completion, which is what makes mid-flight release safe, and `commandBufferWithUnretainedReferences` is never used, so a future reader reaching for it has to bring a retire list with it | Both, converged |
| M-H4 | Hazards | Seam rule 1 needs no code (the encoder boundary is the dependency, which the seam's own comment already names for Metal). Seam rule 2 is honoured AS WRITTEN with no seam member added, and this backend additionally satisfies it natively through the serial dispatch type. **That makes three of three engine-owned backends able to answer yes, which is #461's quorum.** Evidence, not a contract change | Both, converged |
| M-W1 | Swapchain | `CAMetalLayer` configuration reproduced from the incumbent field for field, because it is visible only to a human: the layer adopt-or-create dance on the host view, `device`, `pixelFormat` from the sRGB request, `framebufferOnly = true`, and `drawableSize`. W1's lesson binds hardest where nothing in CI runs, and the Metal golden suite is headless. (**Corrected after gate 5**: `drawableSize` is the one field that is NOT reproduced. The incumbent's three source arms disagree with each other about points versus pixels, so field-for-field parity had no single field to reproduce, and the arm that multiplies by the backing scale is the right one. See the fifth addendum in 11.1 and [#605](https://github.com/APKiwiOrg/KhaozEngine/issues/605).) | Both, converged |
| M-W2 | Swapchain | **`displaySyncEnabled` is set UNCONDITIONALLY.** The incumbent's `MTLSwapchain.SetSyncToVerticalBlank` writes it only when `MetalFeatures.MaxFeatureSet` equals one of three values of an enum deprecated since macOS 10.15, so on a machine outside that set a vsync toggle silently does nothing. Reproducing a fragility whose failure is silent is not parity | B |
| M-W3 | Swapchain | **The two frame-cap sites route through `IsMetal()` and their arm is decided by MEASUREMENT at gate 5, not by assumption.** `FrameCap.Resolve` and `DisplaySettings.RequiresFrameCapWarning` both apply a software cap only on Metal plus vsync, and both carry a comment saying the equality is deliberate because the question is whether the backend's present throttles the CPU. M-W2 plus `maximumDrawableCount` may change that answer for the native backend. Defaulting into the Metal arm preserves today's behaviour in both directions, and gate 5 reads which arm is right. (**MEASURED AND RESOLVED at gate 5, 2026-08-11: the native present DOES throttle, so the arm FLIPPED for `MetalNative` and STAYED for the incumbent.** Three legs, and it takes all three: the gate-4 native capture (uncapped, vsync on, 8000 frames, build `17.35.0+a6f31ab0`) read `AcquireWaitCount` at exactly 1.000 per frame and `AcquireWaitMs` at 15.175 ms against a 16.669 ms median frame, steady across the capture, so 91 percent of every frame is blocked in the drawable acquire. The human pass on a display pinned to 120 Hz then sat at 120 fps with vsync on, which is the leg the 60 Hz capture could not supply. And F7 toggling vsync OFF mid-session jumped to 700 to 800+ fps with visible tearing, which is what rules out any other bottleneck as the source of the pacing and confirms `displaySyncEnabled=false` really free-runs. Both sites are an equality against `GpuBackendKind.Metal` again, and `IsMetal()` is left with no reader, recorded at the predicate rather than removed) | Judge, against both |
| M-W4 | Swapchain | `nextDrawable` is taken AT THE PRESENT BOUNDARY for the next frame, keeping the incumbent's timing, which is the good half of it. It BLOCKS and Metal offers no semaphore alternative, so the stall is not removable and is instead MEASURED into `AcquireWaitCount` and `AcquireWaitMs`, the pair phase 3 already appended to `GpuDeviceCounters`. `maximumDrawableCount` is set to `FramesInFlight`. No seam addition at all | Both, converged |
| M-W5 | Swapchain | A nil drawable binds a device-owned ORPHAN TARGET, records and submits normally, and skips only its present, counting into `FramesBegun`. The incumbent's `MTLSwapchainFramebuffer.IsRenderable` goes false and `PreDrawCommand` returns false for every draw, so a whole frame's recording is built and thrown away with nothing logged and nothing counted | Both, converged |
| M-W6 | Swapchain | `presentDrawable:` stays on its OWN command buffer, exactly as the incumbent does it. **This is a place where the reuse prior wins**, and 2.11 argues it: the seam's `Present()` is a separate call from `Submit()`, the win is one cheap object per frame, and the alternative inherits the Vulkan design's own named limitation into the one area with zero automated coverage | Both, converged |
| M-W7 | Swapchain | `IGpuFramebuffer` wrapper identity is STABLE across resize BY CONSTRUCTION, because the colour attachment is the drawable's texture resolved at descriptor-build time. Resize queues and applies at the present boundary on the submit thread after a drain, where the boundary provably owns the queue. Metal needs no swapchain recreation, only a `drawableSize` write and a depth rebuild, so the seam's existing no-recreate wording already describes it | Both, converged |
| M-W8 | Threading | No frame-long lock. Recording is lock-free and per list. One `_submitLock` covers commit, present and the resize apply, with two short locks beside it (the setup command buffer's and the ring's), taken in that order and never the reverse. Creation is otherwise free-threaded. `GpuDeviceContext._lifecycleGate` is unchanged | Both, converged |
| M-S1 | Shaders | GLSL 450 stays the single source. `SpirvCrossCompile`'s BACK end grows `VertexFragmentToMsl` and `ComputeToMsl` beside the HLSL pair, which is exactly the split V-S3 paid for, and the front end is untouched. The signatures stay Veldrid-free and the architecture test gains its third arm | Both, converged |
| M-S2 | Shaders | **#462 is NOT taken in this phase, in either target.** A shim over `libveldrid-spirv` cannot pin an MSL resource index, because the library exports exactly `CompileGlslToSpirv`, `CrossCompile` and `FreeResult` and none of them carries a binding table (2.2). So the MSL target runs through the managed `Veldrid.SPIRV` call under an `MslCrossCompilePin`, exactly as the HLSL target does, and `Veldrid.SPIRV` stays in the graph until the closing act | Judge, against B on a verified fact |
| M-S3 | Shaders | `MslCrossCompilePin` beside `HlslCrossCompilePin`, values stated as constants with their citation and an `Identity` derived FROM them, plus a per-program byte-equality DRIFT test AND `MetalMslIncumbentParityTests`, which asserts on every leg that the two independently maintained option sets still emit the same bytes. Byte-identical MSL is what licenses "no rebake", and the drift test alone does not establish it: a wrong emission baked once passes forever | A |
| M-S4 | Shaders | The one-off in-process MSL parity measurement against the incumbent's own path is TAKEN AND RECORDED in this document before the first golden run. The incumbent hands GLSL to `CreateFromSpirv` with `new CrossCompileOptions()`, so `MslCrossCompilePin` must state the library defaults or the measurement fails and the pin is what moves | A |
| M-S5 | Shaders | The entry-point NAME is read out of the emitted MSL rather than assumed, because SPIRV-Cross renames `main` and the incumbent looks a function up by a name Veldrid supplies from a layer this backend does not have. It is the same parse M-B1 already runs | A |
| M-S6 | Shaders | `MTLCompileOptions` are PINNED in the same constant family, including `fastMathEnabled` and `languageVersion`, both MEASURED on `macos-26` by row 1 so the pin is a no-op on the day it lands. The incumbent passes a default-constructed options object, so the committed metal goldens were baked under whatever the OS default was. Fast math moves floating-point results and the language version drifts with the runner image, which is the class of hazard `macos-26` is already pinned by number for. **Measured: `languageVersion` is `3.2` and `fastMathEnabled` is on, so both pins are no-ops (12.4)** | B |
| M-S7 | Shaders | A `.metallib` disk cache through `newLibraryWithData:`, keyed on the pin identity, the SPIR-V hash, the device's registry identity and the engine version, header-validated and best-effort so any read or write failure is a silent discard. `MTLBinaryArchive` is DECLINED for v1 as a second, newer mechanism for the same win, when the compile time is in the library | B |
| M-C1 | Compute | Compute and graphics bindings tracked separately with separate dirty arrays and separate bound-pipeline slots, as the seam requires. `SetComputePipeline` and `Dispatch` end any open render encoder first. The compute encoder is created with the default SERIAL dispatch type, which is what makes M-H4 true, and `SpirvLocalSize`'s hand-parse is unchanged | Both, converged |
| M-C2 | Compute | Storage buffers are plain buffers at a `[[buffer(n)]]` index. C2's RAW byte-address forcing was an HLSL artefact with no Metal analogue, and neither does D3D11's SRV-versus-UAV auto-unbind | Both, converged |
| M-C3 | MSAA | `MaxMsaaSampleCount` is READ OFF the incumbent's own `GetSampleCountLimit` and reproduced, INCLUDING the fact that it ignores both of its arguments, and **the reproduction is recorded as CORRECT rather than as a bug carried for parity**: `supportsTextureSampleCount:` is Metal's only sample-count query and it takes no format. A native backend that "improved" it by asking per format would be inventing a question the API cannot answer | B, A's follow-up refused |
| M-C4 | MSAA | The two-argument `ResolveTexture(src, dst)` is an empty render encoder with `loadAction = Load` and `storeAction = MultisampleResolve`, reproducing the incumbent INCLUDING its documented discard of the source. The divergence from `ResolveSubresource` and `vkCmdResolveImage` is documented in the package README. Explicit `preserveSource: true` selects `StoreAndMultisampleResolve` for a source loaded again later, including the pre-water colour snapshot. The default store action remains unchanged. An out-of-range requested sample count THROWS at texture creation rather than silently falling to 1, which is C4's departure for C4's reason | Both, B's README task |
| M-C5 | Staging | Staging textures are `MTLBuffer`-backed with the incumbent's SOFTWARE subresource layout reproduced byte for byte, plus a device-free table test against a checked-in table taken from the incumbent's own arithmetic. Every golden reads back through `Map` and `MappedData.RowPitch`, so a different arithmetic garbles all 36 at once | Both, converged |
| M-C6 | Staging | `Map(staging, Read)` WAITS on the timeline before returning the pointer, counted as a drain. The incumbent's `MapCore` returns `contents()` with no wait, which is correct today only because every engine caller drains first, so the seam's guarantee currently rests on a convention rather than on the backend | Both, converged |
| M-G1 | Capabilities | Field-by-field parity with the incumbent and ZERO permitted differences, plus the reflection-completeness check that the comparison covers every member of `GpuCapabilities`. The incumbent Metal backend has no capability defect to correct, which is why the bar is phase 3's rather than phase 2's | Both, converged |
| M-G2 | Diagnostics | `KE_METAL_DEVICE` per M-N1. `softwareAdapter` is ALWAYS false, because Apple ships no software Metal rasterizer, and CI pins NOTHING. Both Windows legs pin an adapter and both Linux legs pin a device because each guards against an accident, and a hosted `macos-26` runner has one device and no accident available. The integrity hole those pins close is closed here by the workflow pinning `macos-26` by number | Both, converged |
| M-G3 | Diagnostics | `KE_METAL_VALIDATION=0|1|shaders` maps onto the process-level `MTL_DEBUG_LAYER` and `MTL_SHADER_VALIDATION` variables the Metal runtime reads at device creation, plus a log line recording which tier was armed and a WARN when the variable was set after the runtime had already read it. **Whether in-process environment mutation reaches the framework is a ROW-1 SPIKE, not an assertion**, and if it does not, the answer is a job-level variable in CI and a documented prefix locally. **Measured, with a control: it does NOT, so the job-level answer is the one row 4 takes (3.1)** | Both, B's spike |
| M-G4 | Diagnostics | Every command buffer's `status` and `error` are read at completion, in EVERY configuration, and an error LATCHES the `MTLCommandBufferError` code and the localized description AT THE FAULT SITE, flips the liveness token, and surfaces through the existing `deviceLossReason` header field. The incumbent reads `status` in exactly one place (`WaitForIdleCore`, to decide whether to wait) and never reads `error`, so a Metal device loss is invisible to the engine and to telemetry today. Closes #427 for the Metal leg | Both, converged |
| M-G5 | Diagnostics | `MetalFrameCapture` stops reaching Veldrid's PRIVATE `_commandQueue` field by reflection and takes the native backend's queue pointer directly. The reflection version stays for the Veldrid Metal leg for as long as that leg ships | Both, converged |
| M-G6 | Counters | `GpuDeviceCounters` is populated in full with NO seam addition. The acquire-wait pair phase 3 appended is exactly what `nextDrawable`'s block needs, and `BackpressureStallCount` counts the ring acquire alone here, so its doc comment gains a sentence saying the second meaning is Vulkan's rather than universal. **No encoder-boundary counter is added to the seam**: it is the number MM1 is really about and it lives in the budget test as a frozen marginal | Both, A's refusal |
| M-F6 | Liveness | The `DeviceLiveness` latch reproduced exactly (X3, V-F10), with a full timeline drain BEFORE teardown, which the incumbent already does. That is about the ENGINE's teardown order rather than about Objective-C refcounting, so M-H3's absence of a retire list does not touch it | Both, converged |
| M-T1 | Tests | The 36 committed `metal` goldens run unmodified against the native backend on the same hosted `macos-26` device at the existing 0.06 absolute per-channel tolerance. No rebake | Both, converged |
| M-T2 | Tests | A device-free native-call budget test through a narrow `IMetalEncoderSink`, generic-constrained to a struct, covering the call classes that scale with draw count on THIS API: argument-table writes (the array setters and the offset setters), draws and dispatches, and **ENCODER BOUNDARIES**. The third is the Metal-specific class and neither predecessor has it | Both, converged |
| M-T3 | Tests | The MSL index-table test is device-free, runs on every `dotnet test`, and is taken BEFORE the first golden run: parse every emitted entry point across every shipped program, pair it against the pipeline's layout array and each layout's element array, and assert every element resolves to exactly one index in exactly the spaces its declared stages need. Plus M-B2's no-collision assertion. This is S2's and V-S8's test arriving through a third door. **#586 demoted it to a DETECTOR and 2.2b restores it as an assertion, in a stronger form than this row specifies**: resolution, bijection per stage, kind agreement with the index space, and no decorated `(set, binding)` outside the declared layout array, plus a standing comparison against the incumbent's arithmetic for the rollout window | Both, converged, demoted by 2.2a's fallback and restored by 2.2b |
| M-T4 | Tests | `NativeVsVeldridMetalCapabilityParityTests`, both structs in one process on the Metal leg, zero permitted differences | Both, converged |
| M-T5 | Tests | The shared uniform-ring semantic tests gain a THIRD adapter in `KhaozEngine.TestSupport.Gpu`, covering section 9.4's seven shared rows, and the Metal ring must pass them before it renders a golden | Both, converged |
| M-T6 | Tests | A `metal-native` matrix leg on hosted `macos-26`, running the FULL suite on every trigger, matching the incumbent Metal leg's `fullSuite: always` tier exactly, guest in the `metal` family, sitting bake dispatches out, with `KE_METAL_REQUIRED=1` so a row that needs a native device fails rather than going dormant. **This is the strongest regression net in the program** and it changes what the design can lean on | Both, A's required flag |
| M-T7 | Tests | Validation is a CI GATE in two tiers: `MTL_DEBUG_LAYER=1` on EVERY native-leg run, because it is an environment variable with no install and no measurable cost at this scale, and `MTL_SHADER_VALIDATION=1` on the scheduled run. Neither is a synchronisation validator and section 16 says so | A |
| M-RO1 | Rollout | Five gates, all green before any default flip (section 17) | Both, converged |
| M-RO2 | Rollout | `Metal` through Veldrid stays selectable by token until the program's CLOSING ACT. It is the kill switch for every structural decision here, which is why most bets carry no switch of their own | B's bound on "indefinitely" |
| M-RO3 | Rollout | **The three incumbent legs retire TOGETHER**, in a closing act after all three native backends have passed their own gate 4, because three separate "indefinitely" sentences otherwise mean Veldrid never leaves and #420's endpoint is unreachable by construction. It is its own release with its own risk budget and it is NOT a gate of this phase | B, A's sizing |
| M-RO4 | Rollout | Every kill switch carries a decision deadline and V-RO4's sort decides what the deadline means. This design ships exactly TWO switches, both branches inside one implementation, and no switch anywhere keeps a second implementation alive. The MSL emission question is decided at a row-1 spike rather than carried by a switch | B |
| M-RO5 | Rollout | **The flip changes the macOS default, which is the fleet's DEVELOPMENT platform**, not a player population. That is a smaller population than phase 2's Windows flip and a more consequential one per person, and it is a reason to hold gate 5 strictly rather than to relax anything. The headless default stays on Veldrid until gate 4 | Both, converged |
| M-RO6 | Rollout | **`SlathRepro` is NOT a gate, because it does not exist.** Both drafts made it one. It was deleted in `9.0.0` as a stale one-commit Metal bone-buffer repro whose fix had long shipped. Gate 5's windowed pass carries the windowed-only defect class as an explicit checklist instead, and rebuilding a windowed repro harness is a follow-up rather than a silent prerequisite | Judge, against both |

---

## 2. The contested adjudications

Eleven things were genuinely contested, and one had to be established before any of them could be decided.
That one comes first, because it is a correction to the evidence base both drafts argued from and it moves
three of the arguments below.

### 2.1 The incumbent, established

Both drafts checked the incumbent before deciding anything, and both were right about most of it. What
follows is the merged picture with every claim re-verified in the sources, plus the two places a draft's
factual claim did not survive.

**The incumbent is `4.9.103`, and its `src/Veldrid/MTL/` tree is stock upstream `v4.9.0`.**
`Directory.Packages.props` pins `Veldrid 4.9.103`, served from the vendored nupkg.
`git diff v4.9.0 v4.9.103 -- src/Veldrid/MTL/ src/Veldrid.MetalBindings/` produces zero lines, and
`git diff v4.9.103 master -- src/Veldrid/MTL/` also produces zero lines, so reading the backend on a `master`
checkout is safe. Phase 3 had to make exactly this check and one of its drafts got it wrong, so it is made
here rather than assumed. `src/Veldrid.MetalBindings/` is NOT identical to master: three files differ, and two
of them are enum widths (`MTLResourceOptions` and `MTLStorageMode` are `: uint` on the shipped package and
were widened to `: ulong` upstream). The real Metal types are `NSUInteger`, which is 64-bit on every Mac in
the fleet, so the shipped bindings answer an ABI question by luck rather than by construction. That is a
small, concrete, checkable instance of the general reason to own the interop layer, and it is worth more than
the general argument because it is a fact rather than a worry.

**The MRT clear loop writes attachment 0 for every attachment, and SHIPPED ENGINE CODE REACHES IT.**
`MTLCommandList.BeginCurrentRenderPass` iterates the pending clear array and, inside the loop, takes
`rpDesc.colorAttachments[0]` rather than `colorAttachments[i]`. `KhaozEngine.Render3D`'s `RenderResources`
creates `ModelFB` with THREE colour targets, and `ModelRenderer.BeginModelPass` clears all three, carrying the
comment "Metal MRT clear collapses to one value across attachments" above a clear of all three. So on
Metal today attachment 0 receives the same clear value three times and attachments 1 and 2 receive NO clear at
all, keeping the `loadAction = Load` that `MTLFramebuffer.CreateRenderPassDescriptor` set. **The reuse-first
draft's claim that no shipped scene clears a second colour attachment is false**, and the consequence runs
through its whole ruling on this area: it classified the fix as invisible to every golden, which it is not.
Section 2.4 re-decides it.

**A record-time `UpdateBuffer` allocates a buffer, splits the encoder, and wipes every piece of encoder
state.** `MTLCommandList.UpdateBufferCore` creates a whole new `Staging` `DeviceBuffer` per call (its own TODO
says to cache them), memcpys into it, calls `EnsureBlitEncoder`, which calls `EnsureNoRenderPass`, which ends
the render encoder, then blits, then disposes the staging buffer. `EndCurrentRenderPass` sets
`_graphicsPipelineChanged`, clears the entire `_graphicsResourceSetsActive` array, and marks the viewport and
the scissor dirty, so the next draw re-emits the pipeline state (five calls plus three more when the
framebuffer has depth), re-activates every resource set element by element, and re-emits the viewport and the
scissor. **The cost of one record-time uniform write on Metal is therefore an allocation, an encoder split, a
blit, a release, and a full graphics state re-activation.** On a tile-based deferred GPU, which is every Apple
Silicon Mac and therefore the hosted runner and the fleet's own machines, the encoder split additionally
resolves tile memory out to device memory and the next begin loads it back, unconditionally, because
`CreateRenderPassDescriptor` sets `loadAction = Load` on every attachment. That is a third distinct mechanism
for the same defect class across three backends (CPU stalls on D3D11, render-pass splits plus a global barrier
on Vulkan, encoder splits plus state wipes here), and the convergence is the argument that the ring is a
property of the seam's usage rather than of any one API. The per-frame COUNT on the #410 scene was unmeasured
when this was written, and MM1 measured it on 2026-08-31: **ten record-time uploads for a frame issuing 909
indexed draws**, a per-pass count and not a per-draw one, so what this paragraph prices is ten of these a
frame on the incumbent rather than a thousand. Section 17's gate 4 notes carry the full reading.

**Device-level `UpdateBuffer` is an ungated memcpy into memory the GPU may be reading.**
`MTLGraphicsDevice.UpdateBufferCore` takes `DeviceBuffer.contents()` and copies straight into it. Every
`MTLBuffer` the incumbent creates is `MTLStorageModeShared` (the constructor passes options `0`), so that
pointer is CPU-visible and GPU-visible at once with no synchronisation of any kind. There is no fence, no
frame index and no wait. D3D11's `MAP_WRITE_DISCARD` gives the driver licence to rename a buffer under a write
and Metal renames nothing, so this is a plain data race in shipped code. It has never produced a reported
defect, which is a fact about the engine's call sites rather than about the code.

**Resource activation is one native call per element per stage.** `ActivateGraphicsResourceSet` walks the
set's resources and calls `setVertexBuffer` / `setFragmentBuffer` / `setVertexTexture` / `setFragmentTexture`
/ `setVertexSamplerState` / `setFragmentSamplerState` one at a time, and `GetBufferBase`, `GetTextureBase` and
`GetSamplerBase` each re-walk the preceding layouts on every single bind. That is the #418 fan-out defect on a
second API. Metal has array setters for all six, and the fork's `MTLRenderCommandEncoder` binding does not
declare a single one of them.

**A redundant pipeline bind costs a full re-activation, and the incumbent has NO identity guard.**
`SetPipelineCore` calls `Util.ClearArray` on the active-set array and sets the changed flag every time,
including for the pipeline already bound. **The reuse-first draft asserted the incumbent had an identity guard
and that reproducing it was the ruling.** It does not, and M-R8 adds one.

**Ending a render encoder does not invalidate the vertex-stream binds, and a second defect hides it.**
`EndCurrentRenderPass` clears `_graphicsResourceSetsActive` and does NOT clear `_vertexBuffersActive`. Vertex
buffer bindings are encoder state on Metal, so on the face of it every render-pass restart leaves the next
draw reading garbage. It does not, because `PreDrawCommand`'s vertex-buffer loop issues `setVertexBuffer` when
the flag is false and never sets it to true, unlike the resource-set loop directly above it, which does. So
the flag is permanently false, every stream is re-bound on every draw, and the missing invalidation can never
be observed. Two consequences, both decisions rather than trivia. The incumbent pays one `setVertexBuffer` per
stream per draw unconditionally, which belongs in the budget test's marginals as a number to beat rather than
match. And a native backend that ports the redundancy tracking without porting the invalidation ships a
corruption no golden would catch, because the goldens do not restart a render pass mid-scene. This is the
reuse-first draft's best finding and it is verified.

**Fences are real and their machinery is not.** `MTLFence` is a `ManualResetEvent` set from
`OnCommandBufferCompleted`, registered on every submitted command buffer through a hand-rolled global block
literal built with `Marshal.AllocHGlobal` and `Marshal.GetFunctionPointerForDelegate`, with a
`_NSConcreteGlobalBlock` isa loaded out of `libSystem.dylib` by name, a lock plus a dictionary lookup inside a
driver-owned completion thread, and a second static AOT path keyed on a process-global dictionary.
`VeldridMap.SupportsCompletionFences` correctly reports true for Metal, so this is a real completion fence
with a large amount of machinery behind it. `MTLSharedEvent` appears nowhere in the bindings.

**`GetSampleCountLimit` ignores both of its arguments, and that is CORRECT.** It walks
`_supportedSampleCounts` from the top and returns the first supported count, never reading either parameter,
and `_supportedSampleCounts` is filled at device creation from `supportsTextureSampleCount:`, which is
format-blind. That looks like a bug and is not one: `supportsTextureSampleCount:` is Metal's only sample-count
query and it takes no format. So `MaxMsaaSampleCount` on Metal is format-independent by construction, and a
native backend that "improved" it by asking per format would be inventing a question the API cannot answer.
The Metal-idiomatic draft is right and the reuse-first draft's follow-up to fix the format-blindness is
refused with that reason.

**Vsync depends on an equality test against a deprecated enum.** `MTLSwapchain.SetSyncToVerticalBlank` writes
`displaySyncEnabled` only when `MetalFeatures.MaxFeatureSet` is exactly `macOS_GPUFamily1_v3`,
`macOS_GPUFamily1_v4` or `macOS_GPUFamily2_v1`. `MTLFeatureSupport`'s constructor computes `MaxFeatureSet` by
enumerating `MTLFeatureSet` and keeping the last value that answered `supportsFeatureSet:`, which is
deprecated since macOS 10.15. `Enum.GetValues` returns numeric order, and the enum's macOS members are
10000 to 10005 while tvOS members are 30000 to 30003, so a machine that answered true for any tvOS member
would land outside the three and lose vsync silently. Section 2.9 rules on it and finds a consequence neither
draft connected.

**A frame with no drawable silently discards every draw.** `MTLSwapchainFramebuffer.IsRenderable` is
`!CurrentDrawable.IsNull`, `BeginCurrentRenderPass` returns false when the framebuffer is not renderable,
`EnsureRenderPass` propagates it, and `PreDrawCommand` returns false, so `DrawCore` and `DrawIndexedCore`
issue nothing. `MTLSwapchain.GetNextDrawable` sets `_drawable` from `CAMetalLayer.nextDrawable`, which returns
nil when the layer has none to give. The whole frame's rendering is discarded with nothing logged and nothing
counted.

**The viewport flush is behind a deprecated feature-set test.** `FlushViewports` picks between
`setViewports:count:` and the singular form on `IsSupported(macOS_GPUFamily1_v3)`, which is a deprecated-enum
read on the hot path to choose between two calls that do the same thing at count 1. The scissor flush is
separately gated on `_graphicsPipeline.ScissorTestEnabled`, which is the seam's own rasterizer state and stays
(M-A6).

**Present costs a command buffer, resize has no drain, and the MSL numbering is managed from the C# side.**
`SwapBuffersCore` creates a fresh `MTLCommandBuffer` purely to call `presentDrawable:` and commit it, then
calls `GetNextDrawable`. `MTLSwapchain.Resize` recreates the depth texture and takes a new drawable inline
with no drain, while in-flight frames may still be reading the texture it just released. And `MTLPipeline`
builds its `MTLVertexDescriptor` layout indices and `MTLCommandList` builds its `setVertexBuffer` bind indices
from the same `ResourceBindingModel.Improved` expression (`_nonVertexBufferCount + i`), which
`GpuDeviceContext` passes at the one windowed site and through `DefaultHeadlessOptions` at the headless one.
So `Improved` is what every shipped `metal` golden was baked under and `Default` is dead in this engine.

### 2.2 The binding-index derivation, and the route that does not exist

**This is the largest decision in the phase and the two drafts are furthest apart here.**

**What the incumbent does.** `MTLResourceLayout`'s constructor assigns each element a per-kind,
declaration-order slot within its layout, with uniform and both structured kinds SHARING one buffer counter,
both texture kinds sharing a texture counter, and samplers their own. `MTLCommandList.GetBufferBase`,
`GetTextureBase` and `GetSamplerBase` then sum the preceding layouts' counts, so a resource's Metal index is
its declaration position flattened across the pipeline's layout array, per kind.

**What the shader actually got.** Metal has no binding decorations. SPIRV-Cross assigns each resource an
index of its own, and this repository has three independently recorded production incidents saying that index
follows FIRST-REFERENCE order rather than the `set` and `binding` decorations. `7.25.0` records the model
pass's albedo sampler reading the normal texture, fixed by making the shader sample all three maps up front in
binding order. `7.51.2` records the GLSL post outline sampling Color, Depth, Normal while binding Color, Normal, Depth,
so the crease term read depth data. And the terrain splat pass, the engine's first pipeline to bind two
uniform buffers, read the frame UBO's bytes through the params UBO. The engine already SHIPS a check for the
same mechanism: `ShaderValidation.CheckMslBufferSlots` cross-compiles every compute source to MSL, parses the
`kernel void` entry point's `[[buffer(n)]]` arguments with a depth-matched parenthesis walk, and compares the
KIND ORDER against the reflected layout order, with a message that says in as many words that Metal buffer
indices are assigned in first-reference order while the resource layout is counted in binding order. It exists
because a kernel read its cascade tile size out of the spectrum buffer, got zero, and produced a NaN surface.

**So the CPU-side count has to go, and both drafts agree on that.** They disagree on which direction the
information flows.

**The Metal-idiomatic position: OWN the numbering.** Pin every element's index into the emission through
SPIRV-Cross's MSL resource-binding API, so the CPU side and the emitted MSL agree by construction rather than
by SPIRV-Cross's heuristics. Take #462 scoped to the MSL target only, seating the emission on an engine-owned
P/Invoke shim over `libveldrid-spirv`, because the pin is not expressible through the managed `Veldrid.SPIRV`
surface. That is the better design in the abstract, it is what a native backend exists to own, and it is what
would eventually make the one-UBO constraint removable.

**It is refused, and on a fact rather than on a preference.** `libveldrid-spirv` exports exactly three
non-incidental C entry points: `CompileGlslToSpirv`, `CrossCompile` and `FreeResult`. The rest of its exported
symbol table is glslang's `Sh*` surface and SPIRV-Tools' `spv*` surface, neither of which is a cross-compiler
option. `spirv_cross::CompilerMSL::add_msl_resource_binding` IS present in the binary as a C++ symbol, because
the library exports everything it statically links, and it is not reachable: calling it would mean P/Invoking
a mangled C++ member function with a C++ ABI, on an object `CrossCompile` constructs internally and never
hands back. **So a shim over `libveldrid-spirv` gets exactly what the managed wrapper already gets, because
the managed wrapper is a thin P/Invoke over those same three exports.** The Metal-idiomatic draft's central
mechanism does not exist at the seat it names it at.

Owning the numbering therefore means linking SPIRV-Cross directly: a new native dependency built per RID, with
its own packaging story, inside the phase that is also introducing a hand-written Objective-C interop layer and
must isolate a backend swap. That is not a scoped #462, it is a bigger change than #462 was ever costed as, and
it is not this phase's.

**The ruling: read the emitted MSL (M-B1).** At `CreateShadersFromSpirv` the backend already has the MSL text
for both stages, because it produced it. It parses each stage's entry-point signature for `[[buffer(n)]]`,
`[[texture(n)]]` and `[[sampler(n)]]`, and its entry-point name, and builds a per-stage table mapping the
declared resource to the index the compiler actually chose. Resource-set activation binds through that table.
An element with no entry for a given stage is NOT bound for that stage, which is correct by construction:
SPIRV-Cross omits an argument a stage does not reference, and binding one anyway is what an index-counting
backend does that produces the off-by-one.

Four things make this the right answer rather than a consolation.

It changes NO shader and NO emission, so M-S3's byte-equality drift test and M-S4's one-off parity measurement
can establish that the MSL this backend consumes is the MSL the incumbent consumes, which is the entire
licence for "no rebake" on the fleet's reference golden family. The Metal-idiomatic route deliberately gives
that up and has to license the goldens on the index-table test alone.

The parse ALREADY SHIPS, including the depth-matched parenthesis walk that a naive parser gets wrong because
every argument carries an attribute of its own. This promotes a shipped, incident-driven diagnostic into the
binding path rather than writing a parser.

It is checkable device-free over the whole shipped set (M-T3), on the free Linux leg, on every `dotnet test`.
The failure mode this area has is "everything compiles and every pixel is wrong", and S2 and V-S8 both
answered it with exactly this test.

And it strictly DOMINATES the incumbent. Where first-reference order happens to equal declaration order the
table is the same table. Where it does not, the incumbent is wrong and this is right.

**And the ruling goes AGAINST the reuse-first draft on its fallback.** That draft proposes joining layout
elements to emitted arguments by NAME, with a fallback to ORDINAL within each index space if the names do not
match. The ordinal fallback is unsound: within a space, ordinal position is the index, so falling back to it
asserts that the emitted order matches the layout's declaration order for that kind, which is exactly the
assumption that produced three incidents. It reproduces the incumbent's defect per space instead of across
spaces. Nor is flipping `NormalizeResourceNames` available as a lever, because the incumbent emits under the
library defaults and any pin that differs breaks the byte-equality claim in the same move.

**So the fallback is named honestly instead.** Row 1's spike compiles every shipped program to MSL in process
and checks whether the emitted argument names join to `ShaderReflection`'s element names. If they do, M-B1
lands as specified. If they do not, the fallback is to reproduce the incumbent's arithmetic exactly, known
defect included, ship M-T3 as a DETECTOR rather than as an assertion, and file the numbering fix behind a real
SPIRV-Cross binding with this section as its argument. That is a worse outcome and it is a truthful one, and
it is decided at the spike rather than carried by a shipped switch.

**The reopening trigger.** A direct SPIRV-Cross binding, whether it arrives through #462 or through the
closing act's move of the front end and the HLSL back end. At that point `add_msl_resource_binding` becomes
reachable, M-B1's parse is deleted, and the table is authored rather than read. That is the right shape and
this is the wrong phase for it.

### 2.2a The spike's answer: the join does not hold, and the fallback is taken

**Measured 2026-08-10 by row 1, over every shipped program, under the options the backend will use** (the
library defaults, which is what `HlslCrossCompilePin` pins and what the incumbent's `CreateFromSpirv` passes,
so `normalizeResourceNames` is OFF). 42 programs: 34 graphics pairs plus the compute kernels at all four
cascade resolutions.

| | |
|---|---|
| layout elements | 141 |
| elements carrying a reflected name | 58, and every one is a buffer |
| elements with an EMPTY reflected name | 83, and every one is a texture or a sampler |
| emitted entry-point arguments | 159 |
| **exact name joins** | **0** |
| joins under a suffix rule | 58, all the vertex or compute stage's buffer argument |
| arguments with no named element of any kind to join to | 91 |
| second-stage buffer arguments whose id appears nowhere in the reflection | 10 |

**It fails three independent ways, and only the second is even theoretically repairable by a smarter rule.**
Every texture and sampler element reflects with an empty name, so for the majority of the elements there is no
key to join on and no rule can invent one. Buffer elements do carry a name, but it is SPIRV-Cross's
`{blockType}_{instance}` pair (`_68_70`) while the emitted argument is named for the instance alone (`_70`).
And even that fails per STAGE: the reflection is computed once for the pair while each stage renumbers its ids
independently, so `Model`'s vertex stage emits `_70` where its fragment stage emits `_77` for the same element,
and only one of the two could ever match a single reflected name.

**The lever this section forecloses was measured too**, so the refusal rests on a number rather than only on
the argument. With `normalizeResourceNames` ON, all 141 elements get names and 107 of the 159 arguments join,
leaving 52 that do not. Two thirds of a mechanism is worse than none here, because a binding table that is
right most of the time is exactly how the three incidents above happened, and it breaks the byte-equality claim
the no-rebake licence rests on in the same move.

**So the fallback this section named is the one that applies**, and it is filed with its evidence as
[#586](https://github.com/APKiwiOrg/KhaozEngine/issues/586): reproduce the incumbent's arithmetic exactly,
known defect included, ship M-T3 as a DETECTOR rather than as an assertion, and file the numbering fix behind a
real SPIRV-Cross binding with this section as its argument. The reopening trigger above is unchanged and is now
the only route to the right answer.

**The measurement is committed as a tripwire rather than left as prose.**
`KhaozEngine.Render.Tests/Gpu/MetalMslNameJoinSpikeTests.cs` re-measures on every `dotnet test`, device-free, on
every leg. It asserts the PROPERTY rather than the census (zero exact joins, no texture or sampler element
carrying a name, and the `normalizeResourceNames` join strictly between zero and complete), so adding a shader
does not make it red while a SPIRV-Cross that starts naming resources does, which is precisely when this ruling
should be reopened. Every row of the table above is a counter in that test, including the ON case, rather than a
number in this document beside a test that checked two of them.

**Added 2026-08-10, after the above. THE JOIN WAS ONLY EVER TRIED ON ONE KEY, and the other one reaches
everything.** The refutation above stands exactly as written: names do not join, and no rule can invent a key
for the 83 elements that have none. But an argument name of `_70` is not an opaque token. It is SPIRV-Cross's
spelling of SPIR-V id 70, and the `DescriptorSet` and `Binding` decorations that give that id its meaning are
not debug information, so they survive the `SpirvFrontEndPin.Debug=false` stripping that removes the names. The
engine already hand-walks SPIR-V for exactly this kind of fact (`KhaozEngine.Gpu/Internal/SpirvLocalSize.cs`).

Measured over the same 42 programs and the same 159 arguments, under the same options:

| | |
|---|---|
| emitted entry-point arguments | 159 |
| **arguments joined by id through their decorations** | **159** |
| failure classes | none, of any size |
| arguments whose metal index differs from their binding number | 80 |
| stage/element slots, and how many the stage does not reference | 254, of which 95 |
| **arguments whose metal index differs from the INCUMBENT'S arithmetic** | **0** |
| arguments with an unreferenced SAME-KIND element ahead of them | 0 |

Each of the three failures above is absent by construction rather than by luck. A decoration is present whether
or not a name is, so the empty-name problem does not arise. An id needs no `{blockType}_{instance}` convention.
And the per-stage renumbering that killed the suffix rule is the MECHANISM here rather than the hazard, because
each stage's ids are read out of that stage's own module.

**The last two rows are the ones this section turns on, and they are the reason M-B1's re-adjudication is not
simply "take the id join".** The id join and the incumbent's arithmetic agree on all 159, so adopting it would
change no binding today. The reason is measured rather than assumed: the incumbent's per-kind counters only go
wrong when a stage skips an element of the SAME kind that precedes a referenced one, and there are zero such
arguments, even though 95 of the 254 stage/element slots are unreferenced. All 95 are cross-kind, which the
per-kind counters absorb. **That is not evidence the incumbent's arithmetic is sound. It is evidence the shipped
shaders have already been bent to avoid the shape that breaks it**, which is the same shape section 2.3 carries
as the one-UBO constraint, and which the two incidents in 2.2 were fixed by working around inside the shader.

So what this changes about the fallback is its standing, not its choice. #586 keeps the incumbent's arithmetic,
and it now rests on a measurement (zero disagreements over the shipped set, with the condition for a
disagreement counted directly and also zero) instead of on the absence of an alternative. The alternative
exists, it is complete, and the thing that makes it unnecessary today is a property of the shader set rather
than of the mechanism. `KhaozEngine.Render.Tests/Gpu/MetalMslIdJoinSpikeTests.cs` asserts both halves (renamed
`MetalMslAuthoredIndexTests.cs` at `18.0.0`, when #693 repointed it at the authored table), so the
first shipped shader to enter that shape turns the leg red naming the program, which is the moment the fallback
stops being safe and this measurement stops being a footnote. Four controls guard against the vacuity a
100 per cent result invites: the positional `layouts[set].Elements[binding]` assumption is checked rather than
assumed, the join is a bijection per stage, 80 of 159 indices differ from their binding so it is not trivially a
per-set count, and the partial-stage case is exercised 95 times.

**Re-adjudicating M-B1 is still rows 9, 10 and 13's, and this section does not do it.** Row 1 measured and
recorded, which is what 2.2 asked the spike for. What has changed is that whoever takes that decision now has a
second option with a number on it. **That decision is taken in 2.2b, which is the ruling this section hands
forward to.**

### 2.2b The re-adjudication: the id join is taken, and the fallback is not

**Ruled 2026-08-10, before row 9 dispatches. This is the re-adjudication 2.2a hands forward.** 2.2 ruled that the
binding table is READ off the emission and named a NAME join as the mechanism. Row 1 refuted that join outright
and then measured a second one, keyed on the SPIR-V id, at 159 of 159 (2.2a). This section decides which
mechanism rows 9, 10 and 13 build. It decides nothing else: the table is still read rather than authored,
because the route that would author it still does not exist (2.2, 12.2).

**Candidate (a), #586's fallback as filed, at its strongest.** Reproduce `MTLResourceLayout`'s and
`GetBufferBase`'s per-kind declaration-order arithmetic over the pipeline's declared layout array, known
breaking shape included, and demote M-T3 to a detector. It puts NOTHING new on the shipped load path, in the
one phase that is also introducing a hand-written Objective-C interop layer, a ring and a swapchain. Every
input it reads is an object the engine itself authors, so it rests on no convention of somebody else's
cross-compiler. It is behaviourally identical to the incumbent on every shipped program, which is exactly what
a guest golden family is for. And it is the smallest thing to write, to review and to keep.

**Candidate (b), the id-keyed join, at its strongest.** Walk each STAGE'S OWN SPIR-V module for every
`(id, set, binding)` triple, read the id back out of the emitted argument's `_<id>` name, and resolve
`(set, binding)` against the pipeline's layout array, so the table records where that stage's compiler actually
put each element. Correct by construction per stage, complete over the shipped set with no failure class of any
size, and it agrees with (a) on all 159 arguments today, so it is behaviourally identical to the incumbent as
well.

**The ruling is (b). Three things decide it.**

**First, (a) makes MM6 unreadable, and that consequence went unnoticed when the fallback was taken.** MM6 bets
that the one-uniform-buffer constraint is a property of the INCUMBENT'S NUMBERING rather than of Metal, and 2.3
licenses the measurement on the ground that a fail is worth as much as a pass because it closes four sessions'
worth of open question. That holds only for a backend that does not use the incumbent's numbering. Under (a) it
does, so both hypotheses predict the same fail, the probe cannot separate them, and gate 3 carries a row that
cannot resolve. 2.3's lifting seat has the same problem one level up: it exists, in its own words, because
M-B1 makes the binding side correct, and under (a) the binding side is not correct, so the seat is empty. Under
(b) both are the instruments 2.3 designed. **This does NOT lift the constraint**: M-B4 keeps the invariant in
force, MM6 still has to run, and what changes is only that its answer will mean something.

**Second, both candidates bind identically today, so (a)'s isolation argument buys nothing (b) does not also
buy, and (a) pays for it with the silent failure mode.** Zero disagreements over 159 arguments is a measured
fact rather than an expectation, and this ruling KEEPS that comparison as a standing device-free test rather
than spending it, so the guest golden family still sees exactly one variable move on the day the backend lands.
What separates the two is the day a shader changes. (a) then binds the wrong resource and renders a wrong pixel
with no validation error, which is precisely the class that produced `7.25.0`, `7.51.2` and the splat terrain.
(b)'s failure is an argument name the parse does not recognise, thrown at shader-set creation, device-free, on
the free Linux leg, before any device runs.

**And 2.2a's account of WHEN (a) goes wrong is incomplete, which sharpens that.** That paragraph names one
condition, a stage skipping a same-kind element ahead of a referenced one, and `MetalMslIdJoinSpikeTests`
(`MetalMslAuthoredIndexTests` since `18.0.0`)
counts it as `SameKindGapAhead`. The load-bearing counter is the other one, `IndexDiffersFromIncumbent`, which
also catches an emission ORDERING an element differently from its declaration position with nothing skipped at
all. The gap condition is a strict subset of it. That second shape is what all three recorded incidents
actually were, and it is held off today only by the shader discipline M-B5 keeps in force, sampling every
texture up front in binding order. So (a) is safe on a shader-authoring convention rather than on a structural
property, and M-B5 says that convention outlives this phase.

**Third, (b) costs less than its shape suggests, because the seat already holds both artefacts.** The shipped
path compiles each stage's GLSL to SPIR-V itself and hands the pair to the cross-compiler
(`SpirvCrossCompile.GlslPairToHlsl` is the shape row 9's MSL half copies), so at the moment the MSL text exists
each stage's module is sitting in a local. The decoration walk is one linear pass over words already in hand,
in the same shape and roughly the same size as `KhaozEngine.Gpu/Internal/SpirvLocalSize.cs`, which already
hand-walks that stream for the workgroup size. The argument parse is the depth-matched walk
`ShaderValidation.BufferKindsFromEntryPoint` already ships, which 2.2 already counted as an asset. And the
positional assumption underneath `layouts[set].Elements[binding]` is not a new one:
`VulkanDescriptorPolicy.BindingsFor` assigns `binding = (uint)i` and the shipped Vulkan native backend renders
its golden leg on it.

**What (b) costs, named rather than waved at.** Three things, and the last is the one most likely to be assumed
wrong.

The shipped load path gains two parses it does not have today. Both are device-free, both read text and bytes
the path has already produced, and both exist as written code in row 1's spikes, so this is a promotion rather
than an authoring.

The `_<id>` name is a SPIRV-Cross emission convention and nothing promises it. A resource that reaches the
emission carrying a real name, or a name mangled to dodge a collision, does not parse. That is the mechanism's
genuine fragility, and it is why the parse must fail LOUDLY rather than fall back to a count.

**And the pin cannot freeze it.** `MslCrossCompilePin` freezes the `CrossCompileOptions` the emission is
REQUESTED under and `MslCompilePin` freezes the `MTLCompileOptions` Metal compiles the result under (12.3,
12.4). Neither freezes SPIRV-Cross's naming or its numbering, and no option in either set reaches them. What
actually freezes the emission is the exact `Veldrid.SPIRV` version pinned in `Directory.Packages.props`, whose
bundled `libveldrid-spirv` carries the SPIRV-Cross this engine emits through. So the drift this mechanism is
exposed to arrives on a deliberate package bump rather than on a runner image or an OS update, and M-T3 plus
`MetalMslIncumbentParityTests` are what turn that bump into a red device-free leg instead of a wrong pixel.

**What this does to #586, in its three parts.** Part one, reproduce the incumbent's arithmetic as the binding
path, is REVERSED. The arithmetic still gets written, as the comparison inside a device-free test, and it never
binds anything. Part two, ship M-T3 as a detector, is REVERSED: it is an assertion again, and a stronger one
than 2.2 specified. Part three, the numbering fix taken behind a real SPIRV-Cross binding, SPLITS. The
correctness half lands in this phase with no new native dependency. What survives is MF2, and its value
changes: authoring the numbering through `add_msl_resource_binding` would DELETE both parses rather than
correct a wrong binding, which makes it a simplification with a trigger rather than a fix with a deadline.
**#586 is closed as not planned with that reasoning**, its census intact and still cited by 2.2a.

**M-T3 is an assertion again**, over every shipped program, device-free, on every `dotnet test`, taken before
the first golden run. Per program and per stage it asserts that every emitted argument resolves to exactly one
layout element through its decorations, that the join is a bijection within the stage, that the resolved
element's KIND matches the index space the argument landed in, and that no decorated `(set, binding)` lands
outside the declared layout array. Row 1's spike already asserts those four, so M-T3 is that test moved from
measuring a question to guarding an answer. M-B2's no-collision property is the fifth and arrives with the
vertex descriptor rather than with the table. The incumbent-agreement comparison stays beside them as a SIXTH
assertion through the rollout window, because it is what makes "this backend changes no binding" a checked fact
rather than a claim. It is the one assertion a legitimate future divergence retires, and retiring it is a
deliberate act with a recorded reason rather than a number to update.

**And `ShaderValidation.CheckMslBufferSlots` STAYS, for M-B5's reason rather than for its own.** Under (b) the
native backend binds at whatever index the emission chose, so a kind-order disagreement stops being a defect
FOR THIS BACKEND. It remains one for the Veldrid Metal leg, which is still selectable until the closing act, so
the validator that rejects it stays and comes out with that leg. Someone will propose deleting it, which is why
this is written down. What it can see is also worth knowing: it is compute-only and compares KIND order, so it
cannot tell two same-kind buffers apart, which is exactly the class (a) would have been silently wrong about.

Both of those limits were lifted after this ruling landed. 17.36.0
([#323](https://github.com/APKiwiOrg/KhaozEngine/issues/323)) put the check in
`KhaozEngine.Gpu/Internal/MslBindingOrder`, which runs on the graphics pair as well as on compute, covers
textures and samplers alongside buffers, and resolves each emitted argument through THIS SECTION'S id join
rather than through kinds, so a same-kind swap is now visible to it. `CheckMslBufferSlots` survives underneath
as the fallback for a buffer space the join declines to read. The paragraph above still holds for why the
validator stays at all: it is the Veldrid Metal leg's guard, and it comes out with that leg.

**M-B2 is restored rather than changed, and it needed restoring.** Its argument is that reproducing
`ResourceBindingModel.Improved` would be unsound because `NonVertexBufferCount + i` assumes the resource
buffers occupy `0..NonVertexBufferCount-1`, which is exactly the CPU-side count M-B1 removes as the authority
(8.3). Under (a) that count IS the authority again, so the argument evaporated, and nobody re-adjudicated M-B2
when the fallback was taken. Under (b) it reads exactly as written, top-pinning stays, and 8.3's no-collision
assertion is checkable in the form it is stated in, against indices read out of the vertex function rather than
against an arithmetic that produced them.

**What row 9 must pin so the mechanism cannot drift silently.** Seven things, and the first is what makes the
rest safe.

1. **The parse fails LOUDLY and never falls back.** An argument name that is not `_<id>`, an id carrying no
   decorations in that stage's module, a `(set, binding)` outside the declared layout array, a kind that does
   not match its index space, or two arguments resolving to one element: each throws a named exception at
   shader-set creation naming the program, the stage and the offending argument text. There is no path from any
   of them to a counted index. A silent fallback would reintroduce (a)'s failure mode inside (b)'s mechanism,
   which is the worst of the three outcomes available here.
2. **The decorations are read from each STAGE'S OWN module.** Per-stage id renumbering is the mechanism here
   rather than the hazard, and reading the pair's reflection instead is the mistake that killed the name join.
3. **The positional assumption is asserted, not assumed.** Set N is the layout bound at slot N, binding M is
   that layout's element M. Row 1's spike controls for both and the shipped Vulkan backend already depends on
   both, so this is a cheap assertion on a load-bearing belief.
4. **The declared layout array is shape-checked against the reflection the table was built from** (set count,
   per-set element count, per-element kind) at pipeline creation, because the table is keyed on
   `(set, binding, stage)` and the binder resolves an ENGINE-declared element through it.
5. **`SpirvResourceDecorations` moves into `KhaozEngine.Gpu/Internal/` beside `SpirvLocalSize`**, which is what
   its own header already names as the move if the re-adjudication went this way. It stops being a measurement
   and becomes a mechanism.
6. **The `.metallib` cache must carry the table.** A cache hit skips the emission and the table is derived from
   it. This is not a requirement (b) invents: M-S5 already forces the cache to carry the entry-point NAME for
   the same reason, so (b) widens a payload that has to exist either way. Consulting the cache before the table
   exists is invalid.
7. **Each pin's header says what it does not freeze.** `MslCrossCompilePin` and `MslCompilePin` both carry the
   sentence that they pin options rather than the emission, and that the emission is pinned by the
   `Veldrid.SPIRV` package version, because the pins' names invite the opposite belief.

**What would reopen this.** The trigger 2.2 named is unchanged and is now cheaper to act on: a direct
SPIRV-Cross binding, through MF2 or through the closing act, at which point the table is authored, both parses
are deleted and the `_<id>` convention stops being load-bearing. Three things would reopen it earlier, and each
has a test in front of it rather than a reader. `MetalMslIdJoinSpikeTests` (`MetalMslAuthoredIndexTests` since
`18.0.0`) going red on the join means the
emission moved and the mechanism needs re-reading rather than the number updating. The same test going red on
incumbent agreement means a shipped shader entered the shape the old fallback would have got wrong, which is
this ruling being vindicated rather than a regression. And `MetalMslNameJoinSpikeTests` going red would mean a
SPIRV-Cross that names its resources, which reinstates the option 2.2 originally wanted and this section did
not take.

### 2.3 The one-UBO constraint: its fate, its measurement, and its lifting seat

**What the constraint is.** `docs/DEPENDENCY-SEAMS.md` carries it as a GPU-backend invariant: on Metal
through Veldrid and SPIRV-Cross, any pipeline that reads more than ONE uniform buffer mis-binds. A second UBO
read only by the fragment stage, whether in the same set or in a separate set 1, reads all zero. Textures and
samplers in a second set map fine. The read is silent, so it surfaces as garbage geometry or unlit shading
rather than as a validation failure. **And the doc records that it holds OFFSCREEN as well as windowed**,
which matters in a moment. The consequences are shipped and expensive: the splat terrain carries a bespoke
combined UBO per material with the frame block re-synced into it each frame, and the engine-wide rule for any
new render path is that a pipeline reads exactly one uniform buffer at set 0 binding 0. (**Corrected in place:
2.3a measured it and the statement above is TOO BROAD.** Two of the three shapes measured are
two-uniform-buffer pipelines that bind CORRECTLY on the incumbent today. What mis-binds is narrower, a STAGE
that references fewer buffers than the declared layout array puts before them, and the texture clause is a
result about the shapes measured rather than a property of the texture index space. The paragraph is kept as
written because it is the constraint this section was ruling on. See the row 17 addendum in 2.3a.)

**The reuse-first position: M-B1 turns it from a constraint into a convention.** If the backend binds at the
index the compiler chose, a second uniform buffer binds correctly, so the rule survives only because the
shaders are unchanged and the Veldrid leg ships. Lifting it becomes a shader change with its own goldens.

**The Metal-idiomatic position: treat it as a HYPOTHESIS about the incumbent's numbering and falsify it with
a named measurement**, keeping V-S6's shader-shape invariant in force regardless of the result, and refusing
to ship any shader change on the strength of it.

**The ruling is the second position, and the first position is rejected as an over-claim.** M-B1's table is
read out of an emission this design does not control, and until row 1's spike says the join holds, calling the
constraint "a convention now" is a prediction stated as a fact about a mechanism that has cost this
repository four separate diagnostic sessions. The reuse-first draft is probably right about the mechanism.
Probably right is not the standard for a rule whose violation is silent.

**So MM6 is a real measurement with a real gate.** Two `[GpuFact]` probes in the shape
`GpuSkinningReproGpuTests` established: a pipeline whose vertex stage reads two resource buffers, and a
pipeline with a fragment-only second UBO at set 1, each with a pixel READBACK assertion rather than a
no-throw assertion, because a `GpuFact` that only asserts no-throw is how the all-black splat terrain shipped.
Deadline gate 3. The result is recorded here whichever way it goes, because a fail is worth as much as a pass:
it says the constraint is real on Metal rather than on Veldrid, and it closes four sessions' worth of open
question.

**And the ruling goes AGAINST the Metal-idiomatic draft on MM6's second half.** That draft additionally
requires a windowed `SlathRepro` run, on the reasoning that the finding was windowed-only. Two corrections.
`SlathRepro` was deleted in `9.0.0` and cannot be run (2.10). And the windowed-only finding is a DIFFERENT
defect: `7.18.0` records the bone-palette ARRAY read corrupting past element 0 in the windowed swapchain
context, with headless rendering always clean, and that is what `SlathRepro` guarded. The one-UBO constraint's
own record says it holds offscreen as well as windowed. So a headless readback probe is the right instrument
for MM6, and the windowed class gets gate 5's manual pass rather than a deleted tool.

**The lifting seat, named so it is not lost.** A pass of MM6 authorises FILING the invariant's removal as its
own work with its own gates on all three backends. It does not authorise a shader change in this phase, and it
does not authorise one afterwards without those gates. The seat exists because M-B1 makes the binding side
correct. Whether the shader side can move is a separate question with 36 goldens on three families behind it.

**The seat is now OCCUPIED. 2.3a is the measurement, it passed, and the filing it authorises is
https://github.com/APKiwiOrg/KhaozEngine/issues/604.**

### 2.3a MM6's result: the constraint is the incumbent's NUMBERING, and the rule as written is too broad

**Taken 2026-08-11 at row 17 (#583), and MM6 PASSES.** Measured on an Apple M2 Max under macOS 26, headless,
with the native backend and the incumbent stood up in ONE process against the same device, which is what
`GpuDeviceContext.CreateHeadless(GpuBackendKind)` exists for. The instrument is
`KhaozEngine.Render.Tests/Gpu/MetalTwoUniformBufferGpuTests.cs`.

**The shape of the probe, because the whole value of a measurement is that a reader can check it.** Each row
draws a full-screen triangle whose colour is composed from TWO uniform buffers and reads a texel back through
the seam's own `CopyTexture` and `Map`. The first buffer holds `(1, 0, 0, 1)`, the second `(0, 1, 0, 1)`, and
the shader writes `(A.r, B.g, A.g + B.r)`. So both buffers landing is YELLOW, the second reading all zero is
RED, the second aliasing the first is MAGENTA, the first aliasing the second is CYAN, and nothing bound at all
is BLACK. Five outcomes and five colours, which is row 14's discipline and the reason section 18's row 17 note
insists on a pixel: a probe whose only failure is black cannot tell a mis-bind from a pipeline that never
bound.

| Shape | `MetalNative` | `Metal`, the incumbent |
|---|---|---|
| Vertex stage reads two uniform buffers, set 0 and set 1 | `(1, 1, 0, 1)` both read | `(1, 1, 0, 1)` both read |
| Set 0 read by both stages, a fragment-only second buffer at set 1 | `(1, 1, 0, 1)` both read | `(1, 1, 0, 1)` both read |
| Set 0 read by the VERTEX alone, set 1 by the FRAGMENT alone | `(1, 1, 0, 1)` both read | `(1, 0, 0, 1)` **the second read ALL ZERO** |

**The incumbent column is the one that can go STALE**, because it is recorded and asserted by nothing. If
Veldrid starts numbering the way the emission does, no test goes red and the control simply reads
`(1, 1, 0, 1)` as well, so a changed control reading is a maintenance signal rather than a failure: refresh
this table and the measurement in the body of #604 when it moves.

**The third row is what makes the answer readable, and it was not in the plan.** 2.3 specified two shapes, and
both came back yellow on BOTH backends, which is an answer that separates nothing: a native pass beside an
incumbent that also passes is equally consistent with "the id join fixed it" and with "the constraint stopped
reproducing on this toolchain". That is exactly the confound the incumbent control was added to catch, and
catching it is what a control is for. The third shape is the one the seam doc's own last paragraph describes,
an earlier skinned pipeline whose vertex stage read the combined bone buffer alone and whose frame UBO sat
fragment-only in a second set, and it reproduces the failure on the incumbent, on this machine, today. So the
measurement has a live positive control rather than a remembered one.

**The mechanism is named and pinned DEVICE-FREE**, by
`MetalTwoUniformBufferGpuTests.TheSplitStageProgramIsWhereTheEmissionAndTheCountDisagree`, which runs on every
`dotnet test` on the free Linux leg. What that row pins is the EMISSION and this engine's reproduction of the
incumbent's arithmetic, and not the incumbent's live binding: that is what the pixel rows record, and they
record it rather than assert it. For a fragment function referencing only the set-1 buffer, the emitted MSL
puts it at `buffer(0)`, while a per-kind declaration-order count over the declared layout array puts it at
`buffer(1)`, because set 0 declares a buffer that function never mentions. The incumbent writes the buffer at
index 1 and the function reads index 0, which is a slot nothing wrote. All zero, silently, with no validation
error. **Nothing about Metal is involved in that at any point.**

**So the answer to the question that cost four diagnostic sessions is: the incumbent's numbering.** M-B1's
table binds where the emission put each argument, and where the two disagree it is the count that is wrong.
2.2b took the id join partly on the ground that (a) would make MM6 unreadable, and this is that reasoning
arriving: under the fallback this backend would have counted too, both hypotheses would have predicted the same
red, and the probe could not have separated them.

**AND THE RULE AS `docs/DEPENDENCY-SEAMS.md` WRITES IT IS TOO BROAD, which is a second finding worth as much as
the first.** That section says any pipeline reading more than one uniform buffer mis-binds, full stop. Two of
the three shapes above are two-uniform-buffer pipelines that bind correctly on the INCUMBENT today. What
mis-binds is narrower and has a rule: a STAGE that references fewer buffers than the declared array puts before
them. Every shipped program stays inside the safe region either way, which is why the over-broad rule has cost
nothing so far, and it is also why nobody noticed: the engine-wide fold-into-one discipline made the
distinction unobservable.

**This is the first program where the id join and the count disagree, and that is not a contradiction of
2.2b's evidence.** `MetalShaderIndexTableTests` asserts ZERO disagreements over the shipped corpus, 159 of 159,
and that assertion is untouched: it is a fact about the programs this engine ships, not about the arithmetic.
The third shape here is a constructed counter-example, which is 2.2b's "the day a shader changes" arriving in a
test rather than in a renderer.

**WHAT THIS AUTHORISES, AND WHAT IT DOES NOT.** M-B4 is unchanged and stays in force. No shader moved in row
17, and none may move on the strength of this. The Veldrid Metal leg still ships and still numbers by
declaration order, so a shader that spread its uniforms across sets would be correct on the native backend and
read zeros on the incumbent, which is the same argument 12.6 makes for keeping the sample-in-binding-order
discipline until that leg goes. The pass authorises exactly one thing, which 2.3 named in advance: FILING the
invariant's removal as its own work with its own gates on all three backends. That is
https://github.com/APKiwiOrg/KhaozEngine/issues/604, filed with the measurement in its body, triggered by the
closing act rather than by this phase, and it is MF3's issue.

**The caveats, so a later reader knows what was and was not measured.** One device, one macOS version, one
Veldrid and SPIRV-Cross pin, headless. Headless is the right instrument per 2.3, because the seam doc records
the constraint holding offscreen as well as windowed, and gate 5's windowed checklist still carries the
windowed class. The shapes measured are uniform buffers only: the seam doc also names a storage buffer
alongside a uniform buffer in the vertex stage, which is NOT measured here and belongs to #604's gates. And
anyone re-taking this measurement should run the THIRD shape first, because it is the only one of the three
that discriminates.

**One thing this measurement does NOT explain, said plainly rather than smoothed over.** The seam doc's
original vertex-stage report is a bone-palette ARRAY losing everything past element 0, which is a different
signature from a second buffer reading all zero and is not what the counting mechanism above predicts. The
first shape here is the closest thing to it that this row measured, and it came back clean on both backends,
under a Veldrid and SPIRV-Cross pin that is years newer than the report. So that signature is currently
UNREPRODUCED rather than explained, which is a narrowing rather than a refutation, and #604's gates carry it
along with the storage-buffer shape. The engine-wide rule covers both either way, which is the practical
consequence of keeping it.

**And the same treatment for the splat incident's own SYMPTOM, because this row reproduced its sibling.** The
recorded signature is one uniform buffer's bytes arriving THROUGH another, a cross-read, and what the third
shape produces is an all-zero read. Both follow from the same index disagreement, and which one appears depends
on whether the earlier buffer is bound to the reading stage: the third shape deliberately keeps the fragment
referencing set 1 alone, so nothing is bound at the index that function reads and the cross-read's precondition
is absent. So the MECHANISM behind the incident is measured and the incident's own symptom is not, which is
unreproduced rather than refuted for the same reason as the paragraph above, and it goes on #604's list beside
the other two.

### 2.4 The MRT clear, and the shipped workaround one draft missed

**The reuse-first draft ruled the collapse a correction that no golden can see**, on the stated ground that no
shipped scene clears a second colour attachment. 2.1 shows that is false:
`KhaozEngine.Render3D/Rendering/ModelRenderer.BeginModelPass` clears attachments 0, 1 and 2 of `ModelFB` and
carries a comment describing the collapse. The workaround in that comment (make all three clear values equal)
does not address the defect, because equal values do nothing about two attachments that are never cleared at
all.

**So this is not an invisible correction. It is a deliberate rendering change on the fleet's reference golden
family**, and the Metal-idiomatic draft's handling is the right one. M-A2 fixes the index. The consequence is
that `ModelFB`'s normal and linear-depth attachments start being CLEARED where today they LOAD, and what they
load today is a freshly created `StorageModePrivate` texture that nothing has written. That is precisely the
"undefined is not stable across runs" case V-F8 and V-A6 both legislate against, which means **the current
behaviour is the unstable one**: the committed metal goldens were baked reading two attachments nobody had
written.

`KE_METAL_CLEAR=attachment0` reproduces the incumbent exactly, for the A/B on the first golden run. By
V-RO4's sort it selects a branch inside one implementation, so it is cheap, and its deadline is GATE 1: once
the goldens have answered, the switch is removed and the losing branch deleted. MM2 states the exit criterion
precisely, because "some goldens moved" is not a result: either both positions are green, or exactly the
scenes whose framebuffer has more than one colour target differ and the difference is explained by two
attachments going from Load to Clear. A difference anywhere else means something other than this clause moved.

And `ModelRenderer.BeginModelPass`'s comment is a doc task with an owner, because it will be false on the
native leg and is an incomplete description of the Veldrid one.

### 2.5 The tiler store actions: depth DontCare and the folded resolve

**Both drafts landed conservative and their reasoning differs, so this reconciles rather than decides.** The
reuse-first draft defers both on W1's sequencing (a v1 that also changes what a pass writes out cannot
attribute a regression to the recording model and the memory model) and records the magnitude as larger than
the Vulkan equivalent. The Metal-idiomatic draft defers depth `DontCare` on V-A6's determinism argument alone
and does not raise the folded resolve as a candidate at all, reproducing the incumbent's standalone resolve
encoder without arguing it.

**Depth discard is now a per-attachment owner declaration (#595).** The directional cascade's sampled result
is its R32F colour atlas. Its separate depth and stencil planes are working storage only. No later cascade
loads them through another encoder in unobserved rendering, captures and readbacks read the colour atlas, and every rebuilt frame clears
the whole depth/stencil attachment before drawing. An unchanged frame reuses colour and never reads working
depth. Undefined bytes with no reader cannot influence any output, so discarding these planes preserves
determinism. The default remains Store for every attachment without this proof. A pass observer may
record encoder-ending timestamp markers, so observed rendering retains working depth and stencil.

The folded resolve remains separate work. `MTLStoreActionStoreAndMultisampleResolve` changes what the
producing pass writes, and `scene3d_hdr_msaa` is a committed golden in this family.

**And the magnitude is recorded rather than left implicit**, because it is what sizes the follow-ups. On a
tile-based deferred GPU a depth `DontCare` means the depth tile is never written to device memory at all,
which is a larger win than the Vulkan equivalent and a real one for the shadow atlas and the depth prepass.
The folded resolve removes an entire encoder, which under M-T2's counting is a first-class cost class on this
API. Both are filed with named consumers and with the argument each one owes: a determinism argument for the
first, a golden argument for the second.

Note also that 2.4's ruling makes the second half of this section land differently than it reads: this phase
is already spending one deliberate rendering change on the reference family, and that is the budget. A second
one would make MM2's A/B unreadable.

### 2.6 Hazards: automatic tracking, and the condition that decides it

**Both drafts keep automatic tracking, and they are right**, so this section records why the agreement is
correct rather than re-arguing it, and then improves the recording.

Metal tracks hazards automatically for resources allocated from the device. Two encoders on one command buffer
are ordered and the driver inserts the dependency. The whole of phase 3's synchronisation subsystem (V-F6's
explicit barriers, V-F7's canonical resting layouts and list-local tracker, V-F8's `UNDEFINED`-discard
determinism rule, V-F9's deferred disposal) and phase 2's SRV-versus-UAV auto-unbind have no occupant here,
which #531 predicted by name. That deletion is the single largest simplification in the design and M-H3 states
it as a decision so a reader does not conclude a tracker was forgotten.

**The reuse-first draft's conditional recording is the stronger one and it is adopted with a sharpening.**
V-M1 declined VMA on the condition that a synchronisation validator EXISTS to catch what it gives up, and said
outright that if the sync gate were ever dropped the decline must be re-argued. Metal has no synchronisation
validator: `MTL_DEBUG_LAYER` checks API usage and `MTL_SHADER_VALIDATION` checks in-shader memory access, and
neither tracks read-after-write hazards across encoders. So an untracked Metal backend would carry the exact
hazard class phase 3 spent a whole new CI job on, with no detector anywhere in the net, and it would carry it
on the ONE backend whose CI has a real device. Phase 3's missing-barrier class was invisible on lavapipe
because a software rasterizer executes with far stronger implicit ordering than real hardware. Real hardware
really reorders, so a missing fence on this leg is a FLAKY golden rather than a consistently green one, and a
flaky golden on a five-legged blocking matrix is the worst failure shape the program has.

**The improvement is the Metal-idiomatic draft's linkage, folded into the same clause.** `MTLHeap` is not a
separate decision. Heap-allocated resources are hazard-untracked by default, so taking heaps imports this
hazard class through a side door without anyone deciding to. M-H1 and M-M1 are therefore one decision with two
names: **if a future consumer ever needs heaps, it needs a hazard tracker in the same change.**

**Three things the decision does not buy, said out loud.** Automatic tracking orders GPU against GPU and says
nothing about a CPU write racing a GPU read, so the ring's completion gate is load-bearing and is not made
redundant (M-M7). Automatic tracking is conservative, so the driver may serialise two encoders that could have
overlapped, and nothing in this design measures the lost overlap. And the cost cannot be priced at all,
because there is no safe untracked build to A/B against unless somebody writes one. MM5 carries all three as
an observation rather than a bet.

### 2.7 The bind flush: array setters, and where the platform prior wins

**The reuse-first draft emits one call per element per stage**, reproducing the incumbent's shape with a
two-state dirty model in front of it. **The Metal-idiomatic draft emits one ARRAY call per (kind, stage)**,
using `setVertexBuffers:offsets:withRange:` and its five siblings, and one `setBufferOffset:atIndex:` per
visible stage for the offsets-only case.

**The ruling is the Metal-idiomatic one, on both halves, and it is not close.** 2.1 establishes that
per-element activation is the #418 fan-out defect arriving on a second API, and #418 is a defect this
program already paid to fix once. The array setters exist, and the only reason the reuse-first draft does not
reach for them is that the fork's bindings do not declare them, which is a fact about the fork rather than
about Metal. The offsets-only path is the sharper of the two: the engine's hot path is the shadow pass doing
thousands of offsets-only rebinds of one slot per frame, and `setBufferOffset:` writes an integer into the
encoder's stream where re-issuing `setBuffer` writes a whole argument-table entry.

**What survives from the reuse-first draft is the dirty model underneath.** Both drafts land on two states
rather than three, for different reasons, and the two-state per-slot record is what feeds the array assembly:
the flush walks the dirty records and assembles a contiguous range per (kind, stage), so repeated dirty marks
between two draws collapse to one flush and a slot whose recorded set went null is skipped. Two states with an
array flush is strictly better than either draft's version taken alone.

**And clause 5 is where all three backends differ for three different reasons, which is the clearest evidence
for 2.8's refusal to extract the schedule.** On D3D11 a pipeline switch drains under the OUTGOING layout
because the layout decides register numbering. On Vulkan it invalidates from the first incompatible set
because a pipeline-layout mismatch invalidates bound descriptors. On Metal nothing is invalidated by the API,
because argument tables are absolute, and what changes is where the incoming program expects each element to
be.

**Here the two drafts each have half of it and neither has the whole.** The Metal-idiomatic draft compares a
per-set BASE INDEX VECTOR computed by summing the preceding layouts' per-kind counts, which is the arithmetic
2.2 just removed as the authority. The reuse-first draft invalidates WHOLESALE on every switch, reproducing
the incumbent, and argues that Metal has nothing finer to compute. Both are wrong in the same way: under M-B1
the authority is the per-program INDEX TABLE read out of the MSL, so M-R9 compares THAT, content-deduplicated
so two programs with identical tables invalidate nothing. That is the fine comparison the reuse-first draft
said did not exist, computed off the source the Metal-idiomatic draft did not use.

**Corrected in place at row 13: "two states" is right about the RECORD and the offsets-only arm is still chosen,
and this section reads as though those two sentences were in tension.** They are not, and the resolution is
worth stating because it is the one thing an implementer of this row is most likely to get wrong in the other
direction, by adding a third state. `setBufferOffset:atIndex:` adjusts an EXISTING binding, so its precondition
is that this set's resources are in THIS ENCODER'S table right now, and that is a question about what the flush
last EMITTED rather than about what a caller last recorded. A third record state would have to be right about
the encoder epoch as well as about which fields moved, which is exactly the half a recorder gets wrong: it would
say "offsets only" for a slot whose set is unchanged across an encoder boundary, and `setBufferOffset:` against
an index holding no buffer is undefined. So the record keeps two states and each slot additionally remembers the
bindings array it last wrote plus the epoch it wrote it in, and the arm is DERIVED at flush time from that pair.
It also comes out strictly better than a third state would: a slot bound to another set and back again with no
draw between takes the offsets-only arm correctly, because the first set never left the table.

**And the run-cutting cost this section assumes is zero on everything the engine ships, measured at row 13.**
The array setters take an `NSRange`, so a non-contiguous set of indices within one (space, stage) costs one
extra call per hole rather than one call with nil padding, which is deliberate: Metal's argument tables are
absolute, so a nil written into a gap would unbind whatever another slot legitimately put there. Over the 34
shipped graphics programs, activated in full through the shipped flush, **no program produces a non-contiguous
run at all**, and the worst full activation is **6 array calls** (`Water`, the only shape whose two stages
between them read all three argument tables). `MetalBindBudgetTests` reports both numbers. Read them as a
measurement of the renderers as they stood rather than as a property of the mechanism: a shader change can
introduce a hole.

**What the budget test asserts is an EQUALITY against the table, and the ceiling it first asserted was a
tautology.** The first version read the hole count back off the call log (`holes = calls - distinctPairs`) and
asserted `calls <= 6 + holes`, which substitutes down to `distinctPairs <= 6` and is therefore true for every
emission that can exist: two stages times three argument tables is six pairs and no flush can produce a
seventh. A one-call-per-argument emission satisfied it. The assertion now walks the program's own binding table,
groups the referenced indices by (stage, space), counts the contiguous runs, and requires the flush to have
emitted exactly that many array calls, with a corpus-level row requiring the run cutter to collapse something:
over the 34 programs, 92 array calls carry 131 arguments.

### 2.8 The #531 extraction: scope, list and trigger

**#531 is explicit that this phase decides it**, and equally explicit about how: re-assess each candidate
against three implementations rather than assuming the list carries. Both drafts did that and produced
different lists, so the ruling is a merge with a per-candidate reason.

**Extract, five things.**

- **The `DeviceLiveness` latch.** A volatile token flipped inside the lifecycle lock before the real device
  dies, every wrapper's `Dispose` gated on it, `IGpuFence.Signaled` reading true after death, `WaitForIdle` a
  no-op after death. Three copies with no mechanism difference at all.
- **The counter accumulators.** `FramesBegun`, the drain pair, the backpressure pair, the off-timeline pair and
  the acquire pair are the same arithmetic behind the same struct in three places.
- **The diagnostic rate limiter.** D3D11 rate-limits `ID3D11InfoQueue`, Vulkan rate-limits the debug
  messenger, Metal rate-limits command-buffer error logging. Same shape, same reason.
- **The shader-cache KEY and file discipline**: pin plus engine version plus device identity, header-validate
  before trusting, discard silently on mismatch, best-effort so a read or write failure is never fatal. The
  PAYLOAD differs (DXBC, `VkPipelineCache`, `.metallib`) and stays per backend.
- **The completion TIMELINE's bookkeeping.** `D3D11MonotonicFenceTimeline`, `VulkanTimeline` and Metal's
  `MTLSharedEvent` are the same object: a monotone unsigned value, advanced on submit, read non-blocking,
  waited on blocking, with `WaitTotals` counting drains. **This one is only extractable because M-F1 chose the
  shared event**, and that is worth saying: had the timeline been a counter advanced from a completion
  callback, the primitive underneath would have been different enough that the bookkeeping above it would have
  had to grow a second shape. A ruling in one section decided a candidate in another.

**Refuse, four things, each in writing so #531 closes with an answer rather than a deferral.**

- **The ring's CODE.** Three implementations, one policy, three mechanisms: a mapped `DYNAMIC` buffer with a
  256-byte constant-count round-up, a persistently mapped host-coherent allocation with a descriptor range
  answering to a VUID, and a Shared buffer with an integer offset write and no range at all. The POLICY has
  already been extracted, into the shared semantic tests V-P5 built, and the right move at three
  implementations is to add the third adapter (M-P5), not to unify the mechanism.
- **The record-then-flush SCHEDULE.** Three flushes, three arities, three invalidation rules that exist for
  three different reasons (2.7). What is common is a per-slot record array and the rule that repeated dirty
  marks collapse to one flush, which is sixty lines and a comment, and whose extraction would need a generic
  activation callback, a generic slot record and a generic invalidation policy.
- **The dirty MODEL.** D3D11 has three states, Vulkan two, and Metal two for a DIFFERENT reason than Vulkan's.
  Two backends agreeing on a number while disagreeing on why is exactly the shape that produces a shared
  abstraction nobody can change.
- **The generic EMITTER interface.** V-P4 excluded it by name at two implementations, and Metal's sink is a
  third shape again, with a call class (encoder boundaries) neither neighbour has. The exclusion is confirmed
  rather than reopened.

**The home is `KhaozEngine.Gpu/Internal/`**, which every backend already references and which already grants
`InternalsVisibleTo`. Not a new `KhaozEngine.Gpu.Backend` package: phase 3's rejection table already argued
that it needs public API to serve consumers we all own, and that argument is unchanged at three.

**The trigger is the Metal-idiomatic draft's and the exit is the reuse-first draft's.** The extraction lands
AFTER rollout gate 3, not after the Metal rows go green, because extracting while the backend is being written
gives a golden failure two candidate causes and the whole value of a guest golden family is that it has one.
And every candidate carries a written exit: a candidate the third implementation does not fit closes as NOT
PLANNED with that reason. A decision to extract that cannot fail is not a decision.

**What it costs, stated plainly.** Production types move packages, which is a real diff across `Gpu.D3D11` and
`Gpu.Vulkan` in a release that is otherwise additive. Phase 2's frozen native-call marginals and phase 3's are
the regression proof that the move changed nothing, and that proof is cheap because both are device-free tests
that already run on every `dotnet test`.

**ADDENDUM, ROW 18: THE RE-ASSESSMENT AGAINST THREE IMPLEMENTATIONS MOVED THE LIST. TWO CANDIDATES EXTRACT,
ONE OF THEM ONLY IN PART, AND THREE ARE REFUSED.** #531's own instruction was to re-assess each candidate
against the three implementations rather than assume the list carries, and M-P6 is what made that instruction
able to fail. It failed for three of the five. The list above is left standing because its REASONING is the
thing the re-assessment was run against, and because two of the three refusals are refusals of a premise the
list states as fact. What follows is the four refusals per candidate the row owes: what the shared home would
be, what each backend's copy does differently, whether the difference is essential or drift, and the decision
with its reason.

**1. The `DeviceLiveness` latch. EXTRACTED, and it absorbs a FOURTH copy the list did not know about.**

*The shared home.* `KhaozEngine.Gpu/Internal/DeviceLiveness.cs`, holding `IDeviceLiveness` (one `bool IsDead`),
`DeviceLiveness` (the `volatile bool` with `IsAlive` and `MarkDead`) and `LiveDevice` (the singleton null
object).

*What each copy does differently.* Nothing. `D3D11DeviceLiveness`, `VulkanDeviceLiveness` and
`MetalDeviceLiveness` are member for member identical down to accessibility and initializer form: one
`volatile bool _dead`, no lock, no `Interlocked`, no reset path, each shipping the same interface and the same
null object beside it. No signature in any of the nine types names a backend type, and two of the three files
carry no `using` directive at all.

*Essential or drift.* Every difference is drift: the type-name prefix, whether the interface shares a file with
its implementation, and whether the doc says "release" or "destroy". Two things are NOT drift and both survive
the move untouched. The flip's ordering against teardown differs per backend (D3D11 flips last, Vulkan flips
between `vkDeviceWaitIdle` and `vkDestroyDevice`, Metal flips after the drain and before the queue release) and
that ordering lives in the CALLER, so the latch has no opinion to lose. And Metal overloads the token as device
IDENTITY through `IMetalOwnedResource.Owner` and `MetalResourceOwnership.Require`, because Apple silicon
reports one `MTLDevice` per process and a handle comparison therefore decides nothing. What that gate needs is
a reference-identity token, which a shared interface is exactly as well as a per-backend one.

*Decision.* **Extract.** The fourth copy is what makes it not close. `KhaozEngine.Gpu.Internal` already declared
a `DeviceLiveness` for the Veldrid wrappers, a bare `public volatile bool Dead` with no interface and no null
object, sitting in the very namespace this extraction lands in. Deleting three copies and keeping a fourth
where a reader looks first is not an extraction, so it is absorbed: `Dead` becomes `IsDead`, the two writes
become `MarkDead()`, and that is the same volatile store either way.

**2. The counter accumulators. EXTRACTED IN PART, and the part that refuses is the part the list named first.**

*The shared home.* `KhaozEngine.Gpu/Internal/WaitTotals.cs` for the count-and-duration snapshot struct and its
`Sample(ref long, ref long)`, `KhaozEngine.Gpu/Internal/WaitAccumulator.cs` for the `Record(long elapsedTicks)`
pair behind it, and `KhaozEngine.Gpu/Internal/RingPatchStats.cs` for the off-timeline deferral counters.

*What each copy does differently.* At the CARRIER level, nothing at all. `D3D11WaitTotals`, `VulkanWaitTotals`
and `MetalWaitTotals` are code-identical, and `MetalWaitTotals`'s own header says it "is written to be deleted"
and names this row. `D3D11PendingPatchStats`, `VulkanRingPatchStats` and `MetalRingPatchStats` are
code-identical too, with three different sets of doc prose over one set of four `int`s and an `Outstanding`
subtraction. `VulkanBackpressure`, `MetalBackpressure`, `VulkanAcquireWaits` and `MetalAcquireWaits` are FOUR
copies of the same nine lines. At the SITE level everything differs: the drain pair is counted on every drain
in D3D11 and only on a drain that was not already caught up in the other two, the backpressure pair folds one
source in D3D11, two in Vulkan and two in Metal, the acquire pair is hardcoded to zero in D3D11, probe-gated in
Vulkan and unconditional in Metal, and `FramesBegun` is the ring's rotation index in D3D11 and a standalone
`long` on the present boundary in the other two.

*Essential or drift.* The carriers' differences are pure drift: three prefixes, three sets of prose, and one
`PendingPatchStats`-versus-`RingPatchStats` naming. The sites' differences are essential, every one of them,
and each is already argued in the code that holds it: a Direct3D 11 present has no acquire to wait on, a
`VkCommandPool` cannot be reset while its buffers are in flight where an `MTLCommandBuffer` is single-use, and
`nextDrawable` has no zero-timeout form to probe with where `vkAcquireNextImageKHR` does. `FramesBegun` is the
sharpest of them: D3D11's is the ring rotation index, which cannot be lifted without lifting the rotation, and
lifting it would put two numbers in a backend that already flags keeping them in step as a hazard.

*Decision.* **Extract the carriers, refuse the sites and refuse `FramesBegun`.** The list's own words are "the
same arithmetic behind the same struct in three places", and the struct half is true to the byte while the
arithmetic half is false at every counter but the off-timeline pair. Extracting a shared `WaitForIdle` would
have to pick ONE counting rule, and `DrainCount` is a shipped `GpuDeviceCounters` channel that gate 4 reads, so
picking either rule changes a number in the field on two backends. One cost is accepted rather than argued
away: four role-named accumulator types become one, so a mix-up at an injection site now compiles where it did
not. The role moves to the field name and its doc, the two backends have two injection sites each, and both
have a counters test that would fail immediately.

**3. The diagnostic rate limiter. REFUSED. There is no third implementation, and there cannot be one.**

*The shared home.* It would have been a first-N-per-key admission counter with a cumulative session cap, keyed
on a flattened `(severity, id, text)` message, with the subsystem label and the quoted id token as hooks.

*What each copy does differently.* `D3D11InfoQueueRateLimit` and `VulkanValidationRateLimit` are the same
algorithm to the point of verbatim-identical comments and note strings, differing by one cap
(`DefaultMessagesPerPump` and `BeginPump`) and one lock. **Metal has no copy.** There is no `Admit`, no key, no
dedup table, no `Suppressed` count and no cap anywhere in `KhaozEngine.Gpu.Metal`. What stands in its place is
`MetalDeviceLossLatch`, a once-only `Interlocked.CompareExchange` that logs one line per device and then
short-circuits every later failure.

*Essential or drift.* Essential, and structurally so. A limiter needs a repeating message stream to sit in
front of, and Metal has none: API validation output goes to the OS console rather than through engine logging,
and the only engine-visible diagnostic is a per-buffer completion object whose `Description` is a localized
human sentence, explicitly documented as a bad thing to group on. A command-buffer failure is terminal on this
backend because the seam has no resubmit path, so the honest volume control is a latch and not a budget.

*Decision.* **Refuse, and close it as not planned with that reason.** Two implementations is exactly the count
V-P4 declined, and the argument it declined on is unchanged: a shared home built at two has its shape guessed
from one of them. Nothing about the third implementation was predictable from the other two here, which is the
case #531 filed itself to find out about.

**4. The shader-cache KEY and file discipline. REFUSED, and the premise is refuted rather than merely
outvoted.**

*The shared home.* It would have been a key of pin plus engine version plus device identity, an
engine-authored header validated before the payload is trusted, silent discard on mismatch, and a best-effort
file store.

*What each copy does differently.* **Metal has no disk cache at all.** Section 12.5's row-9 addendum already
records why, with two measurements: no public API serializes a source-compiled executable `MTLLibrary`, and
macOS already caches the compile across processes at 0.02 ms warm. `MetalShaderKey` exists and is key-shaped,
but nothing reads it except two error-message tags, and `MetalIndexTableCache` is an in-memory content
deduplicator with no file, no header and no key discipline. That leaves two, and the two share NOTHING on
either axis the candidate names. `D3D11DxbcCache`'s key is pure content (schema, engine version, both pins,
profile, flags, entry point, length-prefixed sources, SHA-256) with no device in it, and it has no header at
all. `VulkanPipelineCacheFile`'s key is pure device (`pipelineCacheUUID`, vendor, device, driver version),
unhashed, with no pin and no engine version, and the header it validates is the driver's own
`VkPipelineCacheHeaderVersionOne` rather than one the engine wrote. The intersection of the two key strings is
empty. So is the intersection of the two headers.

*Essential or drift.* Essential. DXBC is device-independent engine output valid on any Direct3D 11 device, so
device identity in its key would only fragment a cache that does not need fragmenting. A `VkPipelineCache` blob
is an opaque driver aggregate with no per-program entry to key on content, and its real backstop is not the
header check at all but the driver refusal path, where `CreateCache` returning 0 discards the file and
re-creates empty. That path has no Direct3D 11 counterpart.

*Decision.* **Refuse, and close it as not planned with that reason.** The candidate as specified does not exist
at three, at two, or even at one: no backend implements pin plus engine version plus device identity. What IS
duplicated between the two that have caches is the file-store plumbing (the directory resolution, the five
disable words, the temp-plus-rename write, `IsRecoverable` and `TryDelete`), and that is two copies, which is
the count V-P4 declined for exactly this class of thing. Filed as a follow-up so the observation is not lost.

**5. The completion TIMELINE's bookkeeping. REFUSED, and it is #531's own prediction about Direct3D 11 coming
true at the last candidate.**

*The shared home.* A monotone `ulong` advanced on submit, a non-blocking read that answers the allocated value
once the device is dead, a blocking wait, and a drain that counts into `WaitTotals`.

*What each copy does differently.* M-F1 delivered what it promised: `VulkanTimeline` and `MetalTimeline` are the
same object nearly line for line, agreeing on `LastAllocated`, `LastSubmitted`, `RegisterSubmitted`,
`CompletedValue`, `TotalDrain`, `WaitForValue`, `WaitForIdle` and `Dispose`, and differing only in a slice loop,
a `_disposed` read guard, a `target == 0` shortcut and a destroy gate. The third implementation is the problem.
D3D11's peer is not `D3D11MonotonicFenceTimeline` at all, which is nine lines of bookkeeping under a pile of
native calls, but `D3D11FenceSubsystem`, and that type carries SEVEN things the other two deliberately do not
have: one high-water instead of two, a drain target that is a FRESH signal rather than the last submitted
value, a counting rule that counts every drain rather than skipping a caught-up one, ownership of the submit
lock plus a re-entrancy refusal, a `Flush` between signal and first poll, a `KE_D3D11_REAL_DRAIN` kill switch,
and a per-frame roll. It also has a SECOND bookkeeping implementation, `D3D11EventTimelineQueue`, behind a
mechanism enum, with an issue counter, an in-flight ordering queue and a marker pool, and no counterpart on
either sibling.

*Essential or drift.* Essential, all seven. The immediate context can hold unflushed device-level work no fence
describes, which is why the drain must signal fresh and flush, which is in turn why it always has something
outstanding and therefore counts every drain. `ID3D11Device5` needs Windows 10 1703, which is why there is a
fallback at all. `ID3D11FenceTimeline` is not the shared shape either, which is worth saying because it looks
like one: it is the NATIVE seam, the peer of `IVulkanTimelineSemaphore` and `IMetalSharedEvent`, and the
intersection of those three is two members, one of which disagrees on whether it takes a timeout, on that
timeout's type, and on what its returned bool means.

*Decision.* **Refuse, and close it as not planned with that reason.** M-P4 said this candidate was extractable
because M-F1 chose the shared event, and M-F1 did deliver exactly that: at TWO backends the timeline is now one
object. What M-P4 did not check is the third, and #531 predicted the third by name when it wrote that the
backend most likely to be the outlier of the eventual three is D3D11. A shared drain would have to pick one
counting rule, and `DrainCount` is a shipped counter, so this refusal and candidate 2's are the same refusal
seen from two directions. The `WaitTotals` struct the drain counts into DOES extract, under candidate 2, which
is the part of this candidate that was genuinely three implementations writing the same thing.

**ADDENDUM, #592: THE FILE STORE UNDER THE REFUSED KEY EXTRACTS, BECAUSE THE THIRD COPY ARRIVED.** Candidate 4
above refused the KEY and that refusal is untouched. What it also recorded is that the plumbing BELOW the key is
duplicated, and that it was two copies, which is the count V-P4 declines. The MSL-plus-table cache
([#592](https://github.com/APKiwiOrg/KhaozEngine/issues/592)) is the third client, and it is the trigger
[#606](https://github.com/APKiwiOrg/KhaozEngine/issues/606) named in advance. The four refusals the form owes,
for the file store alone.

*The shared home.* `KhaozEngine.Gpu/Internal/GpuDiskCache.cs`, five members: `DefaultDirectory(subfolder,
engineVersion)`, `ResolveDirectory(envValue, subfolder, engineVersion)` with the five disable words,
`TryReadAllBytes`, `TryWriteAtomic` through a process-unique temporary name, and `TryDelete`, over one private
recoverable-exception set. (Seven later in 17.36.0: `OpenDirectory` and `PruneOtherVersions` joined them for
[#611](https://github.com/APKiwiOrg/KhaozEngine/issues/611), which is exactly the second shape that issue
predicted, a rule that lives once because the file store is shared.)

*What each copy does differently.* Nothing, at this level. All three resolve `<local-app-data>/KhaozEngine/<one
folder>/<engine version>`, all three take the same five disable words and the same verbatim-directory rule, all
three write through a `Guid`-named temporary in the destination directory and rename over the target, and all
three catch the same four exception types. The Direct3D 11 copy and the Metal one also share the zero-length
read as a miss, and the Vulkan one reaches the same answer through its header check, so hoisting the empty
rule into the reader changes no behaviour on any of the three.

*Essential or drift.* Drift, all of it, and the essential differences all sit ABOVE the line and stay where they
are. The Direct3D 11 cache is keyed per program stage on pure content, the Vulkan one is a single file per
device with the driver's own header, and the Metal one is keyed per program on content with an engine-authored
header and a payload hash. Each keeps its own key, its own extension, its own subfolder and its own validation.
The `EngineVersion` string stays per backend too, read off each backend's own assembly, because that is what
makes the path segment honest for a package that could in principle version separately.

*Decision.* **Extract, the store only.** This is the narrowest possible reading of the trigger: the candidate as
#531 specified it is still refused, and what lands is the part row 18 itself named as duplicated. The three
callers keep their whole public shape, so `D3D11ShaderPathTests` and `VulkanPipelineCacheTests` pass unchanged,
which is the regression proof that the move changed nothing. `GpuDiskCacheTests` drives the contract once,
directly, including the two cases no caller can reach on purpose.

**The tally, and what it costs #531.** Two extractions and three refusals, against a list of five extractions
and four refusals, so #531 closes with seven written refusals rather than four. That is the outcome M-P6 exists
to permit, and it is worth being plain about what produced it: two of the three refusals are refusals of a
FACT the list asserted (that Metal rate-limits command-buffer error logging, and that Metal has a `.metallib`
cache), and both of those facts were true of the design and false of the backend that got built. The design
knew about the second one already, in 12.5's row-9 addendum, and 2.8 was never reconciled with it. A list
written in section 2 and a measurement recorded in section 12 do not meet unless something makes them, and
what made them was scheduling this row after the backend rather than during it.

### 2.9 Vsync, the deprecated enum, and the two frame-cap sites

**The first half is settled and goes to the Metal-idiomatic draft.** The incumbent writes `displaySyncEnabled`
only under an equality test against three values of a deprecated enum, and on a machine outside that set a
vsync toggle silently does nothing and says nothing. The reuse-first draft reproduces the condition, deriving
its answer from `supportsFamily:` instead of `supportsFeatureSet:`, which removes the deprecated read and
keeps the conditional. **Keeping the conditional is the part that has no defence.** `displaySyncEnabled` is a
`CAMetalLayer` property on a macOS-only backend, so there is nothing to be conditional about. M-W2 sets it
unconditionally, which is V-W2's ruling on the two Vulkan bugs applied to a third.

**The second half is a consequence neither draft connected, and it is ruled against both.** Both drafts walk
the append audit and mark `FrameCap.Resolve` and `DisplaySettings.RequiresFrameCapWarning` as sites that MUST
CHANGE, routing `MetalNative` through `IsMetal()` so the native leg does not silently lose the software frame
cap. Read the sites: both carry an explicit comment saying the equality against `Metal` is DELIBERATE, that an
appended backend falling into the uncapped arm is the RIGHT answer for `Direct3D11Native` because its present
throttles the CPU from vsync exactly as the incumbent's does, and that the question is therefore **whether
this backend's present throttles the CPU**, not which API it is.

That question is open for `MetalNative` in a way it was not for `Direct3D11Native`. `DisplaySettings`'s own
doc says the Veldrid Metal present does not throttle the CPU from vsync alone, which is why the software cap
exists. M-W2 makes `displaySyncEnabled` actually take effect where the incumbent's conditional may not have,
and M-W4 sets `maximumDrawableCount` to `FramesInFlight` with a blocking `nextDrawable` at the boundary. Those
two together may well throttle the CPU, in which case the software cap is redundant on this backend. They may
not, in which case removing it would regress a Mac client to a free run.

**So M-W3 routes both sites through `IsMetal()` and defers the ARM to measurement.** Defaulting `MetalNative`
into the Metal arm is conservative in both directions: if the native present throttles, a software cap at the
display refresh does not bind and costs nothing, and if it does not, the cap is required. Gate 5's windowed
pass reads which it is, with the vsync toggle mid-session as its instrument, and the disposition is recorded
either way. Both sites' doc comments are rewritten in the same row, because they currently assert a rationale
that this append makes incomplete.

**MEASURED at gate 5 on 2026-08-11, and the arm FLIPPED for `MetalNative`.** The native present throttles the
CPU from vsync alone, so the conservative default was the wrong arm and both sites are an equality against
`GpuBackendKind.Metal` again. The reading, its two other legs and what each one rules out are in the rollout
record (section 17), and the consequence this subsection owns is the one it opened with: the question these
sites ask is whether THIS BACKEND'S PRESENT throttles the CPU, and asked that way the answer put `MetalNative`
beside `Direct3D11Native` and `VulkanNative` rather than beside the Metal it shares an API with. `IsMetal()`
was written for these two readers and now has none, which is recorded at the predicate rather than being left
to read as an oversight, and the predicate is kept because the question it asks is still the right one for the
next site that reasons about the Metal API rather than about Veldrid's implementation of it.

### 2.10 The rollout conditions, and a gate that cannot be run

**Both drafts make `SlathRepro` a rollout condition.** The reuse-first draft adds it as a sixth condition on
the flip, calling it the repo's only windowed Metal regression guard. The Metal-idiomatic draft promotes it to
a decision row and puts it in gate 5, calling it the engine's committed windowed Metal regression check and
part of MM6's measurement.

**`SlathRepro` does not exist.** `CHANGELOG.md` records it deleted in `9.0.0`: "SlathRepro (stale one-commit
Metal bone-buffer repro, fix long shipped) deleted." It was introduced in `7.18.0` as a manual windowed repro
kept deliberately out of the solution, guarding the bone-palette array-read corruption that could not be
reproduced headless. The fix for that defect (CPU skinning on every backend) shipped in the same release and
still ships.

**So the ruling is against both, and M-RO6 says what replaces it.** A gate stated against a tool nobody can
run is worse than no gate, because it reads as coverage. Gate 5's windowed pass carries the windowed-only
defect class as an explicit checklist item instead: skinned meshes and any pipeline reading a second uniform
buffer, exercised at a window, with the tester told what the failure looks like. Rebuilding a windowed Metal
repro harness is a follow-up with a named trigger (MM6 wanting a windowed half, or a windowed-only defect
recurring), not a silent prerequisite of this phase.

**Two other rollout conditions are worth recording as settled rather than contested.** Both drafts put the
`metal-native` leg on hosted `macos-26` at the incumbent Metal leg's `fullSuite: always` tier, guest in the
`metal` family, sitting bake dispatches out. That is verified correct against `cross-platform-gpu.yml`, where
the `metal` row already carries `"fullSuite":"always"` and the workflow header records why `macos-26` is
pinned by number. And both drafts require gate 4 to TAKE its own incumbent baseline first, because #410's
reporting machine is Windows and no published Metal field number exists anywhere in this program's record. A
gate stated against a number nobody has measured cannot be read.

### 2.11 Where each prior wins outright

The rulings above do not sweep in either direction, and naming where each prior is right is worth more than
pretending otherwise.

**The Metal-idiomatic prior wins the per-draw cost argument outright (2.7).** Array setters and
`setBufferOffset:` are the whole per-draw story on this API, and the reuse-first draft missed them because the
fork's bindings do not declare them. It also wins the pipeline identity guard, the vsync fix, the MSAA
exoneration, the autorelease rule, the shader-cache mechanism, the retirement contradiction, and the MRT clear,
where its ruling was right for a reason its own evidence found and the other draft's evidence denied.

**The reuse-first prior wins the parity surfaces**, which is where a mistake fails on every golden at once.
The staging subresource layout reproduced byte for byte with a table test taken from the incumbent's own
arithmetic. The present path kept on its own command buffer, because the seam's `Present()` is a separate call
from `Submit()`, the win is one cheap object per frame, and the alternative inherits the Vulkan design's own
named limitation into the one area with zero automated coverage. The clear-arrival semantics reproduced rather
than re-derived, since a golden depends on the clear-only case. And the byte-equality parity discipline, which
2.2 makes available and which the Metal-idiomatic draft's route would have given up.

**And it wins the two findings that decide the recording model.** The vertex-stream invalidation defect and
the second defect that hides it is the sharpest reading either draft produced, and the conditional form of the
hazard-tracking decline is the recording that a future reader needs. Both are adopted verbatim.

---

## 3. Package, layering and the interop

`KhaozEngine.Gpu.Metal`, one assembly, referencing `KhaozEngine.Gpu` and `KhaozEngine.Diagnostics` and nothing
else. Target `net10.0`, NOT `net10.0-macos`, so the assembly compiles and its device-free tests run on the
Linux `ci.yml` leg and on both Windows legs, and so `KhaozEngine.Render.Tests` can reference it
unconditionally. Every entry point carries `[SupportedOSPlatformGuard("macos")]` and every
Objective-C-touching body is `[MethodImpl(MethodImplOptions.NoInlining)]` behind an `OperatingSystem.IsMacOS()`
guard.

**That apparatus is P1's rather than V-P1's, and the difference is worth one sentence.** Vulkan needed none of
it because Vulkan is not an OS-specific API. Metal is, so the D3D11 pattern applies verbatim and CA1416 makes
the compiler enforce the boundary under warnings-as-errors. The pattern is already proven in this repository
twice over: `D3D11ThreadingProbe` on the Windows side, and `MetalFrameCapture`, which lives in
`KhaozEngine.Gpu` today with `objc_msgSend` declarations and loads harmlessly on Linux and Windows because
nothing calls it there.

Guard work the package creates, all mechanical and all precedented:

- `ArchitectureTests.OptInBackends` gains `Gpu.Metal`, which then enforces
  `OptInBackends_AreNotReachableFromAnyUmbrella`.
- `ArchitectureTests.ThirdPartyHomes` gains NOTHING, which is a first in this program: this is the only backend
  with no third-party package at all. `EveryThirdPartyPackage_IsDeliberatelyMapped` is unaffected, and the
  absence is worth a comment in the test so a later reader does not add a row for symmetry.
- `KhaozEngine.slnx` gains the project, which force-adds `KhaozEngine.Tests` to the selective-test set, so the
  architecture guards run on the landing PR.
- `check-doc-versions.sh` requires a `docs/PACKAGES.md` catalog row linking `KhaozEngine.Gpu.Metal/README.md` and
  a `KhaozEngine.Gpu.Metal/README.md` shipped via `<PackageReadmeFile>`.
- `GpuPublicApiTests` extends its walk to the new assembly.
- The no-Veldrid pair in BOTH forms, the csproj read and the IL reference walk. The walk is the load-bearing
  one, because Veldrid is in the transitive closure through `KhaozEngine.Gpu` whatever the csproj declares.
- A new assertion, the Metal-specific member of that family: the backend names the cross-compile back end's MSL
  members and no HLSL member, which is the third arm of the architecture test V-S3 created.
- `docs/DEPENDENCY-SEAMS.md` gains the third instance of the out-of-package backend edge.

### 3.1 The interop layer (M-P2)

**There is no maintained managed Metal binding, and that is the whole argument.** Phase 2 took
`Vortice.Direct3D11` and phase 3 took `Silk.NET.Vulkan`, both on the reasoning that owning the BACKEND and
owning the BINDING are different things and that #420's endpoint is "no Veldrid in the graph" rather than "no
dependencies". That reasoning is unchanged and it has nothing to point at. Silk.NET ships Vulkan, OpenGL,
OpenCL, OpenAL, GLFW and SDL and no Metal. Vortice ships Direct3D, Vulkan and audio and no Metal. Apple ships
no managed binding of any kind. The candidates are a hand-rolled layer or vendoring `Veldrid.MetalBindings`.

**Vendoring is rejected by name**, on V-P2's own wording: Veldrid-derived code inside the backend built to
remove Veldrid, invisible to every guard that reads package ids, in a repository whose architecture tests
assert exactly that no Veldrid edge exists. It also brings shapes this design does not want: an
`objc_msgSend_stret` path behind a `UseStret<T>()` that always returns false, block-literal machinery M-F1
replaces, the deprecated `MTLFeatureSet` enumeration M-N3 stops asking, and not one of the array setters M-R6
requires. Reading it as the reference implementation is a different act and it is the right one, and this
document does exactly that throughout.

**So it is hand-rolled, and the mechanism is decided rather than left open.** One internal file family under
`Internal/ObjC/`, one file per Objective-C class rather than one per API surface, which is what the fork
already does and what keeps the KESIZE ratchet satisfied by construction. Three parts. A runtime shim
(`objc_getClass`, `sel_registerName`, `objc_msgSend` in the overload set the calls need, `objc_retain` and
`objc_release`) declared with `[LibraryImport]` and blittable-only signatures, source-generated with no
marshalling stub, which is also what the SYSLIB1054 analyzer requires under warnings-as-errors. A set of
readonly-struct handle types over `IntPtr`, one per Metal protocol the backend touches, so a device is not
interchangeable with a queue at compile time. And the enums, declared with the RIGHT underlying width, which
2.1 shows the vendored bindings get wrong for `MTLResourceOptions` and `MTLStorageMode`.

**What this layer needs beyond what the fork declares**, so the size is on the record: the six array setters on
`MTLRenderCommandEncoder` and their compute siblings (M-R6), `setVertexBufferOffset:atIndex:` and
`setFragmentBufferOffset:atIndex:` (M-R7), `MTLSharedEvent` with `newSharedEvent`, `signaledValue`,
`encodeSignalEvent:value:` and `waitUntilSignaledValue:timeoutMS:` (M-F1), `supportsFamily:` and
`MTLGPUFamily` (M-N3), `MTLCommandBuffer.error` with `MTLCommandBufferError` and `NSError.localizedDescription`
(M-G4), and `maximumDrawableCount` on `CAMetalLayer` (M-W4). What it does not need at all: the whole
`MTLFeatureSet` enum and `supportsFeatureSet:`, `objc_msgSend_stret`, the indirect-draw encoder methods (the
seam has no indirect draw, and the incumbent's `DrawIndirectCore` loops issuing one draw per element anyway),
and the specialization-constant path (the seam exposes none).

**The arm64 caveats, stated because they are where hand-rolled interop dies.** `objc_msgSend` must be called
through a prototype matching the method's real signature on arm64, which is what a typed-overload approach
gives and what a single variadic declaration would break. `objc_msgSend_stret` does not exist on arm64 at all,
so no stret path is written rather than one being written and disabled. `BOOL` is one byte and `CGFloat` is a
double on 64-bit. Every one of these is a row-1 spike item rather than an assertion in this document, because a
wrong ABI assumption in interop is a memory corruption rather than a compile error.

**Row 1's spike, and what fails if each answer is no.** It compiles a spike covering every ABI SHAPE this
design names, which is one representative per distinct `objc_msgSend` prototype rather than every selector row
4 will need, and runs it against a real device: the `objc_msgSend` return classes, an
`[UnmanagedCallersOnly]` completion handler firing on a real command buffer, `MTLSharedEvent`'s four members,
the array setters and the offset setters, `supportsFamily:`, and whether in-process environment mutation
reaches the validation layer (M-G3). The named fallbacks are the incumbent's delegate-and-dictionary block
shape (losing AOT-cleanliness on the completion path), a completion-counter timeline instead of a shared event
(which also removes M-P4's fifth extraction, per 2.8), per-element binds instead of array setters (losing
M-R6's whole argument and the budget test's headline marginal), and a job-level environment variable in CI plus
a documented local prefix for validation.

**The spike's answer, measured 2026-08-10 on an Apple M2 Max under macOS 26 (device `AGXG14CDevice`), is YES
to everything except M-G3.** It ran, which is the difference from phase 3's equivalent: that one could only be a
compile-time inventory, because the machine that wrote it had no Vulkan loader. `BOOL` round-trips as one byte
and `CGFloat` as a double. All three by-value struct shapes cross correctly, and between them they cover BOTH
paths the arm64 ABI has for a composite argument. The rule is that a homogeneous floating-point aggregate is at
most FOUR members: `MTLClearColor` is four doubles, so it is an HFA and rides `d0` to `d3`. `MTLViewport` is SIX
doubles, one too many to be an HFA however homogeneous it looks, so it is an ordinary composite over 16 bytes
and is passed indirectly. `MTLScissorRect` is four `NSUInteger`s, not floating point at all, so it is passed
indirectly for the other reason. Two paths, not three, and coverage is still complete. `MTLClearColor` is also
the only one whose VALUE is checked rather than only its acceptance, which matters because it is the one on the
register path: the pass clears a 64x64 target to `(0.25, 0.5, 0.75, 1.0)` with `Store`, the spike blits the
result into a Shared buffer, and the four bytes read back `(191, 128, 64, 255)` in BGRA order. Every other
by-value answer in the spike is "the device did not reject the call", which cannot separate a correctly passed
struct from one whose members landed in the wrong registers and did not happen to fault. The array setters
and the offset setters
record on both a render and a compute encoder, `NSRange` by value included. The `[UnmanagedCallersOnly]`
completion handler fires, so M-F3 stands with no delegate and no GC handle anywhere on the path, carried by a
global block literal in static native memory whose `Block_copy` is a no-op. `MTLSharedEvent`'s four members work
end to end and `signaledValue` reads back the encoded value, so M-F1 stands and M-P4's fifth extraction
candidate survives with it. `supportsFamily:` answers `Common1` to `Common3`, `Apple6` to `Apple8` and `Metal3`.
`maximumDrawableCount` round-trips on a headless `CAMetalLayer`. And the load-bearing check underneath all of
them: the single command buffer carrying every recorded call completed with status 4 and a nil error, so the
device accepted the lot. MM9 is answered as far as a spike can answer it, and the standing answer remains the
full suite on the leg.

**M-G3 answers NO, and the answer has a control behind it.** In-process `setenv("MTL_DEBUG_LAYER", "1")` ahead
of any Metal use in the process leaves the device class `AGXG14CDevice`, while the same run launched with the
variable already in the environment gets `MTLDebugDevice`. So the instrument is sound and the mechanism is not,
and row 4 takes the fallback this section names: a job-level environment variable in CI plus a documented local
prefix. Note the ordering hazard the control exposes, because row 4 inherits it: a probe run after a device
already exists can only ever answer no, so it would be measuring the ordering rather than the mechanism.

**The counterargument owed.** A hand-rolled interop layer is the single largest line-count item in a phase
whose bar is parity, and phase 3 rejected hand-rolled P/Invoke for Vulkan in as many words: thousands of lines
of struct definitions where every mistake is a memory corruption rather than a compile error. That rejection is
right and it does not transfer, because the two are not the same size. Vulkan's surface is a C API with
hundreds of structs that must be laid out byte-exactly. Metal's is an Objective-C API reached through one
dispatch function, where the surface this backend needs is roughly sixty selectors and a dozen enums, and the
struct layouts involved are `MTLSize`, `MTLOrigin`, `MTLRegion`, `MTLViewport`, `MTLScissorRect` and
`MTLClearColor`. The engine already ships Objective-C interop in `MetalFrameCapture`, so the capability is not
new. And the golden leg is a real device running the full suite on every trigger, which is the strongest
regression net any leg in this program has, so an interop defect surfaces on the next push rather than in a
field report. **An ABI error presents as a crash rather than as a wrong pixel, which is the one comforting
property of this risk.**

---

## 4. Selection, identity and wiring

### 4.1 What the two previous phases already paid for

`GpuDeviceContext` is already inverted onto `IGpuDevice`. `GpuBackendProviders` and `IGpuBackendProvider`
exist, with the second constructor, the disposal hook and the capability read off the device.
`GpuBackendProviders.IsBuiltIn` lists the four Veldrid-backed kinds, so an APPENDED kind is provider-backed by
default and `MetalNative` needs no edit there. `PreflightProvider` fixes the order so a missing registration
throws before the probe can answer false. `GpuBackendProviderMissingException.BuildMessage` was corrected in
phase 3 to state the naming convention rather than switch on the kind, so it degrades correctly for this
backend with no change at all. And the test-side seat is a static constructor on `GpuFactAttribute` in
`KhaozEngine.TestSupport.Gpu`, fired at xUnit discovery in ANY assembly carrying `[GpuFact]`, so a
`MetalBackendRegistration` sibling goes in the SAME project beside the D3D11 and Vulkan ones.

So this phase adds a REGISTRATION and re-litigates none of the wiring: `KhaozEngineMetal.Register()`, one
public entry point, called once at consumer startup, no `[ModuleInitializer]`, no reflection. **Three
templates, now proven twice each, is the phase-3 dividend arriving.**

**`IsSupported()` is a functional probe with real content (M-N4).** The incumbent's
`MTLGraphicsDevice.GetIsSupported` checks the OS platform, then either counts `MTLCopyAllDevices` or creates
the system default device, wrapped in a bare `catch` that answers false. That is the FLOOR. On top of it the
probe reads four things, each cheap here and expensive anywhere later:

- a device exists and reports a name, which is what `GpuCapabilities.DeviceName` parity depends on.
- `supportsFamily:` reports at least the Apple or Mac family floor section 5 pins, so a machine below it
  answers false rather than crashing on frame one.
- the device's minimum constant-buffer offset alignment is at or below 256, which M-M3's stride depends on and
  which is the one number that would silently corrupt every ring bind if a future device raised it.
- `supportsTextureSampleCount:` answers for at least 1, which is what M-C3's limit read walks.

**The third read names a property Metal does not have, and row 2 measured that rather than discovering it in
row 8.** `MTLDevice` responds to neither `minimumConstantBufferOffsetAlignment` nor
`minimumBufferOffsetAlignment` on macOS 26.6, which is exactly why the incumbent hardcodes
`MetalFeatures.IsMacOS ? 16u : 256u` rather than asking: Metal's constant-buffer offset rule is a feature-table
fact and not a runtime query. So the shipped probe asks for the real property through `respondsToSelector:`
first, which costs nothing and reads it the day a macOS ships one, and otherwise falls back to
`minimumLinearTextureAlignmentForPixelFormat:`, which IS a device-reported buffer-offset alignment. It reads 16
on an Apple M2 Max, agreeing exactly with the number the incumbent hardcodes for macOS, so two independent
statements of it agree. The requirement over it is also stated as DIVISIBILITY rather than as "at or below
256": every real device reports a power of two so the two forms agree today, and what M-M3 actually needs is
that its 256-byte stride is a multiple of the device's minimum.

It must never throw. A machine with no Metal device answers false and routes through `AfterFallback` as
`FallbackAfterFailure`. Phase 3's corrected-in-flight lesson is inherited without re-deriving it: CREATION
consults this probe BEFORE creating, so a machine-level refusal is always a `NotSupportedException` naming what
is missing, a missing REGISTRATION still throws its own exception, and the creation-time
`InvalidOperationException` narrows to the genuinely surprising case its message describes. The probe is
memoized on the provider instance, whose lifetime is the registration's.

### 4.2 The `GpuBackendKind` append audit, third time

The audit is a TEST (`GpuBackendKindAppendAuditTests` and its Vulkan sibling), which is what made the second
append a diff rather than a re-derivation and makes this one a diff again. Appending `MetalNative = 6` touches
the sites the corrected phase-3 record enumerates. **Three answer differently from BOTH previous appends and
all three degrade SILENTLY**, which is the highest silent-degradation count of the three phases and is the
reason this section is not a formality.

| Site | `VulkanNative`'s answer | `MetalNative`'s answer |
|---|---|---|
| `GpuDeviceContext.LogThreadingCaps` | No change, it gates on `IsDirect3D11()` | No change, same reason. No `D3D11_FEATURE_DATA_THREADING` analogue exists |
| `D3D11ThreadingProbe.IsApplicable` | No change | No change. `ThreadingCaps` and `ThreadingProbeFailure` are both null, which the record documents as "there was nothing to ask" |
| `CreateWindowed` and `CreateHeadless` switch expressions | Rides the existing explicit throwing arm | Same. Verify the message still names the provider registry generically, which phase 3 already made it do |
| `GpuBackendSelector.ToVeldrid` | Explicit throwing arm | Same, one more arm |
| `GpuBackendSelector.TryParseBackend` | Two tokens added | Add `metal-native` and `mtl-native`, in the whole-token style both previous appends used so a typo'd suffix gets the `UnrecognizedOverride` diagnostic rather than a silent run on the incumbent |
| `GpuBackendSelector.RecognizedTokens` | Read by the unrecognized-override WARN, pinned by the audit test | Add both tokens. The audit test asserts every listed token parses and every kind is listed, so this cannot be missed |
| `GpuBackendSelector.IsBackendSupported` | Route to the provider's probe | Same. Veldrid cannot answer for it |
| `GpuBackendSelector.ProbeOS` | Unchanged until the flip, and the flip means LINUX | Unchanged until the flip, and **the flip means macOS**, which is the fleet's development platform (section 17) |
| `GpuBackendSelector._windowCandidates` | Unchanged until default-ready | Same. A player does not choose an implementation |
| **`Windowing/FrameCap.Resolve`** | Falls into the uncapped arm, correct by default, recorded because it is #380's arm | **MUST CHANGE, and it is silent.** It applies a real software frame cap only on Metal plus vsync, so `MetalNative` falls into the uncapped arm and a native windowed run loses the cap the incumbent run has. Route through `IsMetal()`, and **2.9 rules that the ARM is a gate-5 measurement rather than an assumption**, with the Metal arm as the conservative default. (**Gate 5 measured it, 2026-08-11, and the answer is the UNCAPPED arm after all**: the native present throttles the CPU from vsync alone, so the site is an equality against `GpuBackendKind.Metal` again. The conservative default was still the right way to hold it, because reaching that answer took a windowed session nobody could run at append time) |
| **`Windowing/DisplaySettings.RequiresFrameCapWarning`** | Same shape, same arm | **MUST CHANGE, same shape, same silence, same 2.9 ruling.** Both sites' doc comments assert the equality against `Metal` is deliberate, and both are rewritten in the same row. (**Flipped with its pair at gate 5**, and the audit's every-backend row is what holds them together: the warning tells a consumer to set a cap precisely when the default would not supply one, so a flip landing at one site only is the failure it catches) |
| `GoldenCompare`'s two filename sites | Both route through `GoldenBackendToken` | Both, mapping `MetalNative` to `metal`. The switch has no discard arm and throws, and the audit test turns a missed mapping into a device-free red |
| `VeldridMap.SupportsCompletionFences` | Not an append site, answers true for Vulkan | Not an append site, and worth naming: it answers true for `GraphicsBackend.Metal` already, which is why M-F4 is parity rather than the upgrade it was on D3D11 |
| **`VeldridGpuDevice`'s Metal frame-capture gate** | Unaffected | **MUST CHANGE, and it is the third silent one.** It gates a `MTLCaptureManager` capture on `Backend == GpuBackendKind.Metal`, so a native run arms nothing and a diagnostic capture silently produces no trace. M-G5 gives the native backend its own capture path, which is better than widening the gate: it owns the queue, so the reflection into Veldrid's private `_commandQueue` field is unnecessary there |
| `GpuBackendProviderMissingException.BuildMessage` | Fixed generically in phase 3 | No change, and that is the fix paying out |
| `GpuDeviceContext.LogSelection`'s token list | Reads `GpuBackendSelector.RecognizedTokens` | No change, and that is the second phase-3 fix paying out |
| `GpuDeviceContext.CreateOrFallBack` | Correct by default | **Correct by default and the reasoning differs again, so it is recorded.** On macOS `ProbeOS` returns `Metal` while the request is `MetalNative`, so they differ and the request routes through the functional probe. A Mac whose native creation fails falls back to Veldrid Metal and reports `FallbackAfterFailure`, while a missing REGISTRATION still throws. The soak depends on telling those apart in a log line |

`GpuBackendKinds.IsMetal()` is added beside its two siblings (M-I5), and unlike `IsVulkan()` it has readers on
day one. Three of them, and all three are in the table above.

---

## 5. Device, queue and lifecycle

One `MTLDevice` and one `MTLCommandQueue`, both created under `GpuDeviceContext._lifecycleGate`, which stays.
No process-wide instance object exists on Metal, so V-N1 has no analogue, and the gate is not this backend's to
remove: it also covers disposal.

**Device selection (M-N1).** `MTLCreateSystemDefaultDevice()` is the default, which is what the incumbent does
and what keeps `GpuCapabilities.DeviceName` parity satisfiable by construction. `KE_METAL_DEVICE` accepts an
index into `MTLCopyAllDevices()`, a name substring, or one of `discrete`, `integrated` and `low-power`, with a
named-but-absent device producing a WARN plus the default path rather than a hard failure. Any substitution is
LOGGED, so a soak session can tell a substitution from a selection. Phase 3's 2.9 argument is unchanged:
changing which GPU the engine runs on is a user-visible change unrelated to swapping the backend, it breaks
`DeviceName` parity in a design demanding zero capability differences, and it puts a second variable into the
one gate that must isolate the swap. Preferring a discrete GPU on a dual-GPU Mac is a follow-up with its own
change note.

**CI pins nothing (M-G2), and that is a deliberate difference from both other backends.** Both Windows legs
pin `KE_D3D11_ADAPTER=warp` and both Linux legs pin `KE_VULKAN_DEVICE=llvmpipe` because each guards AGAINST an
accident: a paravirtual adapter appearing, an ICD manifest moving. A hosted `macos-26` runner has exactly one
device and no accident available, so a pin could only produce false failures. The integrity hole those pins
close is closed here by the workflow pinning `macos-26` by number rather than to `macos-latest`, which its own
header already records as being so an image promotion cannot silently move the GPU under a golden gate.

**One queue (M-N2).** `MTLCommandQueue` is documented thread-safe, which is what makes M-W8's lock-free
recording true. Command buffers execute in ENQUEUE order on a queue, and `commit` enqueues if the buffer was
not already enqueued, so committing under `_submitLock` makes SUBMIT ORDER the observable order by
construction, which is the seam's contract, with no `enqueue` call at `Begin` and no second queue. `enqueue` at
`Begin` is the alternative and it would let submits proceed without the lock, and it is declined for v1 because
nothing asks for it and it makes the order depend on `Begin` rather than on `Submit`, which is not what the
seam documents.

No second queue and no async compute. #534's argument transfers with no modification and the FFT ocean
(`OceanFftProducer`) is the same named consumer: a second queue needs `MTLSharedEvent` cross-queue signalling
and its own submit lock, for a renderer whose uploads are megabytes at load time and whose compute is one chain
already gated by the seam's rule 2. The Metal-specific note worth adding to that issue is that Metal's
cross-queue story is cheaper than Vulkan's queue-family ownership transfers, so the follow-up is smaller here,
and it still has no consumer.

**Capability floor (M-N3).** New reads use `supportsFamily:` for `MTLGPUFamilyApple*`, `Mac2` and `Metal3`.
The incumbent's `MTLFeatureSet` enumeration is not reproduced for new questions, because `supportsFeatureSet:`
has been deprecated since macOS 10.15 and because `MTLFeatureSupport.MaxFeatureSet` feeds two fragile reads:
the vsync equality test M-W2 removes, and `IsMacOS`, off which the incumbent derives its uniform-buffer
alignment (`MetalFeatures.IsMacOS ? 16u : 256u`) and its sampler border colour. **PARITY surfaces are the
exception** and reproduce the incumbent's own question, which is M-C3 and section 14, because a parity surface
that asks a different question is a parity failure by construction whatever the new question's merits.

**Autorelease discipline (M-N5).** Metal's factory methods return autoreleased objects. The incumbent wraps
four sites in `NSAutoreleasePool` and does not wrap others, which is the shape that accumulates under a frame
loop. The rule here is that every public entry point which can create an autoreleased object wraps its body,
enforced by a device-free architecture test over the type graph rather than by review, in the shape V-D2 used
for descriptor-pool unreachability.

**Teardown (M-F6).** Drain the timeline first, then flip the liveness token inside the lifecycle lock, then
release the queue and the device. The incumbent already calls `WaitForIdle` first, which is the half phase 3
had to correct on Vulkan, so this is reproduction rather than repair. The `DeviceLiveness` latch is X3 and
V-F10's, reproduced exactly: that is about the ENGINE's teardown order rather than about Objective-C
refcounting, so M-H3's absence of a retire list does not touch it.

---

## 6. Command recording

### 6.1 The list, the buffer and the encoders (M-R1 to M-R3)

`MetalCommandList : IGpuCommandList`, encoding at record time. There is no op stream, no second driver, no
`KE_METAL_RECORD` and no M1-analog A/B. An `MTLCommandBuffer` between `commandBuffer()` and `commit()` is a
driver-encoded command stream and the encoders write into it directly, so a managed op stream in front of it
would encode twice, allocate once more, and move the driver-side encode inside the submit lock, which is the
one serialised point in the frame. Phase 2's section 16 predicted this before either phase-3 draft existed,
phase 3 confirmed it, and Metal gives no new reason to revisit it.

- `Begin()` takes a command buffer from the queue, retains it, and resets the recorder's tracked state:
  framebuffer, both pipelines, both dirty arrays, the pending-clear array, the vertex-stream records, the
  index-buffer record, and the viewport and scissor marks. It additionally waits on the ring's frame slot.
- Encoders are opened lazily and exactly one is open at a time, which is Metal's own rule rather than a policy
  this design invents. Three helpers own the transitions and every command routes through one of them
  (`EnsureRenderEncoder`, which may return false only on a genuine framebuffer failure per M-W5's orphan-target
  rule, `EnsureBlitEncoder` and `EnsureComputeEncoder`), plus their three `EnsureNo*` counterparts.
- `End()` closes any open encoder, flushing pending clears through a begin-and-end pair if there were any and
  no draw came (M-A3).
- `Submit` encodes the timeline signal (M-F1), adds the completion handler that reads `status` and `error`
  (M-F2), and commits, all under `_submitLock`.

**A drawable frame can commit before its explicit Submit (#1682).** The first drawable resolution commits
the offscreen prefix without a timeline signal, then continues on a second buffer on the same queue. The
frame keeps one ring segment and staging slot. The final buffer alone signals and releases them. Committed
prefix CPU ranges are immutable through final completion. An abandoned prefix quarantines its slot rather
than assigning a signal nothing will produce. [Frame submission](../METAL-FRAME-SUBMISSION.md) owns the
write-path inventory, mapped-pointer rule and encoder-boundary details.

**There is no command-buffer pool to reset (M-R2).** Vulkan needed `FramesInFlight` `VkCommandPool`s per list
because a command buffer's memory is the pool's and a pool cannot be reset while its buffers are in flight.
Metal's queue owns that allocation and hands out a fresh buffer each time, and there is no reset, no pool
object and no allocator to choose between. So the `FramesInFlight` gate exists here for exactly ONE reason, the
uniform ring's segment recycling, and it lives on the ring's acquire alone. `BackpressureStallCount` therefore
means one thing on this backend where it means two on Vulkan, which is a simplification worth stating because
that member's doc comment now carries both meanings.

**The queue's own bound is named rather than assumed away.** `MTLCommandQueue` has a maximum number of
UNCOMMITTED command buffers and `commandBuffer` BLOCKS when it is reached. That is a real bound with a real
block and it is not the ring's. Two things keep it out of reach rather than relying on it: `Begin` waits on the
ring's frame slot first, which bounds how far ahead the frame loop can get, and a device-free test asserts the
backend never holds more uncommitted buffers than `FramesInFlight` plus one, the one being the present buffer
M-W6 keeps. A blocked `commandBuffer` would present as a frame-loop stall with no counter attached, which is
the shape section 16 exists to keep off the list.

**Row 7's headless floor for `KE_METAL_FRAMES_IN_FLIGHT` is 1, not the Vulkan variable's 2, and the difference is
derived from the paragraph above rather than a constant drifting.** V-M3's floor is 2 because at 1 every Vulkan
list would own ONE command pool, so every `Begin` would advance onto the slot it had just used and wait for its
own previous record to finish on the GPU: a synchronous round trip per RECORD rather than a frame of latency,
and a capture taken there would measure the drain rather than the pipeline. That argument needs a per-list pool
ring and M-R2 removes it, so what is left at 1 here is the shape phase 2 already calls its honest degenerate
case: one frame of latency, one stall per frame, and a configuration that proves the backpressure counter
counts something real. The headless ceiling stays 16 and the default stays 3.
Presenting devices accept only 2 or 3 because M-W4 uses the same depth for the ring and
`CAMetalLayer.maximumDrawableCount`, whose supported counts are 2 and 3. Device creation knows the host
before allocating the ring, and swapchain attachment is private to that creation path. An environment
override outside the device's range WARNs with the range and uses the default, without clamping.
A programmatic `FramesInFlight` outside the range throws `ArgumentOutOfRangeException` carrying
`FramesInFlight` as `ParamName` and the rejected setting as `ActualValue`. The device-free present
boundary independently refuses an unsupported drawable count before configuring the layer, carrying
`maximumDrawableCount` as `ParamName` and the count as `ActualValue`
([#1549](https://github.com/APKiwiOrg/KhaozEngine/issues/1549)).

**Concurrent recording (M-R3).** N lists record concurrently and genuinely, because each holds its own command
buffer and its own encoders, and **this design has no shared record-time state at all**: no layout tracker
(M-H3), no barrier batch, no device state cache. That is V-R4's property obtained from Metal's own object model
rather than from a barrier design. The PORTABLE seam contract stays at one open recording per device, and
`IGpuCommandList.Begin`'s XML doc gains a Metal sentence naming the property that makes it true here, in the
shape the Vulkan sentence already has. That doc currently says the same code "on Metal" is a half-recorded
frame or a corrupted one, which is true of the Veldrid Metal leg and becomes false for this backend on the day
it ships, so the edit is owed rather than optional. And the same decay warning applies for the third time:
`OpenListTrackingGpuDevice` passes trivially on this leg and is NOT evidence about this backend.

### 6.2 Encoder-scoped state, the fact everything else follows from (M-R4)

Metal's argument tables, bound pipeline state, viewport and scissor are properties of the ENCODER rather than
of the command buffer. Ending a render encoder discards all of it. The incumbent already behaves this way and
it is not a choice either implementation makes.

**And the incumbent's version of it is incomplete, which is 2.1's finding.** `EndCurrentRenderPass` sets the
pipeline-changed flag, clears the active-set array and re-marks the viewport and scissor, and does NOT clear
`_vertexBuffersActive`. It is saved only by a second defect: `PreDrawCommand`'s vertex-buffer loop issues
`setVertexBuffer` when the flag is false and never sets it true, so the cache is permanently cold and every
stream is re-bound on every draw. **Porting the redundancy tracking without porting the invalidation ships a
corruption no golden would catch**, because the goldens do not restart a render pass mid-scene.

So M-R4 invalidates EVERYTHING at an encoder boundary: pipeline state, cull mode, front face, fill mode, blend
colour, depth-stencil state, depth clip mode, stencil reference, every argument-table entry, the viewport, the
scissor, every vertex stream and the index buffer. The device-free test is written BEHAVIOURALLY rather than as
a state assertion: record a draw, force an encoder end through a blit, record a second draw, and assert the
second draw re-issued its vertex-stream binds. It fails on the corruption rather than on the bookkeeping.

Three consequences the design is built around.

1. **The dirty model is encoder-scoped**, so re-activation at the first draw after any encoder boundary is
   mandatory, and a device-free test asserts it, because "we re-activated when we did not need to" and "we
   failed to re-activate when we did" are both invisible in a green suite otherwise.
2. **A record-time blit is expensive out of proportion to what it copies** (2.1), which is the ring's whole
   motivation.
3. **Encoder boundaries are a first-class thing to count**, which is why M-T2's budget sink counts them
   alongside argument-table writes and draws. Neither prior phase has this call class because neither API has
   it.

### 6.3 The schedule (M-R5 to M-R9)

1. `SetGraphicsResourceSet(slot, set)` and its dynamic-offset overload RECORD ONLY, into a per-slot record of
   `(set, engineDynamicOffset)`, marking the slot dirty when either differs from what is recorded. Two states.
2. `Draw`, `DrawIndexed` and `Dispatch` flush every dirty slot through the pre-command hook, then issue.
3. The flush assembles, per (kind, stage), a contiguous range of argument-table indices from the dirty records
   and emits ONE array call for it (M-R6). A full activation of the engine's model set is one buffer call, one
   texture call and one sampler call on the fragment stage plus one buffer call on the vertex stage.
4. A slot whose only change is its dynamic offset emits ONE `setVertexBufferOffset:` or
   `setFragmentBufferOffset:` per VISIBLE stage (M-R7), which is the shadow pass's shape thousands of times a
   frame.
5. `SetPipeline` on the pipeline already bound does nothing (M-R8). Otherwise it binds and then invalidates
   recorded slots only where the incoming program's INDEX TABLE differs from the outgoing one's (M-R9).
6. A slot whose recorded set has gone null is skipped.
7. Repeated dirty marks between two draws collapse to one flush, which falls out of an array of slots rather
   than a list of binds. Phase 2's rule 8 is the same requirement for the same reason.
8. Any encoder boundary invalidates everything (M-R4).

**The pipeline-state block.** A pipeline change drives one block of calls (`setRenderPipelineState`,
`setCullMode`, `setFrontFacing`, `setTriangleFillMode`, `setBlendColor`, and when the framebuffer has a depth
target `setDepthStencilState`, `setDepthClipMode`, `setStencilReferenceValue`), reproducing the incumbent's
`PreDrawCommand` INCLUDING the depth-target guard. The guard is not cosmetic: `setDepthStencilState` with a
null state on a pass with no depth attachment is a validation error under `MTL_DEBUG_LAYER`, which M-T7 arms on
every run.

**Corrected at row 11: that block is EMITTED by row 14 and DECIDED by row 11, and the split is forced by the
deferred begin rather than chosen.** Row 11's cell in section 18 names the depth-stencil state and its guard,
and row 12's `MTLRenderCommandEncoder` header predicts that row 11 adds the setters. It does not, for a reason
that only appears once M-A1 is in place: the block goes into a RENDER ENCODER, and under the deferred begin no
encoder exists until the pass begins at the first draw, so at the moment `SetPipeline` is called there is
nothing to write to. The guard's own condition makes the same point from the other side, since it asks about the
BOUND FRAMEBUFFER, which the pre-draw flush knows and `SetPipeline` does not. So row 11 ships every DECISION the
block makes, in a form a device-free test reads (`MetalPipelineState` carries the resolved values,
`MetalGraphicsPipeline.DepthStencilState` is nil exactly when the pipeline declares no depth output, and
`MetalPipelineBinding.NeedsGraphicsStateBlock` answers whether the block has reached the current encoder), and
the eight selectors land with their caller. A prototype added a row early is an Objective-C declaration nobody
has ever executed, which is the rule that file's own header states.

**And at row 14, the same correction applies to the COMPUTE block, which row 11's cell also implied it owned.**
`-setComputePipelineState:` goes into a COMPUTE encoder, and under M-A1's deferred begin there is no encoder at
the moment `SetComputePipeline` is called either, so it lands with the dispatch. It is one call rather than the
render block's five to eight, because a compute pipeline has no rasterizer state, no blend colour and no
depth-stencil state to go with it, and `MetalPipelineBinding` already carried its stamp pair from row 11.

**Row 14 also settled WHERE the guard's condition is read, and made the block a VALUE so it can be read without a
device.** `MetalGraphicsStateBlock.For(pipeline, framebufferHasDepth)` resolves the whole block, and the guard is
the framebuffer's ALONE, which is the incumbent's own condition and not the one a reader expects: a colour-only
pipeline drawing into a framebuffer that HAS depth is sent `-setDepthStencilState:` with the nil state object row
11 creates for it, which Metal reads as its own default. Reproducing that matters because the 36 committed
goldens were baked through it, and a backend that skipped the call for a nil state would leave the previous
pipeline's depth test in force. With the block a value, both directions of the guard are a plain `[Fact]` rather
than something `MTL_DEBUG_LAYER` is the only witness to.

**Vertex streams get a cache that is actually maintained.** `SetVertexBuffer(slot, buffer, offset)` marks the
stream dirty when the buffer or the offset differs, and the flush issues one `setVertexBuffer` per dirty
stream, invalidated wholesale by M-R4. The incumbent pays one per stream per draw unconditionally (2.1), so the
native per-draw marginal is strictly LOWER and the budget test freezes the lower number. **That marginal is a
REGRESSION target rather than a parity target**, and it is worth naming: a future change reintroducing the
unconditional bind is a red test rather than an invisible cost.

**Corrected in place at row 13, on two points about the streams.** First, the flush issues one
`setVertexBuffers:offsets:withRange:` per contiguous RUN of dirty streams rather than one `setVertexBuffer` per
stream, and it does so through the same array setter the resource buffers use, which is why `IMetalEncoderSink`
has no vertex-stream member of its own. A vertex stream IS a `[[buffer(n)]]` binding of the vertex stage, pinned
at the top of that space by M-B2 while the resource buffers grow from 0 upward, so the two runs come from
opposite ends and cannot overlap. Two dirty streams are therefore ONE native call, which is lower again than
this paragraph's own number. Second, the row split: the CACHE and its invalidation are row 13's, because 6.2 is
explicit that porting the tracking without the invalidation ships a corruption no golden reaches, so the two
cannot land in different rows. The seam member `SetVertexBuffer` that feeds it is row 14's. `MetalEncoderMark`'s
own header put the whole thing on row 14 and is corrected to match. There is no index-buffer record on this
backend at all, because Metal takes the index buffer in the draw call rather than binding it beforehand.

**And M-B2's numbering is a shared TYPE rather than a subtraction written twice**, which is 8.3's own
requirement made mechanical: `MetalVertexStreamIndex` carries the top index, the per-slot mapping the flush's
`setVertexBuffers:` index reads, and the floor row 11's no-collision assertion compares an emitted index
against. 8.3 says the index only has to agree between the `MTLVertexDescriptor`'s layout index and the
`setVertexBuffer` index, both of which this backend owns, and a device reports nothing at all when they
disagree, so the one place they can be spelled is the place they are both read from.

### 6.4 The budget seam (M-T2)

The device-free budget test needs a seam, and the interop layer's calls are static P/Invoke. The seam is a
narrow `IMetalEncoderSink`, generic-constrained to a struct so the JIT monomorphizes it away exactly as the
D3D11 emitter and the Vulkan `IVkCmdSink` are, covering exactly three call classes:

- **Argument-table writes**: the array setters and the offset setters, split by stage.
- **Draws and dispatches.**
- **Encoder boundaries**: the begin and end of each encoder kind.

Everything else goes straight to the interop layer with no indirection, because none of it scales per draw:
clears (which are descriptor fields rather than calls), copies, mip generation, resolves, and the
pipeline-state block. Phase 3's row-12 correction is inherited rather than rediscovered: a device-free
assertion about an EMISSION needs a line to interpose on, so the render-encoder begin and end pair and the
viewport and scissor setters sit on their own plain-handle `IMetalRenderApi`, and nothing on that seam is
frozen as a marginal.

**Corrected at row 7: the ENCODER BOUNDARY emits through `IMetalEncoderSink`, and only the setters stay on
`IMetalRenderApi`.** The paragraph above places the render-encoder begin and end pair on the plain-handle seam
by analogy with phase 3, where `vkCmdBeginRendering` is deliberately NOT on the counted seam because nothing
about it scales with draw count. That analogy does not carry, and the reason it does not is M-T2 itself: on
this API the boundary IS a counted class, named in M-T2 and bolded in row 7 of the breakdown, precisely because
it is the thing a record-time upload multiplies. A class that is counted has to be EMITTED through the seam the
budget is frozen over, or the budget counts what a recorder reports rather than what it emits, which is the
exact weakness this paragraph's own sentence about interposition warns against. So all three encoder kinds'
begin and end sit on `IMetalEncoderSink`, and `IMetalRenderApi` keeps the viewport and scissor setters, which
is the half of this paragraph whose reason does carry (7.3 owes three device-free assertions about those
emissions and none of them is a marginal).

One consequence is worth stating, because it is the one place this backend uses a sink both ways. The
per-draw classes are consumed through `where TSink : struct, IMetalEncoderSink` so the JIT monomorphizes them,
exactly as M-T2 asks. The boundary is reached by the encoder lifecycle through a plain interface field, because
the seam members that cause a transition (`SetFramebuffer` among them) are `IGpuCommandList` members that
cannot be generic, and making the command list generic over its sink would put the sink type in the signature
of every type that holds a list. One virtual call per PASS is not the cost the struct constraint exists to
avoid. It does mean every sink implementation must be a readonly struct whose mutable state sits behind a class
reference, which is already the emitter rule both siblings enforce, and which is load-bearing here for a reason
they do not have: a sink with a mutable field would count boundaries into the boxed copy and draws into the
by-ref one.

**Corrected at row 14: HOW the by-ref one is obtained, which this section leaves open and which has exactly one
answer under its own two rules.** The list holds the sink boxed and may not be generic over it, so each command
type-tests the field back to the shipped `MetalEncoderSink` and hands the generic body either that or a
`MetalRelayEncoderSink` wrapping the interface. On the shipped path the test hits, `TSink` is the real sink, and
a draw carries no interface dispatch at all, which is what this section asks for. On a test path the relay costs
one virtual call per emission, on top of a fake that is already writing to a list. The two shapes that avoid the
fork are both worse: making the list generic is the thing this section forbids, and routing everything through
the relay would put a virtual call per EMISSION on the shipped hot path, which is the cost the struct constraint
exists to avoid. The fork repeats at each entry point and the pre-command ORDER does not, which is the split that
matters, and the reason is narrower than row 14's first draft of this paragraph claimed. What is STRUCTURAL is
that the fork cannot be SKIPPED: the boxed field cannot satisfy `where TSink : struct`, so an entry point that
tried to hand the sink straight to the generic body does not compile. Writing only the native arm and leaving the
relay one off DOES compile, and it is caught at RUNTIME by the device-free rows, which drive a fake sink and
therefore take exactly the arm that would be missing. A missing step in the ORDER is caught by neither, which is
the actual asymmetry: it renders a wrong picture.

**And the seam gained ONE Objective-C enum, which narrows a rule rather than breaking it.** `IMetalEncoderSink`'s
header said nothing on it names an Objective-C type. The draws cannot honour that: the topology is an ARGUMENT
to `-drawPrimitives:` on this API, where Direct3D 11 sets it on the input assembler and Vulkan bakes it into the
pipeline, and a five-member enum has no total plain-value spelling the way a two-member index width has (which
is why row 13's `sixteenBitIndices` is a `bool` and this is not). Declaring a duplicate backend enum to shadow
`MTLPrimitiveType` would be a second thing to keep in step with the first for no gain. The rule's own reason
survives: an enum is a plain number, a fake names it on Linux with no Metal loaded, and nothing on the seam is an
`MTLBuffer`.

**Aiming this at either neighbour's call classes would have been the mistake, twice over.** D3D11's fan-out
class is one call per resource per stage through an array setter. Vulkan's is per-draw descriptor set
allocation and per-draw `vkUpdateDescriptorSets`, and Metal allocates no descriptor of any kind. Metal's is
argument-table writes AND an encoder boundary per record-time upload, and the second has no analogue anywhere
else in the program. A budget ported from either predecessor would pass green while a record-time
`UpdateBuffer` split the encoder a thousand times a frame.

### 6.5 What is not here

No parallel render command encoders: the seam has no sub-list concept and multi-threaded recording is not a
shipped feature (W5's position, unchanged for the third time). No indirect draws: the seam has no indirect
draw and the incumbent's `DrawIndirectCore` loops issuing one draw per indirect element anyway, which is not
what the API is for. No `commandBufferWithUnretainedReferences`: it removes exactly the retain M-H3 depends on
for safe mid-flight disposal, in exchange for a retain-release pair per referenced resource, and taking it
would put back the retire list this design does not need.

---

## 7. Passes, clears and the viewport

### 7.1 The deferred begin (M-A1 to M-A5)

State per list: the bound framebuffer, a pending clear value per colour attachment plus one for depth and
stencil, and whether a render encoder is open.

- `SetFramebuffer(fb)`. If an encoder is open, end it. If the OUTGOING framebuffer had pending clears and no
  draw happened, force a begin-and-end pair to flush them (M-A3, and the incumbent forces exactly this in
  `SetFramebufferCore`). Record the new framebuffer, clear the pending array, mark the viewport and scissor for
  emission (M-A6).
- `ClearColorTarget(i, rgba)` and `ClearDepthStencil(d)`. If no encoder is open, store the value as pending,
  which becomes `loadAction = Clear` with that clear value on **attachment `i`** (M-A2). If an encoder IS open,
  end it and store the value as pending, which is what the incumbent forces through its `EnsureNoRenderPass`
  call in `ClearColorTargetCore` and is the behaviour a golden may depend on.
- First draw. Build the `MTLRenderPassDescriptor` from the framebuffer: per colour attachment,
  `loadAction = Clear` with the pending value if there is one and `loadAction = Load` otherwise, and
  `storeAction` set explicitly from the pass owner's per-attachment intent, defaulting to Store (M-A4). Depth and stencil the
  same, with the stencil attachment populated only when the depth format carries stencil, which is the
  incumbent's `FormatHelpers.IsStencilFormat` guard. Open the encoder, emit the viewport and scissor if marked,
  then the draw.
- `End()`, or any command illegal inside a render encoder (M-A5): end the encoder, flushing pending clears
  through a begin-and-end pair if there were any and no draw came.

**Metal's render pass descriptor is what phase 3 had to reach dynamic rendering to get**, and it has carried
load and store actions since Metal 1. `MTLRenderPassDescriptor`'s per-attachment `texture`, `loadAction`,
`clearColor` / `clearDepth` and `storeAction` map onto `VkRenderingAttachmentInfo`'s `imageView`, `loadOp`,
`clearValue` and `storeOp` almost member for member, so V-A1 through V-A6 port with Metal nouns and no
argument. That is #531's prediction about Metal and Vulkan mapping onto each other holding up.

**Addendum, at row 12: the schedule keeps NO "is a pass open" flag, and the state list above is one item
shorter for it.** The state this section names is the framebuffer, the pending clears, and "whether a render
encoder is open". The Vulkan sibling can hold the third as a bool because `vkCmdBeginRendering` and
`vkCmdEndRendering` are the only two things that can change it. Here they are not: a record-time `UpdateBuffer`
large enough to take the staging path opens a BLIT encoder (M-M8), which ends the render encoder without the
schedule being told, and 2.1 is the whole section about how ordinary and how expensive that is. A duplicate flag
would then claim a pass was open while the encoder underneath it had gone, and every draw after it would record
into a dead handle, which is a corruption no golden reaches because the goldens do not upload mid-pass. So the
question is asked of `MetalEncoderScope.Open`, the one owner of every transition, and the answer cannot be stale
by construction. The same fact makes the viewport and the scissor `MetalEncoderMark` EPOCH STAMPS rather than
dirty bools: both are encoder state (M-R4), so a pass split by a blit and reopened owes both again with nothing
about the framebuffer having changed, and a stamp answers that for free where a bool would need every path that
ends an encoder to remember to set it.

**Second addendum, at row 12: the flush stays at the incumbent's TWO forcing sites, not at every illegal
command.** The fourth bullet above puts the clear-only flush on `End` "or any command illegal inside a render
encoder", which is the Vulkan sibling's shape read across. 2.1's evidence says the incumbent forces it at
exactly two sites, `SetFramebufferCore` and `End`, and M-A3 says the case is reproduced because a golden
depends on it, so those two are what row 12 takes. Flushing on a dispatch or a copy as well is a SUPERSET: it
costs an encoder pair that M-T2's budget counts, and the only observable difference it buys is for a dispatch
that samples the attachment between a clear and the next draw, where the incumbent would read the uncleared
contents. Parity is the bar, so the superset is not taken. M-A5's own invariant is untouched and needs no member
on the schedule at all, which is the third thing this section did not predict: every command illegal inside a
render encoder opens a DIFFERENT encoder kind, each of those goes through `MetalEncoderScope`, and that type
ends whatever is open as its first act. The invariant is therefore already enforced for callers rows 13 and 14
have not written yet, and what row 12 owes is that the schedule OBSERVES the result rather than contradicting
it, which is the first addendum.

**Third addendum, at row 12: a nil DESCRIPTOR and a nil ENCODER are the same outcome by two different paths.**
M-W5's orphan case is about `renderCommandEncoderWithDescriptor:` answering nil, and the first implementation
ran both through it. That is wrong in one direction: the selector's argument is nonnull, so handing it a
descriptor Metal refused is undefined rather than a refusal it reports back. The device-free row that found it
had a fake obligingly returning a perfectly good encoder for a nil descriptor, which is exactly how this would
have reached the leg. Both now answer the same thing to the caller (a draw that goes nowhere, with the pending
clears still owed and the frame still counting) through two separate arms.

**And row 12's review moved the guard down and closed the fake, because the arm above protects only the caller
that has it.** The schedule's nil-descriptor return was the whole of the protection, and it lives one level
above `MetalEncoderScope`, which is the one owner of every transition and the type row 15 and every later row
inherit. So `EnsureRenderEncoder` now REFUSES a nil descriptor by name (an `ArgumentException`, because it is a
caller bug rather than a framebuffer failure, and the schedule's return is the one legitimate handling of a
descriptor Metal would not build), and `FakeMetalEncoderSink` asserts the same contract, so the obliging fake
this addendum describes is gone rather than merely routed around. Both have device-free rows. The two nil cases
still answer the caller the same thing through separate arms, which is unchanged.

**Fourth addendum, at row 15, correcting the addendum above and row 14's handoff in the same breath: M-W5's
orphan case does NOT reach either nil arm, and the frame's draws do NOT go nowhere.** Both readings treated
"the drawable came back nil" and "the encoder came back nil" as the same event, and 11.2 says the opposite in
as many words: the wrapper is repointed at a device-owned orphan TARGET, and the frame "records, submits and
completes exactly like any other frame, and only its present is skipped". The orphan target is a real
`MTLTexture` at the current drawable size, so the descriptor builds, the encoder opens, and every draw in that
frame rasterises into it. Nothing is discarded and nothing returns early. What the two nil arms actually cover
is the residual case where Metal will not build a descriptor or will not open an encoder at all (a texture that
has gone, a framebuffer with no attachments), which is a DIFFERENT and more degenerate condition that M-W5's
answer removes rather than produces. Both arms stay, because a defence against a driver refusing is not made
unnecessary by a caller that no longer provokes it, and row 14's early return on `IntPtr.Zero` stays with them.
The observable consequence of the correction is the opposite of what the earlier reading implied: on the
nil-drawable frame the bind flushes DO run, into a live encoder, so there is no records-marked-clean-into-nil
hazard on that path at all.

### 7.2 The per-attachment clear (M-A2)

This is the one place this design deliberately renders differently from the incumbent, so it gets its own gate,
its own switch and its own deadline. 2.4 is the argument and 2.1 is the evidence.

The fix is one index. The consequence is that `ModelFB`'s normal and linear-depth attachments start being
CLEARED where today they LOAD. Whether that moves a pixel depends on what those attachments contain at the
start of a golden capture, which is a freshly created `StorageModePrivate` texture that nothing has written.
That is precisely the "undefined is not stable across runs" case V-F8 and V-A6 both legislate against, and it
means the CURRENT behaviour is the unstable one.

`KE_METAL_CLEAR=attachment0` reproduces the incumbent exactly, for the A/B on the first golden run. By V-RO4's
sort it selects a branch inside one implementation, so it is cheap, and its deadline is GATE 1: once the
goldens have answered, the switch is removed and the losing branch deleted whichever way it goes.

**RETIRED 2026-08-11 AT GATE 1, AND THE POSITION OUTLIVED THE SWITCH.** The variable, its once-per-process
memo, its parse and its typo WARN are gone, and `MetalClearPolicy` is the per-attachment mode unconditionally.
What did NOT go is `MetalClearMode.Attachment0`, and the reason is the A/B's own answer: the golden suite
passed 31 of 31 in BOTH positions, so no committed golden can tell M-A2's fix from the incumbent's collapse,
and the one instrument that can is `MetalRenderPassGpuTests`'s texel readback. That row names the position as a
CONSTRUCTOR VALUE, which is the shape it was already written in, so the enum stays reachable from the recording
types and from nowhere else. The rollout record below carries the reading.

**And the renderer-side comment is a doc task with an owner.** `ModelRenderer.BeginModelPass` currently tells
the next reader that Metal collapses MRT clears, which will be false on the native leg and is an incomplete
description of the Veldrid one. It is reworded to name the implementation it describes, which is V-C3's
precedent for exactly this kind of stale mechanism comment.

### 7.3 The viewport and the scissor (M-A6, M-A7)

There is no `SetViewport` on the seam. The engine gets a viewport because Veldrid's base
`CommandList.SetFramebuffer` auto-calls `SetFullViewports()` and `SetFullScissorRects()`, wrapped in an
`if (_framebuffer != fb)` identity guard. **Both halves must be reproduced**, for the third time in this
program. A backend that does not emit rasterises nothing. A backend that emits UNCONDITIONALLY diverges on the
shipped sequence `SetFramebuffer(fb)`, `SetScissorRect(...)`, draw, `SetFramebuffer(fb)`, draw, where the
second bind silently restores the full scissor and the second draw renders outside the intended rectangle.
That is golden-visible, and phase 2's first spec froze the wrong behaviour into its tally test.

**Metal adds a third half, and it is the incumbent's own.** `PreDrawCommand` flushes the scissor only when
`_graphicsPipeline.ScissorTestEnabled`, so a pipeline with scissor test off never receives a scissor rect at
all. Metal has no scissor-test enable (the rect is always live, defaulting to the full attachment), so the gate
is the backend honouring the SEAM's own rasterizer state rather than the API's, and D3D11 honours the same flag
through a real enable bit. Reproducing it keeps the three backends agreeing, and NOT reproducing it would make
a scissor set before a pipeline with the test off apply on Metal and not on D3D11. It is reproduced, with a
device-free assertion.

**The plural setters are used unconditionally (M-A7).** The incumbent's `FlushViewports` picks between
`setViewports:count:` and the singular form on `IsSupported(macOS_GPUFamily1_v3)`, which is a deprecated-enum
read on the hot path to choose between two calls that do the same thing at count 1. The seam has no
multi-viewport concept, so the count is always 1 and one code path is the answer.

**And Metal needs no clip-space trick at all.** `IsClipSpaceYInverted` is false and `IsUvOriginTopLeft` is
true, so `GpuCapabilities.ClipSpaceYInverted` is false and `GpuClip.Correct` is the identity. Vulkan needed a
negative viewport height to reach the same answer and it was the single most consequential line in that design.
Here it is free, and saying so is worth a sentence because a reader coming from phase 3 will look for the
trick.

No `SetViewport` member is added to the seam. Phase 2 counted 48 `SetFramebuffer` sites and zero viewport
sites, phase 3 confirmed it, and it has not changed. It remains a reasonable addition when the seam is being
revisited for its own reasons, and this is the last backend, so "when the seam is being revisited anyway" no
longer has a scheduled occasion.

**Addendum, at row 12: M-A7 is taken LITERALLY (the plural setters), which corrects row 7's declaration of
`IMetalRenderApi` in place.** That row declared `SetViewport` as `-[MTLRenderCommandEncoder setViewport:]`, the
singular, reading M-A7's point as "one code path, no feature-set read" and taking the simpler-looking selector
to get there. M-A7 names `setViewports:count:` and `setScissorRects:count:` in as many words and both readings
agree on the part that matters, so this is a correction rather than a reversal. It also happens to be the
cheaper of the two on the one axis this program takes seriously: the SINGULAR setters pass their structs BY
VALUE, which is arm64's indirect-composite path (`MTLViewport` is six doubles, one past the HFA limit, and
`MTLScissorRect` is four integers), and the PLURAL ones pass an array address and a count, two plain register
arguments. The seam's own signature stays scalar, because a count of 1 is not something a caller should be able
to say otherwise.

**Second addendum, at row 12: the render pass DESCRIPTOR crosses the uncounted seam, which corrects one sentence
of 6.4's split.** `IMetalEncoderSink`'s summary lists clears among the things that go "straight to the interop
layer with no indirection", and the reason it gives is entirely about the BUDGET: a clear is a descriptor field
rather than a call, nothing about it scales with draw count, and freezing a marginal over it would gate on a
figure nobody should gate on. All of that is right and none of it is a reason to put the call where no test can
see it. Section 18's row 12 requires the clear folding, the load and store action selection and the
deferred-begin state machine to run device-free, and the BEGIN is what consumes the pending clears, so a
schedule reaching a static P/Invoke for its descriptor could not open a pass at all on the Linux and Windows
legs. So the descriptor and its release pair live on `IMetalRenderApi`, which keeps both properties: outside
M-T2's budget, and observable. The pair is two members rather than one because `+renderPassDescriptor` is a
convenience constructor whose object dies with the pool that was in scope, and the pass is built in one managed
call and opened in another.

**Third addendum, at row 12: the STORE ACTION travels in the plan, where the Vulkan sibling leaves it
implicit.** V-A6's attachment record deliberately has no store field, on the rule that a field which only ever
holds one value is a field somebody eventually sets to the other one. That rule is right where nothing is
queued to change it, and here two things are: 2.5 files depth `DontCare` and the folded resolve as measured
follow-ups with named consumers, each blocked by a stated argument rather than by being a bad idea. Carrying the
choice means a device-free row reads it and a future change lands at a seam something can see. M-A4 is
unaffected either way, because M-A4 is about the native CALL being made rather than about where the value is
held: the descriptor's own default DISCARDS, so a plan saying `Store` and an implementation that never sent it
would render a whole frame and throw it away, which is why the claim also has a `[GpuFact]` texel readback
behind it.

---

## 8. The binding model

### 8.1 Three index spaces, and what holds the mapping

Metal gives a function three independent index spaces, `[[buffer(n)]]`, `[[texture(n)]]` and `[[sampler(n)]]`,
each per stage, with at least 31 buffer entries per stage. There are no sets, no layouts and no descriptor
objects, so `IGpuResourceLayout` and `IGpuResourceSet` are pure engine bookkeeping on this backend and hold no
native handle at all. That is the incumbent's shape and it is right: there is nothing to allocate and nothing
to write.

| Seam | Metal | Index from |
|---|---|---|
| `IGpuResourceLayout` | nothing native, a binding-info array | engine |
| `IGpuResourceSet` | nothing native, a resource array | engine |
| `GpuResourceKind.UniformBuffer` | the buffer table | **the emitted MSL** (M-B1) |
| `StructuredBufferReadOnly` and `ReadWrite` | the buffer table | **the emitted MSL** |
| `TextureReadOnly` and `ReadWrite` | the texture table | **the emitted MSL** |
| `Sampler` | the sampler table | **the emitted MSL** |
| `GpuResourceLayoutElement.Dynamic` | the `offset` argument, or `setBufferOffset:` on a rebind | engine |
| a vertex stream | the buffer table, from index 30 downward | **the engine, pinned at the top** (M-B2) |

### 8.2 The table, and how it is built (M-B1, M-S5, M-T3)

At `CreateShadersFromSpirv` the backend holds the MSL text for both stages, because it produced it through
`SpirvCrossCompile`'s new MSL half. For each stage it:

1. finds the entry point by its qualifier (`vertex`, `fragment` or `kernel`) and reads its NAME rather than
   assuming one (M-S5). SPIRV-Cross renames the GLSL `main` because `main` is reserved in MSL, and the
   incumbent looks a function up by a name Veldrid supplies from a layer this backend does not have.
2. scans the argument list with a DEPTH-MATCHED parenthesis walk, because every argument carries an attribute
   of its own and a naive scan stops inside the first `[[buffer(0)]]` and sees one argument. This is the exact
   failure `ShaderValidation.BufferKindsFromEntryPoint` already documents and already solves.
3. records, per argument, its index and its space, keyed by the resource NAME the argument carries.

**Step 3's key is the one 2.2a refuted and 2.2b replaced.** The key is the SPIR-V ID the argument name spells,
resolved to `(set, binding)` through that stage's own `DescriptorSet` and `Binding` decorations, and the rest
of this section stands as written. Read 2.2b before implementing any of it.

Resource-set activation then looks a layout element up by name in the table and binds at the index it finds. An
element with no entry in the table for a given stage is NOT bound for that stage, which is correct by
construction: SPIRV-Cross omits an argument a stage does not reference, and binding one anyway is what an
index-counting backend does that produces the off-by-one.

**The name is the join, row 1's spike checks it, and 2.2 rules that the fallback is NOT a per-space ordinal.**
SPIRV-Cross emits argument names derived from the GLSL block or variable name, and the engine's reflection
(`ShaderReflection` through `SpirvCrossCompile.Reflect`) already carries a `Name` on every
`GpuResourceLayoutElement`. The spike compiles every shipped program to MSL in process and checks the join for
every element. If it does not hold, the fallback is to reproduce the incumbent's arithmetic exactly, ship M-T3
as a DETECTOR rather than as an assertion, and file the numbering fix behind a real SPIRV-Cross binding.
**Superseded: the spike said it does not hold (2.2a), and 2.2b takes the id join instead of that fallback.**

**The index-table test (M-T3).** Device-free, on every `dotnet test`, over every shipped program: build the
table, pair it against the pipeline's layout array and each layout's element array, and assert every element
resolves to exactly one index in exactly the spaces its declared stages need. Plus M-B2's no-collision
assertion. The failure this catches is "everything compiles and every pixel is wrong", which is what S2 and
V-S8 both exist for, arriving through the one door Metal leaves open.

**What row 9 landed, by name.** `MetalShaderIndexTable` is the table, keyed on `(set, binding, stage)` with
`TryGetIndex` as row 13's read and `ContentKey` as row 10's dedup seat. That key renders the LAYOUT SHAPE as
well as the entries, because an element no stage references contributes no entry: on the entries alone two
programs collide while disagreeing in the layouts `RequireLayoutShape` compares against, and row 10 would then
hand pipeline B a table that refuses B's own correct declared array. `MetalMslEntryPoint` is the parse (the
name and the depth-matched argument walk), `MetalShaderBuild` is the device-free path that ties the front end,
the emission and the join together, and `MetalShaderCompiler` is the two native calls on the far side of it.
`RequireLayoutShape` is pin 4's check, written here and called by row 11.

**The table is also the invalidation authority (M-R9).** Two pipelines whose tables are identical invalidate
nothing on a switch, and the comparison is a handle compare once the tables are content-deduplicated. That is
the fine comparison 2.7 rules for, and it is only computable because the table exists as an object rather than
as arithmetic re-derived per bind.

**Addendum, row 10: what the dedup landed as, and the number that turns it from a nicety into the row's point.**
`MetalIndexTableCache` is one `ConcurrentDictionary` per DEVICE keyed on `ContentKey`, consulted at shader-set
creation and nowhere else, and `MetalShaderIndexTable.SameIndicesAs` is the reference compare row 13 calls. Two
things the design did not say, both measured rather than reasoned.

**The dedup is not a repeat-compile optimisation, which is how this row reads if you only look at the
mechanism.** Over the shipped catalog 42 programs produce **17 distinct tables**, and **25 of the 42 share a
table with an earlier program**: `Model` with `ModelDissolve`, the eight programs behind `ShadowDepth`, the
seven behind `PostPalette`, both ocean FFT pass families. So the property M-R9 buys is not "compiling the same
shader twice is cheap", it is that a switch between two of those 25 pipelines keeps every bind, which is the
common case in a shadow pass and a post chain rather than the corner.

**And the name divergence is the majority of merges, which sharpens `ContentKey`'s exclusion from a tidiness
note into a real constraint.** 16 of those 25 merges disagree on at least one element NAME. The key renders the
layout shape and the entries and deliberately no names, because nothing the table answers reads one, and that
remains correct. What changes is the cost of getting it wrong later: a member that starts reading a name off
`Layouts` would be reading ANOTHER PROGRAM'S name in 16 of 25 merges, not in a rare collision.
`MetalIndexTableDedupTests` asserts the equivalence directly, walking every merged pair and checking the entries
and the shape `RequireLayoutShape` compares, driven both ways, and pins the name invariance behaviourally beside
it. What that pin cannot see is a NEW member reading a name, because nothing calls it yet, so that half is
mechanical now: `MetalIndexTableNameBlindnessTests` walks the IL of every member the table declares (its
iterator's state machine included, since a read there would be exactly as observable), follows the calls those
bodies make through this package, and fails on a call to `GpuResourceLayoutElement.get_Name` or `get_Stages`,
positively controlled both ways. The transitive descent is what makes the promise true for the shape a member
would actually take, reading the name in a helper and calling the helper: it landed depth-1, which reported
exactly that shape clean. The descent stops at the assembly edge, so the rule is a statement about this package
and not about its callers. It reads through
`IlCallGraph`, the shared IL reader extracted out of `MetalAutoreleaseArchitectureTests` for this rule and the
one phase 4 will want next. Closed https://github.com/APKiwiOrg/KhaozEngine/issues/594.

**The pipeline's reference needed nothing new at the pipeline, which is the row's scope line resolving into
less code than it sounds like.** Because the canonicalisation happens where the table is BUILT, every
`MetalShaderSet.Table` and `MetalComputeShader.Table` is already the canonical instance, so row 11's pipeline
holds the table its shader set carries and the handle compare is sound with no pipeline-side machinery at all.
The alternative, deduplicating at pipeline creation, is unavailable rather than merely worse: two shader sets
would already have handed out two instances of one content before any pipeline existed.

**Addendum, row 10, on the two seam types: neither touches Metal, and the layout's one refusal is the only one of
three backends that matches the seam's stated width.** `MetalResourceLayout` is a copied element array (M-B6
leaves nothing to create, since Metal has no layout object) and `MetalResourceSet` is the declared elements
resolved once into `MetalBoundResource` records, which carry the space, the resolved wrapper whose Objective-C
object an array setter writes, the window and whether the caller's per-draw offset applies. The refusal worth
recording is that a per-draw dynamic offset is refused on a texture or a sampler element and ACCEPTED on any
buffer kind.

**And the framing that first went in here was wrong.** It read as "narrower than the Vulkan sibling's", which
says one backend is being generous. `GpuResourceLayoutElement.Dynamic` documents a dynamic-offset
"uniform/structured buffer", so the seam's contract includes both structured kinds, and Metal is the backend
that IMPLEMENTS that contract: `setBufferOffset:` works at any buffer index whatever the kind. Both siblings are
narrower than the contract, for reasons that are real on their own APIs. `VulkanDescriptorPolicy` refuses a
dynamic element that is not a UNIFORM buffer, because a storage descriptor there has no dynamic offset at all.
`D3D11ResourceLayout` refuses the same combination, because a structured buffer binds through a view created
once over the whole buffer and neither `*SetShaderResources` nor `*SetUnorderedAccessViews` has a per-bind
window. So a consumer declaring a dynamic structured element is Metal-only, and the seam said otherwise:
https://github.com/APKiwiOrg/KhaozEngine/issues/597 settled it by NARROWING the seam doc to the uniform buffer,
because the Direct3D 11 half is not a gap anyone can close (the API has nowhere to put the number). So the
framing above is the history: this backend is not the one that implements the contract, it is the one that
accepts more than the contract asks, which its README now names as a documented superset. What all three share
is the direction, which is that the offset has to have somewhere to go.

**One more thing the first draft of this addendum got wrong, corrected at the review:** the bound record does
not carry the raw handle and the ring as snapshots. It holds the WRAPPER and reads both through the wrapper's
own disposal guard at the bind, because those two are exactly the values whose job is to change on disposal.
Snapshotting them put `MetalBuffer.Ring`'s null-after-dispose out of the bind's reach, which is a silent write
through a released `contents()` pointer rather than a loud failure.

**One M-M4 detail the design's wording invites getting wrong.** The set asserts
`MetalRingStride.RequireBindWindowFits` at creation with a caller offset of 0, and that assertion CANNOT FIRE
today: the window is already bounded by the buffer's logical size and the segment stride is that size rounded
up. It is kept because the invariant is then stated by one shared helper both where the window is resolved and
where row 13 composes the offset, so the two cannot drift, and the real failure lives at row 13 on the last
frame slot only. Reading the creation-time call as the live guard would be reading a tautology as a check.

### 8.3 Vertex streams take the top of the space (M-B2)

The one real collision in Metal's model is that vertex STREAM buffers and resource buffers share the
`[[buffer(n)]]` space of the vertex stage. `ResourceBindingModel` is the fork's answer: `Default` puts vertex
buffers at `0..V-1` and shifts resource buffers up by `V`, `Improved` puts resource buffers at `0..B-1` and
shifts vertex buffers up by `B`. Either way one numbering depends on the other's COUNT, in two places
(`MTLPipeline`'s vertex descriptor and `MTLCommandList`'s `setVertexBuffer` index), and getting them out of
step binds a vertex buffer where a uniform should be.

**Reproducing `Improved` would be unsound under M-B1, which is why 2.7's companion ruling lands here.**
`NonVertexBufferCount + i` assumes the resource buffers occupy `0..NonVertexBufferCount-1`, which is exactly
the CPU-side count M-B1 removes as the authority. The count is the engine's belief about where the resource
buffers went, and the table is where they actually went. **That reasoning would have gone with the fallback and
2.2b keeps it**, so this section is unchanged by the re-adjudication.

So vertex streams are pinned at the TOP: buffer index 30 for stream 0, 29 for stream 1, and so on downward.
Resource buffers grow from 0 upward wherever the emission put them. Neither depends on the other's count, the
two can only collide if a pipeline declares more than 31 combined bindings on one stage (asserted at pipeline
creation with a named exception), and `ResourceBindingModel` stops being a concept the engine has (M-B3).

**And this changes no pixel, which is what makes it free.** A vertex stream's buffer index is invisible to the
emitted MSL, which reaches vertex attributes through `[[stage_in]]`. The index only has to agree between the
`MTLVertexDescriptor`'s layout index and the `setVertexBuffer` index, both of which this backend owns. A
device-free test asserts that no index M-B1 read out of any vertex function reaches 30 downward for that
program, so the no-collision property is a checked fact rather than an inherited assumption.

**Addendum, row 11: the measurement that assertion produced, and the one thing about the scheme a device had to
answer.**

**The headroom is 30 of 31, which turns "cannot collide" from an argument into a number.** Over the 34 shipped
graphics programs, the highest `[[buffer(n)]]` index any VERTEX function's emission chose is **0**. Every
shipped vertex stage reads at most one resource buffer, so the top-pinned range could hold thirty streams before
anything collided, against a shipped maximum of two (the model pass's vertex plus instance buffers). The corpus
row reports that headroom rather than only asserting the property, because a corpus creeping upward should be
visible here before it is visible as a pipeline that suddenly will not create. Read those as the measurement
they were and take them again before quoting them: they are a property of the shipped renderers rather than of
this scheme.

**And METAL ACCEPTS A VERTEX BUFFER LAYOUT AT INDEX 30, which nothing device-free could establish.** The whole
scheme rests on the top of the buffer table being usable for a stream, and the API's documented floor of 31
entries per stage IMPLIES it rather than stating it. If a device had refused, every graphics pipeline in this
backend would have failed to create and M-B2 would have had no answer at all, so
`MetalPipelineGpuTests.TopPinnedVertexStreams_AreAcceptedByTheDevice` builds a pipeline with streams at 30 and
29 plus a vertex-stage uniform buffer at 0, and its creation IS the assertion. Measured on an Apple M2 Max under
macOS 26.

**The over-31 case is TWO refusals rather than one**, which the sentence above states as a single condition.
More streams than the buffer table has entries is a caller asking for something the API cannot express whatever
shader it uses, and it is refused on the count alone. A vertex-stage resource buffer landing inside the range
the streams occupy is the combined-bindings case, and it is refused against the INDEX the emission chose, which
is strictly stronger than a count comparison: it fires on the actual collision rather than on the pigeonhole
that implies one.

**Second addendum, at the row 11 and row 13 merge: the numbering is ONE TYPE, and this section's whole argument
is why it had to be.** The two rows landed on separate branches and each wrote its own mapping under its own
filename, so git kept both silently and the two readers M-B2 exists to hold together (the
`MTLVertexDescriptor`'s layout index in row 11 and the `setVertexBuffers:` bind index in row 13) came from two
independent subtractions again. That is the failure this decision was taken to remove, arriving through the
merge rather than through the code, and it is worth recording because nothing mechanical caught it: both
branches were green, both numberings agreed, and a device reports NOTHING on the day they stop. The surviving
type is `MetalVertexStreamIndex`, and it is the GUARDED one: its `ForSlot` refuses a slot past the bottom of
the table where the retired one subtracted unchecked and wrapped into a plausible-looking index.

**And the pipeline path takes the count refusal BEFORE it builds the vertex plan**, which the first draft had
the other way round. Both arms of the no-collision assertion need only the stream count and the table, and the
count is the declared layout count, so nothing is lost by moving it forward. What is gained is the message: a
pipeline declaring more streams than one stage's table can hold is refused by the check that names the pipeline
and both numbers, rather than by the per-slot mapping several frames of reasoning later, which knows only about
a slot.

### 8.4 Declining argument buffers, heaps, bindless and `setBytes` (M-B6)

The idiomatic prior wants all four, so each decline needs an argument rather than an omission.

**Argument buffers.** They are available on every device the fleet targets, so the support matrix does not
decide this. **There is no consumer**: argument buffers exist to remove per-material bind traffic from
renderers that bind hundreds of distinct material sets per frame, and this engine's per-frame binding traffic
is dominated by OFFSETS-ONLY rebinds of ONE set, which cost one call each under M-R7 and which argument buffers
do not improve. Phase 2's measured D3D11 shape says the same from the other side (2 calls per draw, 4 per
distinct mesh). Every route to them is `msl_options.argument_buffers`, which changes the emission for every
program at once, puts the 36 committed `metal` goldens in play, and destroys M-S3's byte-equality parity claim
in the same move. And they interact badly with M-B1: an argument-buffer emission moves resources off the entry
point's signature and into a struct, so the table would no longer be there to read. **Trigger that reopens
it**: a consumer needing per-draw material variety beyond one dynamic offset, which today means a texture-array
atlas the splat terrain cannot express. That is the SAME trigger phase 3 named for descriptor indexing,
deliberately, because the two would be reopened by the same consumer and should be reopened together.

**Heaps.** Declined and LINKED to M-H1 rather than decided separately, per 2.6: heap resources are
hazard-UNTRACKED by default, so a heap costs the entire barrier subsystem this design deletes, in exchange for
suballocation a workload that allocates at load time does not need. If a heap ever arrives, a tracker arrives
with it in the same change.

**Bindless, indirect command buffers and tile shading.** Declined together for one shared reason: each is a
Metal-native capability with no seam member behind it, so taking one means either inventing public API with one
backend behind it or having the backend silently do something the other two do not. Both are worse than the
plain calls that already work.

**`setBytes` as the uniform path**, which is the one the platform prior most obviously wants to answer yes to.
`setVertexBytes:length:atIndex:` copies caller bytes straight into the encoder's command stream, so there is no
`MTLBuffer`, no per-frame segment, no completion gate, no backpressure counter, no #484 every-segment rule and
no stride invariant. It would delete the entire ring subsystem, the biggest single line item in both prior
phases. **It does not fit this seam.** The seam hands the backend a BUFFER: `CreateResourceSet` pins a
`GpuBufferRange(buffer, offset, size)` at load time across 68 call sites, renderers call
`UpdateBuffer(buffer, offset, data)` at record time and off timeline, and then bind the set with a dynamic
offset. To reach `setBytes` the backend would have to keep a CPU shadow of every ring-backed buffer, have
`UpdateBuffer` write into the shadow, and copy `size` bytes out of the shadow at every bind per stage. That is
a memcpy per bind per stage where the ring writes an integer, on a hot path that is thousands of offsets-only
rebinds per frame. **And the 4 KB cap is a content cliff rather than a design constraint**: the engine's
shipped uniform windows are already in the four-figure range (phase 2 records 1008, 1040 and 1120 bytes at
three sites), and a combined per-draw UBO carrying a bone array is exactly the shape that crosses it. A limit
whose breach is a runtime throw triggered by content is worse than a limit that does not exist. Trigger that
reopens it: a seam member that hands the backend BYTES rather than a buffer range, which is the push-constant
concept the seam does not have and which V-D8 declined on Vulkan for its own reasons.

---

## 9. Memory and the uniform ring

### 9.1 There is no allocator, and that is the whole of it (M-M1, M-M2)

Metal owns device memory. `newBufferWithLength:options:` and `newTextureWithDescriptor:` ARE the allocations,
and there is no memory-type enumeration, no `bufferImageGranularity`, no chunk pooling, no free list, no
dedicated-allocation heuristic, no `maxMemoryAllocationCount` to stay under, and no flush or invalidate.
**The entire subject of phase 3's section 9.1, three decisions, a work-breakdown row and a conditional VMA
rejection, has no occupant here.** V-M1 through V-M4 are absent, and the absence is a simplification rather
than an omission.

What replaces the memory-type choice is the STORAGE MODE, and there are three answers rather than a search:

- Buffers the CPU writes every frame (the uniform rings, the staging arenas, staging buffers) are
  `MTLStorageModeShared`, whose `contents()` pointer is stable for the buffer's life and visible to both sides.
  That is the incumbent's choice for every buffer it creates and it is the right one on unified memory, where
  the CPU and the GPU address the same pages and a write is a write.
- Buffers the CPU writes once at load (vertex, index, static structured) are ALSO `Shared` in v1, reproducing
  the incumbent exactly. `Private` plus a blit would be faster on a discrete Mac GPU and identical on Apple
  Silicon, and choosing differently here would change what a load-time upload costs inside the gate that must
  isolate the backend swap. Filed as a follow-up with the discrete-Mac case as its named consumer, and section
  16 records that the fleet has no discrete Mac to measure it on.
- Textures are `Private` and staging textures are a `Shared` buffer, reproducing the incumbent (M-M2, M-C5).

**The Intel Mac case is recorded rather than built.** On a discrete Mac GPU, Shared memory is uncached system
memory the GPU reads across PCIe, and `StorageModeManaged` with an explicit `didModifyRange:` is the correct
shape. The incumbent uses Shared universally and the fleet target is Apple Silicon, so parity says Shared and
the Managed path is a follow-up with a named trigger (a consumer report from an Intel Mac).

**Hazard tracking mode is left at the default on every allocation**, which is tracked, per M-H1, and no
`MTLHeap` is created anywhere, per 2.6's linkage.

### 9.2 The ring (M-M3 to M-M7)

Every `UniformBuffer`-usage buffer is ONE `MTLBuffer` of `stride * FramesInFlight` in `MTLStorageModeShared`,
where `stride = align(size, 256)` and `FramesInFlight = 3`. Its `contents()` pointer is taken once at creation
and kept. The `IGpuBuffer` identity NEVER changes and the frame base is applied AT BIND.

- A record-time `UpdateBuffer(buffer, offset, data)` is `memcpy(contents + frameBase + offset, data, n)`. No
  staging buffer, no blit, **no encoder split**, no allocation, no release.
- Every bind of a ring-backed uniform supplies `frameBase + rangeOffset + callerDynamicOffset` through the
  `offset` slot of its array call, or through `setBufferOffset:` on an offsets-only rebind (M-R7).
- Frame N uses segment `N % FramesInFlight`. Before handing out a segment the ring reads the timeline value the
  frame that last owned it recorded and blocks if it has not been reached, counting the stall into
  `BackpressureStallCount` and `BackpressureStallMs`. (**The unit in this bullet is wrong and the mechanism is
  right**: rotation happens per RECORDING, not per frame, and the owner is recorded at the submit. See the
  second row-8 addendum below, which is the operative text.)

**Why the stride is 256 and not the device's 16 (M-M3).** The incumbent's
`GetUniformBufferMinOffsetAlignmentCore` answers `MetalFeatures.IsMacOS ? 16u : 256u`, so a device-derived
stride would pack tighter on macOS. Three reasons not to. The seam already documents 256 as the safe alignment
across Metal, Direct3D 11 and Vulkan, on `SetGraphicsResourceSet`'s dynamic-offset overload and on its compute
twin, and every shipped renderer already writes 256-aligned slots. 256 is the spec-required maximum for the
equivalent Vulkan limit, so flooring there is what makes one number govern all three rings and one shared
policy test assert it, which is V-M5's own reasoning reaching the same floor from the other direction. And a
device-derived stride makes the ring's arithmetic a function of the machine, which puts a device-shaped number
under a golden-bearing path for a memory saving the fleet does not need. The device's own minimum is READ and
asserted at or below 256 by M-N4's probe, so a future device that raised it fails loudly instead of corrupting
quietly.

**The one invariant that shrinks (M-M4).** D3D11 owes a 16-constant round-up on both the first-constant and the
count, and its first version shipped the wrong one and silently dropped binds. Vulkan owes
`rangeOffset + callerDynamicOffset + range <= stride` against a VUID, because a descriptor carries a range.
Metal's `setBufferOffset:` carries no length at all, so what remains is
`frameBase + rangeOffset + callerDynamicOffset + size <= (frame + 1) * stride`, which is the same invariant with
nothing to violate it except arithmetic. It is asserted device-free over every shipped set shape anyway,
because it is the Stride row of section 9.4's inventory and this backend owns its own. **That is the simplest
of the three rings and the asymmetry is worth naming**: D3D11 pays a map window plus a 16-constant count,
Vulkan pays a positional `pDynamicOffsets` array plus a bind-window range, Metal pays neither.

**Row 13 sharpened this into a usage rule, and the device run is what found it.** The invariant reads as a
caution about large offsets and it is not: a dynamic element bound as a BARE BUFFER has a range equal to its
stride by construction, because the range IS the buffer's logical size and the stride is that size rounded up to
256. Such a binding therefore leaves room for NO caller offset at all rather than for a small one, so a dynamic
element has to be bound as a `GpuBufferRange` window. Every shipped resource-set shape already is one, which is
why `MetalRingStrideTests` is green and why nothing before row 13 could surface it: the set's own creation-time
call passes a caller offset of zero and is a tautology, and `setBufferOffset:` carries no length so no device
reports it either. What surfaced it was row 13's own `[GpuFact]` fixture binding a whole buffer and passing an
offset, which is the shape a consumer would reach for first. Both package READMEs carry the rule now.

**And row 13 enforces the ALIGNMENT of the composed offset, against the DEVICE's own reported number.** Section
18 names an unaligned offset as one of this row's three risks and nothing was checking it: the frame base is a
multiple of M-M3's 256-byte stride by construction, but the set's `GpuBufferRange.Offset` and the caller's
per-draw offset are raw values arriving through the seam, and an unaligned result is a validation error under
the debug layer M-T7 arms on every run and undefined behaviour without it. The number checked against is
`MetalDeviceFacts.BufferOffsetAlignment`, read off the `MTLDevice` by M-N4's probe at creation and threaded to
both `MetalBindRecords` arms through the command list. **It is deliberately not M-M3's 256 and not a constant
picked here.** 256 is the SPACING of the ring segments rather than what the driver requires of an offset, and
macOS reports 16 or 32 through `minimumConstantBufferOffsetAlignment`, so checking against the stride would
refuse binds every shipped device accepts, while hardcoding a small number would pass binds a device does not.
The probe has already refused any device reporting 0 or a value 256 is not a multiple of, so what arrives is a
power of two dividing the stride. The refusal names all three components, because the composed number alone
does not say which one to go and look at. Device-free throughout: a test stands the device up at a fixed 16.

**Why the ring is worth more here than on either predecessor (2.1).** On the incumbent a record-time uniform
write costs an `MTLBuffer` allocation, a `memcpy`, an ENCODER SPLIT, a blit, a release, and then a full
graphics state re-activation at the next draw. Under the ring it costs a `memcpy`. **The saved work is not the
copy, it is the encoder.**

**And it is a CORRECTNESS change here, which it was not on D3D11 (M-M7).** `MTLGraphicsDevice.UpdateBufferCore`
is an unguarded `memcpy` into `contents()` and nothing checks whether a submitted command buffer is reading
those bytes. D3D11's `MAP_WRITE_DISCARD` gives the driver licence to rename a buffer under a write and Metal
renames nothing, so this is a plain data race in shipped code, and the ring's completion gate is what removes
it. Automatic hazard tracking does not help: it orders GPU work against GPU work and says nothing about a CPU
write racing a GPU read, which is why M-H1 does not make this gate redundant.

**#484 adopted wholesale (M-M5).** An off-timeline write reaches EVERY segment, gated on the same completion
read, with a non-current segment deferred as a PENDING PATCH applied at its next acquire rather than waited on,
and the current segment always written ungated. Record-time writes stay current-segment only. It cost a
consumer defect to learn once, and the non-terminating retry loop drafted before it is the thing not to
re-invent: a loop that waits for every non-current segment at once never terminates in the GPU-bound steady
state.

**U3's two invariants verbatim (M-M6).** Only `UniformBuffer`-usage buffers are ring-backed, so a structured
buffer's own binding stays correct. And a ring-backed buffer never receives a non-uniform binding: a buffer
created `UniformBuffer | StructuredBufferReadOnly` or with either read-write structured bit throws at CREATION.
That combination is vacuous in the engine today and legal on the seam, and both Veldrid backends accept it, so
it is a **backend-divergent creation failure** documented as one in the package README rather than discovered
by a consumer.

**Addendum, at row 8: the rotation boundary is `MetalCommandList.Begin`, and this section never said where it
was.** Everything above describes what happens when a segment is acquired and nothing says who acquires it. On
both siblings the answer is `Present`, and copying that by analogy would have been wrong here for a reason
neither of them has. Each of those backends carries a SECOND per-frame index that advances at the list's own
`Begin` (a map scope on Direct3D 11, a command-pool slot on Vulkan), so the ring's index can hang off the
present and the recording path still has its own rotation. M-R2 removes that second index entirely: an
`MTLCommandBuffer` is single-use, the queue owns its memory, and the depth exists for the ring and nothing
else. Hanging the acquire off the present would therefore leave it UNREACHED on the headless path, where the 36
goldens and every `[GpuFact]` run and where nothing ever presents. The ring would never rotate, every frame
would write segment 0, and the completion gate this section is about would be dead code on the only path CI can
drive. So `Begin` closes the outgoing segment, advances, and waits, which also makes it the only call in a
recording that can block and makes `BackpressureStallCount` single-sourced by construction rather than by
convention. **The consequence for M-W6 is that row 15 adds NO second call at the present boundary**, and a
windowed frame reaches the acquire through `Begin` exactly as a headless one does.

**Second addendum, at row 8's review: the reasoning above stands and its VOCABULARY does not, so the model is
per RECORDING and this is the operative text for everything above it.** The addendum reasoned about where the
boundary goes and then kept calling what rotates a frame. It is not one. `Begin` rotates, and shipped engine
paths open several lists per frame: `Render3DPreview.Capture` (one per capture), `OceanFftProducer`'s prime pass
(one per producer run), and `RetireBarrier.Submit` (one per barrier, and the barrier exists whenever the backend
reports completion fences, which this one unconditionally does). So a segment is not a frame's uniforms. It is
**one recording's version of them**, written by that recording and read by its submission, and that is the
invariant M-M7's race closure actually needs. It is also frame-shape independent, which is why this is a
vocabulary correction rather than a redesign. Five things follow and all five are implemented:

1. **Each recording CAPTURES its segment at `Begin`** and every record-time write, plus row 13's bind-offset
   composition when it lands, is composed against the capture rather than against the allocator's live index. A
   second list's `Begin` moves that index, so a recording that re-read it could write two versions and bind a
   third. This is not a second per-list index in M-R2's sense: nothing advances per list, and the list merely
   remembers which version it targets. The allocator's live index survives for the two DEVICE-level callers that
   genuinely have no recording, the every-segment write and `Map`.
2. **Segment ownership is recorded at the SUBMIT**, with the value that submission encodes, through
   `MetalCommandList.MarkSubmitted`. Reading `LastSubmitted` when a segment stopped being current under-records
   an ordinary interleaving: a list that ends, lets another list's `Begin` rotate past it and only then submits
   takes a value ABOVE the one its segment was closed at, so the wrap back would wait for the earlier value and
   write into a segment a live submission was still reading. A recording abandoned without a submit leaves the
   owner untouched, so the gate can never wait on a value nothing will signal.
3. **The rotation is one atomic step under the submit lock.** The index advance was a plain `++` while M-R3
   documents concurrent `Begin` as supported, and the old four-step sequence spanned three
   synchronisation regimes. Advance, owner read, claim, patch replay and publish now happen in one hold. The hold
   is DROPPED across the wait and the owner is re-read afterwards, for two reasons that both bite: the wait is up
   to a submission long on the one serialised point in the frame, and point 2 above puts the value being waited
   for under that same lock, so holding it would deadlock against the only submission that could end the wait.
   The re-read is what catches a recording that captured this segment earlier and submits DURING the wait.
4. **`KE_METAL_FRAMES_IN_FLIGHT` keeps its name and stops meaning frames.** The depth buys N recordings of
   headroom, and frames of headroom is N divided by the recordings a frame makes, which is a property of the
   consumer rather than of this backend. The name is kept because a consumer tuning it has met it on both sibling
   backends. The package README, `docs/USING-KHAOZENGINE.md` and the session-log line all say recordings now, and
   a test pins the log line's wording, because that line is what a capture's depth is read out of.
5. **MM4's exit criterion has to be evaluated against the real recordings-per-frame count** of the scene it is
   measured on. Three segments against a frame that opens four lists is under one frame of headroom, so a zero
   there is a much stronger result than a zero against a frame that opens one, and a non-zero may be saying the
   frame opens more lists than anyone counted rather than that the depth is wrong. That row of the bets table
   carries the same sentence.

### 9.3 Bulk uploads, textures and views (M-M8 to M-M10)

Record-time `UpdateBuffer` on a NON-uniform buffer, and record-time `UpdateTexture`, write into a per-list
`MTLStorageModeShared` STAGING ARENA (persistently mapped, sub-allocated, recycled when the list's timeline
value is reached, pooled by size with a real retention cap) and encode a blit copy. **They still split the
encoder**, which is exactly why the ring exists and why moving uniform writes off this path is the whole win.
They are bulk and rare relative to the uniform sites. The incumbent's per-call allocate-and-release is replaced,
which its own TODO asks for.

**Texture creation issues no command buffer (M-M9), so V-M10 has no occupant** and the Vulkan phase's
two-hundred-submits-per-scene-load finding does not transfer. The undefined-initial-contents question phase 3
answered with a deliberate clear is answered here by parity: the incumbent does not clear, the 36 `metal`
goldens are green under that, and adding a clear would change what a render target reads before anything writes
it.

**What DOES transfer is device-level `UpdateTexture` on a non-staging texture**, which creates a staging
texture, a command list and a whole queue submit, then disposes both. That moves onto a device-owned SETUP
command buffer under a short setup lock, flushed lazily at the next submit OR at any device-level read (`Map`,
a readback, an explicit drain). The read-path flush is what makes the claim true without a hole, and it is
V-M10's mechanism applied where it is genuinely needed rather than ported wholesale.

**`CopyBuffer` alignment.** The incumbent routes a copy whose source offset, destination offset or size is not
a multiple of 4 through an embedded compute shader driven by a dedicated compute pipeline. This design
reproduces the size-rounding half, which is a `(4 - size % 4) % 4` pad the incumbent already applies on the
aligned path, and THROWS with a named exception on a genuinely unaligned OFFSET. A device-free test over every
`CopyBuffer` call site asserts none produces one, so nothing legitimate reaches the throw. Shipping a second
embedded metallib and a second compute pipeline for a case no consumer produces is the kind of unreachable-code
reproduction G1 already declined once, and the follow-up is filed with the throw as its trigger.

**Addendum at row 14: the rule has ONE home now, because three seam members need it.** Row 8 wrote it inside
`MetalBufferUpload` for the record-time bulk `UpdateBuffer`. `IGpuCommandList.CopyBuffer` needs the identical
refusal on BOTH offsets, and the staging-to-staging arm of a texture copy inherits it second-hand from the
software layout's own offsets, so it moved to `MetalCopyAlignment` rather than being spelled a second time. The
arithmetic proof that the pad lands inside the allocation is written on that type: an offset that reaches it is a
multiple of four and `offset + size` is inside the LOGICAL size, so `offset + align4(size)` is
`align4(offset + size)`, which is at most `align4(logical)`, which is what `MetalBufferPolicy.AllocationBytes`
allocated. It holds on the source and on the destination alike.

**Corrected after row 14's review: the SIZE half applies to a copy between two `IGpuBuffer`s and to nothing
else.** The proof above rests on both allocations being rounded up, which the first draft stated as "every buffer
is allocated at `MetalBufferPolicy.AllocationBytes`". Two kinds of buffer are not. A ring-backed uniform buffer
takes `MetalBuffer.RingAllocationBytes` instead, and the pad is safe there for a STRONGER reason rather than the
same one, since a segment stride is rounded up to 256 and that subsumes the rounding to four. A STAGING TEXTURE's
buffer is the case the rule genuinely does not cover: it is allocated at exactly `MetalStagingLayout.TotalBytes`,
with the subresources packed end to end and no rounding anywhere, so padding a staging-to-staging copy writes
into the first bytes of the NEXT subresource, or past the allocation on the last one, and reads past the source's
end the same way. Nor is there room to clamp the pad, because that copy's size is already the SMALLER of the two
subresources, so any pad at all is past the end of one of them. So that arm passes the size EXACTLY, which is
also what the incumbent does: its staging-to-staging branch issues one exact row-sized copy per row with no
padding at all. `CopyTexture`'s loop was saved from the defect by iteration order alone (the region a pad
clobbers is the next one written), and `CopyTextureSubresource` was not.

**Every view is created at RESOURCE creation (M-M10)**, from the declared usage bits, following the incumbent's
rule that a view object is created only when the description actually narrows the target (a non-zero base mip
or layer, a partial range, or a different format) and the target's own texture is used otherwise. The
enforcement is STRUCTURAL rather than a counter, in the shape V-D2 and V-M11 used: no view factory is reachable
from the recording type, asserted by an architecture test over the type graph, so a draw-time view is a compile
error. X1's evidence is why, and it is worth restating in a Metal seat where `newTextureView` looks cheap
enough to do at a bind: all 25 `DEVICE_REMOVED` stacks in #423 surfaced inside the lazy view constructor on the
draw path.

**Row 6 landed that as an EMPTY set, and the reason is worth recording because it is stronger than the rule
asked for.** The condition above is "the description actually narrows the target", and NOTHING this seam can
express narrows one: there is no texture-view type at all, a resource set binds an `IGpuTexture` whole,
`CreateFramebuffer` carries no mip or layer parameter, and per-face cubemap rendering is not expressible. So
every case falls in `MTLTextureView`'s `else` branch, which creates no native object. The package therefore
declares NO view factory anywhere, which implies the design's own condition rather than restating it, and
`MetalEagerViewArchitectureTests` asserts the absence directly. The day a row genuinely needs a view, that test
is what fails, and it should be narrowed to the design's wording rather than deleted. What the incumbent
actually pays on the draw path is the MANAGED wrapper `Util.GetTextureView` allocates per texture under a lock,
which is the allocation #423's stacks are inside, and that is what disappears here.

**Two things row 6 learned on the device, kept because the next row meets the same shapes.** First, an
`MTLCommandBuffer` held across autorelease-pool scopes must be RETAINED: the setup buffer accumulates uploads
from separate calls, so the pop of the pool the queue handed it out in freed it under the next append, and it
presented as a process crash rather than as a leak. The rule is the ordinary Objective-C one and it is written
on `MTLCommandBuffer` precisely because the surrounding rule (never release an autoreleased object) is its
opposite. Second, `copyFromBuffer:...toTexture:destinationSlice:destinationLevel:destinationOrigin:` is the one
ABI shape row 1's spike does not cover: eleven arguments against eight argument registers, so three cross on
the stack. Every argument CLASS in it is measured and only the spill is new. Row 14's copies use the same
family and inherit both answers.

**Addendum, at row 8: what "recycled at slot retirement" turned out to mean, and the two things the sentence
hid.** M-M8 says the arena is recycled at slot retirement and this section says "when the list's timeline value
is reached", and the two are the same statement only once you know there is no slot retirement to hang it on.
The Vulkan sibling gets its boundary FREE: its list owns a command-pool ring, `Begin` already waits for the
slot it advances onto, so the blocks that slot filled last time round are provably finished with and the arena
inherits a proof it did not have to build. M-R2 leaves this backend with no pool and no per-list wait at all,
so the arena carries the proof itself: each slot remembers the timeline value the list's submission took while
that slot was open, and a slot's blocks come back only once the device's completion counter has passed it. That
is why `MarkSubmitted` grew a value argument. Two properties fall out and both are deliberate. The gate is PER
LIST, so two lists recording concurrently (M-R3) never gate on each other and a list that recorded uploads and
was never submitted keeps its blocks rather than recycling memory nothing proved finished. And the arena NEVER
WAITS: a slot whose value has not been reached simply keeps its blocks and gets them back at a later visit,
because an arena that could block would put a second source into the stall count M-R2 just made
single-sourced.

**And one correction to the shape ported from that sibling, found by a test rather than by reading.** The
Vulkan arena folds the copy alignment into its block requirement (`sizeBytes + alignment - 1`) before choosing a
size class, which is correct and costs a WHOLE SIZE CLASS on every power-of-two request: a 256 KiB upload takes
a 512 KiB block. Here the lease size is a PRECONDITION at a multiple of four instead, satisfied by the one
caller, and the slack disappears: every lease starts at an aligned offset and advances the bump by an aligned
amount, so by induction from zero every offset in a block is aligned and no block ever needs padding room. The
same tightening is available to the Vulkan arena and is not taken here, because a change to a shipped backend
does not belong in this phase's rows.

**#589 is NOT closed by this row, and the reason is worth stating so the next reader does not re-derive it.**
That issue tracks the DEVICE-LEVEL setup batch allocating a staging `MTLBuffer` per upload, and M-M9 explicitly
does not ask to change it. The arena this row builds cannot simply be pointed at that path: its whole recycling
proof is a timeline value, and a setup batch encodes no timeline signal at all (which is the same fact that
makes `WaitForIdle` two drains, 10.1). Giving the setup path a pooled arena means giving it a completion
question of its own, most cheaply by polling each committed batch's `-status` through `IMetalSetupNative` and
recycling the blocks of those that have completed. That is a real design decision with its own device-free test
surface, and it belongs to whoever takes #589 rather than being smuggled into this row. Row 6's 64 MB staging
budget bounds the RESIDENCY of that path already and is explicitly not the arena.

### 9.4 The ring policy inventory, third column

Phase 3's section 9.4 wrote the policy out as a ten-row checklist with an Owner column, because a decision not
to share code is not a decision to re-derive the policy from memory. M-P5 adds the THIRD adapter to the shared
semantic tests, so the seven shared rows become assertions about three implementations. The three
backend-owned rows stay backend-owned and their reasons hold here.

| Policy | What it means here | Owner |
|---|---|---|
| Segment selection | Frame N uses segment `N % FramesInFlight`. The base is applied at BIND and never baked into a resource set | Shared tests |
| Fence gating | A segment is acquired only after the timeline value the frame that last owned it recorded has been reached | Shared tests |
| Backpressure | A blocked acquire increments the stall count and accumulates stall time | Shared tests |
| Off-timeline reach (#484) | A device-level write reaches EVERY segment | Shared tests |
| Off-timeline gating | The added segments are gated on the same completion read. The CURRENT segment is ungated and always written | Shared tests |
| Off-timeline never blocks | A segment failing the gate is queued as a PENDING PATCH applied at its next acquire, never waited for | Shared tests |
| Record-time writes | Stay current-segment only | Shared tests |
| Ordering | The ring cannot recycle safely before the completion primitive exists. Row 5 (the timeline) is a prerequisite of row 8 (the ring), which is the dependency edge phase 2's first spec dropped | Backend's own. A BUILD-ORDER fact, enforced by the work breakdown's row order |
| Lock legality | Because the off-timeline path never waits, a caller already holding `_submitLock` is legal | Backend's own. Each backend has its own lock and its own deadlock to not have |
| Stride | The stride is the SPACING of the segments. Here it is `align(size, 256)` and the offset is a plain argument, so there is no bind window and no VUID to satisfy (M-M4) | Backend's own. The arithmetic differs where the invariant does not |

**That is the shape of the answer to #531 for the ring, and it is why the ring's CODE is not extracted (2.8).**
The policy is shared and executable. The mechanism is three different things.

---

## 10. Synchronisation

### 10.1 The timeline (M-F1 to M-F5)

One `MTLSharedEvent` created at device creation, initial value 0, owned by the device. Every `Submit` calls
`encodeSignalEvent:value:` on the command buffer with the next value before committing. `IGpuFence` holds a
target, `Signaled` is `signaledValue >= target` (a non-blocking property read, which is exactly what the seam
demands), and `Reset()` clears the target so the fence can be handed to a later submit.

**The event's own release is NOT gated on liveness**, which is the one place the timeline diverges from the
Vulkan sibling and is worth a sentence because a reader who knows that backend will look for the gate.
`vkDestroyDevice` destroys every object made from the device, so a destroy afterwards aborts the process
through the loader and that backend has to skip it. An `MTLSharedEvent` is an ordinary reference-counted
Objective-C object that outlives its device perfectly well, so skipping the release here would leak it on
exactly the teardown path that matters. It is the same fact M-H3 rests on when it declines a retire list,
arriving one layer down.

**What this deletes is most of the point.** The incumbent's fence path is a hand-built `BlockLiteral` and
`BlockDescriptor` allocated with `Marshal.AllocHGlobal`, an invoke pointer from
`Marshal.GetFunctionPointerForDelegate`, a `_NSConcreteGlobalBlock` isa loaded out of `libSystem.dylib` by
name, a lock plus a dictionary lookup INSIDE the driver's completion callback, a second process-global
dictionary and static callback for AOT targets, and a `ManualResetEvent` per fence with a pooled array of them
for `WaitForFences`. One shared event replaces all of that.

**What it does NOT delete is the completion handler, and this is where both drafts were incomplete (M-F2).**
M-G4 requires reading `MTLCommandBuffer.status` and `.error` at completion in every configuration, so a handler
is registered per submitted command buffer whatever the fence primitive is. The ruling is therefore to take
both, with the responsibilities split cleanly: **the shared event owns ORDERING and the handler owns
REPORTING.** The handler takes no lock, touches no dictionary, sets no event, and carries no ordering
responsibility at all, which is the answer to the observation that completion callbacks are delivered on an
arbitrary internal thread in no guaranteed order. A design that advanced a counter from that callback with `++`
would be depending on an unstated ordering fact, and a design that advanced it with an `Interlocked` maximum
would be correct and would still be re-deriving what the shared event gives for free.

The block itself is `[UnmanagedCallersOnly]` (M-F3), with no delegate and no GC handle. If row 1's spike finds
the block layout does not work that way, the named fallback is the incumbent's delegate-and-dictionary shape,
which is field-proven, and the design loses AOT-cleanliness on the completion path and says so.

**The seam's fence ordering becomes a theorem (M-F4).** The seam promises that a fence handed to a submission
made after some earlier work signals only once the queue has drained through it. A shared event's signal
operations from one queue execute in submission order and the values are monotonic, so the value reaching 6
requires the signal at 5 to have happened, which requires submission 5 to have completed. Polling a later fence
transitively covers every earlier submission, which is what `GpuRetireQueue` relies on and what M-M3's
segment gate reads. That is V-F2's argument, and it is the same argument because it is the same primitive.

**`SupportsCompletionFences = true` is PARITY.** `VeldridMap` already reports true for Metal, with a doc
comment explaining that Metal registers the fence against the command buffer and sets it from the completion
handler. Phase 2's C5 was an UPGRADE because D3D11's fence was a submit receipt. Nobody should look for that win
twice, and gate 2's skip criterion follows: the `RequiresCompletionFences` pair already RUNS on this leg, so the
criterion is NO NEW SKIPS rather than two fewer.

**`WaitForIdle` is `waitUntilSignaledValue:timeoutMS:` on the last submitted value (M-F5)**, counted into
`DrainCount` and `DrainMs`. The incumbent instead retains `_latestSubmittedCB` under a lock and calls
`waitUntilCompleted` on it, which needs the buffer kept alive to be read and gives nothing to count without
extra bookkeeping. There is no C6-style bet here: the incumbent's drain is already real, and phase 2's win was
in making an empty method body exist.

**The drain waits in SLICES, decided at row 5 and recorded here because M-F5's sentence does not say what to
pass for the timeout.** The obvious reading is a number nobody expects to reach, which reduces to the Vulkan
sibling's infinite `vkWaitSemaphores` and inherits V-F4's honesty argument that blocking forever on a hung GPU
is the correct behaviour. That argument is kept and the slice does not weaken it: a slice expiring is not
forward progress, and this drain still blocks for as long as the GPU takes. What the slice buys is the case
that is Metal's rather than a preference. **A command-buffer failure here is ASYNCHRONOUS**, so a failed
buffer's encoded signal simply never arrives, and the only notification is M-G4's latch flipping the liveness
token from Metal's own completion thread. A single unbounded wait cannot observe that flip, so it would block
until the process was killed, on exactly the teardown path M-F6 exists to keep clear. So the wait is re-issued
at 250ms until the value arrives or liveness says there is nothing left to wait for. `DrainCount` still counts
ONE drain, because the loop is inside it, and the whole cost of the choice is one extra native call per 250ms
of a genuinely long drain. Metal's call takes a timeout where Vulkan's does not, which is why this costs
nothing to spell.

**The slice's one observable consequence, recorded because a reader will ask what 250ms buys and what it
costs.** The liveness flip is not delivered to a waiter already blocked inside the native call, so a drain in
flight when the device dies keeps blocking until its CURRENT slice expires: **up to 250ms of extra teardown
latency after a device loss**, and nothing else. A healthy drain is unaffected and returns the moment the value
arrives. A shorter slice would trade that latency for more native calls on every genuinely long drain, and a
longer one would trade it back, so the number is a straight pick on that axis rather than a measured
optimum. Teardown after a device loss is the only path that pays it, which is the path that would otherwise
block until the process was killed.

**The completion handler finds its latch by asking the buffer for its QUEUE, which is M-F2's mechanics and is
also a row-5 decision rather than a doc one.** The block is global and carries no captures, which is the shape
row 1's spike proved, so it cannot hold a pointer of its own without becoming a heap block with copy and
dispose helpers that would then have to outlive every command buffer referencing it. The invoke therefore reads
`[commandBuffer commandQueue]` and scans a 64-slot table of registered latches. **That is not the dictionary
M-F1 removes.** The thing rejected there is a lock plus a hash lookup inside the driver's callback, once per
FENCE, and this is a lock-free pointer comparison over at most 64 slots, once per command buffer. It exists
because a process can hold more than one live native Metal device at a time (a test assembly creating and
disposing headless devices is the ordinary case, which is why row 19's lifecycle collection serialises those
lifetimes rather than asserting one device exists), and delivering device A's failure to device B's latch would
flip the wrong liveness token.

**The key is the queue and NOT `[commandBuffer device]`, and that is a measurement.** Row 5 shipped the device
first and it was wrong. `MTLCreateSystemDefaultDevice` called twice in one process hands back the **same
pointer** (measured on an Apple M2 Max under macOS 26, and `MetalTimelineProbe` records the reading in its
transcript on every run, so a machine that answers differently says so rather than being assumed). It is a
per-GPU process singleton, so two engine devices on one GPU are indistinguishable by `MTLDevice` pointer, and a
device-keyed table breaks twice over: the second engine device's registration hits the registered-twice refusal
and its creation fails outright, and an unregister followed by a register routes a late completion from the OLD
device's buffers straight into the NEW device's latch, which is precisely the mis-delivery the table exists to
prevent. An `MTLCommandQueue` is a fresh object per `newCommandQueue` and M-N2 gives each engine device exactly
one, so the queue pointer is unique per engine device even when the `MTLDevice` underneath is shared, and it is
readonly on `MTLCommandBuffer` so the completion path reads it with no state of its own. Row 4 registers the
queue it creates rather than the device (recorded on
[#570](https://github.com/APKiwiOrg/KhaozEngine/issues/570)).

**Addendum, at the row 6 and row 7 merge: `WaitForIdle` is TWO drains, and the second one is the queue's.**
The two rows were built in parallel and each was correct alone. Row 6 put the setup batch's flush at the top of
`WaitForIdle` and routed `Map`'s read drain through it, on the reasoning that the device had ONE drain point
and that drain was `MetalQueueDrain`: an empty command buffer committed and waited on, which covers the whole
queue because Metal runs buffers in enqueue order. Row 7 then did what M-F5 says and moved `WaitForIdle` onto
`waitUntilSignaledValue:timeoutMS:`. **A setup batch encodes no timeline signal**, so at the merge the counted
drain stopped covering the flush it had just performed: on a device that has never submitted a list the target
is 0, the wait returns at once, and `Map` hands back a pointer to bytes the blit has not written, which is
exactly the defect M-C6 exists to close arriving through the back door.

The fix taken is that `WaitForIdle` flushes, takes M-F5's counted drain, and THEN takes the queue drain when
and only when that flush actually committed a batch. The alternative weighed and declined was to give the setup
flush a timeline signal of its own, which would make every committed buffer uniform and leave one counted drain
sufficient. Both of its costs are structural rather than stylistic. `EncodeSignalForSubmit`'s precondition is
that it is called inside the lock that orders `-commit`, so honouring it means taking the submit lock while
holding the batch's own gate, which is the nested pair M-M9's flush contract forbids, and breaking it lets two
threads allocate values in one order and commit in another, which is the whole basis of `LastSubmitted` meaning
what it says. And it gives `MetalSetupCommands`, deliberately free of Metal and of the submit path so its
entire decision surface runs under a plain `[Fact]`, a hard dependency on both. The queue drain needs no new
argument at all: **a completed empty buffer proves everything committed to that queue before it has completed
too, including work that signals no timeline value**, which is the identical reason M-F6's teardown drain
stayed on the queue for M-W6's present buffer. What it costs is that a read-mapping drain does not land in
`DrainCount` or `DrainMs` when the timeline half found nothing to wait for, and that is the right direction:
those channels are the timeline's, and `MetalQueueDrain` declines to write into them from a different
mechanism.

**And `Submit` flushes the batch BEFORE it takes the submit lock**, which is the obligation M-M9 left for this
row, satisfied as two sequential acquisitions rather than a nested pair. The order buys the ordering claim as
well as the lock discipline: the uploads are enqueued ahead of the recording that reads them. It also means a
setup batch committed by a submit IS covered by the counted drain, because it went into the queue ahead of the
list whose value that drain waits for, which is why the second drain is conditional rather than unconditional.

Three smaller things the merge settled, recorded here so they are not re-derived:

- **The completion route now covers setup buffers.** `MetalSetupNative.BeginBatch` has always attached M-F2's
  handler, and row 7 is what registers the device's queue with it, so a failed setup batch reaches the device's
  loss latch by exactly the route a failed frame takes. The handler is one global block keyed on the buffer's
  own queue and it interprets nothing, so no arm of it distinguishes the two. Teardown clears the queue slot
  after its drain, so a setup buffer completing late finds no match and is dropped, which
  `MetalCompletionHandlerTests` already pins device-free.
- **`NSRange` stays out.** Row 6 removed it with the view factory, noting it belongs back in `MTLTypes.cs` if a
  consumer appears. Nothing at this merge needs it: the `setBuffers:offsets:withRange:` family belongs to rows
  13 and 14, and row 1's spike carries its own declaration. It comes back with its first real caller.
- **Two identity mechanisms exist and are NOT harmonised here.** Row 7 refuses a foreign command list or fence
  by comparing an OWNER TOKEN (the device instance, and the timeline instance, by reference), and row 6 refuses
  a foreign buffer, texture or sampler by comparing the LIVENESS TOKEN each wrapper was handed. Both are
  per-device by construction and both are correct, so unifying them at a merge would be a refactor with no
  defect behind it. A row that touches both surfaces (row 12 onward binds resources into a list) may unify
  them, and this note is the record that the divergence is known rather than accidental.

### 10.2 Hazards, and the machinery that is absent (M-H1 to M-H4)

Argued in 2.6. In one table, so a reader can see the size of what is not here.

| Phase 2 or phase 3 decision | Metal occupant |
|---|---|
| V-F6, `vkCmdPipelineBarrier2` with explicit stage and access masks | None. Automatic |
| V-F7, canonical resting layouts and list-local tracking | None. No layouts |
| V-F8, the `UNDEFINED`-discard determinism rule | None. No layouts |
| V-F9, deferred disposal behind a timeline value | None. A command buffer retains what it references |
| V-C1, a real image barrier at the sampled bind for rule 1 | None. The encoder boundary is the dependency |
| V-C2, a read-after-write barrier between dependent dispatches | None. Serial dispatch type |
| C1, SRV-versus-UAV auto-unbind in both directions | None. Not a binding-model problem here |
| V-M1's conditional VMA rejection | None. No allocator to reject one for (9.1) |

**No retire list, and it is a decision rather than an omission (M-H3).** An `MTLCommandBuffer` retains every
resource its encoders reference until it completes, so a resource disposed while a submitted buffer still
references it stays alive, and `release` at `Dispose` drops only the engine's own reference. V-F9's machinery,
which converts mid-life resource disposal racing queued async work from convention-safe to structurally safe,
is unnecessary here because Objective-C reference counting already does it. That is one of the four defects the
CI workflow header records as fixed engine-side, and a reader who finds no retire list here should find this
paragraph. **`commandBufferWithUnretainedReferences` is never used, and that is what the decision rests on**, so
a future reader reaching for it as an optimisation has to bring a retire list with it. What does NOT follow is
that `WaitForIdle` before disposal becomes pointless: the seam's callers keep it, because it is the seam's
contract and both Veldrid legs still need it.

**M-H4 is the one with a consequence beyond this backend.** Seam rule 1 (compute writes a storage texture, a
later graphics pass in the same list samples it) is satisfied by the API, and the seam's own comment already
names that mechanism for Metal and stays true. Seam rule 2 (a dispatch reading an earlier dispatch's writes) is
honoured AS WRITTEN with no seam member added, and this backend additionally satisfies it natively because
consecutive dispatches in one serial-dispatch compute encoder are ordered and tracked. **After this phase three
of three engine-owned backends honour rule 2 natively** (D3D11 tracks hazards, native Vulkan emits a real
barrier, Metal orders serially) and only the two Veldrid legs need the drain. That is the quorum #461 has been
waiting for and phase 3's VF10 already named as advanceable. It is EVIDENCE, not a contract change: rule 2 is
cross-backend, and a consumer that drops the drain because this backend tolerates it breaks on the backend its
machine falls back to.

### 10.3 The seam comment is now wrong in a third way

`GpuInterfaces.cs`'s rule 1 and rule 2 comment names mechanisms per implementation, which phase 3 corrected it
to do. Its Metal sentence is correct for both Metal implementations. Its rule 2 paragraph says a submit
boundary plus a device drain is the only ordering the seam can guarantee, then adds that the native Vulkan
backend is more permissive. **After this phase that paragraph needs a third arm**, and adding it is a doc task
with an owner, because R4's precedent is that an unwritten contract decays and a wrong written one decays
faster.

---

## 11. Swapchain, present, resize and threading

### 11.1 What is reproduced (M-W1)

The `CAMetalLayer` configuration is reproduced from the incumbent field for field, because it is visible only
to a human and W1's lesson binds hardest where nothing in CI runs: the layer acquired from the `NSWindow`'s
content view or created and attached when the view has no Metal layer with `wantsLayer = true`, `device`,
`pixelFormat` from `B8_G8_R8_A8_UNorm` or its sRGB sibling, `framebufferOnly = true`, and `drawableSize` from
the window's content size. The colour attachment is fetched from the LIVE drawable at descriptor-creation time
and the depth attachment is owned by the framebuffer.

**The Metal golden suite is headless and renders into offscreen textures, so not one line of `MTLSwapchain`,
`MTLSwapchainFramebuffer`, `nextDrawable` or `presentDrawable` runs in CI on any leg, ever.** That is MM7,
recorded as an observation so nobody reads a green golden leg as evidence about presentation, and it is worse
here in one respect than it was on Vulkan: the Metal leg is otherwise the best-covered leg in the matrix, so a
green Metal run reads as stronger evidence than it is.

**Corrected in place at row 15: MM7's premise is narrower than it was stated, and the correction is a
measurement.** The observation above is true of the INCUMBENT and it was generalised into "the swapchain cannot
be covered", which rests on presentation needing a window. It does not. A `CAMetalLayer` created with no
`NSWindow`, no view and no display server accepts its whole configuration, vends drawables from
`-nextDrawable`, hands back their textures and accepts `-presentDrawable:`, measured on an Apple M2 Max under
macOS 26 (row 1's spike had already round-tripped `maximumDrawableCount` on such a layer without anyone drawing
the conclusion). So row 15 splits the window resolution from the device build, and the native half runs in the
`[GpuFact]` suite against a real layer: the configuration read back property by property BY VALUE, an acquire
and a present, and a whole layer-backed device driven through ten present boundaries with a resize and a vsync
flip. Every DECISION above the native calls runs device-free on every leg behind `IMetalSwapchainApi`. What is
genuinely left with no automated coverage is two things rather than the whole area: the six Cocoa selectors
that turn an `NSWindow` into a layer and a size, and whether anything appears on a screen. Both are gate 5's,
and MM7's real lesson survives intact for them, with one item added to that checklist:
[#605](https://github.com/APKiwiOrg/KhaozEngine/issues/605), the initial `drawableSize` being the content view's
frame in POINTS where a drawable size is in PIXELS.

**Fifth addendum, after gate 5: #605 is FIXED rather than reproduced, and the reason is that the incumbent
disagrees with itself.** The reproduction above was the right call at row 15 and is the wrong call now, and both
halves of that are worth stating because the reasoning is the reusable part.

*Why reproducing was right then.* Row 15's job was a backend swap with no rendering change, on the one surface
MM7 says nothing in CI can see. Correcting the arithmetic there would have been a resolution change smuggled
into a swap, and the whole point of holding the swap to field-for-field parity is that a difference nobody can
measure is a difference nobody can attribute. So it was reproduced, and
`MetalSwapchainPolicyTests.AHostViewFrameTruncatesRatherThanRounds` pinned the truncation as deliberate rather
than accidental.

*What changed.* `MTLSwapchain`'s constructor has THREE source arms, and they do not agree. The `NSWindow` and
`NSView` arms read `frame.size` and write it into `drawableSize` unchanged. The `UIView` arm multiplies by
`view.contentScaleFactor` first. A view frame is in points and a drawable size is in pixels on every one of
those platforms, so the UIView arm is right and the other two are wrong, on the incumbent's own terms. Once that
is the finding, "reproduce field for field" stops being a parity argument and becomes a request to reproduce a
DEFECT while the same file carries its fix twelve lines away. M-W1 reproduces DECISIONS. It has never covered
the incumbent's bugs, which is why M-W2 to M-W6 exist at all, and this is the fifth of them arriving late.

*What the fix is.* `-[NSWindow backingScaleFactor]` is read in `MetalLayerHost.Resolve`, right after the content
view answers non-nil, and the multiply happens in `MetalSwapchainPolicy.SizeOfHostView(frame, backingScale)`.
The scalar is read rather than the whole conversion being handed to `-[NSView convertRectToBacking:]`, which
would have produced the same pixels on a Mac and moved the one piece of this that CAN be asserted on Linux and
Windows into a selector that can be asserted nowhere. Truncation stays and now happens after the multiply, which
is what the UIView arm does and is the correct order: truncating first loses up to a whole pixel per point of
scale. A degenerate scale falls back to 1.0, the non-Retina identity, because `objc_msgSend` to nil answers zero
and a zero applied faithfully would configure a layer at nothing at all on a window whose points are perfectly
readable. That fallback is exactly the incumbent's behaviour, so the divergence is the smallest one available.

*What is measured and what is not.* The arithmetic, the truncation order, the saturation guard and the
degenerate-scale fallback are all device-free rows on every leg. The ABI is not new: the prototype is a bare
`double` return, which row 1's spike ran verbatim as `MsgSendDouble` and value-checked by reading `2.0` back off
`-setContentsScale:` on a real layer (3.1), so this is the one direction in the interop that was already
measured on the exact quantity it now reads. What no headless test can answer is the on-screen result, and gate
5's own reading is what makes that a small gap rather than a large one: the window was full-scale THERE, which
says the first framebuffer-resize callback lands before anything visible renders on that machine and that path.
So the honest claim is that this removes a wrong number from frame one, not that it fixes a visible defect
anybody saw. The confirmation still owed is one windowed run on a Retina display reading
`CAMetalLayer.drawableSize` on the first frame against the window's backing size.

**`IGpuFramebuffer` wrapper identity is stable across resize BY CONSTRUCTION (M-W7)**, because the colour
attachment is not an object the wrapper holds. W2 asked D3D11 to behave like Metal here and V-W5 had to build
it for Vulkan. Here there is nothing to build, and the DEPTH texture is the only part that is recreated.

### 11.2 What changes (M-W2 to M-W6)

**Vsync is applied unconditionally (M-W2).** 2.9 is the argument. The incumbent's three-value equality against
`MaxFeatureSet` means that on a machine outside that set, `SyncToVerticalBlank` silently does nothing.
`CAMetalLayer.displaySyncEnabled` is a macOS property on a macOS-only backend and needs no capability test.
Reproducing a fragility whose failure is silent is not parity, which is V-W2's ruling on the two Vulkan bugs
applied to a third. **And the frame-cap consequence is M-W3's**, which routed both `FrameCap.Resolve` and
`DisplaySettings.RequiresFrameCapWarning` through `IsMetal()` with the Metal arm as the conservative default
and gate 5's vsync toggle as the instrument that decides whether the arm is right. **Gate 5 decided it on
2026-08-11 and the unconditional write is a load-bearing part of the answer**: the native present throttles
the CPU from vsync alone, the arm flipped to the incumbent alone, and the F7 toggle that proved it also showed
`displaySyncEnabled=false` free-running past 700 fps with visible tearing, which is this decision's write
taking effect in both directions on a machine where the incumbent's three-value equality may not have.

**The drawable acquire keeps its timing and gets measured (M-W4).** `nextDrawable` is taken at the present
boundary for the NEXT frame, which is what makes the drawable known before recording starts, so nothing about
record-time framebuffer resolution changes. That is the same property V-W3 kept and the same reason. It BLOCKS
when no drawable is free, and unlike Vulkan's acquire there is no signal-a-semaphore variant, so the block is
not a synchronisation choice the way the Vulkan fence-wait was and it is not removable. **So this design does
not remove the stall, it moves it to the submit thread and COUNTS it**, into `AcquireWaitCount` and
`AcquireWaitMs`, the pair phase 3 appended to `GpuDeviceCounters` for `vkAcquireNextImageKHR`. This phase adds
nothing to the seam, which is a template paying out one phase later. `maximumDrawableCount` is set to
`FramesInFlight` so the depth of the drawable queue and the depth of the uniform ring are one number.
`CAMetalLayer.allowsNextDrawableTimeout` is a pacing knob that belongs to #380 with its own measurement, not to
the phase that must isolate the backend swap.

**A nil drawable stops discarding the frame silently (M-W5).** The wrapper is repointed at a device-owned
ORPHAN TARGET: one colour texture at the current drawable size clamped to a minimum of one by one, matching the
swapchain framebuffer's format and carrying its depth attachment, created lazily the first time this path is
reached and destroyed at the next successful `nextDrawable`. The frame records, submits and completes exactly
like any other frame, and only its present is skipped. `FramesBegun` counts it, because a skipped present is
not a skipped frame and it is the denominator every per-frame figure is divided by. Two rules make the wrapper
safe to bind at every instant, and they are V-W4's rules with Metal nouns: the wrapper's colour attachment is
repointed only on the submit thread at the present boundary with no recording in flight, and the orphan
target's lifetime is owned by the DEVICE rather than by the framebuffer, so a recording that bound it is not
left naming a destroyed texture.

**Read that literally, because two later handoffs did not.** "Records, submits and completes exactly like any
other frame" means the descriptor builds, the encoder opens and every draw rasterises into the orphan texture.
The frame's work is not skipped, discarded or routed through an early return: the only thing that does not
happen is the present. The nil-descriptor and nil-encoder arms rows 12 and 14 built are a different and more
degenerate condition, and the fourth addendum in 7.1 is where that is worked through.

**The present stays on its own command buffer (M-W6).** The idiomatic move is to encode `presentDrawable:` on
the frame's own buffer, which is the documented shape and removes a command buffer per frame, and the Vulkan
phase's corrected-in-flight semaphore routing (#563) gives the mechanism for free. It is declined for three
reasons. W1's lesson binds here harder than anywhere, because the swapchain is the one area with no automated
coverage in the whole net. The win is negligible and the risk is not: an `MTLCommandBuffer` is a cheap object
taken from a queue pool, and against one extra per frame, routing the present onto a frame's own buffer
inherits the Vulkan design's own NAMED limitation (a second list binding the swapchain framebuffer after the
first has ended discards what the first drew) into a backend where nothing measures it. And the ordering is
already correct, because `presentDrawable:` on a later-committed command buffer runs after the frame's by queue
order, which is the same guarantee the routed form gives. There is also a seam reason: `Present()` is a
separate call from `Submit()`, so the frame's buffer is already committed by the time `Present` runs, and
deferring the commit until `Present` would put a recorded frame's execution behind a call the consumer may not
make. **One extra command buffer per frame is a rounding error and the change is a submit-semantics change
wearing a performance costume.**

### 11.3 Resize (M-W7)

`ResizeSwapchain(w, h)` stores the pending size coalesced to the last requested and returns. A runtime
`SyncToVerticalBlank` change sets a pending flag too. Both apply at the next present boundary on the submit
thread, after draining the timeline, where the boundary provably owns the queue and no recording is in flight.
Applying means writing `drawableSize`, rebuilding the depth texture, swapping the new depth view into the
EXISTING wrapper so its identity survives, and taking one fresh drawable, so an ordinary boundary and a
resizing boundary leave the device in the same state.

The incumbent instead applies the resize inline on the calling thread: `MTLSwapchain.Resize` recreates the
depth texture (releasing the one in-flight frames may still be reading) and takes a new drawable, with no drain
anywhere. The Silk `FramebufferResize` callback fires on the render thread today, so nothing observable changes
in the shipped loop and the contract hardens against a consumer that does otherwise. That is W3's argument
verbatim.

**Corrected in place at row 15: the DEPTH half of that regression has no occupant here, and the drain is kept
anyway.** `MTLSwapchainFramebuffer` creates a depth texture only when its `SwapchainDescription` carries a depth
format, and the one windowed site in `GpuDeviceContext` passes null. The provider seam cannot carry one either:
`GpuWindowedDeviceRequest` is a window, a size and a vsync flag. So the native swapchain framebuffer has no
depth attachment and no MSAA, matching both native siblings and matching the incumbent AS THE ENGINE DRIVES IT,
there is no depth texture to rebuild at an apply, and the sentence above about swapping a new depth view into
the existing wrapper describes a shape this row could not build. What the drain protects is the layer
reconfiguration and the drawable swap, and it is kept for two reasons rather than one: those are worth
protecting, and it is the seat a depth rebuild would need on the day the seam grows a way to ask for one. It
costs nothing on an ordinary frame, because a boundary with nothing queued does not drain at all.

**Metal needs no swapchain recreation**, only a `drawableSize` write and a depth rebuild, which is why the
seam's existing "a resize reconfigures nothing" wording already describes this backend and needs no edit. That
is a real difference from Vulkan, where a present-mode change forces a whole swapchain recreation, and
`docs/DEPENDENCY-SEAMS.md` already records the difference in the sentence phase 3 added.

### 11.4 Threading (M-W8)

- Recording is lock-free and per list. Any number of lists may record concurrently on any threads, because each
  owns its command buffer and its encoders.
- One `_submitLock` covers `commit`, `presentDrawable` plus its commit, and the resize apply. Held for
  microseconds, not a frame. **The ACQUIRE is deliberately outside it** (row 15): `nextDrawable` blocks for up
  to a display refresh, and holding the submit lock across that would stop every other thread's submit for the
  length of it. The frame-capture boundary call is outside it too, because a capture stop DRAINS. **And the
  resize apply's drain is the TIMELINE's rather than the device's public `WaitForIdle`**, which flushes the
  setup batch first and so would take the SETUP lock while holding the submit lock, inverting the one ordering
  rule between two locks this backend has.
- The SETUP-BUFFER lock covers appends to the device-owned setup command buffer and its lazy flush. The flush
  takes the submit lock under it, in that order and never the reverse.
- The RING lock covers a segment acquire and an off-timeline write, scoped to the write and never to a frame. A
  caller already holding `_submitLock` is legal because the off-timeline path never waits (9.4).
- `Map` and `Unmap` on staging take the submit lock for the map call only, and `Map(staging, Read)`
  additionally waits on the timeline before returning the pointer (M-C6).
- Resource creation is otherwise free-threaded. `MTLDevice` factory methods are documented thread-safe, there
  is no `DriverConcurrentCreates` analogue to ask about, and V-W8's setup-buffer lock is present here only for
  the one path M-M9 gives it.
- Submit order is the observable order (M-N2), with the caveat the seam already documents in rule 2.
- `GpuDeviceContext._lifecycleGate` is unchanged. It was built for the Vulkan loader race, it also covers
  disposal, and it is not this backend's to remove.

Multi-threaded recording is STRUCTURALLY SUPPORTED and is not in the shipped contract, which is W5's position
unchanged for the third time. Nothing in the engine asks for it and no test exercises it.

**Addendum, at row 15's review: the acquire was not the only blocking call the lock had to be kept off, and the
second one was inside it.** The bullet above puts `presentDrawable` PLUS ITS COMMIT under `_submitLock`, and the
first implementation read that as covering the whole present, so `IMetalSwapchainApi.PresentDrawable` also took
M-W6's command buffer. `-commandBuffer` BLOCKS once `MTLCommandQueue` reaches its own maximum of uncommitted
buffers, which is the bound `MetalUncommittedBuffers` exists to measure, and every commit that could release one
goes through this same lock. So the acquire inside the lock is a stall for the length of a display refresh and
that one is a DEADLOCK, reachable only near the queue's cap and real. The seam is two members now
(`AcquirePresentBuffer` then `PresentDrawable(buffer, drawable)`), the boundary takes the buffer before it takes
the lock, and what the lock covers is what this bullet always said it covered: the encode and the commit. The
uncommitted bracket moved with it and is now exactly the buffer's life rather than a conservative superset
around the whole call. Both blocking calls are asserted from underneath: the fake records
`Monitor.IsEntered(_submitLock)` at the acquire, at the buffer take and at the present, and the boundary rows
assert false, false and true.

---

## 12. Shader path

### 12.1 The MSL target lands in the back-end half (M-S1)

Phase 3 split `SpirvCrossCompile` along the seam it already had: `SpirvFrontEnd.ToSpirv` is the front end and
`VertexFragmentToHlsl` plus `ComputeToHlsl` are the back end. Its own file comment says in as many words that
this is the one place the SPIRV-Cross replacement changes for the D3D11 path, and phase 3's own text says the
split was carved out because the native Vulkan backend needs the front end ONLY. **That split was the entire
Metal-facing carrying cost of phase 3 and it was one file move**, and its payout is that this phase adds
`VertexFragmentToMsl` and `ComputeToMsl` beside the HLSL pair and touches nothing else.

They call `SpirvCompilation.CompileVertexFragment` and `CompileCompute` with `CrossCompileTarget.MSL` under a
private options set BUILT FROM a new `MslCrossCompilePin`, exactly as the HLSL pair is built from
`HlslCrossCompilePin`. The signatures stay Veldrid-free and return the same engine-owned `CrossCompiledPair`
and `CrossCompiledCompute` mirrors, so the backend reaches them across `InternalsVisibleTo` with no Veldrid
type crossing the boundary. The front end is untouched, so the SPIR-V byte-equality drift test and
`VulkanSpirvIncumbentParityTests` both keep meaning what they meant. The architecture test gains its third arm:
`KhaozEngine.Gpu.Metal` names the front end and the MSL members and never names an HLSL member.

**Addendum, row 9, on two details this section got slightly wrong and one it left implicit.**

**There is no GLSL-source convenience for the MSL target, and there must not be.** `GlslPairToHlsl` exists
because the Direct3D path never needs the SPIR-V again once the HLSL is out. This path does: 2.2b's join reads
each stage's `DescriptorSet` and `Binding` decorations out of that stage's own module, so a convenience that
swallowed the modules would force the backend to compile the same GLSL twice to get them back. The backend calls
`SpirvFrontEnd.ToSpirv` itself and keeps both modules until the table is built, which is the shape 2.2b costed
the id join at.

**The architecture test is a MEMBER check, not a type check, and the difference is load-bearing.** Section 12.1
says the third arm asserts the backend "never names an HLSL member", and the Vulkan precedent it inherits from
(`VulkanShaderFrontEndOnlyTests`) is a TYPE check, because that backend must not name `SpirvCrossCompile` at
all. This one names it legitimately. A type-level arm here would pass while the backend cross-compiled the whole
corpus to HLSL, so `MetalShaderArchitectureTests` reads the `MemberRef` table instead. What that catches is
worth naming: `VertexFragmentToHlsl` is one letter from `VertexFragmentToMsl` across the same
`InternalsVisibleTo` grant and returns the same mirror type. A binding table parsed out of HLSL finds no
`[[buffer(n)]]` attributes at all, so every element reads as unreferenced, nothing is bound, and the frame is
black with no error anywhere.

**And `CrossCompiledPair`'s members are named for the STAGE now**, not for HLSL, since one mirror serves both
targets. That is what "the same engine-owned mirrors" in the paragraph above has to mean to be true.

### 12.2 #462 is not taken, and 2.2 is why (M-S2)

> **ADDENDUM 2026-08-23, `18.0.0`: #462 WAS TAKEN, AND M-B1 IS AUTHORED RATHER THAN READ.** Row 8 of the Veldrid
> removal program ([#691](https://github.com/APKiwiOrg/KhaozEngine/issues/691)) replaced `Veldrid.SPIRV` with
> `Silk.NET.Shaderc` plus `Silk.NET.SPIRV.Cross`, which binds SPIRV-Cross's own C API directly, and row 10
> ([#693](https://github.com/APKiwiOrg/KhaozEngine/issues/693)) used the seat this section says does not exist:
> `spvc_compiler_msl_add_resource_binding`, per `(stage, set, binding)`, installed between parsing and emitting.
> Everything below is CORRECT about `libveldrid-spirv` and is kept as the reason the ruling was right at the
> time. What changed is the library, not the reasoning.
>
> **What M-B1 means now.** `KhaozEngine.Gpu/Internal/MslIndexRemap` assigns every resource the program declares
> an index by walking the reflected resources in ascending `(set, binding)` and taking the next value from the
> counter its argument table chooses, with the three counters running across the WHOLE program rather than per
> set or per stage. `MetalShaderIndexTable` is built from that same scheme over the reflected layouts, so the
> table is a pure function of the reflection and needs no emission to read. `MslCrossCompilePin.Identity` carries
> an `indices=authored` token, and the MSL cache payload (format 2) stores `(set, binding, stage)` triples with
> no index, because an index it stored could disagree with the scheme and nothing would notice.
>
> **What came out.** `MetalShaderIndexTable`'s parse of the emitted argument list, the SPIR-V id join 2.2b built,
> `MetalMslStageJoin`, `MetalMslArgument`, and `MetalMslEntryPoint`'s argument reader. M-S5 survives untouched:
> the entry-point NAME is still read out of the emission, because SPIRV-Cross still chooses it.
> `SpirvResourceDecorations` stays in `KhaozEngine.Gpu` with exactly one shipped caller left, `MslBindingOrder`,
> and leaves with [#604](https://github.com/APKiwiOrg/KhaozEngine/issues/604).
>
> **M-B2 is unaffected and its argument is strengthened.** Vertex streams stay pinned at the top of the buffer
> table counting down from 30, resource indices still grow from 0, and the collision assertion still compares the
> two at pipeline creation. What changed is that the engine now KNOWS where the resource buffers went rather than
> having read it, which is the assumption `ResourceBindingModel.Improved` needed and M-B1 had removed.
>
> **Measured: no shipped program moved a byte of MSL.** The authored scheme is the same walk the incumbent's
> per-kind declaration-order arithmetic does, which `MetalShaderIndexTableTests` had been asserting the emission
> already agreed with on all 159 arguments, so all 78 MSL artefacts hash exactly as before. The shape that used
> to separate the two, a fragment reading set 1 alone while set 0 declares a buffer it never mentions, is emitted
> at `buffer(1)` now instead of `buffer(0)`. Section 2.3a's recorded values are about the deleted incumbent and
> stand as history.

#566 banks that the shader back end grows an MSL target via the direct SPIRV-Cross migration, deliberately
deferred to this phase. **That input does not survive contact with the library.** `libveldrid-spirv` exports
three non-incidental C entry points, `CompileGlslToSpirv`, `CrossCompile` and `FreeResult`, and none of them
carries a resource-binding table. `spirv_cross::CompilerMSL::add_msl_resource_binding` is present as a C++
symbol and is not reachable through any supported ABI, on an object `CrossCompile` constructs internally and
never returns. So an engine-owned P/Invoke shim over that library gets exactly what the managed wrapper already
gets, because the managed wrapper is a thin P/Invoke over those same three exports.

Taking #462 in the sense that would matter here means linking SPIRV-Cross directly: a new native dependency
built per RID, with its own packaging story, inside the phase that is also introducing a hand-written
Objective-C interop layer. That is a bigger change than #462 was costed as and it is not this phase's.

**So `Veldrid.SPIRV` stays in the graph after this phase, for the front end and for BOTH back-end targets**,
and `libveldrid-spirv` is still a bundled native per RID, which is the packaging burden #420 partly exists to
reduce. This design does not reduce it and says so. Moving the whole toolchain onto engine-owned code is the
program's CLOSING ACT (section 19), and the three instruments that make it checkable already exist:
`VulkanSpirvByteEqualityTests` and `VulkanSpirvIncumbentParityTests` for the front end, and
`D3D11HlslByteEqualityTests` for the HLSL back end. Phases 2 and 3 built the regression net for a change
neither of them made.

### 12.3 Parity is TWO artefacts, not one (M-S3, M-S4)

The D3D11 byte-equality test carries a warning in its header that phase 3 transplanted and this phase
transplants again: its hash table is baked from that path's own emission, so what it detects is DRIFT, and **a
wrong emission baked once passes forever**. It compares nothing against the incumbent.

So:

1. **`MslCrossCompilePin`**, the options stated as constants with their citation, plus an `Identity` string
   built FROM those constants so a pin change moves every derived cache key by construction.
2. **A one-off in-process parity measurement against the incumbent's own path**, compiling every shipped
   program to MSL through both and asserting byte equality, TAKEN AND RECORDED in this document before the
   first golden run. That is the fact that licenses "no rebake" on the fleet's reference golden family.

**And phase 3's own upgrade is inherited: the measurement is ALSO a standing test.**
`VulkanSpirvIncumbentParityTests` makes the same comparison on every leg, so parity stopped being a fact about
one afternoon and became a fact about the current tree. `MetalMslIncumbentParityTests` does the same here, and
the reason to have both is the same: the equality is NOT true by construction, because `VeldridGpuDevice`
hands GLSL to the three-argument `CreateFromSpirv`, which constructs `new CrossCompileOptions()` and forwards
it, while this path compiles under `MslCrossCompilePin`. The two sets are maintained independently. A red run
there means the committed `metal` goldens are baked on one emission and asserted against another, and the
response is to decide which side moved rather than to re-bake the hash table.

**MEASURED 2026-08-10 by row 9, and it is 76 of 76.** Every shipped stage (34 graphics pairs plus the compute
kernels at all four cascade resolutions) was cross-compiled to MSL twice in one process, once under
`MslCrossCompilePin` and once through a faithful replication of the incumbent's own call
(`SpirvCompilation.CompileVertexFragment` / `CompileCompute` with a default-constructed `CrossCompileOptions`,
which is what the three-argument `CreateFromSpirv` forwards). All 76 emitted stages are byte-identical, with no
exceptions of any size. **That is the fact that licenses "no rebake" on the fleet's reference `metal` golden
family**, and it lands exactly where the pin's own reasoning predicted: the pin states the library defaults, so
the equality is arithmetic rather than luck. It is also a STANDING test now
(`KhaozEngine.Render.Tests/Gpu/MetalMslIncumbentParityTests.cs`), which is phase 3's upgrade inherited, because
the two option sets are maintained independently and a one-off measurement licenses only the afternoon it was
taken.

**The pin's values, and why they are the library defaults.** `HlslCrossCompilePin` already records what
`CreateFromSpirv` does with its options: it forwards them verbatim and derives nothing from
`ResourceBindingModel`, which is not a member of `CrossCompileOptions` at all. So the incumbent's MSL is
emitted under the library defaults, and if `MslCrossCompilePin` states anything else the measurement fails and
the pin is what moves. `FixClipSpaceZ` and `InvertVertexOutputY` stay FALSE for the reason `HlslCrossCompilePin`
gives: they append a clip-space fixup to the emitted vertex shader and the engine already handles both
conventions through `GpuCapabilities`, so a fixup here would apply the correction twice, and on Metal that
would be immediately visible because `ClipSpaceYInverted` is false and `GpuClip.Correct` is the identity.
`NormalizeResourceNames` stays at its default too, and 2.2 rules that flipping it is not available as a lever
for M-B1's name join precisely because it would break this equality.

### 12.4 The compile options are pinned (M-S6)

`MTLShader` passes `MTLCompileOptions.New()`, a default-constructed object, so two defaults are currently
unstated facts about the runner rather than choices.

**`fastMathEnabled` defaults to on**, and fast math changes floating-point results. The committed metal goldens
were baked with it on. Pinning it to on is a no-op today and a guard forever, and flipping it is the kind of
change that moves every pixel with no other symptom.

**`languageVersion` defaults to the newest the OS supports**, which DRIFTS with the runner image. The workflow
already pins `macos-26` by number rather than to `macos-latest` so an image promotion cannot move the GPU under
a golden gate, and the language version is the same class of hazard one level up. Row 1 MEASURES what
`macos-26` reports and pins that value, so the pin is a no-op on the day it lands.

**MEASURED 2026-08-10 on macOS 26 (Darwin 25.6), Apple M2 Max.** A default-constructed `MTLCompileOptions`
reports `languageVersion` = **3.2** (raw `196610`, the packed `(3 << 16) | 2` the enum uses),
`fastMathEnabled` = **true**, and `preserveInvariance` = **false**. So both pins are no-ops on the day row 9
writes them, which is what measuring first was for. Two things to carry forward. The language version is `3.2`
rather than anything Metal-4 shaped, so pinning that number costs nothing today and still stops an image
promotion moving it under a golden gate. And the newer `mathMode` property EXISTS on this OS and AGREES with
the older one, reading 2 (`MTLMathModeFast`) while `fastMathEnabled` reads true: that agreement is what makes
pinning `fastMathEnabled` still a pin on the real setting rather than on a shim nothing reads, and the day the
two disagree is the day the pin moves to `mathMode`.
`KhaozEngine.Render.Tests/Gpu/MetalCompileOptionsPinTests.cs` re-reads all four on every `dotnet test` and goes
red when the OS moves them, which is the drift this decision exists for.

`MslCompilePin` holds both as constants with the citation and derives an `Identity` from them for the cache
key, in the exact shape `HlslCrossCompilePin` and `SpirvFrontEndPin` already use, so a pin change moves every
cache key by construction rather than by remembering. **`preserveInvariance` is left at its default (off)**,
matching the incumbent. It forces position computation to be invariant across pipelines, which matters for
multi-pass depth equality, and turning it on is a follow-up with a trigger (Z-fighting between the depth
prepass and a later pass) rather than a speculative change to a golden-bearing knob.

### 12.5 The `.metallib` cache (M-S7)

The incumbent compiles MSL from SOURCE through `newLibraryWithSource:` at every `CreateShadersFromSpirv` on
every launch, for roughly thirty graphics programs and their compute siblings, and caches nothing, exactly as
the incumbent Vulkan backend compiles every pipeline from SPIR-V at every launch.

A per-program `.metallib` is written to disk and loaded through `newLibraryWithData:`, keyed on the MSL pin
identity, the SPIR-V hash, the device's registry identity and the engine version. Header-validated before
trusting, discarded silently on any mismatch, best-effort so a read or write failure is never fatal and never
crashes a launch. This is S4's disk cache and V-S7's `VkPipelineCache` with a third noun, and M-P4 extracts the
KEY discipline the three share. (**Corrected in place at row 18: M-P4 extracts nothing here.** The row-9
addendum below removed the third implementation, and the two that remain share no key component and no header
field, so the candidate was refused. See the row 18 addendum in 2.8.)

**`MTLBinaryArchive` is DECLINED for v1**, and the decline is argued rather than deferred. It is a compiled
pipeline-state cache one level further down, which is a second and newer mechanism for the same win, with its
own serialisation discipline and its own questions (its behaviour across an OS upgrade, and whether it accepts
a pipeline built from a runtime-compiled library at all). The compile time is in the LIBRARY, which is what the
`.metallib` cache addresses. Filed as a follow-up gated on a measurement showing where the remaining launch
cost is, rather than taken on the assumption that lower is better.

**Addendum, row 9: THE `.metallib` CACHE AS SPECIFIED CANNOT BE BUILT, AND IT WOULD BUY NOTHING IF IT COULD.**
Two independent findings, both measured on an Apple M2 Max under macOS 26 (Darwin 25.6) before any of it was
written. The section above is left standing because its REASONING is the thing that survives.

*It cannot be built.* There is no public API that serializes an executable-type `MTLLibrary` compiled from
source. The concrete `_MTLLibrary` class does carry `-libraryDataContents` and `-serializeToURL:error:`, and
neither is in any SDK header: `serializeToURL:error:` is declared only on `MTLBinaryArchive` and
`MTLDynamicLibrary`. The public route was tried and measured. Compiling with
`libraryType = MTLLibraryTypeDynamic` plus an `installName` works, `newDynamicLibrary:error:` works,
`serializeToURL:` writes a real 10,224-byte `.metallib`, and both `newLibraryWithURL:` and `newLibraryWithData:`
load it back reporting the right `functionNames`. It is still a dead end, because `MTLLibrary.h` says in as many
words that a dynamic library "contains no qualified functions", and asking the reloaded library for one aborts
the process on `validateMTLFunctionType:11161: failed assertion 'type is not a valid MTLFunctionType.'`. So the
only serializable library is one whose functions cannot drive a pipeline.

*And it would buy nothing.* **macOS already caches the MSL-to-library compile across PROCESSES, keyed on the
source.** With the compiler service warmed first so the number is not startup cost: a source compiled by an
earlier run of a different process comes back in **0.02 ms**, and a genuinely novel source costs **68 to 98 ms**
every time. That is precisely the win M-S7 exists to capture, already captured, one layer down and by the OS.

*What replaced it, and why there is still a cache-shaped hole.* The cost the OS does NOT touch is the ENGINE's
half: GLSL to SPIR-V through glslang, then SPIR-V to MSL through SPIRV-Cross. Row 9 measured that at **4,168 ms
for the whole shipped corpus** (42 programs, 76 stages), which is the same cost the Direct3D 11 backend caches
DXBC to skip. So the cache worth having on this backend is an MSL-plus-table cache rather than a `.metallib`
one, and pin 6 of section 2.2b already describes exactly that shape: "a cache hit skips the emission and the
table is derived from it". Row 9 does NOT build it, deliberately, because it is a self-contained addition with
its own key discipline, its own header validation and its own corruption test, and folding it into the row that
introduces the binding mechanism would give a first golden run two candidate causes. It is filed as
[#592](https://github.com/APKiwiOrg/KhaozEngine/issues/592) with this measurement.

**ADDENDUM, #592: THE CACHE LANDED, AS THE SHAPE THE REFUSAL PREDICTED.** Everything above is unchanged and the
follow-up built exactly what the last paragraph specified, which is worth recording because it is the case where
a refusal with a measurement behind it produced a better feature rather than a deferral.

`MetalMslCache` is one file per program under `<local-app-data>/KhaozEngine/metal-msl/<engine version>/`, keyed on
`MetalShaderKey` (which row 9 kept whole for this), holding every stage's MSL, every stage's entry-point name, the
serialized binding table and a compute kernel's workgroup size. Pin 6 is satisfied for real now rather than
vacuously: the table travels in the payload, so a hit reconstructs it through `MetalShaderIndexTable.FromCache`
and hands it to `MetalIndexTableCache` exactly as a fresh one is handed over, and M-R9's handle compare still
holds across a cache hit. The read is consulted BEFORE the front end rather than between the front end and the
cross-compile, so a hit skips glslang as well as SPIRV-Cross, which is why the workgroup size rides the payload:
the Direct3D 11 sibling keeps its front end on a compute hit because its payload is a bare DXBC blob with nowhere
to put three numbers, and this payload is a written structure with a header already.

*Measured, on the same machine as the numbers above.* The shipped corpus of 42 programs emits cold in 3,443 ms and
loads warm in 13 ms from 333 KiB on disk, with the warm pass asserted STRUCTURALLY to have emitted nothing at all
(42 hits, 0 misses, 0 writes) rather than asserted to be faster, because a timing assertion on a shared runner is
a test people learn to re-run. `MetalMslCacheTests.ACacheHit_NeverReachesTheEmitter` is what makes "skips the
emission" a checked fact: it plants an entry under the key of two sources that cannot compile, and the hit
answers where the emitter would have thrown.

*What the payload does that neither sibling does, and why.* It carries a SHA-256 of its own body. A mangled DXBC
fails inside `CreateVertexShader` and a mangled `VkPipelineCache` blob fails the driver's own header check, so
both siblings have a reader below them that refuses a bad payload on their behalf. This one has none: mangled MSL
might still compile, and a mangled TABLE has nothing at all below it, so it would bind the wrong resource and
render a wrong pixel with no error anywhere, which is the class 2.2b exists to close. So the file authenticates,
restates its own key (a file copied or renamed under another key is refused), names its format version, and its
table is re-checked structurally on the way in. Any failure is a miss AND a delete, since an entry that fails once
fails identically on every future launch.

*And the drift test was checked rather than assumed.* `MetalMslByteEqualityTests` compares FRESH emission against
the bake, which matters more now than before: the cache key names the sources, the engine version, all three pins
and (from the review addendum below) the two producing assemblies, but not the `Veldrid.SPIRV` package version,
which is what the pins' own headers say actually freezes the emission (later in 17.36.0 it does name that too,
per #610's note below). So a cached entry could be stale WITHIN one engine version, and a drift test reading one
would report no drift on precisely the change it exists to catch. It
drives `SpirvCrossCompile` directly, in a package that cannot see this cache, and now says so with a test rather
than only in prose.

*What row 9 kept from M-S7 anyway.* `MetalShaderKey` exists, whole, hashing all three pinned option sets and the
whole program's sources, because the follow-up should not have to re-derive which inputs matter. Today it names
programs in error messages, which is not nothing: the seam's `CreateShadersFromSpirv` takes two GLSL strings and
no label, so its short tag is the only stable identity a failure can print. **Pin 6 was satisfied vacuously at
row 9 and that was worth stating**: nothing skipped the emission then, so the table was always built from it, and
the pin's real content was a constraint on any cache that ever landed. One did, and the addendum above is that
constraint discharged rather than restated. `MTLLibrary`'s own header carries the refusal so that the
next reader who finds `-libraryDataContents` in a class dump does not have to repeat this.

**SECOND ADDENDUM, AT #592's REVIEW: THE KEY NAMED THE TOOLCHAIN AND NOT THE READER, WHICH IS A SECOND ROUTE INTO
THE SAME WRONG-PIXEL CLASS.** The addendum above is unchanged and this is the gap its own review found in it.

*What the key covered and what it did not.* Schema, engine version, all three pins, every source. That is the
TOOLCHAIN: everything that decides what SPIRV-Cross emits. But four of the payload's fields are not emitted by the
toolchain at all, they are READ out of the emission by engine code that no pin covers: the entry-point name and
the argument list (`MetalMslEntryPoint.Parse`), the binding table (`MetalShaderIndexTable.Build` on top of
`SpirvResourceDecorations.Read`), the reflected layouts (`SpirvCrossCompile`'s reflect) and a compute kernel's
workgroup size (`SpirvLocalSize.Parse`). (**2026-08-23, `18.0.0`:** two of those four are gone. The argument
list is not parsed and the binding table is not joined, because #693 authors the indices, so what the payload
carries of them is the `(set, binding, stage)` triples alone and the indices are recomputed from the layouts on
every read. The argument in this addendum is unchanged and still binds the two that remain, which is why the
module version ids stay in the key.) Within one engine version, editing any of those four and re-running
serves the OLD payload out of the cache, silently, which is the wrong-pixel-no-error class 2.2b exists to close
arriving through the cache rather than through a bind. The branch's own planted-entry test is the proof that it is
reachable rather than theoretical: a hit answers with a stored table for two sources the emitter would refuse
outright, so the payload genuinely is the only thing consulted.

*The fix is mechanical rather than remembered.* Both producing assemblies are folded into the hashed content by
their `Module.ModuleVersionId`: `KhaozEngine.Gpu.Metal` for the parse and the table, `KhaozEngine.Gpu` for the
reflect, the decoration read and the local size. The alternative was a hand-bumped semantics constant beside the
schema tag, and it was refused for the reason the schema tag itself is only safe: a constant is correct while
every future editor of four files in two assemblies remembers to move it, and the failure of forgetting is
SILENT, which is precisely the property that makes this class expensive. The MVID is written by the compiler on
every build, so it cannot be forgotten.

*The cost, stated so the trade is readable.* A developer rebuild of either assembly invalidates the whole cache
and re-emits the corpus once, 3.4 seconds on the measured machine. That is the CORRECT behaviour rather than an
overhead: a rebuild is exactly the moment a reader may have changed, and 3.4 seconds once per build is the price
of never serving a payload the old code wrote. A shipped build's assemblies are compiled once, so their MVIDs are
fixed for the life of the release and a player's cache behaves exactly as it did before. The schema tag went to
`v2` because the fields changed.

*What is still open, and it is the same on both backends.* The `Veldrid.SPIRV` package version is not an engine
assembly, so no MVID moves when it does. That channel is
[#610](https://github.com/APKiwiOrg/KhaozEngine/issues/610)'s own scope and stays open for Direct3D 11 as well as
for this backend, which is why the fix here does not close it.

> **Closed later in 17.36.0.** #610 landed on both backends at once: `SpirvToolchainVersion` reads the package's
> assembly and informational versions off the loaded assembly and both keys hash it, with both schema tags bumped
> to `v3`. It lives in `KhaozEngine.Gpu` because the `Veldrid.SPIRV` edge does, and crosses to both backends as a
> string, so neither takes a Veldrid type reference the IL walk would fail on.

*Three smaller review findings landed with it, all on the read side of the payload.* The table rebuild now takes
the payload's STAGE SET and refuses anything that is not one of the two shapes a Metal program has, then refuses
any entry naming a stage outside that set: an index was read out of one stage's emitted text, so a compute
payload carrying a fragment entry, or a one-stage graphics payload where the emission always produces a pair,
describes a bind nothing in the payload can justify. Every count is now bounded BEFORE it is allocated, because
the hash is an authenticity check and not a sanity one: a file rewritten whole is authentic and arbitrary, and a
count read straight into an allocation raises `OutOfMemoryException`, which is deliberately outside the caught set
and would therefore escape the "every failure is a miss" posture and take the process rather than the entry. And
the null-key edge answers a miss again on all three disk caches, which extracting the file plumbing into
`GpuDiskCache` had turned into a throw out of members whose whole contract is that they never raise one.

### 12.6 Three things this backend must not "fix" (M-B4, M-B5)

All three will be proposed from a Metal seat, which is exactly why each is written down.

**S5's holed-signature sinks stay.** They are FXC-and-WARP specific, Metal has ALWAYS tolerated the holes (the
memory record says so for both the vertex-input and the interpolant cases), and the D3D11 leg ships until the
closing act, so removing a sink because Metal tolerates it corrupts WARP. This is the third design that has had
to write that sentence.

**Later resolution (#729):** the native conditional pixel-readback proof now samples a higher binding
before a lower one and verifies both runtime branches. The texture-sampling restriction below is retired.
The historical decision is retained here. Current authoring rules live in `docs/USING-KHAOZENGINE.md`
and `docs/DEPENDENCY-SEAMS.md`.

**The "sample all textures up front in binding order" shader discipline stays**, even though M-B1's table
removes the SPIRV-Cross behaviour that made it necessary for this backend. Same reason: the Veldrid Metal leg
is still selectable and still numbers by first-sample order. It comes out with that leg, in the closing act,
not before.

**And the one-uniform-buffer-per-pipeline invariant stays in force until MM6 says otherwise (M-B4).** 2.3 is
the argument. A shader change on the strength of an untested hypothesis about somebody else's cross-compiler is
exactly what the memory says cost four separate diagnostic sessions.

**`SpirvLocalSize` is unchanged.** The compute workgroup size is hand-parsed out of the SPIR-V module today
because the seam's `IGpuComputeShader.ThreadGroupSize*` must report it, and Metal needs the same numbers for
`dispatchThreadgroups`'s `threadsPerThreadgroup`. The incumbent gets them from
`ComputePipelineDescription.ThreadGroupSize*`, which is the same source.

---

## 13. Compute, MSAA, staging and readback

**Compute (M-C1, M-C2).** Compute and graphics bindings are tracked separately with separate dirty arrays and
separate bound-pipeline slots, as the seam requires, so a compute bind never disturbs a graphics one.
`SetComputePipeline` and `Dispatch` end any open render encoder first (M-A5). The compute encoder is created
with the default SERIAL dispatch type, which is what makes M-H4 true. `Dispatch` issues
`dispatchThreadgroups:threadsPerThreadgroup:` with the group counts the seam passes and the pipeline's
`threadsPerThreadgroup` from `SpirvLocalSize`, reproducing the incumbent. Storage buffers are plain buffers at
a `[[buffer(n)]]` index with the pipeline's buffer mutability declared at creation the way the incumbent
declares it. C2's RAW byte-address forcing was an artefact of what SPIRV-Cross emits for HLSL and V-C4 already
ruled it has no analogue elsewhere, and there is no SRV-versus-UAV auto-unbind either, which is a D3D11
binding-model artefact whose Metal occupant is automatic tracking.

**Corrected at row 11: the buffer MUTABILITY is NOT declared at creation, and there is no
`MTLComputePipelineDescriptor` in this backend at all.** The sentence above says the pipeline declares it "the
way the incumbent declares it", and reproducing that is unsound for the reason 2.2b rules on everywhere else.
`Veldrid.MTL.MTLPipeline`'s compute constructor walks the resource layouts in declaration order and increments
its own `bufferIndex` per buffer-kind element, writing `MTLMutabilityImmutable` for a uniform or a read-only
structured buffer and `MTLMutabilityMutable` for a read-write one. That counter is the per-kind
declaration-order arithmetic the whole binding ruling removes as an authority: it marks the mutability of
whichever buffer sat at the counted index, which is wrong exactly when the emission's order and the
declaration's order differ, and it would be a shipped path carrying the arithmetic.

**The hint is redundant rather than merely unsafe, which is why the answer is to drop it rather than to
re-derive it through the table.** `MTLMutabilityDefault` means "infer from the function's own declaration", and
SPIRV-Cross emits a uniform as `constant`, a read-only storage buffer as `const device` and a read-write one as
plain `device`. So the inference produces the incumbent's intended answer wherever the incumbent's counter is
right, and still produces it where the counter is not. Taking
`-newComputePipelineStateWithFunction:error:` instead of the descriptor route drops the descriptor, the
`MTLPipelineBufferDescriptorArray` and the counter in one move, and leaves the interop layer three classes
smaller. What would reopen it is a reason to set something the function cannot imply
(`maxTotalThreadsPerThreadgroup`, or `threadGroupSizeIsMultipleOfThreadExecutionWidth`), neither of which has a
seam member behind it, which is section 8.4's standing test for a Metal-native capability.

**MSAA (M-C3).** `MaxMsaaSampleCount` reproduces `MTLGraphicsDevice.GetSampleCountLimit`, which walks
`_supportedSampleCounts` from the top and returns the first supported count, ignoring both of its parameters,
and the pin carries the citation. **The pin also carries the note that the argument-ignoring is CORRECT**,
because `supportsTextureSampleCount:` is Metal's only sample-count query and it takes no format, so
`MaxMsaaSampleCount` on Metal is format-independent by construction. `VeldridMap.MaxMsaaSampleCount` takes a
MIN over three formats and on Metal all three answer the same, so the min is a no-op and reproducing it means
reproducing the same single answer. A native backend that "improved" this by asking per format would be
inventing a question the API cannot answer, which is precisely the C4 and V-C5 failure in a new costume, and
this is the third phase to have to write that down. `AntiAliasing.ResolveFor` clamps against the result and
`scene3d_hdr_msaa` is baked under it. The implementation issue re-reads the incumbent's source before writing
the reproduction, which is phase 3's row-15 correction inherited as a PROCESS rule rather than as a fact.

**Corrected at row 14: `MaxMsaaSampleCount` is ROW 16's and only the RESOLVE is row 14's, which is a split row 4
already made in shipped code and which section 18's row-14 cell had not caught up with.** That cell names the
capability alongside the resolve. Row 4's `MetalGpuDevice` pins `MaxMsaaSampleCount` to 1 with a comment saying
in as many words that M-C3's reproduction is row 16's, because row 16 IS the capability read and its
zero-permitted-difference parity test against the incumbent is what would catch a wrong answer. Row 14 needs no
sample count at all: `ResolveTexture` asks whether the source is multisampled and the destination is not, and
reads both off the two textures. So the two rows do not overlap and neither is short. The paragraph above stands
unchanged as the instruction to whoever writes the capability, and the PROCESS rule in its last sentence is the
load-bearing part of it.

**The resolve (M-C4).** `ResolveTexture(src, dst)` opens an empty render encoder with the MSAA source as
`colorAttachments[0]`, `loadAction = Load`, `storeAction = MultisampleResolve` and the destination as
`resolveTexture`, then ends it, at mip 0 layer 0, outside any live encoder. That is the incumbent's shape and
its own TODO says the approach destroys the source texture's contents, which diverges from what
`ResolveSubresource` and `vkCmdResolveImage` do. It is reproduced anyway: the engine's MSAA sources are
re-cleared at the start of the next frame's pass, discarding is the bandwidth-correct answer on this
architecture, and it is what the goldens were baked against. **The divergence goes in the package README** so a
consumer sees the default's source lifetime. The explicit `preserveSource: true` overload uses
`StoreAndMultisampleResolve` for mid-frame snapshots followed by more drawing, including water column colour.
MSAA textures use Private storage, so subsequent passes can reload them. Folding the resolve into the producing
pass's store action remains separate work, and 2.5 records why it is deferred.

**Row 14 built it, and it needed a SECOND descriptor member rather than a wider first one.** A resolve pass is
one colour attachment, no clear, no depth and no second attachment, so `IMetalRenderApi` gains
`CreateResolveDescriptor` beside `CreateRenderPassDescriptor`, and both are released through the one existing
`ReleaseRenderPassDescriptor`. Widening `MetalColourAttachment` with a resolve texture and `MetalStoreAction`
with a resolve member would have expressed exactly the FOLDED resolve #596 defers, and a deferral that leaves
the mechanism sitting on the ordinary pass path is a deferral in name only. `MTLRenderPassDescriptor`'s own
header said "No `resolveTexture`: M-A4 keeps the standalone resolve encoder", which reverses the implication and
is corrected in place: the standalone encoder IS a render pass and its descriptor is the one place a resolve
texture is named.

**And it is the ONE place in the backend that opens a render encoder outside `MetalRenderPassSchedule`.** The
schedule's invariant (a pass is never both OPEN and owed a clear) survives it because the encoder is opened and
ended inside the one call, and that invariant is only ever read at `EndPass`, by which time nothing is open.

**Corrected after row 14's review: M-A5 does NOT take its ordinary course here, and the resolve has to end the
open pass ITSELF.** The first draft of this paragraph said a resolve ends an open pass through the scope, the way
the other four transfer members do. It does not, and the reason is the one thing that makes the resolve different
from them: they open a BLIT encoder, which is a different kind, so `EnsureBlitEncoder` ends what is open on the
way in. A resolve opens a RENDER encoder, the SAME kind a draw uses, so `EnsureRenderEncoder` short-circuits on
an open pass and hands the caller's own scene encoder back with the resolve descriptor unused, and the
`MultisampleResolve` store action is never set on anything. The pass then ends normally, the command buffer
completes with a nil error, and the destination keeps whatever it held, which is a previous frame's contents on
the shipped `Scene3D.ResolveDepthNormal` path, where two back-to-back resolves are issued with the pass open. So
`ResolveTexture` calls `EnsureNoEncoder` first, before the descriptor is even built, which is the incumbent's own
order (`EnsureNoBlitEncoder`, `EnsureNoRenderPass`, then a DIRECT encoder creation). Plain `EnsureNoEncoder`
rather than `EndPass`, because the incumbent's `ResolveTextureCore` calls plain `EnsureNoRenderPass` and leaves a
clear-only pass's pending clears owed across the resolve. The epoch bump is unchanged and is M-R4 taking its
ordinary course.

An out-of-range requested sample count THROWS at texture creation rather than silently falling to 1, which is
C4's departure inherited for C4's reason: the engine clamps upstream so nothing legitimate reaches the throw,
and a silent MSAA downgrade presents as a golden mismatch that reads like a rendering bug.

**Staging and readback (M-C5, M-C6). This is the highest-risk parity surface in the design and it earns its own
paragraph, for the same reason it did in phase 3.** Every golden in the suite reads back through
`IGpuDevice.Map(staging, ...)` and consumes `MappedData.RowPitch`. The incumbent backs a staging texture with a
`MTLStorageModeShared` `MTLBuffer` rather than a linear texture, sized by walking every mip level, and computes
the subresource layout IN SOFTWARE: `MTLTexture.GetSubresourceLayout` returns a row pitch and a depth pitch
from `FormatHelpers.GetRowPitch` and `GetDepthPitch` over the mip's storage dimensions clamped to the block
size, and `Util.ComputeSubresourceOffset` gives the offset. **A different arithmetic garbles all 36 goldens at
once.**

So the buffer backing and the software layout computation are reproduced byte for byte, and a device-free test
computes the layout for a spread of formats, sizes, mip levels and array layers and asserts it against a
checked-in table taken from the incumbent's own arithmetic. That converts "should be identical" into a checked
fact before a single golden is run, which is exactly what S3 did for the emitted HLSL and V-C7 did for the
Vulkan staging layout. Asserting the rows are tightly packed and moving on may well be right and is the wrong
posture, because the goldens depend on the arithmetic rather than on the assertion.

`Map(staging, Read)` WAITS on the timeline's last submitted value before returning the pointer (M-C6), counted
as a drain. The incumbent's `MapCore` returns `contents()` immediately with no wait, which works today only
because `GpuReadback` submits and drains before mapping, so the seam's guarantee currently rests on a caller
convention rather than on the backend. Getting it wrong returns a pointer to bytes the blit has not written
yet, which reads as an intermittently wrong golden, and an intermittently wrong golden on a real device is the
worst failure shape a five-legged blocking matrix has. `Unmap` is a no-op, as it is in the incumbent, because
`contents()` needs no unmapping on a `Shared` buffer.

---

## 14. Capabilities and diagnostics

`ReadCapabilities` stays the single source both `GpuDeviceContext.Capabilities` and `IGpuDevice.Capabilities`
come from, after they drifted before 15.2.0. The native device implements one and the context reads it from the
device.

| Member | Native source | Parity |
|---|---|---|
| `ClipSpaceYInverted` | **false**, with no viewport trick needed (7.3) | identical |
| `DepthRangeZeroToOne` | true | identical |
| `DeviceName` | `MTLDevice.name`, verbatim, NOT trimmed | identical by construction, given M-N1's default selection |
| `SamplerAnisotropy` | **true**, hardcoded, reproducing `GraphicsDeviceFeatures(samplerAnisotropy: true)` | identical |
| `SamplerLodBias` | **false**, because `MTLSamplerDescriptor` has no LOD bias at all | identical, and it is the one capability that differs from both other native backends |
| `MaxMsaaSampleCount` | the incumbent's own computation reproduced, format-independent by API (M-C3) | asserted identical, and satisfiable by construction rather than by luck |
| `SupportsShadowMaps` | the incumbent's own question: is `R32_Float` usable as BOTH render target and sampled (**corrected at row 16: that question has NO device call in it on Metal, so this is a CONSTANT true. See the addendum below**) | asserted identical |
| `SupportsCompute` | true | identical |
| `SupportsCompletionFences` | **true** (M-F4) | identical, and it was already true |

**ZERO permitted differences (M-G1)**, which is phase 3's bar rather than phase 2's, and it is right for the
same reason: the incumbent Metal backend has no capability defect to correct. The test carries the
reflection-completeness check phase 2 called the guard that matters most, that the comparison covers every
member of `GpuCapabilities`, so a member appended later cannot silently weaken the assertion. It runs in one
process on the Metal leg.

**Row 16 addendum, corrected in place: `SupportsShadowMaps` is a CONSTANT here, and `MaxMsaaSampleCount`
landed in this row rather than in row 14.**

The table's `SupportsShadowMaps` cell reads as though a device were being asked something, which is what it
means on the Vulkan sibling, where the same row is a real `vkGetPhysicalDeviceFormatProperties` call. Asking
the incumbent's question ON METAL turns out to have no device call in it at all. `VeldridMap.SupportsShadowMaps`
calls `GetPixelFormatSupport`, `MTLGraphicsDevice.GetPixelFormatSupportCore` asks
`MTLFormats.IsFormatSupported`, and that switch has no `R32_Float` case and falls through to
`default: return true`. The rest of the method only fills in a `PixelFormatProperties` struct nothing on this
path reads, and returns true for a `Texture2D` unconditionally. So the incumbent answers TRUE on every Metal
device in existence, and reproducing its question faithfully means reproducing a constant. Asking Metal a REAL
question instead is M-N3's parity exception biting on the one member where it can: a native read could only
ever DIFFER, and a difference here is not a red leg but the shadow path degrading to blob shadows on one
backend with nothing reported, which is the phase-3 failure this section already inherits by name.

`MaxMsaaSampleCount` is section 18's row 14 in the breakdown and section 14's table here, and the two rows
cannot both own it: a capability read that leaves it pinned at 1 cannot be at ZERO-difference parity, because
an Apple M2 Max reports 4 and the parity test runs on a real device the day it is written. So M-C3's walk is in
`MetalCapabilityRead` with the rest of the table, and row 14 READS the capability rather than computing a
second answer for the resolve. The pin's substance is unchanged: the walk is
`MTLGraphicsDevice.GetSampleCountLimit`'s own, downward from 32 over `-supportsTextureSampleCount:`, and the
argument-ignoring is recorded as correct rather than carried.

**Two phase-3 lessons are inherited by name rather than rediscovered.** `DeviceName` is NOT trimmed: the
incumbent takes `_device.name` as it comes, so a trim on the native path alone would fail parity on any device
whose reported name carries padding. And `SupportsShadowMaps` asks what the incumbent ASKS rather than what the
member's name suggests, which is the row-18 correction where a first implementation read "attachment" as
depth-stencil attachment for a colour format and would have answered false on every device in existence, with
the failure silent (the shadow path degrading to blob shadows on one backend with nothing red). Writing down
what a member's name suggests instead of what the incumbent asks is a parity failure by construction.

**The shared point and linear samplers WRAP on all three axes**, built from wrap-addressed descriptions and NOT
from the identically named `GpuSamplerDescription.Point` and `.Linear` statics, which default every axis to
CLAMP. The seam says so in writing on `IGpuDevice.PointSampler`, and reading the address mode off the statics
because the names matched cost two goldens on the D3D11 leg. This paragraph exists because the same mistake is
available a third time. The incumbent's other sampler mappings are reproduced exactly, including the two
conditionals (the border colour set only on macOS-family devices, and the comparison function set only when the
description carries one) and `maxAnisotropy` clamped to at least 1. G1's ruling applies: reachable hardcodes are
reproduced and unreachable degradations are not, and the border-colour conditional is reachable.

**Software rasterizer (M-G2).** Apple ships no software Metal rasterizer, so `softwareAdapter` is FALSE with
confidence rather than null. That is a genuinely different answer from "nobody asked", which is what
`GpuDeviceDiagnostics` documents null as meaning, and the Veldrid Metal path keeps the default (null), which is
correct because it cannot answer. CI pins nothing, and section 5 says why.

**Validation (M-G3, M-T7).** `KE_METAL_VALIDATION=0|1|shaders` maps onto the process-level `MTL_DEBUG_LAYER`
and `MTL_SHADER_VALIDATION` variables the Metal runtime reads at device creation, plus an engine-side log line
recording which tier was armed and a WARN when the variable was set after the runtime had already read it.
**There is no package to install anywhere**, which is a materially cheaper gate than V-T4's net-new CI work.
**Whether in-process environment mutation actually reaches the framework is a ROW-1 SPIKE rather than an
assertion**, because Metal API validation is a process-launch mechanism and no phase-3-style "install a layer"
answer exists. If it does not work, the CI leg sets the variable in the job environment and the local answer is
a documented prefix on the run command, which is worse ergonomics and no less correct. Section 16 records what
neither tier buys.

**Command-buffer errors and device loss (M-G4).** Metal reports command-buffer failures ASYNCHRONOUSLY:
`status` becomes `Error` and `error` carries an `NSError` whose `MTLCommandBufferError` code distinguishes the
classes that matter here, including the GPU-restart and timeout cases. The incumbent reads `status` in exactly
one place (`WaitForIdleCore`, to decide whether to wait) and never reads `error` at all, so a Metal device loss
today is invisible to the engine and to telemetry. The completion handler reads both in EVERY configuration,
latches the first failure with its code and localized description AT THE FAULT SITE, flips the liveness token
so all subsequent disposals are no-ops, and surfaces the reason through the existing `deviceLossReason` header
field. Phase 3's `CheckResult` lesson applies: a latch built on checks that compile away in Release never
fires, so this one is not `[Conditional("DEBUG")]`. That closes #427 for the Metal leg on the day the backend
lands, which is the correct time, because retrofitting the reporting after the first field crash wastes the
crash.

**Frame capture (M-G5).** `MetalFrameCapture` exists in `KhaozEngine.Gpu` today and reaches Veldrid's private
`_commandQueue` field by reflection, returning zero and skipping the capture if the layout differs. This
backend owns the queue, so the native path hands the pointer in and the reflection is unnecessary, and the
capture stops being one Veldrid refactor away from silently not working. The reflection version stays for the
Veldrid Metal leg for as long as that leg ships. The append audit's third silent site (4.2) is the gate that
decides which path runs, which is why this is a row rather than a nicety.

**Row 16 addendum: the capture path could not be EXECUTED by a test until a guard was added, and that is a
device fact rather than a preference.** `-startCaptureWithDescriptor:error:` in a process that was never
launched with `MTL_CAPTURE_ENABLED=1` raises an Objective-C exception rather than answering false through its
error parameter, and an Objective-C exception crossing a managed frame is a process abort that the routine's
own `try` cannot intercept. So the whole capture path would have been untestable and the row would have shipped
an interop route nobody had ever taken, which is exactly the shape row 12 wrote a rule against. Measured on an
Apple M2 Max under macOS 26: `-[MTLCaptureManager supportsDestination:]` answers NO for BOTH destinations in
that case, so asking it first makes the raising call unreachable in precisely the case that would raise. With
the guard, both arms run for real: unset, the guard answers false and nothing starts, and with the variable set
the capture starts from the native queue pointer and writes its `.gputrace` bundle. The reflection that
survives for the Veldrid leg is its own named member (`VeldridMetalCommandQueue`) rather than a step inside the
capture, so a `[GpuFact]` asks a live Veldrid Metal device for the queue directly and the next Veldrid rename
is a red test instead of an empty output directory.

**And the CONSUMPTION site is the present boundary, which is row 15's.** A capture brackets a whole frame
between two presents rather than one submit, so `MetalGpuDevice.ServiceFrameCaptureAtPresentBoundary` is what
row 16 builds and what row 15 calls after presenting the drawable. Until then an arm taken on a HEADLESS native
device is consumed by nothing, which is the honest position rather than a gap: a headless device presents no
frames.

**Counters (M-G6).** `FramesBegun`, `DrainCount`, `DrainMs`, `BackpressureStallCount`, `BackpressureStallMs`,
`OffTimelineDeferred`, `OffTimelineOutstanding`, `AcquireWaitCount` and `AcquireWaitMs` are all populated from
the struct as it stands, with **NO seam addition**. Phase 3 appended the acquire pair for its own MV2 and this
phase reads it for M-W4 at no cost, which is a template paying out rather than a coincidence.
`BackpressureStallCount` counts the ring acquire ALONE here, where on Vulkan it folds in the command-buffer
slot wait, so its doc comment gains a sentence saying the second meaning is Vulkan's rather than universal.
They leave through `IGpuDevice.Counters`, are forwarded by `GpuDeviceContext` and `AppWindow`, and reach a
capture as sample-row channels, which is the path gate 4 reads.

**One counter would be genuinely useful and is deliberately NOT added: encoder boundaries per frame**, which is
the number MM1 is really about. It is available device-free from M-T2's budget sink, where it is a frozen
marginal rather than a runtime counter, and appending a member to a shipped seam struct for a number one
backend can answer is exactly the "no seam change" claim phase 3 warned costs a gate its result.

---

## 15. Test plan

| Layer | What it covers | Runs where |
|---|---|---|
| The 36 committed `metal` goldens, shared family (M-T1) | Pixel equivalence against the SHIPPED Metal backend on the SAME REAL DEVICE, at the one global tolerance of 0.06 absolute per channel where zero of the 1728 values in a golden grid may exceed it. No rebake | New `metal-native` leg, full suite on every trigger |
| `CrossBackendGoldenTests` | Unchanged. Still three families, still the 0.20 ceiling. **It is also the thing that would catch a bad `metal` bake, and the metal family is the reference the other two are read against** | Every `dotnet test` |
| **The MSL index-table test (M-T3)** | "Everything compiles and every pixel is wrong", arriving through the MSL door. Every emitted entry point across every shipped program, paired against the pipeline's layout array and each layout's element array. **Taken BEFORE the first golden run** | Every `dotnet test` |
| Vertex-stream collision assertion (M-B2) | That no index M-B1 read out of any vertex function reaches the top-pinned stream range, for every shipped program. The one thing standing between two index spaces | Every `dotnet test` |
| Native-call budget, device-free `[Fact]` (M-T2) | The Metal fan-out class through `IMetalEncoderSink`: argument-table writes, draws and dispatches, and ENCODER BOUNDARIES | Every `dotnet test`, both cheap legs |
| MSL byte equality per program (M-S3) | Back-end DRIFT, understood as drift and not as parity (12.3) | Every `dotnet test` |
| `MetalMslIncumbentParityTests` (M-S3) | That the two independently maintained option sets still emit the same bytes. A red run means the committed goldens are baked on one emission and asserted against another | Every `dotnet test` |
| The one-off MSL parity measurement (M-S4) | What actually licenses "no rebake". Taken once, in process, RECORDED in this document before the first golden run | Once, before the first golden run |
| `NativeVsVeldridMetalCapabilityParityTests` (M-T4) | Silent capability drift, ZERO permitted differences, plus the reflection-completeness check | Metal leg |
| **Metal API validation, two tiers (M-T7)** | `MTL_DEBUG_LAYER=1` on every native-leg run and `MTL_SHADER_VALIDATION=1` on the scheduled run. Encoder-state, argument-range and pipeline-compatibility errors, plus in-shader bounds. NOT a synchronisation validator (section 16) | Every native-leg run, and the schedule |
| Shared uniform-ring semantic tests, third adapter (M-T5) | Section 9.4's seven shared rows, run against all THREE backends' rings through the one test-only interface in `KhaozEngine.TestSupport.Gpu` | Every `dotnet test` |
| Ring stride and bind-window invariant, device-free (M-M4) | `frameBase + rangeOffset + callerDynamicOffset + size <= (frame + 1) * stride` for every shipped set shape | Every `dotnet test` |
| Staging subresource layout table test (M-C5) | A garbled readback on all 36 goldens at once | Every `dotnet test` |
| **Encoder-scope invalidation test (M-R4)** | Record a draw, force an encoder end through a blit, record a second draw, assert the second re-issued its vertex-stream binds. The corruption the incumbent avoids only through a second defect (2.1). Plus: a redundant pipeline bind re-activates nothing (M-R8) | Every `dotnet test` |
| Index-table invalidation test, device-free (M-R9) | That a pipeline switch between two programs with identical index tables invalidates nothing, and that one between differing tables invalidates exactly the slots whose indices moved | Every `dotnet test` |
| Clear-folding test, device-free (M-A2, M-A3) | Per-attachment `loadAction` for a three-target framebuffer, and the clear-only pass still clearing | Every `dotnet test` |
| Viewport and scissor guard test (M-A6) | Exactly one viewport call and one scissor call per framebuffer CHANGE, zero for a redundant rebind, and zero scissor calls at all when the bound pipeline has scissor test off | Every `dotnet test` |
| Autorelease-pool architecture test (M-N5) | That every public entry point which can create an autoreleased object wraps its body, over the type graph rather than by review | Every `dotnet test` |
| Timeline and fence unit tests (M-F1) | Monotonic signal, non-blocking `Signaled`, `Reset` re-arming, and the drain counting into `DrainCount` and `DrainMs` | Every `dotnet test` |
| Recording-contract test, device-free | N lists open concurrently, interleaved records, submitted out of record order, per-list order asserted and concatenated in SUBMIT order | Every `dotnet test` |
| Drawable-boundary test, device-free (M-W5) | The nil-drawable frame: orphan target bound, recorded, submitted, present skipped, `FramesBegun` incremented | Every `dotnet test` |
| `CopyBuffer` alignment assertion (9.3) | That no shipped call site produces an unaligned offset, so the named throw is unreachable | Every `dotnet test` |
| Uncommitted-command-buffer bound (6.1) | That the backend never holds more uncommitted buffers than `FramesInFlight` plus one | Every `dotnet test` |
| **MM6's two-uniform-buffer probes (2.3)** | Whether the one-UBO constraint is a property of the incumbent's numbering or of Metal, with a pixel READBACK assertion rather than a no-throw assertion. **Taken and PASSED at row 17, and the probes STAY: THREE pixel rows plus the device-free mechanism row, all in `MetalTwoUniformBufferGpuTests` (2.3a)** | Metal leg, gate 3, and the mechanism row on every `dotnet test` |
| Full `macos-26` suite | 0 failed, no new skips, 0 skipped in the two `[GpuFact]` assemblies, passed at or above the incumbent's on the same commit | Metal leg, every trigger |
| `OpenListTrackingGpuDevice` | Nested `Begin`. Stays the PORTABLE guard, passes trivially here, and is NOT evidence about this backend | Every `dotnet test` |
| `GpuFactSkipReasonTests` extension | That `KE_GPU_TESTS=probe` still answers correctly once a third provider registers | Every `dotnet test` |
| `GpuDeviceLifecycleTests` | Concurrent create, use and dispose against the native provider | Metal leg |
| `GpuBackendKindAppendAuditTests` | The audit sites, extended for `MetalNative`, with the three silent ones (4.2) each carrying a row | Every `dotnet test` |
| `ArchitectureTests`, `VeldridLockdownTests`, `GpuPublicApiTests`, the no-Veldrid pair, the MSL-half-only edge | Zero renderer changes, no Veldrid leakage, opt-in isolation, that the backend names no HLSL cross-compile member, and that no view factory is reachable from the recording type | Every `dotnet test` |
| Phase 2 and phase 3 frozen marginals, unchanged across M-P4 | That the extraction moved code and changed no behaviour on either existing backend | Every `dotnet test` |

**The budget test's gate, stated the way T2 and V-T2 state it.** The gate is (a) structural invariants: ONE
array call per (kind, stage) per full activation and never one per element, an offsets-only rebind at exactly
one call per visible stage, exactly one viewport call and one scissor call per framebuffer CHANGE with zero for
a redundant rebind, zero encoder boundaries between two draws in one pass, and zero record-time buffer
allocations. (b) Marginal per-draw deltas: 5 distinct meshes against 1, and 18 draws against 6, must move the
total by an exact per-draw delta. (c) Trace identity for 8 instances of one mesh against 1. (d) An upper bound
on encoder boundaries per frame. Absolute totals are documentation and may be updated freely, because a test
that is routinely edited to match reality stops being a gate.

**One marginal is a REGRESSION target rather than a parity target, and it is worth naming.** The incumbent
re-binds every vertex stream on every draw (2.1). The native backend binds a stream only when it changed, so
its per-draw marginal is strictly lower, and the budget test freezes the LOWER number.

**CI (M-T6), and the cost conversation has changed twice in this program's life.** A `metal-native` matrix leg
on hosted `macos-26` with `KE_GRAPHICS_BACKEND=metal-native`, `KE_GPU_TESTS=1`, `KE_METAL_REQUIRED=1` and
`MTL_DEBUG_LAYER=1`, running the FULL suite on every trigger, matching the incumbent Metal leg's
`fullSuite: always` tier exactly. It is a GUEST in the `metal` family, so `KE_UPDATE_GOLDENS` stays empty on it
for every trigger and it sits a bake dispatch out entirely, and `GoldenCompare.BakeRefusal` already derives
guest-ness generically so that costs no new code. The repository is PUBLIC, so hosted runners are free and the
historical macOS billing multiplier is gone. The incumbent Metal leg already runs the full suite on every
trigger, so matching its tier is the cheap option rather than the expensive one.

**This leg is the strongest regression net in the program and that changes what the design can lean on.** The
D3D11 native leg runs golden-only on push. The Vulkan native leg runs golden-only on push, on a software
rasterizer, with no swapchain coverage at all. This one runs everything, on a real GPU, every time. It is why
2.6's hazard ruling cuts the way it does, and it is what bounds the interop risk in 3.1.

`KE_METAL_REQUIRED=1` is phase 3's row-19 lesson inherited by name: rows that need a native device return early
when the probe refuses the machine, a dormant row is NOT a skip, and a zero-skipped gate could otherwise be
satisfied by rows that asserted nothing. On this leg the refusal throws and names what the probe objected to.

**Addendum, at row 19: arming tier one is not free the way M-T7 says, and the correction has two measurements
behind it.** M-T7 calls `MTL_DEBUG_LAYER=1` "an environment variable with no install and no measurable cost at
this scale", and the COST is indeed nothing. What it has instead is a failure MODE, and #591 recorded it as a
property of `MTL_DEBUG_LAYER_ERROR_MODE=assert`, which reads as "do not set that variable and you are fine".
**Assert is the DEFAULT.** The first armed run of the whole assembly aborted the test host on the first
objection: 5956 of 6039 rows reported, then "Test Run Aborted", which is a gate that cannot pass silently and
also cannot tell you about the six thousand rows it never reached.

`MTL_DEBUG_LAYER_ERROR_MODE=nslog` was measured as the obvious alternative and is **REJECTED**: it stops the
abort and reports nothing at all to the captured stream, not even the layer's own "Metal API Validation
Enabled" banner, so the leg would upload an artifact named for a tier that neither failed nor testified. An
empty artifact under a true name is the failure mode #423 is about, arriving from the other direction.

**So the layer runs at its default and the rows that provoke it on purpose stand down IN-PROCESS**, which is
#591's own second option, chosen for its own reason: a filter in the workflow goes stale where a dormancy check
beside the row it guards does not. `MetalValidationDormancy` is the one reader of that fact, and the bar for
using it is narrow: the row must do something legitimate in a test and illegitimate in a shipped frame. Four
qualify, and the last two are the interesting ones.

- The row-1 interop spike records the offset setters on a render encoder with no pipeline bound, because it is
  measuring the `objc_msgSend` ABI rather than drawing.
- The validation-reader row asserts that a variable set in-process is tellable apart from one set at launch,
  which is unobservable in a process launched with it.
- **MM6's incumbent CONTROL reproduces the Veldrid Metal mis-binding on purpose**, and the layer's objection is
  `Fragment Function(main0): missing Buffer binding at index 0`. That is 2.3a's mechanism exactly: the
  incumbent writes the fragment's buffer at index 1 while the emitted function reads index 0. **Metal's own
  validation layer confirms MM6 from outside this document's reasoning about it**, on the first run anyone armed
  it, which is a stronger form of the same evidence than the pixel readback and was not available when 2.3a was
  written. The native measurement in that row is untouched and still runs under validation.
- **The GPU-skinning spike's variant 3 is the SAME shape in a different file, and it is the row the lesson below
  predicted.** `GpuSkinningReproGpuTests.FoldMatrixIntoBoneBuffer_VertexReadsOneResource_ReadsEveryBone` is the
  offscreen record of the original skinned-model failure that #604 keeps: its vertex stage reads the combined
  bone block at set 0 and nothing else, its fragment reads a frame UBO at set 1 and nothing else, which is 2.3a's
  third shape exactly. It went unattributed for as long as it did because the mis-bind costs its assertion
  NOTHING: the fragment's only use of that buffer is `Tint * 1e-30`, present to put a second uniform buffer in
  the pipeline rather than to be read, and the bone columns the row measures come from the vertex stage, which
  binds correctly. So a pixel probe designed to catch the mis-bind is silent here and the layer is not. Attributed
  by filter bisection at [#621](https://github.com/APKiwiOrg/KhaozEngine/issues/621), and stood down on the
  INCUMBENT backend alone, so the native leg keeps asserting the row armed.

The general lesson is worth keeping separately from the four rows, because the list will grow: **a validation
tier whose error mode aborts the host is a gate on the SUITE rather than on a row**, so every row that
deliberately provokes it has to be found before the leg is trusted, and the only way to find the next one is to
run the suite again after standing the last one down. #621 is that lesson arriving: the fourth row was found by
arming the layer on the INCUMBENT, where the first three had already been stood down, and it cost a bisection
rather than a reading because nothing in the abort names a test.

**Tier two costs a second thing M-T7 does not mention, and it is not validation errors: it moves TIMING and it
forbids a capture.** Two rows fell out of the first armed deep-tier run and neither is a defect.

- `MetalCountersAndHeaderGpuTests` provokes a CPU-versus-GPU race on purpose, because the four identity
  assertions on the backpressure pair only discriminate once that pair has MOVED. Under in-shader bounds
  checking, 512 recordings never make a single claim wait: the GPU retires every buffer before the CPU wraps
  onto its segment. The row then fails on its own provocation rather than on the wiring it exists to check,
  which is the least useful shape a failure can take, so it stands down for the shader rung alone and runs on
  every other trigger.
- **A GPU-trace capture and in-shader validation cannot share a process**, which is measured here and is not
  written down anywhere Apple says so. With `MTL_CAPTURE_ENABLED=1` alone, and with it beside
  `MTL_DEBUG_LAYER=1`, `startCapture` succeeds and the bundle is written. Add `MTL_SHADER_VALIDATION=1` and
  `MTLCaptureManager` still reports the GPU-trace destination as SUPPORTED while `startCapture` returns false,
  which is exactly the guard-versus-start disagreement that row's assertion exists to catch, fired by a
  platform fact.

**So the capture variable's trigger is the INVERSE of tier two's rather than the same one**, which also
corrects the reason row 16 gave for restricting it: cost. There is none to speak of. The full assembly runs
4m39s with `MTL_CAPTURE_ENABLED=1` against 4m37s without, on the same machine and commit, so it rides EVERY
trigger of the leg except the deep sweep, and the capture interop is exercised end to end on every push
instead of weekly. That is strictly more coverage than this design asked for, obtained by reading a
measurement instead of a plausible sentence.

**Which is also why the deep tier is a dispatch INPUT rather than "any dispatch".** Two inverse arms and one
manual trigger between them means an unconditional rule picks a winner: with the deep tier taking every
dispatch, the capture arm was reachable on the push path alone and unreachable on demand, so the run a person
starts to debug a capture was the one run that could not take one. The workflow's `tier` input picks, defaults
to `deep` so an unattended dispatch and the whole rollout record above are unchanged, and leaves the cron
always deep. The rule is that every arm this leg has must be startable by a human, which is the same reason the
tier is on dispatch at all.

**The incumbent Metal leg is deliberately NOT coupled to the native backend's health**, for the reason the
workflow header already gives about the incumbent Vulkan leg. It arms no validation tier, sets no
`KE_METAL_REQUIRED`, and its rows that touch a native device stay dormant if the probe ever refuses the runner.
That leg is M-RO2's escape hatch, and an escape hatch that goes red whenever the thing it escapes from goes red
is not one.

The `NativeDeviceLifecycle` collection definition is copied into every test assembly carrying `[GpuFact]`,
because collection definitions are per assembly and phase 2 measured that adding a second live-device backend
without one took a leg from 17 minutes to 49.

**Addendum, at row 19: that cell was already satisfied, and it is not what the 284-failure run needed.** Both
assemblies that carry `[GpuFact]` (`KhaozEngine.Render.Tests` and `KhaozEngine.MapEditor.Tests`) already define
the collection, so the audit this row owed came back clean. What row 14 measured was a different failure with a
similar shape, and the difference is the whole lesson: the collection holds the classes that build a device
BESIDE the suite's own, which is the right membership on every leg where the suite runs on ANOTHER backend. On
the `metal-native` leg the suite runs on THIS backend, so every engine-wide device-building class builds one of
these devices, and `MetalCompletionHandler`'s four-slot registration table met the fifth concurrent one.
Measured on an Apple M2 Max, `KhaozEngine.Render.Tests` under `KE_GRAPHICS_BACKEND=metal-native`:

```
before, parallel     Failed: 284, Passed: 5755, Skipped: 0, Total: 6039    4m06s
before, serialised   Failed:   1, Passed: 6038, Skipped: 0, Total: 6039   23m12s
after,  parallel     Failed:   0, Passed: 6042, Skipped: 0, Total: 6042    4m37s
```

The AFTER row is the leg's exact shape rather than the before row's: `KE_GPU_TESTS=1`,
`KE_GRAPHICS_BACKEND=metal-native`, `KE_METAL_REQUIRED=1` and `MTL_DEBUG_LAYER=1`, which is what makes 0
skipped mean something (a dormant row throws there) and what makes the pass a statement about API validity
rather than only about pixels. The three extra rows are this row's own: the table's floor ratchet and the two
that assert the `KE_METAL_REQUIRED` refusal message off macOS.

Every one of the 284 is the same registration refusal, checked rather than assumed: a histogram over the run's
error messages is 283 of that exception plus one concurrency row reporting four threads failing with it.

**The alternative was PRICED rather than argued away**, because the cell's literal reading (put every
device-building class in the collection) is a real option and the reason to decline it has to be a number. A
fully serialised run of the same assembly on the same commit takes **23m12s against 4m06s parallel**, and the
collection is backend-agnostic, so that cost would land on the Windows and Linux legs too for a limit only this
backend has. That number is also the size of the thing this row was warned about: the regression column for
this row records a leg going from 17 minutes to 49 for want of a lifecycle collection, and taking the
collection literally here would have done the same damage by the opposite route. Raising the table costs a slightly longer lock-free scan per command buffer and nothing anywhere
else. The constant is now 64 with the derivation in its own doc comment, the refusal still names a leak, and a
device-free ratchet row pins the FLOOR at 32. That is what a floor delivers and it is worth stating precisely:
it catches a drop back to the old 4, and it does NOT catch 64 going to 32, which would be silent. The current
width is read off `MaxRegisteredQueues`, and only the floor is asserted, because a test pinning 64 exactly
would fail on the next legitimate raise.

**The serialised run is also where a SECOND failure appeared, and it had been hiding behind the first.** With
284 rows failing at device creation, `GpuDeviceSmokeTests` was one of them, and what it fails at once a device
exists is the layout-shape check: it builds a passthrough pipeline declaring NO resource layouts from shaders
whose reflection reports one empty set, which is #599 exactly, filed at row 11 as unreachable from shipped
code. It is unreachable from the 34 shipped programs and it was reachable from the engine's own smoke test the
whole time. Row 19 fixed the TEST and left the check alone: relaxing a validation rule inside a CI row is how a rule
quietly stops holding, and #599 already carries the options with the device-free rows they would need. **The
fix took two edits and the second one is the finding.** Declaring the empty layout the test was already
building satisfies this backend and then breaks the INCUMBENT, with a null dereference inside
`MTLCommandList.ActivateGraphicsResourceSet` at the draw, because Veldrid reads a declared layout as a promise
that a set will be bound at that slot. So a resource-free pipeline has no spelling correct on both backends
without also creating and binding an EMPTY resource set. That is ceremony nobody writes on the first try, and
it is worth more to #599 than the original refusal was: the question there is framed as this backend's
strictness, and the thing a consumer actually meets is a shape both implementations dislike for opposite
reasons. **The lesson is about the
measurement rather than the defect**: a suite with one systemic failure reports one cause, and the second one
only becomes visible once the first is removed or routed around, which is an argument for running a broken
suite a second way rather than fixing it once and believing the number.

**The naming contract is load-bearing and unchanged.** `cross-platform-gpu.yml` selects golden-only tiers with
`--filter FullyQualifiedName~Golden`. The Metal legs run the full suite on every trigger so the filter does not
bind for them, and every device-free test above deliberately does NOT carry the substring so it runs on the
cheap legs rather than inside the golden filter.

---

## 16. Unproven bets: gates, kill switches, exit criteria, deadlines

Every decision below rests on reasoning rather than measurement. Each names the measurement that settles it,
the switch that turns it off, the criterion that retires the switch, and **a deadline, which is the gate at
which a second-implementation switch is REMOVED, or the gate by which a bet carrying no such switch must be
RESOLVED** (M-RO4, sorted by phase 3's 2.7). A bet without all four is not shipped.

**One switch covers most of them, deliberately.** M-RO2 keeps Veldrid Metal selectable by token until the
closing act, so every STRUCTURAL decision here (the encoder model, the ring, automatic tracking, the present
path, the binding table) has a working, shipping, one-environment-variable escape. Per-decision switches are
spent in exactly one place.

**Two switches ship in this whole design and both are branches inside one implementation.** That is deliberate:
phase 2's gate 3 is still blocked behind an unresolved A/B with two drivers shipping, and this design does not
repeat it. The MSL binding question is decided at a row-1 SPIKE rather than carried by a switch, and the
recording model has nothing to A/B, so **there is no M1 analogue for the second phase running.**

**And this section is the honesty ledger.** Four of its rows are observations rather than bets, because they
name things no measurement available to this phase can settle. A reader looking for a gate that was never
possible should find the row saying so.

| # | Bet | Measurement gate | Kill switch | Exit criterion | Deadline |
|---|---|---|---|---|---|
| MM1 | The ring removes the encoder-split-per-record-time-write class (2.1), and that class is the dominant per-frame cost the incumbent carries. **The MAGNITUDE is unmeasured**: nobody has counted how many record-time `UpdateBuffer` calls per frame the #410 scene makes on Metal, and two releases of renderer-side engineering have already hoisted most of them out of the frame | Count record-time `UpdateBuffer` calls, encoder boundaries and record-time buffer allocations per frame on the #410 scene ON THE INCUMBENT first, through a throwaway instrumented build. Then the same three on the native backend | None. The ring is not optional (9.2), and M-M7 makes it a correctness change, so there is no in-backend fallback to hold | Native encoder boundaries per frame at or below the framebuffer-change count plus the compute and blit passes the frame genuinely needs, native record-time allocations at zero, and frame time no worse than gate 4's baseline. If the incumbent's counts turn out near zero already, the ring is still taken for M-M7 and this bet is **RECORDED AS NOT PAYING** rather than quietly forgotten | Gate 4 |
| MM2 | Per-attachment clears (M-A2) either do not move a committed metal golden, or move exactly the ones two unwritten attachments can explain | All 36 goldens with `KE_METAL_CLEAR` in both positions on the same build, on the first green run | `KE_METAL_CLEAR=attachment0` reproduces the incumbent exactly | Both positions green, OR exactly the scenes whose framebuffer has more than one colour target differ and the difference is explained by two attachments going from Load to Clear. **A difference anywhere else means something other than this clause moved.** By M-RO4's sort it is a branch inside one implementation, so it is removed at its gate and the losing branch deleted whichever way it goes. **RESOLVED 2026-08-11: BOTH POSITIONS GREEN, which is the first arm.** The native leg's per-scene worst-cell deltas are identical to the incumbent leg's on all 36 scenes, and the local A/B on the M2 Max passes 31 of 31 in both positions, so nothing in the golden family moved and nothing in it can SEE this change either. The switch is removed and the discriminating instrument is row 12's texel readback (7.2, and the gate-1 note in 17) | **Gate 1. Removed there** |
| MM3 | The array-batched flush (M-R6) collapses a full activation to one call per (kind, stage) and an offsets-only rebind to one per visible stage, with zero encoder boundaries between two draws in one pass | The device-free budget test (M-T2), confirmed on the first green run and then frozen as marginals | None needed. A call-count property with no runtime risk | The first green run's measured marginals are recorded in this document and become the frozen numbers, INCLUDING the vertex-stream marginal, which is a regression target rather than a parity target | Gate 3 |
| MM4 | `FramesInFlight = 3` is enough that ring backpressure never blocks the CPU, and `maximumDrawableCount = 3` is enough that the drawable acquire does not become the frame's pacing | `BackpressureStallCount` and `BackpressureStallMs` for the ring, `AcquireWaitCount` and `AcquireWaitMs` for the drawable. **The second pair is expected to be non-zero under vsync and that is not a failure**: a vsync-paced frame SHOULD wait for a drawable, so the gate reads the UNCAPPED capture | `KE_METAL_FRAMES_IN_FLIGHT=<n>`, owned by row 7 | Ring stall count zero across a full capture window, and acquire wait per frame near zero on the uncapped capture. A non-zero ring stall means 3 is wrong, not that the design is. **Read the ring half against the capture's RECORDINGS-PER-FRAME count** (row 8's second addendum in 9.2): the depth buys 3 recordings of headroom, not 3 frames, and a frame that opens four command lists has under one frame of headroom at the default, so the count of lists the measured scene opens is part of the reading and goes in the record beside it | **MEASURED 2026-08-11 at the default, and MET.** Ring: `BackpressureStallCount` 0 and `BackpressureStallMs` 0.0 across the whole capture, warmup included, with `OffTimelineDeferred` and `OffTimelineOutstanding` also 0. Acquire: 7402 waits over 7402 frames, exactly 1.000 per frame, at 15.175 ms per frame, which under vsync is the expected reading rather than a failure. Recordings per frame on the measured scene is **1** (`AppWindow`'s single shared list, opened in `FramePhases`, with `Scene3D`'s other recording sites load-time only and `RetireBarrier` submitting an empty list on retire events), so three segments buy three FULL frames of headroom and this zero is the WEAK case that sentence warns about, not the strong one. `FramesInFlight` was not moved. Full reading in the gate 4 subsection of 17. A TUNING KNOB by M-RO4's sort, so it may survive as a knob, and it earned that by meeting the criterion at its DEFAULT |
| MM5 | (observation, not a bet) **Automatic hazard tracking (M-H1) costs conservatism that nothing in this design measures**, and the cost cannot be priced at all because there is no safe untracked build to A/B against. The driver may serialise two encoders that could have overlapped, and there is no counter for lost overlap. Frame time against the incumbent measures the two configurations TOGETHER, since the incumbent is also tracked | None available in v1. A GPU trace in Xcode's frame debugger would show it and is not a CI instrument | n/a. `MTLResourceHazardTrackingModeUntracked` on an individual resource is the escape hatch, and taking it means writing the barriers for that resource | Recorded so a reader does not mistake "no barriers in the code" for "no serialisation on the device", and does not mistake a green gate 4 for evidence that tracking is free. If a measurement ever shows the cost, the heap decision (8.4) is re-argued in the same change | Open past gate 5, deliberately |
| MM6 | **The one-uniform-buffer-per-pipeline constraint is a property of the incumbent's numbering rather than of Metal**, so a pipeline with a second uniform buffer reads correct bytes under M-B1's table. **This bet is only READABLE because 2.2b took the id join**: under #586's fallback the backend under test would have used the incumbent's numbering, so both hypotheses would predict the same fail and the probe could not separate them | Two `[GpuFact]` probes in the shape `GpuSkinningReproGpuTests` established: a pipeline whose vertex stage reads two resource buffers, and a pipeline with a fragment-only second UBO at set 1, each with a pixel READBACK assertion rather than a no-throw assertion. **Headless is the right instrument**, because `docs/DEPENDENCY-SEAMS.md` records that the constraint holds offscreen as well as windowed (2.3) | None. This is a measurement, not a shipped behaviour. **M-B4's invariant STAYS in force regardless of the result** | Both probes read correct values. **A pass does NOT authorise a shader change**: it authorises FILING the invariant's removal as its own work with its own gates on all three backends. A fail is recorded here as the constraint being real on Metal rather than on Veldrid, which is worth just as much and closes four sessions' worth of open question. **RESOLVED 2026-08-11: PASSED, with a live incumbent control that reproduces the failure, and a THIRD shape the plan did not have was needed to separate the hypotheses. The rule is also too broad as written. Section 2.3a, filing https://github.com/APKiwiOrg/KhaozEngine/issues/604** | Gate 3 |
| MM7 | (observation, not a bet) **The swapchain, the drawable and the present path have ZERO CI coverage**, because the Metal golden suite is headless and a headless device builds no `CAMetalLayer`. Every decision in section 11 is validated by a human at a window, or not at all. **NARROWED at row 15 and the narrowing belongs here rather than only in 11.1, because this table is where a reader comes to find out what is not measured and an overstated row here is the same failure as an understated one.** A `CAMetalLayer` with no `NSWindow`, no view and no display server configures, vends drawables and presents them, measured on an M2 Max, so the LAYER half runs in the `[GpuFact]` suite (`MetalSwapchainGpuTests`) and runs on the `metal-native` leg from row 19. What is genuinely uncovered is `MetalLayerHost`'s six Cocoa selectors (the sixth is `-backingScaleFactor`, added when #605 was fixed, and the count includes `-contentView`, which the earlier four-count dropped) and whether anything appears on a screen | None available for the uncovered half. A native soak that reproduces a presentation defect is consistent with several mechanisms | n/a | Recorded so a reader does not mistake a green full-suite leg, which is the best-covered leg in the matrix, for evidence about presentation. Gate 5's manual pass is the only instrument for what is left, **and it is a manual pass alone, because the tool both drafts named for it does not exist (2.10)**. "The swapchain is untested" is now the WRONG summary and would make the windowed pass look bigger than it is | n/a |
| MM8 | (observation, not a bet) **Metal has no synchronisation validator.** `MTL_DEBUG_LAYER` is API validation and `MTL_SHADER_VALIDATION` is in-shader bounds checking, and neither tracks read-after-write hazards across encoders. This is the fact M-H2 is decided on and the one place this phase's instrument set is WEAKER than phase 3's | None available. If Apple ships one, or if a `MTLCaptureManager` trace-based detector is built, 2.6 reopens with a named instrument | n/a | Recorded because V-M1's precedent is that a decision conditional on an instrument must say which instrument, and because a future reader comparing the two phases' validation gates should find this rather than conclude Metal's is simply cheaper | Open indefinitely |
| MM9 | The engine-owned interop layer is ABI-correct on arm64 (3.1) | Row 1's spike compiles one file against every call this design names and runs it against a real device, and then the full suite on the leg is the standing answer. **TAKEN 2026-08-10 and CLEAN**, on an Apple M2 Max under macOS 26, every call accepted by one command buffer that completed with a nil error (3.1) | None. An ABI error is a crash, not a tunable | The spike runs clean and the full suite is green on the leg. **An interop defect is expected to present as a crash rather than as a wrong pixel**, which is the one comforting property of this risk | Gate 2 |
| MM10 | The `.metallib` cache key plus header validation is enough that a stale or corrupt cache can never crash a launch (M-S7) | Startup time cold and warm, plus a deliberate corruption test that truncates and mutates the file and asserts a clean discard | The cache path is best-effort by construction: any read or write failure is a silent discard, which IS the fallback | Corruption test green and no launch failure attributable to the cache across the soak | Gate 4 |
| MM11 | (observation, not a bet) **The CPU-versus-GPU race the ring closes cannot be shown to have closed** (M-M7). The incumbent's ungated device-level write is a race by inspection and it has never produced a reported defect, and a race that does not reproduce cannot be shown to have stopped | None available | n/a | Recorded so the work is attributed honestly: this is a correctness improvement taken on a code reading rather than on a repro | n/a |
| MM12 | (observation, not a bet) **There is no Metal field baseline anywhere in this program's record.** #410's reporting machine is Windows. Phase 2 held gate 4 against 125 fps and 8.0 ms and phase 3 against 144 fps and 6.9 ms, both measured. **A gate stated against a number nobody has measured cannot be read** | Gate 4's FIRST task is a capture on the incumbent, on the same Mac, the same scene and the same capture window, before the native session | n/a | The baseline is recorded here when taken, and the pass bar is "no worse over a week" against it. This is a step neither predecessor needed | Gate 4's prerequisite |
| MM13 | (observation, not a bet) **Nothing here is tested on an Intel Mac or on any device below the current Apple Silicon families.** The hosted runner is arm64 and the fleet's machines are arm64. M-N3 replaces the incumbent's deprecated feature-set reads with `supportsFamily:` precisely because the derived answers are fragile, and that replacement is itself untested on the hardware that would exercise the other arm. The same applies to M-M2's `Shared`-everywhere choice, whose discrete-Mac follow-up has no machine to measure it on | None available to this phase | n/a | Recorded so a consumer report from an Intel Mac is read as the first data point rather than as a surprise | n/a |

---

## 17. Rollout

Opt-in first, then the CI leg as the continuous exercise, then a field soak on a Mac through a game's normal
update flow, then the default. Five gates, all green before any flip.

1. **All 36 goldens green** against the shared `metal` family on hosted `macos-26` at the existing tolerance,
   with the observed worst-cell delta RECORDED here, and **MM2 resolved with `KE_METAL_CLEAR` removed**. The
   `golden-deltas.<family>.txt` evidence file phase 2 added already appends on a PASS, and the leg uploads it as
   `golden-deltas-metal-native` on `always()`, so the number comes off a green run rather than needing one to
   break first. Note the naming trap the other two pairs have: the ARTIFACT is named for the leg and the FILE
   inside it for the family, so `golden-deltas-metal-native` contains `golden-deltas.metal.txt`, and downloading
   both macOS artifacts gives two same-named files that are two implementations measured against one set of
   references. **This gate is worth more than its siblings and carries more risk**: the `metal` family is the
   fleet's cross-backend reference, so a green here is the strongest evidence any leg in this program produces
   and a red here is a fleet event rather than a leg event.
2. **Full `macos-26` suite at 0 failed and no NEW skips**, with the passed count at or above the incumbent's on
   the same commit, `MTL_DEBUG_LAYER=1` producing no validation errors, and MM9 met. **The skip criterion is
   phase 3's rather than phase 2's**: Veldrid Metal already signals on completion, so the
   `RequiresCompletionFences` pair already runs on this leg and the criterion is NO NEW SKIPS rather than two
   fewer. A skip is a failed implementation of something, whatever else is green. The sharp half of that is the
   two assemblies carrying `[GpuFact]`, `KhaozEngine.Render.Tests` and `KhaozEngine.MapEditor.Tests`, which is
   where a Metal row could skip and where the criterion really is ZERO. The leg's own total is not, because its
   test step names no project and runs the whole solution, which carries a standing set of skips no backend
   moves.
3. **Budget test green** with the marginals recorded here, MM3 met, the MSL index-table test green, and
   **MM6's measurement TAKEN and recorded whichever way it went**. No M1-equivalent hangs over this gate,
   because there is one recording driver and nothing to A/B, which is the single biggest difference from phase
   2's rollout.
4. **A field session on a Mac at or above the incumbent Metal's numbers** across a full capture window, with
   zero command-buffer errors, the session header naming `MetalNative`, and MM1, MM4 and MM10's exit criteria
   met. **The baseline has to be TAKEN rather than looked up** (MM12), and that is a real difference from both
   predecessors. Before the field capture, pin the session log's build line and the capture-window stamps: a
   number attributed to the wrong build is the expensive failure here, and M-I4's throw-on-missing-provider
   exists specifically to make it impossible.
5. **A human windowed pass**: resize by drag, maximise, fullscreen toggle, a display change if the machine has
   two, alt-tab, and a vsync toggle mid-session. `deviceLossReason` and `softwareAdapter` present in the session
   header. Two additions this gate carries that its predecessors did not. **The vsync toggle is a MEASUREMENT,
   not a smoke test**: it is what decides M-W3's frame-cap arm, so the tester records whether the native
   backend's present throttles the CPU from vsync alone, and the disposition lands in `FrameCap.Resolve`'s and
   `DisplaySettings`'s doc comments either way. And **the windowed-only defect class is an explicit checklist
   item** (skinned meshes, and any pipeline reading a second uniform buffer, exercised at a window), because
   `SlathRepro` was deleted in `9.0.0` and neither draft noticed (M-RO6, 2.10).

**Gate 4 is harder here than it was in either predecessor, and the reason is worth naming.** On D3D11 the
incumbent WAS the problem and parity was already a win. On Vulkan the incumbent was the engine's best backend
on the only field evidence there was. On Metal the incumbent is the backend the fleet's REFERENCE IMAGES are
baked on and the one with no filed performance defect at all. So the pass bar is "no worse over a week" against
a baseline that has to be measured first, and anyone weighing whether this phase should happen should weigh
that honestly: **the case for it is #420's endpoint, the ring's correctness argument (M-M7), the MRT clear
defect (2.4) and the binding-model question (2.2), not a promised speedup.**

**What a flip MEANS here, and it is the biggest blast-radius difference in the program.** `ProbeOS` maps macOS
to `Metal`, so flipping changes the macOS default. That is not a player population: the fleet's players are
overwhelmingly on the Windows and Linux heads. It is the DEVELOPMENT platform. Every windowed playtest, every
capture, every editor session and every local golden bake on a Mac would run on the native backend the day the
flip lands.

That cuts both ways and both halves are worth stating rather than picking the convenient one. In favour: a
regression is felt within hours by the person best placed to diagnose it, on a machine with a debugger and a
`MTLCaptureManager`, which is the fastest feedback loop this program has ever had at a flip. Against: a
regression that only reproduces in a windowed session blocks development rather than a shipping build, and
gate 5 is the only instrument that sees it. That is a reason to hold gate 5 strictly rather than to relax
anything.

The flip itself is one line in `ProbeOS`, plus adding the kind to `_windowCandidates`. The two frame-cap rows
(4.2, M-W3) were the third piece and they are SETTLED: gate 5 measured the native present as throttling from
vsync alone on 2026-08-11, so both sites went back to an equality against `GpuBackendKind.Metal` and
`IsMetal()`, which existed for them, has no reader left. `Metal` through Veldrid stays selectable
by token (M-RO2), so a field regression is one environment variable away from an A/B on the same build. The
headless default stays on Veldrid until gate 4, because an early headless flip would silently reduce the
incumbent's coverage during exactly the window when both must stay green, which is RO3's ruling for the third
time.

### Rollout record

Gates 1, 2, 3 and 5 are GREEN, all read on 2026-08-11: the first three off the leg's first green run, and gate
5 off a person at a window that evening. Gate 4 is the only one PENDING, and it is pending on TIME rather than
on an instrument: its baseline is taken, its first native session is read, and what is left is the week-long
soak and MM1. This subsection exists so the standing of each gate is recorded here as it moves rather than
reconstructed from issue comments, in the shape phase 2's and phase 3's rollout records established.

**The standing gate by gate, with the instrument named. The readings themselves are the notes under the
table.**

| Gate | Standing | Instrument, and what has to happen for the gate to move |
|---|---|---|
| 1. All 36 goldens green, worst-cell delta recorded, MM2 resolved | **GREEN, read 2026-08-11 (run 31464944222)** | The `metal-native` leg's golden compares, and the `golden-deltas-metal-native` artifact it uploads on `always()`. The leg's first two runs aborted before either could be read (see the paravirtual-device note below), so this reading comes off the third, which is the run after the border-sampler fix. The `KE_METAL_CLEAR` A/B was taken on the M2 Max rather than as a second leg dispatch, for the reason the gate-1 note gives, and the switch is now REMOVED |
| 2. Full `macos-26` suite at 0 failed and NO NEW SKIPS, with the two `[GpuFact]` assemblies at 0 skipped, passed at or above the incumbent's, no validation errors, MM9 met | **GREEN, read 2026-08-11 (run 31464944222)** | The same leg, which runs the whole suite on every trigger with `MTL_DEBUG_LAYER=1` armed and `KE_METAL_REQUIRED=1` set. **The skip half is read off the `[GpuFact]` assemblies rather than off the leg's own total**, because the leg's test step names no project and therefore runs the whole solution, where 18 backend-independent rows skip for reasons this backend cannot move: 17 in `KhaozEngine.Server.Tests` that need a live SQL Server (the `SqlServerWorldStoreConformanceTests` set and `SqlServerWalletStoreTests`), plus one `Game.Tests` perturbation control that skips on its own condition. `KhaozEngine.Render.Tests` and `KhaozEngine.MapEditor.Tests` are where a Metal row could skip, both genuinely reach 0 skipped on a real GPU, and that is the readable criterion, with ONE standing exception the first hosted run surfaced: a `[GpuFact(RequiresRealGpu = true)]` row self-skips on the hosted runner's paravirtual adapter by design, so on that leg the criterion reads as 0 skipped beyond the CAPABILITY-GATED rows: `[GpuFact(RequiresRealGpu = true)]` (1 today, `DistortionGpuTests.Distortion_warps_the_starfield`) and `[GpuFact(RequiresFourSampleMsaa = true)]` (1 today, the #603 resolve instrument, which self-skips naming the backend and limit on a device reporting `MaxMsaaSampleCount` under 4, a value nobody has measured on the paravirtual adapter: the capability parity test read 4 on an M2 Max, so the hosted answer is unknown until the next leg run and either outcome is within the exception). A NEW skip outside those attributes is still a red flag. **`KE_METAL_REQUIRED` is what makes it worth reading at all**: a dormant row is not a skip, so without it the criterion could be satisfied by rows that asserted nothing. The passed-count comparison is against the incumbent Metal leg on the same commit, which is the leg beside it in the same matrix |
| 3. Budget test green with marginals recorded, MM3 met, the MSL index-table test green, MM6 taken | **GREEN, read 2026-08-11 (run 31464944222)** | MM6 is TAKEN and PASSED (2.3a, row 17). The budget marginals, MM3 and the index-table test are device-free tests that already run on every `dotnet test`, the leg's included, so this gate was a RECORDING task rather than a machine one and all four halves are now in hand. Row 18, the #531 extraction, is the only work in section 18 that waited on it, and it is unblocked and dispatched |
| 4. A field session at or above the incumbent's numbers, zero command-buffer errors, MM1, MM4 and MM10 met | **PENDING, baseline TAKEN and first native session READ, 2026-08-11** (both at `17.35.0+a6f31ab0`), **and MM1 MEASURED 2026-08-31** at 18.1.0. MM4 met, MM10 discharged by its own refusal, MM1's native half met and its incumbent half recorded as unmeasurable, and the pass bar itself ("no worse over a week") is a soak nobody has run yet | A windowed telemetry session on this Mac, and the FIRST task was the incumbent baseline (MM12), because no Metal field number existed anywhere in this program's record. Both captures are below. The instrument is the showcase's own `KE_TELEMETRY_PATH` lever, added for this gate, with `KE_SHOWCASE_FRAME_CAP` and `KE_SHOWCASE_BACKGROUND_THROTTLE` beside it for the reasons the gate 4 notes give. `GpuDeviceCounters` carries every channel this gate reads on the native backend and NONE of them on the incumbent (see the note below), and the session header names the backend. The build line and the capture-window stamps were pinned before anything was read |
| 5. A human windowed pass, with the vsync toggle as a MEASUREMENT | **GREEN, read 2026-08-11.** The window appears correctly, the Retina framebuffer is full-scale, the vsync measurement is TAKEN and its result has LANDED in shipped code, #605 is filed as reproduced incumbent parity, and #607 sits beside the gate as an unreproduced one-off lead rather than blocking it | A person at a window, plus the F7 vsync toggle as the measuring instrument. The checklist is in the gate itself, narrowed by row 15: the layer half of the swapchain runs headless in the `[GpuFact]` suite, so what was genuinely uncovered is `MetalLayerHost`'s four Cocoa selectors and whether anything appears on a screen. Both now have an answer. The frame-cap arm had an instrument rather than a judgement (`AcquireWaitMs / AcquireWaitCount` on an uncapped capture with vsync on) and the toggle supplied the two legs that capture could not |

**The `ProbeOS` flip does NOT land in row 19, and the design is unambiguous about why.** Section 17 opens
"Five gates, all green before any flip", and every gate above is PENDING. Row 19 builds the INSTRUMENT for
gates 1 and 2 and can read neither, because a hosted leg's first run is the push that merges it. So the three
edits the flip consists of are all deliberately absent from this row: the `ProbeOS` macOS arm still answers
`Metal`, `MetalNative` is still absent from `_windowCandidates`, and the two frame-cap sites still take the
conservative Metal arm. All three sites already carry the doc comment saying what they are waiting for, which
row 3 wrote and which is the reason a reader finding them unflipped is not left guessing.

**The SOAK BUILD is gate 4's, not row 19's, which is phase 3's ruling on the identical cell.** Section 18 lists
it in this row's scope and what that means is that nothing stands in its way any more: the backend creates a
windowed device, the counters this gate reads all reach a capture, `KE_GRAPHICS_BACKEND=metal-native` names it
on any Desktop head, and `GpuDeviceContext.CreateOrFallBack` reports `FallbackAfterFailure` in a log line so a
session cannot silently measure the incumbent and report it as the native backend. Producing and running the
build is the gate, and the gate has a prerequisite this row cannot discharge either: the INCUMBENT baseline
(MM12), on the same Mac, the same scene and the same capture window, taken before the native session.

#### Gate 4's readings, taken 2026-08-11

**The build line, pinned before either capture was read and identical for both.** Engine
`17.35.0+a6f31ab0ac7fce17c44be9e08a3e1ed8d2dfc197`, `Release`, net10.0, on an Apple M2 Max (macOS 26.6),
adapter reported as `Apple M2 Max`. Scene: the showcase's `3D overworld` room, entered by `KE_SHOWCASE_ROOM=3D`.
Window: `KE_MAX_FRAMES=8000`, vsync ON (the default `PresentMode.Vsync`), `KE_SHOWCASE_FRAME_CAP=uncapped` and
`KE_SHOWCASE_BACKGROUND_THROTTLE=off`. Both captures carry that build line in their own header, because
SourceLink stamps the commit onto the informational version the header records, so neither reading depends on
a number written down beside it.

| | incumbent, `Metal` via `OsProbe` | native, `MetalNative` via `EnvironmentOverride` |
|---|---|---|
| capture window (UTC) | 09:34:53 to 09:36:34 | 09:37:52 to 09:40:11 |
| rows, span | 873 rows, t 0.1 to 94.1 s | 1223 rows, t 0.1 to 134.0 s |
| frames | 7996 | 7998 |
| refresh regime | 60 Hz to t=55 s, then 120 Hz | 60 Hz for the whole run |
| wall rate, 60 Hz phase | 60.16 fps | 59.76 fps |
| frame time mean / median, 60 Hz | 16.758 / 16.668 ms | 16.737 / 16.669 ms |
| frame time p99, 60 Hz | 20.892 ms | **17.234 ms** |
| worst frame seen, 60 Hz | 100.0 ms | **50.7 ms** |
| frames at or over 33 ms | 2 events in 44.9 s (one per 22.4 s) | **23 events in 124.0 s (one per 5.4 s)** |
| frames at or over 50 ms | 2 events in 44.9 s | 1 event in 124.0 s |
| command-buffer errors | not instrumented | **zero** |
| GPU counters | **none, `HasValue` is false** | all nine present |

**THE INCUMBENT REPORTS NO GPU COUNTERS AT ALL, and that is the single most consequential thing this baseline
found.** `GpuDeviceCounters.HasValue` is false on the Veldrid Metal device, so the incumbent capture carries no
counter columns whatsoever: no drain pair, no backpressure pair, no acquire pair. Every counter-based criterion
in this program is therefore ABSOLUTE on Metal rather than comparative, because there is no incumbent number to
compare against and never was. That is not a defect and it does not weaken MM4, whose exit criterion is stated
as a zero rather than as a delta. What it does change is MM1, whose whole shape is "measure the incumbent
first, then the same three on the native backend": on Metal that first half cannot come from a capture at all
and needs the throwaway instrumented build MM1 already asks for. It also means a reader must not mistake the
incumbent's empty columns for a clean soak, which is exactly the confusion `HasValue` exists to prevent.

**MM4 is MET, at the weak end of its own reading.** Ring backpressure is **zero across the entire capture**,
first row to last, warmup included: `BackpressureStallCount` 0 and `BackpressureStallMs` 0.0, and
`OffTimelineDeferred` and `OffTimelineOutstanding` are both 0 too. The acquire pair is
`AcquireWaitCount` 7402 over 7402 steady-state frames, exactly **1.000 waits per frame**, costing
`AcquireWaitMs` 112 328.87 ms, or **15.175 ms per frame** (15.113 ms in the first third of the window and
15.209 ms in the last, so it is steady rather than drifting). Under vsync that is the correct and expected
reading per MM4's own note, and section 9.2's caveat applies to the ring half: **this scene opens ONE command
list per frame**, so three ring segments buy three full frames of headroom, and a zero here is the weak case
rather than the strong one. The frame's single list is `AppWindow`'s shared one, opened in `FramePhases`. The
other recording sites in `Scene3D` are load-time mipmap generation, and `RetireBarrier` submits an empty list
only on a resource-retire event, so a streaming frame can briefly open two. `FramesBegun` equals the loop's
own frame count exactly (7998 against 7999, the one-frame difference being the last row), which is the
cross-check that the per-frame figures above are per frame.

**Drain is zero in steady state.** `DrainCount` is 23 for the whole session and does not move at all after
load: the steady-state delta is 0 drains and 0.000 ms, against M2's "under 0.2 ms of drain per frame" bar.

**MM10 is discharged by its own refusal rather than by a measurement.** Its exit criterion is a corruption test
green and no launch failure attributable to the `.metallib` cache, and section 12.5's in-place addendum refuses
that cache for v1 with a measurement behind it, so there is no cache, no cache key on disk and nothing a
corrupt file could break. The emission cache that IS worth building is
[#592](https://github.com/APKiwiOrg/KhaozEngine/issues/592). Recorded here rather than left blank, because a
gate row that stays empty reads as unmeasured when what actually happened is that the thing it measures was
declined. **Corrected once #592 landed: there IS a disk cache now**, of the emission rather than of a library,
and MM10's corruption test exists against that payload instead (`MetalMslCacheTests`, seven refusal cases, each
asserting the same three things: a miss, a delete, and nothing thrown). The launch-failure half of the criterion
is what a field session still has to say, since a cache is only exercised by a second launch.

**MM1 was STILL OWED here, and its native half is MEASURED now. Taken 2026-08-31, on this same M2 Max.**
Nothing the 2026-08-11 session did counted record-time `UpdateBuffer` calls, encoder boundaries or record-time
buffer allocations on either backend. The incumbent half never can be counted: that backend was deleted in
18.0.0 ([#687](https://github.com/APKiwiOrg/KhaozEngine/issues/687)), so it is recorded as UNMEASURABLE rather
than skipped, on the user's ruling of 2026-08-31 and on the precedent that retired MV7
([#564](https://github.com/APKiwiOrg/KhaozEngine/issues/564)). The comparison column the gate wanted is
replaced by the absolute numbers, which is how two of MM1's three criteria were stated anyway.

The instrument is `MetalRecordCostGpuTests`, a `[GpuFact]` on a headless `MetalNative` device, and it adds NO
counter to the seam, which is M-G6 held rather than worked around: boundaries come off
`MetalEncoderScope.Epoch` (which counts every transition by construction), allocations off
`MetalStagingArena.BlocksCreated`, and uploads off the seam-level command tally. Three warmup frames discarded,
five read, one command list reused by all of them. The scene is `StreamedWorldSceneContent`, the #410-shaped
streamed world the upload-attribution row already measures, now shared by both rows so they read the same
frame: 447 chunk meshes plus 447 HLOD cluster meshes plus 3000 prop instances, 24 characters at 13,640
vertices and 48 bones, 4 cascades at 2048. It records 909 indexed draws against the field report's roughly
1,000, and its geometry is deliberately light, which is exactly right for a COUNT and would be wrong for a
triangle-bound reading.

| per steady-state frame | GPU skinning | CPU skinning |
|---|---|---|
| record-time `UpdateBuffer` calls | 11 | 10 |
| encoders opened (boundaries) | 5 (10) | 5 (10) |
| MM1's encoder bound | 5 | 5 |
| record-time buffer allocations | **0** | 1 |
| framebuffer changes, blit passes needed | 4, 1 | 4, 1 |
| indexed draws | 909 | 909 |

**MM1 IS MET on the shipped path, and the bet PAID in a narrower sense than it was written in.** Ten or eleven
record-time uploads for a frame issuing 909 indexed draws is a per-PASS count and not a per-draw one, so the
encoder-split-per-record-time-write class could never have been dominant on THIS scene whatever its unit price
was: the incumbent would have paid ten splits a frame, not a thousand. The bet's own hedge anticipated exactly
that ("two releases of renderer-side engineering have already hoisted most of them out of the frame"), and the
honest reading is that the hoisting is what made the count small, with the ring keeping it small for free.
What the ring demonstrably buys is that nine or ten of those uploads are uniform writes costing nothing at
all, no split, no blit and no allocation, so the frame's encoder count lands exactly ON its bound rather than
over it: four render encoders for four framebuffer changes, plus the one blit encoder the bulk vertex upload
genuinely needs. The frame-time half of the criterion is the field session above, where the native backend read
16.737 ms mean against the incumbent's 16.758 ms and a materially better p99.

**The one non-zero is the CPU-skinning path's allocation, and it is the retention cap working rather than
failing.** That path re-uploads every deformed vertex every frame, 20,462.9 KB at this crowd size, which is
over `MetalStagingArena.DefaultRetentionBytes` (8 MiB), so the 32 MiB block taken for it is released at the
recycle and a fresh one is taken next frame. It is flat at one per frame across every frame read rather than
climbing, and `Scene3D.UseGpuSkinning` removes the stream and takes it to zero, which is why the row measures
both paths and reads MM1 against the second. Filed as its own item rather than left in this note:
[#758](https://github.com/APKiwiOrg/KhaozEngine/issues/758).

**What gate 4 still owes.** MM1 owes nothing further. The pass bar is "no worse over accumulated field
exposure" (MM12's week was the estimate of how much), so the prerequisite is discharged, every named bet is
read, and the gate stays PENDING on the soak alone.

**The soak is ORGANIC SESSIONS, not a scheduled capture loop, reframed 2026-08-11 at the user's call.** The
build does not change day to day, so a dedicated daily capture would measure the calendar. What the exposure
window is actually for is what a single capture cannot sample: long-session accumulation (the engine's own
record has a frame-rate ratchet that needed time in world to appear), thermal and refresh-regime variance, and
sleep and wake. The consumer release that adopts 17.35.0 generates exactly that for free, so the instrument is
the telemetry the user's and the testers' own sessions write, reviewed on a schedule rather than produced by
one. Two practical notes for whoever reads the gate: macOS native exposure requires the game head to register
the backend and the session to select it (`KE_GRAPHICS_BACKEND=metal-native`) until the ProbeOS flip, and
tester machines' telemetry currently never leaves them, so remote evidence arrives as reports unless the
upload feature filed from this reframing lands.

**The native session did NOT reach the 120 Hz refresh regime and the incumbent did.** Read like for like at
60 Hz the native backend is at or slightly ahead of the incumbent on every average (identical median frame
time, a tighter p99, a lower worst frame), and behind it on one thing: mild single-interval drops are about
four times more frequent, one per 5.4 s against one per 22.4 s. But the headline is the regime itself. The
incumbent ramped to 120 Hz 55 s into a 94 s run and held it, and the native run sat at exactly 60 Hz for 124
consecutive seconds without ever ramping, despite running LONGER. The acquire pair says the backend has the
headroom for it: 15.175 ms of each 16.67 ms frame is spent blocked in the drawable acquire, leaving about
1.5 ms of actual per-frame work. What is NOT established is the cause, and this session cannot establish it,
because ProMotion's refresh selection is system-managed and was not controlled for. Filed as
[#608](https://github.com/APKiwiOrg/KhaozEngine/issues/608) with the two candidate mechanisms and the
controlled measurement that would separate them. It is a finding, not a gate failure.

**A note on how the first baseline attempt went wrong, because the next person to take a capture will hit it.**
The first run was VOID and the file did not say so. The window never took focus, so
`BackgroundThrottlePolicy.DefaultUnfocusedHz` paced the loop at 15 Hz for the whole run and the capture read a
flat 66.67 ms frame time, which looks exactly like a backend that collapsed. The engine default is right for a
game and wrong for an unattended measurement. `KE_SHOWCASE_BACKGROUND_THROTTLE=off` exists because of it, and
every sample row now carries a loop frame count so a capture is self-verifying about how many frames its rows
describe. `FramesBegun` would have caught it on any other backend, which is precisely why the incumbent's
empty counter set was worth calling out above.

**The flip is also not the end of row 19's work in another sense**, and it is worth saying so the last row of
this design does not read as unfinished. Section 18's cell lists "the five rollout gates" as row 19 scope, and
what that means is the gates being STATED, instrumented and recorded here, which this subsection is. Reading
them is a separate act by a separate agent at a separate time, and four of the five need either a green CI run
that does not exist yet or a person at a window.

**Gate 2 has a REHEARSAL rather than a reading, and the difference matters enough to name.** Row 19 ran the
whole `KhaozEngine.Render.Tests` assembly on this Mac in the leg's exact shape, twice, once per trigger tier:

```
push tier    KE_METAL_REQUIRED=1 MTL_DEBUG_LAYER=1 MTL_CAPTURE_ENABLED=1     0 failed, 6042 passed, 0 skipped, 4m51s
deep sweep   KE_METAL_REQUIRED=1 MTL_DEBUG_LAYER=1 MTL_SHADER_VALIDATION=1   0 failed, 6042 passed, 0 skipped, 5m18s
```

The INCUMBENT Metal leg's shape was run on the same build too, because every edit this row made to a shared
test had to hold on both implementations and one of them did not on the first attempt: `KE_GPU_TESTS=1` with no
backend override reads 0 failed, 6042 passed, 0 skipped in 4m22s.

**That is not gate 2.** Gate 2 is the hosted `macos-26` runner, whose GPU is a paravirtual device rather than
an M2 Max, and it wants the passed count compared against the incumbent Metal leg on the same commit, which
only exists as a CI run. What the rehearsal does establish is that the leg is not being landed on a hope: the
zero-skipped half is real (a dormant row throws under `KE_METAL_REQUIRED`), the API layer is armed and quiet
across the whole suite, and both tiers were run rather than one being assumed from the other. The gate moves
when the leg's first hosted run does.

**THE FIRST HOSTED RUN ABORTED, AND THE PARAVIRTUAL DEVICE'S LIMITATION IS NOW A LEDGER FACT FOR READING BOTH
GATES.** Run 31461234042 aborted the test host under the armed debug layer with
`validateMTLSamplerDescriptor:79: failed assertion 'Sampler Descriptor Validation /
MTLSamplerBorderColorTransparentBlack is not supported on this device'`, on
`MetalResourceGpuTests.Samplers_OfEveryDescriptionTheEngineBuilds_AreAccepted`. Both gates read PENDING for
the same reason: an aborted run has no golden compares to read and no passed count to compare, so gate 1 lost
its first reading with gate 2's.

**THE SECOND HOSTED RUN MEASURED THE FAMILY ANSWER, AND IT IS WRONG ON THE PARAVIRTUAL DEVICE.** Run
31463608951 carried the family-gated fix and aborted identically, which settles the open question the fix
shipped with: the paravirtual device answers `MTLGPUFamilyMac2` TRUE while refusing to honour a border colour,
so a family read alone cannot classify it and the support read now also requires a non-virtualised adapter
name (the `RequiresRealGpu` name test, duplicated into `MetalSamplerPolicy.IsVirtualisedAdapter` with a
cross-check row). Ledger consequence for every future feature gate: on this runner, a documented family
promise is NOT evidence the feature works, and the first hosted run of any family-gated feature is the real
measurement.

**THE THIRD HOSTED RUN IS THE LEG'S FIRST GREEN** (run 31464944222, commit b4b46fcf, both Metal legs
success beside the four incumbent and native siblings), so gates 1 and 2 have their first readable pass. The
readings that run carries are recorded below, and they move gates 1, 2 and 3 to GREEN.

**The device fact.** The hosted runner's Apple Paravirtual device does not support sampler border colours,
which are a `MTLGPUFamilyMac2` feature. That is the first CONFIRMED behavioural difference between the hosted
GPU and this Mac's M2 Max, and it is worth carrying here rather than only in the changelog, because it changes
how both gates are read from now on: a `macos-26` result is not an M2 Max result, and a row that passes here
and fails there is a device difference to investigate before it is a defect. Two properties of the abort are
worth pinning:

- **the run got FAR before it aborted**: 5907 rows of `KhaozEngine.Render.Tests` passed, including every device
  creation and therefore every shared WRAP sampler pair, and every golden. So the limitation is narrow. It is
  reached by an address mode that borders, not by the border-colour property sitting on an ordinary descriptor,
  which the whole run had already been setting unconditionally without complaint.
- **the incumbent leg beside it passed, and that is not evidence of health.** The native suite is dormant on
  `macos-26 / metal` and the incumbent runs no armed validation, so `Veldrid.MTL.MTLSampler`'s unconditional
  `if (gd.MetalFeatures.IsMacOS)` border-colour write is still arming border colours on that device today, with
  no golden able to see it because no golden samples a border. The engine's own backend refuses instead, and
  the divergence is recorded in `KhaozEngine.Gpu.Metal/README.md`.

**MM9 is unaffected by this, and the distinction matters for reading gate 2.** An ABI error presents as a
crash, and this was a crash, so the resemblance is close enough to say why it is not one: the abort came from
Metal's own validation layer reporting a descriptor the device cannot satisfy, with a message naming the
feature, which is the layer working. Every interop call on the path was accepted.

**GATE 1 READS GREEN.** All 36 goldens green on the `metal-native` leg, worst cell
`scene3d_sky_world_sun` at 0.0431 against the 0.06 verify tolerance, which is comfortably inside it.

**MM2's resolution is the SHAPE of the per-scene deltas rather than the fact that they passed.** The native
leg's worst-cell delta is IDENTICAL to the incumbent `metal` leg's on all 36 scenes, line for line, both
artifacts coming off the same run. So on the paravirtual device the two backends diverge from the committed
grids by exactly the same amounts, which is MM2's FIRST arm (both positions green) in its strongest available
form rather than its second (some scenes moved and the movement is explained by two attachments going from
Load to Clear).

**The `KE_METAL_CLEAR` A/B was taken locally on the M2 Max**, for two reasons rather than one: the workflow
carries no plumbing for the variable, and a real device beats a paravirtual one for a measurement about what a
clear leaves in an attachment. The golden suite passes 31 of 31 in BOTH positions. **So the golden family
cannot distinguish M-A2's fix from the incumbent's collapse at all**, and the discriminating instrument is row
12's texel-readback test, which fails on the collapse and passes on the fix. That is the A/B's recorded answer,
and the switch is now removed per this gate's own text, with `MetalClearMode.Attachment0` kept as the
constructor value that test drives (7.2).

**GATE 2 READS GREEN.** Whole solution at 0 failed on the leg. `KhaozEngine.Render.Tests` reads 6051 passed
and 1 skipped, that one skip being the `RequiresRealGpu` standing exception (`DistortionGpuTests`) and nothing
else, `KhaozEngine.MapEditor.Tests` reads 922 passed and 0 skipped, and the 18 backend-independent skips land
exactly as the criterion's composition predicts. The API validation layer was armed across the whole run and
reported nothing, which is also where MM9 gets its standing answer.

**The passed count EQUALS the incumbent leg's, and equality is the expected healthy shape here rather than a
coincidence worth celebrating.** 6051 = 6051, because both legs run the identical suite: the native
`[GpuFact]` rows build their own devices whatever backend the leg overrides to, so neither leg's total moves
with the override. The criterion is "at or above", and on this pair an INEQUALITY in either direction is the
thing that would want investigating.

**GATE 3 READS GREEN, and its four halves came from three different places.** MM6's measurement was TAKEN at
row 17 and PASSED (2.3a), which is the half whose result had to land in this document rather than in a test
log, and it was worth taking whichever way it went. The budget test with its marginals, MM3 and the MSL
index-table test are device-free and green on every `dotnet test`, the leg's run included. So what this gate
was waiting on was somebody READING it rather than a machine producing it, which is why it moves on the same
run as its two machine-bound siblings. Row 18, the #531 extraction, was gated on it and is now dispatched.

**Gate 5 carries an obligation from row 3 that is worth naming here rather than only in section 2.9**, because
it is the one gate whose result lands back in shipped code. `FrameCap.Resolve` and
`DisplaySettings.RequiresFrameCapWarning` routed through `IsMetal()` at row 3, so the native backend took the
incumbent's capped arm as a conservative default. That arm was NOT a finding. Gate 5's mid-session vsync toggle
is the instrument that decides it, and whichever way it reads, the disposition is written into both doc
comments. A gate 5 that passes without recording that answer has not been run. (**It was recorded**: the
reading is the note below, and the flip it produced is the one after that.)

**THE VSYNC MEASUREMENT IS TAKEN, folded into gate 4's native session on 2026-08-11 because the same uncapped
vsync-on capture answers both.** Build line `17.35.0+a6f31ab0`, Release, M2 Max, the showcase's 3D overworld
room, vsync ON with `KE_SHOWCASE_FRAME_CAP=uncapped` so no software cap could sleep the loop ahead of the
present. The numbers: **`AcquireWaitCount` 7402 over 7402 frames, exactly 1.000 per frame, and `AcquireWaitMs`
112 328.87 ms, or 15.175 ms per frame** against a 16.669 ms median frame. Steady rather than drifting across
the window (15.113 ms per frame in the first third, 15.209 ms in the last).

**That answers M-W3's question for the native backend: its present DOES throttle the CPU from vsync alone.**
The CPU blocks in the drawable acquire for 91 percent of every frame, which leaves about 1.5 ms of actual
per-frame work, and the loop held 59.76 fps on a 60 Hz display for 124 consecutive seconds with the software
cap explicitly OFF. A cap at the display refresh cannot bind on top of that, so the `IsMetal()` arm in
`FrameCap.Resolve` and `DisplaySettings.RequiresFrameCapWarning` is REDUNDANT for `MetalNative`. The
incumbent's uncapped run pinned to the refresh too (60.16 fps, then 119.98 fps once the display ramped), which
is evidence its present throttles as well, though the incumbent reports no counters at all so the mechanism
cannot be shown the same way there.

**The arm was NOT flipped on that capture alone, deliberately.** What it measured is one uncapped capture with
vsync on for its whole length. What M-W3 actually specifies is a MID-SESSION toggle, and the difference
matters: the reading above cannot see whether the acquire behaves the same way immediately after a live vsync
change, which is the transition the queued-resize-and-vsync path in row 15 exists to handle. The showcase's F7
is that instrument and a human at the window is what drives it. So the disposition recorded at the time was
"the native present throttles, so the cap is expected to be redundant, pending gate 5's toggle", and the two
doc comments kept the conservative arm until a human had toggled it. Flipping shipped pacing on a capture that
never toggled would have been exactly the assertion M-W3 was written to stop.

**GATE 5 READS GREEN, and the toggle came back the same way.** The human windowed pass ran the same evening,
2026-08-11, on the same build. The window appears correctly, the Retina framebuffer is full-scale (which is
what #605 turned out to reach, see below), and the two legs the capture could not supply are in hand:

- **On a display pinned to 120 Hz, with vsync ON, the native session sits at 120 fps**, paced at the refresh.
  That is the leg the field capture could not give, because the capture ran on a 60 Hz display state and a
  loop pinned at 60 is consistent with a backend that simply cannot go faster. Pinned at 120 and pacing at 120
  it is not.
- **F7 toggling vsync OFF mid-session jumps the rate to 700 to 800+ fps with visible screen tearing.** That is
  the leg that rules out every other bottleneck: whatever was holding the loop at the refresh was vsync, not
  the CPU, not the GPU and not the acquire's own cost. It also confirms `displaySyncEnabled=false` genuinely
  free-runs and tears, which is M-W2's unconditional write taking effect in both directions.

**So the arm is FLIPPED for `MetalNative` and STAYS for the incumbent.** `FrameCap.Resolve` and
`DisplaySettings.RequiresFrameCapWarning` are an equality against `GpuBackendKind.Metal` again, both doc
comments carry the measured answer and its three legs, and `IsMetal()` is left with no reader, which is
recorded at the predicate rather than deleted (2.9). A Mac client on the native backend with vsync on and no
software cap is now a HEALTHY configuration rather than a warned one, and its default `FrameCap.Auto` no
longer resolves to a cap it does not need. What decided it is the pair of legs above rather than the capture
alone, which is the shape M-W3 asked for.

**#605 and #607 sit beside this gate rather than inside it, and the standing of each is worth stating.**
#605, the Retina `drawableSize` read on frame one, is REPRODUCED incumbent behaviour rather than a native
defect: the window opens at full scale on this Mac because the first framebuffer-resize callback corrects the
points-versus-pixels truncation before anything visible renders, which is the half the issue records as
unmeasured. It stays open as the arithmetic question it always was. **(Closed after the gate: the initial size
now multiplies by `-[NSWindow backingScaleFactor]`, because the incumbent's own UIView arm does and its NSView
arm does not, so reproducing the NSView arm was reproducing a defect. The fifth addendum in 11.1 carries the
whole argument. The gate's reading above is unchanged and is what keeps the claim modest: this removes a wrong
number from frame one rather than fixing a defect anybody saw.)** #607, the single warmup crash, is an
UNREPRODUCED one-off with the managed exception lost, and it does not block a gate whose subject is the
windowed surface: it did not recur in five subsequent boots on the same build, and the issue names the next
actionable step. Holding a green gate on an unreproduced one-off would make the gate unfalsifiable.

#### Addendum, 2026-08-22: the default was flipped ahead of these gates

**The default flipped at 17.40.0 by DECISION on 2026-08-22, ahead of gate 4, whose week-long soak and MM1 were the only things left outstanding.** Section 17 of this document
opens "Five gates, all green before any flip", and that condition was overridden rather than met. This paragraph is
the record of the override, written here because a reader who finds the gate table above and the shipped
`ProbeOS` disagreeing must not have to reconstruct which one is current.

**What the flip does NOT do is close a gate.** Every gate that still carries a live instrument stays OPEN as an
issue and is still owed: Vulkan gate 3's `sync` validation job and Vulkan gate 5's windowed pass
([#510](https://github.com/APKiwiOrg/KhaozEngine/issues/510)), Metal's MM1
([#566](https://github.com/APKiwiOrg/KhaozEngine/issues/566)) and Direct3D 11's M1
([#460](https://github.com/APKiwiOrg/KhaozEngine/issues/460)). The one gate RETIRED is the streak gate MV7
([#564](https://github.com/APKiwiOrg/KhaozEngine/issues/564), closed as not planned): a gate whose criterion is
four consecutive green weekly runs cannot be read after the thing it was gating has shipped, and the weekly
evidence review ([#609](https://github.com/APKiwiOrg/KhaozEngine/issues/609)) now judges on ANY RED ON A NATIVE
LEG rather than on a streak.

**The escape hatch this document leans on now has an expiry.** `Metal` through Veldrid (M-RO2) stays selectable by
`KE_GRAPHICS_BACKEND` for ONE release, not indefinitely, and is removed in the next one by the Veldrid removal
program (MF1, tracked from [#540](https://github.com/APKiwiOrg/KhaozEngine/issues/540)). Anywhere above that
says "indefinitely" is history rather than the current plan. A field regression found in that window is still
one environment variable away from an A/B on the same build, which is the property the gates were protecting,
and after the window it is a revert instead.

#### Addendum, 2026-08-22: `MetalNative` owns its own golden family from 17.41.0

Decision M-I3 of this document made `MetalNative` a GUEST in the incumbent's `metal` golden family, and rows 2 and 3
of the Veldrid removal ([#683](https://github.com/APKiwiOrg/KhaozEngine/issues/683),
[#685](https://github.com/APKiwiOrg/KhaozEngine/issues/685),
[#686](https://github.com/APKiwiOrg/KhaozEngine/issues/686)) promoted it to OWNER of `metal-native` at `17.41.0`.
The reason is not that M-I3 was wrong. It is that the incumbent which owns `metal` is being deleted, and a
family whose owner is gone is a set of references nothing may ever re-bake, with a `BakeRefusal` message naming
a backend that no longer exists.

M-I3 carried one objection the other two did not, and it is answered rather than overruled: `metal`
is the FLEET's cross-backend reference, so forking it would leave the fleet with two references and no way to
say which is the one. `metal-native` holds `metal`'s bytes, so it INHERITS that standing rather than competing
with it, and when row 4 deletes `metal` the fleet is back to one reference holding the same bytes it holds
today.

**The new family was seeded as a byte-identical COPY of `metal` rather than baked**, and
`GoldenFamilyCopyGoldenTests` asserts the copy cell for cell over all 120 grids, so every guest-era green run
this rollout record reads is still exactly what the committed bytes say. What changes from `17.41.0` on is what
happens NEXT: `metal-native` is a reference only its own producer has ever agreed with, and its value is regression
detection rather than correctness evidence. The `metal-native` CI leg verifies `metal-native` and may bake it, exactly as
the incumbent legs do theirs. `docs/design/VELDRID-REMOVAL-DESIGN-2026-08-22.md` section 3 is the transition,
and `docs/CROSS-PLATFORM.md` is the living record of what the six families are.


---

## 18. Work breakdown

Each row becomes one implementation issue, `kind/backlog` unless noted, `confidence/authored`, linked to #566.

| # | Scope | Regression evidence |
|---|---|---|
| 1 | Project skeleton, macOS platform guards, architecture rows, `OptInBackends`, README catalog row, package README, slnx, `GpuPublicApiTests` extension, the no-Veldrid pair in both forms, AND **three verification tasks**: the **interop spike** (one file touching every Objective-C call this design names, compiled and run against a real device, covering `MTLSharedEvent`, the array setters, `setBufferOffset:`, `supportsFamily:`, `maximumDrawableCount`, an `[UnmanagedCallersOnly]` completion handler, and the arm64 caveats in 3.1), the **MSL name-join spike** (compile every shipped program to MSL in process and check whether the emitted argument names join to `ShaderReflection`'s element names, which is M-B1's only sound join per 2.2), and **measuring and pinning `MTLCompileOptions`** (`languageVersion` as `macos-26` reports it, and `fastMathEnabled`) | `check-doc-versions.sh` fails on a packable project without a catalog row. A wrong ABI assumption in interop is a memory corruption rather than a compile error. M-B1 is the design's largest risk and everything downstream depends on the join answer, whose fallback (2.2) must be taken at the spike rather than discovered later. `fastMathEnabled` moves every pixel and the language version drifts with the runner image, which is why `macos-26` is already pinned by number |
| 2 | `KhaozEngineMetal.Register()`, the provider, the `IsSupported` functional probe with its four reads (4.1), and the `MetalBackendRegistration` seat in `KhaozEngine.TestSupport.Gpu`, not in a single test assembly | A silent fallback would let a soak session measure the incumbent and report it as the native backend. Registration living only in `Render.Tests` threw in all four `MapEditor.Tests` GPU tests on the D3D11 leg's first run. The alignment read is the one probe answer that would silently corrupt every ring bind on a future device |
| 3 | Append `GpuBackendKind.MetalNative = 6`, both tokens, `RecognizedTokens`, `GoldenBackendToken` at BOTH filename sites, the generic bake refusal, `GpuBackendKinds.IsMetal()`, the audit-test extension per 4.2, and **the three silent sites**: `FrameCap.Resolve` and `DisplaySettings.RequiresFrameCapWarning` routed through `IsMetal()` with the Metal arm as the conservative default AND both doc comments rewritten to say the arm is a gate-5 measurement (M-W3), plus the `VeldridGpuDevice` frame-capture gate | `GoldenCompare` lower-cases the kind into the filename at two sites, so a new kind silently orphans 36 goldens. **This is the program's first append whose FrameCap rows are not correct by default**: the native leg would silently lose the software frame cap the Metal leg has, and #380 is a pacing issue. Both sites currently assert the equality against `Metal` is deliberate, which this append makes incomplete |
| 4 | The interop layer, `MTLDevice` and `MTLCommandQueue` creation, `KE_METAL_DEVICE` selection with substitutions logged, the `supportsFamily:` floor replacing the deprecated `MTLFeatureSet` read for new questions, `KE_METAL_VALIDATION` with whatever answer row 1's spike gives, the command-buffer error latch reading `status` and `error` with Release-mode checking, `DeviceLiveness`, a drain BEFORE teardown, and the autorelease-pool rule with its architecture test | The incumbent reads `status` in one place and `error` nowhere, so a Metal device loss is invisible to the engine and to telemetry today, and #427 asks for exactly that latch. Phase 3's `CheckResult` lesson: a latch built on checks that compile away never fires. `MTLFeatureSet` is deprecated and two shipped behaviours hang off it. Autorelease discipline that is a habit rather than a rule accumulates under a frame loop |
| 5 | **The timeline subsystem, an early prerequisite of 8.** The device `MTLSharedEvent`, `encodeSignalEvent:value:` at submit, `IGpuFence` with its non-blocking `Signaled` and its `Reset`, `SupportsCompletionFences`, `WaitForIdle` as `waitUntilSignaledValue:timeoutMS:` with `DrainCount` and `DrainMs`, and the `[UnmanagedCallersOnly]` completion handler **whose only job is row 4's error latch** (M-F2) | The ring's segment recycling reads a completion value, so a ring built before the timeline exists is a silent corruption. That dependency edge is the one phase 2's first spec dropped and phase 3 pulled early for the same reason. `RetireFenceGpuTests` and `Scene3DUnloadDrainTests` must RUN and pass. Completion callbacks arrive on an arbitrary internal thread in no guaranteed order, which is why the handler carries no ordering responsibility |
| 6 | Resources: formats, buffers (Shared, size rounding reproduced), textures (`Private`), samplers with the WRAP shared pair and both reachable conditionals, **eager view creation with NO view factory reachable from the recording type**, staging as a Shared `MTLBuffer` with the incumbent's SOFTWARE subresource layout reproduced plus its device-free table test, `Map` and `Unmap` with the read drain, and the device-owned setup command buffer under its own short lock with its read-path flush | Every golden reads back through `Map` and `RowPitch`, so a different arithmetic garbles all 36 at once. Reading the shared samplers' address mode off the engine statics cost two goldens on the D3D11 leg. All 25 `DEVICE_REMOVED` stacks in #423 surfaced inside the lazy view constructor on the draw path. Device-level `UpdateTexture` currently issues a whole queue submit per call |
| 7 | Command list: a fresh `MTLCommandBuffer` per `Begin`, the three encoder helpers and every transition, the one-encoder-at-a-time invariant, `End`, submit under `_submitLock`, the narrow `IMetalEncoderSink` over argument-table writes, draws and **encoder boundaries** plus the plain-handle `IMetalRenderApi`, the device-free recording-contract test, **the encoder-scope invalidation test written behaviourally (M-R4)**, the uncommitted-buffer bound assertion, AND the `FramesInFlight` constant with its `KE_METAL_FRAMES_IN_FLIGHT` override (MM4's knob), which row 8's ring READS | Vertex-buffer bindings are encoder state and do not survive an encoder change. The incumbent forgets to invalidate them and is saved only by a second defect that makes its cache permanently cold, so porting the tracking without the invalidation ships a corruption no golden reaches. A blocked `commandBuffer` would present as a frame-loop stall with no counter attached. `commit` enqueues, so submit order is only the observable order if commits are serialised |
| 8 | Uniform ring on Shared persistently mapped memory: segments, bind-time base, the 256 stride with the device's own minimum asserted, the ring-backed-view invariant, the per-list staging arenas for bulk payloads pooled by size, `UpdateBuffer` routing at both levels including #484's every-segment rule and its pending-patch queue, the backpressure counters, the device-free stride invariant test over every shipped set shape, AND the **third shared ring adapter** in `KhaozEngine.TestSupport.Gpu` against section 9.4's seven shared rows. **Depends on 5** | 2.1's encoder-split-per-write class. #484's silent two-frames-in-three-read-nothing defect, which this ring must not reintroduce. A ring built against submit receipts recycles a segment the GPU is still reading. The incumbent's device-level write is an ungated memcpy into memory a queued buffer may be reading (M-M7). "Share the tests" with no adapter on the third side quietly becomes two backends' tests |
| 9 | **Shader path, a prerequisite of 11 rather than a parallel row**: `VertexFragmentToMsl` and `ComputeToMsl` in `SpirvCrossCompile`'s back-end half, `MslCrossCompilePin` and `MslCompilePin`, **the entry-point and index-table parse built on 2.2b's ID JOIN, with the seven pins that section names (the loud parse, the per-stage module read, the asserted positional assumption, the layout shape check, `SpirvResourceDecorations` promoted into `KhaozEngine.Gpu/Internal/`, the table in the `.metallib` cache payload, and each pin's header saying what it does not freeze)**, **the one-off in-process MSL parity measurement against the incumbent, taken and RECORDED in this document**, the per-program byte-equality drift test, `MetalMslIncumbentParityTests`, the `.metallib` cache with header validation and its corruption test, `SpirvLocalSize` unchanged, the architecture test that the backend names no HLSL member, and the index-table test over every shipped program **taken before the first golden run** | Byte-identical MSL is the parity claim the whole golden gate rests on, and the drift test alone does not establish it: phase 2's own test header records that a wrong emission baked once passes forever. The index table is what turns three recorded production incidents (7.25.0, 7.51.2 and the splat terrain) into a checked fact. A pipeline cannot be created without a library and a function, so scheduling this outside the renderable path would block row 11 on a row nothing said row 11 needed |
| 10 | Resource layouts carrying declaration ORDER and counting NOTHING (**corrected in place: this cell opened "Resource layouts with per-kind declaration-order bookkeeping", which 2.2b forbids on a shipped path and which the row deliberately did not build. See the row 10 addendum in 8.2**), resource sets, **the per-program INDEX TABLE as an object keyed on `(set, binding, stage)` per 2.2b, content-deduplicated so M-R9's comparison is a handle compare**, and the pipeline's reference to its table. The per-kind arithmetic is written HERE as the comparison inside M-T3's standing test and never as the binding path (2.2b). **Depends on 9** | `GetBufferBase` and its siblings re-walk the layout array on every single bind today. Without content dedup, M-R9's comparison is never equal and every pipeline switch invalidates everything, which is the incumbent's behaviour this row exists to beat |
| 11 | Pipelines: graphics and compute, the render pipeline descriptor from `GpuOutputDescription`, the `MTLVertexDescriptor` with **vertex streams pinned at the TOP of the buffer space (M-B2)** and its no-collision assertion against the index table, the over-31-bindings throw, depth-stencil state with its depth-target guard, blend state, and **the `SetPipeline` identity guard the incumbent lacks (M-R8)**. **Depends on 9 and 10**. (**Corrected in place: the state block's EMISSION is row 14's and only its DECISIONS are here**, because the deferred begin means no encoder exists at `SetPipeline` and the depth-target guard asks about the bound framebuffer. See the row 11 addendum in 6.3. The compute pipeline takes the FUNCTION route with no descriptor, per the addendum in section 13, and M-B2's addendum in 8.3 carries the corpus measurement and the device answer.) | `ResourceBindingModel` exists to manage a collision this row's numbering removes, and getting the vertex descriptor's layout index and the command list's bind index out of step binds a vertex buffer where a uniform should be. `setDepthStencilState` on a pass with no depth attachment is a validation error under the debug layer M-T7 arms on every run. A redundant pipeline bind costs a full re-activation today |
| 12 | Render passes: deferred begin, **per-attachment clear folding into `loadAction` with `KE_METAL_CLEAR` (M-A2)**, explicit `storeAction`, the clear-only-pass flush at both forcing sites, the end-before-illegal-command invariant, and the framebuffer-change-guarded viewport and scissor with the `ScissorTestEnabled` gate and the unconditional plural setters | The incumbent writes every clear into `colorAttachments[0]`, so `ModelFB`'s normal and linear-depth attachments are never cleared, and `ModelRenderer.BeginModelPass` carries a shipped comment working around it incompletely. An unguarded viewport emit silently resets a live scissor, which is golden-visible and which phase 2's first spec froze the wrong way. The clear-only case is forced by the incumbent at two sites and a golden depends on it |
| 13 | Bind flush: two-state per-slot records, **per-(kind, stage) ARRAY calls (M-R6)**, the offsets-only `setBufferOffset:` path per visible stage, the vertex-stream cache that is actually maintained, index-table invalidation on a pipeline switch, the composed `frameBase + rangeOffset + callerDynamicOffset` offset, and the device-free budget test. **Binds through 2.2b's table**, so an element with no entry for a stage is not bound for that stage | One native call per resource per stage is the #418 fan-out defect arriving on a second API, and the fork's binding layer does not declare a single array setter. An offsets-only rebind is the shadow pass's shape thousands of times a frame. An unaligned buffer offset is a validation error under the debug layer and undefined behaviour without it |
| 14 | Draw and dispatch paths, vertex and index binding with its offset arithmetic, compute pipelines and dispatch with the SERIAL dispatch type, rule 1 and rule 2 behaviour, the MSAA resolve, mip generation, and copies with the alignment throw and its unreachability assertion. (**Corrected in place: `MaxMsaaSampleCount` is ROW 16's**, which row 4's device pin already said and which this cell had not caught up with. It is a CAPABILITY, row 16 is the capability read, and a capability pinned at 1 cannot be at row 16's zero-permitted-difference parity on a device reporting 4, which is what would catch a wrong answer. Row 14 needs no sample count at all: the resolve asks whether the source is multisampled and the destination is not, and reads both off the two textures. M-C3's instruction, that the incumbent's own computation is READ OFF the seam and pinned with the note that the argument-ignoring is correct, is unchanged and binds row 16. See the row 14 addendum in section 13 and the row 16 addendum in section 14.) | The 36 goldens, and the compute `[GpuFact]` suite that proves rules 1 and 2 on every backend. Both prior phases had drafts that invented an MSAA formula and then asserted equality with the incumbent, which is the C4 failure phase 2 corrected in flight and the V-C5 ruling phase 3 made against both of its drafts. The serial dispatch type is what makes M-H4 true and the fork never chains dependent dispatches, so it is not grounded in its usage |
| 15 | Swapchain: `CAMetalLayer` acquisition and configuration reproduced field for field, **unconditional `displaySyncEnabled` (M-W2)**, the drawable acquired at the present boundary and counted into the acquire-wait pair, `maximumDrawableCount`, **the nil-drawable orphan target and the skipped present that still counts into `FramesBegun`**, the separate present command buffer, queued resize and vsync change applied at the boundary after a drain, and stable framebuffer identity. (**Corrected in place: the DEPTH-TEXTURE half of the regression column has no occupant**, because the seam cannot ask for a swapchain depth attachment at all, so what the drain protects is the layer reconfiguration and the drawable swap. See the row 15 addendum in 11.3. **And "zero automated coverage anywhere in the net" was over-general**: a headless `CAMetalLayer` vends drawables, so the layer half runs in the `[GpuFact]` suite and only the four Cocoa selectors and the does-it-appear question are left for gate 5. See the row 15 addendum in 11.1.) | The incumbent silently discards every draw of a frame whose drawable is nil, recreates the depth texture inline with no drain while in-flight frames may be reading it, throttles the CPU on `nextDrawable` with nothing counting it, and applies a vsync toggle only inside three values of a deprecated enum. Zero automated coverage anywhere in the net (MM7) |
| 16 | Capability read and the ZERO-difference parity test with its reflection-completeness check, the `GpuDeviceCounters` fill, `GpuDeviceDiagnostics` with `softwareAdapter` and `deviceLossReason`, and **`MetalFrameCapture` taking the native queue pointer instead of reflecting into Veldrid's private field** | Capability drift is silent and golden-visible through `AntiAliasing.ResolveFor`. Phase 3's row-18 pair are both inherited by name: `DeviceName` is not trimmed, and `SupportsShadowMaps` asks what the incumbent asks rather than what the member's name suggests. The frame-capture reflection is one Veldrid refactor away from silently not working, and it is one of 4.2's three silent sites |
| 17 | **MM6's measurement**: the two-uniform-buffer `[GpuFact]` probes with pixel READBACK assertions, and the RESULT recorded in this design doc whichever way it goes. **No shader change lands in this row**, and M-B4's invariant stays in force regardless. (**Corrected in place: the row landed THREE pixel probes plus a device-free mechanism row, not two.** The two shapes this cell inherited from 2.3 both came back correct on the incumbent as well, which separates nothing, and the shape that discriminates is the one where each stage references exactly one of the two buffers. See the row 17 addendum in 2.3a, which carries the values, the mechanism and the two corrections to the recorded rule.) | The memory records four sessions' worth of open question and one shipped consequence. A `GpuFact` that only asserts no-throw is how the all-black splat terrain shipped. A pass authorises FILING the invariant's removal with its own gates and nothing more |
| 18 | **The #531 extraction (M-P4 to M-P6), and it lands AFTER rollout gate 3.** The `DeviceLiveness` latch, the counter accumulators, the diagnostic rate limiter, the shader-cache key and file discipline, and the completion timeline's bookkeeping, into `KhaozEngine.Gpu/Internal/`, with all three backends rewired onto them. The four refusals written per candidate, and #531 closed with the reasoning. **Depends on gate 3**. (**Corrected in place: the row landed TWO extractions and THREE refusals, not five and none.** The latch and the counter CARRIERS moved and all three backends were rewired onto them, and the rate limiter, the shader-cache key and the timeline bookkeeping were each refused in writing, two of them because the third implementation the list assumed does not exist. See the row 18 addendum in 2.8.) | Phase 2's frozen native-call marginals and phase 3's must be byte-identical across the commit, which is the regression proof, and both are device-free tests that already run on every `dotnet test`. Extracting while the backend is being written gives a golden failure two candidate causes, and the whole value of a guest golden family is that it has one. #531's own instruction is to re-assess each candidate against three implementations rather than assume the list carries |
| 19 | The `metal-native` CI leg with both validation tiers and `KE_METAL_REQUIRED=1`, the `NativeDeviceLifecycle` collection in every `[GpuFact]` assembly, **the seam rule 1 and rule 2 comment's third arm**, the `IGpuCommandList.Begin` XML doc's Metal sentence, **`ModelRenderer.BeginModelPass`'s stale MRT-clear comment reworded to name the implementation it describes**, `BackpressureStallCount`'s doc comment, the doc sweep below, the soak build, the five rollout gates, and the `ProbeOS` flip. (**Corrected in place, twice.** The collection cell was already SATISFIED when this row started and it was not what fixed the 284-failure run: both `[GpuFact]` assemblies already carry the definition, and the failure was `MetalCompletionHandler`'s four-slot table meeting an engine-wide suite where every device-building class builds one of these devices in parallel. The table was raised instead, on a measurement, and the row-19 addendum in section 15 carries both numbers and why serialising was rejected. And **the `ProbeOS` flip does NOT land here**: section 17 gates it on five gates being green, this row BUILDS the instrument for two of them and can read neither, so the rollout record says so in the design's own words rather than leaving a reader to find three unflipped sites and guess.) | #423 records the push-triggered D3D11 golden gate degraded for weeks without anyone noticing. A second live-device backend without a lifecycle collection took one leg from 17 minutes to 49. `Begin`'s doc currently says the same code on Metal is a half-recorded frame, which becomes false for this backend on the day it ships, and a comment that describes a mechanism the native backend does not have decays faster than an unwritten one |

**Order.**

- **1 to 4 are prerequisites** and land first. Row 1's three verification tasks land before anything depends on
  their answers, and **row 1's MSL join spikes were the gate on M-B1**, which is the design's largest risk.
  Both have run, and **2.2b is the ruling they produced. Rows 9, 10 and 13 build what 2.2b says, not what 2.2
  or #586 says.**
- **5 (the timeline) is pulled early**, because 8 reads it, for the same reason 13a was pulled early in phase 2
  and row 5 in phase 3.
- **6 follows 4** and parallelises with 7.
- **7, 9, 10, 11, 12, 13 and 14 are the minimal renderable path** and follow their own prerequisites. **8
  follows 5** and parallelises with them.
- **9 lands before 11**, for the same reason 5 lands before 8: a pipeline is created from a library and a
  function. Row 9's later half (the parity measurement, the drift test, the cache, the architecture test) can
  follow 11 freely. What may not follow it is library and function creation.
- **10 lands before 11 and 13**, because both read the index table it makes an object.
- **15 can start any time after 4 and lands late**, because CI cannot test it and it should not be the thing
  blocking rows that CI can.
- **16 parallelises** after 4. **17 needs a device**, so it is scheduled where the leg is available rather than
  by dependency, and its result gates nothing except itself.
- **18 follows GATE 3**, deliberately, and is the only row whose prerequisite is a gate rather than a row. It is
  the only row that can close as NOT PLANNED with a written reason (M-P6), and scheduling it late is what gives
  that exit somewhere to be taken.
- **19 is last.**

**KESIZE.** The incumbent's `MTLCommandList.cs` is 1163 lines, `MTLFormats.cs` 700 and `MTLGraphicsDevice.cs`
604, against an 800-line cap, which is a warning about what happens without a file plan, and the interop layer
adds a surface neither predecessor had. The device, the queue, the command list, the encoder lifecycle, the
bind flush, the ring, the staging arenas, the resource factory, the pipeline factory, the layout and
index-table cache, the shader path with its parse, the swapchain, the capability read, the diagnostics and the
interop shim are fourteen or more type groups by construction, so the ratchet is satisfied by design rather
than by a late split. **The precedent says this is achievable rather than hopeful**: `KhaozEngine.Gpu.D3D11` is
17,713 lines across 110 files with its largest at 776 and ZERO entries in `.filesize-baseline`, and
`KhaozEngine.Gpu.Vulkan` shipped 150-odd files the same way. Two files to watch. The interop layer, whose
answer is one file per Objective-C class rather than one per API surface, which is what the fork already does.
And the format map, because `MTLFormats.cs` is 700 lines of table in the incumbent: it splits by domain
(`MetalFormats.Pixel.cs`, `.Vertex.cs`, `.State.cs`) the way `ShaderSources` did, which is the ratchet's own
recorded answer for a file that grows with features rather than with data. No baseline edit should be needed,
and if one is, that is the user's call.

**Doc sweep this phase owes beyond the guard-checked set.** The root `README.md` catalog row and the package
README are guard-checked and land in row 1. These are not, and land in row 19:

**Owed against done, at row 19.** Several of these bullets were taken by the row that made them true rather
than waiting for this one, which is the right direction and leaves this list reading as though nothing had
happened. Each bullet below now says where it landed, so the sweep's value is the DIFFERENCE between owed and
done rather than a re-read of the whole list.

- `docs/DEPENDENCY-SEAMS.md`'s out-of-package backends section gains the THIRD instance of the inverted edge,
  and its GPU row's backend column becomes three native backends. (**DONE at row 19.** The section carries the
  Metal instance with the two things a reader would otherwise take from the wrong sibling: the package declares
  no third-party binding at all, which is a first for this program, and its platform boundary is the Direct3D 11
  apparatus rather than the Vulkan package's deliberate absence of one.)
- **`docs/DEPENDENCY-SEAMS.md`'s "ONE uniform buffer per pipeline" section gains MM6's RESULT**, and gains it
  whichever way the measurement went. The section currently states the constraint as a fact about Metal. If
  MM6 passes it becomes a fact about the incumbent's numbering, with the rule kept because the shaders are
  unchanged and the Veldrid Metal leg ships. If MM6 fails it becomes a fact about Metal with a measurement
  behind it for the first time. (**DONE at row 17 rather than row 19**, because the measurement and the
  sentence it falsifies land together or the doc states a broad rule this repository has just measured as
  false. The section now carries the counting mechanism, the two shapes that bind correctly on the incumbent,
  the native backend's clean result, the unreproduced historical signature, and the rule kept with #604 as its
  removal.)
- `docs/USING-KHAOZENGINE.md` gains the backend-selection token and the `KE_METAL_*` variables. (**DONE at rows
  3, 15 and 16**, as each landed the thing it documents. Row 19 added only what gate 5 owns: the Mac vsync
  caveat now says which Metal it measured. `KE_METAL_REQUIRED` is deliberately NOT here, because it is a CI
  leg's variable read by tests rather than a consumer lever, which is where `KE_VULKAN_REQUIRED` lives too.)
- `docs/CROSS-PLATFORM.md`'s platform-to-backend mapping gains the native Metal leg. (**DONE at row 19**, and
  it took more than the mapping: the leg list, the trigger table, the artifact inventory and the six-legs count.
  One stale claim fell out of it, the Metal leg described as self-hosted a release after #552 moved it.)
- `GpuInterfaces.cs`'s `Begin` XML doc gains its Metal sentence, and the sentence that currently says the same
  code on Metal is a half-recorded frame is qualified to name the Veldrid leg. Its rule 1 and rule 2 comment
  gains its third arm (10.3). (**DONE at row 19**, all three. Rule 1's Metal sentence covers both
  implementations and now says that outright, because a sentence that happens to be true of two backends reads
  identically to one written to the API, which is the failure this comment exists to prevent.)
- `GpuDeviceCounters.cs`'s `BackpressureStallCount` doc gains the note that its second meaning is Vulkan's.
  (**DONE at row 19.** The useful half is the reading difference: a non-zero count on Metal is unambiguously a
  `KE_METAL_FRAMES_IN_FLIGHT` statement, where the same number on Vulkan folds two sources. The type's
  absent-is-not-zero paragraph was stale in the same way and said two native backends.)
- `GpuCapabilities.SupportsCompletionFences`'s doc names Veldrid's Metal mechanism and stays correct, and
  `IGpuDevice.SyncToVerticalBlank`'s doc names Veldrid's Metal present behaviour and needs one clause saying
  which implementation it describes. (**`SupportsCompletionFences` NOTHING OWED, confirmed at row 16** by
  reading `VeldridMap`: it answers true for `GraphicsBackend.Metal` off a command-buffer completion handler and
  the native backend answers true off its `MTLSharedEvent`, so the sentence is correct for both.
  **`SyncToVerticalBlank` DONE at row 19**, and it took a paragraph rather than a clause, because the clause
  that had to be added is the one gate 5 will overwrite. **Overwritten at gate 5**, with the measured answer
  and the two toggle legs in place of the open question.)
- `FrameCap.Resolve`'s and `DisplaySettings.RequiresFrameCapWarning`'s doc comments, which currently assert the
  equality against `Metal` is deliberate (row 3 rewrites them, and gate 5 settles the arm). (**DONE at row 3,
  and nothing further is owed until gate 5 reads.** Both now say the Metal arm is a conservative default
  awaiting a measurement rather than a finding, and name the instrument. The two CONSUMER-facing copies of the
  same claim were not on this list and row 15 found them: `docs/USING-KHAOZENGINE.md` and
  `KhaozEngine.Windowing/README.md`, both qualified at row 19. **GATE 5 READ IT and all four were rewritten
  again**, this time to the measured answer, along with `AppWindow`'s warning site, the `IsMetal()` predicate
  itself, which the flip left with no reader, and the Showcase's `KE_SHOWCASE_FRAME_CAP` comment, which
  described the capped default as covering both Metal backends.)
- `ModelRenderer.BeginModelPass`'s MRT-clear comment. (**DONE at row 19.** It now names the Veldrid Metal
  backend as the implementation that collapses the clear, says why equal values do not fix that, and says why
  the three values stay equal anyway: this code cannot tell which Metal it is on and has to be correct on both
  until the incumbent leg retires.)
- And both prior design docs get a corrected-in-place note in their own established style: phase 2's F2 and
  phase 3's V-P4 are answered by 2.8 rather than left open, and phase 3's section 19 prediction about Metal
  and Vulkan mapping onto each other is confirmed by 7.1. (**DONE at row 19, with one correction to this
  bullet.** Phase 2's shared-home statement is not its F2, which is the `Veldrid.SPIRV` shim: it is the
  qualified reuse bullet in its section 17, already corrected once on 2026-08-05. Both got a note, and F2 got
  its own, because 12.2 and section 19 answer it too and the answer is "not in this phase either".)
- `docs/INDEX.md`'s design table gains a row plus a status line, or this document is orphaned on arrival.
  (**Row DONE at row 1, status line rolled at every row since**, this one included.)

---

## 19. #420's endpoint, and the closing act

**This is the last backend, so this design owes an answer the other two could defer.**

Phase 2's RO2 says `Direct3D11` stays selectable by token INDEFINITELY. Phase 3's V-RO2 says the same for
`Vulkan`. **Taken together those two sentences plus a third would mean Veldrid never leaves the graph and
#420's endpoint is unreachable by construction**, and nobody had written that down. The Metal-idiomatic draft
found it and M-RO3 resolves it.

**Addendum, 2026-08-22: the closing act is NOW, and the condition on it was overridden.** The default flipped
on all three platforms at 17.40.0 by decision, with gate 4 not passed on any of them, and the incumbents are
kept for exactly ONE release as the opt-out before the Veldrid removal program (MF1, tracked from
[#540](https://github.com/APKiwiOrg/KhaozEngine/issues/540)) takes them out. So the paragraph below stands as
written on the SHAPE, which is what it was for (all three together, its own release, its own risk budget), and
is superseded on the TRIGGER. "Indefinitely" is history everywhere it appears in these three documents.

**The three incumbent legs retire TOGETHER**, as a closing act, after all three native backends have passed
their own gate 4 field soak. Not one at a time, because retiring one leg at a time removes the A/B instrument
for that backend while the other two still have theirs, and the whole value of keeping the token was that a
field regression is one environment variable away from a comparison on the same build. **And it is its own
release with its own risk budget, not a gate of this phase**, because folding it in would put it inside the
soak that must isolate a backend swap.

**What this phase removes from the graph: nothing, on the day it lands.** `Veldrid` stays referenced by
`KhaozEngine.Gpu` for the three incumbent legs, and `Veldrid.SPIRV` stays for the shader front end and for both
cross-compile back ends (12.2). What changes is that for the first time every API the engine renders on has an
engine-owned implementation, so the only thing keeping Veldrid is the incumbent legs themselves.

**What the closing act contains, so it is sized rather than gestured at:**

- Delete `VeldridGpuDevice`, `VeldridGpuCommandList`, `VeldridMap`, `VeldridResources` and the four built-in
  kinds' creation paths, plus `VeldridLockdownTests` and both no-Veldrid guard forms.
- Move the SPIR-V front end and BOTH cross-compile back ends onto engine-owned code, which means a direct
  SPIRV-Cross binding rather than a shim over `libveldrid-spirv` (2.2). **The three instruments that make that
  checkable already exist**: `VulkanSpirvByteEqualityTests` plus `VulkanSpirvIncumbentParityTests` for the
  front end, and `D3D11HlslByteEqualityTests` for the HLSL back end. That is phases 2 and 3 having built the
  regression net for a change neither of them made. **And it is the seat that reopens M-B1**, because a direct
  binding makes `add_msl_resource_binding` reachable and turns the read table into an authored one, deleting
  both the MSL argument parse and the SPIR-V decoration walk 2.2b ships (MF2).
- Drop `Veldrid` and `Veldrid.SPIRV` from `Directory.Packages.props`, and with them the `Newtonsoft.Json` 9.0.1
  CVE override, which arrives through `Veldrid -> NativeLibraryLoader -> Microsoft.Extensions.DependencyModel`
  and NOT through `Veldrid.SPIRV`, a fact phase 2 had to correct at three comment sites. The CI `libvulkan`
  symlink step goes with them.
- Retire together: #424's nested-`Begin` site list, #428's second-recorder guardrail, #429's pre-record phase,
  the Veldrid Vulkan extension list, the D3D11 holed-signature sinks (M-B5), the Metal sample-order shader
  discipline (M-B5), `OpenListTrackingGpuDevice`'s reason for existing, and the one-uniform-buffer invariant IF
  MM6 says it may go.
- Retire the three GUEST golden families into OWNER families, which is the one thing that genuinely changes
  meaning: today each native leg verifies the incumbent's committed references on the same rasterizer, and
  afterwards each family has exactly one implementation behind it and `CrossBackendGoldenTests` becomes the
  only cross-check left. The capability parity tests go away entirely and their replacement is the goldens plus
  the frozen marginals, which is a weaker net and should be said so.

**That last bullet is the one to think hardest about before the closing act**, and it is filed rather than
decided here. `GpuBackendKind` keeps all seven members forever regardless, because the enum is append-only and
a consuming game persists the player's chosen backend, so the four Veldrid members become tokens that resolve
to a named exception rather than members that disappear.

**What this phase leaves ready, and what it deliberately does not.**

- The provider registry, the golden-guest pattern, the capability-parity pattern, the opt-in package shape, the
  append audit test, the counters plumbing and the CI matrix leg are templates proven three times. There is no
  fourth backend, so they stop being templates and start being history.
- The shared home is DECIDED rather than deferred (2.8). #531 closes with TWO extractions, one of them partial,
  and a written refusal for the other three, which is the outcome M-P6 existed to permit. The re-assessment
  against three implementations is what moved it, and two of the three refusals overturned a fact the list
  asserted rather than a judgement it made.
- `libveldrid-spirv` is still a bundled native per RID. This phase does not reduce the native packaging burden,
  and #420 partly existed to.
- The `KE_D3D11_*`, `KE_VULKAN_*` and `KE_METAL_*` variable families are now three dialects. Phase 3's VF2
  proposed unifying them once three backends exist and the shared subset is observable. It exists now, and the
  subset is small (`FRAMES_IN_FLIGHT`, the device selector, the validation ladder). That is a follow-up and a
  consumer-visible rename that belongs in its own change note, not this phase's work.
- **#461's quorum exists** (M-H4). Three of three engine-owned backends honour rule 2 natively and only the two
  Veldrid legs need the drain, which is a better position to specify from and a worse one to keep ignoring, and
  the FFT ocean is still paying the drain.
- **Three things this phase deliberately refuses to pre-build.** No `KE_GPU_*` unification, per the row above.
  No seam simplification on the strength of "every backend is ours now", because the seam's shape is what made
  a third backend possible and the argument for narrowing it is exactly the argument that would have made phase
  3 harder. And no removal of rule 2's drain, which #461 owns and which is still not this phase's to change.

---

## 20. Rejected from both drafts

| Rejected | Why |
|---|---|
| **An engine-owned CPU op stream in front of `MTLCommandBuffer`** | A second deferral on top of the driver's own, doubling the encode, adding an allocation, and moving driver-side encode inside the submit lock. Phase 2's section 16 said so before either phase-3 draft existed and phase 3 confirmed it (6.1) |
| **Vendoring `Veldrid.MetalBindings`** | Veldrid-derived code inside the backend built to remove Veldrid, invisible to every guard that reads package ids, in a repository whose architecture tests assert no Veldrid edge. It also brings an arm64-dead stret path, block machinery M-F1 replaces, a deprecated feature-set enumeration M-N3 stops asking, and not one of the array setters M-R6 needs (3.1) |
| **A `FramesInFlight` ring of command buffers (V-R2's shape)** | An `MTLCommandBuffer` is single-use. There is no reset, no pool object and no allocator to choose between, so the ported shape has nothing to hold. The depth moves entirely to the ring (M-R2) |
| **The incumbent's CPU-side flattened index count** | It is the mechanism behind three recorded production incidents (7.25.0's albedo swap, 7.51.2's GLSL post outline normal-and-depth swap, and the splat terrain's second UBO) and behind the `ShaderValidation` check the engine already ships. Reading the index the compiler actually emitted strictly dominates it. #586's fallback would have reproduced it after all, and 2.2b does not take that fallback, so this rejection stands as originally written (2.2, 2.2b) |
| **Pinning the MSL numbering through a shim over `libveldrid-spirv`** | The library exports `CompileGlslToSpirv`, `CrossCompile` and `FreeResult`, and none of them carries a binding table. `add_msl_resource_binding` is a C++ symbol on an object `CrossCompile` never hands back. The route does not exist at the seat named, and reaching it means linking SPIRV-Cross directly, which is the closing act's work (2.2, 12.2) |
| **A per-space ORDINAL fallback for the index join** | Within a space, ordinal position IS the index, so falling back to it asserts that the emitted order matches declaration order for that kind, which is exactly the assumption that produced three incidents. It reproduces the incumbent's defect per space instead of across spaces. The honest fallback was the incumbent's arithmetic plus a detector, and 2.2b does not take it either: the id join reaches every argument (2.2a, 2.2b) |
| **Reproducing `ResourceBindingModel`, in either value** | It exists to manage a collision between vertex buffers and resource buffers in one index space, and `Improved`'s arithmetic assumes the CPU knows where the resource buffers landed, which is the assumption M-B1 removes. Pinning vertex streams at the top of the space removes the collision instead (8.3) |
| **Reproducing the `colorAttachments[0]` clear collapse** | A shipped renderer reaches it with a three-target framebuffer and carries a comment working around it incompletely, and the current behaviour reads two attachments nobody has written, which is the "undefined is not stable" case both prior designs legislate against. Kill switch for the A/B, deadline gate 1 (2.4) |
| **Calling the one-UBO constraint a convention on the strength of M-B1** | The table is read out of an emission this design does not control, and a join that holds is still not a readback, so that is a prediction stated as a fact about a mechanism that has cost four diagnostic sessions. Unchanged by 2.2b, which takes a join that DOES hold and says so explicitly: MM6 measures it and M-B4 keeps the invariant in force either way (2.3, 2.2b) |
| **Shipping a shader change on MM6's strength** | A pass authorises FILING the invariant's removal with its own gates on all three backends, and nothing more (M-B4) |
| **Reproducing the incumbent's identity-guard-free `SetPipelineCore`** | It clears the whole active-set array and sets the changed flag on every bind including a redundant one, costing a five-call state re-emit plus a full re-activation. One draft asserted the guard already existed. It does not (2.1, M-R8) |
| **Reproducing `EndCurrentRenderPass` without vertex-stream invalidation** | It is safe in the incumbent only because a second defect makes the vertex cache permanently cold. Porting the tracking without the invalidation ships a corruption no golden reaches (2.1, M-R4) |
| **One native call per resource per stage** | That is the #418 fan-out defect arriving on a second API, and Metal has array setters for all six of the calls the incumbent issues one at a time. The only reason not to reach for them is that the fork's bindings do not declare them, which is a fact about the fork (2.7, M-R6) |
| **Reproducing the ungated device-level `UpdateBuffer`** | A straightforward CPU-versus-GPU race into `Shared` memory a queued command buffer may be reading. The ring's completion gate closes it, and MM11 records that the fix cannot be measured (M-M7) |
| **Reproducing `IsRenderable`'s silent draw drop** | A whole frame of recorded work discarded with nothing logged and nothing counted. V-W4's orphan-target answer ports without modification (M-W5) |
| **Reproducing `MapCore`'s no-wait readback** | Correct today only because `GpuReadback` drains first, so the seam's guarantee rests on a caller convention. Getting it wrong returns a pointer to bytes the blit has not written, which reads as an intermittently wrong golden on a real device (M-C6) |
| **Reproducing the vsync feature-set equality test, in either form** | An equality test on an enum deprecated since macOS 10.15, whose failure is a vsync toggle that silently does nothing. Deriving the same conditional from `supportsFamily:` removes the deprecated read and keeps the fragility, and `displaySyncEnabled` is a macOS property on a macOS-only backend, so there is nothing to be conditional about (2.9, M-W2) |
| **Reproducing the viewport feature-set test** | A deprecated-enum read on the hot path to choose between two calls that do the same thing at a count the seam pins to 1 (M-A7) |
| **Deciding the frame-cap arm by assertion** | Both sites' own comments say the question is whether the backend's present throttles the CPU, and M-W2 plus `maximumDrawableCount` may change that answer. The Metal arm is the conservative default and gate 5 reads which arm is right (2.9, M-W3) |
| **Making `SlathRepro` a rollout gate** | It was deleted in `9.0.0` as a stale one-commit Metal bone-buffer repro whose fix had long shipped. A gate stated against a tool nobody can run is worse than no gate, because it reads as coverage. Gate 5 carries the defect class as an explicit checklist instead (2.10, M-RO6) |
| **`setVertexBytes` as the uniform path** | The seam hands the backend a buffer range rather than bytes, so reaching `setBytes` needs a CPU shadow plus a memcpy per bind per stage where the ring writes an integer. And the 4 KB cap is a content cliff the engine's shipped uniform windows already approach (8.4) |
| **Argument buffers** | No consumer: the hot path is offsets-only rebinds of ONE set, which cost one call each under M-R7. Every route changes the emission for every program, puts the 36 goldens and the byte-equality parity claim in play at once, and moves resources off the entry-point signature so M-B1's table would no longer be there to read. Trigger named, and it is the same trigger phase 3 named for descriptor indexing (8.4) |
| **`MTLHeap` as a suballocator** | Heap resources are hazard-UNTRACKED by default, so a heap costs the entire barrier subsystem this design deletes, in exchange for suballocation a workload that allocates at load time does not need. Linked to M-H1 rather than decided separately (2.6, 8.4) |
| **Untracked resources plus explicit `MTLFence` and `memoryBarrierWithScope`** | Metal has no synchronisation validator, so the hazard class would have no detector anywhere in the net, on the one leg whose real hardware really reorders. V-M1's precedent is that a decline conditional on an instrument must say which instrument, and here the instrument is absent rather than present (2.6, MM8) |
| **A barrier or layout tracker, and a deferred-disposal retire list** | Metal tracks hazards automatically for device-allocated resources, and a command buffer retains what it references until completion. #531 predicted both by name. Recorded as decisions so a reader does not conclude they were forgotten (10.2, M-H3) |
| **`commandBufferWithUnretainedReferences`** | It removes exactly the retain M-H3 depends on for safe mid-flight disposal, in exchange for a retain-release pair per referenced resource, and taking it would put back the retire list this design does not need (6.5) |
| **An engine-owned memory allocator (V-M1's shape)** | Metal has no memory-type enumeration and no suballocation surface. The whole of V-M1 through V-M4 has no analogue (9.1) |
| **A device-owned setup command buffer for texture CREATION (V-M10's shape)** | The incumbent issues no commands at texture creation and the goldens are green under that, so there is nothing to schedule. The setup buffer exists here only for device-level `UpdateTexture`, which does submit today (M-M9) |
| **Keeping the completion-block fence machinery** | A hand-built block literal, a `libSystem` symbol lookup, a lock plus a dictionary inside a driver callback, a second static AOT path and a `ManualResetEvent` per fence, all replaced by one `MTLSharedEvent` and a non-blocking property read (M-F1) |
| **Deleting the completion handler along with it** | M-G4 requires reading `status` and `error` at completion in every configuration, so the handler survives with reporting as its only job. Both drafts had half of this (M-F2) |
| **A device-derived uniform stride (the incumbent's 16 on macOS)** | It makes the ring's arithmetic a function of the machine, puts a device-shaped number under a golden-bearing path, and breaks the one number all three rings share, for a memory saving the fleet does not need. The device's minimum is read and ASSERTED instead (M-M3) |
| **Inventing a `MaxMsaaSampleCount` formula, or "fixing" the format-blindness** | Both prior phases had drafts that invented one and then asserted equality with the incumbent. Here the argument-ignoring shape is correct-by-API, because `supportsTextureSampleCount:` is Metal's only sample-count query and it takes no format, so a per-format read would be inventing a question the API cannot answer (2.1, M-C3) |
| **Changing the default `ResolveTexture(src, dst)` to preserve the MSAA source** | It would match D3D11 and Vulkan and cost bandwidth on an architecture where discarding is the right answer, for a source the engine re-clears next frame. Keep the default discard and document the divergence (M-C4). Mid-frame callers explicitly request `preserveSource: true` |
| **`storeAction = DontCare` for depth, and folding the MSAA resolve into the producing pass** | The first leaves contents undefined and undefined is not stable across runs. The second changes what the producing pass writes out and `scene3d_hdr_msaa` is a committed golden. And this phase is already spending one deliberate rendering change on the reference family (2.5) |
| **A second `MTLCommandQueue`, a transfer queue, or async compute** | Ordering anything between two queues needs cross-queue event signalling, for a renderer whose uploads are load-time and whose compute is one FFT chain already gated by rule 2. #534's argument, unchanged by the change of API, with the same named consumer (5) |
| **`MTLBinaryArchive` in v1** | A second, newer mechanism for the same win as the `.metallib` cache, with its own serialisation discipline and its own open questions, when the compile time is in the library (12.5) |
| **Shipping the embedded unaligned-buffer-copy compute shader** | No shipped `CopyBuffer` call site produces an unaligned offset, asserted device-free, so it would be a second embedded metallib and a second compute pipeline reproducing unreachable code. A named throw plus a filed follow-up is the honest shape (9.3) |
| **Adding an encoder-boundary counter to `GpuDeviceCounters`** | It is the number MM1 is really about and it is available device-free from the budget sink as a frozen marginal. Appending a member to a shipped seam struct for a number one backend can answer is the opposite of what phase 3 learned about naming a seam change (14) |
| **Adding `SetViewport` to the seam** | 48 `SetFramebuffer` sites and zero viewport sites, unchanged since phase 2 rejected it and phase 3 confirmed it. This is the last backend, so "when the seam is being revisited anyway" no longer has a scheduled occasion (7.3) |
| **Extracting the recorder, the emitter, the flush schedule, the dirty model or the ring's mechanism** | Three flushes with three arities and three invalidation rules that exist for three different reasons. Two backends agreeing on a dirty-state COUNT while disagreeing on why is the shape that produces an abstraction nobody can change. Five things ARE extracted and every refusal is written per candidate (2.8) |
| **Extracting anything BEFORE rollout gate 3** | Extracting while the backend is being written gives a golden failure two candidate causes, which is exactly what a guest golden family exists to prevent (M-P6) |
| **A new `KhaozEngine.Gpu.Backend` package for the extracted machinery** | Needs public API to serve consumers we all own, plus a catalog row, a package README and a third link in every chain. Phase 3 rejected it at two implementations and the argument is unchanged at three (2.8) |
| **Owning a `metal-native` golden family** | A guest verifies the incumbent's committed references on the same device, which is a second implementation checking the first. A family of its own would check nothing, and on THIS family it would also fork the fleet's cross-backend reference in two (M-I3) |
| **Removing the D3D11 holed-signature sinks, or the sample-order shader discipline** | Both are specific to legs that ship until the closing act, and a Metal seat is exactly where each looks pointless. Third and second time written down respectively (M-B5) |
| **Pinning a device name in CI** | Both Windows legs pin an adapter and both Linux legs pin a device because each guards AGAINST an accident. A hosted `macos-26` runner has one device and no accident available, so a pin could only produce false failures. The integrity hole is closed by pinning the image by number instead (5, M-G2) |
| **Flipping the headless default before gate 4** | It would silently reduce the incumbent's coverage during exactly the window when both legs must stay green. RO3's ruling for the third time (17) |
| **Retiring the Veldrid legs in this phase** | Three golden families lose their owning implementation, `CrossBackendGoldenTests` loses the second implementation it compares, and every capability parity test loses its reference. That is a release of its own, and folding it in would put it inside the soak that must isolate a backend swap (19) |

---

## 21. Follow-ups this design knowingly leaves open

Filed as issues when this spec lands, not discovered later.

- **MF1. COMPLETE, 2026-08-24, at `18.0.0`.** Specified as
  [VELDRID-REMOVAL-DESIGN-2026-08-22.md](VELDRID-REMOVAL-DESIGN-2026-08-22.md) and delivered as all eleven
  rows of [#683](https://github.com/APKiwiOrg/KhaozEngine/issues/683) in one release. Its section 7 carries the
  closing note. As written: the program's CLOSING ACT: retire all three Veldrid legs together, move the
  SPIR-V front end and both
  cross-compile back ends onto a direct SPIRV-Cross binding, drop `Veldrid` and `Veldrid.SPIRV` and the
  `Newtonsoft.Json` override and the CI `libvulkan` symlink step, and decide what the three golden families
  mean once each has one implementation behind it (19). Triggered by all three native backends passing gate 4.
  Subsumes phase 3's VF11 and phase 2's F8. Every clause of that landed, and MF2 landed with it as row 10.
- **MF2.** Own the MSL numbering by pinning it into the emission, which becomes possible the moment MF1's
  direct SPIRV-Cross binding exists and `add_msl_resource_binding` is reachable. M-B1's MSL parse and its
  SPIR-V decoration walk are both deleted and the table is authored rather than read (2.2). This is the seat
  #566 banked as "#462 in this phase", corrected for where the pin actually lives. **2.2b changes what this is
  worth**: with the id join binding correctly, this stops being the fix for a wrong binding and becomes a
  simplification that removes the one convention of somebody else's cross-compiler the backend depends on.
- **MF3.** The one-uniform-buffer-per-pipeline invariant's removal, IF MM6 passes. Its own work with its own
  gates on all three backends, never a side effect of this phase (M-B4, row 17). The terrain splat pass is the
  named consumer that folded a second UBO into the frame UBO to work around it. **MM6 passed at row 17, so this
  is FILED with the measurement in its body: https://github.com/APKiwiOrg/KhaozEngine/issues/604, triggered by
  the closing act rather than by this phase (2.3a).**
- **MF4.** `storeAction = DontCare` for depth, with the shadow atlas and the depth prepass named as consumers
  and a determinism argument owed. The tiler upside is larger here than the Vulkan equivalent (2.5).
- **MF5.** Fold the MSAA resolve into the producing pass's `storeAction = StoreAndMultisampleResolve`, removing
  the standalone resolve encoder. Gated on `scene3d_hdr_msaa` (2.5).
- **MF6.** `MTLStorageModePrivate` for load-time vertex, index and static structured buffers, with a blit at
  upload. Faster on a discrete Mac GPU, identical on Apple Silicon, and the fleet has no discrete Mac to
  measure it on (9.1, MM13).
- **MF7.** `StorageModeManaged` with `didModifyRange:` for discrete Intel Mac GPUs, triggered by a consumer
  report from one (9.1).
- **MF8.** Prefer a discrete GPU by default on a dual-GPU Mac, with its own change note, once the soak's A/B no
  longer needs one variable (5). Phase 3's VF3 with a different noun.
- **MF9.** The unaligned-`CopyBuffer` compute shim, triggered by a consumer reaching the named throw (9.3).
- **MF10.** Argument buffers, reopened by a consumer binding many distinct material sets per frame, which today
  means a texture-array atlas the splat terrain cannot express (8.4). Same trigger as phase 3's VF5, and they
  are reopened together because the same consumer reopens both.
- **MF11.** Untracked resources plus explicit `MTLFence`, reopened by a synchronisation-validation instrument
  existing, whether Apple's or a `MTLCaptureManager` trace-based one the fleet builds. Measure what automatic
  tracking costs in lost encoder overlap, and re-argue the heap decision in the same change if it is material
  (2.6, MM5, MM8).
- **MF12.** `MTLBinaryArchive` for compiled pipeline states, once the `.metallib` cache has a measurement
  showing where the remaining launch cost is (12.5).
- **MF13.** `preserveInvariance` on the MSL compile options, triggered by Z-fighting between the depth prepass
  and a later pass (12.4).
- **MF14.** Rebuild a windowed Metal repro harness, triggered by MM6 wanting a windowed half or by a
  windowed-only defect recurring. `SlathRepro` was deleted in `9.0.0` and both drafts assumed it was still
  there, which is itself the argument for filing this rather than leaving the gap implicit (2.10).
- **MF15.** #380's frame pacing on Metal, with `CAMetalLayer.maximumDrawableCount` and
  `allowsNextDrawableTimeout` as its levers and `AcquireWaitMs` as its instrument. This phase lands the
  instrument and moves no variable. **It also inherits gate 5's frame-cap disposition** (M-W3), because whether
  the software cap is still needed on the native backend is exactly the question #380 is about.
- **MF16.** Unify the `KE_D3D11_*`, `KE_VULKAN_*` and `KE_METAL_*` variable families into a `KE_GPU_*` core
  plus per-backend extras. Phase 3's VF2, whose "once three backends exist" trigger has now fired (19).
- **MF17.** Advance #461, the automatic-hazard seam capability, which now has three of three engine-owned
  backends able to answer yes and only the two Veldrid legs unable, with the FFT ocean still paying the drain
  (10.2). Phase 3's VF10 with the quorum it was waiting for.
- **MF18.** Record the observed hosted `macos-26` device facts (name, GPU family, minimum constant-buffer offset
  alignment, supported sample counts, reported MSL language version) in this document once the leg has run, so
  the next design resting on a device limit rests on a number somebody can read. Phase 3's VF12 with Metal
  nouns, and the same failure it exists to prevent.
- **MF19.** Record the Metal field baseline (frame time, encode times, drawable wait) on a Mac BEFORE gate 4's
  native session, because no published Metal field numbers exist anywhere (MM12).
- **MF20.** #538 (a tiler head wanting attachment lifetimes) is CLOSED by this phase rather than carried on the
  Metal side: Metal's render pass descriptor carries exactly the per-attachment load and store actions the
  issue says Vulkan's dynamic rendering does not, and Apple Silicon is a tile-based architecture, so the engine
  now has a shipped tiler backend that expresses them. The issue's Vulkan-side question (whether a Vulkan
  MOBILE head would want a render-pass path) is untouched and stays open on its own terms.
- **MF21.** #539 (Vulkan on macOS through MoltenVK) closes as not planned once this backend passes gate 4, with
  the reason its own body already states: Metal is the macOS story and MoltenVK would be a second, worse macOS
  path maintained beside the one the fleet actually built.
- **MF22.** #534 (a transfer queue and async compute) gains a Metal-side NOTE rather than a Metal-side issue:
  the argument is the same on both APIs and the consumer that would justify it is the same FFT ocean, so the
  Vulkan issue carries it and this design records that it was considered and declined for the same reasons (5).
- **MF23.** Row 11 surfaced two questions that belong to the SEAM rather than to this backend, and both are
  filed rather than answered here.
  [#598](https://github.com/APKiwiOrg/KhaozEngine/issues/598) records that
  `GpuRasterizerState.DepthClipEnabled` is read by the Direct3D 11 and Vulkan backends and by neither Metal one
  (`Veldrid.MTL` never reads it and derives `MTLDepthClipMode` from the depth TEST instead), so four shipped
  renderers ask for clamping and get clipping on macOS alone, invisibly, because goldens are baked per backend
  family. This row reproduces the incumbent deliberately, since the committed `metal` goldens were baked through
  it, and honouring the flag would need a rebake. (Resolved in 17.39.0 without a rebake: see the changelog.)
  [#599](https://github.com/APKiwiOrg/KhaozEngine/issues/599) records that a shader referencing no resources at
  all still reflects one EMPTY set, so a pipeline declaring no layouts against it is refused by 2.2b's shape
  check. No shipped program is in that shape (all 34 reference at least one resource), so nothing depends on it
  today, and the reflection is `SpirvCrossCompile`'s rather than this backend's.
