# KhaozEngine.Gpu

GPU backend selection, device and command interfaces, resource retirement, compute dispatch and shader
validation for engine renderers. Devices come from the `KhaozEngine.Gpu.Metal`, `KhaozEngine.Gpu.D3D11` and
`KhaozEngine.Gpu.Vulkan` backend packages. The `Game2D` and `Game3D` umbrellas carry this package and all three
backends.

**"The incumbent" below always means the Veldrid backend deleted in 18.0.0**, whichever of its three graphics
APIs the sentence is about. It is cited in the past tense, because what it did is what several members here
were shaped to reproduce or to diverge from, and that reasoning is what makes the seam readable. Nothing
selects it any more, and no Veldrid package is left in the graph: the shader toolchain it left behind became
`Silk.NET.Shaderc` plus `Silk.NET.SPIRV.Cross` in the same release.

What it owns today:

- **`GpuBackendKind`** - Metal / Vulkan / Direct3D11 / OpenGL / Direct3D11Native / VulkanNative / MetalNative.
  Members are pinned to explicit values and are APPEND-ONLY: a game persists the player's backend choice as a
  stored preference and hands it back as a `GpuBackendKind`, so renumbering repoints every saved graphics
  setting. `Direct3D11Native` (17.30.0), `VulkanNative` (17.32.0) and `MetalNative` (17.35.0) are those three
  APIs through the engine's own backends (`KhaozEngine.Gpu.D3D11`, `KhaozEngine.Gpu.Vulkan`,
  `KhaozEngine.Gpu.Metal`), and each is a separate member so a session log, a telemetry header and a frame time
  each name the implementation that actually ran. **`Metal`, `Vulkan`, `Direct3D11` and `OpenGL` are RETIRED in
  18.0.0**: they named the deleted Veldrid backend, `GpuBackendSelector.IsRetired` answers for them,
  `NativeReplacementFor` maps each onto the live backend for its API, and naming one in code throws
  `GpuBackendRetiredException`. They are kept forever, because the enum is append-only and games have persisted
  them.
  `GpuBackendKinds.IsDirect3D11(kind)` (17.30.0), `GpuBackendKinds.IsVulkan(kind)` (17.32.0) and
  `GpuBackendKinds.IsMetal(kind)` (17.35.0) are the family predicates for anything that talks to that API or
  reports on its driver, and each answers true for both of its implementations.
- **`GpuBackendSelector`** - `Select()` reads the `KE_GRAPHICS_BACKEND` env override
  (`metal`/`metal-native`/`vulkan`/`vulkan-native`/`d3d11`/`d3d11-native`/`gl`, case-insensitive, plus the
  `mtl-native`, `vk-native`, `direct3d11`, `direct3d11-native` and `opengl` aliases) and otherwise probes the
  OS. **Since 17.40.0 every arm of that probe answers the ENGINE'S OWN backend**: macOS -> `MetalNative`,
  Windows -> `Direct3D11Native`, Linux and everything else -> `VulkanNative`, and since 18.0.0 those are the
  only backends. A `metal` / `d3d11` / `vulkan` / `gl` token names a retired member and RESOLVES to that API's
  native backend with a WARN. `IncumbentFor` is deleted, so `ProbeOS` is the single map and is what a failed
  device creation and an unrecognized override both fall back TO, along with a stored `OpenGL`. A stored
  `Metal` / `Vulkan` / `Direct3D11` takes `NativeReplacementFor` instead, the same map the token takes, so a
  Windows player's stored `Vulkan` runs `VulkanNative` rather than being quietly reversed onto the platform
  default. `Select(string?, OSPlatformKind)` is the pure, headless-testable overload.
- **`GpuBackendSelection` / `GpuBackendSource`** (17.21.0) - the same choice, reported with its provenance.
  `Resolve()` and the pure `Resolve(string?, OSPlatformKind)` return `GpuBackendSelection(Backend, Source,
  RequestedOverride)`, where `Source` is `OsProbe`, `EnvironmentOverride`, or `UnrecognizedOverride`, and
  `RequestedOverride` is the RAW env value as read (untrimmed, original case) or null when none was present.
  `Select` is implemented on top of `Resolve`, so there is one decision path and the two cannot drift. A blank
  or whitespace-only value counts as no override at all. Only a non-blank unparseable value is
  `UnrecognizedOverride`, and the OS probe still decides the backend in that case, so
  `WasPinnedByEnvironment` (17.40.0) is false for it: a value that decided nothing pinned nothing.
  `CameFromStoredPreference` (18.0.0) is the mirror: true when a player's saved choice put this backend here,
  honoured as `UserPreference` or already redirected off a retired member, and it is the one provenance for
  which a MISSING provider falls back rather than throwing. This exists because a typo'd
  override is otherwise indistinguishable from the OS default: the run silently uses the default and reads as
  "the requested backend did not help" when it never ran.
- **Stored user preference** (17.23.0) - `Resolve(string?, OSPlatformKind, GpuBackendKind?)` (and the matching
  `Select` / `Resolve(GpuBackendKind?)`) put the game's saved graphics setting between the env override and the
  OS probe, so the precedence is `KE_GRAPHICS_BACKEND` > preference > probe. The preference arrives as DATA and
  is never read from disk here: this package references only Diagnostics + Primitives, and a settings dependency
  would invert that. A game passes it via `GameAppOptions.GraphicsBackendPreference`. `GpuBackendSource` gains
  an appended `UserPreference`. An unrecognized env value now falls through to the preference (it is not an
  override if it does not parse) while still carrying its raw text for the warning. With a null preference the
  behaviour is identical to before.
- **`IsBackendSupported` / `SupportedBackends()`** (17.23.0) - which backends this machine can actually run, as
  a FUNCTIONAL probe run by the backend's own provider (it loads the library, creates an instance, enumerates
  devices, checks the required Vulkan surface extensions), cached for the process lifetime. **A settings UI must
  offer only what `SupportedBackends()` returns.** Since 18.0.0 that list is the three native kinds, and every
  retired member answers false, so a picker that maps only the three retired Veldrid kinds renders the default
  as an unknown row. A kind appears ONLY where its provider is registered, which the `Game2D` / `Game3D`
  umbrellas and `AppWindow` take care of for an ordinary game.
  Necessary but NOT sufficient, so it is paired with the creation fallback below rather than trusted alone.
- **`GpuBackendProviders` / `IGpuBackendProvider`** (17.30.0) - the registry for a backend that ships in its own opt-in
  package, which this package cannot reference without a cycle. The consuming app registers it with one explicit
  call at startup (`KhaozEngineD3D11.Register()` for `KhaozEngine.Gpu.D3D11`), and `GpuDeviceContext` then creates
  through the provider. No `[ModuleInitializer]` and no reflection: the CLR loads an assembly lazily on first type
  reference, so a package reference alone would not guarantee self-registration ever runs, and that failure is
  silent and machine-dependent. **A missing registration for a backend the caller NAMED throws
  `GpuBackendProviderMissingException` and never falls back**, because a run that quietly used a different
  backend would file its measurements under the wrong name. Since 18.0.0 a DEFAULTED backend with no
  registered provider throws the same exception, because there is no incumbent left to create instead, and
  `GpuBackendSource.DefaultProviderMissing` is retired with the fallback it reported and has no producer left.
  An ordinary game never meets either: the `Game2D` and `Game3D` umbrellas carry the three backend packages and `AppWindow` plus both
  snapshot hosts call `GpuBackends.RegisterResolvedIfUnregistered()` at boot. A stored `UserPreference`
  still falls back and reports `FallbackAfterFailure`, the signal a game clears the preference on, and a
  preference naming a RETIRED member takes the same report after being redirected onto that API's native
  backend. An incapable MACHINE is the other case entirely: the provider's own `IsSupported()` functional probe
  answers `IsBackendSupported`, and it reports through the ordinary `FallbackAfterFailure` path. A provider that
  CREATES successfully and then hands back nothing, or hands back a device whose own `Backend` disagrees with the
  selection, **throws too and never falls back**: that is a bug in the provider, and the fallback shape says
  "this machine cannot run the backend", which would be the wrong answer told about the wrong thing. The rejected
  device is disposed on the way out, since no context exists to own it.
  `RequiresProvider(kind)` says which kinds go through the registry, stated as everything this package does not
  build itself, so an appended kind is provider-backed by default.
- **`AfterFallback(selection, fallbackBackend)`** (17.23.0) - the pure helper building the post-fallback report
  (backend becomes what ran, source becomes `FallbackAfterFailure`, `RequestedBackend` keeps what was asked
  for). Used by `GpuDeviceContext`, and by a consumer driving its own retry so both report identically.
- **`GpuBackendSource.DefaultProviderMissing`** (17.40.0, ordinal 5) - **RETIRED AT 18.0.0, WITH NO PRODUCER.**
  Nothing in the engine reports it any more and no code path can produce it. It named the case the 17.40.0 flip
  created, a default whose provider was not registered, which fell back to the platform's Veldrid incumbent.
  There is no incumbent, so that case throws `GpuBackendProviderMissingException` instead, and its pure builder
  `AfterMissingDefaultProvider` was deleted with the fallback. The MEMBER stays and keeps its number, because
  this enum is append-only and a 17.40.0 capture that recorded a 5 still has to read back as what it meant, and
  `GpuDeviceContext` keeps a spelled-out boot-line arm for it (`default, {RequestedBackend} has no registered
  provider`) so a replayed capture reads as itself. A game switching on `GpuBackendSource` keeps its arm for old
  captures and will never see it on a live 18.0.0 run.
- **`GpuNoUsableBackendException`** (17.40.0) - the DOUBLE FALL: the requested backend failed, the engine fell
  back, and the fallback failed too, so there is no device. It carries `RequestedBackend`, `FallbackBackend` and
  `RequestedFailure`, `Reason` and both failures. `Reason` is `GpuNoUsableBackendRefusal.RequestedCreationFailed`
  when creation threw, `RequestedMachineUnsupported` when the support probe refused, or
  `RequestedProviderNotRegistered` when a stored preference had no registered provider. The FIRST
  failure is `InnerException`, because on a native backend and its deleted Veldrid twin the two usually shared
  one underlying cause and the one worth reading is the first, and the fallback's own exception is on
  `FallbackFailure` so neither stack has to be reconstructed from a log. When the request never threw,
  `InnerException` is the same object as `FallbackFailure`. A backend NAMED outright never reaches
  it: naming one turns fallback off, so its failure propagates alone.
- **`GpuThreadingCaps` / `GpuThreadingDiagnostics`** (17.22.0) - the backend reports
  `DriverCommandLists` and `DriverConcurrentCreates` on `GpuDeviceContext.ThreadingCaps`
  and `AppWindow.ThreadingCaps`. Direct3D11 reads them through `D3D11_FEATURE_THREADING`.
  The headless native Vulkan candidate reports driver command lists and leaves concurrent
  creation unadvertised. It supports completion fences and reports timestamp queries unavailable.
  `GpuThreadingDiagnostics` formats the value and identifies the Direct3D11 emulation warning.
  - **Why it exists.** A driver reporting `DriverCommandLists=FALSE` cannot build deferred-context command lists,
    so the D3D11 runtime emulates them by recording every call into a token stream and replaying it. That is a
    fixed cost on every recorded command, and the deleted Veldrid incumbent added an extra
    `VSUnsetConstantBuffer` before each partial constant-buffer bind on exactly this flag. The emulation alone
    reads as "this machine is just slow". `GpuDeviceContext` logs an INFO line per created device and a WARN when the flag is false.
  - **Null means no answer**, and that covers three cases on purpose: not a Direct3D11 device, not Windows, or the
    query failed. None of them tells you anything about the driver, so none of them warns.
  - **A hard no-op off Windows and off D3D11.** The guard returns before touching the device and before naming any
    Vortice type, so that assembly never loads on macOS or Linux. Every failure path degrades to unknown instead
    of throwing: this is a diagnostic, and it must not be able to break device creation.
- **`GpuInjectedModules`** (17.24.0) - the known third-party overlay / capture injectors hooked into this
  process, surfaced on `GpuDeviceContext.InjectedModules` (and `AppWindow.InjectedModules`) and logged once per
  created device, with a WARN on any match. The list covers Nahimic, Sonic Studio, RivaTuner / MSI Afterburner,
  NVIDIA GeForce Experience, Discord, and OBS game-capture, in both their 32-bit and 64-bit spellings.
  `Match(IEnumerable<string?>)`, `Describe`, `ShouldWarn`, `Warning`, and `KnownModuleNames` are all pure and
  device-free, so a game overlay renders exactly what the log says and the wording is testable on any OS. Only
  the module enumeration itself is Windows-only, and it is internal.
  - **Why it exists.** This software injects itself into Direct3D to draw over the game and is a known cause of
    stutter, corrupted frames, and driver-level crashes that read as engine bugs. A run that does not record
    whether one was present cannot rule it out afterwards.
  - **Null and empty are opposite facts.** Null = the scan never ran (not Windows, or it failed) and renders as
    `UnknownDescription`. Empty = it ran and the process is clean, `NoneDescription`. `ShouldWarn` is false for
    null, since "we could not look" is not evidence of a hook. Test with `Describe`, not with `Count`.
  - Gated on the SCAN, not the backend: overlays inject on Windows whatever API is in use, so a Windows Vulkan
    session logs the line too. Scanned per created device rather than cached process-wide, so a late-attaching
    overlay still shows up.
- **`GpuTelemetry`** (17.25.0) - the one-call bridge that fills a `KhaozEngine.Diagnostics`
  `TelemetrySessionInfo`'s GPU fields, so a telemetry recording's session header names the backend, its
  provenance, what was asked for when that differs, the adapter, the injected overlays, and the Direct3D11
  threading caps without the game re-deriving any of it. `info.WithGpu(device)` for a live `GpuDeviceContext`, or
  `info.WithGpu(selection, adapterDescription, injectedModules, threadingCaps)` for a consumer holding an
  `AppWindow` (which surfaces the same four facts without handing out its device). Both return the instance so
  construction chains.
  - It lives HERE, not in `KhaozEngine.Diagnostics`, because this package references that one and not the
    reverse. The header's GPU fields are therefore plain strings and nullable bools, and the enum mapping sits in
    the package that owns the enums.
  - The enum NAMES are recorded, not the numbers. `GpuBackendKind` and `GpuBackendSource` members are append-only
    by contract, so the name is as stable as the number and says what it means to whoever reads the capture.
  - **All four `GpuBackendSelection` members are carried**, so a fallback capture is not less informative than
    the `GPU backend: <kind> (fallback, <requested> failed)` line logged beside it. `RequestedBackend` is the one
    record of a player's own in-game backend choice on a `UserPreference` fallback, and `RequestedOverride` goes
    in verbatim, since the untouched string is what makes a typo or stray quoting obvious.
  - The value overload is pure, so the whole mapping is testable with no device on any OS. Null and empty
    `injectedModules` stay apart, and `threadingCaps` null stays null.
  - **17.32.0 adds a five-value overload** taking a `GpuDeviceDiagnostics` as its last argument, which fills the
    header's `softwareAdapter` and `deviceLossReason` fields. `info.WithGpu(device)` uses it for you. The
    four-value overload is unchanged, so an already-compiled consumer keeps binding to what it was compiled
    against, and it leaves both new fields null.
- **`GpuDeviceDiagnostics`** (17.32.0) - the two facts a device can only report about ITSELF and only LIVE:
  `SoftwareAdapter` (on Direct3D11, `DXGI_ADAPTER_FLAG_SOFTWARE`, and on the native Vulkan backend a physical
  device whose type is CPU or whose driver id is Mesa's llvmpipe) and `DeviceLossReason`
  (`GetDeviceRemovedReason`'s answer plus the call site that noticed). On `IGpuDevice.Diagnostics`,
  `GpuDeviceContext.Diagnostics` and `AppWindow.Diagnostics`, and read THROUGH to the device on every access
  rather than captured at
  creation, because a device loss happens at an arbitrary moment long afterwards and a captured value would
  always say the device was fine.
  - Both members are nullable and **null means "nobody answered" rather than "no"**. A backend that does not
    report the software-adapter flag is a different fact from one that reports false, and a capture that cannot
    tell those apart cannot say whether its performance numbers are comparable with another capture's.
  - The `IGpuDevice` member is DEFAULT-IMPLEMENTED, so it was appended without breaking any implementer, and the
    default is the honest one: no answers. All three native backends fill both fields. Metal reports
    `SoftwareAdapter = false`, and each backend exposes its own live device-loss latch through `DeviceLossReason`.
- **`GpuDeviceCounters`** (17.32.0, `AcquireWaitCount` / `AcquireWaitMs` added 17.34.0) - the soak counters a
  device keeps about itself, cumulative since creation and read LIVE, on `IGpuDevice.Counters`,
  `GpuDeviceContext.Counters` and `AppWindow.Counters`. `FramesBegun`, `DrainCount` / `DrainMs`,
  `BackpressureStallCount` / `BackpressureStallMs`, `OffTimelineDeferred` / `OffTimelineOutstanding`, and
  `AcquireWaitCount` / `AcquireWaitMs`. Direct3D 11, both Vulkan providers and Metal populate all nine readings.
  - **The acquire pair has backend-specific recording rules.** `AcquireWaitCount` counts recorded acquisition
    entries, and `AcquireWaitMs` sums their full durations. Metal records every current-frame drawable-resolution
    API attempt, including nonblocking and nil attempts, at the first swapchain framebuffer bind or on demand for
    a present-only call. Repeated binds reuse the resolved frame, including nil. Its `FramesBegun` still counts
    present boundaries. Construction and `Present` do not pre-acquire the next frame. Managed Vulkan's semaphore path
    probes with a zero timeout and records only the subsequent blocking call when the probe reports not ready.
    Its explicit CPU-stall path records each stalling acquire. The recorded durations include API work and are
    not isolated blocking time. Direct3D 11 has no acquire step and reports zero for the pair. A headless device
    with no swapchain also reports zero, which is a reading rather than a gap. `HasValue` below answers whether
    the device keeps counters.
  - **`HasValue` is the whole point, because absent is not zero.** Zero stalls is the PASSING result of a field
    soak, so a backend that keeps no counters must not report the same numbers as one that counted and found
    nothing. The default value answers false, which no live backend gives any more. The
    `IGpuDevice` member is DEFAULT-IMPLEMENTED, so it was appended without breaking any implementer.
  - **Cumulative rather than per frame**, which is what makes it usable from a capture. A telemetry session writes
    a row on its own cadence, so a per-frame reading sampled a few times a second reports the frames it happened
    to land on. Subtract the first sampled row from the last and the window's stalls are exact, and the per-frame
    drain cost is that difference over `FramesBegun`'s. The backend keeps its own per-frame rolls for the overlay.
  - **The two backpressure readings are separate members and must stay separate.**
    `BackpressureStallCount` includes frame boundaries that blocked on a busy ring segment. Managed Vulkan also
    counts command-list pool stalls. `OffTimelineDeferred` counts device-level `UpdateBuffer` writes queued
    against busy segments. `OffTimelineOutstanding` is the remaining gauge. See the
    [Vulkan counter rules](../KhaozEngine.Gpu.Vulkan/README.md#capabilities-zero-permitted-differences-the-counter-fill-and-the-two-header-fields).
- **`GpuTelemetryChannels`** (17.32.0, two channels added 17.34.0) - the projection from `GpuDeviceCounters` onto
  the named numeric channels a `TelemetryRecorder` SAMPLE row carries, with the channel names as constants
  (`gpuFramesBegun`, `gpuDrainCount`, `gpuDrainMs`, `gpuBackpressureStalls`, `gpuBackpressureStallMs`,
  `gpuOffTimelineDeferred`, `gpuOffTimelineOutstanding`, `gpuAcquireWaits`, `gpuAcquireWaitMs`) so a reader and a
  test share one spelling. `AppendTo(channels, window.Counters)` joins a row the game already built, and
  `For(counters)` is the standalone form.
  - **Sample rows, not the header.** The header is written once at start and describes what was already true then,
    when every counter is still zero. The row is the session's channel for a number that moves.
  - **A device that counted nothing writes no columns at all.** Emitting zeros would put a clean-looking stall
    count in every Metal and Vulkan capture, which reads as a backend that never stalls rather than one that
    never looked.
- **`GpuD3D11DeviceFlags`** (17.24.0) - the opt-in Direct3D11 device-creation flags and the env gate for them.
  `KE_D3D11_PREVENT_THREADING_OPTIMIZATIONS=1` (or `true`/`yes`/`on`) ORs
  `D3D11_CREATE_DEVICE_PREVENT_INTERNAL_THREADING_OPTIMIZATIONS` into both the windowed and the headless D3D11
  creation path and logs `ActiveDescription`, so a tester's log proves the lever was on. An unrecognized value
  WARNs (`UnrecognizedWarning`) instead of silently reading as off. `Resolve(string?, out string?)` is the pure
  parse, `FromEnvironment` the one impure member.
  **It is a DIAGNOSTIC lever, not a setting**: it stops the D3D11 runtime applying its internal threading
  optimizations, which can cost performance, so nothing turns it on by default. The flag value is taken from
  Vortice's enum as a compile-time constant, so it cannot drift and no Vortice type is named in the emitted code
  (the assembly stays unloaded off Windows, as the threading probe requires).
- **The Direct3D11 nesting rule, kept from the incumbent (history).** The engine used to create every
  Direct3D11 device through a vendored Veldrid fork in `D3D11DeviceOptions.UseImmediateContext` mode, which
  recorded straight onto the immediate context. Opening a second command list while one was recording then ran
  `ClearState` on the live context and silently wiped the open recording's bindings, which is the corruption
  behind [#423](https://github.com/APKiwiOrg/KhaozEngine/issues/423), and the fork grew a guardrail that threw
  instead ([#428](https://github.com/APKiwiOrg/KhaozEngine/issues/428)). The fork and its backend were deleted in
  18.0.0 along with `vendor/veldrid`, and the RULE outlived them: do not open a command list while another is
  recording, and put work that needs its own list in `Scene3D.PrepareFrame` or the loop's pre-record phase. It is
  enforced on every backend now, by `GpuRecording` below, rather than by one leg's fork.
- **`GpuRecording` / `GpuRecordingScope` / `GpuNestedRecordingException`** - the seam's open-recording register,
  and where the portable one-open-recording-per-device contract on `IGpuCommandList.Begin` is enforced rather
  than described ([#424](https://github.com/APKiwiOrg/KhaozEngine/issues/424)). It STAYS after the incumbent's
  deletion, and its refusal message changed in 18.0.0 to say so
  ([#690](https://github.com/APKiwiOrg/KhaozEngine/issues/690)): the wording used to explain the rule by
  describing the vendored fork's immediate-context mode, and now names the portable rule, the damage and the fix
  with no backend in it, because a reader who meets a backend name in a portable refusal reasonably stops
  applying the rule once that backend is gone.
  `GpuRecording.Open(device, list, owner)` begins the list and claims the device, the returned scope ends it and
  releases, and a second `Open` on the same device throws `GpuNestedRecordingException` with
  `Reason = GpuNestedRecordingRefusal.RecordingAlreadyOpen`, carrying `Owner` (who is already recording) and
  `Attempted` (who was refused). Move that work to the frame's pre-record phase. `OpenOwner(device)` and
  `CanOpen(device)` answer the same question without being refused. Every recording the engine opens goes through it (the windowed frame list, both
  snapshot hosts, the preview, the offscreen 2D captures, the ocean's priming pass, the retire barrier, the mipmap
  generates and every readback), so the refusal reads the same on every backend and is provable with no GPU.
  Calling `IGpuCommandList.Begin` directly stays legal and unwatched: a consumer's own list gets whatever its
  backend does. Keyed by device instance with no strong reference, and per device rather than per thread, because
  the contract is. Three properties are worth knowing before you build on it. A refusal frees whatever the
  refused call had already built, so catching it and moving the call leaks nothing even when it is retried every
  frame. `CanOpen` is advisory rather than a reservation, so a concurrent `Open` can win the race between the
  `true` it returned and the open it encouraged. And `GpuRecordingScope` is a struct whose release is matched to
  its own list, so a second `Dispose` and a stale copy both do nothing. Each device's entry carries its own lock and none
  is held while a backend is inside `Begin`, which blocks by design on the native Metal and Vulkan backends, so
  one device's GPU backpressure is never paid on another device's thread.
- **`GpuCapabilities`** - `ClipSpaceYInverted` / `DepthRangeZeroToOne` (so renderers derive clip-Y / depth
  handling from the active backend instead of a baked Metal assumption), plus diagnostics: `DeviceName` (the GPU
  adapter/driver), `SamplerAnisotropy`, `SamplerLodBias` (whether those sampler levers are supported),
  `SupportedMsaaSampleCounts` (the full shared set across the engine's MRT formats, including sparse masks) and
  `MaxMsaaSampleCount` (its largest member, kept for compatibility), `SupportsShadowMaps` (whether the device can render + sample an R32_Float depth target, gating the
  `ShadowMode.ShadowMap` tier in Render3D), and `SupportsCompletionFences` (see **Completion fences** below).
  `MaxFragmentStorageBuffers` reports the per-stage storage buffer limit, with Vulkan reading
  `maxPerStageDescriptorStorageBuffers`, Direct3D11 reporting 128 SRV slots and Metal reporting 31 buffer slots.
  Older capability producers default to four. Explicit reports below three make Render3D scene and standalone
  lit renderer construction throw Render3D's `LitReceiverNotSupportedException` before GPU allocation, with
  `LitReceiverRefusal.FragmentStorageBufferLimitInsufficient`, `RequiredCount`, `AvailableCount` and
  `CapabilityName` (`maxPerStageDescriptorStorageBuffers`).
  `MaxRenderTexture2DDimension` reports the guaranteed largest sampled 2D colour render target axis,
  or zero when unknown. Vulkan intersects `maxImageDimension2D`, `maxFramebufferWidth` and
  `maxFramebufferHeight`. Metal uses the Mac-family guarantee of 16384 and Direct3D 11 the feature-level
  11 guarantee of 16384. Optional larger-target paths fall back when the limit is unknown or exceeded.
  `AttachmentUsages` reports exact single-sample attachment usage combinations by `GpuPixelFormat`.
  Use `GetAttachmentUsages(format)` to check the complete usage you need. Each entry is one supported
  combination drawn from `RenderTarget`, `RenderTarget | Sampled`, `DepthStencil` or `DepthStencil | Sampled`.
  The flags in an entry work together. An empty list means the format supports no attachment
  combination. When the query returns null, follow the provider's usual allocation or fallback path.
  `MaxStorageBufferRangeBytes` is the maximum admitted whole storage
  binding in bytes, or zero when unknown. Vulkan retains `maxStorageBufferRange` from the selected
  physical device. Direct3D 11 folds its adapter-dependent resource guarantee with the full raw-view
  limit. This is a per-binding compatibility bound, not an available-memory or allocation-success guarantee.
  Read off the live device.
- **MSAA plumbing** - `GpuTextureDescription.SampleCount` (and `IGpuTexture.SampleCount`) make a multisampled render
  target; `GpuOutputDescription.SampleCount` / `WithSampleCount` carry the count so a pipeline matches its
  framebuffer (read a live multisampled framebuffer's count off `IGpuFramebuffer.Outputs`); and
  `IGpuCommandList.ResolveTexture(src, dst)` resolves a multisampled target into a single-sample texture. Default
  sample count 1 (single-sample) everywhere, so existing render paths are unchanged. The two-argument resolve
  permits discarding the source. Use `ResolveTexture(src, dst, preserveSource: true)` for a mid-frame snapshot
  followed by further drawing into that same multisampled target. Every source sample then survives for a
  later load and final resolve. Metal uses `StoreAndMultisampleResolve` for this request. Direct3D 11's
  `ResolveSubresource` and Vulkan's `vkCmdResolveImage` already preserve the source for either setting.
  `preserveSource: false` keeps the existing two-argument store actions and cost. Custom command-list decorators
  must forward the option. The interface default refuses preservation rather than silently discarding samples.
- **Texture arrays, including one-layer ones** - `GpuTextureDescription.Texture2DArray(w, h, format, usage,
  arrayLayers, mipLevels)` builds a 2D texture array and sets the new `GpuTextureDescription.IsArray`, so a set
  with exactly ONE layer is still created as an array and binds under a shader that declares `texture2DArray` /
  `Texture2DArray`. Array-ness was derived from `ArrayLayers > 1` alone before 17.39.0, which made a one-layer
  array indistinguishable from a plain 2D texture and bound the wrong type (Metal aborts the process under armed
  validation, lavapipe reads through it silently). That inference is kept as the default, so `IsArray` is true
  whenever `ArrayLayers > 1` and a caller that only passes a layer count is unchanged. The flag names the
  2D-array case only: a cubemap (`GpuTextureUsage.Cubemap`) keeps its own layer-count rule, and a MULTISAMPLED
  ARRAY is refused by the constructor (`ArgumentOutOfRangeException` on `IsArray && SampleCount > 1`), because no
  backend agrees on which type it takes. The three native backends create the array type directly, and they are the
  only backends since 18.0.0. The deleted Veldrid incumbent could not express a one-layer array at all and
  padded one with a second, never-addressed slice that it still COUNTED, so the two paths that name subresources
  handle padding and keep doing so: `CopyTexture` (and with it `GpuReadback.ToRgba`) narrows to the logical
  subresources when a side pads, and an `UpdateTexture` aimed at the phantom layer is refused rather than
  accepted silently. That refusal was made uniform in 17.40.0: native Direct3D 11 and
  native Vulkan took the call in silence until then, because neither API rejects a subresource index past the end
  of the resource (#695). The MIP LEVEL and the REGION halves of the same bound followed (#697), so an
  `UpdateTexture` naming a level the chain does not have, or a region running past the level it is aimed at, is
  refused by parameter name on all three natives instead of being dropped on two of them and applied out of
  place on the third. A `GpuTextureUsage.Staging` texture is never padded, having no view to fix.
- **`GpuWindowHandle`** - a native window handle (kind + handle/display) the windowing layer hands over, so
  this package needs no reference to the windowing library.
- **`GpuDeviceContext`** - `CreateForWindow(in GpuWindowHandle, width, height, syncToVerticalBlank = true)` (device
  + swapchain for a Silk.NET/GLFW window; the vsync flag feeds both the device options and the swapchain, since
  9.23.0) and `CreateHeadless()` (offscreen device) on the selected backend. Two further `CreateForWindow`
  overloads since 17.23.0: a nullable `GpuBackendKind?` preference (resolved against the environment, WITH the
  fallback below) and a non-nullable `GpuBackendKind` (exactly that backend, no resolution and no fallback, the
  "retry as X" lever). `CreateHeadless(GpuBackendKind)` (17.32.0) is the headless twin of that last one: exactly
  that backend, no resolution and no fallback, throwing `GpuBackendProviderMissingException` for a
  provider-backed backend nobody registered. It is how a caller brings up TWO backends in one process (a parity
  comparison, or replacing one implementation with another under the same measurements) without reaching around
  this class to `GpuBackendProviders` and creating a device outside the process-wide creation gate below.
  **Creation falls back** to the platform's own default (`GpuBackendSelector.ProbeOS`, the single map since
  `IncumbentFor` was deleted with the incumbent) when the requested backend fails, rather than propagating, so a stored preference the machine cannot run cannot leave a player with a client that will
  not start. It WARNs, reports `GpuBackendSource.FallbackAfterFailure` with `Selection.RequestedBackend`, and
  **never clears the game's stored setting, which the game must do itself** (file IO is not this package's job).
  The retry reuses the same `GpuWindowHandle`, so no second window is created. Skipped entirely when the request
  already IS that default, which is a complete statement since 18.0.0 because there is one default per platform. **`CreateHeadless()` falls back too since 17.40.0**, on the same two guards and with
  the same WARN, because the probe answers a provider-backed kind everywhere now and a `Render2DSnapshot.Capture`
  that worked before a repin must not throw after it. The one thing that never falls back on either path is a
  backend `KE_GRAPHICS_BACKEND` PINNED, which is how every soak session and each cross-platform GPU leg selects:
  its provider is not even probed, and a creation failure comes out as the provider raised it (the windowed half
  of that was missing until #719). A fallback that fails as well throws `GpuNoUsableBackendException` naming both attempts. Exposes `Backend`, `Selection` (the
  full `GpuBackendSelection`, since 17.21.0), `ThreadingCaps` (the D3D11 driver threading caps, since 17.22.0),
  `AdapterDescription` (the adapter the device runs on, empty when the backend reports none, since 17.24.0 - the
  same value as `Capabilities.DeviceName`, which stays the single source, and on Direct3D11 it is exactly the
  DXGI adapter description), `InjectedModules` (the overlay scan result, since 17.24.0),
  `Capabilities`, and the engine-owned `IGpuDevice`. No backend object reaches the public surface (the
  transitional accessor that used to be here is gone, and `Capabilities` is read once so the context's copy and
  the device's cannot drift). Device creation and disposal are serialized process-wide behind a single static gate, on
  every backend: concurrent device creation races the Vulkan loader's dispatch setup (observed as
  `vkGetDeviceQueue` aborts on Mesa lavapipe under full test-suite parallelism), and creation/disposal are rare
  enough that the serialization costs nothing measurable. Callers see no API change, it only affects the
  interleaving of concurrent create/dispose calls across threads.
- **`IGpuDevice.SyncToVerticalBlank`** - flip vsync on a live windowed device. Vulkan queues swapchain recreation
  at the next present boundary. Metal applies `CAMetalLayer.displaySyncEnabled` at that boundary after a drain.
  Direct3D 11 uses the requested sync interval at present. A headless device stores the requested value and has
  no swapchain to change. `AppWindow.PresentMode` routes through it for runtime present-mode switching.
- **Completion fences** - `IGpuResourceFactory.CreateFence()` makes an unsignaled `IGpuFence`,
  `IGpuDevice.Submit(cl, fence)` signals it once the GPU has finished that submission, and `IGpuFence.Signaled`
  polls it without blocking (`Reset()` returns it for reuse). There is no blocking wait on the seam: the point of a
  fence here is to REPLACE a `WaitForIdle`, not to dress one up. A fence handed to a submission made after some
  earlier work signals only once the queue has drained through that work, which is what makes it a drop-in for the
  drain that guarded deferred GPU-resource destruction (`GpuRetireQueue`, below).
- **Full-float colour.** `GpuPixelFormat.R32G32B32A32Float` is a four-channel 32-bit float colour target
  and sampled texture. Temporal detail's optional test observation uses it for live reprojection UV,
  retention and the fine-path flag. Production detail passes keep these as locals and store completed
  RGBA16F children. Full-float staging uses 16 bytes per texel on every backend. Linear filtering of this
  format is not guaranteed on every device. Metal filters it only where the device reports
  `supports32BitFloatFiltering`, and the engine does not query that, so read it with a point sampler or a
  texel load.
- **`GpuReadback`** - GPU-to-CPU reads. `ToRgba(gd, src, width, height)` and
  `ToRgbaMip(gd, src, mipLevel, arrayLayer, mipWidth, mipHeight)` return a tightly-packed RGBA8 buffer
  (`width * height * 4` bytes, row-major, top-left origin), and `ReadBuffer<T>(gd, src, elementCount,
  srcOffsetBytes)` is the buffer counterpart for a compute-written storage buffer. Each opens, submits and drains a
  command list of its own, so none of them may be called while a frame is recording (see `GpuRecording` above).
  - **`ToRgba`'s SOURCE must already be single-mip, single-sample `R8G8B8A8UNorm` at the size asked for.** It
    allocates a staging texture of exactly that shape and takes a WHOLE-texture copy into it, and a whole copy names
    every subresource on both sides, so anything else is not a copy a backend can narrow. A source that disagrees is
    refused with `GpuRgbaReadbackException` and `SourceShapeMismatch`, carrying the requested and actual shape, before anything is
    allocated or submitted. Native Metal and Vulkan already refused it in their own `CopyTexture`, but Direct3D 11's
    `CopyResource` is silent about a mismatch, so the same call used to throw on two backends and hand back
    channel-swapped or garbage bytes on the third
    ([#83](https://github.com/APKiwiOrg/KhaozEngine/issues/83)). Resolve a multisampled target first, read one level
    of a mip chain with `ToRgbaMip`, and pass the source's own dimensions.
- **`IGpuDevice.TryReadBuffer(staging, completion, offsetBytes, destination)`** - the NON-BLOCKING read, separate
  from `GpuReadback`. It copies bytes a recorded `CopyBuffer` wrote into a `GpuBufferUsage.Staging` buffer once the
  fence handed to that list's `Submit` reports completion, and answers `false` with the destination untouched
  until then or while native access is busy. It never drains, flushes, submits or blocks on a lock. The caller
  keeps the source, staging buffer and fence alive and does not reset the fence until a read succeeds. The default
  implementation throws `NotSupportedException`, and the three native backends implement it. See the consumer
  guide's "Reading a completed staging copy without waiting" for the refusals and the Direct3D 11 flush note.
- **`GpuBufferReadbackRing`** - fixed staging slots over `TryReadBuffer`, allocated once by
  `new GpuBufferReadbackRing(device, slotCount, slotSizeInBytes)`. `TryRecord(commands, source, sourceOffsetBytes,
  sizeInBytes, tag, completion)` records a copy in the caller's open list and retains its tag, byte count and
  caller-owned fence. Full returns `false` without a copy. `TryRead(destination, out tag, out sizeInBytes)` tries
  only the oldest entry, returns `false` with zero outputs and untouched bytes while pending or busy, and frees
  the slot only after a successful read. A larger destination keeps its unused tail. Both warmed operations
  allocate nothing, and neither waits, flushes, submits, synchronously maps or takes a blocking lock.
  `Capacity` is fixed and `PendingCount` includes unsubmitted recordings. `DiscardUnsubmitted(completion)` stably
  removes only that fence's entries for an abandoned list that was never submitted. Using it for submitted work
  is a caller error. The ring never resets or disposes a fence. It implements `IGpuFrameCompletionConsumer`.
  `HasPending` tests exact fence ownership. Teardown `ReleaseCompleted` consumes submitted entries after the
  caller proves completion by signal or host drain. `Dispose` consumes signaled entries, refuses while
  unsignaled entries remain, and frees only owned staging buffers. Keep a shared frame fence alive until every associated
  consumer has released it. A full ring skips diagnostics for that frame while rendering continues.
  Direct3D 11 completion needs a `Present` or drain
  because `Submit` does not flush.
- **`GpuFrameSubmission`** - one owner for a host's submitted command list and completion fences. Construct
  with the device and optional fixed `retainedFrames` and `consumerCapacity` (defaults 3 and 8).
  `Begin` abandons a previous unsubmitted recording and polls completed frames. `TryRetain(consumer, out fence)`
  gives every retained consumer of this frame the same fence, with a non-null output on true, or returns
  false when capacity is full.
  `TryRegister(participant)` is independent of diagnostic capacity. `Submit(commands)` submits exactly once,
  then delivers `IGpuFrameSubmissionParticipant.Submitted` to every registered participant. `Abandon` delivers
  `Abandoned` and discards only unsubmitted copies. A backend submission exception abandons logical state but
  quarantines potentially submitted staging until completion or teardown. Callback exceptions never turn
  submitted work into an abandoned copy. Failed consumer cleanup or queries quarantine the slot before external
  callbacks can escape, and cleanup still reaches other consumers. `Dispose` abandons unsubmitted recording, drains once at host teardown,
  releases retained consumers and disposes owned fences. Dispose it before the command list and device.
  `Submit(commands, completions)` combines caller fences with the retained frame fence in that one submission.
  `IGpuDevice.Submit(commands, ReadOnlySpan<IGpuFence>)` validates nulls and duplicates. Native backends signal
  every fence at one completion point. Legacy device implementations forward zero or one fence and refuse
  several with `NotSupportedException`.
  Once teardown starts, new recordings are refused. A failed teardown can be retried without exposing retained
  fences. On devices without completion fences, retention returns false and participant submission remains available.
- **GPU timestamps** - gate on `GpuCapabilities.SupportsTimestamps`, default false. Native Vulkan probes
  the selected queue's counter bits and the device period. Direct3D 11 probes timestamp and disjoint
  query creation on the actual device. Metal probes the timestamp counter set, supported sampling
  boundaries and sample-buffer creation. Its tick period comes from correlated CPU/GPU hardware clocks.
  The headless C++ Metal candidate uses the same probe and reports its period per resolved batch.
  Marker cost is part of instrumented GPU time and is never subtracted.
  `CreateTimestampPool(capacity)` and the
  optional command defaults throw `NotSupportedException` without support. A fixed-capacity
  `IGpuTimestampPool` records one batch with `BeginTimestamps(pool, count)`, increasing unique
  `WriteTimestamp(pool, index)` calls from 0 and `EndTimestamps(pool)`. They only encode work, never submit.
  Completed-frame proof also requires the optional `IGpuCommandListTimestampEnd` interface, implemented by
  Vulkan, Direct3D 11 and Metal. After writing every earlier index, call `FinishTimestampsOnEnd(pool, count - 1)`. The ordinary End
  writes that last marker and ends the batch after all GPU finalization and before the native seal. Manual
  write or end for the armed pool is refused. Lists without the interface cannot prove completed-frame time.
  Failed End and abandonment clear the tail without resetting the pool, which stays quarantined until teardown.
  `TryResolve(completion, ticks, out tickPeriodNanoseconds)` polls the same-device fence supplied to the
  submission containing `EndTimestamps`. Keep it unreset and alive until every associated readback is consumed.
  `Pending` and `Invalid` preserve caller ticks and return period zero. `Ready` publishes elapsed ticks relative
  to index 0 with a finite positive nanosecond period, preserving any destination tail. Repeated resolution
  returns the same terminal result until the next begin. Resolve never waits, flushes, submits or synchronously
  maps. Native scratch is preallocated and the complete normalization is checked before publication. Each
  adjacent interval must be shorter than one complete counter wrap. Allocate a fixed caller-owned ring with one
  pool per retained frame. When all pools are pending, record no timestamps that frame and keep rendering.
  The consumer guide's "GPU timestamps without waiting" gives the full lifetime and invalid-result contract.
  Opt-in performance harnesses use the internal
  [`GpuPerfTimestampRing`](../KhaozEngine.Render.Tests/Gpu/Performance/GpuPerfTimestampRing.cs) reference
  lifecycle. It freezes three pools and the marker count before warming, with 2 to 512 queries per pool.
  Unlike optional overlay collection, a full ring or missing sample invalidates its block. The caller drains
  once per batch of at most three, including the final short batch, then harvests once. The ring retains the
  exact submission fence through immutable publication and quarantines pending or invalid results without
  waiting or polling again. Pass labels and skipped-pass status remain adapter-owned.
  The outside-solution [renderer tooling harness](../tools/Renderer.Perf.Tooling.Tests/README.md)
  adds `RendererPerfRecorder`, `RendererPerfDevice` and
  `RendererPerfCommandList` beside its protocol records. They retain fixed command-owner, CPU-span,
  dispatch-size and framebuffer-format storage before recording. Logical requested calls, redundant bind
  requests, upload bytes and copy bytes stay separate from optional native emitted-state counters.
  Disabled tracing returns the native objects unchanged. Enabled forwarding preserves optional capture,
  fenced readback, memory, lifecycle, backend command-list and completed-End interfaces without wrapping
  resource handles or adding a submit or wait. These are test-harness references, not package APIs.
  Their [offline analysis contract](../docs/RENDERER-PERFORMANCE.md) keeps outer GPU totals, diagnostic
  pass intervals, logical work and native memory provenance separate. Unsupported values stay unavailable.
- **`GpuRetireQueue`** (since 17.37.0) - deferred disposal for anything a renderer frees MID-LIFE (a streamed mesh
  unloaded while the scene runs, a sprite atlas whose descriptor set fell out of the working set). `Retire(resource)`
  costs nothing at the call site, `BeginFrame()` seals the frame's retirements into one batch behind a fence and
  destroys every batch the GPU has provably finished with, and `Dispose()` flushes the tail behind one drain at
  teardown. It replaces the hand-rolled retire list each renderer used to carry
  ([#80](https://github.com/APKiwiOrg/KhaozEngine/issues/80)), so a new renderer gets the safe behaviour by
  construction rather than by remembering to copy another one.
  - `BeginFrame(frame.Submission)` shares a `GpuFrameSubmission` completion fence in the prepare phase, without
    an extra submission. The host and queue use the same device. The host submits before the next boundary and
    outlives the queue, or completes its own teardown first. Abandonment unseals the tail without freeing earlier
    readers. A failed submit retains its batch until completion or a successful host teardown drain. The queue
    never resets or disposes borrowed fences. Missing completion capacity leaves fresh retirements unsealed
    and increments `SharedSealDeferrals`. A later fence seals the accumulated tail, extending retention.
    When sealed batches plus consecutive deferred boundaries exceed `MaxSealedBatches`, a drain-capable queue
    drains once, increments `ValveDrains` and frees the whole holding, including the tail. No borrowed fence
    is reset or disposed. Frame-count-only queues never drain here. A custom host sharing such a queue must
    ensure eventual completion capacity. Shipping frame-counted queues use standalone frame boundaries.
    Devices without completion fences keep the ordinary fallback.
  - **Two factories, and the choice is about WHERE your frame boundary is.** `Create(device)` is the default:
    fence-polled ripeness where the device can signal on GPU completion, the frame count plus one `WaitForIdle`
    where it cannot. Minting the fence opens a command list of its own, so it must be advanced from a point with
    nothing recording on the device (the frame's prepare phase), or the seam refuses it with
    `GpuNestedRecordingException`. `CreateFrameCounted(device, frameDelay)` never mints a fence and never drains on
    the frame path, for a renderer whose only per-frame hook is INSIDE the frame's recording. `SpriteBatch` is that
    renderer, and it passes 4. The delay has to beat the deepest the CPU runs ahead of the GPU, which on the
    engine's own backends is what `KE_METAL_FRAMES_IN_FLIGHT` / `KE_VULKAN_FRAMES_IN_FLIGHT` /
    `KE_D3D11_FRAMES_IN_FLIGHT` set (default 3, up to 16) rather than the swapchain's image count, so 4 holds at
    the default and at a depth of 4 and has to be raised with the knob past that. On this path the count is the
    whole safety argument, and too small a delay is a use-after-free rather than an artifact.
  - **The safety valve bounds the holding, and it is the only reason the fence path ever drains.** A batch on the
    fence path lives until its fence signals, so a CPU that outruns its GPU (a software rasterizer, a weak card, an
    offscreen loop with no swapchain throttling it) grew the pending list, the batch list and the barrier's fence
    pool with no limit at all ([#425](https://github.com/APKiwiOrg/KhaozEngine/issues/425)). Past
    `MaxSealedBatches` sealed batches the queue stops polling and pays ONE `WaitForIdle`, which proves every
    submitted batch complete, then frees the whole holding behind it. `Create(device, frameDelay,
    maxSealedBatches)` sets it and `DefaultMaxSealedBatches` is 8: comfortably above the deepest a PRESENTED loop
    reaches, since the present stops the CPU at `KE_*_FRAMES_IN_FLIGHT` frames ahead (default 3) and each of those
    frames has to have retired something to seal a batch. Raising that knob wants this raised with it or you buy a
    drain you did not need, and `SealedBatchCapFor(device)` does that for you: it reads the running backend's own
    frames-in-flight variable and returns one more sealed batch per extra frame of depth, never below 8, which is
    what `Scene3D` passes ([#661](https://github.com/APKiwiOrg/KhaozEngine/issues/661)). So a consumer who deepens
    the pipeline pays nothing extra and a consumer who touches nothing gets the same 8 as before, and
    `FramesInFlightFor(device)` exposes that same resolved depth for cold bounded resource reservations.
    It uses the backend's own environment variable, inclusive depth limits and default fallback.
    `SealedBatchCapForDepth(n)` is the same rule with the depth handed in. What actually decides whether it fires is how far
    ahead the LOOP gets rather than how fast the GPU is: an offscreen loop that submits without presenting has
    nothing throttling it and runs eight or nine frames ahead on an M2 Max, where the engine's own 400-frame churn
    test parks the peak holding exactly on the cap and fires the valve anywhere from once to a couple of dozen times
    a run, against the 396 drains the unfenced fallback pays. The count is not reproducible, since it tracks how far
    ahead that pass got. The peak on the cap is. `ValveDrains` counts the firings, and it is the honest signal that
    the CPU is running away from the GPU rather than a defect reading. `SealedBatchCount`
    is the batch-level view of the holding that the bound is written against, next to the resource-level
    `PendingCount`. The frame-counted policies need no valve and get none: a batch there dies on the frame count
    alone, which caps the holding at `FrameDelay` batches by construction, and `CreateFrameCounted` must not drain
    on the frame path at all.
  - **`FlushAll()` and `Dispose()` are TEARDOWN, and the seam enforces that.** Both drain the device and then
    destroy everything pending, so calling either with something pending while anything is recording on that
    device raises `GpuDrainDuringRecordingException` naming the open recording, and frees nothing. A drain only
    waits out work that was already SUBMITTED, so it says nothing about the draws in an open list, and the
    disposals behind it would be a use-after-free with a drain in front of it. Mid-frame, `Retire` plus
    `BeginFrame` is the pair that frees things, and neither drains. An EMPTY flush stays a no-op even
    mid-recording: there is no drain and no disposal to protect, and refusing it would break the teardown a
    capture does after the seam refuses it mid-frame (#424).
  - **A throwing disposal never strands the queue** (#1760). Every path that frees (`BeginFrame()`,
    `BeginFrame(GpuFrameSubmission)` and its valve drain, the host's completion callbacks, `FlushAll()` and
    `Dispose()`) attempts each entry it frees exactly once and drops it whether or not it throws. The batch goes,
    a fence the queue owns returns to the barrier, every other ripe batch is still freed and a teardown also
    releases what a disposal retired on the way. Only then does the call report: one failure is rethrown
    unchanged with its original stack, and several form one `AggregateException` in attempt order. The next
    frame or flush therefore never disposes a failed entry again. The per-frame path allocates nothing for this
    unless something throws. `Dispose()` also attempts barrier teardown after release failures, reporting a
    barrier failure last, but a recording refusal or failed drain leaves the barrier intact.
  - **Gate on `GpuCapabilities.SupportsCompletionFences`, which all three native backends answer true.** The
    native Direct3D 11 backend answers true on a real device-wide completion counter, which was its one permitted
    capability difference from the deleted incumbent: that incumbent handed out a fence on Direct3D11 and OpenGL
    that was a `ManualResetEvent` set on the CPU as the submit call returned, a submit receipt saying nothing
    about the GPU, so those members reported FALSE. Keep the gate: `CreateFence()` throws on a backend that
    answers false rather than return a fence that lies, and a caller that cannot get one keeps whatever it did
    before.
- **Compiled shader programs.** `GpuShaderBundle.FromAssembly(assembly)` loads the embedded Slang v3 bundle.
  Rebuild assemblies that embed v1 or v2. Use `Get(id, variant)` with `CreateShaders(GpuShaderProgram)` for graphics
  and `GetCompute(id, variant)` with `CreateComputeShader(GpuComputeProgram)` for compute. Compute programs
  carry a binding table, validated workgroup dimensions and the stored `PreciseMath` flag. Either inherited factory default throws
  `GpuCompiledShaderUnsupportedException`, derived from `NotSupportedException`.
  Pipeline creation requires the program's bindings and the pipeline's layouts to match one to one, refused with
  `BundleLayoutMismatch`. Objective-C Metal and the headless C++ Metal candidate load both program kinds.
  See the [Metal package README](../KhaozEngine.Gpu.Metal/README.md) for graphics and readback limits.
  [docs/SHADERS.md](../docs/SHADERS.md) owns the authoring, build and loading rules.
- **Runtime GLSL compilation is memoized across devices** (since 17.37.0,
  [#640](https://github.com/APKiwiOrg/KhaozEngine/issues/640)). `CreateShadersFromSpirv` and
  `CreateComputeShaderFromSpirv` use a process-wide memo in front of glslang, keyed by source, stage
  and compile options. Each caller gets its own copy of the SPIR-V so it cannot mutate the stored module.
  The 512-module capacity bounds retained source text and code. Concurrent inserts can exceed it because
  the capacity check and insertion are separate. Later misses compile without inserting or evicting.
  `KE_SPIRV_CACHE` switches it off with the same five disable words the
  three backends' shader DISK caches take (`off`, `0`, `false`, `no`, `none`). Disable both layers to force
  runtime GLSL requests through the compiler.
- **Per-shader precise math** - pass `new GpuShaderCompileOptions(PreciseMath: true)` to
  `CreateComputeShaderFromSpirv(source, options)` or `CreateShadersFromSpirv(vertex, fragment, vertexOptions)`.
  Author GLSL `precise` on the arithmetic whose operation order matters. The option preserves that dataflow
  with shaderc optimization Zero and SPIR-V `NoContraction`, HLSL `precise` and FXC IEEE strictness, and MSL
  invariant arithmetic helpers with Metal fast math off for the requested compute or vertex stage. Fragment
  compilation stays at its default policy. Precise Metal emission backports the negative-zero seeds in
  SPIRV-Cross 2.23.0 multiplication helpers. It recognises only the pinned and already-corrected bodies,
  and refuses a changed helper. Removal is tracked in [#1495](https://github.com/APKiwiOrg/KhaozEngine/issues/1495).
  Pinned add, subtract and multiply templates ship with `[[clang::always_inline]]` rather than
  `[[clang::optnone]]` to avoid unoptimized calls. Fast math remains disabled for precise stages,
  preserving their arithmetic policy without changing helper bodies or signed-zero corrections.
  Precise SPIR-V declares `SignedZeroInfNanPreserve 32` with `SPV_KHR_float_controls` on every entry point.
  Vulkan float controls are core below the backend's Vulkan 1.3 floor, with no device enable bit.
  `GpuCapabilities.SupportsShaderFloatControls` reports the Vulkan property
  `shaderSignedZeroInfNanPreserveFloat32`. Vulkan shader creation refuses a precise request without it.
  Other APIs leave this Vulkan-specific capability false. Every compiler cache separates default and precise
  requests, including the revised IEEE-preservation policy identity.
  Validation accepts the same options through `ShaderValidation.ValidateCompute` and `ValidatePair`.
  The option adds no source qualifiers and promises no cross-device transcendental or denormal equivalence.
  Factories without precision support throw `GpuShaderPolicyUnsupportedException`, derived from
  `NotSupportedException`, with `PreciseMathUnavailable`. Vulkan reports `FloatControlsUnavailable` when its
  float-control property is absent. `Stage` names the refused compute or vertex stage.
  [Equipment coverage](../docs/EQUIPMENT-COVERAGE.md#runtime-carry-refusal-and-history) requests this
  policy for its carry and pulling graphics variants. Its native correctness and cost acceptance remain
  separate from headless compiler and scheduling evidence.
- **Native readiness.** `IGpuPipeline.EnsureDeviceReady()` realizes a deferred graphics pipeline, and
  `IGpuComputeShader.EnsureDeviceReady()` realizes a deferred compute shader. Both complete native creation
  without recording commands. Use them before publishing a replacement that needs to preserve a working
  fallback on refusal. Eager backend factories already complete this step. Handle decorators around a deferred
  backend forward the readiness call.
- **Explicit CPU compilation readiness** - `IGpuShaderSet.EnsureCompilationReady()` and
  `IGpuComputeShader.EnsureCompilationReady()` finish deferred CPU compiler work and deliver its original
  failure without creating or binding native device objects. Queue the complete cold shader/pipeline batch
  first, then join it inside the caller's optional-feature transaction. This moves the first-consumer wait
  to preparation. It adds no GPU wait and is not a warm draw or dispatch readiness poll. Synchronously
  compiled backends keep their existing behavior through the default no-op implementation.
- **Compute** (since 15.2.0) - `IGpuResourceFactory.CreateComputeShaderFromSpirv(computeGlsl)` compiles a GLSL 450
  compute source into an `IGpuComputeShader`, and `CreateComputePipeline(in GpuComputePipelineDescription)` builds an
  `IGpuComputePipeline` over it plus its resource layouts. Both handle types are separate from the graphics
  `IGpuShaderSet` / `IGpuPipeline`, so a compute pipeline bound for a draw is a compile error. `IGpuCommandList`
  gains `SetComputePipeline`, `SetComputeResourceSet` (plain and dynamic-offset), `Dispatch(x, y, z)`, and
  `CopyBuffer`. Storage resources: `GpuTextureUsage.Storage` for a read-write image (bound via
  `GpuResourceKind.TextureReadWrite`), and the existing `GpuBufferUsage.StructuredBufferReadOnly`/`ReadWrite` for
  storage buffers. Readback: `IGpuDevice.Map`/`Unmap` take a buffer as well as a texture, and
  `GpuReadback.ReadBuffer<T>` wraps the staging-copy-map-unmap sequence. Gate on `GpuCapabilities.SupportsCompute`;
  creating a compute shader or pipeline on a device without it throws.
  - **Both `CopyBuffer` offsets, and `ReadBuffer<T>`'s `srcOffsetBytes`, must be multiples of four** (since
    17.40.0). macOS requires it of the Metal copy selector, so the seam requires it of every backend rather than
    letting the same call succeed on three and throw on the fourth
    ([#602](https://github.com/APKiwiOrg/KhaozEngine/issues/602)). An offset that is not is an
    `ArgumentOutOfRangeException` naming the side it came from. The size is unconstrained.
  - **Read workgroup dimensions from the shader.** `IGpuComputeShader.ThreadGroupSizeX/Y/Z` reports the
    validated bundle triple for a compiled program or the SPIR-V module's `LocalSize` for a GLSL program.
    Metal uses the dimensions at dispatch, so C# needs no copy of them. Omitting the workgroup layout from
    GLSL compiles in a 1x1x1 default and dispatches one invocation per group.
  - **Ordering rules, since there is no barrier call.** Compute writes a storage texture that a graphics pass then
    samples: record BOTH in the SAME command list and create the texture `Storage | Sampled`. A dispatch or a draw
    that reads a storage buffer an earlier dispatch in the SAME command list wrote sees the write, with no drain
    between them. That covers a dependent dispatch chain and a draw whose vertex stage pulls its vertices from a
    compute-written buffer. Bind a buffer a command only reads as `StructuredBufferReadOnly` and one a dispatch
    writes as `StructuredBufferReadWrite`. Ordering between two command lists stays explicit: `End`, `Submit` and
    a wait before the second list reads. A pulled draw starts at vertex 0 and base vertex 0 and adds any storage
    base from a uniform, because `gl_VertexIndex` does not carry the draw's bases on Direct3D 11. Full reasoning
    per backend is on `IGpuCommandList`, in `docs/USING-KHAOZENGINE.md`, and in
    `docs/design/GPU-COMPUTE-DESIGN-2026-07-26.md`.
  - **A compute-written texture that also needs a mip chain is TWO textures.** A storage-image binding must cover
    exactly one mip level, and resource sets bind whole textures rather than views, so the compute target stays
    single-mip and a second `Sampled | GenerateMipmaps` texture carries the chain.
    `IGpuCommandList.CopyTextureSubresource(src, srcMip, srcLayer, dst, dstMip, dstLayer, w, h)` seeds the second
    one's base level per array layer; `GenerateMipmaps` then fills the rest. Both go in the same list as the
    dispatch and cost no extra drain - a transfer is where every backend synchronises anyway.
- **`ShaderValidation`** - `ValidatePair(vertexGlsl, fragmentGlsl, label?)` compiles a GLSL 450 vertex/fragment
  pair to SPIR-V and cross-compiles it to every backend target (HLSL and MSL) with NO `GraphicsDevice`,
  so a shader syntax error or a backend miscompile is caught in a fast GPU-free test loop instead of at first run
  on a real device of that backend. `ValidateCompute(computeGlsl, label?)` is the single-stage sibling for a
  compute shader. A compile failure throws `ShaderValidationException` with `Reason`, `Label`, `Stage` and
  `Target`. `FrontEndCompileFailed` retains its native cause and diagnostic. `CrossCompileFailed` retains the
  inner validation refusal. BOTH ALSO CHECK THE METAL BINDING ORDER (17.36.0, and `ValidateCompute` alone since 16.3.0),
  which is not a compile failure anywhere and is the one shader bug that renders a wrong picture instead of
  throwing. Metal has no binding decorations, so the cross-compiler assigns each resource an index of its own in
  first-reference order while the deleted Veldrid Metal backend bound a resource set by counting the layout in
  binding order, and a helper function that reads binding 1 before anything reads binding 0 silently swaps the two on
  Metal with Vulkan and Direct3D11 perfectly correct. One check runs over the emitted Metal, per stage:
  - **Index order, per stage, over buffers AND textures AND samplers.** Each emitted argument is joined back to
    the `(set, binding)` you declared through that stage's own SPIR-V decorations, so a swap between two
    resources OF THE SAME KIND is caught as well (two storage buffers are both `device T&` in Metal, which is
    why the 16.3.0 kind comparison could not see it). `MetalBindingOrderMismatch` carries both pairs in
    `DeclaredSet` / `DeclaredBinding` and `EmittedSet` / `EmittedBinding`, plus `ArgumentIndex` and `ExpectedIndex`. Since 18.0.0 the engine AUTHORS each Metal argument index by walking the
    reflected layout in binding order, and the native Metal backend binds against that same scheme, so this
    confirms the authored scheme reached the emission rather than constraining how the shader is written.

  **A second, pair-wide check lived here until #604.** It required every stage's resources to be a PREFIX of
  the layout's per index space, which is what the retired Veldrid Metal backend's one-counter-per-kind count
  over the whole layout needed. It served the engine's one-uniform-buffer-per-pipeline rule and retired with it
  ([#604](https://github.com/APKiwiOrg/KhaozEngine/issues/604)), so a pipeline whose two stages read disjoint
  uniform buffers validates clean now.

  It degrades rather than false-positives: an index space carrying an argument the join cannot resolve is
  dropped silently instead of guessed at. The engine's shader-source tests and custom GLSL tests can use
  this device-free check. Bundled Slang goes through the shader build step and exact pipeline layout checks.

This package builds NO device since 18.0.0, and the containment is complete: the resource, command and device
surface is the engine-owned `IGpuDevice` / `IGpuResourceFactory` / `IGpuCommandList` interface set, the backend
implementations are the three sibling packages, and no third-party type reaches the public API (asserted by
reflection in `GpuPublicApiTests` here, and by `ArchitectureTests.ThirdPartyHomes`, which maps the five
shader-toolchain package ids (`Silk.NET.Shaderc`, `Silk.NET.SPIRV.Cross`, `Silk.NET.SPIRV` and the two `.Native`
blobs) to this package alone, and to its shader toolchain alone). Adding a backend is a new
`IGpuDevice` implementation behind an `IGpuBackendProvider`, not a consumer-visible change.

**Linux host natives, packed here as well as in `KhaozEngine.Foundation`
([#723](https://github.com/APKiwiOrg/KhaozEngine/issues/723)).** Silk.NET resolves its bindings itself rather
than through `[DllImport]`, and on Linux it probes `runtimes/<distro rid>/native`, which nothing writes, so the
shader-toolchain natives (`libshaderc_shared`, `libspirv-cross`) never load until they sit flat beside the assemblies. This package carries a build rule that copies them
there on `build` and on a rid-agnostic `publish`, no-op on Windows, macOS and `publish -r <rid>`, opt out with
`<KhaozEngineFlattenHostNatives>false</KhaozEngineFlattenHostNatives>`. It ships here as well as in `Foundation`
because `Foundation` is not in this package's dependency closure, so a project that references this one and no
umbrella would otherwise get nothing. One physical rule file, so the two copies cannot drift.

## Native Vulkan vertex input

The candidate matches the compiled vertex entry point's inputs to layout attributes by
location and numeric class. Only matched streams need a vertex buffer bind. The candidate
checks non-indexed vertex windows and instance windows against the bound streams.

Every index in an indexed draw, plus the signed base vertex, must select valid elements from
the bound per-vertex streams. The same contract applies to GPU-written index data. Use the
draw's first index to select a subrange of the index buffer.

## Refusals

`GpuBackendProviderMissingException`, `GpuBackendRetiredException` and `GpuNoUsableBackendException`
retain their existing constructors and `InvalidOperationException` base. Engine paths always fill
their nullable `Reason`. A consumer-created message-only instance can leave it null.
`GpuNestedRecordingException` retains its owner/attempted constructor and `InvalidOperationException`
base. Every constructor fills its nullable `Reason`.

The BCL subtypes `GpuRecordingStateException` and `GpuTimestamp*Exception` require a reason in
every constructor and expose a non-nullable `Reason`. Each derives from the refusal's original BCL
exception type. Message text is developer prose. Branch on the reason and read the diagnostic properties.

`ShaderValidationException` keeps its `Exception` base and message-only constructors. Engine callers fill
`ShaderValidationRefusal` and the applicable identifiers. `RepairSourcePaths` copies supplied paths into an
exception-owned read-only snapshot, including when consumer code initializes it. `CrossCompileFailed` retains its inner refusal,
and `FrontEndCompileFailed` retains the actual compiler failure. `ShaderValidationArgumentException`,
`ShaderValidationRangeException` and `ShaderValidationStateException` derive from the original
`ArgumentException`, `ArgumentOutOfRangeException` and `InvalidOperationException` bases and require a reason.
The Vulkan shader-module cache's byte-length guard uses `ShaderValidationArgumentException`, retaining
`ParamName` and carrying `ByteLength` and `WordBytes`. Message text stays developer prose.

| Exception and reason member | What it refuses | Identifiers |
|---|---|---|
| `GpuBufferUsageArgumentException`, `GpuBufferUsageRefusal.UniformBindingCombination` | Refuses a uniform buffer combined with another binding of the same bytes. | `ParamName`, `Usage`, `ConflictingUsage` |
| `GpuBufferTransferRangeException`, `GpuBufferTransferRefusal.WindowOutsideBuffer` | Refuses a buffer write or copy window outside the logical buffer. | `ParamName`, `ActualValue`, `OffsetBytes`, `SizeBytes`, `BufferBytes`, optional `Side` |
| `GpuTextureTransferRangeException`, `GpuTextureTransferRefusal.SubresourceOutOfRange` | Refuses a copy, staging or upload subresource outside the texture. | `ParamName`, `ActualValue`, `MipLevel`, `ArrayLayer`, `MipLevels`, `ArrayLayers`, optional `Side` |
| `GpuTimestampDisposedException`, `GpuTimestampRefusal.TimestampDeviceUnavailable` | Refuses timestamp work after the Direct3D 11 device is lost or disposed. | `ObjectName`, `Backend` |
| `GpuDynamicBindingRangeException`, `GpuDynamicBindingRefusal.OffsetMisaligned` | Refuses a composed buffer offset that violates binding alignment. | `ParamName`, `ActualValue`, `ComposedOffset`, `AlignmentBytes`, `RingBase`, `RangeOffset`, `DynamicOffset`, `RangeBytes`, `SegmentStride`, optional `Set` and `Binding` |
| `GpuDynamicBindingRangeException`, `GpuDynamicBindingRefusal.WindowOutsideSegment` | Refuses a uniform window outside its own frame-ring segment. | `ParamName`, `ActualValue`, `RangeOffset`, `DynamicOffset`, `RangeBytes`, `SegmentStride`, optional `RecoveryOperation` |
| `GpuBackendCreationArgumentException`, `GpuBackendCreationRefusal.ForeignDiagnosticSettings` | Refuses headless creation with diagnostic settings not owned by the requested backend. | `ParamName`, `ExpectedBackend`, `ActualType` |
| `GpuBoundFramebufferException`, `GpuBoundFramebufferRefusal.FramebufferNotBound` | Refuses a framebuffer-dependent command when no framebuffer is bound. | `Command` |
| `GpuBoundFramebufferException`, `GpuBoundFramebufferRefusal.DepthAttachmentMissing` | Refuses a depth clear when the bound framebuffer declares no depth attachment. | `Command` |
| `GpuBoundFramebufferException`, `GpuBoundFramebufferRefusal.PipelineOutputsIncompatible` | Refuses a native Vulkan candidate draw when pipeline and framebuffer outputs differ. | `Command`, `PipelineColourCount` and `FramebufferColourCount` for a count mismatch, or `ColourAttachmentIndex`, `PipelineFormat` and `FramebufferFormat` for a format mismatch. The index is null for depth and the format is null for an absent attachment. |
| `GpuBoundFramebufferException`, `GpuBoundFramebufferRefusal.AttachmentSampled` | Refuses a native Vulkan candidate draw that samples an attachment of its bound framebuffer. | `Command`, `Slot`, `Binding` |
| `GpuRecordingStateException`, `GpuRecordingStateRefusal.ResourceSetNotBound` | Refuses a native Vulkan candidate draw or Metal dispatch with a required resource set missing. | `Backend`, `Command`, `Slot` |
| `GpuRecordingStateException`, `GpuRecordingStateRefusal.ResourceSetIncompatible` | Refuses a native Vulkan candidate draw with an incompatible layout or a Metal dispatch with a same-namespace incompatible layout. | `Backend`, `Command`, `Slot` |
| `MetalBindRecordsStateException`, `MetalBindRecordsRefusal.IndexSpaceMismatch` | Refuses a Metal dispatch or managed Metal draw with an argument in the wrong namespace. | `Set`, `Binding`, `Stage`, `ExpectedSpace`, `ActualSpace`, `ArgumentIndex` |
| `GpuRecordingStateException`, `GpuRecordingStateRefusal.VertexBufferNotBound` | Refuses a native Vulkan candidate draw with a required vertex input slot unbound. | `Backend`, `Command`, `Slot` |
| `GpuRecordingStateException`, `GpuRecordingStateRefusal.IndexBufferNotBound` | Refuses a native Vulkan candidate indexed draw with no index buffer. | `Backend`, `Command` |
| `GpuRecordingStateException`, `GpuRecordingStateRefusal.VertexFetchOutOfRange` | Refuses a native Vulkan candidate draw whose non-indexed vertex or instance window exceeds its stream. | `Backend`, `Command`, `Slot` |
| `GpuRecordingStateException`, `GpuRecordingStateRefusal.ValidationSinkReentry` | Refuses same-thread reentry or teardown of a device with busy validation delivery from a sink. | `Backend`, `Command` |
| `ShaderValidationException`, `ShaderValidationRefusal.VertexInputMissing` or `VertexInputTypeMismatch` | Refuses native Vulkan graphics pipeline creation if a vertex input is missing or has the wrong numeric class. | `Label`, `Stage`, `Location` |
| `GpuDynamicBindingException`, `GpuDynamicBindingRefusal.DynamicElementMissing` | Refuses a nonzero dynamic offset on a set with no dynamic layout element, on all three native backends. | `ParamName`, `Backend`, `Set`, `DynamicOffset` |
| `GpuCompiledShaderUnsupportedException`, `GpuCompiledShaderRefusal.CompiledProgramsUnavailable` | Refuses a compiled graphics or compute program the factory cannot create. | `ProgramId`, `Variant` (empty for the default variant), `FactoryType`, `Command` and `Backend` when known |
| `ShaderValidationException`, `ShaderValidationRefusal.BundleCorrupt` | Refuses a shader bundle that is not JSON or has a malformed field, a resource kind that is not a `GpuResourceKind` member name or a repeated program variant. Also refuses a program whose bindings in a set do not run from 0 without a gap, or that puts two bindings on one set and binding. | `Label` (the bundle origin or resource name) and `InnerException` for a malformed bundle. For a program's bindings, `Label` (the program id), `Set` and `Binding` (the first binding out of place in set then binding order). |
| `ShaderValidationException`, `ShaderValidationRefusal.BundleFormatUnsupported` | Refuses a shader bundle whose `format` is not `khaoz-shader-bundle` or whose `version` is not `GpuShaderBundle.FormatVersion`. | `Label` (the bundle origin), `FormatVersion` (the version found, null when absent) |
| `ShaderValidationException`, `ShaderValidationRefusal.BundleLayoutMismatch` | Refuses a pipeline whose resource layouts do not match its compiled program one to one: a binding with no layout element of its kind at its set and binding, a declared element no binding reads, or two bindings on one set and binding. Empty layouts, trailing or for a set the program does not read, are allowed. | `Label` (the program id), `Set`, `Binding` (the first unmatched position in set then binding order), `Stage` for compute |
| `ShaderValidationException`, `ShaderValidationRefusal.BundleMissing` | Refuses `GpuShaderBundle.FromAssembly` on an assembly that embeds no `<AssemblyName>.khaoz.shaders.json` resource, a build misconfiguration rather than corrupt data. | `Label` (the resource name) |
| `ShaderValidationException`, `ShaderValidationRefusal.BundleProgramKindMismatch` | Refuses an existing program and variant when the getter expects the other program kind. | `Label` (the program id), `Stages` (the program's actual stage mask) |
| `ShaderValidationException`, `ShaderValidationRefusal.BundleProgramUnknown` | Refuses a bundle lookup of a program id the bundle does not contain. | `Label` (the program id) |
| `ShaderValidationException`, `ShaderValidationRefusal.BundleVariantUnknown` | Refuses a bundle lookup of a variant the program does not have. | `Label` (the program id) |
| `ShaderValidationException`, `ShaderValidationRefusal.ComputeLocalSizeMissing` | Refuses a compute module without a literal local-size execution mode. | `Label` |
| `ShaderValidationException`, `ShaderValidationRefusal.ComputeLocalSizeSpecialized` | Refuses a compute local size requiring specialization constant evaluation. | `Label`, `ExecutionMode` |
| `ShaderValidationException`, `ShaderValidationRefusal.CrossCompileFailed` | Refuses a shader translation after a structured cross-compiler failure is caught. | `Label`, `Stage`, `Target`, `InnerException` |
| `ShaderValidationException`, `ShaderValidationRefusal.CrossContextCreationFailed` | Refuses a SPIRV-Cross context that cannot be created. | `Label`, `Operation`, `ResultCode` |
| `ShaderValidationException`, `ShaderValidationRefusal.CrossNativeCallFailed` | Refuses a failed SPIRV-Cross native operation. | `Label`, `Operation`, `ResultCode`, `Diagnostic` |
| `ShaderValidationException`, `ShaderValidationRefusal.D3D11FxcOutputEmpty` | Refuses successful FXC compilation that produced no bytecode. | `Label`, `Profile`, `Stage` |
| `ShaderValidationException`, `ShaderValidationRefusal.D3D11FxcRejected` | Refuses emitted HLSL rejected by FXC. | `Label`, `Profile`, `Stage`, `HResult`, `Diagnostic` |
| `ShaderValidationException`, `ShaderValidationRefusal.D3D11RegisterMismatch` | Refuses a Direct3D 11 pipeline whose compiled program names an HLSL register for a binding other than the one the layout rule gives its set and binding. Runs after the `BundleLayoutMismatch` check passes. | `Label` (the program id), `Set`, `Binding` (the first mismatched binding in set then binding order), `Stage` for compute |
| `ShaderValidationException`, `ShaderValidationRefusal.D3D11UserSemanticHole` | Refuses a holed user-semantic sequence that the native compiler can miscompile. | `Label`, `Semantic`, `FirstMissingIndex`, `RepairSourcePaths` |
| `ShaderValidationException`, `ShaderValidationRefusal.D3D11VertexModuleEmpty` | Refuses reflection of an empty compiled vertex module. | `Label` |
| `ShaderValidationException`, `ShaderValidationRefusal.D3D11VertexReflectionFailed` | Refuses a vertex module whose compiled signature cannot be reflected. | `Label`, `Diagnostic`, `InnerException` |
| `ShaderValidationException`, `ShaderValidationRefusal.FrontEndCompileFailed` | Refuses GLSL source that fails compilation to SPIR-V. | `Label`, `Stage`, `Target`, `Diagnostic` |
| `ShaderValidationStateException`, `ShaderValidationRefusal.FrontEndCompilerInitializationFailed` | Refuses a front-end compiler initialization that returns null. | `NativeObjectKind` |
| `ShaderValidationStateException`, `ShaderValidationRefusal.FrontEndNativeCompileFailed` | Refuses a failed native front-end compile result. | `Status`, `Diagnostic` |
| `ShaderValidationStateException`, `ShaderValidationRefusal.FrontEndOptionsInitializationFailed` | Refuses front-end compile options initialization that returns null. | `NativeObjectKind` |
| `ShaderValidationStateException`, `ShaderValidationRefusal.FrontEndResultMissing` | Refuses front-end compilation that returns no native result. | `NativeOperation` |
| `ShaderValidationException`, `ShaderValidationRefusal.MetalBindingIndexInvalid` | Refuses an emitted resource use naming an undeclared binding. | `Label`, `Stage`, `Set`, `Binding`, `ElementCount` |
| `ShaderValidationException`, `ShaderValidationRefusal.MetalBindingOrderMismatch` | Refuses a Metal resource argument whose index disagrees with authored binding order. | `Label`, `Stage`, `Space`, `ArgumentIndex`, `DeclaredSet`, `DeclaredBinding`, `EmittedSet`, `EmittedBinding`, `ExpectedIndex` |
| `ShaderValidationException`, `ShaderValidationRefusal.MetalBufferKindOrderMismatch` | Refuses emitted Metal buffer kinds that disagree with reflected binding order. | `Label`, `Slot`, `DeclaredBufferKind`, `EmittedKind` |
| `ShaderValidationException`, `ShaderValidationRefusal.MetalBundleBufferIndexOutOfRange` | Refuses a bundled Metal buffer index outside 0 through 15. | `Label` (program id), `Set`, `Binding`, `ArgumentIndex`, `Stage` for bundled compute |
| `ShaderValidationException`, `ShaderValidationRefusal.MetalCachedStageMissing` | Refuses a cached resource use whose stage has no source payload. | `Label`, `Stage`, `Set`, `Binding` |
| `ShaderValidationException`, `ShaderValidationRefusal.MetalComputePipelineRejected` | Refuses a compute pipeline rejected by the native Metal device. | `PipelineKind`, `Diagnostic`, `NativeDiagnosticMissing` |
| `ShaderValidationStateException`, `ShaderValidationRefusal.MetalDepthStateUnavailable` | Refuses a nil native depth-stencil state during pipeline construction. | `NativeClass` |
| `ShaderValidationException`, `ShaderValidationRefusal.MetalEntryArgumentsMissing` | Refuses an emitted Metal entry point without an argument list. | `Label`, `Stage` |
| `ShaderValidationException`, `ShaderValidationRefusal.MetalEntryArgumentsUnclosed` | Refuses an emitted Metal entry point with an unclosed argument list. | `Label`, `Stage` |
| `ShaderValidationException`, `ShaderValidationRefusal.MetalEntryNameUnreadable` | Refuses an emitted Metal entry point whose function name cannot be read. | `Label`, `Stage` |
| `ShaderValidationException`, `ShaderValidationRefusal.MetalEntryPointMissing` | Refuses emitted MSL with no entry point for the requested stage. | `Label`, `Stage`, `EntryPointKeyword` |
| `ShaderValidationException`, `ShaderValidationRefusal.MetalGraphicsPipelineRejected` | Refuses a graphics pipeline rejected by the native Metal device. | `PipelineKind`, `Diagnostic`, `NativeDiagnosticMissing` |
| `ShaderValidationException`, `ShaderValidationRefusal.MetalHelperBufferUnnumbered` | Refuses a Metal helper buffer or memory argument outside the authored index scheme. | `Label`, `Stage`, `HelperKind`, `Policy` |
| `ShaderValidationException`, `ShaderValidationRefusal.MetalLayoutCountMismatch` | Refuses a pipeline layout array whose length differs from shader reflection. | `Label`, `DeclaredLayoutCount`, `ReflectedLayoutCount` |
| `ShaderValidationException`, `ShaderValidationRefusal.MetalLayoutElementCountMismatch` | Refuses a resource layout whose element count differs from shader reflection. | `Label`, `Set`, `DeclaredElementCount`, `ReflectedElementCount` |
| `ShaderValidationException`, `ShaderValidationRefusal.MetalLayoutKindMismatch` | Refuses a resource layout whose element kind differs from shader reflection. | `Label`, `Set`, `Binding`, `DeclaredKind`, `ReflectedKind` |
| `ShaderValidationException`, `ShaderValidationRefusal.MetalLibraryFunctionMissing` | Refuses a compiled Metal library without the parsed entry-point function. | `Label`, `Stage`, `EntryPoint`, `Policy` |
| `ShaderValidationException`, `ShaderValidationRefusal.MetalLibraryRejected` | Refuses emitted MSL rejected by the native Metal library compiler. | `Label`, `Stage`, `EntryPoint`, `Diagnostic`, `NativeDiagnosticMissing`, `SourceOrigin` |
| `ShaderValidationStateException`, `ShaderValidationRefusal.MetalNativeClassUnavailable` | Refuses shader or pipeline descriptor creation when the Objective-C class is unavailable. | `NativeClass` |
| `ShaderValidationException`, `ShaderValidationRefusal.MetalProgramStageMissing` | Refuses a Metal program stage that the program does not contain. | `Stage` |
| `ShaderValidationException`, `ShaderValidationRefusal.MetalProgramStageShapeInvalid` | Refuses a Metal program that is neither a compute stage nor a vertex and fragment pair. | `Label`, `StageCount`, `Stages` |
| `ShaderValidationException`, `ShaderValidationRefusal.MetalResourceUseDuplicate` | Refuses a repeated logical resource use or two bundled bindings that share one Metal argument slot. | `Label`, `Set`, `Binding`, `Stage` for emitted per-stage uses and bundled compute. Physical slot collisions also carry `Space` and `ArgumentIndex`. |
| `ShaderValidationException`, `ShaderValidationRefusal.MetalResourceUseListMissing` | Refuses a cross-compiled Metal stage with no resource-use list. | `Label`, `Stage` |
| `ShaderValidationException`, `ShaderValidationRefusal.MetalSetIndexInvalid` | Refuses an emitted resource use naming an undeclared set. | `Label`, `Stage`, `Set`, `LayoutCount`, `Binding` |
| `ShaderValidationException`, `ShaderValidationRefusal.MetalVertexBufferCollision` | Refuses a reflected vertex resource buffer colliding with vertex stream indices. | `Label`, `Set`, `Binding`, `ArgumentIndex`, `StreamCount`, `LowestStreamIndex`, `BufferTableSize`, `Policy` |
| `ShaderValidationArgumentException`, `ShaderValidationRefusal.SpirvLengthInvalid` | Refuses an incomplete five-word SPIR-V header or a partial word before Vulkan rewriting or module creation. | `ParamName`, `ByteLength`, `WordBytes` |
| `ShaderValidationArgumentException`, `ShaderValidationRefusal.ProgramStageMismatch` | Refuses a typed stage in the wrong position in a native program. | `Stage`, `ExpectedStage` |
| `ShaderValidationArgumentException`, `ShaderValidationRefusal.ShaderPayloadKindUnknown` or `ShaderPayloadKindsMismatch` | Refuses an unknown native payload kind or different kinds in the two graphics stages. | `Stage`, `RejectedValue`, plus `ExpectedPayloadKind` for a mismatch |
| `ShaderValidationArgumentException`, `ShaderValidationRefusal.MslSourceInvalid` or `ShaderEntryPointInvalid` | Refuses empty, invalid UTF-8 or NUL-containing MSL source or entry names, and overlong entry names. | `Stage`, `ByteLength` |
| `ShaderValidationArgumentException`, `ShaderValidationRefusal.ShaderPrecisionFlagInvalid` | Refuses a native shader precision flag outside the binary range. | `Stage`, `RejectedValue` |
| `ShaderValidationArgumentException`, `ShaderValidationRefusal.WorkgroupDimensionInvalid` | Refuses a zero workgroup dimension, a cumulative product above `UInt32.MaxValue`, or a Metal compute local size that exceeds its axis or pipeline limit. | `Stage`, `WorkgroupAxis` (zero-based), `RejectedValue` |
| `ShaderValidationArgumentException`, `ShaderValidationRefusal.ShaderBindingKindInvalid`, `ShaderBindingVisibilityInvalid` or `ShaderBindingSlotDuplicate` | Refuses an unknown resource kind, incompatible stage visibility or a repeated logical slot. | `Stage` (binding visibility), `Set`, `Binding`, `ResourceKind` |
| `ShaderValidationArgumentException`, `ShaderValidationRefusal.MetalBindingIndexInvalid` | Refuses an active Metal pipeline argument omitted by the bundled binding table. | `Stage`, `MetalNamespace` (0 for buffer, 1 for texture, 2 for sampler or `UInt32.MaxValue` outside those namespaces), `MetalIndex`. `Set` and `Binding` are null. |
| `ShaderValidationArgumentException`, `ShaderValidationRefusal.MetalBindingNamespaceMismatch` or `MetalBindingIndexDuplicate` | Refuses a Metal argument namespace that conflicts with the resource kind or an index repeated within that namespace. These checks apply to MSL payloads. | `Stage` (binding visibility), `Set`, `Binding`, `ResourceKind`, `MetalNamespace`, `MetalIndex` |
| `ShaderValidationRangeException`, `ShaderValidationRefusal.MetalVertexStreamCountInvalid` | Refuses a vertex stream count outside the Metal argument table capacity. | `ParamName`, `ActualValue`, `Label`, `StreamCount`, `BufferTableSize` |
| `ShaderValidationException`, `ShaderValidationRefusal.ReflectionResourceKindUnsupported` | Refuses a reflected resource kind absent from the GPU contract mirror. | `Label`, `NativeResourceKind`, `SourceDeclaration` |
| `ShaderValidationException`, `ShaderValidationRefusal.ReflectionVertexFormatUnsupported` | Refuses a reflected vertex input format absent from the GPU contract mirror. | `Label`, `NativeBaseType`, `ComponentCount` |
| `ShaderValidationException`, `ShaderValidationRefusal.SpirvInstructionMalformed` | Refuses a truncated or non-advancing SPIR-V instruction. | `Label`, `WordOffset`, `WordCount`, `ModuleWordCount` |
| `ShaderValidationException`, `ShaderValidationRefusal.SpirvLengthInvalid` | Refuses bytes that cannot form the required SPIR-V word or module layout. | `Label`, `ByteLength`, `MinimumHeaderBytes`, `WordBytes` |
| `ShaderValidationException`, `ShaderValidationRefusal.SpirvMagicInvalid` | Refuses a SPIR-V module with the wrong magic number. | `Label`, `ActualMagic`, `ExpectedMagic` |
| `GpuResourceSetException`, `GpuResourceSetRefusal.BufferWindowOutsideResource` | Refuses a binding window that does not fit within the buffer. | `ParamName`, `ElementName`, `Binding`, `RangeOffset`, `RangeBytes`, `BufferBytes` |
| `GpuResourceSetException`, `GpuResourceSetRefusal.BufferUsageMissing` | Refuses a buffer without the descriptor's required usage. | `ParamName`, `ElementName`, `Binding`, `ResourceKind`, `ActualBufferUsage`, `RequiredBufferUsage` |
| `GpuResourceSetException`, `GpuResourceSetRefusal.BufferOffsetMisaligned` | Refuses a buffer offset that is not aligned for its descriptor. | `ParamName`, `ElementName`, `Binding`, `ResourceKind`, `RangeOffset`, `RangeBytes`, `BufferBytes`, `RequiredOffsetAlignment` |
| `GpuResourceSetException`, `GpuResourceSetRefusal.BufferWindowExceedsDescriptorLimit` | Refuses a window larger than the adapter allows in a descriptor. | `ParamName`, `ElementName`, `Binding`, `ResourceKind`, `RangeOffset`, `RangeBytes`, `BufferBytes`, `MaximumRangeBytes` |
| `GpuResourceSetException`, `GpuResourceSetRefusal.NativeHandleMissing` | Refuses a set resource whose native handle was already released. | `ParamName`, `ElementName`, `Binding`, `ResourceKind`, `NativeHandleKind` |
| `GpuResourceSetException`, `GpuResourceSetRefusal.ResourceCountMismatch` | Refuses a set whose resource count differs from its layout. | `ParamName`, `DeclaredCount`, `SuppliedCount` |
| `GpuResourceSetException`, `GpuResourceSetRefusal.ResourceKindMismatch` | Refuses a resource whose type does not match the layout element. | `ParamName`, `ElementName`, `Binding`, `ResourceKind`, `ActualType`, `ExpectedType` |
| `GpuResourceSetException`, `GpuResourceSetRefusal.ResourceMissing` | Refuses a null resource in a set declaration. | `ParamName`, `ElementName`, `Binding` |
| `GpuResourceSetException`, `GpuResourceSetRefusal.StagingTextureCannotBind` | Refuses a staging texture as a shader texture binding. | `ParamName`, `ElementName`, `Binding`, `ResourceKind` |
| `GpuResourceSetException`, `GpuResourceSetRefusal.TextureUsageMissing` | Refuses a texture lacking the usage required by the layout binding. | `ParamName`, `ElementName`, `Binding`, `ResourceKind`, `ActualUsage`, `RequiredUsage` |
| `GpuResourceOwnershipArgumentException`, `GpuResourceOwnershipRefusal.DifferentDevice` | Refuses a resource created by a different device of the same backend. | `ParamName`, `ExpectedBackend`, `ResourceKind`, `Context` |
| `GpuResourceOwnershipArgumentException`, `GpuResourceOwnershipRefusal.ForeignBackend` | Refuses a resource from another backend at bind, map, readback or upload admission. | `ParamName`, `ExpectedBackend`, `ActualType`, `ExpectedType`, `ResourceKind`, `Context`, `ResourceIndex`, `PipelineKind` |
| `GpuResourceOwnershipArgumentException`, `GpuResourceOwnershipRefusal.MissingResource` | Refuses a required resource that was not supplied. | `ParamName`, `ResourceKind`, `Context`, optional `ResourceIndex`, `ActualType`, `ExpectedType`, `RegisterLetter` |
| `GpuResourceOwnershipDisposedException`, `GpuResourceOwnershipRefusal.NativeHandleReleased` | Refuses use of a resource whose native handle has been released. | `ObjectName`, `NativeHandleKind`, `ResourceKind`, `Context` |
| `GpuFramebufferException`, `GpuFramebufferRefusal.AttachmentNotRenderable` | Refuses an attachment without the native texture or view needed for rendering. | `Attachment`, `ActualUsage`, `RequiredUsage`, `IsStaging`, `NativeHandleKind` |
| `GpuFramebufferException`, `GpuFramebufferRefusal.AttachmentShapeMismatch` | Refuses attachments that do not share one size and sample count. | `Attachment`, `Width`, `Height`, `SampleCount`, `ExpectedWidth`, `ExpectedHeight`, `ExpectedSampleCount` |
| `GpuFramebufferException`, `GpuFramebufferRefusal.AttachmentViewMissing` | Refuses an attachment with no required native render view. | `ParamName`, `Attachment`, `ActualUsage`, `RequiredUsage`, `IsStaging`, `NativeHandleKind` |
| `GpuFramebufferException`, `GpuFramebufferRefusal.NoAttachments` | Refuses a framebuffer with no colour or depth attachment. | `ParamName`, `ColourAttachmentCount`, `HasDepth` |
| `GpuFramebufferException`, `GpuFramebufferRefusal.ColourAttachmentCountExceeded` | Refuses a framebuffer above the colour attachment limit. | `ParamName`, `ColourAttachmentCount`, `MaxColourAttachmentCount` |
| `GpuFramebufferException`, `GpuFramebufferRefusal.DuplicateAttachment` | Refuses a framebuffer with a repeated texture. | `ParamName`, `AttachmentIndex`, `AttachmentToken` |
| `GpuFramebufferException`, `GpuFramebufferRefusal.ExtentExceeded` | Refuses a framebuffer whose extent exceeds a device axis limit. | `ParamName`, `Width`, `Height`, the exceeded `MaxWidth` or `MaxHeight` |
| `GpuPipelineOutputsException`, `GpuPipelineOutputsRefusal.BlendCountMismatch` | Refuses a graphics pipeline whose blend state count differs from its colour outputs. | `ParamName`, `DeclaredBlendCount`, `ColourOutputCount`, `PipelineKind` |
| `GpuResourceLayoutException`, `GpuResourceLayoutRefusal.DynamicOffsetUnsupportedForKind` | Refuses a dynamic offset on a resource kind the backend cannot rebase. | `ParamName`, `Backend`, `ElementName`, `Binding`, `ResourceKind` |
| `GpuTextureTransferArgumentException`, `GpuTextureTransferRefusal.MipChainRequired` | Refuses mip generation without a real texture and multiple mip levels. | `ParamName`, `MipLevels`, `IsStaging`, `NativeHandleMissing` |
| `GpuTextureTransferArgumentException`, `GpuTextureTransferRefusal.ResolveShapeMismatch` | Refuses a multisample resolve whose source or destination is not a compatible attachment. | `ParamName`, `SourceSampleCount`, `DestinationSampleCount`, `SourceWidth`, `SourceHeight`, `DestinationWidth`, `DestinationHeight`, `SourceFormat`, `DestinationFormat`, `SourceIsStaging`, `DestinationIsStaging` |
| `GpuTextureTransferArgumentException`, `GpuTextureTransferRefusal.MultisampledTransferImage` | Refuses a transfer between a staging buffer or CPU payload and a multisampled image. | `ParamName`, `SourceSampleCount`, `DestinationSampleCount` |
| `GpuTextureTransferArgumentException`, `GpuTextureTransferRefusal.TextureShapeMismatch` | Refuses a whole copy with incompatible texture shapes. On Metal, this also covers incompatible regional copy formats. Mixed Metal image and staging copies require equal packed bytes per texel. | `ParamName`, `SourceWidth`, `SourceHeight`, `SourceFormat`, `SourceMipLevels`, `SourceArrayLayers`, `DestinationWidth`, `DestinationHeight`, `DestinationFormat`, `DestinationMipLevels`, `DestinationArrayLayers` |
| `GpuSwapchainCopyArgumentException`, `GpuSwapchainCopyRefusal.ColourAttachmentCount` | Refuses a swapchain source without exactly one colour attachment. | `ParamName`, `ColourAttachmentCount` |
| `GpuSwapchainCopyArgumentException`, `GpuSwapchainCopyRefusal.DestinationShapeMismatch` | Refuses a swapchain copy destination whose complete texture shape differs. | `ParamName`, `SourceWidth`, `SourceHeight`, `SourceFormat`, `DestinationWidth`, `DestinationHeight`, `DestinationFormat`, `DestinationMipLevels`, `DestinationSampleCount` |
| `GpuSwapchainCopyStateException`, `GpuSwapchainCopyRefusal.SwapchainNotBound` | Refuses a swapchain copy before the source swapchain is bound in this recording. | `Command` |
| `GpuSwapchainCopyStateException`, `GpuSwapchainCopyRefusal.SwapchainNotCopyable` | Refuses a copy without a live copyable swapchain image. | `Command` |
| `GpuBackendProviderMissingException`, `GpuBackendProviderMissingRefusal.ProviderNotRegistered` | A backend has no registered provider and cannot fall back. | `Backend`, `RegistrationConvention`, optional `RegistrationMethod` |
| `GpuBackendRetiredException`, `GpuBackendRetiredRefusal.BackendRetired` | An explicitly named backend whose implementation was retired. | `Backend`, `Replacement`, `RetirementVersion` |
| `GpuNoUsableBackendException`, `GpuNoUsableBackendRefusal.RequestedCreationFailed` | The requested backend and its fallback both threw. | `RequestedBackend`, `FallbackBackend`, `RequestedFailure`, `InnerException`, `FallbackFailure` |
| `GpuNoUsableBackendException`, `GpuNoUsableBackendRefusal.RequestedMachineUnsupported` | The requested backend failed its support probe and the fallback failed. | `RequestedBackend`, `FallbackBackend`, `RequestedFailure`, `InnerException`, `FallbackFailure` |
| `GpuNoUsableBackendException`, `GpuNoUsableBackendRefusal.RequestedProviderNotRegistered` | A stored preference had no registered provider and its fallback failed. | `RequestedBackend`, `FallbackBackend`, `RequestedFailure`, `InnerException`, `FallbackFailure` |
| `GpuNestedRecordingException`, `GpuNestedRecordingRefusal.RecordingAlreadyOpen` | A second recording while one is already open on the device. | `Owner`, `Attempted` |
| `GpuRecordingStateException`, `GpuRecordingStateRefusal.BeginWhileRecording` | Begin while a command list is already recording | `Backend`, `Command` |
| `GpuRecordingStateException`, `GpuRecordingStateRefusal.CommandOutsideRecording` | a command that requires an open recording | `Backend`, `Command` |
| `GpuRecordingStateException`, `GpuRecordingStateRefusal.EndWithoutRecording` | End before a recording has begun or after a failed recording was abandoned | `Backend`, `Command` |
| `GpuRecordingStateException`, `GpuRecordingStateRefusal.RecordingAlreadySealed` | End when the recording is already sealed | `Backend`, `Command` |
| `GpuRecordingStateException`, `GpuRecordingStateRefusal.SubmissionWithoutSeal` | submission of a command list without a sealed recording | `Backend`, `Command` |
| `GpuRecordingStateException`, `GpuRecordingStateRefusal.GraphicsPipelineNotBound` | Draw or DrawIndexed without a graphics pipeline in this recording | `Backend`, `Command` |
| `GpuRecordingStateException`, `GpuRecordingStateRefusal.ComputePipelineNotBound` | Dispatch without a compute pipeline in this recording | `Backend`, `Command` |
| `ArgumentOutOfRangeException` | An admitted `Dispatch` exceeds the inclusive backend limit for an axis. Zero is valid and the first failing axis is chosen in X, Y, Z order. | `ParamName` (`groupCountX`, `groupCountY` or `groupCountZ`), `ActualValue` (the rejected `uint` count) |
| `GpuTimestampStateException`, `GpuTimestampRefusal.BatchNotEnded` | resolving or awaiting a batch that has not ended | `Command`, `Count` |
| `GpuTimestampStateException`, `GpuTimestampRefusal.BatchNotRecording` | a timestamp write or tail arm before the batch begins | `Command` |
| `GpuTimestampRangeException`, `GpuTimestampRefusal.FinalIndexRequired` | arming any index except the batch final index | `ParamName`, `ActualValue`, `FinalIndex`, `Count` |
| `GpuTimestampStateException`, `GpuTimestampRefusal.IncompleteBatch` | ending a batch whose timestamps are incomplete | `WrittenCount`, `Count` |
| `GpuTimestampStateException`, `GpuTimestampRefusal.IndexOutOfSequence` | an index that repeats or skips the next timestamp | `Index`, `ExpectedIndex`, `Count` |
| `GpuTimestampStateException`, `GpuTimestampRefusal.ManualFinalizationWhileArmed` | manual write or end of the timestamp pool reserved for command-list End | `Backend`, `Command` |
| `GpuTimestampArgumentException`, `GpuTimestampRefusal.OutputTooSmall` | an output span that cannot hold the batch | `ParamName`, `SuppliedCount`, `RequiredCount` |
| `GpuTimestampStateException`, `GpuTimestampRefusal.TailAlreadyArmed` | arming a second timestamp tail in one recording | `Backend` |
| `GpuTimestampStateException`, `GpuTimestampRefusal.TailPrefixIncomplete` | arming until all earlier timestamps are written and the final one is unwritten | `ExpectedIndex`, `FinalIndex`, `Count` |
| `GpuTimestampStateException`, `GpuTimestampRefusal.TimestampDeviceUnavailable` | using a timestamp device that is lost or disposed | `Backend` |
| `GpuTimestampUnsupportedException`, `GpuTimestampRefusal.TimestampUnsupported` | timestamps when the device or adapter has no timestamp capability | `Backend`, `Command`, `Detail` |
| `GpuTimestampStateException`, `GpuTimestampRefusal.UnresolvedBatch` | beginning a batch while the preceding batch is unresolved | `Count`, `Backend` |
| `GpuTimestampStateException`, `GpuTimestampRefusal.WrongRecording` | timestamp work on another list, command buffer or recording | `Backend`, `Command`, `RecordingId` |

`IGpuCommandList.SetPipeline(null)` and `SetComputePipeline(null)` throw plain `ArgumentNullException`
with `ParamName` equal to `p` at the call on every backend. Refusal precedes native commands, recorded
operations and bound-state changes. Null is not an unbind operation, and the prior binding remains usable
([#1808](https://github.com/APKiwiOrg/KhaozEngine/issues/1808)).

Ownership checks also cover framebuffer attachment adapters, pipeline and resource-set binds, uploads,
completed staging-buffer reads and swapchain-copy command lists. A null slot in a pipeline's layout
array carries `MissingResource` with `ResourceIndex`. A retirement queue refuses a frame submission
from another device with `DifferentDevice`, or `ForeignBackend` when its backend differs. These checks
retain their original parameter names.

Missing-provider refusals always carry `RegistrationConvention = "KhaozEngine<Backend>.Register()"`.
`RegistrationMethod` carries the known startup entry point, such as `KhaozEngineD3D11.Register()`, and is null
for an unrecognized backend. The convention remains actionable for appended backends without adding a branch
to device creation. Retired-backend refusals carry `RetirementVersion = new Version(18, 0, 0)`.
For `RecordingAlreadyOpen`, put per-frame producer work in `AppWindow.Run`'s `onPrepare` callback or
`Scene3D.PrepareFrame` before the frame recording opens. Loads, readbacks and offscreen captures belong outside
the frame when they are not per-frame work.

Copy alignment, whole-source RGBA8 shape and native staging admission use public exceptions in this
package. Each derives from the BCL type previously thrown, so existing catches still work. `Reason`
is required. Messages are developer prose. `ParamName` and `ActualValue` keep their existing values.

| Exception and reason | What it refuses | Identifiers |
|---|---|---|
| `GpuCopyAlignmentException`, `GpuCopyAlignmentRefusal.UnalignedOffset` | A copy or readback offset not divisible by four | `ParamName`, `ActualValue`, `Context`, `Side`, `AlignmentBytes`, optional `PayloadBytes`, `RecoveryOperation` |
| `GpuRgbaReadbackException`, `GpuRgbaReadbackRefusal.SourceShapeMismatch` | A whole-source RGBA8 readback with incompatible format, mip count, sample count or dimensions | `ParamName`, `RequestedWidth`, `RequestedHeight`, `SourceWidth`, `SourceHeight`, `SourceFormat`, `SourceMipLevels`, `SourceSampleCount`, `MipReadbackOperation`, `ResolveOperation` |
| `GpuStagingMapStateException`, `GpuStagingMapRefusal.AlreadyMapped` | A map or mapped read while the resource is mapped | `Backend`, `ExistingMode`, `RequestedMode` |
| `GpuStagingMapStateException`, `GpuStagingMapRefusal.UsedWhileMapped` | A copy, update or submit that uses a staging resource with an open map | `Backend`, `ExistingMode`, `Command` |
| `GpuStagingMapStateException`, `GpuStagingMapRefusal.NotMapped` | An unmap without an open map | `Backend` |
| `GpuStagingMapStateException`, `GpuStagingMapRefusal.CompletionNotSignaled` | A fenced read map before completion | `Command` |
| `GpuStagingMapStateException`, `GpuStagingMapRefusal.MappingMissing` | A Vulkan staging write without mapped backing memory | `Backend` |
| `GpuStagingMapArgumentException`, `GpuStagingMapRefusal.StagingUsageRequired` | A map or read of a resource without the required staging usage | `ParamName` where previously supplied, `Backend`, `ResourceKind`, `RequiredBufferUsage` or `RequiredTextureUsage` |

The native Vulkan candidate enforces the `UsedWhileMapped` guard. Managed backends leave
copy, update and submit ordering against an open map to the caller.

The state exception derives from `InvalidOperationException`, the staging and shape argument exceptions
from `ArgumentException`, and the alignment exception from `ArgumentOutOfRangeException`. A shape's
requested dimensions are signed, preserving a negative request. Backends retain their existing map
state tracking. These members do not introduce double-map detection where a backend did not have it.

Staging framebuffer attachments use `AttachmentNotRenderable` on all native backends. A non-staging
attachment without its required native render view uses `AttachmentViewMissing`. A missing swapchain
attachment handle also uses `AttachmentNotRenderable`. These classifications preserve the existing
validation points and backend admission differences.

A `GpuBufferRange` whose `Buffer` is null carries `ResourceKindMismatch`. A null resource entry
in a set declaration carries `ResourceMissing`.

## Optional compiler and memory diagnostics

`IGpuPipelineDiagnostics.ReadCompilerReport()` and
`IGpuResourceMemoryDiagnostics.ReadMemorySnapshot()` are optional cold interfaces. Query them outside
measured frames. These contracts do not add members to `IGpuPipeline`, `IGpuComputePipeline` or
`IGpuDevice`. The [Vulkan backend](../KhaozEngine.Gpu.Vulkan/README.md#optional-compiler-and-memory-diagnostics)
[D3D11 backend](../KhaozEngine.Gpu.D3D11/README.md#optional-compiler-and-memory-diagnostics) and
[Metal backend](../KhaozEngine.Gpu.Metal/README.md#optional-compiler-and-memory-diagnostics) implement both.
Vulkan and D3D11 compiler capture require an explicitly requested diagnostic device. Metal retains
source identity and cold capability/limit evidence without enabling reflection or capture. Its native
compiler artifact, physical register, spill and occupancy fields remain unavailable with reasons.
The headless C++ Metal candidate exposes construction identities and cold compiler reports for bundled
graphics and compute pipelines. Explicit Metal settings can disable counter metadata independently of
compute pipeline limits.

`GpuDeviceContext.ResolveHeadlessDiagnosticSettings(backend, request)` uses the optional
`IGpuHeadlessDiagnosticProvider` route to freeze backend, adapter, compiler, cache, validation,
recording, frame depth and drain choices. `WithDiagnostics` changes only the observation request.
`WithAdapter` pins the production adapter for replay. Vulkan uses the native device UUID, D3D11 uses
the DXGI adapter LUID and Metal uses its registry ID. Explicit creation and shader compilation do not
re-read these environment choices. Ordinary creation overloads keep their existing defaults.

`CreateHeadlessAttempt(backend, settings)` shares the ordinary process-wide creation and adoption
gate. Success returns a context and no failures. Refusal returns no context and ordered
`GpuDiagnosticFailure` events, including rejected-device cleanup, with their actual exception
references. Only `GpuDiagnosticFailureException` is an ordered transport. An operational
`AggregateException` remains one original exception. `IGpuDeviceDiagnosticConfiguration` exposes
the full effective configuration separately from the request. `IGpuBudgetedPipelineDiagnostics` takes
an immutable count/text request and returns the original request, retained/known/omitted counts,
completion/refusal and actual staged failure events. It never receives renderer JSON or byte budgets.
The renderer uses registered-file verification after bounded replay. Headless proofs do not establish
native correspondence, payload admission or unchanged-deadline/cost acceptance.

`GpuPipelineCompilerReport` uses typed `GpuDiagnosticDigest` identities for source, actual artifact,
pipeline, layout, diagnostic configuration and code generation. Available requires a hash and provenance.
Unsupported/Invalid requires a null hash and cause. Ordered stage identities retain actual byte digests
and permit independent aggregate checks. `IGpuPipelineConstructionDiagnostics.ConstructionIdentity`
is a detached precomputed witness, including after disposal. Live reads after disposal remain Invalid. Each executable retains vendor statistic names, descriptions and typed
Boolean, Int64, UInt64 or Float64 values. `GpuDiagnosticMetric` carries a unit, source, status, reason
and provenance. Unsupported or invalid values are null with a reason. Intermediate-code temporary
slots cannot supply physical register or spill fields. Achieved occupancy requires runtime evidence.
Execution width and maximum threadgroup sizes remain hardware limits. Normalized available fields use
nonnegative integer `registers`, `bytes`, `threads` or `count` values. Achieved occupancy uses a Float64
`ratio` between zero and one.

`GpuResourceMemorySnapshot` keeps logical buffer/texture payload, staging/ring capacity, history,
scratch and peak payload separate from committed backing allocations, residency and budget. Categories
may overlap as documented by their source. Do not sum payload and backing heaps, call unavailable
residency zero, or describe unified memory as dedicated VRAM. LiveResourceCount is current at the observation. PeakLogicalPayloadBytes is the actual backend-maintained peak, not a sampled maximum or lifetime resource count.

## IGpuFencedReadback

An optional device capability, tested with a type check on the device. The three native devices implement it.
`MapForRead(staging, fence)` maps a `Staging` texture for reading when `fence` has signaled and covers the
submission that wrote it, and it never waits on or drains the device. `IGpuDevice.Map(staging, Read)` drains the
whole device on native Metal and Vulkan, which would make a readback ring stall every frame on the work submitted
after the copy. Unmap with `IGpuDevice.Unmap(staging)`.

- **Refusals.** An `InvalidOperationException` when the fence has not signaled, with nothing mapped. An
  `ArgumentException` naming `staging` when the texture is not a staging texture of this device, or naming `fence`
  when the fence belongs to another device.
- **Metal.** The same pointer `Map` returns, with no setup flush and no wait. A staging texture is Shared storage
  on every Mac, so there is no Managed resource to synchronise.
- **Vulkan.** No setup flush and no timeline wait. The invalidate of a non-coherent range stays. Every copy into a
  staging texture ends with a transfer-to-host barrier, because a timeline signal makes device writes available
  to the device only.
- **Direct3D 11.** The existing staging map. `Map(READ)` waits only on work touching that resource, which a
  signaled fence has already completed.

`FencedReadbackTests` drives the refusals and the no-drain rule on the Vulkan device over its fakes.
`FencedReadbackGpuTests` reads a fenced copy back while later work is in flight and asserts no drain was asked
for.

## GpuScaledCopy

A fullscreen linear downscale pass. `new GpuScaledCopy(device)` builds its shaders, layout, sampler and pipeline
once. `Record(commands, source, destination)` records, into an open recording, one triangle that samples
`source` over the whole of `destination`. The frame capture path uses it to shrink a copy of the swapchain image
to capture size before readback.

- **Source.** Any size and any colour format with `Sampled` usage. Sampling returns logical RGBA, so a
  `B8G8R8A8UNorm` source (every shipped swapchain) comes out in RGBA order with no CPU swizzle.
- **Destination.** Exactly one single-sample `R8G8B8A8UNorm` colour attachment with no depth. Anything else is
  refused with an `ArgumentException` naming `destination`. Alpha is written as one.
- **Filter.** Exact at 1:1. When a destination texel covers at most one source texel on both axes, one sample
  at the texel centre returns that texel unchanged, so a same-size copy is byte-exact. A reduction takes four
  bilinear taps a quarter of a destination texel either side of its centre, which is a box filter over a 4x4
  source footprint up to a four to one reduction.
- **Sampler.** The instance's own clamp-addressed `GpuSamplerDescription.Linear`, not the device's
  wrap-addressed `LinearSampler`, so a border tap never reads the opposite edge.
- **Resource set.** One, cached over the last source drawn and replaced when a different source instance is
  passed. A replaced set is never disposed during `Record`, because a draw in the open recording may still use
  it. `Record(commands, source, destination, retire)` hands it to `retire`, which must free it only once the GPU
  has finished every submission that used it. A frame capture tap passes `FrameCaptureContext.Retire`. With no
  `retire` it stays alive until `Dispose`.

The pass is the `scaledCopy` program of this package's shader bundle ([docs/SHADERS.md](../docs/SHADERS.md)),
created once through `CreateShaders`. Its vertex stage is Render3D's fullscreen triangle ported to Slang, since
this package does not reference Render3D. Every fullscreen pass over it renders vertically flipped on every backend, and the post chain undoes
that with a parity flip in its final blit. No blit follows this pass, so the fragment flips V itself.
`GpuScaledCopyGpuTests` pins the orientation and channel order with a four quadrant source.

## GpuReadbackRing

A ring of fenced staging slots for reading downscaled frames back without stalling a frame.
`new GpuReadbackRing(device, width, height, slotCount = 3)` creates one `R8G8B8A8UNorm` `Staging` texture and one
fence per slot.

- **Requirement.** The device must report `GpuCapabilities.SupportsCompletionFences` and implement
  `IGpuFencedReadback`. Anything else is refused with a `NotSupportedException` at construction.
- **Record.** `TryRecordCopy(commands, source, tag, out fence)` records, into an open recording, a whole copy of
  `source` into the next free slot. Hand `fence` to `Submit(commands, fence)`. With every slot in flight it
  returns false and records nothing, so the caller drops that tick. The source must be single-mip, single-sample
  `R8G8B8A8UNorm` at exactly the ring's size, the same rule `GpuReadback.ToRgba` enforces, or it is refused with an
  `ArgumentException`.
- **Read.** `TryReadCompleted(destination, out tag)` reads the oldest slot once its fence has signaled, through
  `IGpuFencedReadback.MapForRead`, never through the draining `IGpuDevice.Map`. It de-strides into packed RGBA
  rows, top row first, unmaps, resets the fence and frees the slot. It never waits. A later slot is never read
  ahead of an earlier one. Call it only while nothing is recording.
- **Dispose.** Frees every slot without draining. Retire the ring once `PendingCount` reaches zero, or after the
  device drains at teardown.

`GpuReadbackRingTests` drives the slot rules on a fake device. `GpuReadbackRingGpuTests` reads a copy back
exactly and cycles three slots through six frames with no device drain.

## IGpuSwapchainCapture

An optional device capability, tested with a type check on the device. The three native devices implement it.
Fakes and headless devices need not. The frame capture path uses it to copy the image a frame rendered before it
is presented.

- **Request.** `SwapchainCopySourceRequested` asks for copy-source usage on the swapchain colour images. It is
  applied at the next present boundary, so the first frame after a change may still be uncopyable. The window sets
  it only while a capture tap is registered.
- **Supported.** `SwapchainCopySupported` is true when this device can ever produce a copyable swapchain image
  for its surface. Direct3D 11 and Metal always answer true. Vulkan answers true only when the surface's
  `supportedUsageFlags` include `TRANSFER_SRC`, read again on every swapchain recreation, and false on a headless
  device. False means `SwapchainCopyable` never becomes true, so a caller must not wait for a copyable frame.
- **Copyable.** `SwapchainCopyable` is true when the image the current frame renders into can be copied out. It
  can be false for a transient frame on a supported device, such as the first after a request, a minimised window
  or a recreation.
- **Copy.** `CopySwapchainColor(commands, destination)` records, into an open recording, a whole copy of the
  current swapchain colour image into `destination`. The destination must have the size of `SwapchainFramebuffer`,
  the swapchain's colour format, one mip and one sample, or `GpuSwapchainCopyArgumentException` carries
  `DestinationShapeMismatch` and both shapes. `commands` must have bound `SwapchainFramebuffer` in its current recording, which makes it the frame's
  own list. Only that list is ordered after the image's acquire and holds what the frame drew. A list that never
  bound it is refused with `GpuSwapchainCopyStateException` and `SwapchainNotBound` on every backend.
  The native Vulkan candidate also gives this refusal when the list bound an earlier acquired image.
  An uncopyable swapchain carries `SwapchainNotCopyable` on the same type. Nothing is recorded on any refusal.
- **Direct3D 11.** The request is stored and changes nothing, because a `RenderTargetOutput` back buffer is
  already a `CopyResource` source. The image is copyable whenever the swapchain's attachments are live.

`SwapchainCopyCheck` holds the destination rule and the bound-this-recording refusal for all three backends. `SwapchainCopyCheckTests` drives it, and
`D3D11SwapchainCaptureTests` drives the Direct3D 11 half over a fake swapchain surface.

## Attachment lifetime and early submission

`SetFramebufferWithStoreActions` takes per-colour, depth and stencil intent through
`GpuAttachmentStoreActions`. Store is the default. Discard is valid only when the pass owner proves no later
read, including a reopened pass, capture or readback. Metal and Vulkan map it directly. Other implementations
may retain the data. Native Metal may commit an offscreen prefix during drawable resolution, making that
prefix's CPU-visible access ranges immutable through final frame completion. See
[frame submission](../docs/METAL-FRAME-SUBMISSION.md) for the structured refusal and mapping contract.

Recording-state refusals derive from `InvalidOperationException`. Timestamp state, argument, range and
unsupported subtypes derive from `InvalidOperationException`, `ArgumentException`,
`ArgumentOutOfRangeException` and `NotSupportedException` respectively. Plain count and index bounds
remain BCL checks. Timestamp pools and completion fences use `GpuResourceOwnershipArgumentException` with
`GpuResourceOwnershipRefusal.ForeignBackend` for another backend or `DifferentDevice` for another
device/timeline. They preserve `ParamName` and carry `ExpectedBackend`, `ActualType`, `ExpectedType`,
`ResourceKind` and `Context`.

A resource of the declared logical kind from another backend uses `GpuResourceOwnershipRefusal.ForeignBackend`
in resource-set admission. A genuinely different logical kind keeps `GpuResourceSetRefusal.ResourceKindMismatch`.
The ownership carrier records `ElementName`, `ResourceIndex`, `ResourceKind`, `ExpectedBackend`, `ActualType`
and `ExpectedType` where the guard has them. An absent D3D11 register view uses `MissingResource` and
`RegisterLetter`, with the original parameter and resource types.
