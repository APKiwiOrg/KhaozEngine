# KhaozEngine.Gpu.Vulkan

The engine's own native Vulkan backend for the [KhaozEngine.Gpu](../KhaozEngine.Gpu) seam. Since 18.0.0 it is
CARRIED by the `KhaozEngine.Game2D` and `KhaozEngine.Game3D` umbrellas, so a game on either of them has it
without adding anything, and a game that references `KhaozEngine.Gpu` on its own adds this package explicitly.

**"The incumbent" below always means the Veldrid Vulkan backend, deleted in 18.0.0.** It is cited throughout
in the past tense: what it did is what this backend was built to reproduce or to diverge from, and that
reasoning is what makes the code readable. Nothing selects it any more.

**A game runs the C++ backend in `khaoz_native`.** `KhaozEngineVulkan.Register()` seats it, and
[The C++ backend](#the-c-backend) and [Layering](#layering) say what it does. The status block and
the sections on the instance, the ring, the descriptors and the pipelines describe the managed provider, which
stays in this package as the control of the comparison suites. No public call registers it. Where the two
differ, the section says so.

> **Status: BUILT, CONTINUOUSLY EXERCISED, AND THE DEFAULT ON WINDOWS AND LINUX. Registration, probe, headless and
> windowed devices, the completion timeline, the memory allocator, the command list's lifecycle, the uniform
> ring, the resource factory, the descriptors, the bind flush, dynamic rendering, the shader path, the
> pipelines, the swapchain, the barrier tracker, the capability, counter and diagnostics reads, the draw,
> dispatch and transfer paths, and a blocking CI leg carrying both validation tiers. What remains is the
> rollout.**
> `KhaozEngineVulkan.Register()`
> is real, so is the machine-capability probe behind it, and since
> [#514](https://github.com/APKiwiOrg/KhaozEngine/issues/514) so is headless device creation:
> `GpuDeviceContext.CreateHeadless(GpuBackendKind.VulkanNative)` builds a real `VkDevice` and a graphics queue on
> the one refcounted process `VkInstance`, with its features enabled by name, its device-loss latch armed and
> `KE_VULKAN_VALIDATION` wired. Since [#515](https://github.com/APKiwiOrg/KhaozEngine/issues/515) that device
> also owns its ONE timeline semaphore, a real `IGpuFence` over it, the deferred-disposal retire list, and a
> `WaitForIdle` that is a counted `vkWaitSemaphores` rather than a device-wide wait and also collects retired
> resources without requiring `Present`. Since
> [#516](https://github.com/APKiwiOrg/KhaozEngine/issues/516) it owns the block suballocator used by its buffers
> and textures. And since
> [#517](https://github.com/APKiwiOrg/KhaozEngine/issues/517) it hands out real command lists with their own
> per-slot `VkCommandPool`s, and `Submit` is one `vkQueueSubmit` on the queue. Since
> [#518](https://github.com/APKiwiOrg/KhaozEngine/issues/518) it also owns the UNIFORM RING and the per-list
> staging arena, and both `UpdateBuffer` levels route through them. And since
> [#519](https://github.com/APKiwiOrg/KhaozEngine/issues/519) it has a REAL RESOURCE FACTORY: buffers, textures
> with every image view they will ever need already made and a canonical resting layout assigned, samplers with
> the wrap-addressed shared pair, staging textures backed by a `VkBuffer` with the incumbent's software
> subresource layout, `Map` and `Unmap` with the read drain, and a device-owned setup command buffer under its
> own short lock that means NO texture creation submits anything to the queue. And since
> [#520](https://github.com/APKiwiOrg/KhaozEngine/issues/520) it has DESCRIPTORS: content-deduplicated
> `VkDescriptorSetLayout`s and `VkPipelineLayout`s, pools sized from actual demand whose free path restores every
> counted type, and `CreateResourceLayout` and `CreateResourceSet` handing out one `VkDescriptorSet` allocated
> and written once at creation with the bind window as its range. And since
> [#521](https://github.com/APKiwiOrg/KhaozEngine/issues/521) all four resource-set binds are LIVE: they record
> into a two-state per-slot array and issue nothing, and the flush behind them emits one
> `vkCmdBindDescriptorSets` per contiguous run of dirty slots with a positional `pDynamicOffsets` composed over
> every dynamic descriptor in the run. The pipeline-layout compatibility prefix and both of decision V-R7's guards
> landed with it, ahead of the pipeline row that calls them. And since
> [#522](https://github.com/APKiwiOrg/KhaozEngine/issues/522) it has FRAMEBUFFERS and DYNAMIC RENDERING:
> `CreateFramebuffer` makes no driver object at all (there is no `VkRenderPass` and no `VkFramebuffer` anywhere
> in the backend, so no cache for either and no invalidation on resize), `vkCmdBeginRendering` is deferred to the
> first draw so a clear folds into `loadOp = CLEAR` instead of costing a call, a pass that collected clears and
> saw no draw is still flushed through a begin and end pair, and the viewport a framebuffer CHANGE emits carries
> NEGATIVE height so the engine's clip space matches Direct3D's. And since
> [#526](https://github.com/APKiwiOrg/KhaozEngine/issues/526) it has a shader path through `vkCreateShaderModule`.
> Today it consumes the bundle's SPIR-V bytes and shares modules by hash. And since
> [#523](https://github.com/APKiwiOrg/KhaozEngine/issues/523) it has PIPELINES, which closes the resource
> factory's refusal list entirely: graphics and compute pipelines built with no `VkRenderPass` at all (the
> target's formats ride a `VkPipelineRenderingCreateInfo` off the seam's own `GpuOutputDescription`, and its
> sample count the multisample state), vertex input taken from the caller's layouts with no reflection read off
> the module,
> dynamic state held to exactly viewport and scissor, and a `VkPipelineCache` persisted to disk whose header is
> validated before the driver ever sees it. And since
> [#527](https://github.com/APKiwiOrg/KhaozEngine/issues/527) `GpuDeviceContext.CreateForWindow` reaches a real
> WINDOWED device: a platform surface chosen from `GpuWindowKind`, candidates filtered on whether their graphics
> family can present to it, `VK_KHR_swapchain` on the device, and a swapchain the boundary acquires from, resizes,
> recreates and presents. And since
> [#524](https://github.com/APKiwiOrg/KhaozEngine/issues/524) it has its BARRIER AND LAYOUT TRACKER: every
> transition is a `vkCmdPipelineBarrier2` whose masks are answered per LAYOUT rather than per layout PAIR,
> tracking is per subresource range and LIST-LOCAL against the resting layout each texture was created with,
> every attachment is transitioned as one batched barrier immediately before `vkCmdBeginRendering`, `End`
> restores everything the recording touched, and a transition out of `UNDEFINED` is refused everywhere except
> the two sites permitted to discard. And since
> [#528](https://github.com/APKiwiOrg/KhaozEngine/issues/528) its CAPABILITY READ is a device-free type that was
> held against the incumbent's answers with ZERO permitted differences, its `GpuDeviceCounters` fill is checked as
> nine readings rather than an absence, and both `GpuDeviceDiagnostics` fields are asserted all the way into the
> telemetry session header. And since
> [#525](https://github.com/APKiwiOrg/KhaozEngine/issues/525) IT DRAWS: the vertex and index binds, both `Draw`
> overloads, `DrawIndexed`, `Dispatch`, both texture copies, the buffer copy, `GenerateMipmaps` and
> `ResolveTexture` are all live, so `IGpuCommandList` has no refusing member left. The full supported MSAA mask is
> read from the device, and a windowed run presents a frame the backend
> really rendered. The
> backend IS nameable: `GpuBackendKind.VulkanNative` and the `vulkan-native` / `vk-native` tokens
> landed with [#513](https://github.com/APKiwiOrg/KhaozEngine/issues/513). And since
> [#529](https://github.com/APKiwiOrg/KhaozEngine/issues/529) it has a BLOCKING CI LEG, which is what turns all
> of the above from a claim into a continuous exercise: the `vulkan-native` leg verifies the committed
> `vulkan-native` goldens on lavapipe, with `KE_VULKAN_REQUIRED=1` so a row that needs a native device
> cannot go quietly dormant, and both tiers of the validation gate ride it, `strict` on the scheduled full suite
> and `sync` on a separate golden-and-compute job.
> **THE DEFAULT ON WINDOWS AND LINUX.** The OS probe answers `GpuBackendKind.VulkanNative` there, so a game that
> references this package and calls `Register()` gets it without naming anything. On Windows nothing falls back
> to Direct3D 11: a machine that cannot run this backend refuses with a [reason](#refusals), and
> `KE_GRAPHICS_BACKEND=d3d11-native` is the way back. Since 18.0.0 the package is CARRIED
> by the `KhaozEngine.Game2D` and `KhaozEngine.Game3D` umbrellas rather than being opt-in, and `AppWindow` plus
> both snapshot hosts call `GpuBackends.RegisterResolvedIfUnregistered()`, so a repinned game needs no
> new call of its own. A game that references `KhaozEngine.Gpu` outside the umbrellas still calls
> `KhaozEngineVulkan.Register()` itself. `GpuBackendKind.Vulkan` is a RETIRED token: an environment variable or
> a stored user preference naming it is redirected onto `VulkanNative` with a WARN, reported as
> `GpuBackendSource.FallbackAfterFailure`, and naming it in code throws `GpuBackendRetiredException`.
>
> Two of the five rollout gates are still open and still carry an instrument: gate 3's `sync` validation job and
> gate 5's human windowed pass, which no CI leg can stand in for. The flip did not close them.

## The C++ backend

The C++ backend's application comparison runs on the Silk.NET GLFW host and on the engine's SDL host, on X11,
Wayland and Win32. The [hosted profile table](../docs/CROSS-PLATFORM.md#vulkan-window-system-qualification) records the driver
pairs that require matched `AppWindow` receipts. Public registration selects the C++ backend shipped in
`KhaozEngine.Native`. The
[Gate 3 receipt](../docs/CROSS-PLATFORM.md#gate-3-receipt) binds the Windows packed golden,
Showcase and presentation results to those package bytes.

Draws and dispatches ignore slots whose pipeline set layout has no bindings. An empty slot splits
the descriptor bind run and keeps its recorded set for a later pipeline that needs it.

Creation runs on the thread that owns the window, and present, resize and close run on the thread that
created the device. `AppWindow` uses one thread for all of them. With vsync on, a late frame is shown at once
where the driver offers `FIFO_RELAXED`, which can tear. With vsync off the backend takes mailbox, then
immediate. In borderless fullscreen the driver may take the display exclusively.

The host creates, pumps and destroys the OS window on the owner thread. Vulkan borrows the HWND and its
actual HINSTANCE, the Xlib display and XID, or the Wayland display and surface. The owner keeps the pair
live through partial initialization, swapchain recreation, matching presentation completion and final
GPU close. The lease supplies instance extensions and creates the surface with the instance's
`vkGetInstanceProcAddr` and allocator. GPU owns the returned surface, using the paired destroy operation
where the host supplies one. A callback or UI operation runs on the owner thread outside device, queue and
registry gates. Drawable availability is distinct from pixel dimensions. A hidden Wayland window stays
unavailable until shown so construction can return before the first configure.

The Silk comparison witnesses positive framebuffer publication on show, presentable generations across resize,
restore and VSync changes, Win32 iconification and restore, and final GPU close with the borrowed host still live.
The SDL comparison witnesses the same on a leased window, the generations each step costs, a close that starts with
unfinished GPU work after a queued present, and a second window in the same process. A close under a present that is
still held is proven by the native test `WindowFrameCloseRetainsTheWindowWhenPresentDrainIsInconclusive`.
The M4 lease publishes a new sequence on restore, expose and pixel size changes, including same-size restore.
An `AppWindow` on the SDL host passes its platform window token, and the C++ backend leases that window through
the platform registry instead of borrowing its handles. A resize or a restore from minimized takes one presentation
generation, and so does each pump that delivers an expose. An idle window takes none. The platform refuses to
destroy a leased window, so `SDL_Quit` cannot run before the last lease returns. If GPU close stays
inconclusive for the time `AppWindow.Dispose` repeats it, the window and GPU context stay alive and the Vulkan
close result propagates. On a driver without KHR or EXT swapchain maintenance the C++ backend opens on the
[present queue idle fallback](../native/README.md#gpu-domain) and logs the managed provider's warning. See [retrying window disposal](../KhaozEngine.Windowing/README.md#retrying-window-disposal).

## The spec

Everything this package will become is specified in
[docs/design/VULKAN-NATIVE-BACKEND-DESIGN-2026-08-05.md](../docs/design/VULKAN-NATIVE-BACKEND-DESIGN-2026-08-05.md),
phase 3 of the staged native GPU backend program
([#420](https://github.com/APKiwiOrg/KhaozEngine/issues/420)), following the shipped phase 2
([KhaozEngine.Gpu.D3D11](../KhaozEngine.Gpu.D3D11)). Section 18 is the nineteen-row work breakdown each
implementation issue comes from, section 2 carries the eight contested decisions with their arguments and
rulings, and section 16 is the honesty ledger of what nobody can currently measure. Read the design before
adding anything here: several of the shapes below look like oversights and are decisions.

## Registering it, and the one machine question it can answer

```csharp
using KhaozEngine.Gpu.Vulkan;

KhaozEngineVulkan.Register();   // once, at startup, on every OS
```

That is the package's registration surface. Structured refusal enums and exceptions also expose engine-only
reasons and diagnostic values. The pin test in `KhaozEngine.Render.Tests` holds registration to one
member. Everything else (the provider, the probe, the requirement check, the binding spike) is internal, because
the seam speaks engine types in both directions and a `Silk.NET.Vulkan` type on a public signature would make a
consumer that merely reads it compile against the Vulkan binding.

Registering is a fact about your app's WIRING and says nothing about the hardware. Whether the machine can run
the backend is the separate question `GpuBackendSelector.IsBackendSupported` answers, through this package's own
functional probe. The C++ backend answers by opening a headless device and closing it, so ask before the frame
loop starts. The managed provider reads the same requirements off a Vulkan loader, a throwaway instance at the
1.3 floor, then every physical device read against section 5.2's four hard requirements (apiVersion at or above 1.3, `dynamicRendering`,
`synchronization2`, `timelineSemaphore`) and section 4.1's three further reads (a host-visible `HOST_COHERENT`
memory type, `maxDescriptorSetUniformBuffersDynamic` at or above what the shipped pipeline layouts spend, and,
on the windowed path, a graphics family that presents). The instance is destroyed before the answer comes back,
on every path, which is why the decision is taken over a copied snapshot rather than over live handles.

The probe NEVER throws. A machine with no loader, no ICD or a pre-1.3 driver answers false, because "we could
not even ask" and "no" are the same answer to a settings screen and to the fallback that consume it. On the
macOS developer machines this is written on there is no Vulkan loader at all, so the first read answers and the
rest is never reached.

**Three machine states, not two, and creation asks about them before it creates anything.** A machine with no
loader is one state and a machine with a loader and a driver is another, and between them sits a machine with a
**loader and no ICD**: the ordinary state of a bare CI image and of most servers. There the loader resolves and
answers `vkEnumerateInstanceVersion` out of its own version, and the first call that can know there is nothing
behind it is `vkCreateInstance`, which fails `VK_ERROR_INCOMPATIBLE_DRIVER`. The probe reports that as the
machine fact it is, with the same sentence it gives an instance that creates and then enumerates zero devices,
and it names the fix (`mesa-vulkan-drivers` on Debian and Ubuntu, which brings lavapipe). The C++ backend opens
the device directly and tells the same states apart by its [refusals](#refusals). The managed `CreateHeadless`
consults the probe FIRST, so all three states behave: no loader and no driver both refuse with a
`NotSupportedException` about the MACHINE, and a loader with a driver gets a real device. A creation-time
`InvalidOperationException` is therefore what it says it is, a failure on a machine whose probe really did
answer yes.

Keeping those two questions apart is decision V-I4, and here it bites harder than it did on Direct3D 11. A
request that fails on a machine falls back to whatever `GpuBackendSelector.ProbeOS` answers for the platform
and reports `FallbackAfterFailure`, which in a log line looks a great deal like a forgotten registration, and
there is nothing to fall back to when the request already IS that default. `GpuBackendSelector.IncumbentFor`
and the incumbent Vulkan backend it mapped to were both deleted in 18.0.0, so there is exactly one live Vulkan
kind and one default per platform.

A forgotten REGISTRATION throws `GpuBackendProviderMissingException` rather than falling back, whoever asked,
with one exception: a PLAYER'S STORED CHOICE (`GpuBackendSelection.CameFromStoredPreference`) falls back and
reports `FallbackAfterFailure`, because a settings file outlives the build that wrote it and refusing the boot
would leave the setting unreachable. A DEFAULT with no provider throws like any other wiring gap, which is the
17.40.0 behaviour reversed: `GpuBackendSource.DefaultProviderMissing` is retired with the incumbent fallback it
reported and has no producer. In practice nothing meets it, since the `Game2D` and `Game3D` umbrellas carry
this package and `AppWindow` plus both snapshot hosts register at boot. Telling a wiring gap apart from an
incapable machine is what the whole soak measurement rests on, and NAMING the backend is what keeps them
apart.

## Naming it

`GpuBackendKind.VulkanNative` is the kind this package registers under, and two `KE_GRAPHICS_BACKEND` tokens
reach it:

```
KE_GRAPHICS_BACKEND=vulkan-native   # or the shorter vk-native
```

The whole token is matched, so a typo'd suffix is an unrecognized override with its own loud diagnostic rather
than a silent run on another backend under the new name. **`vulkan` used to mean Veldrid's Vulkan, and from the
17.40.0 flip it was the OPT-OUT rather than the default**: it was the kill switch every structural decision in
the design leaned on, so an A/B between the two implementations was one environment variable away. That lasted
one release. The removal program ([#683](https://github.com/APKiwiOrg/KhaozEngine/issues/683)) deleted the
Veldrid implementations in 18.0.0, and `vulkan` is a RETIRED token now: `GpuBackendSelector.IsRetired` names
it, `NativeReplacementFor` maps it onto `VulkanNative`, and an environment variable or a stored user preference
naming it is redirected there with a WARN rather than parsing to a member with nothing behind it.

Naming the backend today reaches a real device on both paths, headless and windowed, on any machine whose probe
answers yes. A machine whose probe answers no arrives through the reported fallback rather than as a crash: the
creation path catches, WARNs with the message and boots on whatever `GpuBackendSelector.ProbeOS` answers for
the machine, reporting `GpuBackendSource.FallbackAfterFailure`. Since 17.40.0 the Linux default IS
`GpuBackendKind.VulkanNative`, so naming it is no longer how most sessions reach it, and
`GpuBackendSelector.SupportedBackends()` offers the native kind to a player wherever this package is
registered, with no incumbent row left beside it since 18.0.0.

`VulkanNative` OWNS the committed `vulkan-native` golden family from `17.41.0`. It was a GUEST in the
incumbent's `vulkan` family until then (decision V-I3), held to the incumbent's already-committed reference
grids, unmodified, on the same rasterizer at the same tolerance, with `KE_UPDATE_GOLDENS` refused on it. Row 2
of the Veldrid removal ([#683](https://github.com/APKiwiOrg/KhaozEngine/issues/683)) promoted it, because the
incumbent that owned `vulkan` was deleted and a family whose owner is gone is a set of references nothing
may ever re-bake. The new family was seeded as a byte-identical COPY of `vulkan` rather than baked, so the
guest-era agreement between the two implementations survives as committed bytes, and `KE_UPDATE_GOLDENS` writes
`vulkan-native` and nothing else.

**The `vulkan-native` CI leg is where that family is verified, and it is blocking from its first run**
([#529](https://github.com/APKiwiOrg/KhaozEngine/issues/529)). It runs the golden subset on every push and the
serialized full suite on the weekly schedule and on a dispatch, on lavapipe, with `KE_VULKAN_DEVICE=llvmpipe`
pinned at the device level as the belt to the loader-level ICD pin. Two of its settings are its own rather than
the Direct3D 11 leg's. `KE_VULKAN_REQUIRED=1`, because a row that needs a real native device goes DORMANT when
the probe refuses the machine, and a dormant row is not a skip: on the one leg built to run those rows a loader
regression would empty them into passes that assert nothing, which the zero-skipped rollout criterion cannot
see. And `KE_VULKAN_VALIDATION=strict` on the full suite, with a second job running the golden subset plus the
compute suite under `sync`. That layer is an INSTALL rather than a knob, and before this leg no validation layer
was present on any leg in this repo at all.

**The two tiers fail in two different places, and only the first one fails in the engine.** On `strict` the pump
latches an error-severity message and throws at the next controlled point, so the leg reds by itself. On `sync`
it does not: the rungs are ordered by cost rather than by containment, and `sync` deliberately reports every
hazard and carries on instead of stopping at the first, which is what makes one run's log a complete triage
artifact. So the `sync` JOB gates instead, scanning the suite log it tees for error-severity validation lines
and failing on any, with the log still uploaded on `always()` so the evidence outlives the red. That keeps
engine-side latching strict-only by design while leaving the tier something that can actually go red, which
matters because rollout gate 3 and the VMA decline above are both read off that job being green.

Code that cares about the API rather than the implementation asks `kind.IsVulkan()`, true for both members.
The enum is append-only, so the retired `GpuBackendKind.Vulkan` member is still there, but nothing selects it
any more, and plain equality against it asks about a retired token rather than about a live backend.

## The instance, the device and the queue

**One `VkInstance` for the process, refcounted.** The first device creates it, the last one destroys it, and
every device in between shares it. Instance creation requires the loader to report at least Vulkan 1.3 before
requesting 1.3 in `VkApplicationInfo.apiVersion`. The instance extension list is the whole list: nothing at all on the headless path,
which is why the golden suite runs on a machine with no display server, plus `VK_EXT_debug_utils` under the
validation knob. The support probe is deliberately NOT a holder: it creates and destroys its own throwaway
instance, because it has to answer before any device exists.

Why one instance is more than tidiness, stated as the hypothesis it is: concurrent device creation once raced
the Vulkan loader on lavapipe and was fixed by serialising creation process-wide. The racing operation was
`vkCreateInstance` and the ICD enumeration under it, so with one refcounted instance the golden suite's repeated
device creation stops touching that path after the first device. Bet MV7 tests that on the CI leg, and the
process-wide creation gate stays on regardless, so the bet costs nothing if it loses.

**One shared entry point table per instance.** The engine supplies the Silk binding's resolver. It checks
the loader's native exports first. Global queries use `vkGetInstanceProcAddr` with a null instance.
Unexported dispatchable commands resolve through `vkGetInstanceProcAddr` with the live instance, so each
pointer dispatches on the handle passed to it. Device creation leaves the shared table unbound to a device.
Swapchain and executable-diagnostics extension bindings resolve through their owning live device and are
limited to its lifetime. The support probe uses its own binding and instance. It releases both on exit,
and a refused instance creation releases its binding before the refusal reaches the caller.

**One graphics queue.** No transfer queue and no async compute. The graphics family must also present on the
windowed path, and a device whose graphics family cannot present is refused with a named reason and routed
through the reported fallback.

**Features are enabled by name.** `dynamicRendering`, `synchronization2` and `timelineSemaphore` are REQUIRED,
and a device missing one throws `VulkanFeatureException` with
`VulkanFeatureRefusal.RequiredFeatureMissing`, `FeatureName` and `DeviceName`.
`samplerAnisotropy`, `fillModeNonSolid`, `depthClamp` and `independentBlend` are enabled when the device offers
them and degrade quietly when it does not. `geometryShader`, `tessellationShader`, `multiViewport`,
`drawIndirectFirstInstance` and `shaderFloat64` are READ for capability reporting and never enabled, because
nothing in this engine uses them.

**A device loss reports why, at the site that noticed.** Every `VkResult` is checked in EVERY configuration,
which is the one thing this backend could not inherit: the incumbent's `CheckResult` was
`[Conditional("DEBUG")]`, so a latch built on its shape would never have fired in a Release build. On
`VK_ERROR_DEVICE_LOST`, the liveness token stops operational work and the result and call site appear in the
session log and the telemetry header's `deviceLossReason`. The managed windowed device keeps native ownership
through terminal teardown and releases its children after the close drain.

The C++ backend writes the same line and the same reason. The library keeps the first call that reported the
loss, so a map, a drain or a compiler read that comes later names that call and not itself. Its submit call is `vkQueueSubmit2`. Submits,
uploads, recording, waits, presents and releases on the lost device do nothing and throw nothing. On either
provider a creation that needs the driver throws an `InvalidOperationException`, and a fence or a framebuffer is
still created. The managed provider also still returns a shader or a layout that its cache holds.

## Optional compiler and memory diagnostics

Set `KE_VULKAN_PIPELINE_DIAGNOSTICS=1` before creating the Vulkan device to request a separate compiler
diagnostic configuration. It enumerates `VK_KHR_pipeline_executable_properties` and queries the
`pipelineExecutableInfo` feature on the selected physical device. When both are supported, it enables
them and creates every graphics and compute pipeline with `VK_PIPELINE_CREATE_CAPTURE_STATISTICS_BIT_KHR`.
Without this explicit request, the device enables neither the extension nor the feature and sets no
pipeline capture flags. Use that production configuration for timing. The
[GPU settings contract](../KhaozEngine.Gpu/README.md#optional-compiler-and-memory-diagnostics) owns
instance-scoped production/replay configuration. Explicit settings avoid environment changes and
retain the selected native adapter and code-generation choices across replay.

Read a particular pipeline outside timing blocks through the optional seam, including compute pipelines
created for equipment coverage:

```csharp
if (pipeline is IGpuPipelineDiagnostics diagnostics)
{
    GpuPipelineCompilerReport report = diagnostics.ReadCompilerReport();
    foreach (GpuPipelineExecutableReport executable in report.Executables)
        foreach (GpuPipelineStatistic statistic in executable.Statistics)
        {
            // Retain Name, Description and the typed Metric without converting UInt64 to double.
        }
}
```

Reports identify the source, actual SPIR-V artifacts, entry points, resolved compute local size, resource
layout, graphics state, compiler options and diagnostic configuration. Pipeline hashes exclude native
handles. SPIR-V entry points are `main` and the backend supplies no specialization constants. Graphics
source and artifact aggregates use `khaozengine.pipeline-stage-set/1` over ordered vertex and fragment stage identities. Each member retains the digest of the bundled SPIR-V. The configuration
digest includes capture flags, the requested validation mode, the enabled instance layers and the enabled
validation features. A missing validation layer produces a different identity for the same request.
Disposed pipelines refuse native queries.

Executable and statistic queries initialize every output structure and repeat the two-call protocol on
`VK_INCOMPLETE`. Collection allows four attempts per enumeration, at most 64 executables and 256 statistics
per executable. Counts above those fixed capacities, native errors and exhausted enumeration produce
invalid reports, never truncated available evidence. The optional budgeted route checks native counts
before output allocation/fill and text before conversion, including changed counts on all four attempts.
It also enforces the caller-admitted total statistics limit, at most 16,384. The renderer derives that
limit from actual retained bytes. It never assumes the hard native ceilings fit every remaining budget.
The returned request/count/completion/refusal evidence preserves partial rows and actual failures.
A genuine absent extension can be complete Unsupported. Supported capture omitted by configuration is Invalid.

Raw vendor names, descriptions and Boolean, Int64, UInt64 or finite Float64 values are preserved with
`vendor-defined` units. No vendor name is guessed to mean physical registers or spill bytes. Compiler
occupancy estimates do not supply achieved runtime occupancy. Those normalized fields remain unavailable
until a documented mapping or runtime source exists. See the [Khronos query requirements](https://docs.vulkan.org/refpages/latest/refpages/source/vkGetPipelineExecutableStatisticsKHR.html).
No internal representations or profiler installation are requested.

The device also implements `IGpuResourceMemoryDiagnostics`. `ReadMemorySnapshot()` reports requested live
buffer bytes and texture texel payload, including mips, expanded cubemap faces, array layers and samples.
Native image payload uses checked 64-bit arithmetic. The 32-bit mapping ceiling applies only to staging.
Staging buffers and uniform rings report retained capacity separately, with overlap identified in the
source. Logical payload stays counted until native resource retirement. `WaitForIdle` releases earlier disposed
payload even when the caller never presents, and also frees dedicated or excess pool chunks retired by those
destroys. Each pool still keeps its last chunk for reuse. Peak payload and resource count
exclude backing heaps. Committed bytes count each `vkAllocateMemory` result once, including retained empty
pool chunks and chunks awaiting retirement, until native release. `LiveAllocationCount` is the number of
those results, which the driver caps with `maxMemoryAllocationCount`. Driver-owned allocations are outside
both. Do not add logical payload and committed bytes.

The C++ backend reports the same fields through one library read. Its payload leaves the count when the library
frees the resource, after the last submission that uses it. Its committed bytes and its allocation count are the
blocks of its Vulkan Memory Allocator, which keeps an empty block for reuse.

History and scratch categories, native residency, `VK_EXT_memory_budget` and unified-memory classification
remain explicitly unavailable. Allocation requirements and heap capacity do not stand in for payload,
residency or budget. A disposed or lost device returns invalid supported-memory fields. Native extension
and vendor-statistic availability on a hosted driver still needs a separately authorized pilot.

## One timeline, and why one is enough

**The device owns ONE `VkSemaphore` of type TIMELINE, created at 0.** Every submission takes its next value,
every `IGpuFence` holds a target on it, and `WaitForIdle` waits for the last value handed out. There is no
`VkFence` anywhere in this backend, and there is no second submit signalling an internal tracking fence.

**That is a correctness argument, not a tidiness one.** The seam promises that a fence handed to a submission
made after some earlier work signals only once the queue has drained through it. With per-submit fences that is
a convention, because fence B signalling says nothing about submission A. With one monotonic timeline it is a
theorem: a timeline semaphore's signal operations must strictly increase, and a queue's signal operations on one
semaphore execute in submission order, so the counter reaching 6 requires the signal at 5 to have happened,
which requires submission 5's commands to have completed. Polling a later fence therefore transitively covers
every earlier submission, which is what `GpuRetireQueue` relies on.

**A fence poll never waits and never takes a lock.** `IGpuFence.Signaled` is one `vkGetSemaphoreCounterValue`
compared against the fence's target, and `Reset` unarms it for a later submit. After the device is destroyed
every fence reads SIGNALLED, because a dead device has no outstanding work and answering otherwise strands a
retire queue on a batch it can never free.

**`WaitForIdle` is `vkWaitSemaphores` on the last submitted value, with no timeout, counted into `DrainCount`
and `DrainMs`.** Not `vkQueueWaitIdle`: a semaphore wait holds no queue lock, so a drain on one thread does not
block a submit on another, and it names a value, which is what gives a drain a number. A drain that found the
GPU already caught up is not counted, because the seam's own counter documents that it should not be.

**Disposal is DEFERRED behind the timeline.** Disposing a resource records the device's current timeline value
and holds the native destroy until the counter passes it. `Present` collects completed retirements on both
windowed and headless devices. `WaitForIdle` also destroys every resource retired before the call, including
when there was no submission or the GPU was already caught up. It snapshots the allocation high-water under
the short submit lock after flushing setup work, releases that lock before waiting, then drains through the
snapshot twice. The second pass frees chunks retired by resource destruction. Failed-submit gaps cannot strand
these entries, and resources retired against newer unfinished submissions remain held. A lost device skips
native destruction. Teardown releases the remaining entries after waiting for the device. That
makes "mid-life resource disposal racing queued async work" structurally impossible on this backend rather than merely
conventionally avoided. The engine's own `WaitForIdle` calls stay where they are, because they are the seam's
contract.

Submission and fence polling do not collect retirements. Retire values can arrive out of order, so collection
scans the list and cannot be added to those paths as a constant-cost head comparison. A render-to-texture or
headless loop that replaces resources must periodically call `WaitForIdle` or `Present` to reclaim them.

## GPU timestamp query pools

`Submit(commands, ReadOnlySpan<IGpuFence> completions)` submits the list once and signals every validated
same-device fence at one completion point. Null, duplicate, disposed, foreign or still-armed fences are
refused. Keep each fence alive and unreset until its associated consumers release it. The shared host owner
combines retained diagnostic and caller-owned capture fences through this overload.

`SupportsTimestamps` requires the selected graphics queue family's `timestampValidBits` to be nonzero and
`limits.timestampPeriod` to be finite and positive. There is no software timestamp fallback. Each wrapper
owns one fixed `VK_QUERY_TYPE_TIMESTAMP` pool and preallocated private scratch, including the native
interleaved value and availability pairs. Create a fixed caller-owned ring and skip collection when full.

`BeginTimestamps` ends rendering through `EndRenderingBeforeIllegalCommand` and records
`vkCmdResetQueryPool` on the requested range before any writes. Each `WriteTimestamp` ends rendering
through the same schedule and records `vkCmdWriteTimestamp2` with `ALL_COMMANDS`. `EndTimestamps` only
closes the batch. No timestamp command submits, and resolve never drains, flushes or waits.

Vulkan lists implement `IGpuCommandListTimestampEnd`. After writing all earlier indices, arm the current
recording's batch with `FinishTimestampsOnEnd(pool, count - 1)`. Arming validates device, list, recording,
batch count and written indices before storing a tail. Only one tail can be armed, and manual write or
end for that pool is then refused. End closes rendering, flushes pending clears and restores resting
layouts. The shared command-pool ring then releases memory for reuse, writes the final timestamp, ends
the batch and seals the native buffer, in that order. Setup batches and ordinary lists keep the same
release-and-seal path. The tail adds no submit, flush, wait or per-frame allocation.

A failure anywhere in End abandons the recording and propagates the original exception. The list is no
longer recording and has no sealed record, so Submit and a retry End are refused. Begin starts a fresh
recording on the next ring slot. The abandoned buffer receives no further commands until Advance resets
its pool on wrap. Staged buffer uploads require an open recording. Setup batches follow the same rule
when their shared release-and-seal path fails, and the next append opens the next ring slot.

End clears tail ownership on success or failure. Begin and disposal also clear it without resetting the
timestamp pool. Failed or abandoned Recording or Pending pools stay quarantined by their caller through teardown.
A known lost device skips the tail, as it skips the release barrier, and retains the existing native-end
loss handling. Device loss during a timestamp call can throw through the existing pool validation. No lost
device recording supplies valid timing. Completed-frame proof requires this optional interface.

Resolve polls the supplied same-device completion fence first, then makes one `vkGetQueryPoolResults`
call with exactly `64_BIT | WITH_AVAILABILITY` (flags 5), stride 16 bytes, with no `WAIT` or `PARTIAL`.
Every availability word must be nonzero before normalization through `GpuTimestampResults.TryNormalize`.
Pending and Invalid preserve caller ticks and return period zero. Ready and Invalid are cached until the
next begin. Differences are masked to the probed valid bits and accumulated with overflow checking.
Each adjacent interval must be shorter than `2^timestampValidBits * timestampPeriod` nanoseconds.
Multiple wraps in one interval cannot be detected or reconstructed.

Result-returning calls check the existing device-loss latch before their ordinary error check. Reset and
write commands return void, refuse a dead device and use the existing validation pump. Disposal queues
one terminal destroy through the resource owner's timeline retirement and skips native destruction on a
dead device. `VulkanTimestampTests` drives the adapter through stub entry points without a device.
`ComputeTimestampGpuTests` logs the branch and probed bits and period on native Vulkan.

## The memory allocator, and the condition attached to declining VMA

**An engine-owned block suballocator.** Chunks of 64 MiB, one `vkAllocateMemory` each, pooled by
`(memoryTypeIndex, linear|optimal)`. First-fit over a sorted free list with alignment correction, split on
allocate, merge with both neighbours on free, one short lock around allocate and free because allocation is not
on the hot path. A request at or above 16 MiB, or one the driver says it prefers or requires a dedicated
allocation for, gets its own `vkAllocateMemory` outside the pools.

**Linear and optimal never share a chunk, and that is the whole `bufferImageGranularity` implementation.**
Buffers and optimal-tiling images may not share a granularity page. The incumbent rounded every non-dedicated
request up to a multiple of that granularity and shared chunks, which was correct and wasteful, and its rounding
added a granule even when the size was already aligned. Separating the pools by tiling makes the constraint
structural, so there is no granularity arithmetic anywhere in this package and none to get wrong.

**Host-visible chunks are `vkMapMemory`'d once at creation and never unmapped.** Every host-visible allocation
therefore has a stable pointer for its chunk's life, with no map call on any path. This is the thing Direct3D 11
could not do and had to emulate with a record-phase map, and it is what makes the uniform ring
([#518](https://github.com/APKiwiOrg/KhaozEngine/issues/518)) strictly simpler here while running the same
policy. Anyone porting the D3D11 ring's map-and-unmap dance across is porting a workaround for a restriction
Vulkan does not have, and the native seam has no unmap member so the alternative is not expressible.

**Coherent memory is preferred everywhere and cached is preferred for readback.** The incumbent had no
`vkFlushMappedMemoryRanges` and no `vkInvalidateMappedMemoryRanges` anywhere and rested entirely on a
`HOST_COHERENT` type existing. Here both are real: a coherent chunk skips them entirely, and a cached
non-coherent chunk, which is what readback staging deliberately prefers, emits them with the range widened to
`nonCoherentAtomSize`. Widening is why every suballocation in such a chunk is also aligned and sized to that
atom: a widened invalidate that reached a neighbour would discard the host's cached view of writes that
neighbour has not flushed.

**The uniform ring is the one place coherence is a requirement rather than a preference.** It asks for a
host-visible `HOST_COHERENT` type and nothing else, with no fallback rung, and `IsSupported()` already answers
false on a device reporting none. The spec requires such a type to exist, so this fails loudly on a device that
cannot happen rather than gating one that can.

**A chunk's memory goes back behind the timeline.** When the last allocation in a chunk is freed the chunk is
retired rather than destroyed, and its `vkFreeMemory` runs only once the completion timeline has passed the
value recorded at that moment, or an idle wait proves that allocation high-water safe. A pool keeps its last
chunk, so a load-unload cycle does not become one
`vkAllocateMemory` per iteration.

**VMA is declined, and the decline is CONDITIONAL.** VMA is a C++ library with no maintained managed binding, so
the real proposal is a native binary per RID in a backend whose premise is reducing native surface. The workload
has no allocation problem to solve: meshes and textures allocate at load, uniform rings allocate once at
creation, and the steady-state frame allocates nothing. The counterargument owed is that hand-rolled allocators
are where memory corruption lives and the failure mode is an aliasing bug no test on a software rasterizer will
show. The answer is this code's readability and device-free testability plus the synchronisation-validation job
of [#529](https://github.com/APKiwiOrg/KhaozEngine/issues/529), which is the only instrument in the net that
sees aliasing and hazard errors. **That linkage is a decision rather than a remark: if the sync-validation gate
is ever dropped, the VMA decline must be re-argued.** The live and lifetime `vkAllocateMemory` counts the
allocator keeps are what measurement gate MV6 is settled on. The memory report carries the live one. Neither is on
`GpuDeviceCounters`, which has no field for them and which the other backends would have nothing to put in.

On the C++ backend, staged writes of one recording share a block, each at the alignment its copy needs. A block
has 256 KiB, or the next power of two that holds the write, up to 8 MiB. A larger write gets a buffer of exactly
its length, which is released when the GPU has finished with it. The device keeps at most 8 MiB of free blocks
after completion or discard, more than the smaller writes of three streamed frames need. A returning block that
does not fit pushes out the free blocks that have waited longest. A free block that
nothing takes for 256 completed submissions is released, so one large load does not hold memory for the whole
session, while a steady frame keeps its blocks even with dozens of submissions per frame in flight. The staging
capacity includes used and free blocks.

## Per-frame memory: the uniform ring

**Every `UniformBuffer`-usage buffer is ONE `VkBuffer` of `stride * FramesInFlight`**, in host-visible coherent
persistently mapped memory, where `stride = align(size, max(256, minUniformBufferOffsetAlignment))` and
`FramesInFlight` defaults to 3 and is configurable through `KE_VULKAN_FRAMES_IN_FLIGHT`. The `IGpuBuffer`
identity never changes and the per-frame base is applied at BIND through the dynamic uniform descriptor's
`pDynamicOffsets` entry, which is what keeps a resource set's pinned
`GpuBufferRange` valid across all 68 sites that build one at load time.

**A record-time `UpdateBuffer` on a uniform buffer is a `memcpy` and NOTHING else**: no staging buffer, no
`vkCmdCopyBuffer`, no memory barrier and no render-pass split. That is the whole of what the ring buys, and the
obvious reading of why it is not worth much here is wrong. On the shipped incumbent the same call took a
staging buffer from a per-list pool, did a memcpy into it, and called a copy path whose FIRST statement ended
the active render pass. Ending it transitioned the attachments and emitted a full pipeline flush. Then the copy.
Then a GLOBAL `VkMemoryBarrier`. Then the next draw lazily re-began the pass. So a record-time uniform write on
the incumbent was a render-pass split plus a pipeline flush plus a global barrier, not a memcpy. And that
barrier's destination was `VertexAttributeRead` at `VertexInput`, so it did not cover a uniform read at all: the
write was both expensive AND under-synchronised for the usage every per-frame uniform buffer in the engine has.

**And it LANDS THE MOMENT IT IS MADE, which is the ring's one consequence for a renderer.** Recording no
command means it is not ordered against the draws in the same list, so two writes to the same range inside one
recording leave the second value for every draw of that recording, including the draws recorded between them. The
incumbent's render-pass split ordered it instead, so that was a real difference between the two Vulkan backends.
Per-draw and per-pass uniforms are addressed by dynamic offset rather than by rewriting one range, which is what
the engine's renderers do and what makes the ring possible at all.
**The C++ backend records the write in list order instead**, so a draw between two writes reads the first one. See
[Two writes to one uniform range](../docs/USING-KHAOZENGINE.md#two-writes-to-one-uniform-range).

**On Vulkan the segments are a REQUIREMENT rather than an optimisation.** Direct3D 11's `MAP_WRITE_DISCARD`
gives the driver licence to rename the buffer under a write. Vulkan renames nothing, so writing bytes the GPU
may still be reading from a previous frame's submission is a plain data race with no diagnostic. Nothing needs
to replace `MAP_WRITE_NO_OVERWRITE` either: that dance worked around an API restriction Vulkan does not have.
What makes the writes visible with no flush is that the memory is `HOST_COHERENT` by requirement and that
`vkQueueSubmit` performs an implicit host-write availability operation for coherent memory. The only invariant
left is the fence gate below.

**A segment is recycled against a COMPLETION value, never a submit receipt.** Rotation N writes segment
`N % FramesInFlight`, and before handing that segment out the allocator waits until the timeline's counter has
reached the value that segment's frame was closed at, counting the wait as backpressure. The owner value is the
timeline's REGISTERED submit high-water read under the submit lock, which is exact because a submission
allocates and registers its value inside that same lock. It is deliberately not the ALLOCATION high-water: a
submit that failed with a non-loss result took a value nothing will ever signal, and gating a segment on it
would block that segment for good. The deferred-disposal retire list gates on the allocation high-water instead,
for the opposite reason.

**A queued submission keeps its segment.** The present rotates, and so does a record-time write that follows a
LIST submission which carried record-time writes, through the same close, gate and publish. The allocator sees that
submission as a rise in the timeline's list submit high-water (`VulkanTimeline.LastListSubmitted`) since the
segment's last record-time write, and nothing allocates. A setup-buffer flush raises only the full submit
high-water, so a `WaitForIdle` or a `Map` in the middle of a recording (an upload only appends to the setup
buffer) neither rotates that recording's segment nor closes it below that recording's own submission. Without the second rotation a headless loop, which
never presents, wrote every frame into the one segment its queued frames were still reading, and each of them drew
the newest frame's uniforms. A windowed frame with one submission is unchanged, because its present clears the owed
rotation, and a submission that wrote no uniforms owes none. The Direct3D 11 backend rotates the same way, and the
Metal backend gives each recording its own segment.

Three ordering rules follow, and **submit** in them means `IGpuDevice.Submit` of a command list. The device's
own internal flushes are not submissions: on Vulkan the setup buffer, which a `WaitForIdle` or a `Map` flushes to
the queue and a `Submit` flushes ahead of its own list, never moves the copy. An upload only appends to it.

1. Once a recording that wrote uniforms is sealed, submit it before any other submission that a uniform write
   follows. Otherwise that write opens a fresh copy while the sealed recording is still unsubmitted, and its
   uniforms stop being tied to its own submission: the deferred Direct3D 11 driver binds it to the fresh copy, and on
   Vulkan and the immediate driver the copy it already bound can be reused while it is still queued.
2. Make a recording's first uniform write before its first draw or dispatch. A bind composes its dynamic offset
   when the draw is recorded, and the first write after a submission is the one that opens the fresh copy, so a
   draw recorded ahead of it reads the previous copy.
3. Submit nothing while a recording that has written uniforms is still open. A submission in that window counts as
   carrying the open recording's writes, so that recording's next write opens a fresh copy, and its earlier and
   later writes land in copies it cannot bind together.

**The fresh copy is read as well as written.** Once a recording that follows a writing submission makes its first
uniform write, every ring-backed uniform buffer it binds is read from the fresh copy, including buffers it never
wrote, which still hold whatever that copy held several writing submissions ago. So write each uniform buffer a
recording reads inside that recording, or once through `IGpuDevice.UpdateBuffer`, which reaches every copy. A
camera buffer written in a shadow list and then read unwritten in the main list gives the main list a stale camera.

Each uniform-writing submission takes one copy, so a headless loop is backpressured by design (its fourth writing
submission waits for its first to finish on the GPU) and so is a frame with more writing submissions than frames in
flight.

**The descriptor's range is the BIND WINDOW, and it is never `VK_WHOLE_SIZE` and never the stride.**
`VUID-vkCmdBindDescriptorSets-pDescriptorSets-01979` requires the effective offset plus the range to stay inside
the buffer, and the effective offset here is `frameBase + rangeOffset + callerDynamicOffset`. At the last frame
slot `frameBase` is `(FramesInFlight - 1) * stride`, so a range of the STRIDE overruns the buffer by exactly the
caller's own offset the moment that offset is non-zero, which it is in five shipped renderers. The invariant the
ring owes is therefore `rangeOffset + callerDynamicOffset + range <= stride`, asserted device-free over every
shipped resource-set shape. It is the same invariant an unringed buffer already obeys: the ring adds `frameBase`
to the offset and `stride` to the ceiling and leaves the arithmetic otherwise untouched.

**BACKEND-DIVERGENT CREATION FAILURE: a uniform buffer combined with any other bindable usage throws here.**
`UniformBuffer | StructuredBufferReadOnly` (or either read-write structured bit, or the vertex, index or
indirect bits) is legal on the seam and was ACCEPTED by the Veldrid leg that 18.0.0 deleted. It is refused at
creation on this backend, because only the dynamic uniform descriptor carries the ring's per-frame base: a
vertex bind, an index bind, an indirect argument read and a storage descriptor all address byte zero, so they
would read the first segment while the uniform bind read the current one. Nothing about that is an error at run
time, it is one frame's data being read as another's. The combination is vacuous in the engine today, and the
divergence is written down here rather than left for a consumer to meet as a surprise. Create two buffers.

**A DEVICE-LEVEL `UpdateBuffer` WRITES EVERY SEGMENT, A RECORD-TIME ONE WRITES THE CURRENT SEGMENT.** That split
is adopted wholesale from [#484](https://github.com/APKiwiOrg/KhaozEngine/issues/484) rather than re-derived,
because it cost a consumer defect to learn once on the other backend: a load-time write that reached the current
segment alone held only until the frame index wrapped, so two frames out of every three bound memory nothing had
ever written, intermittently, with nothing thrown and nothing logged. The off-timeline write reaches all
`FramesInFlight` segments, so a value written once persists for the buffer's life exactly as it did on the
Veldrid leg, where the buffer had one copy.

**And that write NEVER BLOCKS.** A segment an earlier frame is still reading does not receive the copy: the byte
range and a private copy of the data are queued as a PENDING PATCH, and the frame boundary that next opens that
segment applies them right after the gate has proved the GPU is done with it. So the call returns immediately,
on every thread, at any pipeline depth, which is what makes it legal from a caller already holding the submit
lock. Waiting instead does not merely cost time, it does not terminate: a loop waiting for every non-current
segment to be free AT ONCE is unsatisfiable in the GPU-bound steady state, because the frame thread submits
again for every frame the GPU retires. The deferral ledger is reported through `GpuDeviceCounters`'
`OffTimelineDeferred` and `OffTimelineOutstanding`, separately from the backpressure count, because a deferred
patch is not a stall at all.

**Bulk payloads take a per-list staging arena instead, and the render-pass split is theirs.** A record-time
write to a NON-uniform buffer, and a texture upload, sub-allocate out of a host-visible persistently mapped
arena, record a copy, and bracket it in two barriers narrowed to the destination's actual usage rather than the
incumbent's one global `VertexAttributeRead` guess. Staging blocks are pooled by power-of-two size class with a real
retention cap of 8 MiB. The incumbent destroyed any returned staging buffer over 512 bytes, so every real-sized
upload created and destroyed a `VkBuffer` AND a device memory block per call, and raising that to a real cap
removed an allocation storm from every load rather than being an optimisation. The arena recycles PER SLOT, in
the window where `Begin` has already waited for the slot it is advancing onto, because the blocks the previous
record filled belong to a submission that may still be in flight.

**Where measurement gate MV1's NATIVE reading comes from, stated because no counter here answers it.** MV1 bets
that the ring is worth as much on Vulkan as on Direct3D 11, and its magnitude is unmeasured because nobody
counted how many record-time `UpdateBuffer` calls per frame the [#410] scene made on the INCUMBENT, and with the
incumbent deleted in 18.0.0 nobody now can. That first half was an incumbent measurement and was not this
backend's code at all. The native half is three counters, and each already has a home that is not a new field on
the ring:

- **Record-time `UpdateBuffer` calls per frame** are counted by the CALLER, on the renderer side, and were the
  same number on both legs by construction, because the call sites are shared engine code rather than backend
  code. The ring's own write path counts NOTHING, deliberately: it is a memcpy on the hot path this design
  exists to make cheap, and a counter on it would be the one piece of per-write work the ring removed.
- **Render-pass begins per frame** come off the dynamic-rendering row's own `vkCmdBeginRendering` accounting
  ([#522](https://github.com/APKiwiOrg/KhaozEngine/issues/522)). The exit criterion is that this lands at or
  below the framebuffer-change count, which is a statement about that row's deferred begin rather than about the
  ring, and the ring's contribution to it is a NEGATIVE one: it removes the pass splits the incumbent's uniform
  writes caused.
- **Record-time global barriers** are countable through `IVkCmdSink`'s barrier class, which is already the
  budget seam. The exit criterion is ZERO, and the ring is why: a uniform write records no barrier at all, and
  the staging arena's barriers are per-buffer rather than global and are not on the per-draw path.

No speculative counter is added here for any of the three. **And the ring is taken whatever the incumbent's counts
would have shown, because it is the only correct design on this API, and a bet that did not pay is RECORDED AS
NOT PAYING rather than quietly forgotten.**

[#410]: https://github.com/APKiwiOrg/KhaozEngine/issues/410

**The ring's SEMANTIC tests are shared with the Direct3D 11 backend.** Neither ring's code is shared, on the
rule of three and because the policy is identical where the mechanism is not, but section 9.4 of the design
writes the policy out as a ten-row inventory and seven of those rows run against BOTH backends' rings through
one internal test-only interface in `KhaozEngine.TestSupport.Gpu`. The other three (ordering, lock legality and
the stride arithmetic) are each backend's own, because their mechanisms differ where the policy does not.

## Recording: a pool per slot, and no op stream at all

**There is NO op stream, and that is a DECISION rather than an omission.** `VulkanCommandList` calls `vkCmd*` at
RECORD TIME into a `VkCommandBuffer`. There is no second driver, no `KE_VULKAN_RECORD` and no A/B, and phase 2's
own section 16 predicted exactly this: the CPU op stream in
[KhaozEngine.Gpu.D3D11](../KhaozEngine.Gpu.D3D11) is a Direct3D 11 adapter that exists because that API's
immediate context has no usable deferred recording. A `VkCommandBuffer` between `vkBeginCommandBuffer` and
`vkEndCommandBuffer` IS an engine-invisible op stream that the driver encodes into its own format, so recording
into a managed array first would encode twice, allocate once more, and move the driver-side encode inside the
submit lock, which is the one serialised point in the frame. **The largest unproven bet in phase 2 is simply
absent here.** Do not port the stream across as a "missing" feature.

**Each list owns `FramesInFlight` `VkCommandPool`s with one primary buffer each, reset with
`vkResetCommandPool`.** Not one pool with `VK_COMMAND_POOL_CREATE_RESET_COMMAND_BUFFER_BIT`, which is what the
incumbent created: that flag tells the driver every buffer must be individually resettable and pushes it onto
the slower per-buffer allocator, while resetting the whole pool is the documented fast path and returns the last
record's memory to the pool's arena in one operation. The cost is three pool objects per list instead of one.
The flag is not merely unused, it is unreachable: the package's internal command seam has no parameter through
which it could be asked for.

`Begin` advances to the next slot, waits on that slot's recorded timeline value, resets the pool and begins the
buffer with `ONE_TIME_SUBMIT`. `End` calls `vkEndCommandBuffer` and seals. `Submit` is the device's, and records
the value it signalled back into the slot the record came from.

**The DEPTH is shared with the uniform ring and the INDEX is not, and conflating them is the mistake available
here.** The pool slot is PER LIST and advances on every `Begin`. The ring segment is PER WRITING SUBMISSION: it
advances at the frame boundary and at the first uniform write after a list submission that carried uniform
writes. A list begun twice in one frame therefore takes two different pool slots, and when its first record wrote
uniforms and was submitted, its second record's first uniform write takes the next ring segment. That is correct
in both directions: two records must not share a command buffer that is still in flight, and a record still in
flight must keep the uniform values it was submitted with. A list begun more times per frame than
`FramesInFlight` wraps onto its own oldest slot and waits on that slot's recorded value, which is real
backpressure and is counted as such.

**N lists record CONCURRENTLY on this backend, and the portable seam contract is unchanged.** `IGpuCommandList`
documents exactly one open recording per device, that is what portable code is written against, and
`GpuRecording` now refuses a second engine-opened recording on every backend including this one. This backend
is more permissive as a BACKEND PROPERTY: a `VkCommandPool` and every buffer allocated from it are externally
synchronised one thread at a time, per-list pools mean two lists on two threads never touch the same pool, and
layout tracking is list-local ([#524](https://github.com/APKiwiOrg/KhaozEngine/issues/524)), so nothing shared is
read or written during recording at all. That is the property the Direct3D 11 stream buys by touching no device
state, obtained here from the API's own threading model plus the barrier design. It holds for a reason a reader
has to know rather than one they can see, which is why it is written down twice. One list is still ONE thread at
a time.

**AND THE ENGINE CANNOT USE THAT PERMISSIVENESS, WHICH IS A CHOSEN NARROWING**
([#613](https://github.com/APKiwiOrg/KhaozEngine/issues/613)). The paragraph above is still true about this
backend. It stopped being reachable from engine code at `17.36.0`, when `GpuRecording` became the register every
command list the engine opens goes through: it claims the device at `Open` and refuses a second one with
`GpuNestedRecordingException` whatever the backend underneath can tolerate. That is the portable contract being
enforced rather than described, and enforcing the loosest backend instead would be no contract at all, since a
creation fallback swaps the backend without telling the calling code.

The narrowing is written down here so the first person to want parallel recording (a streaming upload thread, a
parallel pass builder) meets a decision rather than a surprise. The answer then is not to delete the register:
it is an opt-in that keeps the refusal for everything else, either a per-device concurrency budget or an explicit
escape naming the backend the caller has checked and the list they own. Related and not a duplicate:
[#463](https://github.com/APKiwiOrg/KhaozEngine/issues/463) is about SHIPPING multi-threaded recording on the
native Direct3D 11 backend, which is one backend's supportability work and would still have to pass this gate.

**A list disposed with submissions outstanding hands its pools to the retire list** at the highest timeline value
any of its slots was submitted at, and they are destroyed once the counter passes it. The incumbent used a
refcount, which also worked and which this design does not need because the retire list exists for resources
anyway.

**One `vkQueueSubmit` per submission, with the timeline value allocated inside the lock that orders it.** The
value the submission signals rides in the `VkTimelineSemaphoreSubmitInfo` chained onto the submit info, and there
is no `VkFence` anywhere in this backend. Allocating inside the lock is load-bearing rather than tidy: a timeline
semaphore's signals must strictly increase, and allocating outside it would let two threads take 5 and 6 and then
reach the queue in the other order. **A submit that FAILS with a non-loss result registers nothing**, so the
value it took becomes a hole nothing waits on and `WaitForIdle` keeps a target the GPU can still reach. The
failure is still thrown. Host-signalling the taken value to close the hole was weighed and declined: a host
signal has to respect the same strictly-increasing rule against signals still pending on the queue, so doing it
correctly means blocking inside the submit lock on the path where the machine is out of memory.

**What the recording members do TODAY is refuse by naming their own row.** The lifecycle is complete and the
content is not: binds are [#521](https://github.com/APKiwiOrg/KhaozEngine/issues/521), the rendering and clear
path is [#522](https://github.com/APKiwiOrg/KhaozEngine/issues/522), barriers are
[#524](https://github.com/APKiwiOrg/KhaozEngine/issues/524), and draws, dispatches and copies are
[#525](https://github.com/APKiwiOrg/KhaozEngine/issues/525).

**`IVkCmdSink` is the seam a device-free native-call BUDGET is counted through**, struct-constrained so the JIT
monomorphizes it away, covering only the three call classes that scale with draw count: descriptor binds, draws
and dispatches, and barriers. Everything else goes straight to `vkCmd*`. Aiming it at Direct3D 11's call classes
would have been the mistake: that API binds RESOURCES and its fan-out defect was one call per resource per stage,
while Vulkan binds SETS and the Vulkan fan-out class is per-draw descriptor set ALLOCATION, per-draw
`vkUpdateDescriptorSets` and per-draw barrier emission. Neither of those two calls is a member of the sink and
neither should become one: their absence is enforced structurally by the descriptor pool being unreachable from
the recording type, and a call that cannot be made is a stronger guarantee than a call counted and found to be
zero.

## Resources: eager views, resting layouts, a setup buffer that never submits, and the staging layout

**Every `VkImageView` is created at RESOURCE creation and none at a bind or a draw.** A full-chain sampled view
when the texture is sampled or generates mips, an attachment view at mip 0 layer 0 when it is a render target or
a depth target, and a storage view at mip 0 when it is a storage image. The bound is real rather than optimistic
because the seam cannot express anything else: `CreateFramebuffer` carries no mip or layer parameter,
`ResolveTexture` is subresource 0 only, and per-face cubemap rendering is not expressible. Widening any of those
is a seam change, and a seam change is where the extra view would be added.

It is worth restating in a Vulkan seat, where `vkCreateImageView` looks cheap enough to do at a bind: all 25
`DEVICE_REMOVED` stacks in [#423](https://github.com/APKiwiOrg/KhaozEngine/issues/423) surfaced inside a LAZY
VIEW CONSTRUCTOR on the draw path, so lazy creation put an allocation on the hot path and put it on the exact
path a broken device makes fail. The enforcement is STRUCTURAL rather than a counter, and it has to be: neither
`vkCreateImageView` nor `vkAllocateDescriptorSets` is a bind, a draw or a barrier, so the budget sink cannot see
either. `VulkanRecordingUnreachabilityTests` walks the type graph from `VulkanCommandList` and asserts it reaches
no view factory. The descriptor pool is on the same list, for the same reason.

**Every texture is assigned a canonical RESTING LAYOUT at creation** from its usage bits:
`SHADER_READ_ONLY_OPTIMAL` if sampled, else `GENERAL` if storage, else its attachment layout. Sampled wins
outright, so a post-chain intermediate that is both a render target and sampled rests as sampled and a list that
renders into it transitions and restores. It is a property of the RESOURCE rather than of a recording, which is
what makes lists composable in any submit order.

**No texture creation submits anything to the queue.** The incumbent's texture constructor cleared render
targets and transitioned sampled textures, and each of those grabbed a shared pool, recorded one command and
issued a WHOLE `vkQueueSubmit`: two hundred textures was two hundred submissions before a frame was drawn. Here
both are appended to ONE device-owned setup command buffer, flushed lazily at the next submit **or at any
device-level read** (`Map`, a readback, `WaitForIdle`). The read-path half is what removes the hole rather than
moving it: a render target created and immediately read back must still see cleared contents. The clear itself
is preserved deliberately, because undefined contents are not stable across runs and the goldens require
stability on the same rasterizer. Its two arms are exclusive and the `RenderTarget | DepthStencil` tie goes to
DEPTH ([#551](https://github.com/APKiwiOrg/KhaozEngine/issues/551)), the same way the resting ladder breaks it,
because the depth bit is also what the ASPECT MASK is read off and a depth-aspect image can only take a depth
clear. Nothing in the engine declares both usages, which is why the two ladders could disagree unobserved.

**That buffer takes its own short lock, the third one.** A `VkCommandPool` and every buffer allocated from it are
externally synchronised, so two threads creating two textures may not append to one setup buffer at once.
Creation stays free-threaded everywhere else and takes the SETUP lock for the append and for the flush, held for
the record of one or two commands. The flush takes the SUBMIT lock **under** it, in that order and never the
reverse, and the one path that touches both (a device `Submit`, which flushes the setup buffer and then queues
the frame's list) takes them sequentially rather than nested. `VulkanSetupBufferTests` pins the nesting by
asserting from inside the submit that the setup lock is held.

**The flush-before-read rule is DRIVEN through the device now, at all six of its call sites.** It used to be
carried by inspection, because `VulkanGpuDevice`'s constructor is private and reachable only through
`CreateHeadless` and `CreateForWindow`, both of which need a live loader, so nothing anywhere constructed the
type and `VulkanSetupBufferTests` could only call `Setup.Flush()` itself, which is the subsystem rather than the
device path ([#550](https://github.com/APKiwiOrg/KhaozEngine/issues/550)). `VulkanGpuDevice.CreateOverSeams` is
the internal hook that closes it: a real device over the same fakes every other device-free Vulkan suite uses,
with no instance lease and no disk pipeline cache, which are the only two things a machine with no loader cannot
supply. `VulkanDeviceWiringTests` drives both `Submit` overloads, `WaitForIdle` and both `Map` overloads through
it and reads the order off the TIMELINE VALUES, since every submission takes its value inside the lock that
orders `vkQueueSubmit` and a lower value is therefore an earlier submission. The same rig carries `Map(staging,
Read)`'s drain and, just as importantly, the fact that a WRITE map does not drain: a device that waited on every
map would be indistinguishable from a correct one on a suite that only checked the read path.

**A staging texture is a `VkBuffer` with a software subresource layout.** A map reports the same
row pitch used by transfers. D32S8 staging and uploads use four bytes per depth texel.
The per-subresource array pitch equals its depth pitch. The full mip chain determines the
distance between array layers.

Setup image uploads align staging offsets to at least four bytes. Color uploads also
respect their texel block size.

**`Map(staging, Read)` waits on the timeline's last submitted value before returning the pointer**, counted as a
drain. Direct3D 11's `Map(READ)` blocks by definition, so this is where Vulkan has to be explicit about something
the other API did implicitly. A WRITE map does not wait, and neither did the incumbent's. There is no
`vkMapMemory` and no `vkUnmapMemory` anywhere on this path: host-visible chunks are mapped once at chunk
creation and never unmapped, so a map is a pointer plus an offset and an unmap is bookkeeping plus, on a
non-coherent memory type, a flush.

`IGpuFencedReadback.MapForRead(staging, fence)` skips the setup flush and the drain once the fence has signaled
and keeps the invalidate, and every copy into a staging texture ends with a transfer-to-host barrier so the copy's
writes are available to the host when its fence signals.

**And both `Map` overloads refuse a LOST device** ([#551](https://github.com/APKiwiOrg/KhaozEngine/issues/551)),
with `VulkanDeviceMapRefusal.LossLatched` and the published `LossReason`, `LossSite` and `ResultCode`.
`MapForRead` and `TryReadBuffer` do the same, and so does the C++ backend.
A dead token with no published loss uses `DeadWithoutLossRecord` and null loss fields.
Both overloads refuse access after operational loss, before flushing setup, draining work or
invalidating mapped memory. A lost windowed device retains native ownership until terminal close
releases its allocations and other owned objects.

**`TryReadBuffer` reads a completed copy without that drain.** It polls the completion fence, invalidates the read
window on a non-coherent memory type and copies from the persistently mapped pointer, calling neither `Map` nor
`WaitForIdle`, the setup flush, a submit or the submit lock. Visibility comes from the copy itself: the barrier
after every `CopyBuffer` names the HOST stage and `HOST_READ`, because `ALL_COMMANDS` covers only stages that run on
the queue and a completed timeline value alone does not make a device write visible to a CPU read. A
`CopyTexture` or `CopyTextureSubresource` into a staging texture takes the same barrier once after its last region,
so a staging texture read after its fence has the same HOST dependency.
An ordinary read-only buffer map may open during a transient copy. On coherent memory both can read
together. On non-coherent memory the map waits for that CPU copy before invalidating its range.
If device teardown cancels the wait, the map throws `ObjectDisposedException` before invalidating or
handing back a pointer.
An open explicit map still refuses `TryReadBuffer` with `AlreadyMapped`.

**Disposal is one TERMINAL retire per resource.** The single held entry destroys a texture's views inline, then
its image, then its memory, and never re-retires a child. A destroy that retired another destroy that then freed
an allocation would append a third generation of retirement after the teardown drain had taken its snapshot, and
that chunk would never be freed. Destroying children inline bounds the depth at the one generation the device's
two teardown drains already cover. The staging source obeys the same rule from the other side: its `Destroy`
defers the native free through the retire list rather than making it, because the staging arena's own disposal is
ungated, and it ABANDONS rather than frees on a dead device. Both of its destroy counters are atomic, because
they are incremented after the block ledger's lock is released and every arena on the device shares one source
([#551](https://github.com/APKiwiOrg/KhaozEngine/issues/551)).

**Four departures from the incumbent, all of them its defects.** An image is created with
`VK_IMAGE_LAYOUT_UNDEFINED` rather than `PREINITIALIZED`, which describes a host-written linear image. The
memory-requirements call is the `2` form unconditionally, because this backend requires Vulkan 1.3 where it and
`VkMemoryDedicatedRequirements` are core. An out-of-range sample count is refused rather than rounded down. And
`GpuPixelFormat.R16G16Float` maps to `VK_FORMAT_R16G16_SFLOAT`: the incumbent mapped it to the FOUR-channel
`VK_FORMAT_R16G16B16A16_SFLOAT`, which was invisible there because the only texture using that format is the
distortion offset target and it is written and sampled through red and green alone, and would not be invisible
here because the reproduced staging arithmetic sizes that format at four bytes per texel.

**And one more consumer-visible divergence beside the ring's.** `GpuBufferUsage.Dynamic` does NOT make a buffer
CPU-mappable here, where it did on the Veldrid leg. The only dynamic buffers this engine creates are uniform
buffers, which are ring-backed and host-visible for a better reason, so a dynamic vertex buffer lives in
device-local memory and is written through the staging path like any other. Read back by copying into a
`GpuBufferUsage.Staging` buffer, which is what `GpuReadback.ReadBuffer` already does.

## Descriptors: shared layouts, honest pools, and a range that is the bind window

**The seam was designed against a Vulkan-shaped API and it shows.** `IGpuResourceLayout` IS a
`VkDescriptorSetLayout`, `IGpuResourceSet` IS a `VkDescriptorSet` allocated and written at creation, the
pipeline's layout array IS a `VkPipelineLayout`, `SetGraphicsResourceSet(slot, set)` IS
`vkCmdBindDescriptorSets(firstSet: slot, ...)`, and `GpuResourceLayoutElement.Dynamic` IS the dynamic uniform
buffer. Binding index equals element index, `descriptorCount` is always 1, sampled images bind
`SHADER_READ_ONLY_OPTIMAL` and storage images bind `GENERAL`, and `SAMPLED_IMAGE` and `SAMPLER` use
separate `Texture2D` and `SamplerState` declarations in Slang. Structured read-only and read-write both map to `STORAGE_BUFFER`. **The write-once
immutable set is a PORT rather than an invention** and the incumbent already did it. What is new is the
enforcement below, and that it now holds by construction.

**`VkDescriptorSetLayout` and `VkPipelineLayout` are content-deduplicated, and that is load-bearing.**
Identity-shared set layouts are what make bound descriptors SURVIVE a pipeline switch: Vulkan decides
pipeline-layout compatibility by comparing set layouts slot by slot, so one handle per distinct CONTENT turns
that into a pointer compare that always answers correctly, which is exactly what the bind-flush row computes its
compatible prefix with. The incumbent created one per `ResourceLayout` object with no dedup, so nothing there
was ever compatible with anything and every switch forced a full rebind of every set.

The key is exactly what `vkCreateDescriptorSetLayout` reads, in order: binding number, descriptor type,
descriptor count, stage flags. **Two omissions are deliberate.** Element NAMES are not in it, because Vulkan
binds by number and splitting on names would make a genuinely compatible pipeline pair compare as incompatible
for the rest of the run. And `GpuResourceLayoutElement.Dynamic` is not in it either: the dynamic-ness the key
carries is the DESCRIPTOR TYPE's, which is the only kind the create-info has. Layouts share a handle and never
destroy one, so `IGpuResourceLayout.Dispose` releases nothing and the caches retire every handle at device
teardown.

**Every uniform buffer binds as `UNIFORM_BUFFER_DYNAMIC`, not only the element the layout declared dynamic.**
The per-frame ring base has to be applied at bind and the dynamic offset is the only bind-time knob Vulkan
offers on a uniform buffer, so the type comes from the KIND alone and the declared flag decides exactly one
thing: whether the caller's own per-draw offset is added on top for that element. A declared-dynamic element
that is not a uniform buffer is REFUSED at layout creation, the same refusal the Direct3D 11 backend makes,
because a texture or a sampler has no dynamic form at all and either would leave the positional `pDynamicOffsets` array misaligned against the set's real dynamic descriptors.
Vacuous in the engine today: all six shipped dynamic elements are uniform buffers. The seam agrees with this
refusal since [#597](https://github.com/APKiwiOrg/KhaozEngine/issues/597): `GpuResourceLayoutElement.Dynamic` is
a dynamic-offset uniform buffer and only that, so the structured half is no longer a documented width this
backend fails to reach. Widening it here would mean introducing `STORAGE_BUFFER_DYNAMIC` and its own limit
accounting for a case nothing declares. The native Metal backend does accept it, as a documented superset.

**Pools are sized from actual demand and freeing restores EVERY counted type.** The incumbent created every pool
with `maxSets = 1000` and 100 descriptors of each of seven types, whose per-type ceiling was reached long before
its set ceiling, and its free path restored five of the seven it spent: it forgot `UniformBufferDynamicCount`
and `StorageBufferDynamicCount`, both of which its own allocate did spend. An application that churned
dynamic-offset resource sets leaked pool budget until a fresh pool spawned, and every fresh pool leaked the same
way. This engine's sets are overwhelmingly dynamic-offset ones, the map editor churns them on every document
load, and the rule above makes far more descriptors dynamic here than there, so the leak was aimed squarely at
this consumer. Here take and restore are one pair of methods over one value with structural equality, so there
is no second list of field names to fall out of step, and a churn test allocates and frees in a loop and asserts
the pool count does not grow. A new pool holds as many sets as the most that have ever been live at once
(floored at 8, capped at 1024) and for each type that many sets of the heaviest single shape seen so far, never
below the request that just failed. Freeing is deferred behind the completion timeline like every other resource
destroy, because a descriptor set freed under a submission that binds it is undefined behaviour of the quiet
kind.

**The range is the BIND WINDOW.** `GpuBufferRange.Size` where the set was created from a range, the buffer's own
logical size where it was created from a bare buffer. **Never `VK_WHOLE_SIZE`**, because a whole-size range
combined with a dynamic offset addresses past the end of the buffer. **And never the stride**, which is the shape
that looks safe and is not: at the last frame slot a range of `stride` overruns the buffer by exactly the
caller's own offset, and five shipped renderers pass a non-zero one, so it violates
`VUID-vkCmdBindDescriptorSets-pDescriptorSets-01979` on one frame in three rather than on every frame. A dynamic
uniform descriptor is written with `offset = 0` and its window offset travels at bind time, because Vulkan ADDS
the two. A non-dynamic buffer has no bind-time term, so its window offset goes into the descriptor. Every
`GpuBufferRange` is resolved at set creation and none at a draw.

**The limit this spends has four defences.** `maxDescriptorSetUniformBuffersDynamic` has a Vulkan required
minimum of 8 across a whole pipeline layout, and required minimums are never lowered across core versions.
Beyond that floor nothing about real device values is verifiable from this repository, so no claim is made here
about what lavapipe, NVIDIA or AMD report. In the order they fire: only `UniformBuffer`-usage buffers are
ring-backed, so a storage buffer never becomes dynamic. A device-free test computes the count for all 33 shipped
`CreateResourceLayout` sites grouped into all 33 shipped pipelines and asserts every one is at or under 8, so a
breaking combination fails on the free Linux leg rather than on a player's machine (the heaviest shipped
pipeline spends TWO, which is six descriptors of headroom: every pipeline spent exactly one until
[#604](https://github.com/APKiwiOrg/KhaozEngine/issues/604) retired the engine's
one-uniform-buffer-per-pipeline convention and the splat and skinned pipelines each took a second). Pipeline-layout creation counts them and
refuses above the device's actual limit
by name. And `IsSupported()` reads the limit, so a machine below what the engine needs falls back rather than
throwing partway into a run.

**Zero descriptor allocations and zero descriptor writes during recording, enforced structurally.** Neither
`vkAllocateDescriptorSets` nor `vkUpdateDescriptorSets` is a bind, a draw or a barrier, so the native-call budget
sink cannot see either and no counting seam ever will. The guarantee is instead that a recorder's field graph
cannot reach the descriptor pool or its seam at all, asserted by `VulkanRecordingUnreachabilityTests` over the
type graph alongside the image-view claim, plus a zero-count assertion against a fake pool with every shipped
layout shape built into a real set first. The subsystem therefore gets its OWN owner record rather than hanging
off the resource owner, because a recorder legitimately reaches that one through the staging block lifetime edge
and a pool behind it would be invisible to the walk.

**Descriptor indexing, bindless, push constants and descriptor buffers are declined, and the decline is argued
rather than omitted** because descriptor indexing is core in 1.2 and the CI rasterizer clears it. There is no
consumer: bindless exists to remove per-material set switching from renderers binding hundreds of distinct
material sets per frame, and this engine's per-frame traffic is dominated by offsets-only rebinds of ONE set,
which already cost one call each. A change to the shared Slang layout affects the bundled programs on all three backends. Push
constants additionally have no seam concept, so using them means inventing seam API with one backend behind it
or silently promoting some uniform buffer and diverging from what the other two do. Their absence is also what
keeps the pipeline-layout compatibility computation a pure set-layout prefix compare. **The trigger that reopens
it is named**: a consumer needing per-draw material variety beyond one dynamic offset, which today means a
texture-array atlas the splat terrain cannot express.

## Binding: two states, one call per contiguous run, and a compatibility prefix with a guard

**A resource-set bind RECORDS ONLY.** `SetGraphicsResourceSet` and `SetComputeResourceSet`, both overloads of
each, write into a per-slot array of `(set, engineDynamicOffset)` and issue nothing. A slot goes dirty when
either the set or the offset differs from what is already recorded, several marks between two draws collapse to
one flush, and a rebind that changes nothing leaves the slot clean. The record is one struct per SLOT, replaced
in place, so its size follows the highest slot ever used and never the number of rebinds: the shadow pass does
thousands of offsets-only rebinds of one set per frame and an O(rebinds) record would make that an O(n squared)
frame. `Draw`, `DrawIndexed` and `Dispatch` flush every dirty slot through a pre-command hook and then issue.

**TWO STATES, NOT THREE, AND THE THIRD IS NOT MISSING.** The Direct3D 11 backend carries a `DynamicOffsetsOnly`
state so an offsets-only rebind can push the constant buffers and skip the textures and samplers, which on that
API is a real saving in native calls. A Vulkan descriptor bind is ONE call whether one offset moved or every
image in the set changed, `pDynamicOffsets` is positional over every dynamic descriptor in the run, and every
ring-backed uniform's base moves every frame, so the array is recomposed on any bind regardless. A third state
would change no call and skip no work. The "was there an offset overload" flag the other backend keeps is gone
for the same reason: with no second activation path to choose, a bind with an offset of zero and a bind without
one are the same call. The one thing that distinction still buys is a refusal, so a NON-ZERO offset passed to a
set whose layout declares no dynamic element throws the shared `GpuDynamicBindingException` with
`GpuDynamicBindingRefusal.DynamicElementMissing`, `Backend`, `Set` and `DynamicOffset`.

**One `vkCmdBindDescriptorSets` per CONTIGUOUS RUN of dirty slots**, with `firstSet` at the run's start. A full
activation of the engine's shapes is ONE call carrying every set and an offsets-only rebind of one set is ONE
call carrying one. A clean slot cuts the run because rebinding it would be a call bought for nothing, and a slot
whose recorded set has gone null cuts it because there is no handle to name: neither can be a hole in the middle
of an array that starts at one index. A null slot is SKIPPED rather than unbound, and it goes clean on the way
past so the skip happens once. `SpriteBatch` puts its uniform buffer at SET 1, so "set 0 first" is false in
shipped code and a run's own `firstSet` is load-bearing rather than decorative.

**And the walk stops at the set count the bound pipeline layout declares**
([#625](https://github.com/APKiwiOrg/KhaozEngine/issues/625)). That is the third way a slot leaves a run and the
only one that is not a skip: `vkCmdBindDescriptorSets` requires `firstSet` plus the set count to stay inside the
layout's `setLayoutCount`, so naming a set number the layout has no entry for is an invalid call rather than a
wasted one. It matters because a switch to a pipeline with FEWER sets leaves exactly that state (see the prefix
below), and those slots KEEP their dirty marks rather than going clean, so the next layout that declares them
rebinds a set the caller never re-recorded.

**`pDynamicOffsets` is POSITIONAL and covers sets the caller never named.** One entry for every dynamic
descriptor in every set of the run, in SET ORDER then BINDING ORDER, including ring bases for uniform buffers
nobody passed an offset for. Each entry is `ringBase(buffer, currentFrame) + rangeOffset + (declaredDynamic ?
engineOffset : 0)`, and the declared flag is the only thing that decides that last term. There is no key and no
name anywhere in the array: position is the only thing that says which entry belongs to which descriptor, which
is why an off-by-one here reads the wrong slice of the RIGHT buffer and renders plausible garbage rather than
throwing. A device-free test composes it for all 33 shipped layout shapes at every frame slot and asserts each
entry plus the descriptor's own range stays inside the buffer, which is
`VUID-vkCmdBindDescriptorSets-pDescriptorSets-01979` measured against the range the set wrote at creation and the
stride the ring owns. Those three have to agree or validation fails on the LAST FRAME SLOT ONLY, which is the
hardest version of this bug to find, so the composition re-asserts the bind-window invariant with the caller's
real offset rather than the zero set creation had to assume.

**An entry that is not a multiple of the dynamic-offset alignment is refused too, and that one is checked rather
than assumed.** `VUID-vkCmdBindDescriptorSets-pDynamicOffsets-01971` requires every entry to be a multiple of
`minUniformBufferOffsetAlignment`, and only the ring base carries that by construction. The `rangeOffset` and
caller terms hold it because every shipped slot size is itself 256-aligned, which is an invariant the renderers
obey rather than anything the ring guarantees, so the composition states it instead of relying on it. The check
is on the COMPOSED entry, which is what the VUID measures: two terms that are each misaligned and sum to an
aligned entry are legal and are accepted. The alignment it is held to is the 256-byte portable floor or this
device's own limit, whichever is larger, so an offset cannot pass on a lax dev device and fail validation on one
reporting the spec's required maximum. Like the window refusal, it leaves the slot dirty, so it repeats at the
next draw instead of being spent on the first.

**The array is recomposed once per RUN, which is the incumbent's own bug not inherited.** Its
batching flush reset the batch count and the first set but NOT the accumulated dynamic-offset count, so a second
batch inside one flush passed a too-large count built from stale entries. The invariant here is that the count
passed equals the sum of that call's sets' dynamic descriptors, and the device-free budget test asserts it over a
whole frame rather than leaving it to a reading of the code.

**A pipeline switch invalidates recorded slots from the first INCOMPATIBLE set onward, and the rule runs the
opposite way to Direct3D 11's.** There a switch drains the pending sets under the OUTGOING layouts and forgets
the records, because the layout array decides register numbering. Here nothing is renumbered: Vulkan itself
invalidates bound descriptor sets from the first incompatible set, and two pipeline layouts are compatible for
set N when they were created with identically defined set layouts for sets 0 through N and identical
push-constant ranges. Content dedup makes "identically defined" into HANDLE IDENTITY and push constants are
declined, so the computation is the longest common prefix of the two layouts' set-layout handle sequences. A
rebind of the layout already current does nothing. Without dedup this would answer zero every time, which is
exactly what the incumbent paid and what a blunt clear-everything version reproduces by construction rather than
by choice.

**A prefix is bounded by the SHORTER of the two sequences, which is what makes a switch to a narrower pipeline a
case of its own** ([#625](https://github.com/APKiwiOrg/KhaozEngine/issues/625)). Going from the two-set
GPU-skinned model pipeline to a one-set `PixelPostProcess` pipeline answers 1 and marks set 1 dirty while it
still records the material set, which is the right mark on a set the driver really did disturb and an index the
incoming layout has no entry for. The mark is what the flush's declared-count limit above is there to hold, and
between them a post-process pass binds one set rather than emitting a call its own layout cannot carry.

**That prefix is GUARDED rather than trusted, and the asymmetry is why.** A prefix shorter than the truth costs a
redundant bind. A prefix LONGER than the truth leaves a set the driver has already invalidated marked clean, so
the next draw reads whatever that descriptor slot now holds, which renders wrong and throws nothing. Two checks:
a device-free test walks all 1089 ordered pairs of the 33 shipped pipelines and asserts the computed prefix never
exceeds the true prefix of identically DEFINED set layouts, computed from the binding tables rather than from the
handles so the guard is not a restatement of the thing it guards. And under `KE_VULKAN_VALIDATION` the flush
additionally asserts that every bound set's layout IS the current pipeline layout's set layout at that index,
which is the half that runs where a draw would consume the answer.

**Both pipeline binds drive it now** ([#523](https://github.com/APKiwiOrg/KhaozEngine/issues/523)). The prefix
computation and both of its guards landed here one row early, and `SetPipeline` and `SetComputePipeline` call
`SetPipelineLayout` with the pipeline's own layout handle and set-layout sequence. See the pipelines section
below for the identity guard that sits in front of it. The draw and dispatch members still refuse, naming
[#525](https://github.com/APKiwiOrg/KhaozEngine/issues/525), which calls the flush hook FIRST and then issues.

## Rendering: no render pass at all, a deferred begin, and a viewport with negative height

**There is no `VkRenderPass` and no `VkFramebuffer` in this package, and that is the largest structural decision
in the design.** No cache for either, and therefore no invalidation of either on a resize. `CreateFramebuffer`
creates no driver object: every attachment view already exists on the texture, so a framebuffer is an aggregate
of borrowed handles and its disposal releases nothing. `IGpuFramebuffer.Outputs` is already
`VkPipelineRenderingCreateInfo`'s input verbatim. The incumbent's alternative was three render passes per
framebuffer with no cache, no dedup across framebuffers of identical format, one `VkFramebuffer` per swapchain
image, and all of it rebuilt on every resize, so porting it properly would have meant writing a render-pass
cache, a framebuffer cache and an invalidation problem. Dynamic rendering deletes all three. The cost is the
Vulkan 1.3 floor, which the CI rasterizer clears and which an older machine answers false at the functional probe
and routes through the existing reported fallback.

**`vkCmdBeginRendering` is DEFERRED to the first draw.** A clear recorded after `SetFramebuffer` therefore folds
into `loadOp = CLEAR` with its own clear value instead of costing a `vkCmdClearAttachments`. A clear that arrives
after the pass has already opened still issues one, which is what the incumbent did in the same situation.
`storeOp` is `STORE` unconditionally and there is no way to ask for anything else: `DONT_CARE` for depth leaves
contents undefined, undefined is not stable across runs, and the goldens require stability on the same
rasterizer.

**The clear-only pass is reproduced deliberately.** `SetFramebuffer` plus a clear plus `End` with no draw between
them still clears, through a begin and end pair with no draws, flushed at `End` and at the next framebuffer
change. It needs no "did a draw happen" flag: a begin consumes the pending clears, so a clear still pending at
the end of a pass is the proof that no draw came. Every command illegal inside a render pass instance (a
dispatch, a resolve, a copy, a mip generation) ends the pending rendering first, through one helper.

**A bulk `UpdateBuffer` is that helper's live caller today.** A staged write records a `vkCmdCopyBuffer`, which
may not appear inside a render pass instance, so it ends the pass, takes the clear-only flush with it, copies and
barriers, and the next draw begins the pass again. A ring-backed uniform write reaches none of that: it is a
memcpy into the current segment and records nothing at all, which is the whole point of the ring. The scope the
upload path ends through is the command list itself, handed to the list's own staging uploader from the list's
constructor, because the list owns both ends of that cycle and wiring it anywhere else leaves a path that can
forget the call. A forgotten call is silent rather than loud: the scope is nullable, and null reads as "there is
no pass to end".

**Pooled reuse needs a shared release before completion.** A retired storage allocation can become a
staging source, a mapped uniform ring or another resource reference. A dependency narrowed to the old buffer
and its usage cannot cover those aliases. Every command-list seal and setup-batch seal therefore records one
global `ALL_COMMANDS/MEMORY_WRITE` to `ALL_COMMANDS|HOST/MEMORY_READ|MEMORY_WRITE|HOST_READ|HOST_WRITE`
dependency before native end and the existing timeline signal. The host destination supplies a device-to-host
domain operation before completion polling allows CPU overwrite. Coherent host writes become available
automatically, and queue submission publishes them to the device. Retirement still gates reuse on completion.
There is no shared recorded-state flag for an abandoned list to consume. Empty sealed recordings use the same
release, while empty setup flushes and discarded batches issue nothing. Per-copy destination dependencies keep
their ranges and usage masks. The earlier staged-source-only global dependencies are subsumed by this release.
No wait or submission is added. One global dependency per sealed recording can constrain overlap between
submissions. Its performance cost has not been measured.

**`SetFramebuffer` emits a viewport and a scissor ON A CHANGE ONLY, and the viewport's height is NEGATIVE.**
There is no `SetViewport` on the seam: the engine gets a viewport because Veldrid's base
`CommandList.SetFramebuffer` auto-called `SetFullViewports` and `SetFullScissorRects`, wrapped in an identity
guard, and both halves have to be reproduced. A backend that does not emit rasterises nothing, and one that emits
unconditionally silently restores the full scissor over a live one, which is golden-visible. The negative height
(`y = y + height`, `height = -height`) is what makes Vulkan's clip space match Direct3D's, which is why
`ClipSpaceYInverted` is false here and why `GpuClip.Correct` is the identity: every matrix the engine builds
assumes the flip already happened in the viewport. Getting it wrong does not throw and does not fail to render.
It renders every golden upside down.

**A non-zero scissor index is refused by name.** The seam carries an output index because Veldrid used one
scissor per colour target, nothing in the engine passes a non-zero one, and honouring it would mean enabling
`multiViewport` and matching every pipeline's viewport count to its attachment count for a shape no shipped
renderer has. The native Direct3D 11 backend refuses the same index for the same reason.

**Where the rest of it landed.** The attachment layout transitions a begin owes are the barrier row's
([#524](https://github.com/APKiwiOrg/KhaozEngine/issues/524)), emitted inside the begin off the `VkImage` the
bound framebuffer carries for each attachment. The pre-draw hook is called first by `Draw` and `DrawIndexed`
([#525](https://github.com/APKiwiOrg/KhaozEngine/issues/525)), ahead of the bind flush and the vertex binds,
and the end-before-illegal-command helper is called by `End`, by the staged upload path above, by the compute
pipeline bind, and by every dispatch, copy, resolve and mip generation.

## Loading compiled SPIR-V

`CreateShaders(GpuShaderProgram)` and `CreateComputeShader(GpuComputeProgram)` load bundled SPIR-V
into `VkShaderModule` with entry point `main`. The managed provider declares
`SignedZeroInfNanPreserve 32` before module creation for a precise vertex or compute stage.
Compute reports the workgroup dimensions that the bundle reader validated against SPIR-V.

Modules are deduplicated by byte hash within the device. Shader set disposal leaves shared modules
available to other programs, and the device releases them at teardown. Before native pipeline
creation, the backend checks that each bundle set and binding matches the pipeline's layouts by
position and resource kind. [Shader loading](../docs/SHADERS.md#loading-a-program) covers the common contract.

## Pipelines: no render pass, two dynamic states, and a disk cache that validates its own header

**A pipeline create-info here names no `VkRenderPass` and no subpass that means anything.** The target's colour
format array and depth format come straight off the seam's `GpuOutputDescription` as a
`VkPipelineRenderingCreateInfo` chained onto the create info, which under dynamic rendering is the whole of what
a render pass would have carried. That is the same absence the rendering section above is about, seen from the
other end: no pass to cache, nothing to invalidate on a resize, and no "created against pass A, bound inside pass
B" mismatch class at all. The stencil plane is named separately from the depth one, because dynamic rendering
splits them and both of the seam's depth formats are combined ones. The sample count is off the same
`GpuOutputDescription` and lands somewhere else, on
`VkPipelineMultisampleStateCreateInfo.rasterizationSamples`, because the rendering create-info has no
sample-count field.

**Managed Vulkan takes vertex input state from the caller's layouts.**
The `GpuVertexLayoutDescription` list supplies the locations, formats and strides. The Direct3D 11 backend
also checks the vertex signature FXC compiled from the bundled HLSL.

- **Locations count across ALL slots, not within one.** Slot 1's first element continues where slot 0's last one
  left off. Vertex locations form one sequence across the stream bindings. Restarting per slot reads the instance stream's first
  attribute as the vertex buffer's second, which renders plausible garbage rather than throwing.
- **Offsets pack within their own slot, and a declared stride wins.** The seam has no per-element offset, so an
  element sits immediately after the one before it in the same slot. A non-zero `Stride` is kept, which is how an
  interleaved buffer with padding survives, and a zero one is the sum of the slot's element sizes.

**An instance step rate above 1 throws `VulkanVertexInputException`.** Its reason is
`VulkanVertexInputRefusal.InstanceDivisorUnsupported`, with `ParamName`, `InstanceStepRate`, `Slot` and
`MaximumStepRate`. Vulkan's core vertex input rate is two-valued with no
divisor, and `VK_EXT_vertex_attribute_divisor` is not enabled here, so a rate of 2 cannot be honoured. Flattening
it to 1 would draw every instance from the same element, silently. Every shipped instance stream declares 1.

**Dynamic state is exactly viewport and scissor, and it is a VALUE rather than a line inside the seam.** A
two-element array a plain `[Fact]` reads, translated verbatim at the driver boundary, because a claim buried in a
`VkPipelineDynamicStateCreateInfo` built under a real driver is a claim no headless test can check. Everything
else is baked into the pipeline object, including the constant blend colour, which is the incumbent's shape kept
deliberately.

**A blend state count that is not the colour output count is refused by name, in both directions.** Vulkan
requires the colour blend state's attachment count to EQUAL the rendering create-info's colour attachment count,
and the seam lets the two differ with nothing checking either way, so a mismatch is a validation error at
creation on a shipped renderer, which is a failure a player sees. Repairing it was the earlier answer and is
worse: padding an undeclared output with a disabled blend that writes every channel invents a per-backend
semantic for a state the caller never gave, and the Direct3D 11 native backend answers the same description with
its own struct defaults, so the two would quietly disagree about the same undeclared attachment. Dropping a
declared state past the last colour output throws away a state the caller wrote and meant.
`GpuPipelineDescription.BlendAttachments` is already documented as one per colour output and every shipped call
site declares exactly that, so enforcing the contract costs nothing and only fires on a description that was
already wrong.

**The `VkPipelineCache` is persisted, and a corrupt file cannot crash a launch.** The incumbent passed
`VkPipelineCache.Null` at both of its creation sites, so every launch recompiled every pipeline from SPIR-V,
across considerably more permutations than programs because everything except viewport and scissor is baked in.
Here one cache is created with the device, seeded from a file under
`<local-app-data>/KhaozEngine/vulkan-pipeline-cache/<engine version>` and written back at teardown. The mechanics
are all defensive:

- **The key is `(pipelineCacheUUID, driverVersion, engine version)`.** The UUID is the vendor's OWN validity key,
  which is the answer to "a disk cache needs one" being a reason to defer. The driver version rides the file NAME
  because no header restates it, so a driver update that keeps its UUID never opens the old file at all.
- **The header is VALIDATED before `pCacheData` is passed**: header size, header version, vendor id, device id
  and the UUID. Any mismatch is a silent discard. The driver is required to check the same things, and "required
  to" is not "every driver on every machine does", and the file is one a user, a sync tool or a half-finished
  write can have mangled.
- **The write is a process-unique temp-and-move**, so a reader sees a whole entry or no entry. A plain write
  leaves a truncated file when the process dies mid-write, and a truncated cache is exactly the shape this path
  exists to keep away from a driver.
- **Every failure is a colder start and nothing else.** No file, an unreadable one, a full disk, a directory that
  cannot be created: all of them fall back to compiling. That best-effort construction is the measurement's own
  kill switch, so there is nothing to turn off.
- **A cache that cannot be saved says so in one warning** with the step, the reason and the file, and never fails the
  close. A lost device and a cache nothing was compiled into stay quiet. A driver may write fewer bytes than the size
  it named before, and exactly the written ones are saved when they start with a header of this device.
- **A missing `<local-app-data>` folder is created by the first save.** An account without a usable home folder, such
  as a missing one or a relative `HOME`, has no place for the cache. It compiles every start, and one warning per
  process names the variables that give it a folder.
- **A driver that refuses an accepted blob gets ONE retry with no seed, and the file it refused is deleted.** The
  retry rescues the run, because without it a single file a driver dislikes would leave the process with no cache
  at all for its whole life. The delete rescues the launches after it: the entry is otherwise only replaced by a
  clean teardown, and a refused seed is exactly where a launch is likely to end without one, so the same blob
  would be read, seeded and refused once per launch for as long as it survived.

**The C++ backend reads and writes the same file under the same rules.** It seeds the native cache before the
device is handed out and writes it back on close, after the submitted work has finished. A lost device writes
nothing, and neither does a cold run that created no pipeline. A window close that was refused does not write when
it is tried again, so a run whose GPU work outlasts the first close does not save its new pipelines.

`KE_VULKAN_PIPELINE_CACHE=<directory>` relocates it and `KE_VULKAN_PIPELINE_CACHE=off` turns it off, so a session
chasing a pipeline miscompile can prove it is compiling fresh rather than believing it.

**Old engine versions' folders are swept at cache open** ([#611](https://github.com/APKiwiOrg/KhaozEngine/issues/611)).
The engine version is a path segment so an upgrade leaves one obviously prunable folder, and nothing used to
prune one, so a machine kept a folder per engine version it had ever run. Opening the cache now deletes every
sibling version folder under `<local-app-data>/KhaozEngine/vulkan-pipeline-cache/`, running-version folder
excepted, best effort: one that will not delete is skipped on its own and nothing propagates. Only the DEFAULT
location is swept, never a directory `KE_VULKAN_PIPELINE_CACHE` names, which is taken verbatim with no version
segment and whose neighbours are the caller's own files. This folder is the smallest of the three, one blob per
GPU in the machine rather than one file per program.

**Binding a pipeline invalidates descriptor slots from the first INCOMPATIBLE set onward.** `SetPipeline` emits
`vkCmdBindPipeline` and then hands the pipeline's own `VkPipelineLayout` and set-layout sequence to the matching
bind records, whose compatibility-prefix computation landed a row early with the bind flush. A rebind of the
pipeline already current does nothing at all, and that is a stronger skip than the layout guard underneath it:
two different programs sharing a layout each emit their bind and invalidate nothing, and the same pipeline twice
emits neither. A `Begin` forgets both bound pipelines, because a fresh `VkCommandBuffer` has neither. The compute
arm ends any pending render pass instance first.

**Creating a pipeline is UNREACHABLE from a command list, and that is why there are two pipeline seams.** A
pipeline creation is a shader compile, and one inside a frame is the classic hitch, so the creation seam and the
subsystem that calls it sit where the descriptor pool sits: on the device and on the resource factory, and
nowhere a recorder's field graph reaches, asserted over the type graph. A list holds a separate one-call binder
that can bind a pipeline that already exists and can make nothing.

## Barriers: masks per layout, tracked per list, and a resting layout restored at `End`

Every image layout transition is a `vkCmdPipelineBarrier2` with `srcStageMask`, `srcAccessMask`, `dstStageMask`
and `dstAccessMask` all named. There is no `vkCmdPipelineBarrier` on any path and no table of layout PAIRS.

**The masks are answered per LAYOUT, and that is what makes the pair space total.** The source masks are the old
layout's own stages and accesses, the destination masks are the new layout's, and eight layouts are covered. A
layout outside those eight throws by name. The incumbent instead ran a 25-arm if/else over the PAIR, ended it in
a debug assertion, and in Release emitted `NONE` on both stage masks for a pair it did not handle, which is a
barrier that synchronises nothing on a path whose only signal compiled away. The shape here turns "no pair
produces an empty mask on both sides" into a device-free test PER LAYOUT, eight of them, plus one loop over the
pair space that the eight already imply. Under a per-pair shape that loop would be the only way to know, and it
would be 49 separate facts to keep total by hand.

**Tracking is per subresource RANGE and per COMMAND LIST.** Every texture carries a canonical resting layout
assigned at creation from its usage bits, and the device's setup command buffer puts it there before any list can
record against it. So a list ASSUMES every texture is at rest when it starts, tracks what it moved locally, and
restores everything it touched before `End`. Nothing shared is read or written during recording, which is what
lets N lists record concurrently on this backend and lets their submissions compose in any order. A texture
written in list 1 and sampled in list 2 pays a restore in list 1 and a re-transition in list 2, which is
redundant and harmless.

The incumbent kept the layout ON the texture as recording-time mutable state. Two recordings touching one
texture read and wrote the same array, and the loser recorded either a redundant barrier, which is harmless, or
NO barrier for a transition it needed, which is a corruption no golden on a software rasterizer would show.

**Per-level tracking has to meet a whole-chain bind, and here is how the two get on.** The standard streaming
path produces both shapes in one list: a copy seeds mip 0, `GenerateMipmaps` walks the chain a level at a time,
and then a draw samples the WHOLE texture, because the seam has no texture-view type and the sampled view is
full-chain by construction. So a wider range that CONTAINS narrower tracked ones is answered rather than refused,
with ONE barrier per piece, each from its own layout, which is why levels left disagreeing by a blit chain
(0 to N-2 in `TRANSFER_SRC_OPTIMAL`, N-1 in `TRANSFER_DST_OPTIMAL`) are not an ambiguity. The pieces then COLLAPSE
into one entry, so the restore at `End` owes one barrier rather than one per level and a second bind of the same
chain owes none.

That collapse is what makes the OPPOSITE shape ordinary, and it is answered too: a range CONTAINED IN one tracked
wider entry, which is what a per-layer copy asks for once a whole-layer mip generation has collapsed the layers
into one entry. The barrier covers the ENTRY rather than the request, so the entry moves whole from its own layout
and stays one uniform entry. That widens past what the caller named, and it is sound because every subresource it
moves is already inside an entry that recording put there: nothing at rest is touched, and `End` still restores
the entry in one barrier. Splitting the entry down to the request instead would mean naming the entry MINUS the
request, which is a rectangle subtraction this tracker does not do, and it would trade one entry for up to four.

Two transition shapes carry distinct `VulkanLayoutRefusal` reasons on `VulkanLayoutStateException`.
`PartialOverlap` identifies a range that PARTIALLY overlaps a tracked one, meaning they share a subresource
and neither holds the other, because transitioning it would move part of that range and leave its entry claiming a
layout the rest no longer has. And
`UntrackedRemainder` identifies a wider range whose untouched levels would themselves need a barrier, which only happens when the target is not
the resting layout, since untouched means at rest. That second one is unreachable through a sampled bind, because
`Sampled` wins the resting ladder, so a full-chain texture rests exactly where a sampled bind wants it.

**What that ruling LOSES is worth knowing before you read a green test as evidence.**
`OpenListTrackingGpuDevice` passes trivially here, exactly as it does on the native Direct3D 11 backend, because
this backend genuinely does not need the one-open-recording rule. It is the PORTABLE guard and it says nothing
about this backend either way.

**Where transitions happen:**

| Point | Transition |
|---|---|
| Before a draw or a dispatch | each image named by a bound set the CURRENT pipeline layout declares, to `SHADER_READ_ONLY_OPTIMAL` or `GENERAL` |
| Begin rendering | each attachment to `COLOR_ATTACHMENT_OPTIMAL` or `DEPTH_STENCIL_ATTACHMENT_OPTIMAL` |
| Copy source or destination | to `TRANSFER_SRC_OPTIMAL` or `TRANSFER_DST_OPTIMAL` |
| Mip chain, per level | level N-1 to `TRANSFER_SRC_OPTIMAL` and level N to `TRANSFER_DST_OPTIMAL` |
| Resolve | source to `TRANSFER_SRC_OPTIMAL`, destination to `TRANSFER_DST_OPTIMAL` |
| `End` | everything touched back to its resting layout |

The attachment transitions ride the DEFERRED begin, so they are emitted immediately before
`vkCmdBeginRendering` and never inside the instance, where the same call would mean something much narrower. The
bound-image row is emitted BEFORE that begin, for the same reason.

**That first row covers DECLARED slots and not merely recorded ones**
([#626](https://github.com/APKiwiOrg/KhaozEngine/issues/626)), which is the flush's own limit above read from the
other end: the flush stops at the declared set count because a bind past it is an INVALID call, and this walk
stops there because a transition past it is work for an image no shader on the bound pipeline can read. It is not
a bound on DIRTY slots, which is a different question entirely, and the row would be wrong if it were: a set bound
before a dispatch is still bound at the draw after it and still owes its rule 1 transition without owing a bind.
A switch to a pipeline with fewer sets leaves the dropped slots recording their sets on purpose, and those sets
were walked here too. Where the image was already resting where the binding wanted it the tracker emitted nothing,
which is why the shipped post chain never showed an extra barrier. Where it was not, the draw moved an image out
of the layout its real consumer wants and the consumer moved it back, and in the sharp shape, a dropped set naming
a `RenderTarget | Sampled` image the pass begin itself moves, the walk was owed a transition the instant the pass
reopened, so the draw ended the pass, transitioned, reopened and the begin put the attachment straight back, at
every draw of that pass rather than once. A slot past the limit is walked again the moment a layout declares it.

**There is no PRESENT row, and its absence is a ruling rather than a gap**
([#557](https://github.com/APKiwiOrg/KhaozEngine/issues/557)). `PRESENT_SRC_KHR` is the swapchain image's
canonical RESTING layout, so the `End` row above IS the present transition: the frame's own list puts it there
under the rule every other texture already follows, inside the submit that already signals the render-finished
semaphore the present waits on. A present transition the boundary owned would have needed a command pool on the
boundary, a second `vkQueueSubmit` per frame, a third for the post-acquire discard, and a rearrangement of which
submit signals that semaphore, all on the one path with zero automated coverage anywhere. The acquire half falls
out of the discard rule above: a transition OUT of `PRESENT_SRC_KHR` names `UNDEFINED` as its old layout, which
is the second permitted discard site and which also covers a freshly created generation whose images really are
in `UNDEFINED`. The one shape it excludes, a second command list per frame binding the swapchain framebuffer, is
[#562](https://github.com/APKiwiOrg/KhaozEngine/issues/562).

**A transition to the layout an image is already in emits nothing**, and a whole boundary is ONE barrier call
carrying one barrier per image that actually moved. That is what keeps the barrier count proportional to passes
times touched textures rather than to draws. A plain render target rests in `COLOR_ATTACHMENT_OPTIMAL`, so an
ordinary pass pays nothing at either end. A post-chain target, which is a render target that is also `Sampled`
and therefore rests in `SHADER_READ_ONLY_OPTIMAL`, pays one barrier in and one back.

**Both numbers are counted through the same budget seam the binds and draws go through**, because the tracker's
emitter is SUBSTITUTABLE: the two implementations differ only in which command sink they drive, one over a real
command buffer and one over the device-free counting sink, and both reach it through the same batching function.
That substitution is what makes "no pipeline barriers on the per-draw path" an assertion that can fail. An
emitter that built its concrete sink inside its own body would leave the barrier tallies at zero whatever the
tracker did, and a budget that cannot fail is worse than no budget, because it reads as evidence.

**`VK_IMAGE_LAYOUT_UNDEFINED` as an OLD layout discards the image's contents, so it is refused.** It is the cheap
transition and the tempting one, and using it on contents that are still wanted produces output that varies by
driver and by run, which the goldens cannot tolerate and which does not throw when it happens. Two sites in the
whole backend may do it, each through its own named entry point: a texture's first-ever transition, on the setup
command buffer, and a swapchain image reacquired for a frame that will fully overwrite it. Every other caller
goes through an entry point that refuses `UNDEFINED` outright.

**As a NEW layout it is refused everywhere, including on the reacquire**, which is a different rule with a
different reason. `VUID-VkImageMemoryBarrier2-newLayout-01198` forbids it: `UNDEFINED` is the state an image is
in before anything has happened to it rather than one anything can be moved into, and a barrier naming it leaves
the image unusable to every later command in the recording. So that refusal sits in the one barrier constructor
both entry points pass through, and it has no legitimate site at all rather than two.

**Buffer uploads are not part of this.** A staged `UpdateBuffer` emits a PAIR of buffer memory barriers over the
written range with their masks narrowed to the destination's real usage, which involves no image and no layout
at all, so the layout tracker neither subsumes nor duplicates them. The pair is
[#618](https://github.com/APKiwiOrg/KhaozEngine/issues/618): the barrier after the copy makes the transfer write
visible to the reads that follow, and the barrier before it orders that write against the reads and writes that
came earlier, INCLUDING the ones in earlier submissions. Without the second one a consumer re-uploading a vertex
buffer per frame records the copy at the head of the next command buffer while the previous submission's
`vkCmdDrawIndexed` is still fetching those bytes, and nothing in the backend orders the two: submission order
alone is not an execution dependency, and the pool ring's fence waits on the submission FRAMES-IN-FLIGHT back
rather than on the immediately preceding one. Both the record-time path and the device-level setup path bracket
the copy the same way.

## Drawing: one order for five members, and the compute barriers that fall out of it

`Draw` (both overloads) and `DrawIndexed` require a graphics pipeline bound in the current recording.
`Dispatch` requires its own compute pipeline. Missing bindings throw `GpuRecordingStateException` with
`GraphicsPipelineNotBound` or `ComputePipelineNotBound`, the backend and `Command` (`Draw`, `DrawIndexed`
or `Dispatch`). Refusal precedes native commands, recorded operations, encoder or pass changes and consumption
of pending clears. Graphics and compute bindings are separate, survive framebuffer changes and pass boundaries,
and reset at `Begin`, so state from a prior recording cannot silently supply a forgotten pipeline
([#1690](https://github.com/APKiwiOrg/KhaozEngine/issues/1690)).

Both providers check dispatch group counts against the selected physical device's
`maxComputeWorkGroupCount` before dispatch changes recording state.
See the [shared dispatch refusal](../KhaozEngine.Gpu/README.md#refusals).

`SetPipeline(null)` and `SetComputePipeline(null)` throw `ArgumentNullException` with `ParamName` equal to `p`
at the call, before any native command, pass change or bound-state change. Null is not an unbind operation,
and a refused bind preserves the current pipeline
([#1808](https://github.com/APKiwiOrg/KhaozEngine/issues/1808)).

Every member of `IGpuCommandList` is live. A draw does four things before its `vkCmd*` and they are written ONCE
rather than at each of the five members, because the order is what can be wrong and a missing step renders
plausibly wrong rather than throwing:

1. **Every image the bound sets name goes into the layout that binding needs**, through the layout tracker, and
   this happens BEFORE the render pass instance opens. A barrier recorded inside a dynamic-rendering instance is
   a different and much narrower call.
2. **The deferred begin opens the pass**, folding every pending clear into a `loadOp` and emitting the viewport
   and the scissor if a framebuffer change marked them.
3. **The vertex and index binds flush**, one `vkCmdBindVertexBuffers` per contiguous run of dirty slots.
4. **The descriptor binds flush and the command issues**, as one pair with nothing between them.

**The vertex and index binds RECORD and the draw flushes them**, with a rebind of what is already recorded
emitting nothing at all. The incumbent issued `vkCmdBindVertexBuffers` inside its own `SetVertexBufferCore` with
no comparison, so a renderer that rebound one mesh's buffer before each of its draws paid a native call per draw
for a state change that did not happen. A run is cut by a clean slot and by an unbound one alike, because
`vkCmdBindVertexBuffers` takes a dense array from `firstBinding` and a binding nothing bound cannot be skipped
inside one call.

**Compute rule 1 is a REAL image barrier where the sampled bind is assembled.** A storage texture a dispatch
wrote is left in `GENERAL`, and the next draw whose set samples it moves it to `SHADER_READ_ONLY_OPTIMAL`, which
is step 1 above rather than the incumbent's queued layout restore armed by a usage flag. A resource set carries
its images as plain data resolved at CREATION, with the range each binding's own view covers: the full chain for
a sampled bind, mip 0 for a storage one. That is what hands the tracker its contains-then-collapse shape rather
than a partial overlap it would refuse. The walk covers every DECLARED slot rather than the dirty ones, because a
set bound before a dispatch is still bound at the draw after it, and it costs no native call at all in the common
frame: a texture already in the layout it is asked for emits nothing.

**Compute rule 2 guarantees in-list storage-buffer ordering without a barrier member.** A dispatch or draw
reading a storage buffer an earlier dispatch wrote sees the write, with no intermediate `End`, `Submit` or
`WaitForIdle`. Vulkan records storage accesses after both draw forms and dispatches. A later reader or writer
of an earlier write, or a writer of an earlier read, gets one global dependency barrier outside rendering.
Its source and destination stages include compute and all graphics stages, so it also orders graphics reads
before compute overwrites and publishes fragment-stage writable-buffer accesses. Read-only buffer bindings
count as reads, not writes. Independent commands and successive readers owe no barrier. Graphics sampled
images keep their separate draw-time layout transition. Ordering across command lists still requires a submit
boundary and a wait. Fragment writes additionally require the native device's `fragmentStoresAndAtomics`
feature, which this backend does not currently enable. These ordering records do not enable that capability.

**Both halves of that set stop at the declared set count too**
([#632](https://github.com/APKiwiOrg/KhaozEngine/issues/632)), which was the last walk over the bind records left
unbounded and the only one whose bound decides whether a barrier is EMITTED. A storage image has no read-only
kind and is conservatively recorded as a write. Storage buffers have explicit read-only and read-write kinds.
Neither classification makes a set reachable at an index the bound layout has no entry for, which no shader
on the pipeline can name at all. A switch to a shorter compute layout used to leave those
slots recording resources as written, and a later independent dispatch that merely bound one was answered yes.
Both errors ran the safe way, an extra global memory barrier and never a missing one, so no picture was ever
wrong. What it cost is the serialisation the written set exists to avoid, put back by a slot the dispatch cannot
reach.

**A dispatch, a copy, a mip generation and a resolve all end the pending render pass instance first**, through the
one helper that rule has, because every one of them is illegal inside one.

## Copies, the mip chain and the resolve

A texture copy is one of FOUR shapes decided by the two textures' staging flags and by nothing else, because a
staging texture is a `VkBuffer` here and each side is therefore either an image or a buffer:
`vkCmdCopyImage`, `vkCmdCopyImageToBuffer`, `vkCmdCopyBufferToImage` or `vkCmdCopyBuffer`.

**The readback direction is the one every golden takes and it is the highest-risk parity surface in the backend.**
Its region's buffer offset and row terms come from the STAGING side's software subresource layout, which
reproduces the incumbent's own arithmetic byte for byte, while the level and layer named in `imageSubresource`
come from the IMAGE side's, which need not be the same numbers. A whole-texture copy names every mip level and
every array layer at its own offset, so reading back a chain does not silently return its base level with the
rest as whatever the staging buffer held.

**The mip chain is one halving blit per level**, floored at one so a 1024 by 1 texture ends at 1 by 1 rather than
at an extent the driver refuses, with every array layer in one blit. Level N-1 goes to `TRANSFER_SRC_OPTIMAL` and
level N to `TRANSFER_DST_OPTIMAL` at each step, so the two ranges are DISJOINT every time, which is exactly the
shape the layout tracker answers per level and then collapses when the whole chain is sampled.

**`ResolveTexture` is `vkCmdResolveImage` at mip 0 layer 0, outside a render pass instance**, with both images
transitioned to the transfer layouts and left for `End` to restore. An unsupported sample count is refused at
TEXTURE CREATION rather than here and rather than clamped, because the engine selects upstream from
`SupportedMsaaSampleCounts`. A silent MSAA downgrade presents as a rendering bug.

**`SupportedMsaaSampleCounts` preserves the full shared mask across the engine's MRT attachments.** Issue #853
measured lavapipe reporting 1x and 4x with no 2x. A maximum of 4 lost that hole and let 2x reach image creation,
where it rendered a black frame. The backend now intersects the masks returned by
`vkGetPhysicalDeviceImageFormatProperties`. `MaxMsaaSampleCount` remains the highest member for compatibility.

**Both buffer-copy offsets must be multiples of four, and Vulkan is not what asks for it (17.40.0).** This
backend took an unaligned offset happily and native Metal could not, because macOS requires the alignment of its
copy selector, so the same seam call succeeded here and threw there
([#602](https://github.com/APKiwiOrg/KhaozEngine/issues/602)). The rule is the seam's now and this backend
enforces it too, after its window check, so a copy that is both out of range and misaligned still reports the
range. The size is unconstrained.

**A buffer copy gets a global memory barrier on EITHER side**, which is a deliberate departure. A `VkBuffer` has
no layout, so nothing the tracker does orders a copy out of a buffer a dispatch just wrote or into one a draw is
about to read. The incumbent emitted one barrier, after the copy, naming `VERTEX_INPUT` and
`VERTEX_ATTRIBUTE_READ` and nothing else, which ordered exactly one consumer and nothing on the source side at
all. Two calls on a path that runs once per readback is the right price for closing a hazard class a golden on a
software rasterizer cannot show.

**The staged upload path is bracketed too, and it took the sync validation tier to notice it was not.** It
carries the narrow per-range pair described under the barriers section rather than this global one, and it
originally shipped with the after half alone, on the reasoning that a barrier before the copy would order
nothing. That reasoning holds only if nothing read the destination first, which is false for every buffer a
consumer updates once per frame ([#618](https://github.com/APKiwiOrg/KhaozEngine/issues/618)). The tier reported
it as `SYNC-HAZARD-WRITE-AFTER-READ` at `vkQueueSubmit`, 138 instances across the golden family, which is
precisely the shape a golden on lavapipe passes anyway because a software rasterizer orders the same command
stream correctly regardless.

## The swapchain: reproduced where a human can see it, changed where the specification forces it

`GpuDeviceContext.CreateForWindow` builds a real windowed device: one platform surface chosen from
`GpuWindowKind` (Win32, Xlib or Wayland, never all three, and never a Cocoa one because phase 4 brings a real
Metal backend rather than MoltenVK), candidates filtered on whether their graphics family can present to that
surface, `VK_KHR_swapchain` on the device, and a swapchain the present boundary acquires from, resizes,
recreates and presents. `IGpuDevice.SwapchainFramebuffer` hands back the SAME object for the whole life of the
device and everything underneath it moves.

**Nothing in this section runs in CI, on any leg, ever.** A headless Vulkan device enables no surface extension
at all, which is what lets the golden suite run on a machine with no display server, so a green golden leg is
not evidence about anything here. What IS asserted device-free is the ordering: when the recreate runs, how many
retries follow it, what an imageless frame binds, what is destroyed after what, and when the acquire-wait
counter ticks. A human at a window is the only instrument for the rest, which is why the create-info is decided
in a pure function that a plain test can read value by value.

**Swapchain create info.** The window uses `B8G8R8A8_UNORM` in `SRGB_NONLINEAR`,
`min(maxImageCount, minImageCount + 1)` images, `COLOR_ATTACHMENT | TRANSFER_DST` usage,
and `OPAQUE` composite alpha, with clipping enabled by default. It has no MSAA or depth attachment.
Present mode is `FIFO_RELAXED` then `FIFO` under a vsync request and `MAILBOX`
then `IMMEDIATE` then `FIFO` without one. `FIFO_RELAXED` under a vsync request permits tearing on a late frame
and is arguably the wrong answer, and it is reproduced anyway: the pacing work
([#380](https://github.com/APKiwiOrg/KhaozEngine/issues/380)) is where that gets decided with a measurement, and
moving the variable underneath it would make every pacing capture taken here incomparable with every one taken
against the incumbent.

**The usage flags.** `TRANSFER_DST` lets a copy or a clear write into a swapchain image. Copying one out needs
`TRANSFER_SRC`, which the incumbent never asked for. The device implements `IGpuSwapchainCapture`, and setting
`SwapchainCopySourceRequested` queues a swapchain recreation at the next present boundary, the same path a vsync
change takes. The policy adds `TRANSFER_SRC` only when the request is on and the surface's `supportedUsageFlags`
include it. Otherwise it logs that frame capture is unavailable and creates the swapchain with the base bits, so a
request never costs the window its swapchain.
Both Vulkan providers disable clipping when they grant `TRANSFER_SRC` so every captured pixel is defined, including obscured regions.
`SwapchainCopyable` reads the usage the current generation was
created with, so the frame that made the request, a surface without the bit and the orphan target all read false,
and `CopySwapchainColor` throws `InvalidOperationException` then. `SwapchainCopySupported` tells the permanent
case apart: it is true only when the surface's `supportedUsageFlags` include `TRANSFER_SRC`, is read again with
the other surface facts on every recreate, and is false on a headless device. The copy ends the pass first, which applies a
pending clear, moves the image from `COLOR_ATTACHMENT_OPTIMAL` to `TRANSFER_SRC_OPTIMAL` through the layout
tracker, and `End` restores it to `PRESENT_SRC_KHR`. A list that never bound the swapchain framebuffer in its
recording is refused with `InvalidOperationException`: it would find the image at rest in `PRESENT_SRC_KHR`,
where a transition out discards, and its submit would not wait on the acquire. Clearing the request recreates the
swapchain without the bit.

**Two departures, both bugs rather than behaviours.** `preTransform` reads the surface's own `currentTransform`
rather than being hardcoded to `IDENTITY`, which is wrong on any device reporting a rotation. And the
incumbent's sRGB fallback compared a variable it had already set to `VK_FORMAT_UNDEFINED` against an sRGB
format, so its intended throw was dead code. The refusal here is real. Reproducing a bug a different device WOULD
reach is not parity.

**The next image is acquired at the present boundary**, before recording starts. The image's first layout
transition uses the same pipeline stage as the acquire semaphore wait in the submission. A draw or clear
starts at `COLOR_ATTACHMENT_OUTPUT`. A capture that copies the image first starts at `TRANSFER`. The
submission signals that image's render-finished semaphore, which the present waits on.

**The acquire semaphores are a ring indexed by a monotonic acquire counter, NEVER by image index.** The
semaphore is handed to `vkAcquireNextImageKHR` before the index is known, so indexing by image index reuses one
that may still be pending from an acquire that returned a different image. It is the most common Vulkan
swapchain bug and it manifests as a validation error and an intermittent hang rather than as a clean failure.
The ring is `max(FramesInFlight, imageCount) + 1` entries, sized on the maximum because acquires are paced by
the presentation engine while recording is paced by the frame loop. Render-finished semaphores are per IMAGE
rather than per frame, because a present of image 2 must not wait on a semaphore the submit for image 0
signalled.

**An out-of-date acquire triggers one recreate and one fresh acquire at that boundary.** A failed acquire
leaves its semaphore unsignalled. If the retry leaves no image, the framebuffer exposes a device-owned orphan
target at the current extent clamped to at least one pixel. Frames still submit and count toward `FramesBegun`.

**A minimised window is survivable by arithmetic rather than by a special case.** Its surface reports every
extent as zero, the clamp against those bounds produces zero, and the resulting spec reads as not creatable, so
`vkCreateSwapchainKHR` is never called at a size the specification forbids. That is the whole guard, and it
lives in the same pure function every other extent goes through.

**A resize, a runtime `SyncToVerticalBlank` change and a checked `vkQueuePresentKHR` result all queue the SAME
recreate**, coalesced and applied at the next present boundary on the submit thread, where the recreation
provably owns the queue and no recording is in flight. `ResizeSwapchain` stores a number and returns: no lock, no
native call, nothing that can block, so a window callback on any thread is safe. Vulkan cannot change a
swapchain's present mode in place, so vsync is a full recreate here rather than the argument of a present call
it is on Direct3D 11. The incumbent ignored `vkQueuePresentKHR`'s result entirely.

Recreation and close drain graphics work and pending presents before releasing a generation's swapchain,
image views and semaphores. With swapchain maintenance, each present attaches its image's completion fence.
Out-of-date and surface-lost results still enqueue the wait. An out-of-memory result leaves the fence unarmed.
A wait-only queue submission consumes the acquire signal for an unused image or the render-finished signal
for a submitted frame abandoned before present. Recreation publishes the replacement views on the same
framebuffer before destroying the old views.

Both providers keep older windowed drivers usable with a best-effort present queue idle fallback and log one
warning when opening a device on that path. Vulkan does not guarantee that queue idle releases
presentation engine references without the maintenance extension. The fallback cannot qualify a paired
window-system run. [Vulkan swapchain semaphore reuse](https://docs.vulkan.org/guide/latest/swapchain_semaphore_reuse.html)

Device loss ends presentation and still permits destruction of owned native objects. After the drain,
windowed close attempts independent child releases in dependency order. It destroys the device only
after all mandatory children have been released, then destroys the surface and returns the instance
lease. Pipeline cache persistence is best effort. Unresolved child or device ownership retains the
device, surface, instance lease and borrowed host window with `VulkanResultRefusal.PresentationCloseInconclusive`.
This includes a release that failed earlier when recreating the swapchain or switching to the orphan target.
If an earlier drain failed before release began, final close can drain and release that generation.
A failed surface release after device destruction retains the surface, instance lease and host.
`GpuDeviceContext.Dispose()` reports these stored managed Vulkan failures as
`GpuCloseException` with `GpuCloseRefusal.Unrecoverable`. Another disposal attempt gives the same refusal.
The host may hide the window and must keep it alive until the process ends.
[Vulkan device destruction](https://docs.vulkan.org/refpages/latest/refpages/source/vkDestroyDevice.html)

**A creation that fails at a creatable extent takes the old generation with it, and keeping it would be the
bug.** `vkCreateSwapchainKHR` retires the swapchain handed to it as `oldSwapchain` as an effect of the CALL
rather than of the call succeeding, and a retired swapchain may already have had the images nothing had acquired
freed underneath it. So a boundary that kept its old generation would not be holding live views, it would be
naming images the driver may have taken back, and it would hand the same retired handle to the next attempt,
which the specification forbids outright. The failure retires the old generation, binds the orphan target and
retries with no old swapchain to pass, exactly as a zero-extent surface does.

**Nothing the recreate reads can throw out of `Present`.** The surface capability query REPORTS its result the
way the acquire and the present do rather than throwing, which matters most for `VK_ERROR_SURFACE_LOST_KHR`,
because the capability re-read is the first thing a recreate does and is therefore the first place a window that
died under a running frame loop shows up. A surface reporting no formats at all is read as a failed format query
rather than as a surface with none, and a surface format `GpuPixelFormat` cannot name is caught rather than left
to escape, since the format ladder's last arm takes the surface's first format when it offers no BGRA8 at all.
All three bind the orphan target and say so once. The device CONSTRUCTOR still refuses on all three, because a
windowed device that cannot describe its own surface has nothing to hand back.

**One process holds a headless device and a windowed one only in that ORDER: windowed first.** A live
`VkInstance`'s extension list is fixed at creation and Vulkan offers no way to add one afterwards, and a
windowed list adds `VK_KHR_surface`, a platform surface extension and available surface maintenance dependencies. So a headless
device asked for while a windowed one is live is served by that instance, which is what makes a client that
opens a window and then takes a `Render3DSnapshot.Capture` work on Linux. The other order is a real shortfall
and throws `VulkanInstanceUnsupportedException` with `ConfigurationIncompatible`, carrying the live
and requested window and validation fields. A windowed device on a DIFFERENT platform surface and any change of
validation rung use the same refusal, since the layer is a `vkCreateInstance` argument. Run the refused shapes in separate
processes. Serving them would mean either a second instance, which abandons the single-instance decision
quietly, or creating every instance with the surface extensions, which takes the golden leg down on a machine
with no display server. Widened from a strict key match in 17.40.0
([#543](https://github.com/APKiwiOrg/KhaozEngine/issues/543)), which had refused the very ordering this
paragraph prescribes.

## Environment controls

**`KHAOZ_NATIVE_VULKAN_LOADER` names the Vulkan loader library** the C++ backend opens. Unset, it opens
`vulkan-1.dll` on Windows and `libvulkan.so.1` on Linux. It is for tests and diagnosis, and the named library
runs with the rights of the game.

**`KE_VULKAN_DEVICE` selects a physical device.** Use `llvmpipe`, `discrete`, `integrated`, `cpu`, a zero-based
enumeration index or a case-insensitive substring of the device name. Unset chooses among the devices that meet
the backend's requirements. On Windows it takes the first discrete GPU, then the first other GPU, then a CPU
device. Elsewhere it takes the first one in the driver's order, which `DRI_PRIME` and the Mesa device selection
layer control. The managed backend and the C++ backend share the rule. A request that cannot be honoured warns
with the enumeration and uses that default instead. An explicit index never bypasses the capability requirements.

**`KE_VULKAN_VALIDATION` selects a validation level.** Unset or `0` disables validation. `1` enables
`VK_LAYER_KHRONOS_validation` and a debug-utils messenger. `strict` adds an error latch that throws at the next
controlled engine point. `sync` adds synchronization validation and reports hazards without that latch. Values
are case-insensitive and trimmed. `false`, `no` and `off` also disable validation, while `true`, `yes` and `on`
enable the `1` level. An unrecognized value warns and leaves validation off. A missing validation layer warns
and allows creation without it. Install `vulkan-validationlayers` on Linux or the Vulkan SDK elsewhere.
The C++ backend does the same for headless and windowed devices and reports that validation is not armed. The
native library has a refusal reason of its own for a layer the loader does not list, so a layer that is installed
but cannot start is still refused with `MessengerUnavailable`.

The C++ backend chains the `VK_KHR_portability_subset` structures on MoltenVK. A validation layer that does not
know the extension, such as Homebrew's 1.4.370, rejects them. The C++ backend reports those two messages as
warnings, so they do not raise the error count or latch `strict`. It matches the exact VUID and the rejected
structure type. The same VUID for any other structure is still an error.

When `CI=true` (case-insensitive) or `CI=1`, every requested validation rung requires a debug-utils
messenger. A missing messenger refuses instance creation with `VulkanValidationException`, reason
`MessengerUnavailable`, and `Site=vkCreateDebugUtilsMessengerEXT`. This applies to strict and sync jobs,
including shards. Validation off is unaffected. Outside CI, missing diagnostics still warn and allow
rendering. A successful messenger creation is logged before validation is announced as active.
The native `VulkanValidationComputeGpuTests` positive control deliberately breaks the reserved messenger
flags rule and checks the engine pump and strict latch. Its isolated recording logger captures the expected
error without exempting real errors from the CI log scan. Headless tests cannot establish native validation
coverage. Historical zero-message runs without a messenger remain unproven (#1539).

**`KE_VULKAN_FRAMES_IN_FLIGHT` sets pipeline depth from 2 through 16, default 3.** It sizes each command list's
command-pool ring and each uniform buffer's segments. An invalid non-blank value warns and retains 3. More
frames use more memory and can increase latency. The acquire semaphore ring uses
`max(FramesInFlight, imageCount) + 1` entries.

**`KE_VULKAN_VALIDATION`'s messages go to YOUR logging, so a session with neither an async-flow scope nor a process manager selected sees none.** The pump writes through the ambient
`Log` facade in `KhaozEngine.Diagnostics`, and that facade discards messages when neither an async-flow scope nor
a process manager is selected. A `Log.Use(manager)` scope can receive entries on its current async flow without
`Log.Configure`, but a construction-only scope does not guarantee capture of later native callbacks on unrelated
driver threads. For native validation callbacks, configure a process `LogManager` with a `ConsoleSink` (or any
other sink) through `Log.Configure` before creating the device, because unrelated driver threads need not inherit
the calling execution context. Arm the lever with neither selected and the layer still runs, the rate limiter
still counts, `strict` still latches and throws at the next controlled point, and not one message is printed
anywhere. The Khronos layer's own stdout is independent of that and arrives either way, which is why such a run
can look half instrumented: layer output present, engine-formatted validation lines absent. The engine's own CI hit
exactly this, and its test host now configures a sink whenever the lever arms a rung
([#565](https://github.com/APKiwiOrg/KhaozEngine/issues/565)).

**`KE_VULKAN_PIPELINE_CACHE` controls the persisted `VkPipelineCache`.** Point it at a directory to relocate the
blob (a CI workspace, or a machine whose local app data is not writable), or set it to any of `off`, `0`,
`false`, `no` or `none` to compile every pipeline fresh, which is what to do when you are chasing a pipeline
miscompile and want to be sure of what ran. Any other value is a directory path taken verbatim, which is why the
disable words are a set rather than `off` alone: `KE_VULKAN_PIPELINE_CACHE=0` naming a cache directory called `0`
beside the working directory is the failure that set exists to prevent. Turning it off does not turn off the
in-process cache, which is worth having on its own because several shipped programs differ only in blend or depth
state and their pipelines share compiled stages within one run.

**`KE_VULKAN_ACQUIRE=stall` restores the incumbent's acquire exactly**, for the frame-pacing A/B and for nothing
else: a blocking `vkWaitForFences` on the acquire, a submit carrying no image-availability wait semaphore, and a
present carrying no wait semaphore. Unset, or `semaphore`, is the shipped path. An unrecognised value warns and
keeps the default, because this variable exists to settle a measurement and a mistyped value that silently left
the default in place would produce a capture that reads as evidence about the other side.

It is **NOT usable with `KE_VULKAN_VALIDATION`**, and that is a documented limitation rather than a defect:
presenting with no wait semaphore is the specification violation the mode exists to reproduce, so the layer
reports it on every present and buries whatever else it found. Both variables set together WARN and both stay
on, because turning a diagnostic session into a startup failure is the wrong trade.

The C++ backend has only the semaphore acquire. A windowed device warns that `stall` has no effect there.

Unlike the frames-in-flight knob this one keeps a SECOND IMPLEMENTATION alive, so it is REMOVED at rollout gate
4 and the losing path deleted with it, whichever way the measurement goes. A switch that outlives its bet is how
phase 2 ended up with a gate blocked behind an unresolved A/B and two drivers still shipping. The measurement is
read off `AcquireWaitCount` and `AcquireWaitMs` rather than off mean frame time, with the frame cap and vsync
both OFF, because a machine pinned at its refresh rate produces the same mean in both positions by construction.

## Capabilities: zero permitted differences, the counter fill, and the two header fields

`VulkanCapabilityRead` assembles `GpuCapabilities` with **no device in it**. Five of the ten members are
constants of the configuration this backend creates rather than answers a device gives: `ClipSpaceYInverted` is
false because the viewport carries negative height, `DepthRangeZeroToOne` and `SamplerLodBias` and
`SupportsCompute` are core Vulkan, and `SupportsCompletionFences` is true because a fence here is a value on the
device timeline that `vkQueueSubmit` itself signals. Four arrive as plain data off the physical-device read: the
reported name, the `samplerAnisotropy` bit the feature chain settled, the `R32_SFLOAT` format-properties read
behind `SupportsShadowMaps`, and the smaller of the `maxColorAttachments` and `maxFragmentOutputAttachments` limits
behind `MaxColorAttachments`, since a fragment shader writes each attachment through its own output. So every rule
that decides what the engine believes about the device is a plain `[Fact]` on a machine with no Vulkan loader.

`MaxStorageBufferRangeBytes` also copies `VkPhysicalDeviceLimits.maxStorageBufferRange` from that selected
physical-device read into the public capabilities. It bounds each whole storage descriptor independently,
not the sum of allocations or the device's available memory. Zero means no limit was retained.

**The parity bar was ZERO permitted differences, and it was stricter than the Direct3D 11 backend's for a reason
rather than by preference.** That backend exempted `SupportsCompletionFences`, because Veldrid's Direct3D 11
fence was a CPU-side submit receipt and the native one is real, so the incumbent's answer was a defect the native
backend corrects. Nothing here was in that position: `VeldridMap.SupportsCompletionFences` already answered true
for `GraphicsBackend.Vulkan`, so a difference `NativeVsVeldridVulkanCapabilityParityTests` found was a bug in
this backend until proven otherwise, and that test carried the reflection check holding its comparer against
every public member of `GpuCapabilities`. The bar was met, and it went away with the incumbent in 18.0.0.

**The device name the seam carries is the driver's own, and it is not the one the log prints.**
`VulkanDeviceFacts.DeviceName` substitutes `unnamed device 0x…` when a driver reports nothing readable, because a
rejection line naming an empty string is a line nobody can act on. The incumbent made no such substitution and
`GpuCapabilities.DeviceName` was compared string for string, so the capability read takes
`VulkanPhysicalDeviceRead.ReportedDeviceName` instead: verbatim, empty when the driver reported nothing, which is
exactly what the seam's own doc says empty means. There is **no whitespace trim on either path**, because the
incumbent did not trim and trimming one side alone would have failed parity on every machine whose vendor pads
its name.

**`SupportsShadowMaps` asks `R32_SFLOAT` for COLOUR attachment plus sampled image**, held as
`VulkanPhysicalDeviceReader.ShadowMapFormatFeatures` with the decision split off the driver call so the bits are
assertable device-free. Asking for the depth-stencil attachment bit instead, which the capability's name
suggests, is not a stricter question but a structurally false one: `R32_SFLOAT` is a colour format and no driver
reports that bit for it. The pass wants this pair anyway, since `ShadowMapRenderer` creates the atlas as
`R32Float` with `RenderTarget | Sampled` and hangs a separate depth-stencil off it, and it was also the parity
answer, since `VeldridMap.SupportsShadowMaps` asked `GetPixelFormatSupport` for the same two.

**The supported MSAA set is a real driver reading.** The backend asks
`vkGetPhysicalDeviceImageFormatProperties` for each MRT format and intersects the returned sample-count masks.
`AntiAliasing.ResolveFor` chooses the largest supported member no greater than the request, while a direct texture
request for a missing member throws before image creation.

**Both providers report nine device readings.** On managed Vulkan, the drain pair comes from the timeline,
the backpressure pair includes command-list and uniform-ring stalls, and the off-timeline pair measures pending
ring patches. `FramesBegun` and the acquire pair come from the swapchain boundary. On C++ Vulkan, the timeline
records drain and ring waits, and queued uploads track the deferred writes to busy uniform segments through
retirement. [Native counter ABI](../native/README.md#gpu-domain) A headless device reports zero for
frames begun and both acquire fields because it has no swapchain and opens no frame at this seam, which is literally true of such a
device rather than a placeholder, and `HasValue` is true throughout so a capture carries columns rather than
nothing. The row against a real device asserts the channel NAMES the projection carries and not their count,
since once `HasValue` is true the count is a property of `GpuTelemetryChannels.For` rather than of this
backend's fill. **`DrainCount` is not comparable against the Direct3D 11 native backend's**: that one counts every
`WaitForIdle`, because its drain must signal and flush to know it is idle, and this one counts only the drains
with outstanding submissions, because comparing the timeline counter against the last submitted value genuinely
means idle here. `DrainMs` is comparable, since the drains this one skips cost about nothing.

**Both `GpuDeviceDiagnostics` fields are live members and both reach the session header.** `softwareAdapter` is
`deviceType == Cpu || driverID == MesaLlvmpipe`, landing in the EXISTING telemetry field rather than a new one,
and `deviceLossReason` carries the latch the device-loss row sets at the fault site. Live rather than
creation-time arguments because a loss happens at an arbitrary moment long after creation.

**The two-device rows RUN on the `vulkan-native` leg** ([#529](https://github.com/APKiwiOrg/KhaozEngine/issues/529)),
against lavapipe, and a green run anywhere else is still not evidence about this backend. Their early returns
read the backend's own functional probe rather than an operating system, since Vulkan is not a Windows API, and
that early return is exactly what `KE_VULKAN_REQUIRED=1` turns into a hard failure on the leg that declares a
native device mandatory. Without it, a loader regression there would empty those rows into passing tests with no
assertions in them, and a dormant row does not skip, so nothing downstream could notice.

## Why there are no platform guards, and why nobody should add them

`KhaozEngine.Gpu.D3D11` targets `net10.0` deliberately rather than `net10.0-windows`, and carries a
`[SupportedOSPlatformGuard("windows")]` entry point over every `NoInlining` Vortice body so that the Direct3D
interop stays off the load path on macOS and Linux, with CA1416 turning the boundary into a compile-time rule.
That whole apparatus exists because Direct3D is a Windows API being shipped in an assembly that must load
everywhere.

**Vulkan is not a Windows API, so none of it has an analogue here (decision V-P1).** The same managed code runs
on Windows and Linux, the loader is resolved at runtime rather than being a platform-pinned import, and a
machine without one fails the functional probe and routes through the engine's existing fallback. The assembly
loads harmlessly on macOS, where phase 4 ships a real Metal backend and this one is never selected.

So the absence of `[SupportedOSPlatformGuard]`, of `NoInlining` bodies, and of an OS-suffixed TFM is a
simplification rather than an omission. It is written down here because the failure mode is somebody reading
the D3D11 package as a template, noticing the guards are missing, and adding them back by analogy. That would
add a boundary this backend does not have, and every member behind it would then be a member the tests have to
reach through.

## The binding, and the spike that proves it

The Vulkan binding is **`Silk.NET.Vulkan`** plus `Silk.NET.Vulkan.Extensions.KHR` and
`Silk.NET.Vulkan.Extensions.EXT`, pinned to the **`2.23.0` line the windowing, input and audio stacks already
pin** (decision V-P2, argued in full in section 3.1 of the design). The short version: the Silk.NET family is
already trusted and already load-bearing in this engine, a Vulkan binding off the same generated line adds a
package rather than a vendor, shares `Silk.NET.Core` with what is already in the graph, and rides an upgrade
the engine already performs in lockstep. Its generated API accepts the engine's native context and supports
per-instance and per-device extension bindings (`TryGetInstanceExtension` and `TryGetDeviceExtension`).
`Vortice.Vulkan`,
hand-rolled P/Invoke, TerraFX and vendoring Veldrid's own `Vulkan.*` namespace are each argued and rejected
there.

`Internal/VulkanBindingSpike.cs` is what holds that decision honest. It is one file of never-called static
methods, one per area, covering the API surfaces the design spends:

- The loader entry points above, plus `VK_EXT_validation_features` chained into instance creation for the
  synchronization-validation rung.
- The device feature chain: `VkPhysicalDeviceFeatures2` with the 1.2 and 1.3 feature structures on its `pNext`,
  which is both how the device probe reads support and how device creation enables features by name.
- Timeline semaphore creation, host signal, host wait, the non-blocking counter read, and the submit-side value
  structure.
- `vkCmdBeginRendering` and `vkCmdEndRendering` with `VkRenderingInfo` and its attachment structure, plus the
  pipeline-side `VkPipelineRenderingCreateInfo`.
- `vkCmdPipelineBarrier2` with `VkDependencyInfo` and all three barrier2 structures.
- Dedicated allocations in both directions: `VkMemoryDedicatedRequirements` on the requirement query's `pNext`,
  and `VkMemoryDedicatedAllocateInfo` on the allocation that acts on the answer.
- The three platform surface extensions (Win32, Xlib, Wayland), and the four `VK_KHR_surface` queries the
  swapchain is sized and the presenting queue family is chosen from.
- The swapchain's whole cycle: create, image enumeration, acquire, present, destroy.
- The `VK_EXT_debug_utils` messenger with its callback signature, plus object naming.

It exists to fail at COMPILE time if a binding regression, a downgrade or a rename lands, so the failure
surfaces in the change that caused it rather than in whichever row first needed the member. The swapchain and
surface entries are the ones that most earn their place: every GPU CI leg in this repo is headless, so those
design sections have no automated coverage at all, and a binding surprise there would otherwise land in a
hand-run windowed session many rows later.

Be clear about what it is and is not. It is a compile tripwire over an API inventory, and that is the entire
claim: nothing in the list is ever called, so nothing here says a single one of those calls behaves correctly at
runtime. The one runtime observation anywhere near this package is the loader smoke below, which is a single
local run and covers the loader alone.

**Verdict, taken once and recorded here: the binding is sufficient.** Every API listed above exists on the
`2.23.0` line with the shape the design assumes, so decision V-P2 stands and the named replacement
(`Vortice.Vulkan`) is not taken. One constraint the design's prose did not state came out of the spike: Silk.NET
types the debug-utils callback as a CDECL function pointer, so the messenger callback must be
`[UnmanagedCallersOnly]` and therefore cannot capture. That is a compile error rather than a wrong ABI, which
is the right failure direction, and it constrains the row that wires the validation pump.

## The Linux loader, measured locally rather than assumed

`.github/workflows/cross-platform-gpu.yml` used to carry a step titled "Symlink libdl / libvulkan for Veldrid
(Linux)". It existed because Veldrid's Vulkan binding P/Invoked the bare names `libdl` and `libvulkan`, while
modern Ubuntu ships only the versioned `libdl.so.2` and `libvulkan.so.1` with no unversioned development
symlink, so the device init threw `DllNotFoundException` before anything rendered. Silk.NET is supposed to
resolve through `Silk.NET.Core`'s native-context search, which includes the versioned soname, and therefore to
need no such step. That was asserted by a design draft and would have been expensive to discover in the
swapchain row, so it was checked here first.

**It resolves.** Measured on a developer machine, in a LOCAL `amd64` Ubuntu 25.10 Apple container running under
Rosetta, with `mesa-vulkan-drivers` 25.2.8 and lavapipe pinned through `VK_ICD_FILENAMES`, with **no unversioned
`libvulkan.so` present** and the bare name confirmed unresolvable in the same process as a control:

```
precondition: NO unversioned /usr/lib/x86_64-linux-gnu/libvulkan.so
CONTROL dlopen("libvulkan"): FAILED as expected -> Unable to load shared library 'libvulkan' ...
Vk.GetApi(): OK
vkEnumerateInstanceVersion: Success -> 1.4.321
vkCreateInstance(apiVersion=1.3): Success
physical devices: 1
vkDestroyInstance: OK
```

So the native Vulkan CI leg needs no symlink step of its own, and it has none: the step went away with the
Veldrid Vulkan leg in 18.0.0, along with the capability-parity test that created a VELDRID Vulkan device beside
the native one on whichever leg it ran and was the reason the step had to stay scoped to the OS rather than to
the incumbent leg ([#540](https://github.com/APKiwiOrg/KhaozEngine/issues/540)).

Two caveats on how far that carries, because the run above did NOT happen in CI. It was one local container,
not a workflow leg, so what it establishes is that Silk.NET's native-context search finds a versioned soname
with no unversioned symlink present, which is a property of the binding rather than of any particular runner.
And the Mesa version is not CI's version: `cross-platform-gpu.yml` installs `mesa-vulkan-drivers` unpinned on
`ubuntu-latest`, and nothing has yet recorded what that resolves to, so 25.2.8 is EXPECTED to match CI and is
unverified until the `vulkaninfo` record in
[#541](https://github.com/APKiwiOrg/KhaozEngine/issues/541) lands. Neither caveat changes the conclusion about
the symlink step, and both are worth stating before somebody cites this section as a CI result.

## Vulkan package dependencies

The backend uses Silk.NET Vulkan bindings and the engine GPU interfaces. The public API guard checks
the registration surface and prevents backend types from appearing in consumer signatures.
`GpuPublicApiTests.PackageableRuntimeAssemblies_DoNotReferenceSourceShaderCompilers` checks the runtime
assemblies for source-compiler references.

## Layering

```
KhaozEngine.Gpu.Vulkan -> KhaozEngine.Gpu                     (the only direction. Gpu never references a backend package)
KhaozEngine.Gpu.Vulkan -> KhaozEngine.Diagnostics             (the probe's one log line, same as the D3D11 instance)
KhaozEngine.Gpu.Vulkan -> KhaozEngine.Native
KhaozEngine.Gpu.Vulkan -> Silk.NET.Vulkan(+.Extensions.KHR/.EXT)   (its subject matter)
KhaozEngine.Gpu.Vulkan -> Veldrid*                            (never, asserted two ways)
```

`Internal/Cpp` is the C# side of the C++ backend. It uses only itself, `Internal/Shared` and the public types of
the package, so the managed backend can go without touching it. The other files under `Internal` are the managed
backend. When both backends use a type, its shared half sits in `Internal/Shared` and the rest in a `.Managed.cs`
file.

The C++ backend uses the native GPU domain for buffer and texture transfers,
samplers, compiled graphics and compute programs, submission and readback. It uses the same negative-height
viewport as the managed provider and reports `ClipSpaceYInverted` as false. The C++ backend uses the
SPIR-V entry point emitted by the shader build and applies the Vulkan float-controls policy for
[precise vertex and compute stages](../docs/SHADERS.md#precise-compute-math).
`SupportsShaderFloatControls` reports binary32 float controls independently of `SupportsCompute`.
The shared shader request observer sees bundle payloads and
refused legacy attempts at the factory of the C++ backend, so the textured scene's bundle-only guard
covers both Vulkan providers. See [the native package](../native/README.md#gpu-domain)
for supported texture formats, validation and runtime requirements.

The C++ backend validates windowed requests through the native bridge. Win32, Xlib and Wayland use the
[foreign-window admission route](../native/README.md#gpu-domain) on the window owner thread.
The Win32 bridge resolves the actual HINSTANCE. Host preparation and native admission run outside the
context lifecycle gate. The caller keeps the borrowed window alive, and drawable availability comes from
the host. Hidden or unconfigured windows are unavailable even when the planned extent is positive.
The C++ backend exposes a stable, borrowed `SwapchainFramebuffer` with one
single-sample color output. It binds the acquired image at recording time and uses the ordinary
`Present()` boundary to queue presentation and acquire the next image. A sealed recording targeting
an earlier image raises `VulkanPresentationException` with its recorded and current publication
sequences, even when the framebuffer object and dimensions are unchanged.

The frame route coalesces resize, VSync and capture requests, including zero extent and same-size restore.
It uses an orphan of the same color format while the drawable is suspended or the surface is lost.
The boundary that loses the surface logs the managed provider's ERROR line once.
Entering the suspended state refreshes capture support from the surface without creating a swapchain.
The internal windowed device implements [`IGpuSwapchainCapture`](../KhaozEngine.Gpu/README.md#igpuswapchaincapture).
Window frame taps request transfer source usage, then record a copy of the image bound by the frame's
own list. The C++ backend materializes a pending clear before copying. A superseded binding reports
`SwapchainNotBound`. Taps use the normal fenced staging path to read the copy.
The C++ backend close drain waits for submitted commands up to the native window close budget.
It leaves device ownership intact and can be tried again after a timeout. On a lost device it
returns at once. Definitive close retains all outstanding presentation ownership until graphics work and
the matching fences complete, or until the present queue is idle on a driver without swapchain maintenance.
On MoltenVK close retires completed timestamp submissions without allocating a fence snapshot.
`GpuDeviceContext.Dispose()` throws `GpuCloseException` exactly when the device or its host lease remains.
Vulkan allows the host to hide the window during close. Process window events and retry after `WorkPending`,
wait for the active call to return after `DeviceBusy`, and move to the window owner thread after `OwnerThreadRequired`.
A successful return or a plain `GpuDiagnosticFailureException` allows the host to destroy the window. A
`VulkanResultException` with `PresentationCloseInconclusive` remains in the `gpu.context.dispose.native` failure
when the backend reports that refusal. A timeout waiting for an unused acquire reports `vkWaitSemaphores` and the
`Timeout` result token. A timestamp fence
timeout reports `vkWaitForFences` with the same result token. A post-drain registry
allocation failure reports `detach_device` with null `ResultCode` and `ResultToken`. `AppWindow` retains
the window while close is pending and retries the C++ backend when the owner thread calls `Dispose()` again.

Headless `Present()` advances the uniform segment and releases retired resources once their
submissions complete. The next recorded uniform write uses the segment opened by `Present()`.
The C++ backend leaves queued setup work alone and waits only if the next uniform segment is busy.
Even when idle, `Present()` checks for device loss and reports it through `Diagnostics.IsDeviceLost`.
`Present()` throws `ObjectDisposedException` after disposal. Headless `ResizeSwapchain()`
has no effect, including during teardown.

Compiled compute requests reach the shared native shader contract for payload validation.
Bindings use logical descriptor sets and slots. Distinct SPIR-V slots can share a reflected
Metal index. Malformed requests report `ShaderValidationArgumentException` with the relevant
[shader refusal identifiers](../KhaozEngine.Gpu/README.md#refusals).
The headless C++ backend reports `SupportsCompute` and checks the compute entry's local size
against the program and adapter limits.
Compute pipelines use the same ordered layout cache as graphics. A compute bind ends any open
rendering scope. Draws and dispatches order conflicting accesses to resources in their active
sets. Storage images expose a mip-zero view covering all array layers, including for store-only
textures. The recording transitions the view to general layout before shader access.

Engine test hosts choose the provider before discovery with `KE_VULKAN_TEST_PROVIDER`. `control` is the
managed provider and `candidate` the C++ backend, each in its own process, including the textured golden.
Unset, the engine's tests, the published TestKit and applications use the C++ backend. See [cross-platform testing](../docs/CROSS-PLATFORM.md#ci-matrix-githubworkflowscross-platform-gpuyml)
for the hosted selector, stage checks and receipts.
The non-packable friend assembly `KhaozEngine.Gpu.Qualification` opens the C++ backend for [desktop qualification](../docs/CROSS-PLATFORM.md#desktop-startup-qualification).

If Vulkan rejects an immediate buffer update for host or device memory exhaustion,
the C++ backend releases the upload's command pool, staging storage and buffer reference
before returning the error. The caller can retry without an intervening drain.

A write map of the C++ backend waits for the staging resource's last submitted use before exposing
host memory. The wait targets that submission and runs outside the device lock.
Both Vulkan providers refuse fenced readback on an explicitly mapped staging resource with
`AlreadyMapped`, the active map mode and requested mode `Read`. Resetting a fence detaches its
previous target even while that work is pending. Submit requires an unarmed fence. Keep the fence
unreset while an outstanding read depends on it.
The managed Vulkan write map has no GPU wait, so callers using it must avoid overlapping
GPU access themselves.

Resource sets of the C++ backend allocate pooled descriptors for uniforms, structured buffer windows,
sampled and storage textures, and samplers. Layout visibility follows the declared shader stages.
Both providers report the adapter's per-stage storage buffer limit through
`GpuCapabilities.MaxFragmentStorageBuffers`.

The C++ backend's managed command list leaves out a graphics bind of what the recording last bound to the same
slot. After recording into that list through the native GPU ABI, call
`(list as IGpuCommandListNativeRecording)?.AfterNativeRecording()` before the next managed bind. Such a repeated
bind also returns inside a validation callback, after a submit with an unknown outcome and while another thread
ends the list, where a new bind and the next draw are refused.

Graphics pipeline creation in the C++ backend checks the compiled program's bindings against the
declared resource layouts before calling native code. The Vulkan pipeline uses dynamic-rendering
formats from its output description and shares a pipeline layout with the same ordered set layouts.

The C++ backend reports color and depth attachment usage combinations under
`GpuCapabilities.AttachmentUsages`. Its sparse MSAA mask intersects the render target format
and usage queries with the adapter's framebuffer sample limits. Pipelines and framebuffer
attachments use the requested sample count. Texture
creation queues a transparent black color clear or a zero depth and stencil clear over the
entire attachment. Framebuffers use mip zero and layer zero of their attachments. Deferred
clears fold into dynamic-rendering load operations and an open pass clears its attachments
in command order. Color attachments can be copied to staging for readback.

The C++ backend retains textures referenced by an open setup recording. Disposing the texture
revokes its public handle immediately. The setup recording keeps the image alive until
a release point collects it after completion. Device teardown releases images in setup
recordings it never submitted. A device-level buffer update submits its own recording
and retains its destination through completion. Render3D's shared construction rollback
drains before releasing resources because the managed Vulkan provider still needs that
ordering. [Issue #1997](https://github.com/APKiwiOrg/KhaozEngine/issues/1997)

The C++ backend reads its implemented capabilities and physical storage-buffer byte range
from the native device. On Vulkan portability-subset adapters, sampler LOD bias is
available when the device advertises and enables `samplerMipLodBias`. Both
`ResolveTexture` overloads end rendering and resolve color mip zero and layer zero,
keeping the multisampled source for later draws when the pass stores that attachment.
The destination must be a single-sample image with matching dimensions and format.
The shadow map capability requires a sampled `R32Float` color attachment and a
`D32FloatS8UInt` depth attachment.

The C++ backend supports timestamp pools on the selected graphics queue when its counter has 1 to
64 valid bits and the device supplies a finite positive tick period. A pool has one unresolved
batch. Use the submission's completion fence to poll it. A terminal result is repeatable until
the next batch. Final-on-End writes after pending clears, rendering and layout restoration.
`WaitForIdle` on MoltenVK also completes host query publication. The headless path uses
device idle. The windowed path waits for the submitted timestamp recordings' own fences, so
pending presentation stays with definitive close. Timestamp polling defers validation delivery
to a blocking device call.
Queues without usable counters refuse pool and recording operations with
`GpuTimestampUnsupportedException`, which identifies the backend and operation.

Headless diagnostic settings freeze the adapter, validation and compiler capture request.
Compiler capture uses `VK_KHR_pipeline_executable_properties` when the selected device
also supports `pipelineExecutableInfo`. Read the bounded compiler report outside measured
frames. Budgeted reads require four enumeration attempts in the request and preserve the
actual failure on cancellation or a failed check. A capture-off pipeline reports Unsupported
on the simple read and an incomplete Invalid result on the budgeted read. A complete native
enumeration with zero statistics retains its executable rows. The budgeted read retains
observed counts and admitted rows alongside a device-loss failure. An invalid vendor
format or non-finite value retains the named statistic with an Invalid metric. Both
Vulkan providers check device and pipeline liveness before reporting missing hardware support.
On the managed backend a simple read with capture requested also returns Invalid after device
disposal or loss. Budgeted reads validate the owner before invoking caller checks and again
before continuing from a successful check. A failed final `native-read-after` check retains
the completed enumeration and its counts. An enumeration that has already failed
returns its original failure before this final check. The pipeline retains its immutable
construction identity at creation, and an available native
report carries that capture identity. The C++ backend reads the report through source-generated JSON
metadata, so it works in NativeAOT publishes and with reflection-based serialization turned off. The
report is the same either way. Vulkan refuses runtime invocation capture with a
`VulkanFeatureException` that carries the request and diagnostic reason.

Compute compiler reads of the C++ backend retain the typed BackendUnavailable refusal.

Both Vulkan providers enable `imageCubeArray` on adapters that support it. Unsupported
adapters refuse cube-array images with `TextureFormatUsageUnsupported`. Upload and copy
indices address the actual layers, including six faces per cube. Framebuffers bind cube faces through a 2D view of
mip zero and face zero. Storage textures use a separate mip-zero view over all layers. Both providers record the adapter's format and usage limits during device creation.
A texture request that exceeds a format and usage profile reports
`VulkanFeatureException` with `TextureFormatUsageUnsupported`, `Format` and `Usage`
before creating an image or view. A nonsquare cubemap reports the same typed refusal.
Both factories check device sample support, nonzero dimensions and layer counts, staging usage,
and format conversion before checking cube geometry, mip limits or cached adapter profiles.
Unknown usage bits throw `ArgumentOutOfRangeException` with parameter `usage` and the supplied flags.
Staging requests check the packed byte count before the mip limit. D32S8 uses four bytes per depth texel.
The C++ backend also aligns every staging mip to four bytes. If that padding takes the allocation above
`uint.MaxValue`, it reports `MappingSizeExceeded` with the padded byte count. The control uses the packed size.

A copy between a staging buffer and an image requires a single-sample image. Both providers report
`MultisampledTransferImage` with the image parameter and both sample counts before recording.
The staging texture can carry any device-supported sample count. An upload to a multisampled image
reports the same reason with parameter `texture` and source sample count one.
Texture copies refuse in one order on both providers. A missing or foreign texture comes first, then a
whole copy's shape mismatch, a disposed list, a closed recording, a mip level or array layer either side
lacks and the sample count. A staging side's subresource is named before an image side's. Every refusal
records nothing and leaves a pending render pass open. An upload checks its subresource, region and
payload length before the sample count. A resolve reports a shape mismatch before a closed recording.
Both providers check for an open staging map before testing fence completion. The C++ backend reads the
registry without taking the device lock.
Both providers check device disposal first, then refuse every map after a device loss with
`VulkanDeviceMapRefusal.LossLatched`. The C++ backend can report a staging usage refusal ahead of the loss for a
released sampled texture or a sampled texture with a foreign or released fence. After a loss both close open
maps, reject a short upload and drop a complete one.

The equal-sample rule applies to a copy between two images. Two staging textures copy as
one texel stream whatever sample counts they declare. A subresource refusal names the copy side in `Side`.
The extent caps mip levels at `1 + floor(log2(max(width, height)))`. For an otherwise
valid description, exceeding that cap throws `ArgumentException` with parameter `d`
before either provider allocates the image or staging buffer.

`GenerateMipmaps` preserves mip zero and records a linear blit over every layer for each remaining
level. This requires a single-sample color image and adapter support for linear filtering and
transfer blits. Single-level images and staging textures report `MipChainRequired`.

Depth upload and copy operate on the depth aspect. Barriers transition both aspects of combined
depth and stencil formats. Both providers use the transferred depth texel size for staging rows and uploads.

The C++ backend checks the compiled vertex entry point's input locations and numeric types
during pipeline creation. SPIR-V vertex input array lengths use the default values of scalar
integer and Boolean specialization expressions. An array length that requires a construct
outside those expressions throws `VulkanFeatureException` with
`VulkanFeatureRefusal.VertexInputSpecializationUnsupported` and the specialization feature
name. The draw requires the streams the entry point uses. Vertex buffers accept byte offsets. Managed index binds start at byte zero and accept either index width.
Use `DrawIndexed`'s first index to select an index subrange. Both draw forms validate the
current framebuffer output, resource sets, sampled attachments and required vertex slots.

Vertex offsets and strides must align to the vertex format's component size. On portability
adapters each matched stream must meet the adapter's stride alignment and cover its matched
attributes.
The C++ backend checks non-indexed vertex windows and both forms' instance windows against
the bound stream. Indexed vertex values, after applying the signed base vertex, must address
valid elements in every per-vertex stream. The caller supplies valid indices, including
indices written by the GPU.

The framebuffer supplies the full viewport and default scissor. Resource sets bind at the next
draw or dispatch. Each uniform offset includes the frame base and window offset. The declared
dynamic element also includes the caller's offset. The graphics and compute bind points track
slot changes independently. Transfers order buffer writes against earlier shader use and
publish compute results to staging. Resources used by the recording stay alive through completion.


See [docs/DEPENDENCY-SEAMS.md](../docs/DEPENDENCY-SEAMS.md), "Out-of-package graphics backends", for the
inverted-edge pattern this package is the second instance of.

## Attachment store intent

`SetFramebufferWithStoreActions` maps each declared dead colour, depth and stencil attachment to Vulkan's
`AttachmentStoreOp.DontCare`. All other attachments use `Store`. The intent applies to each rendering
instance for the binding. A pass interrupted by transfers or dispatches must not load discarded data when
it reopens. The same holds for the barrier before a draw that reads what a dispatch wrote. The directional
cascade pass keeps its working depth and stencil when a pass observer is attached or a covered skinned actor
draws, and discards them otherwise. It clears both on every rebuild. Its sampled R32F atlas remains stored. See
[the owner proof](../docs/METAL-FRAME-SUBMISSION.md#attachment-store-intent).

Foreign resources at map, readback and upload entry points use
`GpuResourceOwnershipArgumentException` with `GpuResourceOwnershipRefusal.ForeignBackend`.
`ExpectedBackend`, `ActualType`, `ExpectedType`, `ResourceKind` and `Context` identify the refused resource
where the guard has those values. Mapping-state and staging-usage refusals stay in `GpuStagingMapRefusal`.

## Refusals

`CandidateNames` and `CandidateRejections` copy supplied lists into exception-owned read-only snapshots,
including when consumer code initializes them. Neither source mutation nor a cast of the exposed list can
change the captured diagnostics.

Both Vulkan providers tell a machine without a usable driver apart by the reason alone, on the
headless and on the window path. A message on screen can pick its text from this table. The reason
stands on `VulkanBackendCreationUnsupportedException` or `VulkanBackendCreationStateException`.

| `VulkanBackendCreationRefusal` | What the machine lacks | What helps |
|---|---|---|
| `DriverMissing` | A Vulkan loader, a driver behind the loader, or a device behind the driver. | Install the graphics driver from the maker of the GPU. On Linux install the Vulkan driver package of the distribution. |
| `DriverTooOld` | Vulkan 1.3. The loader is older or has no version export, or no adapter reaches 1.3. | Update the graphics driver. If the newest one does not help, the GPU is too old for Vulkan 1.3. On Windows that is NVIDIA before the GTX 745, 750 and 900 series (so also the GTX 760 to 780 Ti), AMD before the RX 400 series and Intel before the 6th generation Core. On Linux also update the Vulkan loader package of the distribution, such as `libvulkan1` or `vulkan-icd-loader`. |
| `EligibleDeviceMissing` | A feature or limit. An adapter reaches Vulkan 1.3 and is refused for something else. | Update the graphics driver. If the refusal stays, the GPU cannot run the engine. |
| `WindowInstanceExtensionMissing`, `WindowSwapchainExtensionMissing`, `WindowPresentQueueMissing`, `WindowSurfaceProfileUnsupported` or `WindowAdaptersRejected` | A way to show the picture. A driver is there and cannot present to this window. | Update the graphics driver. |
| `WindowSurfaceUnavailable` with a `MissingRequirement` | A window surface command, which `MissingRequirement` names. Without a `MissingRequirement` the window host failed, and no driver update helps. | Update the graphics driver. |
| `MachineUnsupported` | A required command of the loader, or an answer from it. | Reinstall the graphics driver, which brings the loader on Windows. On Linux reinstall the Vulkan loader package of the distribution. |
| `NativeLibraryUnavailable` | The engine's own `khaoz_native` library. | Reinstall the game. |

The managed control provider reports `EligibleDeviceMissing` for a window that no adapter can present
to. It is the only one that names a `DriverPackage`.

`MissingRequirement` and `CandidateRejections` hold the details for a log. A stored backend choice can
fail before the platform default does. `GpuNoUsableBackendException.FallbackFailure` then holds the
exception of the platform default with its reason.

Creation with frozen diagnostic settings reports `LoaderUnavailable` for a missing loader and
`PhysicalDevicesMissing` for a loader that names no device. It preserves a negative version-query
result as `NativeCallFailed` with `Call`, `ResultCode` and `ResultToken`. The managed control
provider also reports a loader without a driver there as `NativeCallFailed`, and its adapter refusals
arrive as the first entry of `GpuDiagnosticFailureException.Failures`. The other reasons of the table
are the same.

Both creation paths report `MachineUnsupported` if the loader lacks `vkGetInstanceProcAddr`,
or if the version check succeeds and the loader lacks `vkCreateInstance`,
`vkEnumerateInstanceExtensionProperties` or `vkEnumerateInstanceLayerProperties`.
`MissingRequirement` names the missing command. The support probes are independent of layer enumeration.
The managed provider reports the same refusal when the instance cannot resolve `vkCreateDevice`.

| Exception and reason | What it refuses | Identifiers |
|---|---|---|
| `GpuBufferUsageArgumentException`, `GpuBufferUsageRefusal.UniformBindingCombination` | Refuses a uniform buffer combined with another binding of the same bytes. | `ParamName`, `Usage`, `ConflictingUsage` |
| `GpuBufferTransferRangeException`, `GpuBufferTransferRefusal.WindowOutsideBuffer` | Refuses a buffer write or copy window outside the logical buffer. | `ParamName`, `ActualValue`, `OffsetBytes`, `SizeBytes`, `BufferBytes`, optional `Side` |
| `GpuTextureTransferRangeException`, `GpuTextureTransferRefusal.SubresourceOutOfRange` | Refuses a copy, staging or upload subresource outside the texture. | `ParamName`, `ActualValue`, `MipLevel`, `ArrayLayer`, `MipLevels`, `ArrayLayers`, optional `Side` |
| `GpuDynamicBindingRangeException`, `GpuDynamicBindingRefusal.OffsetMisaligned` | Refuses a composed buffer offset that violates binding alignment. | `ParamName`, `ActualValue`, `ComposedOffset`, `AlignmentBytes`, `RingBase`, `RangeOffset`, `DynamicOffset`, `RangeBytes`, `SegmentStride`, optional `Set` and `Binding` |
| `GpuDynamicBindingRangeException`, `GpuDynamicBindingRefusal.WindowOutsideSegment` | Refuses a uniform window outside its own frame-ring segment. | `ParamName`, `ActualValue`, `RangeOffset`, `DynamicOffset`, `RangeBytes`, `SegmentStride`, optional `RecoveryOperation` |
| `GpuBackendCreationArgumentException`, `GpuBackendCreationRefusal.ForeignDiagnosticSettings` | Refuses headless creation with diagnostic settings not owned by the requested backend. | `ParamName`, `ExpectedBackend`, `ActualType` |
| `GpuBoundFramebufferException`, `GpuBoundFramebufferRefusal.FramebufferNotBound` | Refuses a framebuffer-dependent command when no framebuffer is bound. | `Command` |
| `GpuBoundFramebufferException`, `GpuBoundFramebufferRefusal.DepthAttachmentMissing` | Refuses a depth clear when the bound framebuffer declares no depth attachment. | `Command` |
| `VulkanBackendCreationStateException`, `VulkanBackendCreationRefusal.PinnedAdapterUnavailable` | Refuses a pinned Vulkan adapter that is absent or ineligible. | `AdapterKey` |
| `VulkanBackendCreationStateException`, `VulkanBackendCreationRefusal.PhysicalDevicesMissing` | Refuses creation with frozen diagnostic settings when the Vulkan loader names no device. | `PhysicalDeviceCount` |
| `VulkanBackendCreationStateException` or `VulkanBackendCreationUnsupportedException`, `VulkanBackendCreationRefusal.EligibleDeviceMissing` | Refuses a machine whose adapters are all ineligible although one of them reaches Vulkan 1.3. | `CandidateCount`, `CandidateNames` and `CandidateRejections`, or `MissingRequirement` and `Probe` |
| `VulkanBackendCreationUnsupportedException`, `VulkanBackendCreationRefusal.CocoaSurfaceUnsupported` | Refuses Cocoa presentation because the native Vulkan package does not carry the Metal translation layer. | `WindowKind`, `RequiredTranslationLayer`, `RequiredExtension` |
| `VulkanBackendCreationUnsupportedException`, `VulkanBackendCreationRefusal.MachineUnsupported` | Refuses a Vulkan loader that lacks a required command or fails before it names an adapter. | `MissingRequirement` names the missing command when applicable, `Probe` |
| `VulkanBackendCreationUnsupportedException` or `VulkanBackendCreationStateException`, `VulkanBackendCreationRefusal.DriverMissing` | Refuses a machine without a Vulkan loader, a loader without a driver, or a driver without a device. | `MissingRequirement` and `Probe`, or `PhysicalDeviceCount`. `DriverPackage` from the managed provider when a loader is there. |
| `VulkanBackendCreationUnsupportedException` or `VulkanBackendCreationStateException`, `VulkanBackendCreationRefusal.DriverTooOld` | Refuses a Vulkan loader below version 1.3, or a machine where no adapter reaches it. | `MissingRequirement` and `Probe`, or `CandidateCount`, `CandidateNames` and `CandidateRejections` |
| `VulkanBackendCreationUnsupportedException`, `VulkanBackendCreationRefusal.WindowKindUnsupported` | Refuses a window kind with no supported Vulkan surface extension. | `WindowKind` |
| `VulkanDeviceMapException`, `VulkanDeviceMapRefusal.DeadWithoutLossRecord` | Refuses mapping a dead device whose token has no latched driver loss. | `LossReason` |
| `VulkanDeviceMapException`, `VulkanDeviceMapRefusal.LossLatched` | Refuses mapping after a native device loss was latched. | `LossReason`, `LossSite`, `ResultCode` |
| `VulkanDeviceWiringException`, `VulkanDeviceWiringRefusal.InstanceMissing` | Refuses a native factory operation on a seam-built device with no VkInstance. | `NativeObjectKind` |
| `VulkanFeatureException`, `VulkanFeatureRefusal.RequiredFeatureMissing` | Refuses a Vulkan device missing a mandatory Vulkan 1.3 feature. | `FeatureName`, `DeviceName` |
| `VulkanInstanceUnsupportedException`, `VulkanInstanceRefusal.ConfigurationIncompatible` | Refuses acquiring an instance configuration not satisfied by the live process-wide instance. | `LiveWindowed`, `LiveWindowKind`, `LiveValidationMode`, `RequestedWindowed`, `RequestedWindowKind`, `RequestedValidationMode` |
| `VulkanInstanceStateException`, `VulkanInstanceRefusal.FactoryReturnedNull` | Refuses an instance factory that returns no instance. | No additional identifiers |
| `VulkanResultException`, `VulkanResultRefusal.NativeCallFailed` | Refuses a Vulkan or allocator call returning an error result. | `Call`, `ResultCode`, `ResultToken` |
| `VulkanResultException`, `VulkanResultRefusal.CandidateDeviceLost` | Refuses an operation after device loss. `Call` is the first call that reported it. | `Call`, `ResultCode`, `ResultToken` |
| `VulkanResultException`, `VulkanResultRefusal.CandidateDeviceFaulted` | Refuses an operation when the device cannot proceed. | `Call` |
| `VulkanResultException`, `VulkanResultRefusal.CompletionFenceArmed` | Refuses a submit that uses an armed completion fence. | `Call`, `FenceHandle` |
| `VulkanResultException`, `VulkanResultRefusal.CompletionWaitInconclusive` | Refuses a drain when the wait was inconclusive. | `Call` |
| `GpuCloseException`, `GpuCloseRefusal` | Reports that the device or its hold on the borrowed window remains after context disposal. For `Unrecoverable`, keep the window until the process ends. | `Reason`, `MayHideWindow`, `WindowKind`, `Failures`. |
| `VulkanResultException`, `VulkanResultRefusal.PresentationCloseInconclusive` | Reports the Vulkan failure behind a close that retained the borrowed window. | `Call`, `ResultCode`, `ResultToken`, `DeviceHandle`, `WindowKind`. A failed detach reports `detach_device` with no native result. A failed managed surface release after device destruction reports `vkDestroySurfaceKHR` with no device handle. |
| `VulkanBackendCreationUnsupportedException`, `VulkanBackendCreationRefusal.NativeLibraryUnavailable` | Refuses creation when the shared native asset cannot load, fails ABI negotiation or lacks a required export. | `RuntimeIdentifier`, `ExpectedAbi`, `ActualAbi` when available |
| `VulkanBackendCreationUnsupportedException`, `WindowInstanceExtensionMissing` | Refuses native instance creation when a required window-system extension is missing. | `WindowKind`, `RequiredExtension` |
| `VulkanBackendCreationStateException`, `WindowSwapchainExtensionMissing`, `WindowPresentQueueMissing`, or `WindowSurfaceProfileUnsupported` | Identifies a missing device extension, presenting queue, or usable surface format and present mode. | `WindowKind`, candidate names and rejections, `AdapterKey` when pinned, `RequiredExtension` for the swapchain extension refusal |
| `VulkanBackendCreationStateException`, `WindowAdaptersRejected` or `WindowAdapterSelectionDeclined` | Identifies differing adapter surface failures or a selector decline with an admitted adapter. | `WindowKind`, candidate names and aligned `CandidateWindowRefusals` |
| `VulkanBackendCreationUnsupportedException`, `InvalidWindowHandles`, `WindowOwnerThreadRequired`, `InvalidWindowedOptions`, or `WindowSurfaceUnavailable` | Identifies an invalid native window pair, the required owner thread, invalid startup flags or descriptors, or unavailable host surface operations. | `WindowKind`. `WindowSurfaceUnavailable` adds `MissingRequirement` when the driver lacks a surface command. |
| `VulkanBackendCreationUnsupportedException`, `VulkanBackendCreationRefusal.PlatformWindowLeaseUnavailable` | Refuses a platform window that cannot lease itself to a GPU device. | `WindowKind` |
| `VulkanFeatureException`, `VulkanFeatureRefusal.CandidateFeatureUnavailable` | Refuses an operation or feature outside the C++ backend's supported profiles. | `FeatureName`, plus `DeviceName` for resolve |
| `VulkanValidationException`, `VulkanValidationRefusal.StrictErrorLatched` | Refuses continuing a strict Vulkan run after its first validation error. | `Site`, `Diagnostic`, `MessageId`, `MessageIdName` |
| `VulkanValidationException`, `VulkanValidationRefusal.MessengerUnavailable` | Refuses validation-enabled CI instance creation without a debug-utils messenger. | `Site` |
| `VulkanBackendCreationUnsupportedException`, `VulkanBackendCreationRefusal.LoaderUnavailable` | Refuses creation with frozen diagnostic settings when the Vulkan loader cannot be resolved. | `LoaderExceptionType`, `Probe` |
| `ShaderValidationArgumentException`, `ShaderValidationRefusal.SpirvLengthInvalid` | Refuses an incomplete five-word SPIR-V header or a partial word before rewriting or module creation. | `ParamName`, `ByteLength`, `WordBytes` |
| `VulkanVertexInputException`, `VulkanVertexInputRefusal.InstanceDivisorUnsupported` | Refuses an instance divisor that the enabled Vulkan core vertex input cannot express. | `ParamName`, `InstanceStepRate`, `Slot`, `MaximumStepRate` |
| `VulkanResourceSetRingException`, `VulkanResourceSetRingRefusal.RingBufferUsedAsStorage` | Refuses a ring-backed uniform buffer through a storage binding that cannot apply its frame base. | `ParamName`, `ElementName`, `Binding`, `ResourceKind` |
| `VulkanResourceSetRingException`, `VulkanResourceSetRingRefusal.UniformBufferNotRingBacked` | Refuses a Vulkan uniform binding without its required ring. | `ParamName`, `ElementName`, `Binding`, `ActualUsage` |
| `VulkanBufferBindingException`, `VulkanBufferBindingRefusal.RequiredUsageMissing` | Refuses binding a Vulkan buffer without the required native usage declaration. | `ParamName`, `Usage`, `RequiredUsage`, `Context` |
| `VulkanBufferCopyException`, `VulkanBufferCopyRefusal.EmptyCopy` | Refuses an empty VkBufferCopy region. | `ParamName`, `ActualValue`, `Side`, `SizeBytes` |
| `VulkanDescriptorLimitException`, `VulkanDescriptorLimitRefusal.DynamicUniformLimitExceeded` | Refuses a pipeline layout exceeding the device dynamic uniform descriptor limit. | `LimitName`, `RequestedCount`, `Limit`, `SetLayoutCount` |
| `VulkanDescriptorLimitException`, `VulkanDescriptorLimitRefusal.PipelineDescriptorLimitExceeded` | Refuses a pipeline exceeding a set, descriptor or resource budget. | `LimitName`, `RequestedCount`, `Limit`, `Stage` for per-stage limits |
| `VulkanFeatureException`, `VulkanFeatureRefusal.ColorAttachmentBlendUnsupported` | Refuses pipeline blending on a color format without blend support. | `FeatureName`, `Format`, `AttachmentIndex` |
| `VulkanLayoutArgumentException`, `VulkanLayoutRefusal.ImageHandleMissing` | Refuses a layout transition for a staging or null image handle. | `ParamName`, `Image` |
| `VulkanLayoutStateException`, `VulkanLayoutRefusal.NoSingleLayout` | Refuses querying one layout for a range spanning narrower tracked pieces. | `Image`, `CoveredRangeCount`, `BaseMip`, `MipCount`, `BaseLayer`, `LayerCount` |
| `VulkanLayoutStateException`, `VulkanLayoutRefusal.PartialOverlap` | Refuses partially overlapping tracked subresource rectangles that neither contain one another. | `Image`, `RequestedBaseMip`, `RequestedMipCount`, `RequestedBaseLayer`, `RequestedLayerCount`, `TrackedBaseMip`, `TrackedMipCount`, `TrackedBaseLayer`, `TrackedLayerCount` |
| `VulkanLayoutStateException`, `VulkanLayoutRefusal.UntrackedRemainder` | Refuses a wider transition whose uncovered remainder would need an unrepresentable barrier. | `Image`, `BaseMip`, `MipCount`, `BaseLayer`, `LayerCount`, `TargetLayout`, `RestingLayout` |
| `VulkanStagingLayoutException`, `VulkanStagingLayoutRefusal.MappingSizeExceeded` | Staging layout arithmetic exceeding the mapping's 32-bit size ceiling | `ParamName`, `ActualValue`, `Width`, `Height`, `MipLevels`, `ArrayLayers`, `Format`, `Quantity`, `ComputedBytes`, `MaximumBytes` |
| `VulkanRingWaitException`, `VulkanRingWaitRefusal.SubmitLockHeld` | a Vulkan ring rotation while the caller holds the submit lock | `Operation` |
| `VulkanTimestampAdapterException`, `VulkanTimestampAdapterRefusal.NativeDeviceLost` | a timestamp native operation that reports device loss | `Site` |
| `VulkanTimestampAdapterException`, `VulkanTimestampAdapterRefusal.PoolAlreadyCreated` | creating a second native query pool in one fixed adapter | No additional identifiers |

`VulkanStagingLayoutException` derives from `ArgumentOutOfRangeException` and keeps its original
parameter and actual shape. `Reason` is required and the computed byte counts remain 64-bit.
Zero shape components, unsupported formats and subresource indices keep their existing BCL checks.

Portable copy offsets use `GpuCopyAlignmentException`. Map admission, double maps, unbalanced unmaps,
missing mappings and unsignaled fenced reads use the shared `GpuStagingMapArgumentException` and
`GpuStagingMapStateException` types documented in `KhaozEngine.Gpu`. Their reasons preserve the
existing refusal points and map state tracking.

Recording lifecycle and timestamp contract refusals use `GpuRecordingStateException` and the
`GpuTimestampStateException`, `GpuTimestampArgumentException`, `GpuTimestampRangeException`, `GpuTimestampDisposedException` and
`GpuTimestampUnsupportedException` types from `KhaozEngine.Gpu`. Their required reasons and identifiers
are listed in the [portable refusal catalog](../KhaozEngine.Gpu/README.md#refusals).

Resource ownership, layout declarations, resource sets and framebuffer checks use the corresponding
`GpuResourceOwnership*Exception`, `GpuResourceLayoutException`, `GpuResourceSetException` and
`GpuFramebufferException` types from `KhaozEngine.Gpu`. Existing BCL catches still match. The
[portable refusal catalog](../KhaozEngine.Gpu/README.md#refusals) lists each required reason and its
diagnostic members. Swapchain copies use `GpuSwapchainCopyArgumentException` and
`GpuSwapchainCopyStateException` from that same catalog.

Managed Vulkan buffer maps and completed buffer reads report `DifferentDevice` with
`ParamName = "staging"` for a buffer owned by another device. A disposed staging buffer throws
`ObjectDisposedException`. A copyable swapchain request with a valid destination reports
`ForeignBackend` with `ParamName = "commands"` for a foreign command list. Pipeline-layout
null entries report `MissingResource` with the slot's `ResourceIndex`. Command-list uploads report
`ForeignBackend` for foreign buffers. A seam-built list missing its staging uploader keeps its plain
argument refusal when the buffer already implements the native upload interface.

Graphics blend counts use `GpuPipelineOutputsException`. Texture copy, mip generation and resolve
checks use `GpuTextureTransferArgumentException` and `GpuTextureTransferRangeException` where the
backend checks the rule. Their reasons identify the rejected shape or subresource. Backend-specific
admission differences remain as described above.

A resource of the declared logical kind from another backend uses `GpuResourceOwnershipRefusal.ForeignBackend`
in resource-set admission. A genuinely different logical kind keeps `GpuResourceSetRefusal.ResourceKindMismatch`.
The ownership carrier records `ElementName`, `ResourceIndex`, `ResourceKind`, `ExpectedBackend`, `ActualType`
and `ExpectedType` where the guard has them. An absent D3D11 register view uses `MissingResource` and
`RegisterLetter`, with the original parameter and resource types.

Timestamp pools and completion fences use `GpuResourceOwnershipArgumentException` with `ForeignBackend`
for another backend or `DifferentDevice` for another device/timeline. Their ownership identifiers retain
the original parameter and runtime type.
