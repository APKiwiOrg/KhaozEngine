# KhaozEngine.Native

`khaoz_native` exposes an engine-owned C11 ABI from one C++20 library per supported RID.
`native/KhaozEngine.Native.csproj` owns the generated C# imports, the ABI handshake and native
module resolution. The package carries the managed interop assembly and the four native RID assets.
Consumers restore prebuilt binaries through NuGet and need no shader or C++ tooling. The managed
project builds without a stage. The loader and ABI fixture project runs outside the default solution.

## Build and test

Use CMake 3.28 or newer, Ninja and Python 3.12 or newer. Configure and build on the host that
matches the RID. The Windows build uses an x64 MSVC developer shell. Qualified builds read
native inputs from the current commit. In the example, `native_build` and `native_part` are
absolute paths to new directories.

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
sh native/scripts/stage-library.sh "$native_build" osx-arm64 "$native_part" "$(sw_vers -productVersion)"
KE_NATIVE_TESTS=1 dotnet test KhaozEngine.Native.Tests -c Release --filter Category=Native \
  -p:KhaozNativeLibPath="$native_part/lib/osx-arm64" -p:KhaozNativeFixturePath="$native_build"
```

The `linux-x64-asan` preset enables AddressSanitizer and UndefinedBehaviorSanitizer. Builds use
vendored sources from the checkout. See [Native third-party dependencies](third_party/README.md)
for the offline hash check and explicit refresh command. A selected domain can list its manylinux
build packages in `native/ci/linux-packages/<domain>.txt`, one package per line. The hosted Linux
build installs the union for core and the selected domains before CMake runs. Ubuntu sanitizer
and lint jobs use the same domains and install their prerequisites from
`native/ci/linux-lint-packages/<domain>.txt`.

### Platform domain

Pass `-DKHAOZ_NATIVE_DOMAINS=platform` to link the vendored SDL3 static library into `khaoz_native`. It builds
video, events, joystick and gamepad support with HIDAPI, including offscreen and dummy video
drivers. It retains Vulkan surface and macOS Metal view support for the engine's render backends.
The SDL audio, render, GPU, camera, dialog, tray, haptic, sensor, process and storage backends are
disabled. SDL's dynamic API is disabled. The platform registers its headless CTest cases through
`khaoz_native_tests`. Hosted macOS CI runs the regression check for SDL's deferred Cocoa warp with
`KE_NATIVE_COCOA_WARP_TESTS=1`. A separate C executable isolates SDL for runtime dependency inspection.

The [platform ABI](include/khaoz/khaoz_platform.h) creates hidden windows and starts video and
gamepads at the first creation. Windows share one UI owner thread, which is the process main
thread on macOS. The last window releases the platform session. Display enumeration and sizing use
a live window. A primary display query before any window exists returns zero dimensions.

The active host loop calls `khaoz_platform_pump` once per iteration. It routes the process event
queue by window and samples controllers by instance ID. Each window poll reads its own queue and
the same controller sample for that pump. The [SDL3 AppWindow provider](../KhaozEngine.Windowing/README.md#native-desktop-provider)
uses this loop. Pass batch ID zero to take a new batch. A capacity
refusal returns the required counts and leaves all caller buffers untouched. Retry with the
returned ID on the same window to copy the retained records, text, metrics and controller sample.
The next fresh poll replaces that window's retained batch.

An overflow discards that window's pending input and returns a typed refusal. Its next accepted
batch starts with an input-reset event. Release held keys and buttons before applying subsequent
edges, and restore the focus value in the reset event's code. Focus changes and capture transitions
remain ordered with key and pointer events. Key repeats and committed UTF-8 have independent
records. Capture controls drain posted input before changing relative mode, without an OS pump or
controller sample. Earlier motion survives SDL's relative-mode flush, which still discards
the cursor restore SDL emits during an explicit release. Pointer modifiers are sampled when SDL
posts each event. Mouse coordinates use window points, with event-time scales for
conversion to framebuffer pixels. Captured movement carries relative deltas while the pointer
position stays anchored.
Two-axis wheel records are independent of native gesture samples. Cocoa and Win32 hooks run on the UI owner
thread and enqueue window-scoped gesture records in SDL event order. Wheel records identify whether they need
a fallback gesture sample. Cocoa preserves precise scrolling, phase, momentum and magnification, while Win32
preserves message-time wheel anchors and Control state. A window gesture status query reports attachment and
the first typed failure. Hooks detach before SDL destroys their window. SDL receives the macOS key repeat
and scroll momentum hints before video initialization. If SDL selects Cocoa, the platform applies process-local
overrides before creating the first window, including when another part of the process created NSApp first.

The fullscreen flag follows SDL enter and leave events. Show, fullscreen and geometry controls validate
the owner and handle under the runtime mutex, then release the mutex for SDL. All platform ABI calls
refuse owner-thread re-entry with `KHAOZ_PLATFORM_REASON_OPERATION_IN_PROGRESS` until the active call
returns. This keeps the window and SDL runtime alive while a host callback runs.
Visible fullscreen requests and deferred requests at show use SDL's synchronization result.
`KHAOZ_PLATFORM_REASON_FULLSCREEN_UNRESOLVED` means synchronization failed and the request may still
complete. The window then reports `KHAOZ_PLATFORM_WINDOW_FULLSCREEN_UNSETTLED` until a later
synchronization succeeds, which shows the backend drained or cancelled that request. X11 keeps the flag,
because SDL's X11 synchronization drops a request once it times out and a later success says nothing
about it. A settled windowed refusal clears SDL's requested display mode.

Clipboard calls use SDL text transport on the UI owner thread. Clipboard reads return the number of UTF-8
bytes including NUL and copy nothing if the caller's buffer is too small. A fresh SDL error accompanying
an empty read returns an operation failure. Win32 window icons and class icons
use individually selected large and small images. The shared class owns independent icon handles so they
remain valid if the window that set them closes. X11 applies a single size through SDL.

The gamepad sample carries engine button bits and normalized axes. Player slots, deadzones and rumble policy are host-owned.

The owner-thread presentation query borrows a tagged Cocoa window, Win32 window, X11
display and window, or Wayland display and surface. The values stay valid while the SDL
window is live. Offscreen windows return `KHAOZ_PLATFORM_REASON_NO_NATIVE_HANDLES`.

Linux builds X11 and Wayland. X11 client libraries, Wayland client, cursor and EGL, xkbcommon,
udev and D-Bus load at use. D-Bus also carries Fcitx input method traffic. The build excludes
KMSDRM, libdecor and the Linux console keyboard path. X11 and Wayland handle their own keyboard
input, and the Linux joystick backend retains its evdev timestamps. Configuration writes the
extracted timestamp source before Ninja records its compile dependency.
The bundled build disables SDL's optional `.note.dlopen` metadata because the Ubuntu 24.04
runtime-floor auditor cannot decode that FDO note type.

The Linux build-tree CMake adaptation gives SDL its own Wayland and D-Bus package queries. They
use verified header and library paths and installed version metadata. The vendor sources stay
unchanged, and other domains can use CMake's normal pkg-config commands. The image's
`wayland-scanner` reads the vendored XML into the build directory. Configuration requires the
offscreen, dummy, X11 and Wayland drivers on Linux and requires the X11 and Wayland runtime
loading paths.

On Windows, SDL builds RawInput, XInput, Windows.Gaming.Input, DirectInput and HIDAPI with the
static CRT. CMake uses SDL's actual SDK probes for XInput, Windows.Gaming.Input and DirectInput and
requires the resulting drivers. It also requires DXGI and DXGI 1.6 for display and HDR discovery,
Tablet PC support for pen gesture handling, RoAPI for WinRT initialization and Shell Scaling
for DPI support.

CMake pre-answers the GameInput header probe as absent because the driver requires GDK sources
outside the vendor set. It also skips the Direct3D 9, Direct3D 11, DirectDraw and unused DXGI 1.5
probes, the DirectSound and WASAPI header probes, the Media Foundation camera probe and the
Windows Sensors probe. The platform build delegates rendering and audio to the engine's backends
and disables SDL camera and sensor subsystems.

### Native audio output

`khaoz_audio_create_default` starts the mixer and follows the default playback device.
`khaoz_audio_update` reports device availability and the output backend along with playback state
and PCM counters. `khaoz_audio_query_output` returns the backend and the generation of the last
successful start in one snapshot. `khaoz_audio_create` continues to create a device-free context.
The output prefers WASAPI on Windows, Core Audio on macOS and PulseAudio-compatible playback
on Linux, falling back to the ALSA default PCM. The ALSA follower reopens only after device loss,
including a disconnected PCM. The `default` PCM is a configuration alias with no default-change
notification. Changes to it take effect after device loss or in a fresh process.

The follower opens and closes output on its own thread. WASAPI, ALSA and PulseAudio stop before
device uninitialization so a blocked backend loop wakes and its callback exits. A candidate receives
silence until its start succeeds. It then consumes the retained PCM at 48 kHz interleaved float
stereo, with miniaudio handling device-format conversion. The context retries a failed open
while it lives. Destroy joins the follower and releases the device before destroying the mixer.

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

### Device-free audio mixer

The [audio ABI](include/khaoz/khaoz_audio.h) owns mixer contexts with 16 one-shot voices, four
protected loops and up to 256 decoded clips. The per-context clip table budgets 32 MiB for retained
PCM16 storage. One-shots take idle slots first, then steal the lowest-priority voice with rotating tie
breaks. Loop starts report capacity when all protected slots are active. Clip and playback
tokens identify one admission in one context. A stale token cannot affect a replacement.

Controls and rendering share a lock between 256-frame blocks. Successful loop stop releases
the voice's clip reference. Clip unload detaches all voices before releasing the clip, and a
detach refusal preserves the clip and its playback tokens for retry. Control never waits for
the sink. Queued output carries only PCM and can drain after stop or unload.

The worker mixes interleaved stereo float PCM at 48 kHz into an output ring of four blocks.
Mono and stereo assets up to 384 kHz are linearly resampled. Stereo SFX preserve their original
channel gains. Mono SFX match the incumbent default stereo speaker response, which widens the
front azimuth toward the sides and gives front and rear different gain. The horizontal gain
is derived from the rounded listener-space elevation, so very near either vertical pole
the channels converge as they do in OpenAL Soft. Positional mono also uses the supplied
clamped inverse-distance curve. The host passes effective gains, including its bus and fade policy, in the start and
update controls. The internal single-consumer sink copies available frames, zero-fills any
shortfall and publishes counters without acquiring the control lock.

Music start stops the incumbent before opening a resolved WAV, MP3 or Ogg Vorbis path and
priming up to 256 source frames. An invalid, unreadable or empty replacement returns a typed
refusal and leaves music stopped. The decode worker reads outside the mixer lock and stages
PCM in a bounded source ring. Stop, replacement and destroy cancel the superseded decode.
The worker can abandon MP3 resync between source reads and while scanning buffered bytes.
Pause retains the source cursor. Update reports stopped, playing, paused, underrun, EOF or
decode fault. EOF and faults appear after queued source PCM drains. Device availability is
zero for the device-free context.

### Visual decode

The `image` domain probes encoded visual headers and decodes into a caller-owned RGBA8 buffer.
Probe reads metadata only. Decode checks the expected dimensions before and after pixel decoding,
and publishes pixels only on success. Bounded decode charges live allocations, including allocator
headers, both blocks during realloc and the used part of the caller's RGBA destination. The result
reports the measured native and combined byte peaks, plus the attempted peak on budget refusal.
The domain uses memory input and has no dependency on video or graphics initialization.
PNG decode allocates the exact concatenated IDAT byte count before copying the chunks. It sizes the
inflate buffer for the packed scanlines in each pass, stops at that length, and frees it before
palette or channel conversion. It refuses CgBI PNG because its stored channels and premultiplied
alpha would not produce straight RGBA. Progressive JPEG frees its coefficient planes after the final transform and before
resampling. The managed [decode gates](../docs/CAPACITY-DEMAND.md#decode-gates) model these allocation
stages. The `image.JpegWorkspace` CTest entry checks the fixed JPEG state against the shared
`KHAOZ_IMAGE_JPEG_WORKSPACE_BYTES` reserve on each RID.
Top-down BI_RGB and BI_BITFIELDS BMPs use budgeted scratch storage to reverse their rows before
decode. For 32-bit BI_RGB, the native path preserves the fourth byte as alpha whenever any pixel
has a nonzero alpha byte. An entirely zero alpha channel becomes opaque, matching StbImageSharp.

### JPEG thumbnails

The image domain also probes and decodes 8-bit baseline and extended sequential Huffman JPEG
thumbnails at `ceil(width / 8)` by `ceil(height / 8)`. Source edges are limited to 1 through 16384
pixels. The probe reads through the frame header. The decoder stores one sample per coded block
and checks the scans through EOI before writing straight RGBA8 into the caller's buffer. Insufficient
capacity reports the required dimensions and byte count and leaves the destination untouched. The
peak fields on the shared result record are reserved for visual decode.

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
`KE_NATIVE_TESTS` skips them. Source test runs with no staged library use the explicit managed
image comparator. Set `KE_NATIVE_TESTS=1` to require the real library before invoking
the test. The loader's typed refusal fails the case if the library is unavailable. Other variable
values fail the case as invalid configuration. A deferred theory with no data rows fails the case.

Import [StageNativeTestAssets.targets](../KhaozEngine.TestSupport.Native/StageNativeTestAssets.targets)
in the test project. Pass `KhaozNativeLibPath` as the build directory or the verified stage's
`lib/<rid>` directory. The import copies the library beside the test assemblies and under
`runtimes/<rid>/native` in the same output, so a child launched from that output can resolve it.
Builds without the property need no native files. The Native, Render and BugReports.Client test projects copy test-only ABI fixtures. Set `KhaozNativeFixturePath` to the
native build directory when `KhaozNativeLibPath` points to a separate verified stage.
The Render platform replays run on the child process's main thread. They load the test fixture
built with the shipping platform objects and SDL event injectors. The offscreen presentation
refusal also runs against the staged shipping library. The capture replay uses SDL's headless
dummy driver, which supports relative mouse mode.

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
commands and linked library digests. The build records the vendored and generated paths from
those translation units and their compiler-recorded headers. Staging checks the build digests
and records them beside the stripped library digest and the notice input inventory.
Pack verifies all tracked native inputs against the committed blobs and
refuses untracked files outside known build output directories. It uses the `native/` tree as its
reuse key so managed-only changes outside `native/` can reuse the complete stage.

The complete stage assembles `THIRD-PARTY-NOTICES.txt` from the selected domains and each RID's
qualified inputs. A compiled component and any matched bundled notice group must have a notice
for that RID. The pack checks the assembled bytes against the original notice sources. See [Native third-party dependencies](third_party/README.md)
for the manifest format and source review.

`dotnet pack` on `native/KhaozEngine.Native.csproj` requires `KhaozNativeStage` to point to a
validated full stage and uses the shared engine version. If the build selected optional domains,
pass the same set as `KhaozNativeDomains`. Missing or extra paths, incorrect binary RIDs, invalid
asset digests, ABI or domain mismatches and stale native inputs fail the pack. NuGet receives the
managed assembly, package README, one `runtimes/<rid>/native/<library>` asset per supported RID
and one notices file. The package's transitive build target copies the notices file into each
published directory that contains its native assets. This includes the publish root for a
RID-specific publish and the `runtimes/<rid>/native` directories for a portable publish.
Keep symbols in the stage artifact. Pack verification
uses an isolated feed outside the checkout.

Product CI selects the native jobs when the interop project or a registered managed native test is selected.
Each of the four RID jobs builds once, runs CTest and runs registered managed tests against the staged shipping library.
CTest JUnit results must include each required case, with no skipped or failed results.
Register filtered wrappers through `khaoz_add_doctest` with `nonempty` or an exact case count.
Each selected optional domain declares its required CTest results in `ci/required-ctest/<domain>.txt`.
The jobs build every optional domain in `areas.txt` in sorted order and validate the package
against that same domain set.
`Package: native` assembles and validates the four parts, checks the nupkg against its inventory
and reports the package and installed runtime sizes. Separate smoke jobs consume the exact
nupkg version with an empty NuGet cache. The four supported RID jobs require the expected RID,
ABI, loaded package asset and the packaged notices beside it in both JIT and NativeAOT. The
Linux JIT smokes check the dynamic loader cache, library directories and `LD_LIBRARY_PATH`
inside the pinned containers for X11, Wayland, xkbcommon, ALSA, PulseAudio, PipeWire and Vulkan
libraries immediately before the probe, using the probe's fresh working directory and loader
environment. The scan skips directories the loader's user cannot
search and fails if a searchable directory cannot be enumerated. Both smokes
exercise the entire selected domain set through core queries without initializing domain state.
The macOS smoke uses a macOS 15 arm64 runner and also checks the portable publish layout.
The Linux musl smoke requires the typed
unsupported RID refusal.
`Test: native-lint` checks declaration and export guard fixtures, vendoring, compile-command
includes, formatting, clang-tidy, generated bindings, the sanitizer build and the pack contract.
These jobs contribute to `CI passed`.

The Linux RID jobs and sanitizer leg provision build images before running CMake, Ninja and CTest
in containers with networking disabled. The sanitizer uses a pinned Ubuntu base and archive
snapshot for all domain packages, including the Wayland scanner in `libwayland-bin`. GitHub Actions
caches the sanitizer image layers so repeat lint runs can skip downloads from the Ubuntu snapshot mirror.
A cold build downloads every package from that mirror, which can serve 502 and 503 responses under load,
so apt retries each fetch up to ten times. A cold build has taken 59 minutes on a hosted runner, so the lint
job allows 90 minutes for the build and the lint run after it.
The isolated configure fixture checks that ordinary pkg-config queries work before and after SDL is configured.

The SDL report reads dependency and source evidence from the qualified build. It applies the
native ISA rules to SDL's Ninja compile commands separately from the shipping library's audit.
