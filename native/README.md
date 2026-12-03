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

The portable Linux GPU tests use both the shared-library runner and the object-linked
native test runner. Only the latter compiles the activity scheduling probes used to
park a release and observe teardown entering its wait.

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

The GPU ABI uses size and shape version fields on input descriptors. Device, buffer, texture,
sampler, shader program, resource layout, resource set, command list and fence handles are
opaque 64-bit tokens. They are valid only in the
creating process.
The refusal record supplies a reason and, for ownership and kind refusals, the offending
handle and the expected and actual identifiers. Vulkan call failures carry the function name and result.
Dynamic-offset alignment and range refusals carry the ring base, range offset, caller offset,
range length and segment stride in `khaoz_gpu_dynamic_offset_refusal`. Alignment bytes ride
in the refusal limit. The Vulkan draw path also keeps its original unringed fields.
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
The typed compute and graphics program entries accept sized stage payloads and binding rows.
A payload identifies its stage, SPIR-V or UTF-8 MSL kind, borrowed bytes, UTF-8 entry name
of up to 255 bytes excluding the terminator, and a checked precision flag. SPIR-V encodes its requested float policy
before crossing the ABI. The backend consumes or copies these spans before it returns.
Compute also carries three positive workgroup dimensions whose product fits in `uint32_t`.

A binding row carries the logical set and slot, resource kind, visibility and reflected Metal
namespace and index. Sampled textures and storage textures use separate resource kinds.
Layout elements carry dynamic-offset eligibility and resource-set bindings carry buffer byte
windows. Shared validation checks record headers before reading payload fields, then checks
payload shape, unique logical slots, resource kinds, stage visibility and workgroup dimensions
before dispatch. Only MSL payloads require a resource-kind-compatible Metal namespace and a
unique index within that namespace. The refusal reason identifies the failed check, with field
meanings documented in `khaoz_gpu.h`. The program handle is written on success. Vulkan currently
refuses the new typed entries after validation and continues using its existing SPIR-V graphics entry.

The compute pipeline descriptor names a compute program and a borrowed layout span in
logical set order. The ABI checks the descriptor header, the span and the ownership and kinds
of each token before backend dispatch. Pipeline creation publishes a compute pipeline token on
success. The compute bind calls address separate pipeline and set state, with a caller byte
offset for a dynamic binding and a zero set token for clearing a slot. Dispatch has one sized
record with three unsigned group counts. Once the backend admits dispatch, the shared entry
checks X, Y and Z in order against their respective backend limits. Zero is valid. An
over-limit refusal reports the axis, count and limit. The managed bridge throws
`ArgumentOutOfRangeException` with `ParamName` equal to `groupCountX`, `groupCountY` or
`groupCountZ` and `ActualValue` equal to the rejected `uint` count.

The dormant Vulkan candidate returns the typed feature refusal before a dispatch limit is
available. The compute capability stays disabled.

`khaoz_gpu_device_describe_v3` fills a sized capability record. It retains the four
single-sample attachment usage masks and reports the implemented sample counts for each
format and attachment usage combination. The device-wide mask is the set callers can use
across the engine's render targets. These masks describe admission. Texture creation still
checks the requested extent and usage against the adapter. Timestamp valid bits, binary64
period bits, diagnostics availability and storage texture formats are zero while unavailable.

`khaoz_gpu_commands_resolve_texture` takes a sized record with same-device source and
destination texture handles. It resolves color mip zero and layer zero from a multisampled
render target to a single-sample texture of the same dimensions and format. A
`preserve_source` value of one preserves every source sample. Zero permits discarding them.
The shared entry checks the handle kinds, ownership, record header and texture shape
before dispatch. An unsupported backend refuses after handle admission, before texture shape validation.
Both entries refuse reentry from a validation sink delivering for the same
device. The Vulkan candidate reports one sample and refuses explicit resolve.

`khaoz_gpu_timestamp_pool_create` uses a sized descriptor and attaches a fixed-capacity pool to
its device. `khaoz_gpu_commands_timestamps` selects begin, indexed write, end or final-on-End arm
in an open recording. The shared entry checks the pool and list owner and the batch's recording
identity, sequence and final index before recording work. Backends record an armed tail after
ordinary End finalization and before sealing. An armed or submitted pool retires after GPU
completion or terminal teardown. Failed or abandoned recordings leave unresolved pools quarantined.
Use each timestamp pool from one thread.

`khaoz_gpu_timestamp_try_resolve` accepts a caller-owned tick span and the same-device fence of
the submission that ended the batch. Keep the fence live and unreset through resolution. Initialize
both record headers. A short span is refused before polling. Pending and Invalid write no ticks
and report zero period. Ready copies the ended batch only, with a zero first tick and positive finite
nanoseconds per tick encoded as IEEE binary64 bits. Terminal data remains stable until the next
begin. A busy registry can report Pending without waiting. A published device fault takes
precedence over contention. Backends recheck loss after polling and before reading ticks.
Resolving retains the device through publication and pool release. Validation queued by a
poll is delivered at a later blocking boundary.

`khaoz_gpu_device_create_v2` freezes the optional compiler metadata and runtime invocation request
before opening the selected backend. Its nested legacy descriptor has its own required header.
`khaoz_gpu_pipeline_read_diagnostics` reads graphics or compute pipeline evidence outside measured
frames. The shared entry admits up to 1 MiB of bytes, 1 to 64 executables, up to 256 statistics
per executable, a total no greater than the product of those row limits, 1 to 256 UTF-8 bytes
per text field, 1 to 16,384 UTF-8 bytes for compiler flags and 1 to 4 enumeration attempts.
Backends enforce those limits before allocating or filling native arrays. Zero byte capacity
permits a refusal or a known size query without materializing evidence. Compiler reports use
the public `GpuPipelineCompilerReport` member names, numeric enum values and detached text.
The ABI's Available status means a snapshot was published. A complete enumeration with zero
statistics publishes an Unsupported compiler report that retains its executable rows. The result
reports the availability reason, written bytes and required bytes when known. On this raw read, failed calls and
unavailable results leave the byte span unchanged. The Vulkan candidate reports support in
`diagnostics_available` when the selected adapter advertises the executable extension and
feature. `khaoz_gpu_device_describe_diagnostics` reports the adapter UUID, driver version and
actual capture flags. Compiler capture must be requested before opening the device.

`khaoz_gpu_pipeline_read_budgeted_diagnostics` uses the same report format with a separate
counts record. The count flags identify observed totals, whether the executable total is
definitive, and any refused index or count. Its Available result may carry an incomplete
Invalid report with admitted executable and statistic rows. Device loss during enumeration publishes this snapshot and its counts before returning
the typed device-loss refusal. A malformed or non-finite vendor statistic contributes an
Invalid metric to the retained count. A successful report fits in exactly its serialized
byte length. For an incomplete report the result reason remains available even when its
text does not fit in the JSON. The original read refuses an invalid metric with QueryFailed before serializing
that metric, and leaves the byte span untouched when enumeration fails.

`khaoz_gpu_graphics_pipeline_create_v2` requires and copies a witness into the compiled
pipeline. The witness is an opaque compact UTF-8 JSON object of at most 32 KiB with an
unescaped `CompilerFlags` string. The transport accepts unescaped member names and
object, array, string, unsigned 32-bit integer and null values. It admits up to eight value
levels and a `CompilerFlags` string of at most 16,384 UTF-8 bytes. The caller owns the schema
and correspondence to the compiled pipeline. The managed Vulkan candidate supplies a
`GpuPipelineConstructionIdentity`.
The legacy creation entry accepts no witness. Construction reads can report the required size
without copying it. Compiler reads include the same witness and retain vendor statistic types and text.
The reader reports `NotRequested`, `DeviceUnsupported`, `CaptureMissing`, `QueryFailed`
or `LimitExceeded` when it cannot publish evidence. Capture pipelines use Vulkan's
`VK_PIPELINE_CREATE_CAPTURE_STATISTICS_BIT_KHR` flag. Vulkan has no runtime invocation capture.

Texture setup batches initial layout transitions and uploads until the next submit, map or drain.
Mip generation supports partial or full sampled 2D color chains with one layer and one sample.
The adapter must support the requested sampled image with both transfer usages and the source,
destination and linear filter blit features. Mip generation ends an open rendering pass, then
blits each level to the next while preserving level zero and retaining the image until completion.
Each recording tracks layouts by image, aspect, mip and layer and restores resting layouts
when it ends. Upload storage is reused after the
completion timeline releases it. Samplers support point and linear filters and use
anisotropy when it is available. Portability-subset adapters expose sampler LOD bias when
they advertise and enable `samplerMipLodBias`.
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
transfers, multisampling, compute and windowed presentation are unavailable.

Submission and recording admission serialize per device. Queue access has a separate gate
that callers acquire before the device lock. Setup sealing, timeline queries and queue
submission release the device lock before calling Vulkan. Timestamp encoding keeps exclusive
access to its list while the driver call runs outside the device lock. Accepted submissions
publish fence and timestamp completion together. A drain takes its setup batch at admission
and flushes it through the queue gate without reacquiring the device lock. Finite drains
use try-locks for admission, reservation and retirement. When one of these gates is
busy, they return Pending and retain sealed setup and accepted recordings for the next
drain. The timeout bounds GPU waiting.

The queue gate serializes submitters. Before calling the driver, the submitter reserves an
empty retirement slot for the next timeline value under the retirement gate. The caller
owns the recording throughout the call. On acceptance the submitter fills the slot before
publishing the value. Host or device allocation failure rejects the reservation and leaves
the slot empty for retry. The caller releases an immediate upload outside the queue and
state gates under a device activity lease. A sealed setup or public command list keeps its
own retry reference. An ambiguous driver failure retains the recording for teardown.
Polling or waiting marks accepted values completed only through the published cutoff.
At retirement admission, the completed cutoff identifies a fixed prefix of accepted values.
Any release point may remove members of this prefix under the retirement gate. A retry can
reuse only an unpublished value beyond the cutoff. Retirement releases recordings outside
the gates under the activity lease. A single lock-free word holds the activity count
and the closing bit.
Timestamp calls and frame boundaries increment it only while admission is open. Drains
retain their lease under the state gate at admission. A caller already holding that gate
can transfer protection to a cleanup lease before unlocking it. Open-device release is
one atomic decrement. Teardown closes admission and establishes idle or device loss
before waiting for the count. An inconclusive idle result reopens admission without
changing the count. Only the last release during close locks the condition variable's
mutex to wake teardown. The condition variable preserves the Windows runtime import
floor. Teardown drops the state gate before waiting and rechecks the count under that
gate before detaching children and releasing the remaining resources.

On MoltenVK an unbounded drain covering timestamp work waits with `vkDeviceWaitIdle` to
include host query publication. Successful drains collect recordings through their captured
timeline value. Driver submission and destruction run as CPU work outside the wait budget.
Finite drains leave validation delivery for a blocking call. Fence polls and fenced buffer readback
return not-ready if the registry or device is busy. Buffer readback validates token generations,
ownership, the staging window and device fault status before trying either lock. A busy buffer
read leaves its destination untouched.
The published handle slots keep that metadata readable without locks. Fence polls, fenced texture
maps and buffer readback only observe completion. Ordinary maps recheck ownership after
flushing setup, and a rejected staging lease is released outside the device lock.
Submit, ordinary maps, explicit resource
disposal and successful drains release completed recordings outside the device lock.
`khaoz_gpu_device_frame_boundary` polls submitted work, recycles completed recordings' upload
storage and frees their retired resources. Vulkan's boundary leaves incomplete submissions and
queued setup alone, without taking the submission lock or waiting on the GPU. It queries the live
timeline even when caught up so an idle device can observe device loss. A lost device retains work
for teardown.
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
If a sink is already delivering diagnostics, frame boundaries, drains and maps leave messages for a later
call. A validation sink borrows the message ID, name and UTF-8 text for the duration of delivery. The
ABI refuses calls into the same device on the delivering thread with `KHAOZ_GPU_REASON_VALIDATION_REENTRY`.
For the frame boundary, this refusal also applies during final delivery after the device token is detached.
Calls from a sink defer exit delivery to the next blocking boundary or teardown. Teardown from a sink
uses the same refusal when the target's delivery is busy. The
managed candidate logs warnings and errors through the shared pump, which reports a strict
error at creation, submission or wait. The native error count remains available in every armed mode.

The internal Vulkan candidate uses the existing managed provider slot. The package's public
registration selects the managed Vulkan provider. The candidate requires the shared native
package at the engine version and reports the RID and both ABI values when its runtime is
unavailable. The headless candidate reports `DriverCommandLists=true`,
`DriverConcurrentCreates=false` and completion fences. It reports timestamps when the selected
graphics queue has 1 to 64 valid counter bits and the physical device supplies a finite positive
tick period. A Vulkan recording retains its pools through completion. Resolving uses preallocated
query storage, a nonblocking fence poll and a query read without the Vulkan wait flag.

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
project path per line. Each native RID job runs the listed projects with `KE_NATIVE_TESTS=1` and
`Category=Native`, using its staged shipping library. An empty registration runs no managed
tests. Each listed project must produce a passing, nonempty result with no skips. The loader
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
These jobs contribute to `CI passed`.
