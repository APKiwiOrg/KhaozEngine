# Cross-platform desktop GPU

KhaozEngine's custom stack (Render2D / Render3D) runs on the engine's own graphics backends. Each desktop OS
gets one, and the GPU golden-snapshot net verifies rendering on each one through a CI matrix. The
Veldrid incumbent was removed in 18.0.0. The engine builds Slang shaders into bundles embedded in the
owning assemblies. Vulkan consumes bundled SPIR-V and Metal compiles bundled MSL. [Shader programs and loading](SHADERS.md) describes the shared contract.

## Equipment coverage verification boundary

[Equipment coverage](EQUIPMENT-COVERAGE.md#verification-boundaries) separates headless/table evidence
from native acceptance. The free tooling suite `coverage` builds the outside-solution verifier and
process tests with `KE_GPU_TESTS=0`, a nonempty executed inventory and zero skips. It supplies no native
correctness or cost result.

Native carry/publication checks require separately approved Metal and Vulkan units.
The Vulkan unit also requires synchronization validation of the cross-frame read of the previous output
slot. That read remains open because hazard tracking resets at Begin. Headless scheduling tests do not
prove it. G1 and G3 to G5 have accepted evidence, recorded in
[equipment coverage](EQUIPMENT-COVERAGE.md#verification-boundaries). A change to carry, publication,
coverage vertex or precise shader code needs them again at its own SHA.
Software output or hazard checks do not prove hardware speed.

The Diagnostic body-size cost fact additionally requires the exact
`KE_COVERAGE_COST_UNIT=Real_body_size_carry_and_scene_overhead_for_1_and_32_actors` opt-in. The optional
hosted benchmark input `coverage-cost-unit` forwards that value. Missing or different values skip before
hardware probing, and default shard selection excludes the fact. Each hardware cost invocation needs
its own approval and frozen workload, as described in
[performance evidence](RENDERER-PERFORMANCE.md#equipment-coverage-cost-evidence).

## Platform → backend (desktop scope)

| OS      | Backend the OS probe picks            | `GpuBackendKind`   | golden file suffix       | retired member (18.0.0)                            | software rasterizer (CI) |
| ------- | ------------------------------------- | ------------------ | ------------------------ | -------------------------------------------------- | ------------------------ |
| macOS   | Metal (`KhaozEngine.Gpu.Metal`)       | `MetalNative`      | `.metal-native.txt`      | `Metal`, named by `KE_GRAPHICS_BACKEND=metal`      | none, a real Apple GPU   |
| Windows | Vulkan (`KhaozEngine.Gpu.Vulkan`)     | `VulkanNative`     | `.vulkan-native.txt`     | `Vulkan`, named by `KE_GRAPHICS_BACKEND=vulkan`    | Mesa lavapipe            |
| Linux   | Vulkan (`KhaozEngine.Gpu.Vulkan`)     | `VulkanNative`     | `.vulkan-native.txt`     | `Vulkan`, named by `KE_GRAPHICS_BACKEND=vulkan`    | Mesa lavapipe            |

Both backends are C++ in the `khaoz_native` library of `KhaozEngine.Native`, which ships for `win-x64`,
`linux-x64`, `linux-arm64` and `osx-arm64`. On `osx-x64`, `win-arm64` and musl, creation refuses with
`NativeLibraryUnavailable`. The [native package README](../native/README.md#gpu-domain) describes the library.
The managed Vulkan and Objective-C Metal providers stay in the packages as controls for the comparison suites.

Direct3D 11 was removed in 25.0.0. A stored Direct3D 11 choice or `KE_GRAPHICS_BACKEND=d3d11-native` starts the
platform default with a warning, and naming a Direct3D 11 kind in code throws `GpuBackendRetiredException`. The
way back is an engine version before 25.0.0 in the pin of the game.

**Windows needs a graphics driver with Vulkan 1.3**, timeline semaphores, synchronization2 and dynamic
rendering. Windows has no software Vulkan driver, so a PC without a driver from the maker of its GPU does not
start. The refusal reaches the game with a [reason to act on](../KhaozEngine.Gpu.Vulkan/README.md#refusals), and
its text names what helps.

Veldrid backends were retired in `18.0.0` after the OS probe switched to the engine's backends in `17.40.0`.
Their four `GpuBackendKind` values (`Metal`, `Vulkan`, `Direct3D11`, `OpenGL`) and `Direct3D11Native` remain in the
append-only enum for saved preferences. An old environment token selects the corresponding current backend and warns.
A stored preference reports `FallbackAfterFailure` so the game clears it. See "Retired backend members" below.

**The native backends are not opt-in.** They ship in the `Game2D` and `Game3D`
umbrellas, both of them whatever the build machine is, because `KhaozEngine.Gpu` builds no device of
its own any more: an umbrella carrying `Gpu` without a backend would carry a stack that cannot create a device.
A foreign backend is inert (platform-guarded, its interop behind `NoInlining` bodies the JIT never compiles off
its platform), and only the running platform's is REGISTERED.

**Each backend has OWNED its own golden family since `17.41.0`**: it was a guest in the incumbent's family
until then, which made its CI leg a verification of the incumbent's committed references on the incumbent's own
rasterizer, and row 2 of the Veldrid removal
([#683](https://github.com/APKiwiOrg/KhaozEngine/issues/683)) promoted them ahead of the delete. The
families were seeded as byte-identical COPIES of the incumbent ones rather than baked, so the guest-era
agreement between two implementations survives as committed bytes. The macOS row is the one whose rasterizer
column reads "none": those are the only families baked on real hardware, and the only legs in this matrix where
a golden disagreement is about a GPU rather than about a software rasterizer.

Backend selection is centralized in `KhaozEngine.Gpu.GpuBackendSelector`:

- `Select()` reads the `KE_GRAPHICS_BACKEND` env override (`metal-native` / `vulkan-native`,
  case-insensitive, with `mtl-native` and `vk-native` as aliases), otherwise probes the OS
  (macOS → `MetalNative`, Windows, Linux and others → `VulkanNative`). The retired tokens
  (`metal` / `vulkan` / `d3d11` / `direct3d11` / `d3d11-native` / `direct3d11-native` / `gl` / `opengl`) still PARSE,
  and run a live backend.
  There is exactly ONE default per platform
  since `18.0.0`, which is what makes the fallback guard in `GpuDeviceContext` a complete statement: the second
  map that used to sit beside the probe, `GpuBackendSelector.IncumbentFor(os)`, was deleted with the backend it
  named, so a failed creation, a stored preference for a retired member and an unrecognized override all land
  on `ProbeOS`.
- `Resolve()` (17.21.0) answers the same question but also reports WHERE the answer came from, as a
  `GpuBackendSelection` carrying `Source` (`OsProbe` / `EnvironmentOverride` / `UnrecognizedOverride` /
  `UserPreference` / `FallbackAfterFailure`) and the raw override value. `GpuDeviceContext` logs it once per device, and WARNs on an unrecognized override naming
  the bad value and the backend it fell back to. Check that line before concluding a backend comparison: a
  typo'd override silently uses the OS default and otherwise looks exactly like a successful run.
- A stored USER PREFERENCE (17.23.0) sits between the two, so the full precedence is `KE_GRAPHICS_BACKEND` >
  preference > OS probe. The env override stays on top deliberately: a developer must be able to force a backend
  for a repro regardless of what the player picked. The preference is passed in as a `GpuBackendKind?`
  (`GameAppOptions.GraphicsBackendPreference`), never read from disk by the engine, and `Source` reports
  `UserPreference` when it decided. With no preference the chain behaves exactly as it did before.
- `CreateHeadless` builds the matching offscreen device through the platform's registered provider. No window,
  so the golden tests need no SDL2. It takes no preference, and it falls back to the platform default when a
  provider-backed default fails (see below).

## Retired backend members

`Metal`, `Vulkan`, `Direct3D11` and `OpenGL` were retired in 18.0.0 and `Direct3D11Native` in 25.0.0.
`GpuBackendSelector.IsRetired` is the predicate, `NativeReplacementFor(kind, os)` is the map (`Metal` →
`MetalNative`, `Vulkan` → `VulkanNative`, and both Direct3D 11 kinds and `OpenGL` → the platform default, because
the engine has no implementation of those APIs).

Three paths reach a retired member and each answers differently, on purpose:

- **`KE_GRAPHICS_BACKEND=metal`** (or any other retired token) runs the
  successor and WARNs, recording the retired member on `RequestedBackend`. Refusing the boot would turn every
  soak script, CI leg and shell alias in the fleet that still names one into a crash, for a variable whose
  whole purpose is to get a run going.
- **A stored `UserPreference`** for a retired member self-heals to its successor, the same
  `NativeReplacementFor` map the token takes, and reports `FallbackAfterFailure` with the retired member on
  `RequestedBackend`. That is the signal a consuming game already acts on, and acting on it clears the setting,
  which is the only thing that gets the player off a dead choice permanently. It is rejected AHEAD of
  `GpuBackendProviders.Require`, because `Require` throws by contract and a saved settings file must never be
  able to make the engine throw at boot. Where the replacement has no package on this OS (a stored
  `Vulkan` on a Mac), creation falls back to the platform default and warns rather than throwing.
- **Naming one in code**, through `GpuDeviceContext.CreateForWindow` / `CreateHeadless` with an explicit
  selection, throws `GpuBackendRetiredException`, naming the retirement and the native to use. A caller that
  named one in source is a caller that has to be edited. `GpuBackendProviders.Require` throws the same
  exception for the same reason, so a consumer reaching the registry directly is told about the retirement
  rather than about a package that no longer exists.

`GpuBackendSelector.SupportedBackends()` never offers a retired member, so a settings dropdown built from it
cannot hand a player a new dead preference. `IsBackendSupported` answers false for each of them.

### When the chosen backend cannot start (17.23.0)

Letting a player pick a backend means letting them pick one their machine cannot run, and the setting that
caused it lives inside the client that then will not start. Two mechanisms, and both are needed:

- **`GpuBackendSelector.IsBackendSupported` / `SupportedBackends()`** are a FUNCTIONAL probe, not a guess: the
  question is routed to the backend's own registered provider. The C++ Vulkan and Metal backends open a whole
  device to answer, so ask before the frame loop starts. A game's settings UI must
  offer only what `SupportedBackends()` returns. A result is cached against the provider that produced it, so it
  lasts the process lifetime and is re-probed when a different provider instance is registered for that
  backend. No RETIRED member
  is ever reported supported, `OpenGL` included, so a dropdown built from this list cannot hand a player a new
  dead preference.
- **Creation fallback.** A probe pass is necessary but not sufficient: a broken or partial driver can report
  support and still fail at device creation. So `GpuDeviceContext.CreateForWindow` also catches a failed
  creation and falls back to the platform's own default (`GpuBackendSelector.ProbeOS`), WARNing with the
  requested backend, the failure, and what it fell back to. The retry reuses the same `GpuWindowHandle` (a
  readonly struct of native pointers, no device state), so no second window is created. There is exactly one
  default per platform since `18.0.0`, so "nothing to fall back TO when the request already IS the default" is
  a complete statement rather than a first approximation. It is one of two cases the fallback skips. The other
  is a backend pinned in `KE_GRAPHICS_BACKEND`: since #719 a pinned request is not probed and its creation
  failure propagates, so a soak session measures the backend it named or does not start.
- **A STORED PREFERENCE with no registered provider** takes that same fallback, and it is the only provenance
  that may. A settings file outlives the build that wrote it and the machine it was written on (a profile synced
  across machines, or a game that dropped its explicit registrations after the player had picked a backend), and
  refusing the boot leaves the setting that caused it unreachable from inside the game.
  `GpuBackendSelection.CameFromStoredPreference` draws that line and covers a preference already redirected off
  a retired member. A DEFAULT with no provider throws `GpuBackendProviderMissingException`, and so does a
  backend pinned in `KE_GRAPHICS_BACKEND`, which is the half that stops a soak session measuring one backend and
  filing the number under another. An ordinary windowed game meets none of it: `AppWindow` calls
  `GpuBackends.RegisterResolvedIfUnregistered(preference)` at boot, registering both the kind that is about to
  be asked for and this platform's own as the fallback target, and `Render2DSnapshot` / `Render3DSnapshot` do
  the same for a headless host.
- **`CreateHeadless()` falls back as well since 17.40.0**, in both of the ways a request can fail: the
  unregistered provider above, and a REGISTERED provider that refuses this machine. A pinned backend propagates
  everything on that path too, which is what keeps each of the legs below capturing goldens under the name
  it pinned.

The fallback is REPORTED, never repaired: `Source` becomes `FallbackAfterFailure`, `Backend` is what actually
runs, and `RequestedBackend` is what failed. **A game storing a backend preference must clear it on seeing that
source**, or the player retries the same broken choice every launch. The engine cannot, since writing a setting
is file IO and `KhaozEngine.Gpu` does none. `GpuBackendSource.DefaultProviderMissing` (ordinal 5), which
17.40.0 appended for a DEFAULT that fell back to the incumbent, is RETIRED at 18.0.0 with NO PRODUCER: there is
no incumbent to create instead, so that case throws. The member keeps its number because the enum is
append-only and a 17.40.0 capture that recorded a 5 still has to read back as what it meant. And when the
fallback fails too there is no device at all. `GpuNoUsableBackendException.Reason` distinguishes
`GpuNoUsableBackendRefusal.RequestedCreationFailed`, `RequestedMachineUnsupported` and
`RequestedProviderNotRegistered`. `RequestedBackend`, `FallbackBackend`, `RequestedFailure`, `InnerException`
and `FallbackFailure` preserve both attempts.

A RETIRED member never reaches any of this. It is answered before the provider registry: as an env token by
the redirect, as a stored preference by the self-heal, and in code by `GpuBackendRetiredException`.

`GPU adapter: <name>` is logged under the backend line on every backend, and is reachable as
`GpuDeviceContext.AdapterDescription` / `AppWindow.AdapterDescription`. On Windows the engine also scans the
process's loaded modules against a list of known overlay and capture injectors (`GpuInjectedModules`, on
`GpuDeviceContext.InjectedModules` / `AppWindow.InjectedModules`) and WARNs on any match, because that software
hooks the graphics API and causes stutter, corrupted frames, and driver crashes that read as engine bugs. A null
result means the scan never ran and is deliberately distinct from an empty one, which means it ran and found
nothing.

## Backend-aware goldens

`GoldenCompare.GoldenPath(name)` resolves `KhaozEngine.Render.Tests/Gpu/goldens/<name>.<backend>.txt` where
`<backend>` = `GoldenCompare.GoldenBackendToken(GpuBackendSelector.Select())`. Each rendering API has its own
reference grid because a software rasterizer (lavapipe) does not match Apple Metal pixel-for-pixel.
Per-backend goldens absorb that while still catching region-scale regressions: a pass that stops drawing, a wrong
sampler address mode or texture slot, a broken shader (coarse 32×18 grid, per-channel tolerance of 0.01, see
"Tolerance and rebakes" below). They do not see sparse, thin or low-contrast detail or intermediate targets, as
measured in section 3 of [GOLDEN-TEST-AUDIT-2026-09-23.md](design/GOLDEN-TEST-AUDIT-2026-09-23.md).

The textured mesh golden also has a companion that checks bundled shader routing on the same scene
and uses the same backend and reference grid. [Factory request observation](SHADERS.md#factory-request-observation)

**TWO FAMILIES.** There is one family per live backend, named after it and spelled the way
`KE_GRAPHICS_BACKEND` accepts it, hyphen included: `metal-native` and `vulkan-native`. The token is a mapping
rather than the enum name. A RETIRED member has no family, and cannot acquire one, because it resolves to a live
backend before any golden path is built.

**A family is a reference only its own producer has agreed with**, so its value is regression detection rather
than correctness evidence.

`KE_UPDATE_GOLDENS` still REFUSES to write when the running backend does not OWN its family, unless
`KE_GOLDEN_FAMILY_OVERRIDE=1` says the shared family is being moved on purpose. **No live backend trips that
refusal today**, because no backend is a guest any more. What it guards is the RULE, for the next append that
decides to share rather than own: that decision was taken three times in a row and the whole failure mode is
that a shared bake is undetectable after the fact, since the file it writes is exactly the file it would then
have compared against.

**The two Metal paths that used to move together are one path now.** They were held to the same grids until
`17.41.0`, so a behavioural change to either was a change to the other's reference, and then to two families
holding identical bytes. `17.39.0` is the worked example from that era: `GpuRasterizerState.DepthClipEnabled`
was read by the other APIs and by neither Metal path, both of which derived the clip mode from the
depth test instead ([#598](https://github.com/APKiwiOrg/KhaozEngine/issues/598)), and the repair shipped as the
vendored Veldrid fork's `4.9.104` plus the matching `KhaozEngine.Gpu.Metal` change in one release. Fixing only
the native one would have reddened the native leg against grids the incumbent baked.
`DepthClipModeGpuTests` is the row that holds the contract, and it is backend-agnostic on purpose so every leg
asserts it rather than one.

The Metal goldens (`scene2d.metal-native.txt`, `scene3d.metal-native.txt`, baked on a real Apple GPU) and the
Vulkan goldens (`scene2d.vulkan-native.txt`, `scene3d.vulkan-native.txt`, baked on lavapipe) are committed and
verified on every macOS, Linux and Windows run.

The 2D golden loads a libre font bundled in the test project (`KhaozEngine.Render.Tests/Assets/Roboto-Regular.ttf`,
Apache-2.0) rather than an OS system-font path, so its glyph input is identical on every runner.

`KhaozEngine.Render.Tests/Gpu/goldens/*.txt` is meant to be pinned `text eol=lf` in `.gitattributes`, though the
pin still names the pre-split `KhaozEngine.Tests/Gpu/goldens/*.txt` path today, tracked as
[#213](https://github.com/APKiwiOrg/KhaozEngine/issues/213). The goldens are machine-generated
LF text, and a Windows checkout with `autocrlf` on would otherwise convert them to CRLF, breaking the byte-identity
contract between the committed file and `GoldenGrid.Serialize`'s LF output. This exact failure shipped and was
fixed in 10.18.1 (Metal and Vulkan legs and every actual golden compare were green, only the endings differed).

### Tolerance and rebakes

The engine's committed-grid compare fails on any cell channel that moves by more than
`GoldenCompare.Tolerance`, 0.01. It does not inherit `GoldenGrid.DefaultTolerance` (0.06), which stays the
consumer default games golden-test their own scenes with. The value is measured in
[GOLDEN-TEST-AUDIT-2026-09-23.md](design/GOLDEN-TEST-AUDIT-2026-09-23.md) sections 2 and 6. Same-backend
captures are bit-identical from run to run on every leg, real Metal matches the hosted Metal leg pixel for
pixel, and every committed grid reproduced within 0.0005 at the audit. At 0.06 six measured feature deletions
still passed (the starfield, the debug ring, the edge outline, bloom, MSAA and the cascade blend band). At 0.01
five of the six fail.

The current legs carry no driver noise for a tolerance to absorb, so a grid that moves is a code, toolchain,
driver or runner-image change. **A toolchain, driver or runner-image change that moves a grid is rebaked through
a controlled same-GPU comparison and attributed, never waved through as noise.** The comparison captures the
scenes before and after the change on the same GPU with the same filter, and only the grids it shows moving may
be replaced. [OLDEST-BACKLOG-RENDER-VALIDATION-2026-09-19.md](design/OLDEST-BACKLOG-RENDER-VALIDATION-2026-09-19.md)
is the worked example. The rebake commit or its issue names the cause and lists each moved scene with its
worst-cell delta. A move nobody can attribute is a regression until shown otherwise. Every compare also appends
its worst cell to `golden-deltas.<backend>.txt` (see "Failure-evidence PNGs" below), which is where the
before and after numbers come from on a CI leg.

Rows that compare two grids they rendered themselves in one session, such as `FarFromOriginGoldenTests`, are
not held to that value. They compare two code paths that legitimately differ by edge noise, and use
`GoldenCompare.InSessionTolerance` (0.06), the value they were calibrated against.

## Paid hosted renderer performance mode

The [renderer performance reference](RENDERER-PERFORMANCE.md) owns offline decoding, statistics,
compatibility, reference gaps and compact summaries. Native admission and execution remain here.

Ordinary filtered benches set `KE_RENDERER=managed`, and the renderer performance workload names the managed
renderer in code, so a change of the engine default does not change what either measures. An ordinary bench
writes the value it set as the first line of `bench-output.log`.

`gpu-hosted-bench.yml` has a separate renderer mode. Ordinary filtered benches and the existing
coverage mode retain their jobs, device checks and artifact layout. Renderer mode accepts only
`renderer-perf-unit`, `renderer-perf-manifest-sha256` and `renderer-perf-workload-sha`, with one named
leg and the default filter. It refuses combined coverage inputs, `all`, free-form filters, mutable
refs and attempts after one. This mode uses GitHub's hosted runners exclusively.

The dispatch-only workflow uses GitHub's T4 larger runners, `gpu-t4-linux` for Linux Vulkan and
`gpu-t4-windows` for Windows Vulkan. The organization runner group `gpu-bench` admits this
workflow on main only. A machine.dev on-demand T4 offers the same GPU at about a third of the Linux rate.
Its g4dn.xlarge has 16 GB of RAM, and before [#1912](https://github.com/APKiwiOrg/KhaozEngine/issues/1912) a v1
full unit's test process grew to about 14.6 GB, so the kernel killed both Linux full attempts there (runs
46086499101 and 46092538748). With that fix a full unit peaks at about 2.5 GB of private memory (rehearsal
46124886218). The Linux leg stays on GitHub until it moves back
([#1907](https://github.com/APKiwiOrg/KhaozEngine/issues/1907)). A paid unit on machine.dev stays on-demand,
because machine.dev does not resume or rerun a job whose spot instance is reclaimed, so a reclaim would consume
the unit's single approved attempt ([machine.dev spot guide](https://machine.dev/docs/guides/spot/)). StarSling's consumer-GPU runners are
not an option, because its GPU beta admits only accounts with more than 300,000 runner minutes
([#1557](https://github.com/APKiwiOrg/KhaozEngine/issues/1557)). Software rehearsals and free admission use
standard GitHub-hosted runners.

An owner-approved manifest uses `khaozengine.renderer-perf-unit/1`. Authorization commit B has
exactly one parent, measured workload A, and adds only
`tools/Renderer.Perf.Tests/authorized/<unit>.json`. Pass B's full immutable SHA as `ref` and hash
the exact UTF-8 manifest bytes. Hosted CPU admission runs from a separate checkout of the workflow's
own SHA, treating the requested checkout only as manifest and git data. Its trusted fixed hosted
runner allowlist selects one job with the validated preset cap before allocating a GPU runner.
Partial renderer inputs also refuse ordinary and coverage allocation. Those modes otherwise retain
their existing selection and execution. The renderer job uses the same trusted revision for repeated
authorization and final evidence checks, applies the per-leg paid caps and cleanup-aware billing
model in the [renderer reference](RENDERER-PERFORMANCE.md#evidence-and-authorization), and retains
the existing pinned PowerShell bootstrap, GRID setup, NVIDIA adapter selection and NVIDIA-only Linux Vulkan ICD safeguards.

The paid presets are `pilot`, `full` and `water-optics-v2`. The v2 campaign uses the full T4 runner
caps: `gpu-t4-linux` for `linux-vulkan` with 35 job minutes, or `gpu-t4-windows` for
`windows-vulkan` with 50. Both require the 1,095 MHz clock and emit the `performance` execution class.
Before any paid runner is allocated, the trusted `legs` job
reads manifests with exact property names, no duplicate fields or null array entries, and exact integer
or decimal numbers. A field table verified against the managed record constructors checks every
object's complete field set, value kinds and nullability, including record arrays and the string-valued
runtime environment map. Unknown names, case variants beside exact names, missing fields and wrong
types refuse before routing. The free job keeps these PowerShell checks as its outer guard, builds
`tools/Renderer.Perf.Verify` in `renderer-perf-trusted` at `github.workflow_sha`, then runs its `admit`
command on the requested checkout and the selector's authorization directory. It reads the exact
manifest bytes and repeats managed parsing, schedule and recipe identity format checks, runtime policy,
batch and enum checks, paid or rehearsal deadlines and budgets, byte-hash and independent authorization
checks. Empty schedules, malformed hashes, Debug runtime policy, invalid pacing, enum values, paid unit
or steady frame limits and a UTF-8 byte order mark all refuse before the separate matrix step.
That step requires successful admission, so no paid runner is allocated on a refusal. The subsequent
free `renderer-tooling-validation` job runs the complete outside-solution tooling suite at both immutable
requested and trusted SHAs, deduplicating equal refs, on `ubuntu-26.04`, `windows-latest` and `macos-26`.
It also requires the one FFT bound correctness fact to pass without a skip on lavapipe and Metal. The Windows row
stays headless.
`renderer-bench` needs both free jobs to succeed before its matrix can allocate. A failed, skipped or
cancelled tooling gate blocks it, and the first-attempt condition still refuses reruns. The generic
`bench` job keeps only its existing `legs` prerequisite. This free validation is separate from the
[authorized entrypoint](../tools/Renderer.Perf.Tests/authorized/README.md) and never executes that fact.
Observed runtime and native identity, source-root ownership and live recipe construction still run on
the selected runner, as described in the [renderer reference](RENDERER-PERFORMANCE.md#evidence-and-authorization).
Every paid manifest's
`approval.campaignMaximumUsd` must cover `budget.maximumCostUsd` without exceeding its campaign
envelope. The [renderer reference](RENDERER-PERFORMANCE.md#water-optics-campaign)
owns the v2 USD 7.382 maximum and exact schedules. The v1 `pilot` and `full` maximum stays USD 22.

After the GPU and driver steps, paid renderer jobs invoke the trusted graphics-clock setup before
building or measuring. Linux enables persistence and uses `sudo nvidia-smi`. Windows uses the elevated
runner shell after GRID installation. Setup retains the full command output, the driver-returned
minimum and maximum lock range, a fresh current-clock readback and a clock/performance/power dump.
A failed command, unsupported lock, changed range or malformed readback writes typed
`GpuClockNotLocked` evidence and stops before measurement. The pre-build current clock is retained
without asserting a held measurement clock while no workload is active. The renderer clock policy
checks every retained observation during conditioning, scene blocks and controls. An always-run cleanup resets GPU clocks
before artifact upload, retaining reset output even after setup or measurement failure. Software
rehearsals skip both steps. The [renderer clock policy](RENDERER-PERFORMANCE.md#drift-perturbation-and-validity)
owns the selected clock, telemetry admission and rationale. The existing preset job caps still apply.

The outside-solution `tools/Renderer.Perf.Tests` project exposes one fixed fact,
`Renderer.Perf.Tests.RendererPerfTests.Measure_authorized_unit`, category `RendererPerformance`.
The workflow explicitly passes `KE_RENDERER_PERF_UNIT` and `KE_RENDERER_PERF_REPORTS`. The entrypoint
requires an absolute `GITHUB_WORKSPACE` matching the Git top level. Manifest reads and authorization
Git commands use that checkout regardless of the VSTest host's working directory. Source-file recipe
paths must belong to the same checkout before startup. It never changes process working directory or
searches another checkout for missing inputs. Manifest,
runtime, recipe, shader source and current control hashes are validated before native creation.
Shader identity hashes fully composed literal and generated readonly shader strings, including motion,
temporal and water variants, generated visibility exports, backend-selected checked and certified temporal
programs, plus the frozen outdoors recipe's specialized FFT kernels and controls.
The deterministic name-ordered hashes are retained in `shader-sources.json`.
Cold inspection checks the selected native vendor `0x10de`, device `0x1eb8`, software-adapter flag,
driver, recording mode and timestamp capability. Vulkan reads the selected device's timestamp limits
and pipeline-cache identity. A disabled or unavailable cache identity refuses admission.
Layouts are frozen on inert headless devices, with no extra native discovery frames.
Cold ocean setup records, submits and drains its prepared compute work before warm-up, without
advancing a scene frame or changing the producer's unrecorded-preparation invalidation rule.
Production point-shadow callbacks report unavailable transient rows as skipped subtrees before
point-shadow finish, preserving the frozen order without a fabricated GPU interval.

Cold preparation renders no scene priming frame. The first counted conditioning frame is scene
frame 1 at driver index 0 and may report active temporal `FirstFrame` history. Later conditioning
frames require valid history. Fresh measured blocks render their counted negative warm-up indices
before index 0. Temporal recipes still require valid history on every measured frame.

Every conditioning, warm-up and measured frame requires zero logical `WaitForIdleCalls`, exactly one
logical production submission and no device loss. Conditioning and negative warm-up indices permit
cold resource creation, retained in raw counters. Measured frames require zero logical resource creations.
Construction capture retains conditioning creations as `Cold` with their nonnegative counted frame
indices. Only the conditioning operation permits these indexed cold occurrences. Setup outside a
frame has no index, negative indices are `Warmup`, and measured pipeline creation still refuses.
Shadow and MRT replacement uses deferred completion retirement. The scene shares the host frame's
completion fence, without an extra retirement submission or hidden rendered priming frame. The batch
completion drain and validation readback stay outside frame brackets. Headless proofs do not establish
native acceptance or authorize another pilot.

The existing driver owns every conditioned, warm and measured frame, three-frame completion,
readback, drift check and publication deadline. Publication elapsed time and estimated cost include
work-model generation, sidecar serialization and hashing inside the publication clock interval.
For failed measurements, returned and retained accounting also includes the initial partial JSON
and Markdown write. Publication keeps the absolute deadline and the two-stage final accounting stamp.
Host telemetry uses `nvidia-smi` outside frame
brackets at a fixed interval of 64 session-info boundaries. Unsupported fields retain their reasons.
Runtime identity retains the effective `KE_`, `DOTNET_`, `COMPlus_` and `VK_` environment, excluding
the per-run `KE_RENDERER_PERF_` paths and tokens. These values and the exact .NET runtime version
must match the approved manifest. On Linux and Windows x64, the renderer job installs only the exact SDK
`10.0.402` archive into a fresh `$RUNNER_TEMP/renderer-dotnet` directory. It verifies the archive against
the pinned SHA-512 from Microsoft's [release metadata](https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json),
which pairs that SDK with runtime `10.0.13`. The directory is prepended to `PATH`. `DOTNET_ROOT` and
`DOTNET_ROOT_X64` point there, and `DOTNET_HOST_PATH` names its muxer. Both Release builds, the measured
testhost and final trusted verification use this isolated installation. The matching
[SDK resolver](https://github.com/dotnet/runtime/blob/v10.0.13/src/native/corehost/fxr/sdk_resolver.cpp#L109-L142)
searches only that root without custom `global.json` paths. For .NET 7 and later,
[framework lookup](https://learn.microsoft.com/en-us/dotnet/core/compatibility/deployment/7.0/multilevel-lookup)
also uses one installation. The explicit [architecture root](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-environment-variables#dotnet_root-dotnet_rootx86-dotnet_root_x86-dotnet_root_x64)
keeps Windows apphosts on the same runtime. Before building, an unconditional check requires
`dotnet --version` to equal `10.0.402` and `dotnet --list-runtimes` to list exactly one
`Microsoft.NETCore.App`, version `10.0.13`. Exact runtime admission still applies. Its measured step inherits
`DOTNET_CLI_TELEMETRY_OPTOUT=1`. The SDK's
[telemetry opt-out](https://github.com/dotnet/sdk/blob/v10.0.402/src/Cli/dotnet/Telemetry/Telemetry.cs#L47-L56)
returns before creating a session ID, so its
[MSBuild forwarding](https://github.com/dotnet/sdk/blob/v10.0.402/src/Cli/dotnet/Commands/MSBuild/MSBuildForwardingApp.cs#L78-L80)
passes no per-invocation `DOTNET_CLI_TELEMETRY_SESSIONID` token. The opt-out itself and deterministic
host and root entries belong in the approved map. VSTest preserves the supplied
[`DOTNET_ROOT_<ARCH>`](https://github.com/dotnet/dotnet/blob/3073618cc1ab03586872e1cf3035afd377d66df6/src/vstest/src/Microsoft.TestPlatform.TestHostProvider/Hosting/DotnetTestHostManager.cs#L716-L733).
No environment key is exempted from exact matching by this correction. No extra profiler or workload variant is admitted.

Success requires exactly one executed, passed test with zero skips in TRX and a nonempty final JSON
and Markdown pair. The workflow verifies report/2 and `metric-vectors/2`, completed publication, promotion
validity, manifest/workload/authorization/workflow hashes, run ID, attempt, backend and native T4
IDs. The typed publication owner verifies the provisional directory before completion and stamps only its two reserved accounting slots. The trusted workflow then calls the same managed directory verifier on the stamped files. An `always()`
upload preserves partial reports, exact manifest bytes, admission facts, frozen layouts, shader source
hashes, control definitions, per-block work models and host telemetry, including failures.
The production unit captures construction, disposes production, then performs bounded cold replay and reads before registered-file publication. All use the original coldStart and deadline. Byte parsing alone cannot certify sidecar integrity. Vulkan and Metal implement optional backend diagnostics, but these
interfaces alone do not establish native compiler retention or achieved occupancy. See the
[backend evidence boundary](RENDERER-PERFORMANCE.md#cold-backend-evidence).

Implementation ships no executable approval manifest and authorizes no dispatch or measurement.
Task 15 must reconcile and review integration, obtain each precise pilot approval, verify native
control output and compiler retention, inspect clocks and marker perturbation,
confirm complete counts and End-tail ownership, check native artifact sizes under the 256 MiB cap,
and record actual billed minutes. It must review the cold ocean recording, submission and drain as
startup work and deadline cost. Review the production skipped-transient-row callbacks and their native
command parity during Task 15. Its readers must retain `metric-vectors/2`, DeviceOnly rows,
memory observations/peaks and the two-stage publication stamp. A full unit needs fresh approval
after pilot review. Failure requires scoped correction and fresh approval. Windows Vulkan,
profilers, consumer fit, optimization and release remain separate decisions.

### Free software renderer rehearsal

The v1 `rehearsal`, `rehearsal-full` and `rehearsal-controls` presets and both water optics rehearsals
use the same `gpu-hosted-bench.yml` and one fixed `Measure_authorized_unit` fact. The
[renderer reference](RENDERER-PERFORMANCE.md#software-correctness-rehearsal) owns their exact schedules,
separate limits, non-promotion reason, diagnostic drift and evidence boundary. The trusted selector
admits only this standard hosted software mapping for each admitted schedule and leg:

| Leg | Pinned runner image family | Backend selector | Adapter policy | Device selection |
| --- | --- | --- | --- | --- |
| `linux-vulkan` | `ubuntu-24.04` | `vulkan-native` | `mesa-lavapipe-software` | `KE_VULKAN_DEVICE=llvmpipe` |

`rehearsal-water-optics-v2` and `rehearsal-water-optics-v3` emit `rehearsal`, require a null graphics clock, and
retain the full rehearsal limits of 19,800 unit seconds and 350 job minutes. Their budgets and campaign maximums
remain exactly zero. The [water optics contract](RENDERER-PERFORMANCE.md#water-optics-campaign) owns their separate
frame counts.

`windows-vulkan` has no software rehearsal class. Paid presets retain their T4 runner labels,
NVIDIA ICD mapping and strict promotion verdict. Software rehearsals use the runner image family as
both the logical ID and job label. An image-family pin still permits image revisions, so runtime
inheritance must be established separately.

The owner must approve the exact rehearsal workload, leg, schedule, limits and zero-USD budget before
a new authorization commit exists. A proposal or implementation is not permission to run.
Authorization B has sole parent A and adds only `tools/Renderer.Perf.Tests/authorized/<unit>.json`.
Every authorization diff passes `--ignore-submodules=none`, because a workload `.gitmodules` entry with
`ignore = all` would otherwise hide an added gitlink from that check.
Select the approved leg with the default filter, B's immutable SHA and the three renderer inputs.
Reuse of an approval or a workflow rerun refuses. The trusted CPU selector derives the execution
class from the validated preset and binds its schedule, leg, runner, software policy and caps. It
never derives class from the unit name or approval purpose. Paid labels, opposite-leg software
policies, floating `windows-latest`, cross-schedule limits and nonzero rehearsal cost refuse.

Every preset requires the explicit `limits.coldFrameMilliseconds` value of 120,000 ms from the
[renderer frame-limit contract](RENDERER-PERFORMANCE.md#evidence-and-authorization). The same bounded
rule applies only to conditioning frame 0 on every leg and execution class. Later fresh sessions
keep their existing steady limit. Neither the unit deadline nor the hosted job cap is extended.

The trusted checkout repeats authorization on the selected host. The isolated checksum-pinned SDK,
exact runtime/environment admission, Release builds, production workloads, compiler replay,
publication and always-on upload are shared with performance execution. Validation
layers remain off on the software leg.

Linux rehearsal installs Mesa Vulkan and looks up `/lvp_icd[^/]*\.json$` in
`dpkg -L mesa-vulkan-drivers`, failing if absent. Both `VK_DRIVER_FILES` and `VK_ICD_FILENAMES` point
at that discovered file, and `KE_VULKAN_REQUIRED=1` requires Vulkan.
The approved runtime map includes those effective values and the isolated .NET host/root values.
The observed standard Ubuntu map also includes `DOTNET_MULTILEVEL_LOOKUP=0`, `DOTNET_NOLOGO=1` and
`DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1`, which the T4 partner image lacked.

Windows needs its own exact testhost map. Standard-image Windows runs
[40414697088](https://github.com/APKiwiOrg/KhaozEngine/actions/runs/40414697088) and
[40414704044](https://github.com/APKiwiOrg/KhaozEngine/actions/runs/40414704044) observed twelve entries,
including the same three standard-image .NET entries and the isolated `D:\a\_temp\renderer-dotnet`
root. Linux observed fifteen entries, including the required Vulkan and ICD selectors. These observed
standard-image maps do not establish partner-image inheritance. Any image,
SDK-root or ICD path drift requires corrected approval rather than ignored environment entries.

The trusted `VerifyRehearsal` mode accepts only the approved software leg and requires one passed
test with zero skips, completed publication, actual software Vulkan identity, Complete
compiler collection, the fixed sole non-promotion reason and managed directory certification.
`Verify` retains the paid promotion and native T4 requirements and refuses every rehearsal report.
The all-controls preset uses this same matrix, fixed fact, native control workloads, managed verifier
and upload path. It adds no alternate entrypoint or paid allocation. Each mode refuses the other
execution class. Successful software execution is never performance evidence and does not authorize
a paid pilot.

## C++ Vulkan run on a real NVIDIA driver

`gpu-hosted-bench.yml` has a mode that runs the C++ Vulkan provider on a T4 under Windows, Linux or both. Software
drivers hide missing synchronization, timing faults and layout faults, so this is the run that shows them. It spends
paid minutes and needs the owner's word. Dispatch it from `main` with the commit as `ref`:

```sh
gh workflow run gpu-hosted-bench.yml --ref main -f ref=<commit SHA> \
  -f cpp-vulkan-systems=both -f cpp-vulkan-product-run=<Product CI run ID>
```

The Product CI run must be a successful one that built the native library for the same `native/` tree and still
retains it, about seven days. A run that reused an earlier result has none. That is usual for a push run on `main` and
happens in the merge queue too, and then the pull request's own run has it. Name the run whose artifacts include
`khaoz-native-stage-linux-x64` and `khaoz-native-stage-win-x64`:

```sh
gh api repos/APKiwiOrg/KhaozEngine/actions/runs/<run ID>/artifacts --paginate --jq '.artifacts[].name'
```

| System | Rate in USD a minute | Tests stop | Job cap | Largest cost of one pass |
| --- | ---: | ---: | ---: | ---: |
| Linux | 0.01753 | minute 50 | 60 min | 1.31 USD |
| Windows | 0.102 | minute 48 | 55 min | 6.12 USD |

The largest cost counts the 5 minutes that GitHub gives a cancelled job, and on Linux the 10 idle minutes after which
machine.dev ends a machine. Two passes on both systems stay under 15 USD. Nothing limits the number of dispatches.

- **Machines.** Windows runs on `gpu-t4-windows`. Linux runs on a machine.dev on-demand T4 with Ubuntu 22.04, 4 CPUs
  and 16 GB. No other mode uses machine.dev.
- **Who can start a machine.** The runner group `gpu-bench` guards `gpu-t4-windows`: GitHub gives it to `main`'s copy
  of this file only. Nothing of the kind guards machine.dev, whose app serves any workflow of this repository that asks
  for its label. Two things keep strangers out. A workflow run from an outside contributor's pull request waits for a
  maintainer's approval (repository setting `all_external_contributors`), so read a changed workflow before approving
  it. And only an account with write access can push a branch. A test refuses a paid label in every other workflow file
  and any new job or runner in this one.
- **Admission.** `main`'s copy has no trigger but a dispatch. The admission and the paid job refuse any ref but `main`
  and any re-run. The admission also refuses an input of another mode, a branch name as `ref`, and a commit that no
  branch of this repository contains, because GitHub serves the commits of forks from here as well. The paid job has no
  token permissions and no secret.
- **Free first.** `cpp-vulkan-prepare.yml` resolves the library, builds the tests, lists them and packs one archive
  per system. The paid machine unpacks it, installs the driver and runs. It needs no checkout, SDK or restore. The
  Linux files are built on Ubuntu 22.04 because a newer one would need a C library the paid machine lacks. The build
  maps source paths to `/home/runner/ke-hardware/source` and `C:\ke-hardware\source`, and the archive unpacks there,
  because the tests find their goldens through the path that the compiler recorded.
- **Adapter first.** The first test opens the C++ provider and fails unless the device reports NVIDIA's vendor ID and
  the proprietary driver ID, with a driver version. It runs under the validation layer, which most of what a pass has
  to finish needs. If the device opens only without the layer, the job ends there with `VALIDATION_LAYER_MISSING`, on
  real hardware and in a rehearsal, and the verdict reads `no test ran, the validation layer did not load`. The
  managed test runs after it are checked for provider, library digest and adapter, and the native device cases for the
  adapter. A substitution stops the job. The window stage turns a wrong driver or library into a red window.
  `rings/fixture`, `rings/render-fixture` and the native `Wait` cases run without the audit library that reports the
  adapter, most of them because they bring a Vulkan loader of their own. The receipt counts them. For them stand the
  library digests checked at the start and, on Linux, that only NVIDIA's driver manifest is loaded.
- **Driver stays loaded.** The Vulkan loader unloads a driver with its last instance and loads it again for the next.
  On Linux each load of NVIDIA's driver takes static TLS that glibc does not get back, so after 26 to 28 devices in one
  process `vkCreateInstance` answers `VK_ERROR_INCOMPATIBLE_DRIVER`. The test processes on Linux therefore run with the
  loader's switch `VK_LOADER_DISABLE_DYNAMIC_LIBRARY_UNLOADING=1`, which needs a loader of 1.3.259 or later. The archive's
  one has it. The windows and the native cases open few devices each and run without the switch, as a game does. Windows
  has no such fixed reserve, because it supports
  [static TLS in DLLs loaded at run time](https://learn.microsoft.com/windows/win32/debug/pe-format#the-tls-section)
  since Vista. So nothing is set there.
- **Proof of it.** The adapter stage opens 40 instances in one process with the switch and again without it, and counts
  how often the driver library comes and goes. The driver has to load once and stay, or the run ends there. The counts
  are in the receipt, the loader's log is in `adapter/reload-*.log`. The lavapipe of Ubuntu 24.04 never
  leaves a process, so a rehearsal opens Mesa's virtio driver beside it, which does. Each run also records the most instances that one
  process opened. A driver that answers `VK_ERROR_INCOMPATIBLE_DRIVER` in a process where it had opened before is
  `DRIVER_LOST` and stops the job like a substitution, because every later test would fail the same way.
- **GPU stays on.** Without a client NVIDIA's Linux driver shuts the GPU down, and the next device waits
  [1 to 3 seconds](https://docs.nvidia.com/deploy/driver-persistence/overview.html) for it. So the paid Linux machine
  turns persistence mode on first. If that fails, the run goes on and gets through fewer tests.
- **Order.** `runs` in `scripts/vulkan_hardware_plan.py` holds the order, selections and time limits. First comes what a pass has to finish: the contract tests, the windows, the pipeline cache, the memory
  figures, compute, the uniform rings, the native cases and, on Linux, the fixture tests. Then a sample: the render
  passes that players see most (models, shadows and lights, then terrain, water and sky, then sprites, text and
  particles), the goldens with the ordinary scenes first, and the rest of the passes. Temporal gives way first, and last
  the managed backend repeats the red render tests. On the Linux T4 the whole selection took 30 minutes.
- **Windows runs a part.** A Windows T4 costs about six times as much a minute. So its plan stops after the depth passes
  and leaves `passes/others` and `temporal/core` to the Linux pass. The verdict judges Windows against this plan, says
  that it is not everything, and names what it leaves with the number of tests.
- **Limits.** What a pass has to finish has the time it takes when every device starts the GPU anew, and a margin. A run
  that needs less leaves its minutes to the next one of its step. The steps are the workflow's, so a run can sit in a
  step that carries the name of another stage. The evidence folders and the receipt use the name of the run. The clock
  starts with the first step of the job, so a slow download or driver install shortens the tests and not the end. If the
  install of the Windows driver runs into its 15 minutes, the adapter stage finds the driver for computing alone and ends
  the job before it opens a device. The verdict then reads `no test ran, the install of the graphics driver failed or took
  too long`, and any other stop says how many tests ran before it.
  Whatever does not fit is listed as not run. The repeat may take 3 minutes past the clock, then the evidence is
  uploaded.
- **Pipeline cache.** One shadowed skinned model is drawn in two processes with a cache folder of their own. The first
  has to leave a file with this driver's vendor ID in its header. The audit library records the size and a 64 bit FNV-1a
  hash of the bytes that each `vkCreatePipelineCache` starts with. In the second process at least one such call has to
  succeed with the size and the hash of the saved file. Without that match, without a hash or without a call the run
  fails. Each of the two processes has to end normally. On Linux they run under the crash collector, so one that dies
  after its last result fails the run too. On Windows only an ending that the test console reports does. The receipt has
  the size and the time of the test in both starts. NVIDIA keeps a shader cache of
  its own. Its variable against that is set on Linux and documented for OpenGL only, so the times alone prove nothing. The contract tests
  `PipelineCacheStartsTheNextDeviceWarm` and `PipelineCacheReplacesAFileFromElsewhere` are listed by name.
- **Cache of the sample.** The sample runs with a pipeline cache, as a game does from its second start. Each backend has
  a folder of its own, empty when the pass begins and kept between the processes. On a T4 building a scene takes longer
  than opening its device, and the likely reason is the compiling of its pipelines. The receipt has the bytes that the
  first and the last device of each run started with, so the times show whether the folder helps. What a pass has to
  finish runs without it, also when its red tests are repeated.
- **Memory figures.** `TemporalEntryFlipMemoryGpuTests` runs in a process of its own on each backend. Its lines with the
  bytes held, released and settled are in `passes/memory/run.log` and `passes/memory-managed/run.log`.
- **Simulated losses.** Six fixture cases close a managed device without a window after a simulated loss. It destroys
  the instance before the device then, which can end the process. Two more cases (`loss-alone-cpp`,
  `loss-alone-managed`) lose and close the device of one backend while no other one is in the process, so a crash
  there names its backend. Each case has a process of its own (`rings/loss-*`), without the loader's switch. One case
  runs a second time with the switch (`loss-faulted-count-kept`), because the crash can come from the unload.
  `scripts/vulkan_crash_stack.py` runs these cases. It lets the kernel write a core dump, puts the native stack beside
  the result as `stack-<pid>.txt`, and names the place: `vkDestroyInstance`, code of a library that had left the
  process, or another one. The verdict shows it for each case. The first crash installs gdb and may take 60 seconds
  for that, each later stack 15. If no stack could be read, the record says why.
- **No memory in the evidence.** This repository is public, and so is the evidence. A core dump therefore stays on the
  machine and is deleted, also when the debugger fails or runs out of time. A dump of a process that the case did not
  start is deleted unread. `crash.json` and the verdict have the number of such dumps, which turns no run red. A filter
  lets only known lines of the debugger through, and turns each address in them into a library and an offset. Such a
  place answers whether code of an unloaded driver was called. A register or stack word that points into no library is
  left out, and the address of a fault reads `null` below 4096. After each of these cases the collector also removes
  every new file from the evidence folder that is neither its own nor part of a run's record, and `crash.json` names it.
- **Native cases.** Each has 60 seconds before it counts as hung. One that the end of the group cuts off did not run. The
  receipt has the seconds of each.
- **Pass.** A run is `clean` only if each process got through its whole selection. A test that did not run, a skipped
  test, a stage without a record or a process that was killed makes it `incomplete`. The verdict also names each run that
  a pass has to finish and that is missing or was cut short. It takes that list from the tested commit and not from the
  archive, so a run that fell out of the archive shows too. The receipt counts for each group what was selected, reached,
  passed, failed, skipped and not reached. The summary names each skipped test with its reason. A test host that dies
  after its last result reads `crashed`, because a driver fault at teardown shows nowhere else. The crash collector sees
  every such death. It exists on Linux only, for the loss cases and the cache starts. All other runs see only a death that
  the test console reports, and it reports none in `exit()`.
- **Nothing falls out silently.** The render pass stage runs every GPU fact that no other stage selects: motion vectors
  and render origins first, then the passes that store and reload depth. Which test is a GPU fact is read from its
  attribute in the sources, and the prepare job fails with the name of a fact that matches no discovered test. What is
  left out is counted by name in the receipt: other backends, the native renderer, cost and bench, diagnostic and
  fixture tests, the long temporal picture sweeps and the comparison of the committed goldens. A new GPU test class
  therefore runs without a change to the plan.
- **Validation.** Rings and compute run under `strict`, the render passes and the window under `sync`, which finds
  hazards but throws nothing. So an error there is a finding of its own in the verdict, with its ID and test.
- **Memory.** Each run is a process of its own, and the long ones are split by test class into several. A process is
  stopped when the machine has less than 1.5 GB left, because the kernel would otherwise kill it and take the
  runner's service along. It counts as `killed` with its tests not run, and the next one starts. Every run records
  its peak.
- **Goldens.** The committed grids come from lavapipe, and another GPU may differ from them without a fault. So the
  managed backend records its pictures on the T4 first, into the evidence folder, and the C++ backend has to match
  those within the usual 0.01, and both draw with the managed renderer. `GoldenSnapshotShaderTraceTests` draws one of
  these scenes again and has to match the same picture. A red golden is a difference between the backends on one GPU.
  A fault of the renderer cancels out there, because both backends draw it. So the verdict also lists how far both lie
  from the committed grids. It marks a scene as `LOOK` that lies far outside the rest or more than 0.06 away, because
  a fault in many scenes shifts the rest along. The visible line has the number of scenes beyond 0.01 and the largest
  distance. None of this fails the run. Both sets of pictures are in the evidence. The run never writes a committed
  golden.
- **Red tests.** The verdict job says for each one whether the managed backend fails it on the same machine too.
  Both runs draw with the managed renderer so the repeat measures the effect of changing the backend. A native-only
  case is always a finding when it fails.
- **Issue 2270.** The verdict names the result of `ShadowParity_FlagOnVsOff` by itself. Only the C++ providers show
  that fault, so a green repeat on the managed backend is no proof of a new one. The prepare job reads from the tested
  tree whether the skin upload is still inside the cascade shadow pass. If it is, a failure is expected and is that
  issue, and the run is still no pass. If it is not, the test has to pass and a failure is a real finding.
- **Window.** The C++ backend learns that a present is over from a fence, or without
  `VK_KHR_swapchain_maintenance1` or its EXT form by
  [waiting for an idle present queue](../KhaozEngine.Gpu.Vulkan/README.md#the-c-backend). The Vulkan loader of Ubuntu
  22.04 (1.3.204) does not know the matching surface extension and hides it from every driver. So on Linux the stage
  opens the C++ windows twice: with the archive's current LunarG loader, which every other stage uses too, and with the
  machine's own. That shows both routes on one driver. Windows has one loader and one round, over fences. The verdict
  names the route that the opened device reports for each window. A window on another route than its loader stands for
  (`ROUTES` in `scripts/vulkan_hardware_plan.py`) is red, because the expected one stayed untested. If no backend can
  open a window on the machine, the step says `NOT TESTED` and the run is no pass.

`cpp-vulkan-rehearsal.yml` runs the same archive and stages with lavapipe on free Ubuntu 22.04 and Windows Server 2022
runners, and passes only if the adapter is llvmpipe. Its evidence and receipt carry `REHEARSAL` in their names and a
schema of their own, and the verdict of the paid mode does not accept them. The lavapipe of Ubuntu 22.04 lacks the
present fences, so both rounds of windows there prove the queue idle route. The Windows setup puts the Vulkan SDK on
`PATH`, and the workflow takes it off again, because the loader would find the SDK's validation layer there if the
archive's own did not load. A separate job opens the same windows from the same archive on Ubuntu 24.04, where the
driver and both loaders have the fences and each window has to use them. A window that stays closed or takes another
route fails the rehearsal. That job also runs the contract tests, the cache and memory runs and the simulated losses.
It ends long before the other two, and GitHub gives out a log only when its job ends. lavapipe saves the header of a
pipeline cache and never a pipeline, so on software the cache run shows that the file is written and taken back, and
no gain in time. Rehearse the commit before every paid dispatch.

## CI matrix (`.github/workflows/cross-platform-gpu.yml`)

Pull requests targeting `main` use Product CI Scope. Main pushes use the standalone hosted scope
check. Changes to any canonical-solution
test project that holds a device-gated test select the GPU matrix through that project's
reference closure. The workflow also selects shared assets, project definitions, its build and
shard scripts, and every full or unknown case. The Product CI tooling fixture derives the
device-test roster from the `KE_GPU_TESTS` fact and theory attributes used in the solution.
The Metal leg also runs the ordinary tests of the whole solution. Product CI owns their
change-based selection, and the [nightly Mac run](#nightly-mac-run) provides their full macOS pass.

On pushes to `main`, Scope reads workflow history with the leg selector's read-only token
and compares against a passing push or schedule. A narrowed manual dispatch cannot become
the comparison base. Pull requests use their own base. The Scope summary records
why the matrix was selected or skipped. An off-scope change skips the matrix before GitHub
expands it, so no GPU runner starts. A new first attempt cancels the previous first attempt
for the same pull request. A rerun uses its own group, and each main push has a distinct group.

Product CI calls the PR matrix after Scope and any needed native build. The GPU jobs remain
independent of ordinary Product CI test outcomes. They use the current run's RID parts when it
builds them and verified retained parts when Scope finds them. Each leg attests the image loaded by
its Jolt canary, including the producer attempt and upload digest. The weekly and nightly GPU jobs and
the hosted renderer benchmarks require a verified stage for the same `native/` tree from a green Product CI run, kept
for seven days. Provider comparisons record their own receipts.

### Library of a GPU run started by hand

A `cross-platform-gpu` run that somebody starts by hand takes its library by two looser rules. Its four stage jobs ask for
them with `--gpu-test-run`, and `scripts/resolve-native-stage.py` refuses that option in every other workflow and event,
beside a package and beside a pinned run. The routes of that workflow that pack, qualify or probe never use it. They
still need the same tree from a Product CI run that is green as a whole.

- **The match.** The same `native/` tree goes first. Without one, a tree matches when it differs only in `*.md` and
  `native/scripts/test_*`, because no byte of the library depends on those. Native tests, `ci/`, `notices/`,
  `exports/` and all other scripts count. Both trees are listed whole, here or by GitHub, and a list that is cut short
  is no match. The two licence texts in `native/third_party/` that end in `.md` reach only the notices of a package.
- **The run.** A finished green run goes first. Without one, the library comes from a run that still works once its
  `Build: native-<rid>` is green. A run that ended red, was cancelled or has a red native test for that platform gives none.
  The log of that build job proves the checkout and the upload, because there is no package yet.

The log of the stage job names the run, the attempt, the build job, the match and the state of the run at that moment.
A test job gets the tree of the library and proves both trees again before it uses the stage.

`Confirm the library source` runs after the GPU jobs. When a library came from an unfinished run it waits until these
jobs of that run have ended, and only green ones count:

| Platform | Jobs |
| --- | --- |
| Linux and Windows | `Build: native-<rid>`, `Test: native-worlddata-<rid>`, `Test: native-physics-<rid>`, `Test: native-managed-<rid>` |
| macOS | `Build: native-osx-arm64`, `Test: native-managed-osx-arm64` |

It is red when one of them is red, cancelled, skipped or missing, when the run was cancelled, when a newer attempt
replaced it, or when a job is still open after 90 minutes. It is also red when a stage job of the GPU run did not end
well, because the test jobs of a rerun can still take the library of an earlier attempt. A red managed product test or a
red package of the Product CI run does not matter. The `full suite` and `receipt` jobs need this job, so a script that
reads one of them by its name never takes a result with an unconfirmed library. After a red one that only ran out of
time, rerun the failed jobs of the GPU run. A Vulkan suite receipt names the tree of its checkout, and its digest names
the library.

Product CI also supplies the native stages for renderer, coverage and Items tooling. Renderer tooling uses
Linux x64, Windows x64 and macOS ARM64. Coverage and Items use Linux x64. A reused merge group runs no
tooling. Standalone runs can qualify a library on the test runner when no retained stage is
available. Items requires `physics` and `worlddata`. Renderer and coverage tooling, foliage conformance and
Windows console regression also need `render` and `gpu` for CPU mesh preparation.

### Nightly Mac run

[`nightly-mac.yml`](../.github/workflows/nightly-mac.yml) runs at 21:10 UTC and by hand. It calls the complete
`metal-native` suite, including `rest`, and the renderer tooling suite on macOS 26, including its headless tests.
The scheduled call also runs the focused native Metal renderer tests. Both suites take the newest verified Product CI
library matching the native inputs. Without a retained library the Metal stage fails and names the command to make one.
The tooling call builds its own library on a miss.

When both suites have ended, `Strict header` checks the precompiled headers of the development build
(see [Strict header check](../native/README.md#strict-header-check)). It comes last, because the suites guard main and it
does not. The issue of a red run names each function and source that it found. It has 20 minutes at most. The same 356
sources took 632 seconds on one hosted Mac and 792 on another. When a normal run passes 16 minutes, split the sources into
two jobs and leave the limit as it is.

### Nightly Windows run

[`nightly-windows.yml`](../.github/workflows/nightly-windows.yml) runs at 21:25 UTC and by hand. It calls
`windows-vulkan-native` for `rest`, all nine render parts, and the eight focused native renderer parts with their receipt.
The `rest` shard also runs the headless `KhaozEngine.Gpu.Vulkan.Tests` provider contracts.
It uses the verified Windows Product CI library and no Mac runner. It starts in the quiet CI window near the Mac run,
with about 50 minutes in the longest Windows part before landing traffic picks up.

### Nightly results

`Scope` skips testing when the last green run on main tested the same commit. An unreadable answer means the tests run.
`Report` opens or updates the issue labelled `nightly-mac-red` or `nightly-windows-red` with the failed or stopped jobs
and commits since the last green run. A cancellation is red when the night had work, and a green run closes its issue.
The Windows report reads the provider receipt for test cases that failed or gave no result.
Reports and issue writes apply only to main. The two workflows and their GPU calls have separate concurrency groups from
the weekly run, standalone dispatches and landings. Both issue reporters share a queue to serialize writes.

Each report also checks the latest completed scheduling window of both platforms, even when its own suite was skipped.
A night is missing when the first-parent commit of main at its scheduled time differs from its last green commit and
no scheduled run created between the scheduled time and noon UTC the next day accounts for it.
For a night with no scheduled run, the commit time in main's first-parent history determines which commit was due.
The audit records an unreported cancellation and writes each missing night only once. An unreadable result fails the
report for that platform without filing a missing-night issue.

`scripts/nightly.py` decides and reports for both workflows. `scripts/metal_suite_runs.py` also reads Metal results for the
[release check](design/CI-SELECTIVE-TESTS.md#a-tag-needs-a-green-complete-metal-suite).

### Weekly run

The Sunday 18:00 UTC schedule runs the two Linux Vulkan legs in full. It keeps the stock and managed renderer suites,
the focused native renderer parts, and the separate Vulkan synchronisation validation job. The nightly Mac and Windows
runs cover the two legs that use those platforms.

### Native 3D renderer checks

The engine reads the case-insensitive `KE_RENDERER=managed|native` first, then takes its default, `Native`. A device
without a native GPU token takes the managed renderer. A golden bake sets no renderer.

The ordinary jobs on the stock provider leave `KE_RENDERER` unset, so Linux Vulkan, Windows Vulkan and Metal
draw with the native renderer. Provider comparison jobs select the managed renderer on both sides, and the
[managed renderer row](#managed-renderer-row) is its one full suite.

A test names the managed renderer only when it reads managed objects, is one arm of a paired row or tests the choice.
`scripts/managed-renderer-tests.txt` lists each such file with its number of mentions, and
`scripts/check-managed-renderer-tests.py` fails CI on a mention that is not listed.

The workflow's `renderer` input adds to or replaces the ordinary suite. `ordinary`, its default, runs the ordinary
suite alone. `native` runs the focused renderer tests on the selected Metal, Linux Vulkan and Windows Vulkan legs,
all on the C++ providers. `both` runs the two. The weekly schedule and a scheduled nightly run take `both`.
`vulkanImplementation`, `metalImplementation` and `renderTestFilter` still apply to the ordinary suite's selection.

Metal runs those tests in one job. Each Vulkan leg runs them as eight jobs, `vulkan-1` to `vulkan-8`, the parts
that `NATIVE_RENDERER_PARTS` in `scripts/gpu-test-shards.py` defines, with the rows no part names in `vulkan-7`.
Unsharded, the Windows entry would take more than two hours, and `strict` adds about a third on Windows
([measured on the driver check](#windows-vulkan-leg)). The longest part took 27 minutes there in run `53012279606`.
Each part checks its own share of the leg's roster.
On Metal and on both Vulkan legs a case that ran without an entry in the roster fails too, so a new test needs its
entry in `native/scripts/check-required-tests.py`.
The `<os> / vulkan-native-native-renderer / receipt` job then checks the eight TRX files together, so a required
case in no part, in two parts or behind a missing artifact fails. The rosters are `vulkan-native-renderer` and
`windows-vulkan-native-renderer`, which hold the same cases. A case that Windows cannot run is subtracted from the
Windows roster by name, with its reason.

Both Vulkan entries run under `strict` validation, which the planner sets, because their rosters assert an armed
layer on every C++ Vulkan device. A validation error latches in the device and fails the rows that assert none. No
log scan covers the `strict` tier on either system.

The Linux entry runs the candidate library of the `vulkan-stage` job. The Windows entry takes what the
[Windows Vulkan leg](#windows-vulkan-leg) takes: the verified `win-x64` library of a Product CI run, the pinned
lavapipe and the device pin. It also installs the Vulkan SDK that
`native/probes/window-system/setup-windows.ps1` pins and registers its validation layer in the 64-bit registry,
because an elevated loader ignores `VK_LAYER_PATH`. A missing layer ends the job before the suite. Where no Product CI run has the committed native
tree yet, dispatch Product CI on the branch and wait for it first. A failing part uploads
`native-renderer-tests-<leg>-<part>` with its TRX and console log, `golden-evidence-*` with the managed, native and
difference images, and `crash-sequence-*` when the test host died.

A Windows part's artifact also has `windows-vulkan-provider.json`: the SHA-256 of the staged library and of the
driver, the pinned driver version and compiler, and the device names its test hosts printed. A passing suite still
fails the part when the library beside the test host is not the staged one or a device is not from the pinned
compiler.

The native renderer jobs use the
C++ providers and their own filter for paired GPU captures, the refusal roster and native renderer
contracts. Each candidate job requires passing results for the first native frames, their golden
checks and paired cases, the refusal roster, packed-image parity, shader bundle registration and
backend-specific frame contracts. Effects cases compare packet digests, overlay slot payloads,
textured billboard runs and pixels. They cover 4x MSAA, temporal motion, a far render origin and
six frames that combine the effects. The texture lifetime checks include unloading a billboard texture
between preparation and recording and while the pass is idle. The output-route cases compare LDR, HDR MSAA, supersampling and
mip-filtered downscale. The directional cases compare shadow diagnostics and upload bytes, and
one paired scene exercises directional shadows with 4x MSAA. Material cases cover the normal and
roughness gradient, grazing LDR anisotropy, shared texture lifetime, emissive defaults and
directional irradiance under a noon sky. The distortion golden and paired rows cover both field
sizes, queue changes and HDR and LDR filter order. The combined row draws a mapped material with
directional irradiance, 4x MSAA, distortion and a frozen crossfade. Transition rows check capture,
reset and the solid fallback against the managed uploads and final image. They change bloom,
sample count and mip allocation at activation and change bloom during an existing crossfade.
Three more rows drop a prepared frame: one enables bloom and one selects the MotionVectors debug
view before activation, and one resizes during a crossfade. Two rows drop a later view of the
previous frame with bloom or another size and check that the crossfade keeps its origin.
The decal cases compare the four decal goldens, a sparkling decal 100 km out on X and Z under two
render origins, and queues of blobs and decals that grow, shrink and empty in HDR, LDR, 4x MSAA,
atmosphere fog and MotionVectors frames. Each frame compares the frame blocks and instance bytes
with the managed uploads. Two more pairs draw other blobs and decals in a second view of another
size in the same open command list.
A deterministic pairwise theory compares antialiasing, HDR, occlusion, temporal history detail, render scale,
directional shadow mode and detail, background, indirect light, point shadows, bloom and debug views at 72 by 48.
Each row compares two frames against Managed on the same backend. Billboards, beams, trails, overlay meshes
and particles have pairs of their own outside this matrix. Particle pairs check the instance and uniform
uploads and the atlas-pair runs on every frame. The direct fixtures also exercise particles in temporal debug
views and at a far render origin. A frame is still refused for lit visibility and for a live mesh or skin
whose material maps name a texture the scene does not hold.
`NativeRendererCombinedSceneTests` draws every effect over water in fog on each output, and a village that
mixes ground, foliage, water, an interior cut, highlights and effects while its camera moves, its render size
changes and a view is dropped. It compares the village's ocean maps only at the frames for which the managed
clock runs the sea at the frame's own time.
A tile-world row loads a saved world, edits a corner, and draws ground, water and foliage natively.
`TileWorldDocument.Native` stays null. Drawing through `TileWorldView` uses the document data without
handing the world to its native copy.
The water cases compare the three water plane goldens and one scene of two looks, overlapping planes and
a plane outside the view. It runs with a palette sky, an atmosphere sky with and without 4x MSAA, HDR bloom, LDR
4x MSAA and supersampling, from below the surface and 300 km from the origin. Its later frames draw no water,
only an unseen plane, more planes than before and then only flat water. Four temporal pairs move the camera over
eight frames across the presets and both history details, and two combined pairs put a skin and the water over lit,
shadowed and decalled ground. Every frame compares the plane slots, quads and grids with the managed uploads. Two rows
prepare water that is never drawn, in a dropped frame and in a second view, which is refused at capture. Two
more refuse water queued after the frame is prepared, and two refuse an invalid look at the preparation on each
renderer.
The paired scene keeps its swell low, its footprint fade off and the physical sun's reflection on flat water,
because equal draws with steep crests did not always give equal pixels on an Apple M2 Max. With a steep swell
managed differed from managed by up to 53/255 on Metal and 8/255 on MoltenVK, at one crest
pixel with at most one other above 1/255, and most often between the first dense frame on a device and the next.
Native against managed reached 19/255 at a crest and 57/255 at the rim of the reflected sun. With the settings
above all 528 repeated frames were equal. The likely cause is that the GPU changes the derivatives at mesh edges
between frames, which is a guess and not a measurement.
The clipmap cases move a camera over the snap lines of two clipmap planes with different looks and level counts,
beside a flat plane, in HDR with bloom, LDR 4x MSAA and temporal frames, 300 km out under a moving render origin,
and over lit, shadowed and decalled ground. The frames also change the queue order, the ring size and the number
of planes, draw no water, switch to the focused grid and back, and turn one plane out of view. Each frame compares
the clipmap vertices and indices with the managed uploads and the number of grids built with the managed count.
Two rows prepare or refuse another view before every frame and check that it builds nothing, and two run the
swell facet and whitecap checks of the managed renderer on native pixels.
The column light cases draw clear and murky water beside a plane without column light, over a shallow shelf with
decals and a deep bed. One caster crosses the waterline, one throws its shadow on open water and one lies below the
surface. They run in HDR with bloom and ambient occlusion, LDR, 4x MSAA in both, supersampling, an orthographic
view, 300 km from the origin, atmosphere fog, a temporal frame with default settings and a combined frame with MSAA,
fog, a light and a skin that stands in the water. The frames also hide the lit plane, drop the opt-in, draw no
water, turn the shadow map off, put the sun below the horizon, switch to the focused grid and replace the shadow
atlas. Each compares the plane slots with their noise phase, `WaterColumnLightDiagnostics` and the pixels. Two more
rows opt in and out, change the internal size and the sample count, and drop or refuse another view before each
frame. Their bodies reach below the bed, so the bed is dimmed as well.
The water volume cases put a ramp, a wall, a skin, blocks below, across and above the surface and a dry space under
a shelf into bodies with underwater sunlight, with column light, with a bound field, side by side and one above
another. The frames add 40 point lights, turn the shadow map off, set its strength to zero, and widen the shadow
edge to its limit. They run in HDR with bloom, LDR, HDR 4x MSAA, a temporal frame, an orthographic view, 300 km from the
origin and in the combined frame above. Two more rows go through frames with bodies, with lights, with both and
with neither, with a camera whose lights cannot be assigned and one without a grid, and drop or refuse another view
before each. The skin changes its skinning arm on every frame. Three rows draw the fixtures of the managed underwater sunlight and column tests. They hold the dimmed
light on the bed, a bed 5 cm deep, an eye 1 mm above the water and, with an infinite shore fade, a frame that equals the
copied bed. One row bounds the noise of the resolved column over 16 frames. Each frame compares `WaterVolumeClusters` and
the uploaded cluster image before its pixels. Five rows compare that image alone, word for word with the managed
builder, for the record sets of its unit tests and for 400 random cameras.
The caustic cases compare the uniform slots, the patch instances, the window and the records of each frame, then both
atlases texel for texel and only then the pixels. Seven routes draw the ground of the column cases with a ramp, a wall
and a skin under one body, under several with looks of their own, one above another, outside the window and without
strength, and under five that overlap, of which one gets no layer. Their frames add 40 point lights, turn the shadow
map off, put the sun below the horizon and leave the water out, and the skin changes its skinning arm on every one.
One row draws the scenes of the managed caustic tests,
with a flat surface, a body cut in two, a bank, a river that shares a layer of a larger atlas, a far origin, a moved
render origin, a caster, column light, MSAA and the sun from 1 to 89 degrees. Another follows moving bands through 24
resolved frames, and one moves an orthographic and a perspective camera until the edge of the window shows. Two rows
take the atlases from none to four layers and back to one body, with meshes loaded and a shadow layout changed on the
way, and drop or refuse another view before each frame. Once that view needs more layers than native has, so managed
alone holds the larger atlas for a frame. Two rows compare the plan alone, word for word with the managed one, for the
arrangements of its unit tests and for 600 random cameras.
The field cases lay a sea and a pond over the same ground, each with a bilinear field, a triangle field or none, beside
a plane that never has one. Their frames bind two fields at once and one field to two planes, on the clipmap and the
focused grid, with and without column light and a bathymetry. They run in HDR with bloom, LDR, HDR 4x MSAA, a temporal
frame, an orthographic view, 300 km from the origin and in the combined frame above. Two more rows load a field into the
slot of the one the last frame reads, edit a bathymetry, replace it with one of the same and of another size and switch
it off and on, and drop or refuse another view before each frame. All compare `WaterOpticsStats`, the plane slots and
the texels of every field. Procedural waves read no bathymetry, so its slot values and texels are its only proof here.
The bounded water cases draw three surfaces of two meshes over the ground of the column cases and a floor that fills the
view: a triangular domain that cuts its mesh, drawn twice with other transforms, and a mirrored star of five triangles
whose mesh lies above its own origin. One swell carries vertices over the edge of its domain, one look is shared with a plane and one lights the
column. The frames put them beside planes of every route, beside one plane behind the camera and alone, and draw no
water. They run in HDR with bloom, LDR, HDR 4x MSAA, a temporal frame, 300 km out on integer anchors under a moving
render origin, and in the combined frame above. Each compares the slots and the transforms before its pixels. Three
more rows go through frames with more surfaces than the buffers held, with none and with a mesh loaded into the place
of an unloaded one, and drop, refuse or repeat another view before each. Two rows unload the mesh of a surface before
the draw, the preparation and the record, and two offer domains to meshes that cannot take them, on each renderer.
The ocean cases draw a sea of small waves over the ground of the column cases, half of the frames beside a procedural
lake that throws caustics. Four of their frames add a bounded surface, as a lake in the sea, as a sea of its own beside
the plane and as the only ocean of the view. They compare the uploaded spectrum with the one the managed baker writes, then the plane
slots, then every level of both maps of each cascade half float for half float and the foam behind them, and only then
the pixels. Seven routes take the sea through both grids, rotated cascades with an onshore focus and a warped domain,
column light, a bathymetry and an optics field on the lake. Eight rows run 32, 64, 128 and 256 points with one to three
cascades over deep and shallow water and check that foam builds up and that the levels of the clipmap start without any.
Their time steps are 1/64 s, where the managed renderer predicts the wave time of the next frame exactly. Two rows take a short
step, a long one, none, one back and one of a minute. There each frame equals the first frame of a fresh managed scene,
and its maps match the direct sum of the managed kernel tests for the frame's own time. Two rows add a bathymetry
to a standing sea, let the surf break, edit, replace, resize and remove the field, and count the pixels each step changes.
Three more change the sea and change it back, change its points, cascades and grid, switch it off and on, turn it
out of view and jump a minute ahead and half of one back, which grows the foam by its longest step and by none. They
drop or refuse another view before each frame or draw a second one. The managed scene of these rows does
not see that view, because it would count it as a step of the foam. Three rows let the camera
set another shore, none, or another wind while its view is captured. The ocean fixtures of the managed suite run on
each renderer, except those that read managed bindings or run the managed producer alone.
Three rows run the triangle field fixture of the managed renderer on native pixels, and two refuse a field that is
unloaded before the draw, the preparation or the record on each renderer.
The ambient occlusion cases compare a contact scene in perspective and orthographic views, a scene with
directional shadows, atmosphere fog and directional irradiance, blobs with ground decals, a projection
without an inverse, and odd internal sizes through resizes. Each frame compares the uniform bytes,
effective status and texture bytes with the managed renderer. Motion cases switch the request on, change
it and carry it into LDR, and compare the reset reasons. LDR, MSAA, zero strength and full attachment
cases check that a request nobody can serve leaves the ordinary frame. Other pairs toggle it around two
crossfades, drop, refuse, throw and record a later view of another size, and draw two occluded views
into one open command list.
Two combined pairs draw one scene through the whole image pipeline: a floor with real tangents, normal,
roughness and emissive maps, atmosphere irradiance, directional and then blob shadows, ground decals,
distortion, a frozen crossfade, bloom, a grade look, edges and FXAA. One runs at 4x MSAA. The other
shows keyed models in the MotionVectors view and returns to the lit 4x MSAA image for its last frame.
Both draw a wider second view, and both first check that a flat normal map, zeroed directional
irradiance lanes and either shadow mode switched off change the image.
Six more combined pairs resolve a moving contact under a sky with a blob and ground decals: they switch
ambient occlusion on, change its strength, cut the camera and switch it off again, with a wider later view
between two frames. They cover both resolve entries, both history details, three presets and outlines, and
compare the reset reasons and the resolve uniforms of every frame.
The dissolve cases run the dissolve fixtures of the managed suite on native: the holes and edge colour, a zero
dissolve against the plain draw, a partial shadow in the first, third and fourth cascade and an inverted cutout
caster. One scene mixes every cast kind over four cascades and moves one threshold, one complement and one
shadow inversion on frames of their own, comparing spans and atlas reuse. Eight rows draw a crossfade with
decals on it whose threshold moves each frame, in HDR, LDR, 4x MSAA, MotionVectors, ambient occlusion and
temporal frames, the last with default settings and occlusion. Four point shadow rows compare the raw atlases of
dissolving casters under static and dynamic lights and moving casters, and the rebuilds of a threshold that
crosses a signature step.
The skinned pairs draw eight skins in several poses, among them a view and a displaced view of one mesh, a mapped
material with a cutoff and a half dissolved skin next to its complement, with blob shadows under them and ground
decals over them. From the third frame there are twelve, which outgrows the buffers of either skinning arm. The
rows cover HDR with bloom, LDR, 4x MSAA, supersampling, ambient occlusion, clustered and shadowed point lights,
received cascades, a far render origin, a second view in one frame and most of these together over six frames.
Each row runs with GPU and with CPU skinning.
The second frame of the LDR row draws only the dissolving pair, so one skinned program records without the other.
Two more rows change the arm on every frame and between two views of one frame. The CPU rows also compare the
deformed vertices and the instances with the managed uploads, byte for byte. Five more pairs put a frame between
two drawn ones that is dropped or refused. Its skins cast into a shadow map and under lamps, and a refused one queues
a billboard or has a bone index that cannot pose. The fixture pairs run the managed skinning tests on each
renderer and compare every capture, and the skinned map golden also holds on native with CPU skinning.
The skinned frame rows compare one frame of casting skins with managed: the packet digest, the drawn and culled
counts, the header slots, the shadow work and the pixels, then the pixels of the frame after it. One of them turns
motion on between its two keyed skins.
The skin motion pairs draw one cast for seven frames in both skinning arms: an unkeyed skin, a pose that moves on a still
world and the reverse, a dissolving skin and a complement, one key on two skins, one shared with a moving box, one that
changes to a mesh with other bones, a skin that leaves the view, one that is missing for a frame and one that only casts
for two. The rows cover LDR, HDR with ambient occlusion, the MotionVectors view, cascades with shadowed lamps, a render
origin that steps, a wider second view, all presets with both history details and most of these together. The rows with
a second view change the skinning arm on every frame, and the combined one between the two views as well. Every frame
compares the packet, the last palettes or positions, the motion target bit for bit and the pixels. More pairs put between
two drawn frames one that is skipped, dropped, refused, resized, cut, without motion or switched halfway, skins that are
queued after a record, and a mesh that is unloaded before its frame is prepared.
The highlight pairs draw silhouettes and target outlines over eight frames. The silhouettes have two widths, each second
one lies over the one before, around boxes, a cone, a patch of splat terrain and one of tile ground, of which some
dissolve, with a post in front of the first two. The outlines have one part and several, widths from 0.5 to 8 pixels, a
cutout, a dissolving part beside its complement, an anchored one that dissolves, both occlusion modes and groups with
nothing to draw. The rows cover LDR, HDR with bloom, 4x MSAA, supersampling, a pixelated and a smooth fixed size, a
frame that writes motion, two temporal presets, a render origin 73 km out, a wider second view, the MotionVectors view
and one frame with skins, water and decals. That frame and the one with bloom also have ambient occlusion and a shadow
map. Every frame compares the slots and composites with the managed uploads, the three masks of the last group and the
motion target bit for bit, and the pixels. Another group is the last one in each frame. More pairs put between two drawn
frames one without a highlight, dropped, refused, resized or with other samples and one with a skinned part, and queue
meshes that are unloaded before the frame is prepared, alone and beside live ones. The silhouette, target outline and
attachment outline fixtures of the managed suite run on each renderer, the silhouette golden among them.
The prop pairs draw props of four parts whose borders meet: a plinth without maps, walls with an albedo, a normal and a
metallic roughness map and 32-bit indices, a roof with an emissive map and masked vanes. Each of the six frames draws one
prop whole, one by its parts with a motion key each, eight as instances, and one that dissolves against its complement,
over cascades and beside a static and a dynamic shadowed lamp. A silhouette and two outline groups, one of them
dissolving, take all parts. One prop is unloaded after its draws are queued, and the next frame loads another one into
its slots. The rows cover HDR with bloom, LDR, 4x MSAA, two temporal presets and a render origin 73 km out, one of the
presets with ambient occlusion, bloom and decals. Every frame compares the instances, the shadow maps and slots of
cascades and lamps, the highlight slots and masks, the motion target and the pixels. The silhouette continuity fixture,
whose tree has a part per triangle, and the emissive fixtures of the managed suite run on each renderer.
The interior cut pairs draw a house in the sun and beside a static and a dynamic lamp. Its walls, its roof and some
props opt in and lie across the edge of the cut, across the edge of the window or outside both, among them a block that
only casts, a masked sheet, a dissolving block and an anchored one. A wall and a table inside the cut do not opt in.
Three silhouettes and three outline groups lie over models of both kinds. The rows cover HDR with bloom, LDR, 4x MSAA, a
temporal preset, a render origin 73 km out and an orthographic view, and over six frames the cut moves, ends and comes
back. Every frame first compares the texels of the field and its window in the frame block, the cascades, the point
faces, the silhouettes and the outlines, then the instances, shadow decisions, masks and motion, and then the pixels.
Five more rows hold the scene still and change only the field and the render origin, with a view of another cut dropped,
refused or drawn before each frame, or with a camera that sets another cut while its view is captured. The colour,
shadow and highlight fixtures of the cut and the one of a tile world run on each renderer. On MoltenVK a black block
stands behind the view of the colour and highlight ones, for the reason given under the MSL discards below.
The ground pairs draw splat terrain and tile ground of the plain, the relief and the hex-tiled program among rigid
meshes and a prop, queued so that no two runs of one kind follow each other. The tile layers carry normal, roughness and
height maps, a feather breakup, both kinds of hex tiling and steep companions, and one plain mesh draws from the relief
set. One splat set samples through the shared sampler on three planes, and the other through its own on one. A rigid
sheet and a splat chunk repeat the triangles of the tiles above them, and another sheet those of a splat chunk, so the
order of all three shows. Other ground only casts, dissolves in the shadow maps, stands out of view between two visible
instances, moves, and loses its material after its draw is queued. Six frames run in HDR with bloom, LDR, 4x MSAA, two
temporal presets, with ambient occlusion, under a physical atmosphere in an orthographic view and 73 km from the origin,
with decals, blobs and casting terrain in four of the rows. Each compares the ground runs with their material and
program, the params, the instances, the shadow maps of cascades and lamps, the motion target and the pixels. One row
changes the size of the cascade atlas and brings the lamps and takes them away. Four more hold still a scene in which
terrain may never cast, always casts, or casts in the middle three of nine frames, under the key light, beside a lamp or
both. The shadow maps are drawn again in the frames that change the rule and in no other. Three compare every level of
every layer of both arrays, and one what the splat readback answers and refuses. The splat shadow golden, the tile world
goldens, the steep wall, the slot, relief, feather and hex fixtures, the prop forest over coarse ground, the authored
water over a saddle and over ten other shapes of ground, and the tile and splat rows of the many lights fixture run on
each renderer. So do the splat terrain goldens near and at a distance, the colour, grazing view, sampler and layer
fixtures of splat terrain, and the one in which a ridge casts on request. The fixtures of the splat readback, the chunk
sink, the blobs of props and the unloads keep no picture and hold the native renderer by their own assertions.
The foliage pairs draw a meadow of opaque blades and masked sprigs and a thicket of tangent-bearing shrubs and glowing
sprigs around two boxes, in the sun and beside a static and a dynamic lamp. The meadow is submitted twice in other winds,
with thinning, fades and walkers, and the view zooms from frame to frame. The rows cover HDR with bloom, LDR, 4x MSAA, two
temporal presets, ambient occlusion, a physical atmosphere, a render origin 73 km out, an orthographic view and an interior
cut. Every frame first compares the bytes of each uniform slot and the patch, plants, indices, slot and program of each
draw, then the instances, statistics and motion, and then the pixels. Eleven more rows show the motion vectors and hold the
state that rolls from frame to frame: submissions left out and reordered, a view dropped, refused or followed by another
one of another size, plants released between the preparation and the record, motion switched on between the submission
and the view, other render sizes, a batch first seen late, a batch disposed and a mesh unloaded after their submission,
and a camera that changes the culling while the view is captured. The colour, profile and motion fixtures of the
managed suite run on each renderer. Of those, the splat and tile ground row reads a normal target that native
does not hand out, so the motion of ground is compared in its own pairs, and the pixel identity of the opaque material
cut waits for the visibility target. The motion fixture of prepared foliage runs there too.
The foliage shadow pairs draw that stage with a casting thicket and casting sprigs among blades that cast nothing. The rows
cover two and three cascades, two still lamps beside a moving one, one of them with a clearance and one with a box it
spares, a render origin 73 km out that moves while the plants stand, an interior cut, a skin and a prop that cast into the
same maps in both skinning arms, and a temporal preset with everything the other outputs add. Every frame first compares
the slot bytes and the draws of each cascade, the bytes of the resting plants, the runs of each lamp row, and every texel
of both maps, then the statistics and the pixels. Plants behind the camera cast in all of them. More rows hold which
frames draw the maps again: plants that come, sway and go, that thin out, or that are disposed after their submission,
with a view dropped, refused or added in between, and with the batch or its mesh gone between the preparation and the
record. The last two do so with prepared plants, and another lets such plants cast without being seen and then the other
way round. The shadow fixtures of the managed suite run on each renderer, those of prepared foliage included.
The skinned outline pairs draw posed bodies on the same stage for eight frames in both skinning arms, under outlines
of one skin, of a skin and a rigid part in either order, of a body that stands in another pose, of no body at all, of
a cutout, of a view that shares the vertices of its source and one with its own, and of a dissolving skin beside its
complement. From the third frame on they outgrow the first buffers. The rows cover LDR, 4x MSAA, a temporal preset
below display size, a render origin 73 km out, a wider second view and one frame with shadow maps, lamps, water and
decals, and one row changes the arm on every frame. Every frame compares the slots, the palettes or deformed vertices
and the composites with the managed uploads, the masks bit for bit and the pixels. More pairs put between two drawn
frames one without an outlined skin, dropped, refused or with a bone index that cannot pose, and outline a skin that
is unloaded before its frame, alone and beside a rigid part. The skinned outline and pose fixtures of the managed
suite and the garment outline run on each renderer, both goldens among them.
The upload pairs bring a mesh with four maps and a pool to both renderers over many small updates, 73 km from the origin,
beside a loaded mesh that shares two of the maps and arrives before the upload or in the middle of it. Every frame compares
the bytes of each update, the reservation, the frame of the publication and the pixels. While the mesh is drawn, with a
dissolving copy, a silhouette, an outline and the water of the pool, its native streams equal the source and each level of
its maps equals the managed one. More rows end uploads at every point, the scene included, and count when each reservation
comes back on either renderer. The fixtures of the admitted uploads, water, foliage and rigid parts, run on each renderer, and
so do the moved focus and the hidden roof of a native map.
The map pairs bring ground with four layers of noise, a mesh with four maps, a pool and two fields of prepared plants to
both renderers the same way. The plants wait for the mesh, each field has an anchor of its own, and a placed batch is drawn
between them. Each part is published in the frame that finds it ready, under two lamps, and the render origin moves once all
of them are drawn. One field then casts without being seen, is seen without casting, and takes a time and a seed of its own.
Every level of every ground layer, the params, the ground runs, the instances, the anchors, the slots and draws of the plants
and every texel of both shadow maps are compared beside the pixels, and one row adds the ambient and motion outputs of a
resolved image.
The capture families of the native map goldens (paint, props, roofs, water, foliage and a far origin) run on each renderer,
complete, without their feature and in a scene that drew other families before. Two render origins, a lost patch, a water
notch, two focuses, a closed water domain, a refused replacement of textured paint and the roof proxies follow. Each capture
is compared after 17 temporal frames, and the goldens hold on both renderers.
On MoltenVK a black block stands behind the prop of the two focuses, for the reason given under the MSL discards below.
The attachment pairs run the rigid and the skinned attachment fixtures of the managed suite on each renderer: five
parts at rest and posed, the pixels each of them changes, a set that casts nothing, the motion of a set across a
replaced mesh and a replaced caller, and a garment drawn after others in the same scene and in a fresh one. The rows of
the garment with one skinning arm are among the skinned, the skinned shadow and the skinned outline pairs. Thirteen
more fixtures needed skins or a dissolve that resolves: a blob under its caster and after the caster left, an emissive
skin, a skin among 40 lamps in either arm, the cascades of a caster that leaves and of one that stays, the split point
shadow rows of moving mixed casters with both filters, and a prop held at half dissolve in both history details.
The character scene draws all of this in one place for 26 frames, 73 km from the origin: keyed skins that walk and bend,
one that hands over to another through a dissolve, leaves and comes back, one that only casts at first, one under water,
a masked one, and from the 18th frame a crowd that outgrows every skinning buffer. A box moves beside a shadowed lamp,
decals and blobs lie under the skins, and a silhouette, a rigid and a skinned outline group are drawn over them. Shadow
maps change to blobs and back. A view is refused before one frame and another is dropped before a later one, and the
internal size shrinks and grows again. Two rows resolve with bloom in either skinning arm, and one runs at 4x MSAA. Every
frame compares what the pairs above compare: shadow slots and atlases, last poses and motion, decals, water, highlight
slots and masks, and the pixels.
The skinned shadow pairs draw every kind of casting skin: solid, dissolving, complementary, inverted, masked,
shadow-only, off camera and beside one that casts nothing. The rows cover the cascades, a static light shared with a
moving box, a dynamic light, more lights than transient rows, a skin in the shadow of a box and then of another skin,
a far render origin, a second view in one frame, ambient occlusion, 4x MSAA and most of these together over six
frames. Every frame compares the caster slots, both point atlases, the cascade atlas texel for texel, the counters
and the pixels, with GPU and with CPU skinning. Two more pairs walk one skin in and out of the cascades, with views
between that are dropped or refused, and check which frames draw the atlas. The fixtures of the managed suite that need
a casting skin run on each renderer, the skinned point shadow golden among them.
The Vulkan grade fault rows fail an atlas build on a dropped first view and refuse a record after the
grade set failed, then check that the next look is graded with no reported failure. Two more rows
make the log clock throw while each failure is reported. They check that the view still draws, that
its camera cut resets one frame and that the next look is graded.
The Vulkan fault suite checks that a
refused target change keeps the previous target generation recordable while its prepared packet
still ends the capture source, and that refused field replacements preserve the prior distortion
quality. It checks that a refused decal buffer or binding drops the larger instance buffer and leaves
the recorded one in use. A refused water image, buffer, set or pipeline fails its view, is released and
draws on the retry, and refused growth of the water buffers leaves the earlier planes drawable and every
clipmap grid built. A refused record whose command list still runs costs the clipmap grids it had written, and
also the cascade atlas, the static point row and the atmosphere tables it drew over. The next frame draws them again.
A replaced shadow atlas leaves with the next successful record once no water is drawn, and a refused record keeps it.
It refuses each buffer, mask image, set and pipeline of the first silhouette and target outline under 4x MSAA, of
queues that outgrow their slots and of another outline group. It refuses the palette or vertex buffer of the first
outlined skin and of one that outgrows it, the set and the two pipelines that GPU skinning adds, and then the uniform
and the set of the group of that skin, when the larger buffer is already made. The poses recorded before draw again
without a creation.
It refuses each image, buffer, set and pipeline of the first water that lights the column, of an opt-in and of
replaced targets, and checks that the frame before it draws again without a creation. One row walks through opt-ins,
sizes and sample counts on both renderers and finds the column copy alive in the same frames.
It refuses the image and the buffer of each field upload, and the sets and triangle pipelines of the first fields, of
other fields and of another bathymetry. The frame before draws again without a creation, and the retry succeeds. One row
loads, unloads, edits, replaces and switches fields on both renderers and finds the same images alive, apart from the
old bathymetry, which native keeps until the frame that read it is done. Another finds the set of a field gone with the
first frame that does not read it.
A replaced slot buffer leaves with the set of a water program that draws nothing in that frame.
It refuses each pipeline and set of the first ground that a view draws, in every program, and the set of each ground
material when the shadow maps are replaced. The maps before stand, and the retry equals the managed renderer.
It refuses the image and the buffer of a first and of another interior field, and each set of a first cut, of another
one and of a cut that ends. The cut before draws again without a creation, except that after a refused end the material
sets are made again, and the retry equals the managed renderer. One row finds the image of each field alive in the same
frames on both renderers, also when the next frame draws no shadow, silhouette or outline.
It refuses each buffer, set and pipeline of the first foliage, with and without motion, of more submissions than the slot
buffer holds and of a slot upload with a buffer of its own. The frame before draws again without a creation, and the retry
equals the managed renderer with its statistics. It also refuses both buffers of a batch upload, which leaves the batch out
of one frame. It refuses the slots, each set and each pipeline of the first plants that cast into the cascades, and the
buffer of the first that a lamp sees. The maps before stand and are not drawn again, and the retry equals the managed one.
Prepared plants repeat these rows with their own programs, and a later view of their first frame equals that frame.
It refuses each image, buffer, set and pipeline of the first ocean and of another shape. The map and the foam of the last
recorded sea stand and it draws again, and the retry equals the managed renderer. It refuses both buffers of a spectrum
upload, and finds the spectrum of a changed sea alive until the frames that read it are done. A record that is refused after the
kernels ran costs nothing, or one step of foam when its command list is submitted. Another row counts submissions and
device drains: a steady native ocean adds no list to its frame, and neither a new spectrum nor a new shape drains.
It refuses each image, buffer, set and pipeline of the first caustics and of a larger atlas. The counts, both atlases
and the pixels of the frame before stand, the live images are the same, and the retry draws. A framebuffer asks neither
backend for anything that could be refused. Two rows submit the list of a record that was refused after it drew the
atlases: a larger pair leaves at once, and the recorded pair reads back only while no refused record drew over it.
It refuses each pipeline and set of the dissolving shadow casters once. A refused cascade route refuses the
record and leaves the atlas for the retry. A refused point caster leaves the lights unshadowed until the request
changes, and so does each pipeline, buffer and set that the skins of point lights need. Both renderers report the same
work.
It refuses each buffer and descriptor set of a skinned load, a view and a displaced view once, checks that the
live objects match those before the load, and loads again. It does the same with each image, buffer and set of a prop, so
a refused part leaves nothing of the parts before it. It also refuses each buffer, set and pipeline of the first
skinned frame, of the first one under ambient occlusion and of one that outgrows the skin buffers, in both skinning
arms, and the light list of a frame where that grows alone. It refuses neither the sets of that frame nor the upload
buffer of a large deformed stream. After each refusal the frame before it draws again without an allocation, and the
retry matches managed. The first frame that writes the motion of skins and the first one that outgrows the buffers of
their last poses go through the same steps. There the frame after a refusal reads the skins of the refused one, and a
refused packet is recorded once more as it is. After a growth no set keeps a replaced buffer alive, also when the other skinning arm draws.
The first frame whose skins cast into the cascades or under a lamp, and the first with more casters than slots, go
through the same steps. A transient atlas refused for a skin is not asked for again until the skins want another number
of rows.
It counts the images and buffers of an admitted mesh, with maps, water or ground, and finds as many on the native renderer
as on the managed one, so no managed copy exists beside them. It refuses each image, buffer, set, sampler and submission of
an admitted upload once, those of its byte ranges and mip chains included. The live images, sets and samplers match those
before the upload, and there are no more buffers, because the device can let go of transfer memory that the refused
submission carried. The reservation comes back once, what stood before draws the same picture, and so does the retry in
its place. An array of 16 MiB or more asks for memory of its own first, so one refusal sends it into a shared block and
two refuse the upload.
The loader lets a submission finish only once something waits for it. With that it holds that the unload of a skin, a
texture, an admitted mesh or a burst of them waits for no device and keeps what the last frame drew through three more.
It also checks that a refused queue withdrawal leaves the earlier frame recordable without
another descriptor allocation,
that a refused ambient occlusion image, buffer, binding or pipeline draws the ordinary frame on both
renderers without a history reset and is held until a resize, another attachment count or a new request,
also when a later view or a second size meets the refusal. On a resolving frame the refusal decides whether
history survives, and both renderers resolve the frame without the request. It also checks
that a failed first capture releases its snapshot and that both renderers fall back to black after
a resize refused at its first image or at its post binding, on a retry at the new size and on a
return to the old one.
The MotionVectors pairs check each frame of keyed rigid movement, camera travel, cuts, origin
rebasing, resize, a repeated render and temporal off and on. The skipped-view cases compare
unprepared, dropped and refused submissions, including motion changes between draw and prepare
and a keyed draw made after a dropped view. A further pair makes the
first preparation throw and checks that its retry applies one camera cut. The dropped-grade cases
drop a second view with HDR off or another look and check that the next view keeps the recorded key
and atlas.
The later-view cases note a second viewport and then drop, refuse, throw or record its draw. They
check the camera aspect, picking, render origin and frame view, and compare the recorded repeat's
own packet and image after a camera and queue change made between `PrepareFrame` and the draw.
A follow camera with an obstructed second view checks that only a drawn view moves its boom. A
camera whose origin setter throws while the first view is prepared or recorded checks the retry
and the next frame. One case checks the typed refusal of a later draw at a size that was not
noted. Two more pairs record two views of one `Begin` into the same open command list, one with
shadows, point lights, bloom, a second grade look, distortion and a wider second target, one with
keyed motion and a frozen crossfade. A third pair resolves the first view and draws a wider second one.
The resolve pairs compare every frame of Display detail at Native, Quality and Performance on the split
and fused entries, with the entry changing between frames and with a capped render size. Fine detail
runs at Native, Quality and Performance over a moving scene, a fence that holds still and then pans
under an outline, key shadows and a wider later view. The count rows sample both details across a
dropped view, a later view and a request made after the preparation, and compare the published counts.
Two rows leave every setting but temporal anti-aliasing and ambient occlusion at its default.
The view rows draw History, Disocclusion, Reactive and Shimmer with both details, with checked and
certified visibility, then a later view and a frame without the resolve, which show their ordinary
image. The Display pairs cover every background, blob shadows, ground decals, the HDR and LDR chains with and without
outlines, and key shadow certificates while shadows turn off and on. State cases record, resize, drop,
refuse or throw a later view, drop or refuse a first view, reset by size, cut, origin and HDR, and stop
the resolve while motion continues. Each frame also compares the recorded entry, validity, certificate,
sharpen, previous jitter and resolve uniforms with the managed renderer. Three temporal goldens run as
native rows, one of them the Shimmer view. The Vulkan fault suite refuses the resolve's descriptor set
and checks that the next frame resolves from the history before it. It also counts the images alive
before and after an outline, a distortion, a distortion quality change, an HDR switch and the resolve
itself, and resolves on a device limited to four color attachments, where both renderers take the fused
entry without the visibility attachment. It refuses each Fine image, pipeline and set. Both renderers
then draw Display history until a resize, a Display request or a stopped resolve releases the hold, and
a frame that is refused releases nothing. One case refuses the set that a later view's targets replaced,
which takes a history the frame was prepared with. Another refuses an ambient occlusion image and a Fine
set in one record, with and without such a history.
The pairs check packet digests, temporal diagnostics, the raster matrix, motion uploads and display
pixels. Native target tests check history across dropped views, refused replacements, scene HDR changes
and detail changes, plus motion buffer retirement and reactivation. They record one prepared packet
twice, also after a refused ambient occlusion request with and without a refused Fine grid, read the lit
mask a resolve stores without the visibility attachment, and refuse a split entry on a device limited to
four color attachments. The allocation fixture checks that warm keyed frames reuse their storage, with
and without ambient occlusion.
The ordinary suite includes the CPU comparison tests and excludes the candidate renderer GPU rows.

`NativeRendererCostDiagnosticTests` prints what a warm frame costs with each renderer on one C++ device: the
CPU time of prepare and record, the native packet call repeated on a prepared frame, and the GPU time where the
device has timestamps. The repeated call finds its storage and caches warm, so it is not the call's share of
prepare. Its crowd rows draw 200 skins and repeat the native run on a renderer that keeps its uploads for a test.
The test checks no time, and its `Diagnostic` category keeps it out of every hosted selection. Run it alone in a
heavy build slot, without a validation layer, with `KE_NATIVE_RENDER_TESTS=1`, `KE_GPU_TESTS=1`
and `KE_METAL_TEST_PROVIDER=candidate` or `KE_VULKAN_TEST_PROVIDER=candidate`.

Paired parity uses one candidate device and two instances of the same scene in one process. The
managed run writes a frame packet for comparison and the native run reads its digest on demand after prepare.
A frame's first view must match digests before native recording. A later view captures its packet
when drawn, so its digests are compared after the draw and before the full-resolution RGBA8 comparison.
Every native frame also compares the published frame statistics, shadow workload and point shadow layout,
and the environment cases compare the key, ambient, fill and horizon colors that atmosphere writes to `Post`.
The packed-image cases compare native prepare output against the managed renderer's actual uploads.
The harness also compares two managed captures on the same device to verify both readbacks and the pixel bar. The
initial bar is 2/255 per channel with at most 0.1% of pixels above 1/255. Failures of the pixel bar
write managed, native and difference PNGs to `KE_GOLDEN_EVIDENCE_DIR` or the default golden evidence
folder. Native golden checks read the same committed grids as the managed renderer on that backend.

The first native frames cover textured rigid meshes, the asymmetric scene with display lines,
perspective edges, both outline modes and the atmosphere-off captures. The display-fill scene uses the
same `scene3d_fill` grid. Paired debug effect cases also compare depth-tested lines and overlapping fills
through LDR, HDR, MSAA, supersampling and temporal upscaling. The alpha-overlap, beam and bloom
scenes use the committed grids with either renderer. Paired billboard, beam and trail cases compare
the packet digest, expanded vertices and pixels, including fogged and temporal frames. The output-route cases also check
the LDR and HDR MSAA grids on the native image, and the directional cases check the shadow map grid and
both cascade grids. A close-up of a 12 cm box 100 km out on X and Z must match the same box at the origin,
and must differ from it when the render origin is switched off. `NativeRendererRosterTests` holds that
every golden 3D snapshot scene has a native row. Its refusal rows cover the asset gap and lit visibility,
which refuse the first recording attempt with the specific `NativeRendererRefusal.FeatureUnported` feature
and report zero recorded passes and draws. The candidate roster also verifies main-pass culling parity and
the final-frame snapshot's two-frame minimum. A golden bake is drawn by the
native renderer too, so it writes the picture that games get.

### Metal provider comparison

Set `legs=metal-native` and `metalImplementation=control`, `candidate` or `both` for a hosted comparison
on `macos-26`. `control` is the Objective-C provider. The default `stock` is the C++ provider that
`Register()` seats, with no provider variable. Pushes, pull requests, merge groups, the weekly schedule and
golden bakes always run it. How much of the suite a trigger runs is in [Shards and tiers](#shards-and-tiers). The
stock provider needs the verified library below in every shard, `projects-1` included.
Each provider runs in its own test processes with `KE_GRAPHICS_BACKEND=metal-native` and the committed
`metal-native` goldens. Control and candidate set `KE_RENDERER=managed` so they compare GPU providers. The
receipt checks the value recorded by each test process. The control runs the full suite, including Cocoa and the
projects of `projects-1`.
The candidate runs the Render and TileEdit comparison cases declared in
`scripts/metal-suite-roster.json`, so its `projects-1` job runs only the Render slice of that shard.

The render shards require the bundled Fine history, frozen resolve history, gather and load bits, materialized
visibility, lock arithmetic and precise vertex cases for both providers, and `projects-1` the orthographic
follow sweep at Native. The roster pins the theory rows so a matching discovery and execution census still
fails if a required case disappears.

For the first textured checker, use `renderTestFilter=FullyQualifiedName~Golden3D_TexturedMesh` with
`bake=false`. The checker uses its regular two frames, readback and 0.01 tolerance.
The candidate reports failures at the operations it still refuses.

The stage job selects a successful same-repository Product CI producer and attempt for the same native
inputs. CI stages its verified `osx-arm64` library for the managed build and the mandatory Jolt physics canary.
The candidate staging step places that same library in the test hosts' RID directories. No-build
test runs use those staged copies. The receipt matches the loaded image's path, RID, ABI and digest
to the qualified asset. It reconciles discovery with the TRX and checks independently declared
oracle rows. Each Metal test host records diagnostics to
a JSON Lines transcript. The receipt matches the host and each required live device to events written by
that sink, including a native or Objective-C provider's device-open diagnostic for each observed device.
Cases sharing a fixture's device each record its use and reference the same device-open diagnostic.
It checks fault entries and requires the recorder's completion status to report successful writes.
The test host configures its armed logging once per process, so a copy of the test assembly loaded into
another load context cannot replace the logger and close the recorder.
Device-free assertions are identified separately.
A skipped case fails a candidate receipt. The two `timestamp_cases` of the roster are the exception, and only
when every device the run observed reports no timestamps, which is the case on the hosted Mac. Their skip names
the missing counters, and a physical Mac runs them.
The receipt identifies the slice that owns a typed refusal. A refusal
remains a failed case even when the device evidence corroborates the unsupported capability.

The launch tier controls the instrument. `push` requires the API debug wrapper, and `deep` requires
that wrapper with shader validation armed. `capture` requires the capture wrapper. The receipt
classifies the Objective-C class held by each observed device to check the tier.

### Metal candidate Cocoa frame fixture

The Apple native test build includes the Cocoa frame fixture. Its CTest rows exercise the
attached view under the Cocoa lease, late drawable acquisition on a real layer, and render
readback from the fallback texture when the layer returns nil. They cover same-size restore, direct
expose, and nested delivery of each observed Cocoa notification. A worker completes its write after a nested resize arrives and before
publication. The boundary skips its old drawable and the extent stays where the caller left it. A host
resize, notified or polled, changes the extent only when it is forwarded as a pixel request. A
backing-scale change renews the drawable and the layer's contents scale at the same extent, and a
colour-space notification only invalidates the acquisition in flight. Repeated invalidation checks
that a pixel request still applies while host metrics are unstable, and that mixed bounds and scale
never reach the layer. An interrupted open-time sample takes the extent from the first stable sample
at an owner boundary. Until then an unchanged notification cannot reopen acquisition, and an
oversized sample refuses the boundary without blocking a later valid one.
Another case covers an acquired texture with the wrong pixel dimensions. They check owner-thread close during worker acquisition,
synchronous present callbacks and notification-driven sampling, then retry close after the host
call returns. A writer paused at admission verifies that a winning
close prevents entry to the layer. A resize can race a worker
binding the borrowed framebuffer. A resize requested during present excludes the next acquire
until the new extent applies. A shared event holds a later writer while the earlier present
completes on the same queue. Run
`MetalCandidateWindowFrameGpuTests` with `KE_GPU_TESTS=1`, `MTL_DEBUG_LAYER=1` and
`KE_METAL_WINDOW_FIXTURE_LIBRARY` set to the Apple build's `libkhaoz_gpu_window_fixture.dylib`.
Configure that build with `KHAOZ_NATIVE_DOMAINS=gpu;platform;render`, because the SDL rows run on the vendored
SDL3 and the scene rows on the native renderer, both linked into the fixture.
A fresh process enters the managed candidate on the
AppKit main thread. For the fixture-owned layer, a command buffer proxy forwards the Metal present
call and records the drawable and queue used for scheduling. Independent GPU gates distinguish the last writer's
render completion from present-buffer completion. A separate retirement gate holds the exact
drawable past both completions and lets a newer drawable retire across a resize. The rows also compare exact split and unsplit
bytes, apply coalesced resize and VSync while an old present is in flight, and resize a real
AppWindow. On the hosted Metal full suite, both legs run the Cocoa window contracts in separate
candidate processes. The public entry point opens a borrowed Cocoa window against a GPU product
binary built alongside the window fixture, independently of the hosted physics stage. A Product CI
call takes both dylibs from the `Build: native-osx-arm64` that made its stage, which builds every
shipping domain, in the same run or in the one that a retained stage comes from.
`scripts/metal-window-fixture.py` reads that run from the receipt of the stage, or from the
inventory when a library run took the stage over, and checks artifact ID and digest against the log
of the build, as the stage lookup does. The pair lasts as long as the stage, seven days. A direct
dispatch, or a call whose build has no pair, builds it in the part that runs the contracts, and no
other part waits for it. The hidden
Silk `AppWindow` starts at its open-time backing pixels, forwards
the Silk framebuffer resize, advances the presentation sequence and reads back the resized
fallback texture through the fixture. The SDL resize row does the same on a leased platform window.
The SDL close row holds GPU work, checks that the unfinished close keeps the window and its lease,
then closes, checks that the window is gone and opens another in the same process.

`Test: Metal Cocoa window contracts` runs every candidate window and capture test in two processes and
requires each result on each leg. The first process has the API debug layer and reads
`window_qualification` in `scripts/metal-suite-roster.json`. The second reads `window_capture`, the GPU
traces of a present. It has `MTL_CAPTURE_ENABLED=1` and no debug layer, because the capture displaces that
layer. Two trace tests are on both lists, since without a capture they check that an arm starts nothing. The
other three say so in a visible skip. A test with the `MetalWindowQualification` category that is on neither
list runs nowhere, because the shard that has this step leaves the category to it. Both TRX files are under
`metal-window-contracts/` in the `metal-suite` artifact of a paired run and in `shard-trx` of a stock run.

### Native 3D scenes in a window

Two groups of rows draw the same scene with the managed and the native renderer through the same `AppWindow` and
compare the frames they read under the paired bar. The rows below run on the C++ Metal device.
The [Vulkan window-system probe](#vulkan-window-system-qualification) runs the same game on Vulkan.
`NativeRendererWindowFormatTests` also covers the BGRA8 window format offscreen on both backends.

| Host | System window | Drawables | Rows |
| --- | --- | --- | --- |
| `layer` | None. The fixture's own `CAMetalLayer` behind an `AppWindow` | Real ones that rotate, never composited | `ANativeSceneInAWindowMatchesTheManagedOne`, `AGameWithoutASystemWindowDrawsNativeLikeManaged` |
| `silk`, `native` (SDL), hidden | Yes, never shown | None. A hidden window draws into the device's own texture | `ANativeSceneInAWindowMatchesTheManagedOne` |
| `silk`, `native` (SDL), visible | Yes, shown | Real ones, handed to the system for display | `AGameInAVisibleWindowDrawsNativeLikeManaged` |

A custom native 3D host calls `Scene3D.PrepareFrame(width, height)` before opening the command list and
binds the window framebuffer again before drawing subsequent passes. `GameApp3D` handles preparation and
`Render3DSurface.Render` binds the framebuffer again for its caller.

The first row runs seven scenarios per host: three frames in a row with a clipped 2D pass on top, a window whose host
does not clear, a resize to larger and to smaller, a frame that is prepared and never recorded and one that is neither,
a `Render3DPreview` drawn by the 2D pass, scenes disposed unused or with their last frame in flight, and a window closed
with a live scene. Each frame that is read has to have a drawable on `layer` and none in a hidden window. The game rows
run `GameApp3D` through `AppWindow.Run` for 120 frames with a HUD, a preview and a resize, and compare three frames that
a capture tap reads. The first frame after a resize still goes into the old extent on both renderers, because Metal
applies a new extent with the next present. The resize scenario requires that order of extents. Its HUD stands on eighths
of the frame and its sizes in points divide by eight, so the HUD fills whole pixels of the old extent too, both on the
hosted Mac with one pixel per point and on a Retina display with two.

The visible rows show a window for a few seconds and can take the focus, so they need
`KE_METAL_VISIBLE_WINDOW_DIR`, the absolute path of a folder. They write their captures and a `result.<host>.json`
there, with the drawables the run got, the frames it handed over and the time at which the system says it showed the last
one. Only that time proves a frame on the display. The rows do not judge it, because the system reports it late or never.
The window has to stay uncovered on a display that is awake, or the run stops at the first frame it reads without a
drawable. The hosted window contract step sets the variable and requires every row above.

### Metal Cocoa window-system probe

Select `legs=metal-window-system-probe` in the GPU workflow to check the hosted macos-26
profile. The probe opens a real Cocoa window on the AppKit main thread and attaches a
tracked CAMetalLayer for the Objective-C control. Each of two window lifetimes must produce
the known-color readback and a presented handler for the same drawable with a positive
presentation timestamp. The probe pumps AppKit between a bounded number of frames and
records whether each drawable's handler returned a positive timestamp, returned zero, or
had not run by the end of its observation window. The receipt records window visibility,
screen and session state, layer geometry, the device class, the validation tier, and the
last reached operation. Hosted macos-26 has scheduled attached-layer frames with zero or absent
presented timestamps. Its qualification covers acquisition, recording, scheduling and readback.
Positive displayed presentation is checked on physical macOS after the fresh layer's first
drawable. On a visible, active Retina window the compositor dropped that drawable for both
the C++ candidate and the Objective-C control, with and without a capture request.
[Hosted probe run](https://github.com/APKiwiOrg/KhaozEngine/actions/runs/47866428623)

### Metal physical Cocoa checks

On physical Apple Silicon with a Retina display, build
[`MetalWindowSmoke`](../native/probes/window-system/managed-metal/MetalWindowSmoke.csproj) once from
the root of the candidate worktree. The build copies the verified native library beside it. Its
directory must be an absolute path.

```sh
dotnet build native/probes/window-system/managed-metal/MetalWindowSmoke.csproj -c Release --no-incremental -p:KhaozNativeLibPath=VERIFIED_LIBRARY_DIRECTORY
```

Set `KE_WINDOW_PROVIDER` to `silk` or `native`, and set `KE_GRAPHICS_BACKEND=metal-native`,
`KE_METAL_REQUIRED=1` and `MTL_DEBUG_LAYER=1`. Then start that built executable four times for each
window host. `dotnet run` builds again and marks the smoke as unqualified. Pass
`cpp retina-resize RECEIPT_DIRECTORY` and `cpp in-flight-close RECEIPT_DIRECTORY` in separate
processes. Use `managed` in place of `cpp` for the Objective-C control. Leave the smoke window
visible and unobscured. It moves the window when a connected display has a different backing scale.

Both hosts run the same scenarios with the same witness and checks. The receipt reads its host and
route from the opened window. The run stops when they differ from this table.

| `KE_WINDOW_PROVIDER` | `windowHost` | `windowRoute` for `cpp` | `windowRoute` for `managed` |
| --- | --- | --- | --- |
| `silk` | `silk` | `borrowed-handles` | `borrowed-handles` |
| `native` | `sdl` | `platform-window` | `borrowed-handles` |

File names are the same on both hosts, so give each host its own receipt directory.
[Gate 3](#gate-3-receipt) takes the stock host's set only. Check a set with the commit the smoke was built
from. A receipt from the other host is refused with `WINDOW_HOST` and one on the wrong route with
`WINDOW_ROUTE`.

```sh
python3 -B scripts/check-metal-window-receipts.py --host sdl --receipts RECEIPT_DIRECTORY --library VERIFIED_LIBRARY_DIRECTORY/libkhaoz_native.dylib --commit COMMIT
```

Both providers wait until the window is shown before presenting. Each qualification scenario
waits until its app is active and its key window is occlusion-visible on a screen, the state Gate 3
requires. It then presents one settle drawable immediately before its first measured capture on that
window. This happens after the initial Retina move and on each new window in the close scenario.
macOS activates the app some time after the request, and working in another app can withhold it. The
run stops when the state is not reached within 10 seconds, and its error names the last sample. The
control applies a pending resize and capture request after that present, so the settle texture can be
framebuffer-only. The receipt's `settles` list records the phase, window state, drawable identity,
callback and whether the one-second handler wait expired. A zero time or a missing callback on this
drawable is diagnostic. Every measured capture still requires a matching callback with a positive
time, matching geometry and the expected pixels. Resize and backing-scale changes on the same window
get no extra settle frame.

- The Retina receipt requires matching point, backing-pixel, framebuffer, layer and drawable
  geometry, a uniform known-colour capture, and a callback for the exact drawable with positive
  presented time. It records the first measured frame, the resize and the separate backing-scale
  change when the connected displays can produce one.
- The close receipt identifies a scheduled drawable held by a Metal shared event. For the
  candidate, the first dispose refuses new work and leaves the hidden Cocoa host and its layer
  connected while retirement is pending. Release the hold through the probe, witness matching
  retirement, retry on AppKit main, and verify that the engine-created layer detached. The
  Objective-C control records the live attachment at the entry and end of its blocking queue drain.
  Its receipt marks retirement unqualified if the drain ends without evidence that the matching
  drawable retired under that live attachment. Disposal must refuse a present and leave the view's
  layer installed. A fresh window must display and capture a new frame.
- A pass requires exit zero and a complete JSON receipt with the requested provider, loaded
  library digest and ABI, GPU registry ID, and Metal debug device. Keep the console output with
  the receipt for API validation. An aborted or timed-out run leaves the last failed checkpoint.
- When the run ends, `assemblies` records the source commit and SHA-256 of `MetalWindowSmoke` and
  every loaded KhaozEngine assembly. The commit comes from each assembly's informational version.
  The smoke's build appends `.unqualified` to its own commit unless git reports no changed or
  untracked file and a Release build rebuilt every engine project. Gate 3 refuses that receipt. The rebuild
  matters because restoring an edited source with its old file time leaves the edited assembly in
  place. Ignored files do not count.

For timestamp diagnostics, pass `cpp present-times RECEIPT_DIRECTORY` or use `managed` to compare
the control. The probe waits for an occlusion-visible window on a screen, then attempts 12 presents
without a settle frame so the first attempt records startup. It records a callback or timeout for
each attempt. Both providers already start alike, so `--unprimed` is invalid. These options apply
only to `present-times`.

- `--no-capture` skips the swapchain copy request. Compare both providers with this flag, then
  repeat without it. The candidate's empty owner boundary refreshes visibility and applies any
  capture request before acquiring its first drawable. The control applies the request after
  scheduling that drawable.
- `--validation-off` requires `MTL_DEBUG_LAYER` to be unset. The receipt reports the actual device
  class. The diagnostic filename includes provider, validation and capture request.

`layerTrace.events` records the layer setters, `nextDrawable` and `presentDrawable:` in order.
`at` uses the same monotonic seconds as the visibility samples. Frame 0 covers setup,
frames 1 to 12 match the attempts, and frame -1 covers close. A setter before
acquisition carries that frame's drawable ID. A null ID means no drawable was associated with the
event. `layerTrace.firstAcquire` pairs the first texture's framebuffer-only flag with the model
and presentation trees sampled just before acquisition. A missing presentation copy is null.
Acquire and enqueue samples come from AppKit main. A callback away from AppKit main
carries the latest timestamped owner sample and its own observation time. Display IDs identify
the screens, and a refresh rate of zero means the display mode supplied no rate.

### Vulkan window-system qualification

The dispatch-only [window-system probe](../.github/workflows/vulkan-window-system-probe.yml) uses the
following window systems and pinned software ICDs. The Linux probe and packed window jobs share
[the same installer](../native/probes/window-system/setup-linux.sh). The runner's archives supply
window dependencies and a fixed snapshot supplies the verified Vulkan packages.
The native probe verifies surface admission and matching
present completion. Each row also requires a matched `AppWindow` receipt from the managed control
and the C++ candidate on each of its two window hosts before it qualifies for application use.

| Window system | Hosted desktop | Pinned software ICD | Application hosts |
| --- | --- | --- | --- |
| X11 | Ubuntu x64 and arm64, Xvfb | Mesa lavapipe 26.2.4 | Silk.NET GLFW and engine SDL3, Xlib |
| Wayland | Ubuntu x64 and arm64, Weston nested on Xvfb | Mesa lavapipe 26.2.4 | Silk.NET GLFW and engine SDL3, Wayland |
| Win32 | Windows x64 desktop | Mesa lavapipe 26.1.5 | Silk.NET GLFW and engine SDL3, HWND |
| Win32 | Windows x64 desktop | SwiftShader 5.0.0.1 | Silk.NET GLFW and engine SDL3, HWND |

Each lavapipe profile also runs the shared 3D game through `GameApp3D` and `AppWindow.Run`, with the managed and native
3D renderers on the C++ Vulkan device and both window hosts. The `VulkanWindowSmoke --scene` mode records the renderer
that drew every scene and preview frame. The public capture tap copies three frames before and three after the resize
from the swapchain and converts the reported BGRA8 or RGBA8 format to RGBA8. Each capture requires an accepted
Vulkan present for that frame at the expected extent. The checker verifies scene content outside the HUD and preview,
then matches packet digests before comparing captures across renderers and hosts. It allows up to 2/255 per channel
and at most 0.1% of pixels above 1/255. Scene qualification requires a verified Product CI stage, all four runs
on every lavapipe profile and zero synchronization validation errors through close. Without that stage the probe
builds its own library, draws and compares the scene as well, and fails with `unverified-stage`. SwiftShader is left
out for its speed alone: with either renderer it needs about 2.4 seconds for a frame of this scene under validation,
and its pictures were equal in a run of all four processes. The artifact
contains the per-frame receipts, raw RGBA captures, paired statistics and process logs.

Each profile runs four device comparison `AppWindow` processes under the same session and pinned ICD, one per provider and host.
`KE_WINDOW_PROVIDER` selects the host. On Silk both providers borrow the native handles. On SDL the managed control
uses the window's native handles and the C++ candidate leases the platform window. The engine's SDL host is the
vendored SDL3 linked statically in `khaoz_native`. The two standalone native probes run a separate provisioned
SDL3, from the runner's archives on Linux and a pinned SDL release on Windows. Weston runs nested under Xvfb to supply
a seat. The bundled GLFW crashes during startup on compositors without one. Wayland clients receive
only the Wayland socket. With an X display beside it the SDL host would take X11, because Weston offers no window frames.
[GLFW issue #2517](https://github.com/glfw/glfw/issues/2517)

The required `VulkanNative_follows_an_SDL_window_through_its_life` replay shows and resizes an SDL window,
enters and leaves both fullscreen modes, minimizes it and restores it. The replay checks that Vulkan marks
the drawable unavailable while minimized and that the live framebuffer matches the restored size.

The job `Test: native-managed-win-x64` of Product CI enables the replay with `KE_WINDOWS_VULKAN_TESTS=1` and installs
[pinned lavapipe](#windows-vulkan-leg). Visible steps must advance the present count. The completion record
written after close names the active adapter and driver, which the result checker verifies against the pin.

Stage the branch in Product CI before dispatching the probe. Each hosted application job resolves its verified
RID part for the committed native inputs. Both receipts must match the expected checkout, ABI, loaded library digest
and pinned driver. A local diagnostic build can exercise the same path. Qualification requires the verified stage.
The comparison records instance and device features, captured pixels and an accepted present for each designated frame.
Each provider must report the KHR or EXT swapchain maintenance extension it enabled. The queue idle fallback both
providers have is for older drivers and cannot qualify on the pinned profiles. On Linux a separate C++ pass per
session hides the extension from the pinned driver and proves that fallback through a resize, borderless fullscreen,
the return and close. Its `present-idle` receipt is no qualification evidence.
The checker compares the active mode against the supported modes of that generation, including the preference for mailbox or
immediate when VSync is off. Silk keeps the borrowed host live through final GPU close.

Each receipt names its window host and GPU route. The host comes from the running window. For the route the smoke
asks for a second lease on the open window, which is refused only while the GPU holds the first. The checker refuses
a receipt from another host or route, so an SDL row cannot pass on Silk or on borrowed handles. Both SDL receipts
repeat the Silk steps and checks and add these:

- The close starts with unfinished GPU work after a queued present. The smoke submits buffer copies once the last
  present returned, reads their fence and disposes the window directly after. The checker requires the copies
  unfinished at that read, a close with no validation errors and a window the platform reports destroyed. The copies
  are sized to finish inside the one second the C++ close waits for submitted work.
- The receipt records whether the last frame's own submission had finished when its present returned, because a
  software driver can finish it inside that call. The row therefore proves nothing about an unfinished present. The
  native test `WindowFrameCloseRetainsTheWindowWhenPresentDrainIsInconclusive` holds a present open and proves that
  close.
- A second `AppWindow` opens in the same process after the first one closed, presents one verified frame and closes
  the same way.
- The C++ candidate records the swapchain generations each step costs, counted until 30 more frames are presented. The
  initial show, a resize, a restore and a return from minimized each cost 1 or 2, because the system can deliver the
  expose in a later pump. The VSync change moves nothing on screen and costs exactly 1. Another 30 presented frames
  with no change cost 0. The SDL host does not report its exposes, so the receipt has no count of them and an expose
  in the idle stretch fails the row.

A missing, crashed or refused SDL run fails its profile like a Silk one.

The managed smoke reads the latched device loss after disposal returns or throws, including after
a failed frame. A frame failure occupies `error`, any latched loss records its first Vulkan call
and numeric result in `deviceLoss`, and a disposal exception goes in `cleanupError`. For a close-only
failure, `error` carries the device loss or disposal exception, and `cleanupError` carries any
disposal exception that accompanies the loss. Each failure prevents qualification.
Win32 also requires observed iconification and a real present after restore. Xvfb without a window manager and Weston supply no portable iconification witness. The job
records that gap and relies on the native fixture for zero extent and same-size restore. Display
refresh changes, per-monitor DPI and scale changes, hardware ICDs, fullscreen and display reconfiguration
still require physical desktop checks.

The smoke's `--physical` mode logs logical and framebuffer size, monitor, VSync and window mode. Run it on
the target desktop with its actual window-system tag and hardware ICD. Use V to change VSync, Space to
change colour, F11 to toggle borderless fullscreen and Escape to close. Move the window between physical
monitors or change the display's refresh or scaling while it runs. Record the active driver, adapter and
validation state with the receipt. [Vulkan host lease and support boundary](../KhaozEngine.Gpu.Vulkan/README.md#the-c-backend)

### Desktop startup qualification

The internal, non-packable `KhaozEngine.Gpu.Qualification` assembly starts a device in two ways.
`StockStartup` uses the engine's own registration and selection, as a game does. It refuses a process with
`KE_GRAPHICS_BACKEND` set or a provider already registered.
`CandidateStartup` registers the C++ provider in
the existing GPU API slot before the first device or support probe. Set `KE_GRAPHICS_BACKEND` to
`vulkan-native` or `metal-native` and call `CandidateStartup.RegisterPinned()` at process startup.
An existing registration retains its slot. A later explicit registration also takes precedence.
Use `OpenHeadless()` for a headless device or pass the normal hidden `AppWindow` constructor to
`OpenWindow()`. Both take the ordinary environment-pinned creation route. The window mode enables
Vulkan presentation and uses Metal's borrowed Cocoa route with `KE_WINDOW_PROVIDER=silk`.

[`DesktopGpuStartupSmoke`](../native/gpu-smoke/startup/DesktopGpuStartupSmoke.csproj) accepts
`headless` followed by the JSON report path. A qualified start exits 0 after checking
the registered provider object, exact device type, managed and native API, and environment selection. The report
records the managed assembly identities, runtime mode, adapter identity and reported capabilities.
It records the Vulkan layer's armed state and startup error count. Metal reports the actual device class and
validation arming. The Metal runtime reports validation diagnostics through its own output, so the startup
receipt leaves its error count empty. A validation profile that fails its startup check writes the evidence
and exits 1.
It gets the native module path from the validated handle on Windows and the ABI export address
on Unix, resolves the canonical path and reports the image's SHA-256 and both ABI versions.
A typed creation refusal exits 2 and reports its exception family, reason and identifiers, including
the native loader cause when present. For `OpenWindow()`, an offscreen driver with no presentation
handles reports `NativeWindowHandleException` with `NoNativeHandles`.

The [packed startup refusals](#packed-startup-refusals) and
[window profiles](#packed-desktop-window-profiles) qualify the hosted startup cases. Each runs in a fresh
process from the packaged feed. Gate 3 requires them by the names below.

| Startup case | Required `desktop-packed` check |
| --- | --- |
| Unsupported runtime on `linux-musl-x64`, through both the Vulkan wrapper and the native gate | `refusals/unsupported-rid` |
| X11 window on a loader without a driver | `refusals/missing-driver-window` |
| Windows session where only Direct3D 11 opens, with its WARP control device | `refusals/d3d11-only` |
| Adapter that opens headlessly and refuses X11 presentation, with per-adapter findings | `refusals/presentation-refused` |
| Vulkan window on Win32, X11 or Wayland with armed validation and zero errors | `window/win32-*` and `window/linux-*` |

### Dedicated hosted headless qualification

Dispatch Product CI on the integration branch first. When it succeeds, dispatch these
`cross-platform-gpu.yml` routes on the same branch and commit. Set `productCiRunId` to the
successful Product CI dispatch run ID for both headless Vulkan routes. The Vulkan stage job
authenticates that run and attempt, then requires the package checkout and RID stage to match
the dispatch commit and tree.

| `legs` | Runner | Evidence |
| --- | --- | --- |
| `vulkan-headless-linux-arm64` | `ubuntu-26.04-arm` | Both Vulkan providers on pinned lavapipe against an ARM64 managed reference |
| `vulkan-headless-windows` | `windows-latest` x64 | Both Vulkan providers on pinned Windows lavapipe against a managed reference |
| `metal-packed-macos-15` | `macos-15` ARM64 | Headless C++ Metal from the exact Product CI Native package |

The routes each have their own run group and select full qualification. Vulkan uses the existing
strict shards and sync subset. Each shard builds the managed suite once and launches the providers
in separate processes on the same runner. Both set `KE_RENDERER=managed` so qualification compares the GPU
providers. The packed Windows Vulkan golden comparison uses the same renderer for both providers. Both providers
must have clean validation, a complete
discovery and TRX census and passing required rows. The rest shard also requires the provider probes
and candidate contracts. Each case must match the control outcome, including the approved skip
reason or the failure type and assertion details. The failure details include failing golden cells
with evidence paths excluded. A roster entry can approve a provider-specific skip by assembly,
method and reason when the other provider passes. Required rows must pass on both providers.
The paired receipt lists matched failures and approved provider skips. A candidate-only failure,
unapproved skip or missing row rejects qualification. The committed Vulkan grids are the Linux x64
reference contract.

The reference job on each hosted Vulkan platform records the managed control's outcomes and writes
a complete grid set into scratch. Both suites use the frozen grids from that platform. The reference
keeps the actual bake receipt even when a non-required assertion fails. Each shard verifies the
grid inventory, source tree, driver profile, manifest SHA-256 and bake receipt SHA-256 before
comparison and again when writing the paired receipt. For Vulkan tests, `KE_VULKAN_GOLDEN_REFERENCE`
points to the grid directory. The reference job sets `KE_VULKAN_GOLDEN_RECORD=1` with that directory
to write the scratch grids. The paired suite uses the directory for comparison with recording disabled.

The ARM64 headless job installs the pinned Vulkan runtime packages. If the Ubuntu snapshot
cannot serve them, the installer tries the same versions from Ubuntu's signed ports archive.
The loader, ICD, layer and original manifest hashes must match before qualification starts.

The headless driver is lavapipe 26.0.3 with LLVM 21 on ARM64 and 26.1.5 with LLVM 22.1.8 on Windows. Do not move
either to Mesa 26.2.4, 26.2.5 or 26.2.6. That lavapipe writes a pipeline cache header of 32 bytes and reports 20,
so no Vulkan device can save its cache and the pipeline cache tests fail. Mesa brought this in with
[ec071eb2](https://gitlab.freedesktop.org/mesa/mesa/-/commit/ec071eb25d7fd923e836569277da6c5e81030444) and fixed it
in 26.2.7 with [2e189872](https://gitlab.freedesktop.org/mesa/mesa/-/commit/2e1898729c9cb2c614e2027f61c2fc4702d200a6).

The elevated Windows loader selects the pinned ICD and validation layer through the 64-bit
registry. The bake and each Windows suite shard require a loader witness for both manifests and
libraries. Each job restores the previous registry values after the command and archives the
witness log. The candidate uses the qualified stage in `vulkan-headless-native-<rid>`. The
`vulkan-headless-<rid>-<scope>` bundles retain provider receipts, audit evidence and TRX.
Each scope agrees on the driver, loader, layer, candidate library and frozen reference identity.
Windows render shards take the hosted maximum of 360 minutes, because one has taken 291 minutes for both
providers on a slow host.

The Windows route has a slice table of its own, `vulkan-headless-windows` in `scripts/gpu-test-shards.py`, with
13 render shards. The ARM64 route uses the table of the Linux x64 leg, which has 11. The Windows table is
balanced for both providers under `strict`, from four runs with the speed of each host taken out. A slice then
takes 128 to 133 test minutes. The Linux table put 206 on its longest slice. Hosts have differed by 0.6 to 1.5 times, so a run can still take longer. The three longest sweeps of
`TemporalFollowPhaseGpuTests` have one method per history detail for this table, because a slice holds whole
methods. Scope hands the table's name to every job of the route as `VULKAN_SUITE_LEG`.
Each test host writes its validation pump record when its test assembly finishes. The test platform
ends the host process soon after the session closes, and on Windows a record written at process exit
was lost in some shards, which the receipt reported as missing validation teardown.

#### Windows page heap diagnostic

A native fault in the managed control's test host can surface far from its cause. Dispatch
`cross-platform-gpu.yml` with `legs=vulkan-headless-windows` and `vulkanHeapDiagnostic` set to the
render shards to examine, such as `render-10,render-12`. `renderTestFilter` narrows them. This
dispatch takes the newest successful Product CI stage with the checkout's native inputs.
Its `CI passed` verdict requires a successful scope and page heap matrix and reports
the result as diagnostic only. Qualification still requires the normal dispatch and
its paired receipts.

Each shard runs the managed control twice, each time on its own runner, with the page heap armed
for `testhost.exe` through Image File Execution Options. Windows Server 2025 gives each block its own
pages in the `standard` job as in the `full` one. A memory access faults when it reaches a protected
page, and a smaller overrun is found when the block is freed. Both collect a full crash dump with
`--blame-crash`. The dumps stay on the runner.

`scripts/windows-page-heap.ps1` then reads each dump with `cdb` and writes the report to the
`vulkan-headless-page-heap-<heap>-<scope>` artifact and the job log. A .NET crash dump has no
exception stream, so the script takes the fault context from the `KiUserExceptionDispatch` frame.
The report holds the exception record, the heap block it is about with the stack that allocated or
released it, the native stack of the fault, then every thread and the loaded modules. It leaves out
registers and memory, because the log and the artifact are public. A dump with neither an exception
nor such a frame has only its threads and modules. Read the native stack before the managed one. The runtime's fatal error text can name an
earlier P/Invoke than the native call that faulted. It named `malloc` for the fault this route
found, which was the managed provider resolving an entry point through a destroyed device inside
the Vulkan loader.

#### Packed Metal smoke

`metal-packed-macos-15` requires a Product CI package produced from the same integration tree.
The smoke runner packs each managed project from its own full target framework build. Its
receipt identifies the producer run and attempt, uploaded package and stage, Native and
Metal nupkg digests, and the app-local dylib loaded by the candidate. The clean consumer links
to the exact Native package, opens a validation device, compiles Metal shaders, draws a
triangle, reads all 16 pixels as exact green RGBA8 and disposes with no device loss.

#### Desktop qualification feed

Create the feed from a clean checkout at the commit of a full Product CI branch dispatch. Use a
successful attempt with the native builds, pack and tests completed, and run the producer while
its artifacts are retained. The output directory must be new and outside the checkout and shared
`local-feed` directories.

```sh
python3 -B scripts/qualify-desktop-feed.py --run RUN_ID --attempt ATTEMPT --branch BRANCH --output PRIVATE_FEED
```

The producer takes exactly the `osx-arm64`, `win-x64`, `linux-x64` and `linux-arm64` stages
from that attempt. It checks each artifact ID and transport digest against its successful
producer's job log. It compares the assembled stage with the pack job's inventory and validates
the uploaded `KhaozEngine.Native` nupkg and archive receipt against that stage. The cumulative
pack runs once in a clean snapshot of the same commit with an explicit private `KHAOZENGINE_FEED`.
Use the same .NET SDK as the pack job to reproduce the overlapping package contents.

The output publishes only after all checks pass. It contains one nupkg per engine package at
the pinned version, the four-RID `inventory.json` and a `manifest.json`. The manifest records
the checkout commit, repository and native input trees, native ABI, domain set and inventory
SHA-256. It records the repository, workflow, branch, run and attempt, each stage and package
artifact's upload job, ID and transport digest, the measured ZIP length for each stage,
the native pack job's SDK version, and the ID, version, filename, SHA-256 and
origin of every nupkg. The Native entry uses the uploaded Product CI bytes. Managed entries
come from the cumulative pack and have no separate upload IDs.

Manifest schema 2 records the uploaded and cumulative-pack nupkg digests and comparison
outcomes for Native, Physics and Physics.Jolt under `package_comparisons`. If the ZIP bytes
differ, the producer compares the uncompressed contents by entry path. It accepts ZIP
container differences when every entry and its contents match. It refuses differences in
members or their contents. Physics and Physics.Jolt in the feed come from the cumulative
pack, with their Product CI digests retained in the comparison records.

The feed requires the Metal and Vulkan adapters, Gpu, Windowing, Render3D, the packaged Jolt
smoke root and their engine dependency packages even when no produced nuspec names one of
those packages. The required set is declared in the producer. Each required package must
carry its named managed assembly under `lib/net10.0/`. The GPU adapters must both pin
the exact Native version, and every in-engine dependency must be present at the feed's version.

On refusal, the producer exits 21 and writes a final JSON diagnostic with `reason` and
`identifiers` to stderr. A wrong attempt (`KHAOZ_FEED_WRONG_ATTEMPT`), mixed run
(`KHAOZ_FEED_MIXED_RUN`), wrong branch (`KHAOZ_FEED_WRONG_BRANCH`) or stale checkout or
tree (`KHAOZ_FEED_STALE_TREE`) identifies the selected and observed provenance. Wrong RID
(`KHAOZ_FEED_WRONG_RID`), partial stage (`KHAOZ_FEED_PARTIAL_STAGE`) and extra assets
(`KHAOZ_FEED_EXTRA_ASSETS`) identify the affected RIDs, jobs or paths. A same-version
substitution (`KHAOZ_FEED_SAME_VERSION_SUBSTITUTION`) identifies the package, archive digests
and differing members when the repack contents differ. Missing required packages or
assemblies report `KHAOZ_FEED_MISSING_ASSETS`. An output inside the checkout or either
`local-feed` reports `KHAOZ_FEED_PRIVATE_FEED`. An existing output path reports
`KHAOZ_FEED_OUTPUT_EXISTS`.

#### Packed desktop GPU cells

Dispatch `cross-platform-gpu.yml` with `legs=desktop-packed`, `productCiRunId` and
`productCiAttempt` from a successful full Product CI dispatch on the same commit.
`desktop-feed` produces one qualified feed and hands its manifest digest and archives
to every GitHub-hosted headless, refusal, window, golden, Showcase and size job.
The packed consumers set `DisableImplicitLibraryPacksFolder=true` on the SDK command
because the SDK can append its local `library-packs` folder even after NuGet.Config clears
inherited sources. Restore must list exactly the qualified feed and nuget.org.

Product CI compiles the packed-only sources against project references, so renaming an engine member
they use fails the pull request. The `compile-packed-*` roots in
[`ci-projects.json`](../.github/ci-projects.json) build one project per configuration under
`native/gpu-smoke/packed-*`: the headless, window and refusal smokes, the golden identity check, and the
Showcase head with its private helper. The smoke projects import the packed cells' own project file. The
other three repeat what `packed_gpu_golden_build.py` and `packed_gpu_showcase_build.py` generate, so change
both together. These projects only compile. The packed jobs never copy or build them.

| Job | Runner | GPU profile |
| --- | --- | --- |
| `gpu-packed-osx-arm64` | `macos-15` ARM64 | C++ Metal with API validation |
| `gpu-packed-win-x64` | `windows-latest` x64 | C++ Vulkan on pinned lavapipe and the validation layer, selected in the 64-bit registry |
| `gpu-packed-linux-x64` | `ubuntu-24.04` | C++ Vulkan on the pinned x64 lavapipe profile |
| `gpu-packed-linux-arm64` | `ubuntu-26.04-arm` | C++ Vulkan on the pinned arm64 lavapipe profile |

Each job publishes and runs separate headless Release JIT and NativeAOT cells. Each
cell starts with an empty NuGet cache and SDK home. Every `KhaozEngine.*` package
restores from the qualified feed at its exact version. Public SDK packs and external
dependencies use nuget.org. The runner checks the cache origins, nupkg digests and
resolved assets before publishing without restore. It verifies the cached and published
native notices against the authenticated package member. The JIT process uses a runtime-only
host. NativeAOT runs the published executable directly. Neither launch uses native
library path overrides or player-side build or shader tools.

The schema 1 receipt records the pinned provider, device and assemblies, process
architecture, dynamic-code status, and the loaded native module's path, SHA-256 and
ABI. The GPU proof requires the packaged `scaledCopy` shader's exact green 4 by 4
render, a compute dispatch with readback value 17, completed fences for both operations
and disposal, including Vulkan validation errors delivered while the device closes.
A device that reports timestamps unavailable must refuse timestamp pool
creation with the typed reason. Each mode also checks the structured results of a
substituted native image, a missing compute witness and a fresh process with a
qualification-only mismatch provider registered in the pinned slot. That process
returns the typed `WrongProvider` reason, pin and both provider identities.
Per-RID artifacts keep the restore, publish, startup, asset and negative receipts.

The NativeAOT cells treat trim and AOT diagnostics as errors. The C++ Vulkan and Metal
backends use source-generated JSON for their graphics pipeline witnesses in both modes. The Vulkan
backend reads pipeline compiler reports through the same source-generated context.

Vulkan headless cells request `On` (`KE_VULKAN_VALIDATION=1`). The receipt compares the
parsed mode with the device diagnostic configuration and checks arming and errors separately.
The packed window cells request synchronization validation. Product CI requests `Sync`
on the textured draw and its sanitized repeat, and `Strict` on the paired sanitizer renderer.
The Linux native package smoke has separate headless SDK JIT and hosted NativeAOT steps.
Both must run on each Linux RID.

#### Packed startup refusals

The `gpu-packed-refusals` jobs use separate runners from the successful GPU cells. They
restore and publish the same feed into clean JIT workspaces. Every probe runs in a new
process. Its record carries the launch session, feed digest, runtime RID, package version
and loaded library digest and ABI when loading is possible. Each session binds the Native
nupkg and published image to the manifest, the raw receipt digests and the exit codes.

Linux x64 exercises a missing loader, a loader with no compatible ICD, and lavapipe with
the test loader's adapter rejection enabled. The loader without an ICD runs once headlessly
and once with an X11 window, because it also lists no window extension. The last case
requires named rejected adapters and matching reasons. The host processes must have distinct
IDs. An isolated Alpine runtime runs the same managed publish to verify the nested
`UnsupportedRid` refusal before loading a native image. It has a separate PID namespace.

For the adapter rejection and the presentation pair, the job lists the files installed
by `mesa-vulkan-drivers:amd64`. The launcher copies the package's ICD manifest into
the private workspace and sets `library_path` to the single listed absolute
`libvulkan_lvp.so` path. The source manifest stays unchanged. The fixture's system
loader reads the copy through `VK_DRIVER_FILES`. The presentation probes hash that
manifest and the same driver through `KE_PACKED_WINDOW_DRIVER`. Missing or ambiguous
package entries fail the profile.

The Linux job also runs a mandatory headless and windowed pair on one Xvfb display.
The existing test loader reports no presentation support on every queue for this pair.
The first process must open the C++ lavapipe device headlessly and meet its validation
request. Replay requires both validation modes to be `Off`, both API flags to be false
and an integer error count of zero. The second process must refuse the same named
adapter on X11 with `WindowPresentQueueMissing` and a null required extension.
The positive integer candidate count must match the lengths of the name, rejection
and window refusal lists. Every rejected adapter needs a nonblank name and rejection.
The matched adapter must carry the queue refusal in its own row.
Both receipts must agree with the launch profile, including
the display and the SHA-256 digests of the fixture, ICD manifest and driver. A missing
profile blocks qualification. Successful window jobs use their own unmodified drivers.

A fresh Windows runner leaves system Vulkan discovery intact.
In the same session the probe creates one Direct3D 11 device on WARP with a plain `D3D11CreateDevice` call, which
must succeed, then the pinned C++ Vulkan
backend must refuse with a specific unsupported requirement, zero physical devices or
an identified set of rejected adapters. A machine that opens Vulkan cannot qualify this
case. Neither a separate WARP job nor the hardware player verdict can replace it.

#### Packed desktop sizes

The dispatch-only `desktop-sizes` job requires all four headless jobs. Each runner measures
its successful JIT and NativeAOT publishes in place. The collector verifies the feed manifest
SHA-256 from the producer, checks all four pairs against that feed and requires the exact Native
ZIP member set. The seven-day `desktop-sizes` artifact contains `desktop-sizes.json` and the
original feed manifest and inventory. Keep all three for a baseline. The feed and per-RID
`desktop-publish-sizes-<rid>` handoffs last one day.

The [schema 1 report](../scripts/packed-gpu-sizes.schema.json) uses integer file lengths in
bytes. `package`, `source`, `producer` and both manifest and inventory digests identify the
Product CI nupkg. `tools` records the pack SDK, NuGet writer from the package core properties,
Python and zlib versions. The `entries` object requires all four runtime ZIP paths even for
a local single-RID publish proof. Each entry records SHA-256, uncompressed and compressed
sizes and numeric compression method (0 stored, 8 deflate). `stage` preserves the
producer-validated RID inventories with toolchains, linked images and per-file symbol hashes.
`publishes` preserves each selected SDK and the relative paths, sizes and hashes under its
publish directory.

| Byte group | Accounting |
| --- | --- |
| `bytes.archive` | Count the four-RID nupkg once. Sum central directory uncompressed sizes for the extracted cost. Separate the managed DLL, XML and third-party notices. Metadata includes all remaining non-runtime entries such as the nuspec, targets, README and licence. ZIP overhead is file length minus the sum of compressed entry lengths. |
| `bytes.rids` | Use each runtime member's compressed length and the stripped file length checked against the inventory size and SHA-256. `managed_and_native` adds the managed DLL once for the single-RID runtime comparison. |
| `symbols` and `stage_transport` in each RID | Sum every symbol file validated by the stage producer, including the whole dSYM bundle, Windows PDB or ELF debug companion. The transport length measures the separate authenticated ZIP with the image, symbols and inventory. A symbol file in the runtime nupkg fails qualification. |
| `bytes.publishes` | `attributable` sums the actual published image and adjacent notices plus the separate Native DLL for JIT only. NativeAOT links managed code into the executable. Its separate managed charge is zero. `output` counts all files in the publish directory once, including the app, framework files and any debug output. It excludes the external JIT host, caches, negative copies and evidence. |

To repeat the measurement, use the producer digest and the same qualified feed. Run the
first command on each headless runner with the cell parent containing `jit/` and `aot/`.
Collect the four JSON files in an otherwise empty directory for the second command.

```sh
python3 -B scripts/run-packed-gpu-sizes.py publish --feed "$FEED" --manifest-sha256 "$DIGEST" --rid "$RID" --cells "$CELLS" --output "$ROWS/$RID.json"
python3 -B scripts/run-packed-gpu-sizes.py report --feed "$FEED" --manifest-sha256 "$DIGEST" --rows "$ROWS" --output desktop-sizes.json
```

Use a fresh output path. For a local single-pair proof only, add `--local-rid RID` to
`report`. The archive and symbol inventory still cover all four RIDs. An omitted baseline
leaves `comparison` null. Use `--new-package` only for a known first addition. It charges
the entire archive once and gives per-RID costs without inventing a previous app publish.
For a replacement, add `--before PATH_TO_PREVIOUS_REPORT` to compute signed after-minus-before
`comparison.delta` values with the same RID and publish coverage. An explicit baseline must
be a report object with integer schema 1 and valid lowercase SHA-256 digests for the Native
package and feed manifest. A Boolean schema or JSON `null` baseline fails the comparison.

For a Jolt comparison, measure two full builds with identical non-physics inputs, build recipes,
SDKs, compression and publish options. Keep the raw reports and manifests from both runs.
When unrelated inputs differ, label the result as a whole-package delta. A diagnostic build
with fewer domains cannot qualify the shipping package.

#### Packed Windows Vulkan goldens

The same `legs=desktop-packed` dispatch requires `windows-packed-vulkan-goldens` on
`windows-latest`. It uses the single `qualified-desktop-feed` artifact and starts after the managed
golden bake on Windows. The feed and bake stage must agree on the Product CI run and attempt, checkout,
native image and ABI. The bake builds the test shader fixtures once and passes them with its
receipt in `windows-packed-vulkan-inputs`.

The job compiles the Render golden host and test support in an isolated workspace. The engine
dependencies, including Render3D, Gpu, both Vulkan implementations and Native, resolve from the
qualified archives at the manifest version. The build verifies the final C# compiler reference
paths and hashes against the restored archive members. The test process checks the load context,
path and hash of engine assemblies already loaded and those it loads later. It also checks the
loaded native image path, hash and ABI.
Only the Render tests, their test support projects and the qualification helper build from source.

The managed control and C++ candidate run in separate processes under the same pinned lavapipe,
loader, validation layer and 64-bit registry scope as the managed bake. Both use the same golden
selection as that bake, with its frozen grids and the existing comparison tolerance. The job compares
the case identities, outcomes and failure details to that bake and requires the selected roster
rows to pass. `windows-packed-vulkan-goldens` retains the loader witness, package and native
identity, discovery, TRX and validation evidence. Its `packed-goldens.json` separates the
golden verdict from matched non-required failures and approved differential skips.

After the comparison the job runs
[`packed-gpu-golden-provenance.test.py`](../scripts/tests/packed-gpu-golden-provenance.test.py) on that
host. It gives the compiler, and then a second load context, a `KhaozEngine.Gpu.dll` from outside the
qualified path. The compile check must refuse the first. The test process must refuse the second
whether it loads before or after the identity check starts. The substitute is a copy of the packaged
DLL, so a check that compares only hashes fails too. Gate 3 requires this step by name. The test needs
a built host, so Product CI does not run it.

Dispatch `legs=vulkan-headless-windows` separately for the full source suite, including the
cross-backend guard and the sync leg.

#### Packed desktop window profiles

The `gpu-packed-window` matrix in the same dispatch runs seven independent Release
cells from the same feed and isolated restore. Each window receipt declares
`framework-dependent-jit`. The Silk.NET window path triggers trim and single-file
diagnostics in NativeAOT. The SDL3 window provider work tracks removal of that
dependency. [Window NativeAOT issue](https://github.com/APKiwiOrg/KhaozEngine/issues/2195)

| Profile | Hosted runner | Window system and driver |
| --- | --- | --- |
| `linux-x64-x11` and `linux-x64-wayland` | `ubuntu-26.04` | Xlib on Xvfb and Wayland on nested Weston, Mesa lavapipe 26.2.4 |
| `linux-arm64-x11` and `linux-arm64-wayland` | `ubuntu-26.04-arm` | Xlib on Xvfb and Wayland on nested Weston, Mesa lavapipe 26.2.4 |
| `win32-lavapipe` and `win32-swiftshader` | `windows-2025` | HWND with Mesa lavapipe 26.1.5 or SwiftShader 5.0.0.1, one ICD per 64-bit registry profile |
| `cocoa` | `macos-26` arm64 | Cocoa and C++ Metal with API validation |

Each cell opens a real stock `AppWindow` with the exact pinned C++ provider. It clears
the window to red, resizes it from 320 by 240 to 480 by 360 through
`AppWindow.Resize`, and clears the resized image to blue. The public capture tap
checks every RGBA pixel and reports both logical and framebuffer extents, the requested
and applied VSync settings, and definitive window and device disposal. The checker binds
the receipt to the launched session, the driver, the authenticated packages and the
loaded native module. Vulkan reports the selected present mode separately. An
Immediate request falls back to FIFO when the surface offers only FIFO. The
receipt requires the requested native surface, synchronization validation, one
maintenance present-fence extension, accepted queue presents and zero validation
errors through close. For each Windows ICD, the loader witness must prove device
creation and the validation layer's manifest and module inside the same registry
scope as the player. The player's separate loader log must identify only the
selected ICD manifest.

Every cell runs on the [stock window host](#gate-3-receipt). The `window` object of the receipt
records it as `windowHost` and the GPU's route to the window as `windowRoute`, both read from the
opened window as in the [Showcase](#packed-windows-showcase). The cell fails when the window is not on
the requested host and that host's C++ route. The checker refuses a missing or different host with
`WINDOW_HOST` and a missing or different route with `WINDOW_ROUTE`.

The `window` scenario above names the host and the backend by `KE_WINDOW_PROVIDER` and
`KE_GRAPHICS_BACKEND`. The four Linux cells and the Cocoa cell then run `stock-window`, which starts the same
published player in a new process with neither variable, as a game starts. The run draws, resizes and closes
like the first one, and `stock-window.json` has the same fields. The host, the route, the provider, the device
and the source of the choice come from the opened window. `environment` lists the `KE_*` and `VK_*` variables
that the player found. The cell fails with one of these reasons, or with a reason of the `window` checks:

| Reason | Cause |
| --- | --- |
| `WINDOW_HOST` | The engine opened another host than SDL, and the run passed there. `actual` names it. |
| `PLAYER_EXIT` | The player refused the start or its run failed. The refusal names what the player wrote. |
| `PLAYER_RECEIPT` | The player ended before it wrote its receipt. |
| `STOCK_VARIABLE` | One of the two variables was set. A blank value counts. |

`PLAYER_EXIT` carries the `refusal` of the player when no window stayed open. Its family is `StockDefault`, with the
provider and the device, when the engine opened a managed device. When the run failed after the window opened,
`host`, `route`, `provider` and `device` say on what, and `failure` or `closeFailure` names the exception. An SDL
window whose backend took another route ends this way too. The checker also has the reasons `WINDOW_ROUTE`, `STOCK_DEFAULT` and `STOCK_ENVIRONMENT`. No
receipt of today's player reaches them, because the player fails first or lists its own variables.

The two Win32 cells skip `stock-window`, because the [Showcase](#packed-windows-showcase) starts the stock host
on Windows. `cell.json` and the job summary give that reason. `SKIPPED` in
[`packed_gpu_stock_window.py`](../scripts/packed_gpu_stock_window.py) names the two, and no other cell can skip.
The last test step of every window job works out from `PROFILES` which cells the system has to have. It fails
when one of them has no record of the start, and checks each receipt again. Gate 3 does not replay this receipt.

The packed launcher accepts explicit driver and layer paths only. POSIX paths are
absolute or contain a slash relative to the manifest directory. Windows accepts
drive-qualified absolute paths with either separator and UNC paths. A Windows
path starting with `/` and containing a backslash fails even when it normalizes
to a UNC path. The pinned loader treats that spelling as relative to the manifest
directory. It joins relative paths only when they contain a backslash, including
a leading `.\`. Bare names, Windows slash-only relative paths, drive-relative paths
and rooted paths without a drive also fail. The launcher reports these paths with
`VULKAN_PROFILE` and the manifest and library identifiers. Receipts never infer
the image from the parent's library search path, the linker cache or default
directories.

The `gpu-packed-window-<rid>` artifacts retain each profile's
restore, publish, player, loader witness and checker evidence.

Both hosted Cocoa receipts keep `displayedPresentation` at `pending-physical-witness`, and the checker refuses
any other value. Nobody saw a frame on a screen. The captures are read back from the drawable.
They qualify window creation, rendering, public resize, screenshot pixels,
VSync configuration and definitive close under API validation. A visible frame and its
timing require the separate physical Cocoa check on an owner-visible Mac.

#### Packed Windows Showcase

The dispatch-only `showcase-packed-win-x64` job on `windows-latest` publishes a self-contained
Release win-x64 JIT player from the same feed. Only the Showcase head and private qualification
helper build from source. The isolated build checks the exact engine packages, localization
analyzer and generated IDs, compiler references, published dependencies, room assets, native
image and notices. The stock head keeps its normal backend registrations.

The private head checks the pinned player and feed manifests, Native archive and inventory,
published files, loaded assemblies and native ABI before window creation. It starts on the engine's
own registration and selection, refuses a backend pin or a provider somebody else registered, and
verifies that the C++ Vulkan provider and device run on the Win32 window. It refuses loader overrides
and forced ICDs. Startup refusals
and capture failures leave structured reasons in `showcase.json`. The first refused assembly
identity survives unloading. The player checks it before opening and again at receipt completion.

The same package runs on both window hosts. `--window-host` names the one a run checks, and the player
refuses a `KE_WINDOW_PROVIDER` that does not fit it. `stock` leaves the host to the engine, as a game
does. The host in the receipt is read from the opened window,
and the route from asking for a second lease on it. The player refuses with `WindowHost` when they
do not match the request.

| `--window-host` | `KE_WINDOW_PROVIDER` | `windowHost` | `windowRoute` |
| --- | --- | --- | --- |
| `stock` | unset | the engine's default | the route of that host |
| `silk` | `silk` | `silk` | `borrowed-handles` |
| `sdl` | `native` | `sdl` | `platform-window` |

Every other field means the same on both hosts, so one set of checks covers both.

The bounded hosted run uses the Win32 cell's pinned lavapipe, validation layer, registry scope
and loader witness. It starts the player once with `stock`, once on the other window host and once more with
`stock` and `KE_RENDERER=managed` to check that a game can opt back into the managed renderer on the C++ Vulkan
device. Each start runs in a separate process and must pass the same checks. The two starts with no renderer
variable must report only `Native`. The explicit managed start must report only `Managed`. Each receipt's
`renderers` field lists the renderers that recorded the room frames. The player's qualification assembly, a friend of
`KhaozEngine.Render3D`, reads them from the scene.
Only this profile requires software rendering. It sets `KE_SHOWCASE_ROOM=3D`,
requires actual overworld entry and a rendered world pass, drives the same screenshot action as
F12 and closes after an accepted present and completed save. A room miss, timeout, incorrect
decoded dimensions, insufficient color variation in the central half of the image, mismatched
file hash, validation error or incomplete disposal fails the job. The launchable artifact is
`showcase-packed-win-x64`. The separate `showcase-packed-win-x64-evidence` artifact includes
`handoff.json`, the hosted receipts, loader logs and build checks. The
[stock window host](#gate-3-receipt) writes `showcase.json`, `hosted.json` and `window.log`. The other host adds its
name, which today gives `showcase-silk.json`, `hosted-silk.json` and `window-silk.log`. The managed renderer start
adds `-managed`. Gate 3 checks all three receipts. Screenshots stay local.

For the physical check, extract the player into a writable directory on a Windows x64 machine
with a hardware Vulkan 1.3 driver. Use the same checkout and qualified feed as the Windows
goldens. Open PowerShell in the extraction directory and start the player as a game starts, with no
`KE_*` variable set:

```powershell
.\KhaozEngine.Showcase.exe --profile hardware --window-host stock --engine-commit <commit> --native-package <nativePackage> --package-sha256 <packageSha256> --manifest-sha256 <manifestSha256> --player-sha256 <playerSha256>
```

The job's build step prints this command as its last line with the values filled in. They are the
same-named fields of the verified job's `handoff.json`. Keep the digest values from that independent
artifact. Do not regenerate them from the install being tested.

The player refuses a hardware run with any other `KE_*` variable than the one its window host needs, and
names them all. A blank `KE_GRAPHICS_BACKEND` counts as set. `VK_SDK_PATH` and other `VK_*` variables may
stay, except those that force a loader, a driver or a layer. The receipt records every one that is set.
Arguments, variables and the files are checked before a window opens. A missing driver and the driver facts
the receipt needs only show after it opened, and end the run before the first capture. The last console
line says what is wrong and what to do. The exception stands above it, and `errors` in `showcase.json`
holds the reasons.

To check a named window host as well, repeat all steps below with `--window-host silk` after
`$env:KE_WINDOW_PROVIDER = 'silk'`, or with `--window-host sdl` after `$env:KE_WINDOW_PROVIDER = 'native'`.
`Remove-Item Env:KE_WINDOW_PROVIDER` brings back the stock run.

The hardware profile starts at the menu and refuses software devices. Enter the 3D overworld,
walk, orbit the camera and check the textured props and UI. Stay in the room. Take one F12
screenshot at each step below, waiting for the saved toast before continuing. Keep moving
between checks.

1. Take the initial shot, drag-resize the window and take another.
2. Use the Windows title bar to maximize and then restore. Capture both states.
3. Cycle F10 three times, capturing 1280 by 720, 1600 by 900 and 1024 by 640.
4. Toggle F7 off and on, capturing both.
5. Cycle F9 through borderless fullscreen, exclusive fullscreen and windowed, capturing each.
   In both fullscreen modes, look at the screen itself. If any part of the taskbar shows, the run
   is a `fail`, except in borderless on Silk, which covers the work area only
   ([taskbar issue](https://github.com/APKiwiOrg/KhaozEngine/issues/2253)). The images and the
   receipt cannot show it.
6. Close normally. Inspect all twelve images and record `pass` or `fail` in the
   receipt's `ownerVerdict` field. The hosted run always leaves it `pending`.

The receipt and images are under `checks/<launch>/` beside the executable. Each run gets its own
launch directory, and `windowHost` in its `showcase.json` says which host it is. The receipt records
Windows build, .NET runtime, player path and file hashes, feed, archive and loaded module
identities, adapter and driver, capabilities, graphics and present queues, and supported and
selected present modes. Each requested action is paired with its observed state, window coordinates,
logical points, framebuffer pixels, swapchain extent, world frame, queue result and image hashes.
The Win32 window, framebuffer and acquired swapchain sizes must agree before the recorder scales
the capture. F10 targets window coordinates, which differ from logical points on a scaled display.
Adjacent captures give the before and after sizes. Borderless fullscreen must have a hidden border
in normal window state and cover the monitor rectangle measured before F9. Unknown monitor
geometry fails the check. The checker also requires the maximized window state, restored dimensions,
clean close, zero errors and a passing owner verdict.

`state` and `border` come from the window, not from the requested mode. On Silk they are Silk's own
answers. On SDL the fullscreen state is SDL's, the maximized state is `IsZoomed`, and the border is
`Hidden` when the client area fills the whole window. The monitor is the one that holds the window, which is
where `AppWindow` opens the borderless window on both hosts. On Silk it is the one whose work area holds the
window's centre, else the primary one, and its rectangle is that work area.

Each image must have its own file and a plain filename in the receipt. Two distinct files may
show identical pixels. The checker decodes the recorder's PNGs directly and uses the engine's native
image decoder for JPEGs, which the recorder writes when a PNG would reach 4 MiB. It checks the actual
dimensions, color variation and encoded and decoded hashes.

Run it from the matching checkout with Python 3.12 or newer, on Windows (x64 Python), macOS ARM64 or
Linux. Give it the player directory from the verified job, the receipt in the run's whole
`checks/<launch>/` folder and the independent handoff digest. On Windows it decodes with the player's
own library. Elsewhere it takes the library for that machine from the Native package in the player
directory, after checking the package's hash. Both give the same pixels, which `image.VisualDecode` pins
on every runtime. A stock run needs no `--host`. Pass `--host silk` or `--host sdl` for a run that named its
host. The checker refuses a receipt from another host with `WINDOW_HOST` and the wrong route with
`WINDOW_ROUTE`.

```powershell
python -B scripts/run-packed-gpu-showcase.py check --player <player-dir> --receipt <receipt-path> --player-sha256 <playerSha256>
```

On macOS and Linux the command is `python3` instead of `python`.

Each hosted Showcase run must request and observe `Sync` and show the synchronization feature
on the actual Vulkan instance. Windows validates the capture and records the SHA-256 of
the entire raw receipt. Local replay verifies both modes and the same world, swapchain
and presentation outcomes, then checks the digest without loading a Windows decoder.

### Gate 3 receipt

Gate 3 covers presentation and distribution. The API pin and the implementation selection
are separate. The headless cells start once on the engine's own registration, which has to give the C++
Vulkan backend on Windows and Linux and the C++ Metal backend on macOS, and once with that API pinned.
The window cells pin the API in the start that Gate 3 reads. Windows
hardware acceptance uses the [packaged Showcase](#packed-windows-showcase) separately.

Gate 3 qualifies one window host, the stock one that `AppWindow` opens when `KE_WINDOW_PROVIDER` is
unset. That is SDL, and Silk is the other host. `STOCK_HOST` in [`packed_gpu_window.py`](../scripts/packed_gpu_window.py)
names it, and the launchers, evidence file names and checks of the gate all follow that constant. Change
it together with the default in `AppWindow`. A test in `KhaozEngine.Windowing.Tests` fails when the
two differ.

Product CI uses separate jobs for the four native shipping builds. In a PR or landing, `GPU Metal`
waits for the macOS ARM64 build, and `GPU` runs the rest of the selected legs after the Linux x64 and
Windows x64 builds. The two calls share a run ID, so the reusable workflow includes the leg selection
in its concurrency group to keep both calls active. The distinct call names let `CI passed` audit
exactly one skipped job for each full-run exception. For Gate 3, use Product CI and GPU evidence
that meets the [fresh-object stage rules](../native/README.md#verified-staging-and-packaging).

Freeze a clean branch commit and run a full Product CI workflow dispatch. Keep the
managed startup refusals, wait fixtures, textured controls and sanitizer results with
the native stages and smoke results. Once it passes,
dispatch `cross-platform-gpu.yml` seven times and `tooling-validation.yml` once on that same branch and
commit. Leave all filters and heap diagnostics empty. Run the collector promptly while the one-day handoff archives
are retained. A new commit needs a fresh set.

| `legs` | Other inputs and evidence |
| --- | --- |
| `all` | Set `bake=false`, `renderer=both`, `tier=push`, `vulkanImplementation=both` and `metalImplementation=both`. Include the strict, sync, Metal API debug, Cocoa contract, Windows Vulkan and native renderer rows, with every native renderer part of both Vulkan legs. |
| `metal-native` | Leave every other input at its default. This is the full suite on the stock Metal provider. The candidate rows of `all` run only the comparison cases of the Metal roster. |
| `vulkan-headless-linux-arm64` and `vulkan-headless-windows` | Supply `productCiRunId`. Keep each managed reference, grid inventory, full pair and summary. |
| `metal-packed-macos-15` | The resolver must select the same Product CI package and stage. |
| `vulkan-window-system-probe` | Require both providers on all six profiles with verified stages and present fences. |
| `desktop-packed` | Supply `productCiRunId` and `productCiAttempt`. Keep the complete feed, eight headless publishes, [isolated startup refusals](#packed-startup-refusals), seven window cells, sizes, Windows golden receipt and launchable player. |

Dispatch `tooling-validation.yml` with `suite=renderer`. Pull requests and merge groups leave
`Test: renderer-headless` out on macOS to save macOS time, so the gate takes it from this run. The collector does not
read this run. Check that it is green yourself.

The list has the full suite of every backend. A landing can run a test on one backend and skip it on
another, and this set is where the other backend runs it. The
[check of a landing](design/CI-SELECTIVE-TESTS.md#a-landing-names-every-test-that-no-job-runs) counts such a test as run.

The required rows name their jobs, steps, archives and some runners exactly, in
[`packed_gpu_gate_routes.py`](../scripts/packed_gpu_gate_routes.py). The offline
[roster test](../scripts/tests/packed-gpu-gate-roster.test.py) runs with the Product CI tooling tests.
It works out from the workflow files which jobs each of the eight collected dispatches runs, then compares every
row with the jobs of its own route. A step or upload whose condition is false on that route does not
count. A required step or archive whose condition waits for a result of the run fails too, unless the
test's `OPEN` table lists it with that exact condition. The test also reports a `Diagnose:` job, a
required archive that two jobs upload and a required job on a runner missing from its `HOSTED` table.
The collector refuses the first two and any runner GitHub does not host. When a job moves to another
GitHub-hosted label, add the label to that table.

A workflow construct the test cannot read, in any job a dispatch runs, fails with the file and the
construct. Write it in a form the [reader](../scripts/tests/packed_gpu_gate_workflows.py) knows, or
teach the reader GitHub's exact behaviour and compare its job list with a real run again.

When a job, step, archive or runner that a row names changes, change three things in one commit: the
workflow, the row and the [campaign fixture](../scripts/tests/packed_gpu_gate_campaign.py). A step
whose outputs decide which jobs run also belongs in the test's `PLANNED` table and must work offline.
Only a hosted set can show that an upload found its files.

Run the [local collector](../scripts/run-packed-gpu-gate.py) in the frozen checkout with
authenticated GitHub CLI access. Replace each capitalized argument with its run ID or private
file path. Keep both files outside the repository.

```sh
python3 -B scripts/run-packed-gpu-gate.py --product PRODUCT --all MATRIX --metal-native STOCK --vulkan-headless-linux-arm64 ARM --vulkan-headless-windows WINDOWS --metal-packed-macos-15 METAL --vulkan-window-system-probe WSI --desktop-packed PACKED --physical PRIVATE_INDEX --output MANIFEST
```

Pass `--before PREVIOUS_SIZE_REPORT` for signed changes against a full four-RID baseline
or `--new-package` for a first addition. Without either, the receipt reports absolute bytes
and identifies the missing comparison.

The first pass can omit `--physical`. When hosted verification succeeds the refused manifest
includes the exact `identity.source`, `identity.package` and per-RID library digests needed
for physical capture. Rebuild `MetalWindowSmoke` from the clean frozen checkout and run the
[physical Cocoa checks](#metal-physical-cocoa-checks) with the verified library. Record the
source and package used at capture time in the private index.
Keep the raw files beside it. Supply their relative filenames and independent SHA-256 digests.
The index has this shape, with one observation shown.

```json
{
  "source": {"commit": "COMMIT", "tree": "TREE", "native_inputs": "NATIVE_TREE"},
  "package": {"id": "KhaozEngine.Native", "version": "VERSION", "sha256": "ARCHIVE_SHA256"},
  "observations": {
    "cpp-retina-resize": {"file": "resize.json", "sha256": "RECEIPT_SHA256"}
  }
}
```

Include `cpp-retina-resize`, `cpp-in-flight-close`, `managed-retina-resize` and
`managed-in-flight-close` from the stock window host. A receipt from the other host gives `WINDOW_HOST`,
because those captures form a [separate set](#metal-physical-cocoa-checks). The index does not
vouch for the code that ran. The collector compares each receipt's `assemblies` with the gate's commit and keeps them in the row. It refuses an absent
or malformed record with `MANAGED_RECORD`, so a receipt from an older smoke or from a build marked
`.unqualified` is refused. A record without the smoke or the Gpu, Gpu.Metal, Windowing or
Native assembly gives `MANAGED_MISSING`. An assembly from another commit gives `MANAGED_SOURCE`, even
when the native library is unchanged. All four receipts must come from one build. If two of them loaded
different bytes for the same assembly, every Cocoa row gives `MANAGED_MIXED`. The collector cannot see
a DLL replaced by hand before all four captures, so copy nothing into the output after the build.
Hosted macOS can prove scheduling, drawable identity and readback.
Only physical Cocoa proves display. The startup settle drawable may have a zero timestamp.
Each measured phase requires a positive timestamp and matching capture bytes, dimensions,
color and digest. Resize must advance acquisition and the candidate frame sequence.
An observed backing-scale transition requires a third blue frame at a different scale
with the same point size. Only the explicit absence of a second display permits two frames.
The candidate must retain the host attachment until the exact held drawable retires and
detach on definitive retry. A managed drain that completed before its presented handler
remains explicitly unqualified only when both drain snapshots have a live attachment,
disposal hides the window and preserves the borrowed layer, and the released drawable
is complete, still alive and awaiting its callback. An uncalled drawable must have empty
handler evidence, including zero reported ID, presented time and observation time.
Each acquisition on a window advances the serial and uses a distinct drawable ID.
The held acquisition follows the measured before-close frame. Its identity stays fixed
through retirement. ID zero is valid and a reopened window starts a new sequence.

Optional Vulkan physical smoke keys combine the provider,
RID and window kind, for example `cpp-win-x64-Win32` or `managed-linux-arm64-Wayland`.
They come from the stock window host as well. The other host gives `WINDOW_HOST`.
Keep physical monitor and DPI observations separate from the hosted profiles. If the source,
package or loaded native image changes, repeat the named observation against the final bytes.
Never upload this index or the physical receipts.

Schema 1 lists the required rows, run and job attempts, archive IDs and digests, provider
counts, recorded exceptions, validation tier and remaining gaps. The collector replays the
rosters against discovery, TRX and device records. An injected validation error counts only
under its fixture purpose. Any extra error fails. Matched failures and approved provider
skips remain visible on the differential routes. The packed golden verdict is separate.
For each Windows scene, the collector bounds the channel difference between the frozen
Vulkan grid and the committed `metal-native` grid. It adds the observed worst Metal delta from its
committed grid to the largest distance between that grid and the frozen Vulkan grid,
plus 0.0001 for the two four-decimal roundings. Every bound must fit the separate 0.20
portability limit. The 0.01 per-backend checks remain in force.

Exit 0 records a complete gate. Exit 22 writes a refused manifest with the affected rows.
Re-run the same command with the missing evidence or replacement run IDs.

### Vulkan provider comparison

`vulkanImplementation` picks the provider of a dispatch. The default is `stock`, the C++ provider that
`Register()` seats, with no provider variable in the test process. Pull requests, merge groups, pushes, the
schedule and golden bakes always run it. `control` is the managed provider and `candidate` the C++ provider
asked for by name. Both write a comparison receipt, and `both` runs them side by side. The
[Windows Vulkan leg](#windows-vulkan-leg) runs both providers only when it is selected alone. In a larger
selection `both` runs the candidate there.
Comparisons pin the same lavapipe packages and adapter in both implementations.
Control and candidate run in separate processes against the `vulkan-native` goldens. Both use
`KE_RENDERER=managed` in the strict shards and sync subset so they compare GPU providers. The suite receipt
checks the value recorded by each test process. Every job on the C++ provider requires a verified Product CI native stage
([which one a run by hand takes](#library-of-a-gpu-run-started-by-hand)), because a library built on the runner has no
GPU domain. A bake takes only
the stock provider, so the references are the ones a game's backend writes.

The `vulkan-suite-*` artifacts separate the setup probe from the suite. Executed GPU results name
their test process and must match that process's provider, device and native library proof. The
audit redirects Vulkan library resolution. Unexported commands force loader fallback. The audit
records and refuses device entry point lookups made with a null or retired device, and such an
event rejects the qualification receipt. It also records
each instance's validation layer and synchronization feature, the device's driver version and
the active validation messenger's mode and subscription masks. The receipt matches each suite
pump to its messenger, instance and devices through teardown. The messenger must subscribe to
error severity and validation message type. Deliberate support probes, pre-device creation
refusals and validation fixtures are reported separately. A logical device created under a pre-device refusal
fails the receipt, so that purpose cannot hide a suite device. Callback totals come from the pumps. Console lines remain available
for diagnosis.

Discovery records each assembly, test method, full xUnit name and VSTest case ID before execution.
The receipt matches those fields against the TRX and requires distinct execution IDs. Theories
use serializable discovery arguments, including stable case names for fixtures built during execution.
The WorldMap GUI consumer tests use stock registration in both arms, whatever provider the run selects. Their
snapshot test prints the provider it opened. The receipt lists the host under `stock_hosts` with that provider
and reports `STOCK_HOST_PROVIDER_UNPROVEN` when the line is missing or names another one.
Both Vulkan providers must report completion fences and 4x MSAA on the pinned adapter.
The render-8 roster declares all four steady temporal allocation cases. Each provider must discover
and pass every case, with the same VSTest case ID in its discovery and TRX. The comparison roster
names the exact assembly, method and reason triples for permitted skips. The candidate's scene
shader reuse skips cover checks that read control shader caches. A filed control validation finding
is reported against its issue only for the named test and VUID within the recorded count limit.
An unrecognized skip, a missing host proof, a validation tier mismatch or an incomplete
census fails the receipt and the shard check. For an incomplete census the log names each test with both
counts. The failed test boundary preserves typed refusals
through exception wrappers and MapEditor render results. Each candidate failure records its first
typed refusal and wrapper chain. The roster uses the first producer after skipping declared
shared shader helpers in the captured caller chain. Ordered rules match the operation, reason,
feature and producer to a parity family and owner. The receipt counts both and lists failures
with no match as unattributed. Attribution leaves test and validation outcomes intact.

Comparison discovery and execution omit `VulkanFixture=Required` cases. Their separate fixture
jobs retain those tests. The Linux candidate runs the additional fixture-free native contracts as part of the full dispatch.
Their discovery and results have a separate receipt.

For diagnosis, a dispatch may set `renderTestFilter` to a vstest filter for `KhaozEngine.Render.Tests` on the
selected native legs while retaining their compiler and validation steps.
Filtered dispatches retain detailed output from passing tests on every leg in the
`filtered-render-measurements-<backend>` artifact, with the provider suffix on Vulkan comparisons, so per-device figures remain available on Windows too.
Leave it empty for release verification and the standard full-suite policy. The filter is passed through
a quoted environment value, never interpolated into shell source.

The matrix has four legs. `metal-native` and `vulkan-native` each own the golden family named after them. The
other two are described next.

#### Windows Vulkan leg

`legs=windows-vulkan-native` runs the whole Windows suite on the C++ Vulkan provider, in jobs named
`windows-latest / vulkan-native / <shard>`. With `renderer=native` or `both` it also runs the
[native renderer parts](#native-3d-renderer-checks). It takes the verified `win-x64` library of a Product CI run
([which one a run by hand takes](#library-of-a-gpu-run-started-by-hand)). Without one the stage job fails, because a library built on the test runner
would prove a different binary.

It is the Windows leg of the landing path. Pull requests, merge groups and selected pushes run its golden
subset in one job. A nightly run or a dispatch runs its full suite. The `fullSuite` column of the leg table
in the workflow decides that for each leg. `scheduled` is this shape. `weekly`, the word of the managed renderer row, keeps a
leg off pull requests, merge groups and pushes. The planner gives the cache saves to the first Windows leg the
trigger runs.

The driver is lavapipe 25.2.5. `scripts/windows-vulkan-leg-driver.json` names its archive, SHA-256, driver
version and compiler. The setup refuses a runner that already has a driver in any place the Vulkan loader
reads, and the suite receipt of a full-suite shard refuses every device that reports another version or compiler. A
[native renderer part](#native-3d-renderer-checks) refuses another compiler and records the version. The window-system
probe, the headless route and the rehearsal of the NVIDIA run use 26.1.5 from the same publisher, which has
LLVM 22.1.8. On 26.2.4 with that LLVM 58 temporal and precision test cases fail with both providers on
Windows x64, and 57 of them on Linux arm64 too ([#2268](https://github.com/APKiwiOrg/KhaozEngine/issues/2268)).

The driver runs without AVX-512, through `GALLIUM_OVERRIDE_CPU_CAPS=avx`. With AVX-512 it draws a water frame wrong on
the Intel Xeon 8573C, one of the processors of the hosted machines, and without it right
([#2337](https://github.com/APKiwiOrg/KhaozEngine/issues/2337)). AVX2 and FMA stay on. LLVM still compiles for the
processor it finds, so the machine code can differ between machines. The setup prints the processor and the features
that the driver reports, and it fails if AVX-512 is still on. The setting belongs to this pin and to LLVM 21. On an
8573C with AVX-512, 25.3.3 with LLVM 21.1.8 draws the frame wrong too, and 26.1.5 and 26.2.4 with LLVM 22.1.8 draw it
right in all 39 variants of its shader. So the window-system probe and the other users of 26.1.5 go without the
setting. Before the pin moves to another version without it, draw the frame with that version on an 8573C. The
branch `feature/water-2337-drivers` has the program for it.

The driver compiles shaders without optimising them, through `GALLIVM_PERF=nopt`. Mesa has no shader cache on disk
for Windows and refuses to build with one, up to 26.3.3 at least, so each new device there compiles its shaders again.
The 59,900 tests that two full runs share took 22,400 seconds without the optimiser (run `53012279606`) and 45,100 with
it (run `52963765386`). Some tests became slower, such as long follow and shadow sweeps by 40 to 50%. The Linux Vulkan
leg has the cache and keeps the optimiser, so optimised code is still tested there. Take the setting out when a pinned
Mesa brings the cache to Windows.

Three cases of `TemporalEntryIdentityGpuTests` are skipped by name on this driver. It compiles the two temporal
entry points further apart than the software rule measured on Linux lavapipe allows, with equal values on both
providers. Without the optimiser the C++ provider still fails all three (run `53011796791`). The skip is bound to the
compiler version in the device name, so the cases run again when the pin moves. The roster approves these three cases
with their arguments on Windows with that compiler, and nothing else. The Linux Vulkan leg runs them under that rule.
The Metal leg compares them bit for bit. Lavapipe 25.3.3 fails the same three with the same values.

When a test fails on this leg, dispatch it with `vulkanImplementation=both` and a `renderTestFilter`. The two
jobs run the managed and the C++ provider on the same driver. Equal values mean the driver, different values
mean the backend. A dispatch on a branch cancels the one already running there.

Each full-suite shard writes a receipt with the checks of the [provider comparison](#vulkan-provider-comparison), so
every GPU test host must have opened the C++ provider on that driver with the verified library, and every
discovered case must have run. The roster lists required rows by the Linux shards. The receipt looks up
which Windows shard runs each of them. The artifacts are `vulkan-suite-windows-vulkan-native-<shard>`. The golden
subset and a bake write none. There the setup installs the pinned driver and library without the audit loader.

The `rest` shard builds `KhaozEngine.Gpu.Vulkan.Tests` in Release and runs its provider contracts with `strict`
validation. It gets the wait, window and stale ABI DLLs from the Windows build that produced its verified stage,
using the artifact ID and digest recorded in that build's log. They are kept for 90 days, because a library run
passes a stage on for seven more days while the DLLs stay with the run that built it. A missing DLL fails the
shard after the ordinary contracts have run.

The ordinary contracts use the audit loader. The wait fixture forwards to the installed system Vulkan loader,
and the window, destroy-refusal and supported startup cases run in a separate test host. Both take the settings
that the same cases have in Product CI on Linux, so validation is on and not `strict`. The C++ `Wait` suite
and the partial native library fixture still run on Unix. Three startup rows require that partial library:

- `CandidateNativeAssetRefusalsCarryTheirIdentifiers` with `missing-pipeline-export`
- `CandidateNativeAssetRefusalsCarryTheirIdentifiers` with `missing-loader-bootstrap`
- `PinnedStartupReportsLibraryAndDriverRefusals` with `missing-pipeline-export`

The `windows-vulkan-contracts-<attempt>` artifact contains the audited provider receipt, the fixture receipt
and the discovery inventories. The shard compares both selections with complete non-diagnostic discovery,
allowing only the three exclusions above. The shard's test results artifact includes the TRX files. Missing
results, a failed case or a difference between discovery and execution fails the shard.

The ordinary test suite on this leg runs with validation off. The Linux leg runs the same suite on the same
backend under `strict` every week. Under `strict` the 19 methods of the driver check took 129 test minutes on Windows (run `51286986030`)
against 98 without it (run `51439446144`), both with the optimiser of the driver.

The leg verifies the committed `vulkan-native` goldens, which the Linux leg bakes. A bake dispatch leaves the Windows leg out.
The Windows nightly run and dispatches with `renderer=native` or `both` also run the renderer rows. The
[headless Windows route](#dedicated-hosted-headless-qualification) runs the paired source qualification separately.

#### Managed renderer row

`legs=managed-vulkan-native` runs the whole suite of the Linux Vulkan leg with `KE_RENDERER=managed`, in jobs named
`ubuntu-latest / vulkan-native-managed-renderer / <shard>`. It is the one full suite that pins the managed 3D
renderer, and it stays while that renderer does. It takes the Linux leg's runner, lavapipe, strict validation,
serialisation and shard tables on the stock provider. The `weekly` tier keeps it off pull requests, merge groups and
pushes. It verifies the `vulkan-native` goldens and never writes them, so a bake dispatch leaves it out, and so does
a dispatch that picks a provider. The planner adds no `sync` row or receipt for it, and its `full suite` check is its
own.

#### One shard by hand

`shard` limits a dispatch to one shard of the selected legs, such as `legs=windows-vulkan-native shard=rest`. A name that
no selected leg has is refused, and no other trigger can set it. Such a run has no `full suite`, `receipt` or sync job
and writes no qualification record, so nothing can take it for a whole leg. The packed, headless and probe routes have
no shards. They ignore the choice and do their whole work.

#### Trying the landing shape

`planFor=pull_request` or `planFor=merge_group` makes a dispatch plan the jobs that trigger would get, golden
subset and parallel tests included. It takes no other provider, renderer, filter, shard or bake. The run is a
trial. It writes no full qualification record, and the Gate 3 collector finds none of the full-suite jobs in it.

#### Shards and tiers

Vulkan full-suite runs serialize both test assemblies and the collections inside each assembly (#218).
The workflow uses MSBuild `-m:1`, disables parallel target frameworks, and sets VSTest host concurrency
and xUnit collection concurrency to one. Metal and reduced-selection paths retain their existing policy.

The Windows full tier never runs `KhaozEngine.Render.Tests` beside another test assembly. Sharded (below), it
runs in its own jobs. Unsharded, which is a bake dispatch, the job runs the solution without
`KhaozEngine.Render.Tests` first, retaining parallel execution among those assemblies, then runs `Render.Tests`
alone. A software rasterizer saturates the hosted runner's CPUs and can starve
loopback HTTP and MCP hosts that run alongside it
([#1396](https://github.com/APKiwiOrg/KhaozEngine/issues/1396),
[#720](https://github.com/APKiwiOrg/KhaozEngine/issues/720)). The non-render solution is derived from the current
solution at runtime, so new projects remain covered. Both passes run even if one fails, either failure fails
the job, and both retain the trx logger, blame sequence files and combined suite log.

**Every leg's full suite is sharded across hosted runners
([#1438](https://github.com/APKiwiOrg/KhaozEngine/issues/1438)).** On one runner each, `vulkan-native` took 2h40m
in run `38991082421` (2h15m of it in `Render.Tests`). The pre-tag release gate dispatches this workflow, so the slowest job sets the release
time. Every full leg shards on `schedule` and `workflow_dispatch` when the run neither bakes nor sets
`renderTestFilter`. A merge group shards Metal only, in the three shards of its
[own plan](design/CI-SELECTIVE-TESTS.md#the-tests-of-a-landing-that-need-a-mac), and a merge group that reuses a PR run
runs only those. A selected push without queue coverage runs the full Metal
suite in one job. A selected pull request runs one golden job per backend. Each sharded leg runs as jobs named `<os> / <backend> / <shard>`:

- `rest` runs every test project in `KhaozEngine.slnx` except `KhaozEngine.Render.Tests` and any named projects
  taken by another shard, through a solution derived at run time. A new test project defaults to `rest` with
  no edit. It also runs the Vulkan device limit checks. On Windows every non-Render pass, sharded or not, runs one test project at
  a time with MSBuild `-m:1`, preserving parallel collections within each assembly. Even after Catalog moved
  out, four concurrent hosts
  let MapDoc, MapEditor and Movement overlap Exchange's loopback HTTP tests in run `39078676061`.
  The seven-request log disclosure test took 114.42 seconds and timed out on the final malformed request,
  against 0.055 and 0.107 seconds in runs `39081283982` and `39082956923`, where Exchange finished before
  those assemblies started ([#1471](https://github.com/APKiwiOrg/KhaozEngine/issues/1471)).
- `projects-1` on Metal runs three stages one after the other: `KhaozEngine.MapEditor.Tests` alone, then
  `KhaozEngine.MapDoc.Physics.Tests`, `KhaozEngine.Movement.Tests` and `KhaozEngine.WorldData.Tests`, then a
  slice of `KhaozEngine.Render.Tests` that carries the name of the shard. MapEditor comes first and alone because
  compiling scene shaders and pipelines for the first native map capture can overrun the MCP test deadline when
  other test assemblies share the runner ([#1897](https://github.com/APKiwiOrg/KhaozEngine/issues/1897)). In a
  single-job Metal full suite the same project runs first, followed by all remaining projects including
  `KhaozEngine.Render.Tests`. The stages use the same build and test filter. Each runs even if an earlier one
  fails, and any failure fails the job.
- `projects-1` in a merge group takes the place of `rest` and `projects-1`. It runs only the tests that draw or have the
  trait `MacLanding`, in the projects whose source has such a test, MapEditor alone and first here too. A slice of
  `Render.Tests` follows. The planner calls this plan `metal-landing` and gives it a slice table of its own.
- `projects-1` on Linux Vulkan runs exactly `KhaozEngine.MapEditor.Tests`, `KhaozEngine.Game.Tests` and
  `KhaozEngine.Movement.Tests`. Their assemblies took 8.55 and 8.03 of the serial non-Render suite's 15.25 and
  14.99 minutes in runs `39039926687` and `39072468288`, whose `rest` jobs reached 20m03s and 20m00s.
  The generated `rest` solution excludes those projects.

- `render-1` to `render-N` each run one slice of `KhaozEngine.Render.Tests`. Each backend has its own slice
  table in `scripts/gpu-test-shards.py`, because the rasterizers disagree about what is expensive:
  `metal-native` has 3 slices, the one of `projects-1` included, `vulkan-native` and the managed renderer row 11
  and `windows-vulkan-native` 9. The
  [headless Windows route](#dedicated-hosted-headless-qualification) has 13.
  Every table is an ordered first-match
  partition over `FullyQualifiedName`: a test belongs to the first slice whose rules match it, and the last slice
  takes everything the earlier slices do not name. A new class or method therefore always lands in exactly one
  slice. Temporal follow sweeps have separate methods for some presets and history details, so
  a backend can place expensive groups on different shards while keeping their theory rows together.
  The timing basis is in the header of [the shard planner](../scripts/gpu-test-shards.py).
  Metal timings replay the measured class work across three xUnit workers, then run each serial
  collection alone. Including setup and the window contracts on `render-2`, the three landing shards
  have a projected longest job of about 13 minutes with the shared build. The four full Metal shards
  have a projected longest job of about 24 minutes. Linux Vulkan runs its render tests serially.
  Its render shards replay at 13 to 15 minutes including setup and build. The separate `rest` job
  took about 23 minutes in run `52967605093`. The Windows Vulkan render shards took 22 to
  37 minutes and its `rest` job 48 minutes in run `53012279606`. Each shard uploads its TRX files as
  `shard-trx-<backend>-<shard>`, which carry the per-test durations for future rebalancing.

Each shard restores a solution containing only its assigned test projects and their project references. Stock
Metal shards in a merge group or standalone full GPU run share one Linux Release build. It compiles the
union of the shard build solutions under the hosted macOS checkout path, so tests that locate source fixtures
with `CallerFilePath` find them on the Mac. The build archives the managed output of one plan. Both Render
shards share one archive, while `projects-1` and, outside a merge group, `rest` each take their own, the former with
`Render.Tests` for its slice. Every archive holds the Jolt canary. Each Mac restores its shard to recover the test-project
metadata, then stages the verified `osx-arm64` library and runs the canary and suite from that output. The
Linux build leaves host-native libraries for the Mac to select.

On a GPU-selected pull request, `Build: Metal test output` prepares the landing plan while the focused Metal
job runs independently. Its archives live for three days to cover delayed landings. Each shard of a reused
merge group fetches its archive from the vouching run and compares the recorded tree with its checkout before
unpacking it. A missing download or a missing or mismatched tree record sends that shard through its normal
local build. The shard logs the selected source in its job summary and log. Full merge groups run their own
`Build: Metal landing test output` alongside native staging.

The focused PR jobs, provider comparisons and the native renderer job compile on their own runners.
For jobs that compile locally, the shard solution keeps the build scoped
([#1472](https://github.com/APKiwiOrg/KhaozEngine/issues/1472)). A render shard builds
`KhaozEngine.Render.Tests`, a `projects-N` shard builds its named projects, and `rest` builds its non-Render
test projects. Metal's `projects-1` also builds `Render.Tests`. The `rest` shard of `vulkan-native` also
builds `Render.Tests` for its shader-cache check. Unsharded paths still restore and build `KhaozEngine.slnx`.
Build selection leaves test selection and both coverage guards unchanged. `scripts/build-release-tests.sh`
preserves Release on every project reference with `ShouldUnsetParentConfigurationAndPlatform=false`. Otherwise
MSBuild resets references the built solution does not list to their default configuration, which is Debug.
Reduced shard solutions leave out most references, and the full solution leaves out
`native/KhaozEngine.Native.csproj` so its pack skips the staged native package. A build guard rejects any
Debug output on the fresh CI shard checkout. Native matrix and sync builds use
`scripts/build-release-tests.sh`, including reduced shard solutions. Engine shards do not build the
outside-solution renderer tooling or its offline verifier. The explicit `Renderer.Perf.Tooling.Tests` target
owns that process-test prerequisite.
The Windows-only NuGet cache still excludes every KhaozEngine extraction, and only runs on `main` save it,
because a 1.2 GB copy per PR ref pushed the repository past its Actions cache limit and evicted other
caches. PR runs restore the entry `main` saved. The
[measurement record](verification/2026-10-18-gpu-shard-build-cost-1472.md) compares scoped builds with per-OS
output sharing.

So a default-input dispatch expands to 4 Metal, 13 Linux Vulkan, 10 Windows Vulkan and 13 managed renderer jobs
plus the `sync` job.
The org shares five concurrent hosted macOS slots
([GitHub Actions limits](https://docs.github.com/en/actions/reference/limits)), which is why a merge group takes three of
them and leaves out what Linux has shown. Pull request runs keep one Metal golden job to leave slots for the landing gate.

Every shard keeps its leg's instruments: `strict` validation and full serialisation on Vulkan, the pool watch on
Windows, the debug layer and the device-evidence detector on Metal. **Coverage is guarded twice.** Before it runs
anything, each render shard lists every `Render.Tests` method on its own build and fails if any method matches no
slice of its backend's table or more than one. After the shards, one job per backend,
`<os> / <backend> / full suite`, reads a report from every shard and fails when a shard is missing, red or
cancelled, when a test project of the plan ran on no shard or on two, or when `Render.Tests` ran outside its
slices. The plan of a merge group has the projects that its source rules find, every other plan has the whole solution.
Each shard's report is read from the TRX files its suite wrote, one per test assembly, because Metal's
parallel detailed console output cannot attribute totals to an assembly. That job is the per-backend result in
the checks list, and its job summary carries the per-assembly totals summed across the shards. The software
legs' push path, a bake dispatch and a `renderTestFilter` dispatch stay one job per leg under their old names.

**Refreshing shard timings**

1. Pick a recent full run or landing and the comparable runs listed in the shard planner's header.
   Download each part that runs a render slice, including Metal's `projects-1`, with
   `gh run download RUN_ID -n shard-trx-BACKEND-SHARD -D RUN_ID/SHARD`. For Metal, use `metal-native`
   as the artifact backend for either plan and record the ordinary-project and window test steps separately.
   Read the job and step times with `gh run view RUN_ID --json jobs`.
2. Join each TRX result to its test definition by `testId`. Sum the durations of executed
   `KhaozEngine.Render.Tests` rows by fully qualified method name, including all the rows of each theory.
   For Vulkan, sum the proposed slice's methods and add the job time outside the render test host. For
   Metal, sum methods in each class, assign parallel classes in their start order to the first available of
   three workers, then add the serial collections. Replay the current slices the same way first. The measured
   job time less that replay holds setup, any build, the ordinary tests on `projects-1`, the window contracts
   on `render-2` and the error of the replay, so it can be negative. Add it to the replay of the new slices.
   Hosted machines differ by up to a third, so read the result as a range.
3. Move a costly method or class rule from the longest slice to a lighter one. Add an explicit rule for a
   method currently in the catch-all. Recalculate with the first matching rule taking precedence and compare
   the longest job across runs. Keep the catch-all last.
4. Run `python3 -B scripts/gpu-test-shards.py check-render BACKEND LISTING` on a fresh Render.Tests
   `dotnet test --list-tests` listing. Use `metal-landing` for the landing plan. The tooling fixture
   `scripts/tests/gpu-test-shards.test.sh` checks that every listed method is assigned exactly once and
   that the guard rejects overlaps and gaps.

The suite each leg runs is split by trigger, from measured hosted-runner cost
(`KE_GPU_TESTS=1`, `fail-fast: false`).

Metal uses the `landing` tier. Both Vulkan legs use the `scheduled` tier because full software-rendered
suites spend much of their time compiling pipelines. The managed renderer row uses the `weekly` tier. On selected
pull requests the three jobs use
the reduced selection from [`GOLDEN_FILTER`](../scripts/gpu-test-shards.py), which runs the goldens,
`FoliageGpuTests` and the managed bloom check
`BloomGpuTests.Bloom_reads_the_current_frame_before_mip_filtered_downscale`.

- **GitHub-hosted Metal NATIVE leg (`macos-26`)**: the engine's own `KhaozEngine.Gpu.Metal` backend
  (`KE_GRAPHICS_BACKEND=metal-native`) on the WHOLE test suite
  (`--filter "Category!=LiveSocket&Category!=Diagnostic"`) on selected pushes, nightly runs and
  dispatch. This includes every gating `[GpuFact]` and the headless suite, matching `ci.yml`'s exclusions. A merge group
  runs every gating `[GpuFact]` and the ordinary tests that need a Mac.
  LiveSocket tests
  need a live network peer. Tests marked `[Trait("Category", "Diagnostic")]` report instead of gating
  and run on demand by setting the dispatch input `renderTestFilter` to `Category=Diagnostic`, optionally
  narrowed with `&FullyQualifiedName~<probe-class>`. This includes the 39 renderer report-only probes.
  The four retained atlas, hold cadence, bounded cascade and FFT checks stay in the default filter,
  as described in [the renderer performance reference](RENDERER-PERFORMANCE.md#default-correctness-and-on-demand-probes).
  Capability gates and software-adapter refusals still apply, so software runs establish no hardware
  performance evidence. The full suite runs across four jobs on schedules and default-input
  dispatches, and a merge group has three. Metal ran
  on the dev Mac until [#552](https://github.com/APKiwiOrg/KhaozEngine/issues/552) moved it to a hosted runner,
  and the runner is pinned to `macos-26` by number rather than to `macos-latest` so an image promotion cannot
  move the GPU under a golden gate. It OWNS the `metal-native` golden family since `17.41.0`, exactly as the
  other two legs own theirs, so it verifies the committed `.metal-native.txt` grids on the same real GPU and
  bakes them on a bake dispatch.
  `ComputeTimestampGpuTests` logs the timestamp counter-set, stage and blit boundary probes, trial-buffer
  success, branch and calibrated period. Apple Paravirtual may report unsupported, which must execute
  the negative pool-creation branch and leaves that GPU gate unmeasurable. Supported real Apple GPUs
  must run the positive compute/draw path. Metal uses fixed marker passes, GPU event dependencies and
  GPU-side counter resolve, then calibrates ticks from correlated hardware clocks. Marker cost stays
  in instrumented GPU time and is never subtracted. Budget timing requires separate owner approval.
  Three things were this leg's rather than the incumbent Metal leg's and are simply this leg's now. It sets
  `KE_METAL_REQUIRED=1`, for the reason the Vulkan leg sets its own equivalent below. It arms `MTL_DEBUG_LAYER=1` on every run and `MTL_SHADER_VALIDATION=1` on the
  deep tier, which are Metal's two validation tiers. And it arms `MTL_CAPTURE_ENABLED=1` on the `capture`
  dispatch tier alone, which is what lets the frame-capture suite really start a capture and write a
  `.gputrace` bundle rather than only assert that an unarmed process refuses to.
  **A dispatch therefore picks one of three shapes** (`tier`: `push`, `deep` or `capture`), because no two of
  this leg's three Metal variables can usefully share a process:
  a capture cannot share one with `MTL_SHADER_VALIDATION` (the manager
  reports the GPU-trace destination as supported and `startCapture` returns false anyway), and, measured for
  [#614](https://github.com/APKiwiOrg/KhaozEngine/issues/614), **a capture displaces the debug device too**. On
  real Metal (Mac14,6 / Apple M2 Max, macOS 26.6.1 build 25G76), one row under `KE_GPU_TESTS=1`
  `KE_GRAPHICS_BACKEND=metal-native` at detailed verbosity:

  | launch environment | what `MetalGpuDevice` reported |
  | --- | --- |
  | `MTL_DEBUG_LAYER=1` | `The device class is MTLDebugDevice`, no disambiguation warning |
  | `MTL_DEBUG_LAYER=1 MTL_SHADER_VALIDATION=1` | `The device class is MTLDebugDevice`, no warning. The debug layer wins the class when both are armed |
  | `MTL_SHADER_VALIDATION=1` alone | `The device class is MTLGPUDebugDevice`, no warning. Hosted `macos-26` answers `MTLLegacySVDevice` for the same environment, see below |
  | `MTL_DEBUG_LAYER=1 MTL_CAPTURE_ENABLED=1` | `The device class is CaptureMTLDevice`, plus the WARN that the run `is probably NOT validated` |

  These rows describe device-class disambiguation. The separate `KE_METAL_VALIDATION` request checks each
  required launch variable: `on` requires the debug layer, and `shaders` requires both layers. A shader-only
  device is correctly reported as validated while still warning if a requested debug layer is missing.

  **Shader validation alone has TWO class spellings, and that is what
  [#628](https://github.com/APKiwiOrg/KhaozEngine/issues/628) turned out to be about.** That issue was filed on
  run `31874140088`, where hosted `macos-26` under `MTL_SHADER_VALIDATION=1` alone reported `MTLLegacySVDevice`
  and the engine emitted 99 copies of a warning calling a validated run unvalidated. The same launch environment
  on the M2 Max above reports `MTLGPUDebugDevice`. Both are shader-validation wrappers, so the disambiguation
  asks whether ANY validation wrapper is holding the device rather than whether one named class came back:
  pinning it to either spelling would put the false warning back on the other machine. Only `CaptureMTLDevice`
  and the driver's own class read as unvalidated now, and the WARN names whichever of the two variables was
  actually armed.

  `MTLDebugDevice` is the class that performs the API validation, so the arrangement this replaces (capture on
  every trigger except the deep dispatch) left tier one INERT on every push, pull request and cron this leg has
  ever run. Every unattended trigger takes the debug-device shape now, and the capture's 2.5-second cost
  (`KhaozEngine.Render.Tests` at `Category!=LiveSocket` under `KE_GRAPHICS_BACKEND=metal-native` with
  `MTL_DEBUG_LAYER=1`, on an M2 Max: 22.4s without it against 25.0s with it) stopped being the deciding
  argument the moment the real cost turned out to be the instrument rather than the clock. What that trade
  costs, stated rather than glossed: `MetalFrameCaptureTests`' positive arm, the one that starts a capture from
  the native queue pointer and asserts the bundle, is attended-only coverage now, and its negative arm is what
  every unattended trigger runs.
  **Two guards keep that exclusion true, because the re-tier above is only a set of comments an editor is free
  to not read.** The first is a step at the top of the matrix job, before the checkout, on the macOS legs. It
  reads the same job variables the test step arms and fails the job when an UNATTENDED trigger (push, pull
  request, cron) would run with both `MTL_DEBUG_LAYER` and `MTL_CAPTURE_ENABLED` set, and it asserts the inverse
  as well, that the `metal-native` leg really does carry the debug layer with the capture empty there, because
  "not both" is also satisfied by arming neither. It is scoped to the unattended triggers on purpose: the
  `capture` tier arms both by design, and a universal assertion would red the one tier that chose the pair.
  The second guard reads the DEVICE rather than the workflow. `MetalCaptureDisplacementTripwire` in
  `KhaozEngine.Render.Tests` promotes the engine's "armed and nothing is validating" warning to a test
  failure on an unattended CI run, so a leg cannot report six thousand green rows under an instrument that was
  displaced. It asks the engine's own `MetalValidation.ClassifyDevice`, so there is one predicate rather than
  two: it passes `MTLDebugDevice`, `MTLLegacySVDevice` and `MTLGPUDebugDevice` (all three validate, the last two
  being the same shader-validation wrapper under the two spellings measured across machines) and fails
  `CaptureMTLDevice` and the driver's own class, naming the capture as the displacement when the capture is
  armed. Off CI, and on an attended dispatch, it stands down and the warning is the whole answer. The two layers catch different things:
  the workflow step catches a bad tier edit at authoring time on the first push, and the tripwire catches a
  displacement this repository did not cause, such as a runner image that starts injecting the variable.
  **The deep tier is a DISPATCH and nothing else, and the cron does not arm it**
  ([#617](https://github.com/APKiwiOrg/KhaozEngine/issues/617)). Its first ever armed run failed 186 of 6201
  rows on this leg (run `31581572414`), with every golden reading back as exactly the pass clear colour: the
  clears landed and no draw produced a fragment, across every unrelated subsystem at once. Three readings say
  the rung is what broke rendering on this runner, rather than the rung reporting an engine bug. The same
  commit, suite and rung are fully green on real Apple silicon (6202 passed, 0 failed, 0 skipped on an M2 Max
  under macOS 26.5, with the host's own log confirming tier `Shaders` and a device class of `MTLDebugDevice`).
  The rung's COST has the wrong sign on the runner: on that same M2 Max it multiplies this leg's own test
  assembly by 3.5x to 4x (`KhaozEngine.Render.Tests` at `Category!=LiveSocket` under
  `KE_GRAPHICS_BACKEND=metal-native`, measured on two sittings), where on the hosted paravirtual device the
  armed run was 29% FASTER than the same leg's debug-layer-only run (7m46s in run `31581572414` against 10m54s
  in run `31585988023`), which is work being dropped rather than instrumented. And the assert error mode below
  means an objection would have aborted the host, which did not happen, so nothing objected.
  What none of that establishes is that the ENGINE is clean. The paravirtual failure stays unresolved until
  the first armed artifact taken with the sink configured, because a `MetalDeviceLossLatch` command-buffer
  failure fits the observed shape exactly: it logs, it flips the device's liveness, it fails no row, and drains
  against a dead device return immediately, which is a run that is faster and clears to the pass colour without
  drawing. That is the same silent-loss mechanism
  [#614](https://github.com/APKiwiOrg/KhaozEngine/issues/614) carries as a live candidate for its own varying
  failures on this leg, so one armed artifact is likely to answer both or neither. So a human aims that rung
  now, and the cron keeps the debug layer alone.
  **The control that issue asks for used to be a dispatch input**, `incumbentShaderValidation`, which armed
  `MTL_SHADER_VALIDATION=1` on the INCUMBENT Metal leg and nothing else. That leg was deleted in `18.0.0`, and
  the input with it, so the control is now a `tier: push` dispatch of this leg against a `tier: deep` one. The
  green incumbent leg on run `31581572414` was never the control it looked like either way, because it armed
  neither Metal variable.
  **The same runner drops `setDepthClipMode` Clamp, and only under the API validation layer**
  ([#682](https://github.com/APKiwiOrg/KhaozEngine/issues/682)). This is #617's shape rather than #614's:
  deterministic, and it flips cleanly with the instrument.
  `DepthClipModeGpuTests.DepthClipDisabled_KeepsTheHalfInFrontOfTheNearPlane` fails on this leg with the debug
  device armed and passes on the same image and the same device with it off (run `32559601885`, 6595 passed, 0
  failed), while real Apple silicon passes it WITH the layer armed. The clamp is derived and sent correctly on
  the failing leg itself, and forking the draw to the Veldrid incumbent's own four-argument selector did not
  move it (run `32559296816`, taken before that backend was deleted), so the engine is not the variable. The layer stays armed here, because it is the only
  Metal API-validation gate the engine has, so that ONE row is skipped by name on a virtualised adapter while
  the layer holds the device (`GpuFactAttribute.RequiresRealGpuUnderMetalApiValidation`, which reads
  `MTL_CAPTURE_ENABLED` too, since a capture displaces the layer and leaves nothing validating). The clip row
  and the derivation row stay unconditional, so a real regression in either direction still reddens this leg.
  **Neither Metal tier sets an error MODE, and the default is assert.** A validation error there aborts the test
  host rather than failing a row, so the rows that provoke the layer on purpose stand down in-process instead
  ([#591](https://github.com/APKiwiOrg/KhaozEngine/issues/591)). `MTL_DEBUG_LAYER_ERROR_MODE=nslog` stops the
  abort and reports nothing at all to the captured stream, so it is rejected: a tier that can neither fail nor
  testify is worse than none.
  **A failed command buffer is NOT a failed row**, which is the blindness #617 ran into.
  `MetalDeviceLossLatch` logs the driver's own description and flips the device's liveness, and nothing in it
  fails a test, so a leg can go red for a pile of unrelated-looking golden reasons with the real fault sitting
  in a log line. Until that issue, that line went nowhere at all: the test host configures a sink for the
  `Metal` log categories only when a Metal rung is armed, and the leg forwards the host's stdout at detailed
  verbosity on exactly the runs that arm one, which is every run of this leg. Those are the two halves it takes
  for the line to reach the artifact at all, and they read the same predicate, so the artifact cannot exist
  with the engine's half of it missing.

- **GitHub-hosted Vulkan native leg (1x)**: the engine's own `KhaozEngine.Gpu.Vulkan` backend
  (`KE_GRAPHICS_BACKEND=vulkan-native`), the reduced selection from
  [`GOLDEN_FILTER`](../scripts/gpu-test-shards.py), which runs the goldens, `FoliageGpuTests` and the
  managed bloom check `BloomGpuTests.Bloom_reads_the_current_frame_before_mip_filtered_downscale`, on
  `push`, `pull_request` and `merge_group` and the WHOLE suite on the weekly `schedule` and on
  `workflow_dispatch`, sharded across thirteen jobs as described above, with every
  full-suite shard serializing xUnit test collections (`-- xUnit.ParallelizeTestCollections=false`, one live
  device at a time on each runner). It OWNS the `vulkan-native` golden
  family since `17.41.0`, verifying the committed `.vulkan-native.txt` grids on lavapipe and baking them on a
  bake dispatch, and it pins `KE_VULKAN_DEVICE=llvmpipe` for the reason the Windows leg pins its adapter.
  **The lavapipe history belongs to this leg now**, inherited from the incumbent Vulkan leg that carried it
  until `18.0.0`. Chasing that leg's full-suite crashes (reproduced 4/4 in an amd64 container running the exact
  CI Mesa version, 25.2.8) surfaced four real engine defects, all fixed: concurrent device creation racing the
  Vulkan loader's dispatch setup (fixed by serializing device create/dispose process-wide in
  `KhaozEngine.Gpu.GpuDeviceContext`), mid-life GPU resource disposal racing queued async work (fixed by
  deferring destruction behind completion fences, or draining with `IGpuDevice.WaitForIdle` when no queue exists, as documented
  in `docs/USING-KHAOZENGINE.md`), and a teardown-order pair where a resource wrapper outliving its device
  drained or destroyed against the destroyed device (fixed by a shared liveness latch). The full PARALLEL suite
  on lavapipe still exhibits residual driver-side instability with delayed-corruption symptoms (a CoreCLR
  fatal, deliberately not chased), which is why the full suite runs serialized and why it measured 26m36s in
  run `32579723071`. The reduced selection keeps its existing parallel configuration.
  Native Vulkan `WaitForIdle` also collects resources retired before the call and the memory chunks their
  destruction retires, so headless and render-to-texture callers can reclaim resources without `Present`.
  Newer unfinished submissions retain their resources. Submission and fence polling do not collect the
  unordered retire list, so a loop replacing resources still needs periodic `WaitForIdle` or `Present`.
  Two more things are its own. It
  sets **`KE_VULKAN_REQUIRED=1`**, because the rows that need a real native device go DORMANT when the
  backend's functional probe refuses the machine, and a dormant row is not a skip, so on the one leg built to
  run them a loader regression would empty them into passes that assert nothing and the zero-skipped gate
  could not see it. With the variable set, that refusal throws and names what the probe objected to. And its
  full suite runs under **`KE_VULKAN_VALIDATION=strict`**, the first tier of the validation gate.
  `ComputeTimestampGpuTests` runs its supported branch on every Vulkan device whose selected graphics
  queue has timestamp bits and a finite positive period, including lavapipe when it reports support.
  Each native fact logs the branch, `timestampValidBits` as `validBits` and `timestampPeriod` as
  `periodNanoseconds`. The unsupported branch asserts pool creation refuses. Query pools reset and write
  outside rendering, with `vkCmdWriteTimestamp2` at `ALL_COMMANDS`. Resolve polls the completion fence
  before one `vkGetQueryPoolResults`, flags 5, stride 16, without `WAIT` or `PARTIAL`. Every availability
  word is checked. Each adjacent interval must be shorter than one wrap of the probed counter.
- **Vulkan sync-validation job (1x, `gpu-vulkan-sync`)**: the second tier. Core validation PLUS
  synchronisation validation uses its own selection over the golden subset and the compute suite, defined in
  [`.github/workflows/gpu-vulkan-sync.yml`](../.github/workflows/gpu-vulkan-sync.yml), on the native
  backend, on the `schedule` and on a non-bake `workflow_dispatch`. It is a separate job rather than a
  matrix leg because it runs a different
  suite for a different reason: synchronisation validation tracks every access and is slow, so it buys the
  subset where the barrier machinery lives instead of the serialized full suite. **It is the only instrument
  in this net that can see a missing barrier or a wrong image layout.** A software rasterizer executes with
  far stronger implicit ordering than a real GPU, so that class of defect passes every golden here and
  corrupts on the field GPU, on the one machine that is not in CI, and core validation does not catch it
  either. **The job gates on error severity itself, through a scan of the log it tees**, and the engine is not
  what fails it. `KE_VULKAN_VALIDATION=sync` deliberately does not latch or throw the way `strict` does, since
  the two rungs want opposite things from an error: `strict` stops at the first one, and `sync` finishes the
  sweep so one run reports every hazard rather than costing a run per finding. That leaves a tier with nothing
  to fail it, which matters because rollout gate 3 and MV6's VMA decline are both read off this job being
  green, so the scan step supplies the teeth at the CI level and engine-side latching stays strict-only by
  design. The scan matches the engine pump's own `Vulkan validation [Error]` format and the Khronos layer's
  `Validation Error:` message prefix, and it prints the count of validation lines at any severity on every run,
  so a scan that has quietly stopped matching anything is visible instead of reading as a clean sweep. The
  engine arm of that scan could not fire until [#565](https://github.com/APKiwiOrg/KhaozEngine/issues/565): the
  pump logged through an ambient facade nothing in the test process had configured, so it wrote to a no-op
  logger on every leg. The artifacts section below has what each producer contributes now.

**The validation layer is an install, not a knob**, which is why the tiers arrived with a workflow step
rather than a variable. Before them, `VK_LAYER`, `VK_INSTANCE_LAYERS` and `vulkan-validationlayers` had zero
hits across every workflow, script and source file in this repo, and the Vulkan legs' own layer enumeration
listed three Mesa and Intel layers with no Khronos validation among them. `VK_EXT_debug_utils` is an instance
extension, so the messenger the engine pumps messages through needs no install, but the LAYER cannot be
turned on with an environment variable. The install is scoped to the runs that arm a tier rather than to the
Linux leg as a whole, so a golden-subset push does not add an apt package it has no use for, and the layer
manifest is then CHECKED: a missing layer only WARNs and creates the device anyway, which would leave a
validation gate passing while validating nothing.

**Sync validation on Ubuntu 24.04 loads a pinned layer 1.4.363.1, not the distribution's 1.3.275.** Sync
validation in 1.3.275 ignores timeline waits, so it reports memory that is reused after a correct wait as a
write-after-read hazard. `native/scripts/ci_sync_validation_layer.py` holds the pin, and each sync step proves
that the loader takes this layer.

**Every validation-enabled CI instance requires a messenger (#1539).** Instance creation now refuses a
missing debug-utils messenger when `CI=true` (case-insensitive) or `CI=1`, before announcing validation as
active. This covers both validation tiers and every shard without depending on log parsing. Validation off
and non-CI warn-only sessions keep their behavior. Silk's optional extension-lookup string is a layer filter,
so engine lookups leave it unset. A headless source sweep guards this across the Vulkan backend, including
the surface and swapchain lookups. The separate
[window-system qualification](#vulkan-window-system-qualification) combines the native surface and queue
probe with a matched AppWindow payload from both providers.

`VulkanValidationComputeGpuTests.TheNativeMessenger_ReceivesAControlledValidationError` is the native
positive control. Its name selects it in the existing sync subset and the full strict suite's Vulkan shard.
It creates an isolated messenger, deliberately violates the reserved messenger flags rule, and requires that
one error reach the engine pump. Strict must also latch the same VUID. The established recording logger
captures this expected error instead of sending it to the suite log. The sync error scan has no exclusions.
A custom `renderTestFilter` can omit this control from the matrix selection, so include its name when
requesting a filtered strict proof. The separate sync job retains the control in its fixed subset.

**A dispatch can run the whole matrix with the GPU shader caches OFF** (`disableGpuDiskCache`, default
false). It disables the Vulkan disk cache through
`KE_VULKAN_PIPELINE_CACHE`, which accepts a directory path or one of
`off`, `0`, `false`, `no` and `none` to disable the cache. Blank values use the default local-app-data
location. The Vulkan pipeline cache is driver-produced data. Shader module reuse within a Vulkan device
is keyed by the effective SPIR-V bytes.

The prior cacheless investigation for [#614](https://github.com/APKiwiOrg/KhaozEngine/issues/614) measured
the retired Metal source-emission cache. With its historical harness on real Metal, the cold run
wrote 32 entries in about 3 s of emission and a warm run took 140 ms. The current Metal path
compiles bundled MSL to native libraries. Scene construction checks validate which bundled programs
were submitted, and native cache tests cover the Vulkan pipeline cache.

Historically the test step selected only golden-named tests, so any `[GpuFact]` class
without "Golden" in its name never ran on ANY backend (`Scene3DTextureUnloadTests`, `WaterQueueTests`,
`RenderServiceTests`, and dozens of other classes were never exercised on Metal or Vulkan). Every GPU
test runs in the Metal shards of a landing and on every leg on schedule and dispatch regardless
of what it is called. The name is not a CI contract, and neither is the directory: `[GpuFact]` classes live across
many namespaces (Render3D, Terrain, MapEditor, MapEditTool, ParticlesRender3D, Snapshot, and more, some
25 files outside `KhaozEngine.Render.Tests/Gpu` alone), so a path or name filter is not a coverage contract
either. The first full-suite sweeps surfaced 13 real Windows portability bugs, a dispose-before-submit
contract violation in three test classes that only Vulkan enforces, and the lavapipe host-crash
instability above - all of which the former golden-only filter had been hiding.

Metal and Vulkan refuse `Draw` and `DrawIndexed` without a bound framebuffer with
`GpuBoundFramebufferException`, `GpuBoundFramebufferRefusal.FramebufferNotBound` and the corresponding
`Command`.
`Begin` resets the recorded target, so every recording binds its own framebuffer
([#1688](https://github.com/APKiwiOrg/KhaozEngine/issues/1688)).

`Draw` (both overloads) and `DrawIndexed` require a graphics pipeline bound in the current recording.
`Dispatch` requires its own compute pipeline. Missing bindings throw `GpuRecordingStateException` with
`GraphicsPipelineNotBound` or `ComputePipelineNotBound`, the backend and `Command` (`Draw`, `DrawIndexed`
or `Dispatch`). Refusal precedes native commands, recorded operations, encoder or pass changes and consumption
of pending clears. Graphics and compute bindings are separate, survive framebuffer changes and pass boundaries,
and reset at `Begin`, so state from a prior recording cannot silently supply a forgotten pipeline
([#1690](https://github.com/APKiwiOrg/KhaozEngine/issues/1690)).

Metal and Vulkan constant-buffer binds share the `GpuDynamicBindingRangeException` refusals.
`OffsetMisaligned` reports a composed offset off the required alignment. `WindowOutsideSegment` reports
`rangeOffset + appliedDynamicOffset + rangeBytes > segmentStride`, checked before alignment. Both carry `Set`,
`Binding`, `RangeOffset`, `DynamicOffset`, `RangeBytes` and the ring's `SegmentStride` when present. Alignment also
carries `ComposedOffset`, `RingBase` and `AlignmentBytes`. An aligned window ending exactly at the segment end is
accepted ([#1689](https://github.com/APKiwiOrg/KhaozEngine/issues/1689)).

`KE_GPU_TESTS` accepts two values. `1` is strict (CI and the dev Mac): tests run, and a device-creation
failure is a test error, never a skip, so CI cannot go green with zero GPU coverage. `probe` is for
arbitrary machines: a one-per-process headless device probe runs the tests when a device exists and
skips them with the probe's failure reason when it does not.

A test may additionally declare a device CAPABILITY it needs: `[GpuFact(RequiresCompletionFences = true)]`
skips, naming the backend, on a device that reports no `GpuCapabilities.SupportsCompletionFences`.
Both backends support them.
This is the only skip strict mode allows. If no device can be created at all, the capability probe reports
nothing and the test still errors, so a leg with a broken device can never go quiet.

Two further declarations gate on the ADAPTER rather than on a capability.
`[GpuFact(RequiresRealGpu = true)]` skips on a virtualised adapter, for a row asserting that an effect is
visible at all rather than comparing a golden. `[GpuFact(RequiresRealGpuUnderMetalApiValidation = true)]`
skips only where a virtualised adapter and an armed Metal API validation layer MEET, which is the pairing
[#682](https://github.com/APKiwiOrg/KhaozEngine/issues/682) measured, so the row keeps running on real Metal
under the same layer and on the same adapter without it. Both name the adapter in the skip reason, and both
RUN when no device could be created, so a broken device stays an error.

### Golden test flavors

Two flavors of golden test exist, both conventionally named with `Golden` for discoverability (grep-ability,
not a CI filter contract):

- **committed-grid goldens** - render a scene, downsample, and diff against a committed per-backend reference grid
  via `GoldenCompare.AssertOrUpdate` (e.g. `GoldenSnapshotTests`, `CollisionOverlayGoldenTests`). A backend needs
  its own baked `.txt`.
- **property / invariant "goldens"** - assert thresholds or invariants on the rendered pixels instead of a
  committed grid (e.g. `SplatTerrainGoldenTests`, `SplatTerrainDistanceGoldenTests`). No committed grid.

**A committed grid sees the FINAL image and nothing else, which is a smaller claim than the family's name
suggests.** `MsaaResolveTargetGoldenTests` exists because of a measured case
([#603](https://github.com/APKiwiOrg/KhaozEngine/issues/603)): `Golden3D_HdrMsaa` drives the MSAA resolve path
six times per run, twice with a render encoder already open, and every one of the 91 goldens stayed green with
the first of `RenderResources.ResolveDepthNormal`'s back-to-back pair silently discarded. A 32x18 grid of
per-cell average RGB cannot see one intermediate target holding the previous frame. So that test reads the
resolve DESTINATIONS back after a real `Scene3D` frame and checks them against the same scene rendered on the
single-sample path, where those two textures ARE the MRT attachments and no resolve happens: one path checking
the other, in one session on one device, with nothing committed and nothing to bake. Its device-free sibling
`MsaaResolveWiringTests` asserts which resolves the pass records, from which source into which destination, in
what order, and needs no GPU at all. The general lesson is worth more than the pair: when a change lands on an
INTERMEDIATE target, ask what in the final image would have to move before assuming the golden family covers it.

| trigger                          | behaviour                                                                     |
| -------------------------------- | ----------------------------------------------------------------------------- |
| Selected pull request | Metal, Linux Vulkan and Windows Vulkan run the golden subset as one job each |
| Selected merge group | Metal runs the tests that need a Mac in three shards and publishes its suite verdict. Both Vulkan legs run the golden subset |
| Selected merge group reusing a PR run | Metal runs its three shards on the retained `osx-arm64` stage with the PR run's managed archives when the tree matches. The PR run's golden subsets stand |
| Selected main push without queue coverage | Metal runs the full suite in one job. Both Vulkan legs run the golden subset |
| `schedule` (weekly, Sun 18:00 UTC) | Full strict-validation Linux Vulkan suites for the stock and managed renderers, thirteen shards each, plus eight focused native renderer parts and the `sync` job |
| [Nightly Mac](#nightly-mac-run) (21:10 UTC, when main changed) | Four full-suite shards plus the focused native Metal renderer job on schedule. The Metal debug layer is armed and shader validation is off. Renderer tooling runs alongside them, and the strict header check after them |
| [Nightly Windows](#nightly-windows-run) (21:25 UTC, when main changed) | Ten Windows Vulkan full-suite shards plus eight focused native renderer parts |
| `workflow_dispatch` `bake=false` | All selected legs run their full suites by default. Both Vulkan legs are serialized, every leg is sharded unless `renderTestFilter` is set, and the `sync` job runs for the Linux Vulkan leg. Set `renderer=both` to include the focused native renderer jobs. `tier` picks the Metal leg's shape, where `push` (the default) is the unattended debug-device shape, `deep` is the opt-in shader validation tier that adds `MTL_SHADER_VALIDATION=1`, and `capture` adds `MTL_CAPTURE_ENABLED=1` instead. A `push` dispatch against a `deep` one is #617's control since `18.0.0`, the incumbent-leg input that used to be it having gone with that leg |
| `workflow_dispatch` `bake=true`  | **re-bake** (`KE_UPDATE_GOLDENS=1`) on the two owning legs with their stock providers, each writing its own family, uploaded as per-backend goldens. The Windows Vulkan leg and the managed renderer row sit it out. A bake is never sharded, so each family arrives as one `goldens-<backend>` artifact.  The `sync` job still does not run: it is a validation instrument over a subset rather than a producer of references, and the `vulkan-native` matrix leg bakes that family. The copy constraint that used to sit here died with row 4 of [#683](https://github.com/APKiwiOrg/KhaozEngine/issues/683): each leg's artifact is committed as it comes |

Software rasterizers on the runners (no real GPU):

- Linux Vulkan → Mesa **lavapipe** (`mesa-vulkan-drivers`). The lavapipe ICD manifest's name/path drifts across
  Ubuntu runner images (it is now `lvp_icd.json`, was `lvp_icd.x86_64.json`), so the workflow **discovers it at
  runtime** in the `mesa-vulkan-drivers` file list (`dpkg -L`, not a walk of the image) and points
  `VK_ICD_FILENAMES` + `VK_DRIVER_FILES` at it rather than hardcoding. A second step used
  to symlink `libdl.so` → `libdl.so.2` and `libvulkan.so` → `libvulkan.so.1`, because Veldrid 4.9.0's Vulkan
  binding P/Invoked the bare names that modern Ubuntu only ships versioned. Silk.NET resolves through its own
  native-context search and needs neither, so that step went with the Veldrid backend in `18.0.0`
  ([#540](https://github.com/APKiwiOrg/KhaozEngine/issues/540)).
  The leg additionally pins `KE_VULKAN_DEVICE=llvmpipe`, the device-level belt to the loader-level brace. The
  variable has exactly one reader, the native backend's physical-device selection.
- Windows Vulkan → a pinned **lavapipe** build, see the [Windows Vulkan leg](#windows-vulkan-leg). An elevated
  Vulkan loader ignores `VK_DRIVER_FILES`, so the setup script selects the driver through the registry.

**Linux native assets are staged beside the assemblies.** Silk.NET probes its distro-specific
`runtimes/<rid>/native` directory, while packages provide assets under portable RIDs. The shared
`KhaozEngine.HostNatives.targets` copies the portable host assets beside the apphost, where Silk can find
GLFW and OpenAL Soft. Foundation ships this rule through `build/` and `buildTransitive/`. The leaf
packages that carry native assets also link it for consumers that skip the umbrellas.
[Linux publishing](USING-KHAOZENGINE.md#linux-the-natives-land-next-to-your-assemblies-1800)

The historical GLSL compiler startup failure in [#691](https://github.com/APKiwiOrg/KhaozEngine/issues/691)
exposed the same resolver mismatch. Current graphics uses embedded shader bundles.

Net result: **every leg is blocking, none of them informational**, `metal-native` (macOS),
`vulkan-native` (Linux/lavapipe), `windows-vulkan-native` (Windows/lavapipe) and the weekly
`managed-vulkan-native` (Linux/lavapipe). The RASTERIZERS are long validated,
with months of green runs behind them under the Veldrid incumbent that used to share each one. The
BACKENDS block by design rather than by record: a native backend's CI leg is its continuous exercise, so it
gates from its first run, and their first recorded evidence is rollout gate 1 on
[#460](https://github.com/APKiwiOrg/KhaozEngine/issues/460),
[#529](https://github.com/APKiwiOrg/KhaozEngine/issues/529) and
[#566](https://github.com/APKiwiOrg/KhaozEngine/issues/566). The overall workflow is green only when every
selected leg verifies. A `bake=true` dispatch runs the two owning legs.

**There is no escape-hatch leg any more.** Each incumbent leg used to be deliberately uncoupled from its native
sibling's health, installing no validation layer, arming no Metal tier and setting neither `KE_VULKAN_REQUIRED`
nor `KE_METAL_REQUIRED`, because an escape hatch that goes red whenever the thing it escapes from goes red is
not one. #683 closed that question the other way: the incumbent is deleted, so a native backend going bad is
fixed rather than escaped from.

### Per-backend golden flow

1. **Push, pull request and merge group verify.** Each leg verifies the committed goldens of its own FAMILY (`.metal-native.txt`,
   `.vulkan-native.txt`). Since `17.41.0` every leg owns the family it verifies. A family with no committed goldens **fails with
   "golden ... missing ... bake it"**.
2. **Generate a new backend's goldens:** run the workflow manually with `bake = true`. Every leg renders
   with `KE_UPDATE_GOLDENS=1` and uploads artifacts named `goldens-<backend>`
   (`scene2d.<backend>.txt`, `scene3d.<backend>.txt`).
3. **Commit them:** download the artifacts, drop the files into `KhaozEngine.Render.Tests/Gpu/goldens/`, commit.
   Each leg's artifact is committed as it comes since row 4 of
   [#683](https://github.com/APKiwiOrg/KhaozEngine/issues/683) deleted the incumbent families and the copy
   invariant with them.
4. After that, the push/PR legs verify those backends instead of failing.

### Failure-evidence PNGs

A float-delta list tells you a cell moved but not what rendered. So on any non-trivial outcome the golden compare
also writes viewable PNGs (via the BCL-only `KhaozEngine.Imaging.PngWriter`) to `KhaozEngine.Render.Tests/Gpu/goldens-evidence/`
(gitignored; override the dir with `KE_GOLDEN_EVIDENCE_DIR`). Filenames are `<name>.<backend>.<kind>.png`:

- **compare failure** writes three, all at the captured `w`x`h`: `.got.png` (the frame as rendered), `.want.png`
  (the committed golden grid reconstructed as flat nearest-neighbour blocks, same dimensions), and `.diff.png` (a
  per-cell heat map: black = no diff, scaling to red toward 2x tolerance, with over-tolerance cells painted
  full-red with a black inner border so they are unmistakable). The three paths are appended to the failure text.
- **missing golden** writes `.got.png` so a brand-new scene can be eyeballed before its first bake.
- **bake** (`KE_UPDATE_GOLDENS=1`) writes `.bake.png` (the full-res capture) alongside each baked grid.
- **a passing compare** writes `.got.png` and its grid as `.got.txt` with `KE_GOLDEN_KEEP_PICTURES=1`.

CI uploads these as artifacts on the `cross-platform-gpu` matrix: `golden-evidence-<backend>` on any failed leg
(`if: failure()`), and the bake evidence rides along in the `goldens-<backend>` bake artifact. Every leg also
uploads `golden-deltas-<backend>` on `always()`, a few kilobytes of text rather than pixels: each compare
appends its worst-cell delta (via `GoldenDeltaLog`) to `golden-deltas.<backend>.txt` in the same evidence dir on
a PASS as well as a fail, and a failure-only upload could only ever show that number after something had already
broken. The two `<backend>` slots are the same token since `17.41.0`: the ARTIFACT is named for the leg and the
FILE inside it is named for the golden family the leg verified, and every leg now owns the family named after
it, so `golden-deltas-vulkan-native` contains `golden-deltas.vulkan-native.txt`. **THAT WAS NOT TRUE
BEFORE, and old artifacts still carry the old shape**: while the native backends were guests, a native leg's
artifact carried the SHARED family's filename, so downloading both Windows artifacts of a pre-`17.41.0` run
gives two same-named `golden-deltas.direct3d11.txt` files that are two implementations measured against one set
of references. The macOS pair is the one where mixing those up costs the most, because `metal` is the fleet's
cross-backend reference family.

**A sharded full suite appends the shard to every per-run artifact name**
([#1438](https://github.com/APKiwiOrg/KhaozEngine/issues/1438)): `golden-deltas-vulkan-native-render-3`,
`pool-watch-windows-vulkan-native-rest`, `vulkan-validation-strict-vulkan-native-render-1`, and likewise for the
golden, HLSL and crash evidence. On Metal that includes `metal-validation-debug-layer-metal-native-render-2` and
`device-evidence-metal-native-rest`: every shard is its own boot, so each records its own device and runs the
device-loss detector over its own log. Each artifact holds that shard's tests alone, so a full reading is every
shard's artifact for the backend. `vulkan-device-limits-vulkan-native` comes from the `rest` shard alone and keeps
its name. Each shard also uploads a small `shard-report-<backend>-<shard>` for the `full suite` job and its TRX
files as `shard-trx-<backend>-<shard>`, or `shard-trx-<backend>` without shards, kept a week, which carry the per-test durations the slice tables are
balanced from. Unsharded runs keep the names below unchanged.

Six artifacts carry no pixels at all and upload on `always()`, because each of them is read off a run that
PASSED:

- **`vulkan-validation-strict-vulkan-native`** and **`vulkan-validation-sync`** are the two validation tiers'
  test output, teed to a file as the suite runs. Warning and performance severities never fail a run, so a
  failure-only upload would discard the entire non-fatal half of what the layer produces, and a hazard the
  layer reports as a warning is still the thing the tier was installed to find. The interleaving with test
  names is the diagnostic: a validation message is only actionable next to the test that provoked it. The sync
  artifact keeps uploading on `always()` for a second reason too, now that the sync job's own scan step fails
  the job on an error-severity line: the gate goes red and the log that explains it survives the red.
  **Two independent producers put validation text in these logs, and only one of them is the engine.** The
  engine-formatted lines (`Vulkan validation [<Severity>] <VUID>: <text>`, written by `VulkanValidationPump`)
  appear only when the run armed a rung, because the test host configures a console sink for the log
  categories of the managed and the C++ Vulkan backend exactly then and leaves the ambient logger unconfigured otherwise
  ([#565](https://github.com/APKiwiOrg/KhaozEngine/issues/565)). The Khronos layer's own output
  (`Validation Error:` / `Validation Warning:`) is written by the layer on its own account and is independent of
  that sink. One line under the category `VulkanValidationLogHost` is written per armed run. That marker
  establishes that the sink was configured, not that a native messenger existed.
  CI now refuses a missing messenger and the native positive control proves delivery when selected. Older
  zero-message artifacts without a messenger remain unproven. Both armed test steps
  run at `--logger "console;verbosity=detailed"`, which is what forwards the test host's stdout at all and what
  supplies the `Passed <TestName>` lines the interleaving is measured against.
- **`vulkan-device-limits-<leg>`** is the `vulkaninfo` dump, which runs without `--summary` on purpose so the
  whole `VkPhysicalDeviceLimits` block lands rather than the driver and API version alone. No Vulkan device
  limit had ever been observable anywhere in this repo before that, so the native backend's descriptor model
  and allocator rest on spec minimums until the observed lavapipe values are recorded
  ([#541](https://github.com/APKiwiOrg/KhaozEngine/issues/541)). The artifact exists because those numbers have
  to be quotable verbatim into a design doc, and a job log is thousands of lines long and expires sooner.
- **`metal-validation-<tier>-<leg>`** is the Metal leg's suite output, teed the same way and
  uploaded for the same reason: the debug layer reports on stderr beside the test names, and the interleaving is
  the diagnostic. The tier in the name is read off the expression that arms it, so it cannot lie: `debug-layer`
  is every unattended run, `shader-validation` is a deep dispatch (where `MTL_SHADER_VALIDATION=1` adds
  in-shader bounds checking on top), and `capture` is a `tier=capture` dispatch, where the device is a
  `CaptureMTLDevice` and the layer is therefore NOT the live instrument. That last case is why the name has
  three cases rather than one: while the capture rode every unattended trigger, this artifact was called
  `debug-layer` on runs where the layer held nothing. A fourth case, the #617 control on the incumbent Metal
  leg, went with that leg in `18.0.0`. **Neither tier is a synchronisation
  validator**, and Metal has none at all, which is the one place this matrix is weaker than the Vulkan side:
  a missing read-after-write hazard across encoders has no detector anywhere in this net.
  On EVERY run of that leg this artifact also carries the engine's OWN Metal lines, which no earlier run of it
  could contain ([#617](https://github.com/APKiwiOrg/KhaozEngine/issues/617)): the armed tier and the device's
  Objective-C class from `CppMetalDevice` or `MetalGpuDevice`, and every failed command buffer from
  `MetalDeviceLossLatch`. The recorder admits log sources that start with `Metal` or `CppMetal`. A run
  with the sink configured ANNOUNCES ITSELF, one line under the category `MetalValidationLogHost`, and that
  announcement is what makes the artifact readable on its own. The line present with nothing after it is a
  clean run. NO Metal lines at all is a lost producer rather than a clean run, which is the state #617's
  artifact was in and could not report.
- **`device-evidence-<leg>`** is what the boot's GPU actually was, taken on the macOS leg after the test step:
  `system_profiler SPDisplaysDataType SPHardwareDataType` (the displays view alone is a zero-byte file on a
  headless runner, and the hardware one plus `sysctl hw.model` is what says which machine in the pool the boot
  landed on), the runner image version and OS, the engine's own device facts (the
  Metal probe's four reads, the reported capability set and the adapter description, from a filtered `--no-build`
  run of three device-reading rows at detailed verbosity, which is what forwards a PASSING row's output), the
  last 200 lines of the suite log, and `device-loss.txt`.
  **That last file is the named-line detector**, echoed into the job log as well so the reading needs no
  download. It answers the two questions every #614 boot had to be re-read by hand to answer. Was the
  instrument armed: the `MetalValidationLogHost` announcement proves the test host configured a Metal sink at
  all, and the device-class tally proves which Objective-C class actually held the device, which is a different
  question from which variables were set. And did the device go: `DEVICE-LOSS-OBSERVED` with the matching lines
  when `MetalDeviceLossLatch` fired, `DEVICE-LOSS: none` when it did not, plus buckets for
  `MetalCompletionHandler` errors, `MetalTimeline` dead-device drains and whatever the Metal runtime itself
  said. It is **read-only diagnosis and never a gate** (the leg's own test failure is already the gate), it
  names its known-benign exclusions rather than filtering them out, and it reports a missing suite log as
  UNREADABLE rather than as a clean run. It is the [#614](https://github.com/APKiwiOrg/KhaozEngine/issues/614)
  instrument: that leg's red runs name a test and say nothing about the machine, so the reading wanted is what
  DIFFERS between a red boot and a green one. **That is the whole reason it is not `failure()`-gated**: a
  failure-only capture produces a red boot's facts with no baseline anywhere to difference them against. That
  matters more since `18.0.0` than it did before, because the incumbent Metal leg that used to run beside it as
  a same-boot control is deleted, and a green run of this leg is the only baseline left. The step is `continue-on-error` with `|| true` on every command,
  because a diagnostic that can redden the leg it is diagnosing would be a second flake on top of the one being
  chased.
- **`pool-watch-windows-vulkan-native`** is the thread pool starvation watchdog's evidence from the Windows full
  tier ([#720](https://github.com/APKiwiOrg/KhaozEngine/issues/720),
  [#553](https://github.com/APKiwiOrg/KhaozEngine/issues/553)). `POOL_WATCH_ARMED` sets `KE_POOL_WATCH=1` for
  that tier alone, and `KhaozEngine.Server.Tests` and `KhaozEngine.MapEditor.Tests` then arm
  `ThreadPoolStarvationWatchdog` from `KhaozEngine.TestSupport`. Each armed host writes a `pool-watch-armed` line,
  then one `pool-starvation` line per episode of pool queue latency past two seconds. Heap dumps are off by
  default, including on this tier. An explicit diagnostic run can also set `KE_POOL_WATCH_DUMP=1` to request
  one heap dump on the first still-queued probe or episode that reaches ten seconds. Dumping suspends the
  process and can take minutes, so logging must not opt a test host into that operation. The armed line records
  whether dumping is enabled. An armed line with nothing after it is a clean run. Every leg writes TRX files,
  so an episode's timestamps can be laid against every test that was running beside it. An unsharded run's
  artifact carries those files from both passes. A shard's are in its `shard-trx-windows-vulkan-native-<shard>`
  artifact instead, kept a week ([#1461](https://github.com/APKiwiOrg/KhaozEngine/issues/1461)). Retention is three days. Explicit dumps use the same directory and can be read
  with `dotnet-dump analyze`, `threadpool` and `clrstack -all`.

A sync job on the C++ Vulkan provider retains `vulkan-sync-crash-stock` or `vulkan-sync-crash-candidate` for
seven days on failure. It
contains VSTest process diagnostics, the native stack of each crashed process as text, and the host's
OOM-kill counter before and after the suite. The suite runs under `scripts/vulkan_crash_stack.py`, which
reads each core dump on the runner and deletes it, under the rules of
[No memory in the evidence](#c-vulkan-run-on-a-real-nvidia-driver). A crash also leaves a notice in the job. The
step ends with 1 for every failure. The exit code of VSTest is `code` in `crash.json`, and `how` says whether the suite
finished, was killed by the kernel or was stopped as hung after 25 minutes. A kernel kill leaves no core dump, so use
`crash.json` and the counter alongside the existing blame sequence to investigate a missing test host.

No workflow may upload a process dump. `scripts/tests/dump-uploads.test.py` reads every workflow and refuses an
upload path that can take one, by its own name or with a folder that a dump option writes to. It follows a job into the
repository's own actions and into the scripts that its steps start. In a job that makes dumps
it also refuses a path or a dump folder that only a run can resolve. `actions/upload-artifact` is the one upload action it
can read, so it refuses every other.

[Product CI](../.github/workflows/product-ci.yml) selects dependency-based builds and headless tests and calls
the native GPU, terrain and tooling workflows for pull requests, merge groups and untested pushes.

## Other native correctness workflows

Foliage, terrain format and Windows console correctness use dependency scope on pull requests, merge
groups and main pushes. Product CI omits the terrain macOS row when it also calls the Metal leg,
whose golden and full filters both run `ContactTerrainGoldenTests` on the same native physics stage.
Foliage omits its macOS row when a merge group's scope selects the Metal shards, which run
`FoliagePlatformPinsTests` and `GroundCoverTraceTests`. Pull request foliage keeps all three OS rows
because the Metal golden subset omits those fixtures. A merge group whose tree and base match a PR run
that passed reuses that run's foliage and Windows console verdicts and runs no rows, as described in
[Merge groups reuse an exact-tree PR run](design/CI-SELECTIVE-TESTS.md#merge-groups-reuse-an-exact-tree-pr-run). Changes outside a workflow's inputs leave a
Scope result explaining the skip. Each workflow runs its full check weekly and remains
available by manual dispatch. For pull requests, a newer first attempt cancels the previous
first attempt. Merge groups use their head SHA. Reruns and pushes to main each use their own run group.

| Workflow | Sunday UTC | Hosted check |
| --- | --- | --- |
| `cross-platform-gpu.yml` | 18:00 | Full GPU suites on Metal and Vulkan, the managed renderer row and Vulkan sync validation |
| `foliage-conformance.yml` | 18:17 | One Release build of the MapDoc and Render test roots per OS. Both conformance filters must execute and pass every test on Linux, macOS and Windows |
| `terrain-format.yml` | 18:34 | One Release build per OS followed by the committed terrain certificate fixture on Linux, macOS and Windows |
| `windows-console.yml` | 18:51 | Build the probe and driver from source and verify subsystem and console behavior on Windows. Then the tests of the output streams, the console, the crash file, the window code and the start of a game, which have Windows code of their own that the Linux product suite never runs. Each must execute and pass |

## Authoring shaders that pass on every backend

Slang programs follow the [shader authoring rules](SHADERS.md#writing-a-program) for exact resource layouts,
Metal buffer indices and HLSL registers and graphics varyings. Bundled compute also requires the same
literal workgroup size on all three targets.

The backends do NOT fail the same way, so a shader that renders correctly on Metal can be silently wrong on
Vulkan. The golden matrix above has caught the failures below.

- **Keep fragment input interpolants contiguous from location 0.** The legacy terrain splat shader
  rendered flat white when the historical GLSL translator dropped an unused interpolant. A gap misaligned
  the remaining interpolant registers on Direct3D 11. In Slang, declare the fragment's live interpolants
  contiguously from zero. Give any extra vertex outputs locations above the fragment's live block.
- **Keep vertex input and fragment interpolant signatures contiguous.** A hole in the original cascade
  vertex input signature corrupted later draws on Direct3D 11. Cascade and point shadow stages use
  a negligible `1e-30` scale on unused vertex attributes so the HLSL keeps the full input layout. Inverted
  dissolve keeps its complement interpolant live before any cutout or interior-cut inputs.
  `EmittedHlslTests` checks the shadow programs' input signatures in the bundled HLSL.
  [HLSL varying rules](SHADERS.md#hlsl-varyings) describe the required declaration order.

- **Emitted MSL ends the fragment at a discard.** In the historical GLSL path, SPIRV-Cross emitted a bare
  `discard_fragment()`, and the rest of `main0` kept running on the discarded fragment. Once a
  shader grew, discarded pixels held stale memory in every colour attachment on Apple GPUs, with Metal shader
  validation clean, and the failures moved with unrelated code (issue #1411).
  Bundled Slang fragments discard in the entry and immediately return zero for every target. Helpers report a
  rejection to the entry. `MslDiscardTerminationTests` checks every Render3D fragment variant against an
  independent roster, including routes with zero discards. It also checks that the pulled point shadow shader
  exits its entry at every discard.
  MoltenVK translates SPIR-V itself, and the lit rigid model still leaves that stale memory in its colour targets
  where a discarded fragment is a pixel's only one, with either renderer. Two managed frames of a dissolving box
  over a bare background differ there, so a paired colour row on MoltenVK needs a surface behind its holes. It has
  to be drawn before them. Tile ground is drawn after the rigid model and does not fill them, so the tile world row of the
  interior cut fails there with either renderer and needs another Vulkan driver. The raw atlases of dissolving point
  shadow casters match there without a surface.
- **Texture sampling order follows the shader.** Metal uses the argument indices stored in the bundle.
  The higher-binding-first conditional pixel-readback case in
  `MetalConditionalTextureOrderGpuTests` verifies both runtime branches. Samples can be conditional
  and ordered as the shader needs. Existing shipped shaders may keep their historical sequence.
- **TAA key-shadow visibility is a format and capability contract.** Key shadows use the same explicit 16-fetch
  bilinear 3x3 comparison PCF on Metal and Vulkan. Lit variants export final visibility as R8 and
  transparent writers preserve it. Motion plus visibility requires five colour attachments. Below five, retain
  the supported four-attachment layout and filter-only resolve, with a one-time capability report. This does not
  raise the Vulkan device floor. Matched-sample MSAA visibility layouts explicitly resolve R8 before sampling.
  The shared mean uses finite current-centre/expected-history depths and finite samples, with relative tolerance
  0.02. Integer exponent tests preserve non-finite rejection under fast math. Strict `abs(d) > 0.1` compares
  stored R8 means. Under round-to-nearest UNORM conversion, an exact input 0.1 stores as 26/255. A driver that
  truncates stores 25/255 instead, so the exact boundary case differs because release compares stored values.
  Release clears lock/hold only and retains weight/display share.
  Both entries preserve exact visibility bytes, jitter and state decisions. Hardware colour is exact, with
  only the existing software-Vulkan colour exception. Histories follow colour lifetime and copy once per frame.
  The [amendment 35 proof](design/TEMPORAL-RESOLVE.md#plan-amendments) records per-driver
  accepted tail, rim and grain costs. A Vulkan zero-message count is not independent validation evidence when
  the loader could not create a `VK_EXT_debug_utils` messenger, even if a historical status line says ACTIVE
  and STRICT. CI now refuses that state. The lookup fix and native positive control still need an approved
  hosted Vulkan run before they establish new native validation evidence.
- **A texture LOD bias that must hold on every backend scales the tap's gradients, never sampler state and never a
  `bias` argument.** Metal samplers carry no LOD bias (`GpuCapabilities.SamplerLodBias` is false there), so a
  sampler's `mipLodBias` applies on Vulkan and is dropped on Metal (`SamplerLodBiasGpuTests` builds
  one on every backend). `texture(s, uv, bias)` cross-compiles to an MSL `bias()` argument, to HLSL `SampleBias` and
  to the SPIR-V `Bias` operand, but on Apple GPUs that argument through an anisotropic sampler does not shift the LOD
  as it does through a trilinear one: a dark model texture at Quality measured 18 percent over its error baseline
  through it at 16x and exactly on it through scaled gradients
  ([#1776](https://github.com/APKiwiOrg/KhaozEngine/issues/1776)). A `textureGrad` tap with both gradients scaled by
  `exp2(bias)` moves the isotropic and the anisotropic LOD by exactly the bias everywhere, whatever rule a backend uses
  for a bias argument, so every material tap takes
  that form. Bundled models use `SampleGrad` in `khaoz.material`. Splat, tile and relief ground
  hoist the world-position derivatives in `khaoz.ground` and pass them to `SampleGrad`.
  A gradient scale of 1.0 leaves the tap unchanged on every backend when temporal anti-aliasing is off.
  `MaterialMipBiasShaderContractTests` fails a material program that samples around it.
- **A 1x1 default material texture keeps the device's linear sampler, never an anisotropic one.** Real model
  material maps sample through the anisotropic material sampler, but each slot that falls back to its 1x1 default
  (white albedo, flat normal, zero roughness, white emissive) binds `IGpuDevice.LinearSampler`, because every map
  has its own sampler binding (`ModelRenderer.MaterialSampling.cs`). An anisotropic filter averages several probes,
  and nothing in any backend's contract promises that such an average of one constant texel returns that texel to
  the bit. The defaults therefore keep the sampler that has sampled them exactly on every backend since
  5.35.1, which is what keeps every untextured mesh byte-identical at any anisotropy.
  `MaterialSamplerBindingTests` fails a set that binds a default through the material sampler.
- **lavapipe reports anisotropic filtering and samples the material tap trilinearly.** The Vulkan backend creates
  the material sampler with `anisotropyEnable` and a maximum of 16 whenever the device reports
  `samplerAnisotropy`, and lavapipe reports it, but llvmpipe returns the trilinear image through the model tap:
  `MaterialAnisotropyGoldenTests` measured the same far-band contrast at 16x and at 1 (0.0346), where Metal keeps
  2.55 times as much. The Vulkan leg's goldens of textured scenes therefore carry the trilinear look, and that test
  holds lavapipe to the trilinear image as it holds a device without the feature. Apple GPUs filter
  anisotropically, so the property is measured there.
- **A read map drains the device.** `Map` of a staging resource for reading waits for the whole device on Metal and
  on Vulkan, so no readback through `Map` is free of a stall. That is why the temporal counts are sampled on request
  (`Scene3D.RequestTemporalCounts()`) rather than every frame. The one read that never stalls is
  `IGpuDevice.TryReadBuffer`, which collects a recorded staging copy only after its fence reports completion and
  answers `false` until then on every backend (`ComputeAsyncReadbackGpuTests`).
- **One uniform buffer per pipeline, RETIRED.** The rule was written against the Veldrid Metal
  backend, where a STAGE referencing fewer buffers than the declared layout array puts before them made
  Veldrid's per-kind declaration count and SPIRV-Cross's emission disagree: a fragment function reading set 1
  alone was emitted at `buffer(0)` and written at `buffer(1)`, so it read a slot nothing wrote. Measured 2026-08
  on an M2 Max, two of the three multi-uniform-buffer shapes bound correctly on that backend and only the third
  failed. The native Metal backend binds all three using the indices stored in each compiled bundle. That backend was deleted in `18.0.0` and the rule was lifted by
  [#604](https://github.com/APKiwiOrg/KhaozEngine/issues/604), which unfolded the splat and GPU-skinning
  combined buffers and deleted the `MslBindingOrder.CheckPrefix` validation that enforced it, then by
  [#727](https://github.com/APKiwiOrg/KhaozEngine/issues/727), which unfolded the tile-ground one, and finally by
  [#407](https://github.com/APKiwiOrg/KhaozEngine/issues/407), which unfolded the skinned shadow pass's and left no
  combined buffer in the tree. A new pipeline spreads its uniform buffers however it reads best.
  `docs/DEPENDENCY-SEAMS.md`'s "ONE uniform buffer per pipeline" section is the full history and the
  measurement.
- **A new render feature needs a pixel-READBACK assertion, not just "it did not throw".** Any `[GpuFact]` test
  runs in the Metal shards of a landing and on every leg on schedule and dispatch, regardless of its name,
  so this is no longer a naming trap, but the underlying lesson stands: the original splat tests asserted no
  throw with no pixel readback, so a leg ran them and still let the white-terrain bug through.

For a backend-specific failure, inspect the payload in the owning project's generated
`obj/Release/net10.0/khaoz.shaders.json` after a normal Release build. Select the program id and variant,
then the affected stage. Its `hlsl` and `msl` fields contain source text, `entryPoint` names the native
function and `spirv` contains base64-encoded bytes. Decode those bytes before passing them to
`spirv-dis`. For example, extract the fragment HLSL for the default blit:

```bash
jq -r '.programs[] | select(.id == "post.blit" and .variant == "") | .fragment.hlsl' KhaozEngine.Render3D/obj/Release/net10.0/khaoz.shaders.json
```

For a shipped assembly, use `GpuShaderBundle.FromAssembly` to select the same key and stage.
The historical [shader corpus](../KhaozEngine.Render.Tests/Gpu/shader-corpus/README.md) preserves
legacy emissions and layout comparisons. Use the bundled payload for current compiler or binding analysis.

## Remaining productization gaps

This release delivers the **verification mechanism**, not a finished cross-platform product. Open items:

1. **Windowed-app native bundling (mostly resolved).** The headless golden tests use `CreateHeadless`
   (no window), so they need no windowing natives. The [stock window host](../KhaozEngine.Windowing/README.md#native-desktop-provider)
   is the SDL3 linked into the native RID asset, and the Silk host brings GLFW for every desktop RID, so a shipped
   windowed game needs no window library installed. Windows and Linux need a Vulkan 1.3 driver. The remaining
   work is run-verifying the windowed path on Windows/Linux
   hardware (the headless matrix above does not open a window).
2. **There is no OpenGL backend and there is not going to be one.** The engine never wrote one, the incumbent's
   was never verified, and `OpenGL` is a RETIRED `GpuBackendKind` member since `18.0.0`: the token still parses,
   so a script that sets `KE_GRAPHICS_BACKEND=gl` keeps working, and it runs the platform's own default and
   warns. No `.opengl` golden family exists and none ever will.
   (Clip-space Y is not a baked Metal assumption. `GpuClip` derives the clip-Y sign from `GpuCapabilities`,
   and every current backend reports upright clip Y, Vulkan through a negative-height viewport.)
3. **Deferred port-hardening.** Two items are scoped but not yet built: GPU device-lost / device-removed
   handling (recreate the device + resources on a lost swapchain) and a central `Platform` OS-info seam
   (one place that answers OS / RID / capability questions).
4. **Mobile (Android / iOS) is a separate project.** It needs native windowing/lifecycle, Native AOT, and
   build-time shader pre-compilation - not covered by this desktop matrix.
