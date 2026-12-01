# KhaozEngine.Native

`khaoz_native` exposes an engine-owned C11 ABI from one C++20 library per supported RID.
`native/KhaozEngine.Native.csproj` owns the generated C# imports, the ABI handshake and native
module resolution. The package carries the managed interop assembly and the four native RID assets.
Consumers restore prebuilt binaries through NuGet and need no shader or C++ tooling. The managed
project builds without a stage. The loader and ABI fixture project runs outside the default solution.

## Build and test

Use CMake 3.28 or newer, Ninja and Python 3.12 or newer. Configure and build on the host that
matches the RID. The Windows build uses an x64 MSVC developer shell. Qualified builds read
native inputs from the current commit. In the example, `native_build` is an absolute path
to a new directory. The shipping build matrix and toolchains come from
[`ci/build-recipe.json`](ci/build-recipe.json). Product CI installs the recipe's exact CMake and Ninja
versions from SHA-256-pinned release archives on every shipping RID. Qualified staging compares
the recorded tool versions, compiler and build image with the recipe. The macOS and Windows
compiler and image rules allow the hosted runner's AppleClang and MSVC versions to roll.

| RID | CMake preset | Runtime requirements |
| --- | --- | --- |
| osx-arm64 | `macos-arm64` | macOS 15.0, baseline NEON and system libc++ with extensive hardening |
| win-x64 | `windows-x64` | SSE2 and static MSVC CRT |
| linux-x64 | `linux-x64` | SSE2, glibc 2.28 ceiling and static libstdc++ and libgcc |
| linux-arm64 | `linux-arm64` | Baseline NEON, glibc 2.28 ceiling and static libstdc++ and libgcc |

```sh
python3 -B native/scripts/build-qualified.py osx-arm64 macos-arm64 "$native_build"
(cd "$native_build/source/native" && ctest --preset macos-arm64 --test-dir "$native_build" --no-tests=error --output-junit "$native_build/ctest.xml")
python3 -B native/scripts/check-required-tests.py "$native_build/ctest.xml" --suite ctest
mkdir -p local-feed
KE_NATIVE_TESTS=1 dotnet test KhaozEngine.Native.Tests -c Release --filter Category=Native \
  -p:KhaozNativeLibPath="$native_build" -p:KhaozNativeFixturePath="$native_build"
```

The `linux-x64-asan` preset enables AddressSanitizer and UndefinedBehaviorSanitizer. Builds use
vendored sources from the checkout. See [Native third-party dependencies](third_party/README.md)
for the offline hash check and explicit refresh command. A selected domain can list its manylinux
build packages in `native/ci/linux-packages/<domain>.txt`, one package per line. The hosted Linux
build installs the union for core and the selected domains before CMake runs. Ubuntu sanitizer
and lint jobs use the same domains and install their prerequisites from
`native/ci/linux-lint-packages/<domain>.txt`.

## ABI ownership

`include/khaoz/khaoz_core.h` defines the library-wide ABI version, fixed-width status type, Cdecl
entry points and thread-local UTF-8 diagnostics. Error codes carry the stable failure contract.
`khaoz_last_error_message` returns the full byte count excluding NUL. A non-null destination with
positive capacity gets a NUL-terminated byte prefix. The diagnostic store substitutes an ASCII
fallback for invalid UTF-8. C++ status-returning entry points use the ABI guard to translate
exceptions. Domain APIs use sized, versioned descriptors and checked opaque handles owned by the
native allocator. Core queries initialize no domain state.

Each line of `areas.txt` is an `area domain` pair. The area owns `include/khaoz/khaoz_<area>.h`,
`exports/<area>.txt` and generated `managed/KhaozNative.<Area>.g.cs`. The umbrella
`include/khaoz/khaoz_native.h` includes each public area header. Core always builds and generates
its imports and shared binding attributes once. Optional domains register sources and dependencies
from `src/<domain>/CMakeLists.txt` when selected in the semicolon-separated
`KHAOZ_NATIVE_DOMAINS` cache value. Use `khaoz_native_objects` for library sources,
`khaoz_native_tests` for native tests and SYSTEM includes for vendor headers. Link
`khaoz_native_warnings` to first-party targets.

CMake derives the linker allowlist from the selected areas. The ABI checker compares the linked
exports with that same selection. Pass its `--domains` argument the configured
`KHAOZ_NATIVE_DOMAINS` value for a library with optional domains. The source check parses the
umbrella in C11 for all four targets and checks area ownership and vendor vocabulary in both the
headers and generated imports.

```sh
dotnet tool restore
sh native/scripts/generate-bindings.sh
sh native/scripts/generate-bindings.sh --check
python3 native/scripts/check-native-abi.py --source
```

## GPU domain

The `gpu` domain implements headless C++ Vulkan transfers and shader module creation. Product CI builds it into
all four RIDs. The library loads without a Vulkan driver. Device creation resolves the system
loader and requires a Vulkan 1.3 graphics queue, timeline semaphores, synchronization2 and
host-visible memory. A missing instance-version export is treated as a Vulkan 1.0 loader.
An error returned by that export carries the original function name and result. A caller can pass a name or a synchronous selection callback. The managed
candidate applies the same environment selector and frozen adapter pin as the managed provider.
Selection uses an enumerated snapshot and may create another device before returning.
The qualification job sets `KE_VULKAN_DEVICE=llvmpipe` and requires the Mesa software adapter.
The sized `khaoz_gpu_device_describe_v2` record reports the adapter's
`maxPerStageDescriptorStorageBuffers` for fragment layouts. Initialize its size and version
before calling. The legacy describe entry keeps its original output layout.

GPU input descriptors use size and shape version fields. Device, buffer, texture,
sampler, shader program, resource layout, resource set, command list and fence handles are
opaque 64-bit tokens. They are valid only in the
creating process.
The refusal record supplies a reason and, for ownership and kind refusals, the offending
handle and the expected and actual identifiers. Vulkan call failures carry the function name and result.
The core thread-local error buffer also carries a human-readable diagnostic.

The candidate supports buffer and texture upload, copy, staging map and fenced readback.
Textures can be single-sample 2D images, arrays, single cubemaps or CPU-mappable staging
resources. Supported formats are RGBA8, BGRA8 and R8 UNorm, R32, RG16, RGBA16 and RGBA32
float, subject to the adapter's format and shape limits. Texture transfers select mip levels
and array layers. Regional copies accept color formats with the same texel size. Staging maps
expose mip 0 and layer 0. An ordinary map reserves its staging resource before waiting,
flushes setup, and drains for read modes.
A write map waits only through the staging resource's last submitted use before exposing
host memory. A fenced texture map checks the fence and last submitted use without draining.
Texture setup batches initial layout transitions and uploads until the next submit, map or drain.
Mip generation supports partial or full sampled 2D color chains with one layer and one sample.
The adapter must support the requested sampled image with both transfer usages and the source,
destination and linear filter blit features. Mip generation ends an open rendering pass, then
blits each level to the next while preserving level zero and retaining the image until completion.
Each recording tracks layouts by image, aspect, mip and layer and restores resting layouts
when it ends. Upload storage is reused after the
completion timeline releases it. Samplers support point and linear filters and use
anisotropy when it is available. LOD bias is disabled on portability-subset adapters.
Compiled graphics programs supply SPIR-V, entry names, precision flags and reflected
bindings. The device caches modules by the effective words, entry name and precision.
Precise shaders require the adapter's binary32 signed-zero, infinity and NaN preservation.
Creation releases the device mutex for module lookup and driver work. Teardown waits for
active creation before releasing the module cache.
Resource layouts cache native descriptor set layouts by descriptor type and graphics
stage visibility in binding order. Resource sets allocate from shared pools with separate
budgets for each descriptor type and set slot. A set owns strong references to its layout
and resources. Its final reference returns the allocation to the pool, so a recording can
keep the full set alive through submission retirement. The descriptor profile covers plain
and dynamic uniform buffers, read-only structured buffers, sampled textures and samplers.
Graphics pipelines compile from the program's shader modules and entry points. Each ordered
set layout list shares one pipeline layout. Dynamic rendering takes the color and depth formats
from the pipeline description, and the driver cache lives in memory for the device's lifetime.
The pipeline and its layout stay alive through any recording that retains them.
Color and depth attachments and graphics pipelines are single-sampled. The C device description
reports separate format masks for attachment-only and sampled attachment use. Pipeline admission
uses the same attachment usage flags as texture creation and capability reporting, including
the transfer destination needed for the initial clear. Attachment creation queues a clear to
transparent black or zero depth and stencil in the device's setup recording.
The clear covers every mip and layer and returns the image to its resting layout. Framebuffers
retain their textures and use mip zero and layer zero. Rendering opens on the first draw and flushes
pending clears at a framebuffer change, before a transfer or at command-list end. Combined depth
and stencil share a layout transition and have separate store actions.

Graphics pipelines accept packed float vertex attributes, declared or computed strides and
per-vertex or per-instance stepping. Vertex and index binds record byte offsets, with 16-bit and
32-bit index formats. Indexed and non-indexed draws forward their instance counts and starts.
Indexed draws also carry a first index and signed base vertex. Pipeline creation checks the
named vertex entry point's user inputs by location and numeric class. Scalar integer and
Boolean specialization expressions use their default values to determine array lengths.
An unsupported construct in such an expression returns its opcode in `invalid_value`.
Vertex attributes, strides and bound offsets are component aligned. Portability stride and
attribute-end limits apply to the matched input descriptions sent to Vulkan.

Draws check non-indexed vertex windows and all instance windows within the bound buffers.
The device leaves robust buffer access disabled. Indexed vertex values plus the signed base
vertex must address valid elements in each per-vertex stream, even for GPU-written indices.

A framebuffer bind sets a full viewport and scissor. Draw preparation checks output signatures,
required resource sets and geometry buffers before recording. It refuses sampling a bound
framebuffer attachment. Deferred resource set binds emit one zero offset per dynamic uniform
for an ordinary bind. A nonzero byte offset selects a window within the set's single dynamic
uniform. Buffer transfers order the written range after earlier graphics reads, including
vertex and index input. Recordings retain geometry buffers, pipelines, sets and attachments
through submission completion. Eligible color textures support recorded mipmap generation. Depth
transfers, multisampling, compute, timestamps and presentation are unavailable.

Submission and recording operations serialize per device. Every drain flushes pending setup,
snapshots the submitted timeline and releases the device lock before waiting. The timeout
bounds waiting for GPU completion and lock admission. Successful drains collect recordings
through their captured timeline value. Driver submission and destruction run as CPU work
outside the wait budget. Fence polls and fenced buffer readback
return not-ready if the registry or device is busy. Buffer readback validates token generations,
ownership, the staging window and device fault status before trying either lock. A busy buffer
read leaves its destination untouched.
The published handle slots keep that metadata readable without locks. Fence polls, fenced texture
maps and buffer readback only observe completion. Submit, ordinary maps, explicit resource
disposal and successful drains release completed recordings outside the device lock.
A descriptor free defers while its pool is busy. All release points retry these frees for
already retired work, and subsequent allocation services the pending frees before using pool capacity.
Recordings retain their resources through observed completion, including a submission that
reports device loss after it may have accepted the work. Teardown waits for device idle even
after loss before releasing outstanding recordings, resources and caches. An inconclusive
teardown leaves native children available for retry.
A managed child disposed during teardown is revoked immediately. A successful teardown
or entry to the next untimed drain releases its native token.

Validation can be off, logging, strict or synchronization validation. The driver callback copies
diagnostics, and the ABI delivers them outside native locks at blocking call boundaries.
If a sink is already delivering diagnostics, drains and maps leave messages for a later
call. A validation sink borrows the message ID, name and UTF-8 text for the duration of delivery. The
ABI refuses calls into the same device on the delivering thread with `KHAOZ_GPU_REASON_VALIDATION_REENTRY`.
Calls from a sink defer exit delivery to the next blocking boundary or teardown. Teardown from a sink
uses the same refusal when the target's delivery is busy. The
managed candidate logs warnings and errors through the shared pump, which reports a strict
error at creation, submission or wait. The native error count remains available in every armed mode.

The internal Vulkan candidate uses the existing managed provider slot. The package's public
registration selects the managed Vulkan provider. The candidate requires the shared native
package at the engine version and reports the RID and both ABI values when its runtime is
unavailable. The headless candidate reports `DriverCommandLists=true`,
`DriverConcurrentCreates=false`, completion fences available and timestamps unavailable.

Product CI tests the driver-free GPU ABI on every RID. A hosted Linux x64 job uses the staged
shipping binary, native test binaries from the qualified Linux build and managed candidate
tests from the product build. The tests run with the Khronos validation layer armed and check
for zero validation errors. The pump's lines would otherwise be discarded, so an armed candidate test
process prints warnings and errors to the console and a failed zero-error check lists the latest ones. The timeout fixture holds work behind a real timeline semaphore
so the first wait is inconclusive regardless of driver speed.

The textured-scene Vulkan proof runs `Golden3D_TexturedMesh` and its bundled-shader companion
in separate processes with `KE_VULKAN_TEXTURED_GOLDEN_PROVIDER=candidate` or `control`.
Each test pins the adapter, verifies the concrete provider and device and counts validation
errors through device teardown. The lavapipe result gate requires both named passing results
and the corresponding Vulkan evidence in their TRX outputs. Changes selected by the render segment
require these two processes. Partial scene scopes can use the verified Linux x64 asset from a
prior four-RID stage when the native inputs match the scope baseline and the scope selects no native
projects or tests. The gate always runs the current managed scene and trace tests. A run that builds
native code also repeats the candidate test against the dedicated ASan and UBSan library and retains
all three TRX results.

The sanitized `gpu-driver` CTest roster runs on the pinned lavapipe driver with ASan, UBSan and
LeakSanitizer. It checks native host-memory leaks across the same resource lifetimes using only
Mesa, LLVM, loader and validation-layer module suppressions. ASan and UBSan stay fatal in the
managed golden. Candidate allocation stacks there include managed runtime frames, so suppressing
those frames could mask native leaks. The golden's Vulkan validation checks for leaked Vulkan
objects at destruction. Host-memory paths reached only through the managed host have no leak check.

## Physics domain

The optional `physics` domain supplies the `world`, `shapes` and `dynamics` ABI areas. It links a static CPU build of Jolt
with float simulation, the baseline instruction set for the RID and cross-platform determinism
enabled. Physics entry points and workers use round-to-nearest and preserve subnormals.
Calls restore the caller's FP controls before returning. The ABI exposes only engine records
and opaque tokens.

World creation accepts a scratch arena from 1 byte through 256 MiB. A size outside that range
returns `KHAOZ_ERROR_INVALID_ARGUMENT`. Failure to allocate the initial arena returns
`KHAOZ_ERROR_OUT_OF_MEMORY` with a zero world token. The engine checks the initial arena
before starting the solver. Jolt's solver assumes allocations succeed. If a solver allocation,
resize or aligned allocation fails, the engine writes `KhaozEngine physics: Jolt allocation failed`
synchronously to standard error before terminating the process with a failure exit code. A host
that stops draining a full standard-error pipe blocks termination, as with any synchronous
fatal report. The failure path needs no heap allocation. On POSIX it disables thread
cancellation before reporting. This applies on the simulation thread and workers, including
when the solver needs temporary memory beyond the arena.

Worlds own their installed static shapes and apply validated batches in order. A batch can reference a
body created by an earlier operation in that batch. Failed preflight leaves the world and
result buffer untouched. The preparing thread can inspect a pending tick before publishing.
A completed tick retains its body and contact records until the next successful publication,
and a short read returns the required count while leaving the destination untouched.

Static shapes cover boxes, spheres, capsules, base-aligned cylinders and hulls, one-sided triangle
meshes and flattened convex compounds. Installation copies represented geometry, including authored
leaf and feature identities, and refuses a geometry audit whose error exceeds 1 mm. Hull correspondence
bounds distance to the represented solid and includes leaf pose drift. Exact vertex matches add zero
error. Other witnesses bound roundoff from the operations used to measure distance. Static installs
and ordered box adds validate publishable leaf bounds before assigning a body ID. Shape tokens and
live and retained leaf bounds describe the installed representation. Rays, capsule sweeps and static
penetration queries address a stable world generation. They filter by mobility, layer and excluded
static IDs before comparing distance or penetration depth. Equal results prefer stable logical body,
authored leaf and feature IDs, followed by witness and normal ordering.

Positive-mass rigid bodies use convex collision shapes. Nonpositive mass selects a kinematic
body that moves by velocity and appears in nonstatic queries. Velocity changes wake dynamic bodies.
The world owns ball sockets, hinges, sliders, distance joints and welds. World-anchor bodies are
invisible to queries. Removing a body retires its attached constraints. Driven joints accept updated
targets. Contacts use constant pair friction and apply each moving body's restitution on impact.

Rebase takes a target origin between steps. It stages translated bounds and retained tick rows
before shifting solver bodies, sleep samples and world anchors. The bulk refit preserves activation,
velocities and body-local cached contacts. Published world-space witnesses and leaf bounds move to
the new frame with the same completed tick ID. Rebase commits the origin and geometry generations
together. A static mutation lease captured in the prior frame refuses further use. The managed adapter reuses the pending tick buffers so a warmed rebase allocates no managed
memory.

`KhaozEngine.Physics.Jolt` is the source-only managed adapter. Its explicit factory checks the
runtime ABI and the world, shapes and dynamics exports before constructing a world. A refusal carries its reason,
the RID and the ABI values. Bepu remains the default. A Jolt read lease belongs to its acquiring
thread, admits concurrent readers and keeps the owner alive until it releases. A selected query view retains
the exact source world, copies the requested logical static exclusions and rejects mutations. Removing
an excluded static leaves a later replacement visible to the view.

## Managed loader

`NativeLibraryGate` probes the app-local `runtimes/<rid>/native` asset first and otherwise uses
a safe assembly-directory search for a flattened asset. It checks the core exports and compares
the exact ABI integer before returning a process-lifetime handle. A probe returns a typed status,
RID and expected and actual ABI integers when available. `Require()` carries those fields on a
refusal that adapters can translate to their own exception type. NativeAOT import fixup takes a
separate reference to the checked module so the runtime can release a losing concurrent fixup.

## Native-backed managed tests

Reference `KhaozEngine.TestSupport.Native` from the test project and use `[NativeFact]` or
`[NativeTheory]` from `KhaozEngine.Tests.Native`. Both supply `Category=Native`. An unset
`KE_NATIVE_TESTS` skips them. Set `KE_NATIVE_TESTS=1` to require the real library before invoking
the test. The loader's typed refusal fails the case if the library is unavailable. Other variable
values fail the case as invalid configuration. A deferred theory with no data rows fails the case.

Import [StageNativeTestAssets.targets](../KhaozEngine.TestSupport.Native/StageNativeTestAssets.targets)
in the test project. Pass `KhaozNativeLibPath` as the build directory or the verified stage's
`lib/<rid>` directory. The import copies the library beside the test assemblies and under
`runtimes/<rid>/native` in the same output, so a child launched from that output can resolve it.
Builds without the property need no native files. The loader suite also takes
`KhaozNativeFixturePath` for its test-only libraries.

List a test project in [managed-tests.txt](ci/managed-tests.txt) using one repository-relative
project path per line. Each native RID job uses its staged shipping library and runs the listed
projects with `KE_NATIVE_TESTS=1` and the filter `Category=Native|Category=PhysicsParity`.
The parity theories include Jolt when the job sets `KE_NATIVE_PHYSICS=1`. An empty registration runs
no managed tests. Each listed project must produce a passing, nonempty result with no skips. The loader
suite additionally requires its named cases.

## Verified staging and packaging

Each build stages its shipping library at `lib/<rid>/<library>` and the debug info at
`symbols/<rid>/`. Linux uses a separate `.debug` file with a GNU debuglink in the shared library,
macOS uses a `.dSYM` bundle and Windows uses a `.pdb`. Loader fixtures stay in the build tree.
Staging audits the stripped binary for exact exports, architecture and platform import closure.
The checker uses the core and selected domain allowlists in `ci/runtime-floor/<rid>/`, one allowed
system import per line. macOS uses system paths only. Linux uses the allowlisted glibc system
libraries and the architecture's dynamic loader. Windows accepts allowlisted system DLLs and
refuses dynamic MSVC and UCRT imports.

The stage's `inventory.json` maps each RID to the relative library and symbol paths, SHA-256
digests and byte sizes, ABI, configured optional domains, compiler and generator versions, image
identity, target flags and measured runtime floor facts. Each entry carries the commit, repository
tree and `native/` tree from a committed checkout. Product CI builds all four RID parts at the
same commit. A qualified build exports the committed `native/` tree into a fresh directory. It
audits every compile operation in Ninja's shipping dependency closure and records the audited
commands and linked library digests. Staging checks those digests and records them beside the
stripped library digest. Pack verifies all tracked native inputs against the committed blobs and
refuses untracked files outside known build output directories. It uses the `native/` tree as its
reuse key so managed-only changes outside `native/` can reuse the complete stage.

`dotnet pack` on `native/KhaozEngine.Native.csproj` requires `KhaozNativeStage` to point to a
validated full stage and uses the shared engine version. If the build selected optional domains,
pass the same set as `KhaozNativeDomains`. Missing or extra paths, incorrect binary RIDs, invalid
asset digests, ABI or domain mismatches and stale native inputs fail the pack. NuGet receives the managed assembly,
package README and one `runtimes/<rid>/native/<library>` asset per supported RID. Keep symbols in
the stage artifact. Pack verification uses an isolated feed outside the checkout.

Cumulative distribution packs use the same complete four-RID stage. Set `KHAOZ_NATIVE_STAGE`
to select an explicit stage. Otherwise `scripts/pack-local-feed.sh` looks under
`${XDG_CACHE_HOME:-$HOME/.cache}/khaozengine/native-stage/<native-inputs-id>/` and populates
a cache miss from matching artifacts on a successful Product CI run. A pull request run counts only
when its head repository is this repository, because a fork's pull request runs the fork's workflow
and its logged checkout and uploads cannot be trusted. If the stage is unavailable,
dispatch `product-ci.yml` on the ref to regenerate the artifacts. The release workflow resolves and
validates the stage before packing. A host-only stage supports development builds and tests.

Product CI selects the native jobs through the native compile scope rows. Each of the four RID
jobs builds once, runs CTest and runs registered managed tests against the staged shipping library.
CTest JUnit results must include each required case, with no skipped or failed results.
Register filtered wrappers through `khaoz_add_doctest` with `nonempty` or an exact case count.
Each selected optional domain declares its required CTest results in `ci/required-ctest/<domain>.txt`.
The required GPU roster is independent of CTest registration. Both ABI and driver groups
must contain cases, and their filters are case-sensitive. Driver-free jobs require the `gpu.Abi.` cases,
and the staged Vulkan job requires the `gpu.Device.` and `gpu.Wait.` cases.
The jobs build every optional domain in `areas.txt` in sorted order and validate the package
against that same domain set.
`Package: native` assembles and validates the four parts, checks the nupkg against its inventory
and reports the package and installed runtime sizes. Its receipt records the archive SHA-256
and source identity. The smoke jobs match the receipt against the downloaded bytes and their
checkout before restoring the exact version. The smoke runner requires an empty NuGet cache,
uses its own configuration and clears inherited native search overrides. The four supported
RID jobs require the expected RID, ABI and loaded package asset in both JIT and NativeAOT. The macOS smoke uses a macOS 15 arm64
runner. The Linux musl smoke requires the typed unsupported RID refusal.
`Test: native-lint` checks declaration and export guard fixtures, vendoring, compile-command
includes, formatting, clang-tidy, generated bindings, the sanitizer build and the pack contract.
The include guard and clang-tidy share source selection. A CMake-generated Clang precompiled-header
translation unit is excluded only for a vendor-only target, with the expected source and output
paths and validated forwarding options.
These jobs contribute to `CI passed`.
