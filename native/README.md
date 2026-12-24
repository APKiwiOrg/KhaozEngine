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
[`ci/build-recipe.json`](ci/build-recipe.json). Product CI installs the recipe's exact build tools from
SHA-256-pinned release archives on every shipping RID. CI caches the archives by RID and recipe hash, verifies restored archives before extraction and downloads replacements for any
that fail verification. Failed downloads retry with increasing delays. Qualified staging compares
the recorded tool versions, compiler and build image with the recipe. The macOS and Windows
compiler and image rules allow the hosted runner's AppleClang and MSVC versions to roll.
Qualified Windows builds with `worlddata` extract LLVM from the recipe's verified archive into the build
directory. The stage records the LLVM version and archive SHA-256. Pass `--archive-cache` to reuse the
download. Clang-cl builds the vendored CORE-MATH C files and links the matching static builtins into the
MSVC library. For a local CMake build, set `KHAOZ_NATIVE_CORE_MATH_CLANG_CL` to that release's clang-cl.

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
native test runner. The object-linked runner installs a per-device observer to park a
release and observe teardown entering its wait. All consumers of the native object
library link the same activity gate.

The `linux-x64-asan` preset enables AddressSanitizer and UndefinedBehaviorSanitizer. Builds use
vendored sources from the checkout. See [Native third-party dependencies](third_party/README.md)
for the offline hash check and explicit refresh command. A selected domain can list its manylinux
build packages in `native/ci/linux-packages/<domain>.txt`, one package per line. The hosted Linux
build installs the union for core and the selected domains before CMake runs. Ubuntu sanitizer
and lint jobs use the same domains and install their prerequisites from
`native/ci/linux-lint-packages/<domain>.txt`.

Physics and world data compile with precise floating-point options and contraction disabled.
[`check-native-build-flags.py`](scripts/check-native-build-flags.py) checks those options on first-party
targets, Jolt and CORE-MATH, including the Windows clang-cl sub-build. It also keeps Jolt FP options
out of shared translation units.
[`check-native-fp-scope.py`](scripts/check-native-fp-scope.py) confines direct FP environment writes
in first-party source to [`FpScope`](src/common/fp_scope.hpp) and explicit test probes, and requires
FP environment access when compiling a translation unit that uses the guard. Windows boundaries
force-include the [shared pragma header](src/common/fp_environment.hpp). Product CI audits each
shipping RID's compile database against its source snapshot and also audits the Linux sanitizer build.
Both checks use the [same exception list](scripts/native_fp_exceptions.py) for the JPEG thumbnail
decoder in the shared native object target. The decoder uses `/fp:strict` with MSVC and
`-ffp-contract=off` on other compilers.
Inline assembly in physics and world data sources and tests belongs in the shared guard. Pass the same
semicolon-separated domains as CMake via `--domains` and use `--no-tests` for a build without testing.

### Platform domain

Pass `-DKHAOZ_NATIVE_DOMAINS=platform` to link the vendored SDL3 static library into `khaoz_native`. It builds
video, events, joystick and gamepad support with HIDAPI, including offscreen and dummy video
drivers. It retains Vulkan surface and macOS Metal view support for the engine's render backends.
The SDL audio, render, GPU, camera, dialog, tray, haptic, sensor, process and storage backends are
disabled. SDL's dynamic API is disabled. The platform registers its headless CTest cases through
`khaoz_native_tests` in the build root, where the desktop CI steps and portable GPU archive also find it.
Hosted macOS CI runs the regression check for SDL's deferred Cocoa warp with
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
`khaoz_platform_window_restore` leaves a window alone when it is neither maximized nor minimized, because SDL's
Windows and X11 drivers would activate it. On X11 and Wayland the call waits for the restore, and on X11 usually for
up to 100 ms. It succeeds when that runs out, and the restore of a maximized window then stays pending. After a
minimize that SDL has not reported yet it first waits for the answer in the same way. A window manager that
ignored the minimize therefore leaves the window alone too.

`khaoz_platform_window_destroy` refuses with `KHAOZ_PLATFORM_REASON_WINDOW_LEASED` while a GPU device
holds a [platform window lease](#gpu-domain), and changes nothing. Pump, poll, metrics and
the other controls keep working on a leased window. The window stays registered, so the platform session
cannot end under a live lease. Destroy succeeds once the device closes.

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

[`khaoz_core.h`](include/khaoz/khaoz_core.h) defines the library-wide ABI version, fixed-width status type, Cdecl
entry points and thread-local UTF-8 diagnostics. Error codes carry the stable failure contract.
`khaoz_last_error_message` returns the full byte count excluding NUL. A non-null destination with
positive capacity gets a NUL-terminated byte prefix. The diagnostic store substitutes an ASCII
fallback for invalid UTF-8. C++ status-returning entry points use the ABI guard to translate
exceptions. Domain APIs use sized, versioned descriptors and checked opaque handles owned by the
native allocator. Core queries initialize no domain state.

Changes to the public headers, export lists or area manifest require `KHAOZ_NATIVE_ABI_VERSION` to
rise above the base. Product CI compares each pull request and merge group commit with the commit it
merges onto, so two changes cannot land with the same ABI version. The version may never decrease. A
refusal names both versions and the changed surface paths.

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

Product CI builds the `gpu` domain into all four desktop RIDs. This package ships the C++ Vulkan
and Metal candidates for headless work and presentation. The `desktop-packed` harness pins the
API and registers the candidate through `CandidateStartup.RegisterPinned()` before opening a
device. The [Gate 3 receipt](../docs/CROSS-PLATFORM.md#gate-3-receipt) verifies the exact
package and each loaded runtime against the same tree. Public registration uses the managed Vulkan
and Objective-C Metal backends, and D3D11 is the Windows default.

The library loads without a Vulkan driver. Device creation resolves the system
loader and requires a Vulkan 1.3 graphics queue, timeline semaphores, synchronization2 and
host-visible memory. A missing instance-version export is treated as a Vulkan 1.0 loader.
An error returned by that export carries the original function name and result. A caller can pass a name or a synchronous selection callback. The managed
candidate applies the same environment selector and frozen adapter pin as the managed provider.
Selection uses an enumerated snapshot and may create another device before returning.
The qualification job sets `KE_VULKAN_DEVICE=llvmpipe` and requires the Mesa software adapter.
The sized `khaoz_gpu_device_describe_v2` record reports the adapter's
`maxPerStageDescriptorStorageBuffers` for fragment layouts. Initialize its size and version
before calling. The legacy describe entry keeps its original output layout.

`khaoz_gpu_device_create_windowed` validates its descriptor, borrowed-window record, and nested startup
options before handing the request to a backend. It takes framebuffer pixels, initial VSync, and a separate
drawable-availability flag. Reserved fields must be zero. The window record carries an HWND and its HINSTANCE,
an Xlib Display and XID, a Wayland display and surface, a Cocoa window, or a checked platform window token.
Vulkan Cocoa and Metal Cocoa on non-Apple platforms return typed unavailable results. A platform token
takes a platform window lease, described below, and reports
`KHAOZ_GPU_REASON_WINDOW_PLATFORM_LEASE_UNAVAILABLE` in a library built without the platform domain.
On macOS, Metal Cocoa accepts two or three frames in flight, with zero selecting the default of three.
On Win32 and Linux the foreign Vulkan route creates a surface from a private instance and admits a device
against that surface.
It requires the two instance WSI extensions, Vulkan's existing device requirements, `VK_KHR_swapchain`,
a presenting queue, a color format the engine can express, and a present mode. It prefers a graphics
and compute family that also presents, even when that family comes later. Otherwise it opens separate
graphics and present queues. Timestamp limits come from the selected graphics family.
Adapter selection sees each adapter's structured surface rejection before ranking. The callback
takes precedence over the name filter. A decline with an admitted adapter and a set of mixed
surface failures have separate reasons. The mixed refusal carries a mask of the surface failures.
With `KHAOZ_GPU_WINDOW_ADMISSION_ONLY`, successful admission returns zero in the device output and
releases its unpublished device and lease. Admission submits no work.

The internal frame route opens a swapchain on an available foreign window. It uses a fixed surface
extent or clamps the requested pixels to the surface bounds, and prefers linear BGRA8 in the
sRGB nonlinear color space. It requests color attachment and transfer destination usage. A capture
request adds transfer source usage on the next generation if the surface supports it.
A generation owns its swapchain, image views and synchronization, and borrows the swapchain images.
If initial acquisition fails, startup revokes its reserved framebuffer and device tokens without allocating,
then releases the generation, surface and host lease outside the registry lock.
`khaoz_gpu_device_read_presentation` reports the borrowed device-owned framebuffer, extent, color
format, applied VSync, drawable, recovery and capture flags, generation and publication sequence,
acquire, writer and present counts, and the last recovery result. The capture flags separately report
the latest request, the most recently queried surface support, and whether the acquired image is
copyable. An orphan is uncopyable. Headless and admission-only devices have no presentation
framebuffer. `khaoz_gpu_device_configure_presentation` publishes extent, VSync and capture intent
independently for the owner thread to apply at the next frame boundary.

Set the snapshot size and version before reading. The v2 record starts with the original snapshot
and uses the enclosing size. It adds the actual queue families, driver UUID, driver ID, Vulkan API
version, active present mode, and the count and last result of real present calls. The older
recovery result can change separately when the device acquires or recreates. An absent queue
family or present mode reports `UINT32_MAX`. A refusal preserves the caller's output.

`khaoz_gpu_commands_copy_swapchain_color` copies the acquired image bound by that recording.
The list and destination belong to the same device. The destination matches the image's extent
and color format and has one mip and one sample. The copy ends rendering and applies any pending
clear first. Sealing restores the image's present layout. A list that bound a superseded image
cannot copy the new acquire. The existing submission fence and fenced staging map deliver the
bytes, including when the frame's swapchain generation has been replaced.

Binding that framebuffer retains an acquired image and its generation or the renderable orphan with
the recording. Binding while neither exists and submitting a recording after its acquired image was
superseded give typed refusals. The first actual image writer waits on acquisition. Additional writers keep the same
frame until the boundary, which signals its present semaphore after the last writer's graphics
receipt. Split families use concurrent image sharing. The window owner presents on the presenting
queue and acquires the next image. A boundary with no image writer keeps its current acquire.
Graphics timelines track acquire semaphore reuse, recording retirement and abandoned acquisition
waits. The frame route requires KHR or EXT swapchain maintenance with its matching instance
dependencies and device feature. A render-finished semaphore belongs to its image. The matching
present fence gates reuse and generation retirement alongside all graphics use and recording
references. A fence poll error preserves the remaining retirements for a retry. Out-of-date and
surface-lost presents still enqueue their waits. An out-of-memory
enqueue rejection keeps the graphics signal available for retry.

An out-of-date acquire allows one recreate and reacquire at a boundary. Suboptimal acquire keeps
the drawable for its frame. Out-of-date and suboptimal presents request recreation. Either a zero
surface extent or an explicit unavailable drawable suspends swapchain use and exposes a one-pixel
render target with the same format. If the host still reports an available drawable while Vulkan
reports zero extent, each next boundary checks the surface once. It can restore at the previous size
without a new host notification. The latest extent and VSync request wins. Passing an old
swapchain to Vulkan retires it even on failure, and a retry omits that handle. An incompatible
replacement format stays on the orphan path until the stable format returns. Surface loss leaves
orphan rendering available and ends WSI for that device. Device loss latches and allows terminal
cleanup, including the instance surface.

Before close, `khaoz_gpu_device_drain_for_close` can wait for the submitted graphics and setup
commands on either native candidate. It does not submit pending setup, wait for presentation or
revoke handles. Its timeout is capped at the backend close budget. Use zero for a non-waiting
probe. Timeout reports `WINDOW_CLOSE_INCONCLUSIVE`, and device loss keeps its ordinary refusal.
A host call in progress returns a retryable refusal without waiting for the host.

Window close withdraws acquisition and waits for graphics and each outstanding present outside
the device and queue gates. On MoltenVK it waits for the exact timestamp submission fences by
retiring completed recordings without allocating a fence snapshot. Inconclusive completion or a
post-drain registry allocation failure returns `KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE`,
retaining the device token, surface and host lease. A registry allocation failure reports
`detach_device` in `driver_call` and zero in `driver_result`.
Retry destroy on the owner thread and keep the host window alive until it succeeds. Windowed
capability stays gated by profile qualification.

The private window lease belongs to the window owner thread. The GPU holds it until the instance surface and
its dependent GPU resources have been released. A borrowed host keeps its own window alive. A window provider
can defer destruction through the paired private retain and release hooks. Its published snapshot carries pixel
extent, drawable availability, and a sequence that advances on expose, restore, and pixel-size changes.
A same-size restore can advance the sequence. A hidden Wayland host stays unavailable through its first
show/configure. The surface operations use the GPU instance's loader and allocator, with a provider destroy
hook or the instance's destroy command. The lease rolls back a published hold or destroyable surface on
failure. Providers clean up unpublished work. Only success transfers the resource into its GPU owner.

The platform domain resolves a `KHAOZ_GPU_WINDOW_PLATFORM` token to a private host in
[`platform_window_host.cpp`](src/platform/platform_window_host.cpp), which builds when both domains are
selected. The host reports the window's own system, so backend dispatch, instance extensions, surface
creation and later refusals match a borrowed window of that kind. SDL's Vulkan functions stay unused
because SDL can load a different Vulkan loader from the one that created the instance. The live window
supplies the pixel extent and drawable availability in place of the request's width, height and drawable
flag.

The lease is exclusive to its window and lasts from admission through definitive close. An admission-only
or failed open returns it before the call returns. An unknown or destroyed token reports
`KHAOZ_GPU_REASON_WINDOW_HANDLES`, and a call off the platform owner thread reports
`KHAOZ_GPU_REASON_WINDOW_THREAD`. A window with no presentation handles, a window that is already leased
and a call from inside a platform operation report `KHAOZ_GPU_REASON_WINDOW_PLATFORM_LEASE_UNAVAILABLE`.
Lease hooks run on the platform owner thread without the platform runtime mutex, because SDL can call back
while a platform call holds it.

The drawable is available while the window is shown, not minimized and has a positive pixel size. A read
advances the sequence once if the size, scale or availability changed since the previous read, or if a
pump delivered restore or expose events. Those changes share one advance because Vulkan recreates its
swapchain for each new sequence.

On macOS the lease lends SDL's content view. SDL keeps the view, its event handling and the window. A GPU
device can open before or after the window's first pump, and again after an earlier device closes. During a
pump AppKit can give a view with no device its own backing layer, which the attachment replaces as the next
paragraph describes. An open device is unaffected by later pumps.

The C++ Metal candidate admits Cocoa attachments on the AppKit main thread. A foreign caller
supplies a live `NSWindow` and permits reversible attachment to its content view. An existing
`CAMetalLayer` is retained. The candidate installs its own layer when the view has no backing
layer or only the one AppKit made for it. AppKit makes that layer when the host turns `wantsLayer`
on, and also with `wantsLayer` off once the window has processed events. Close restores
`wantsLayer`, and `layerContentsRedrawPolicy` unless the host changed it while the device was open.
AppKit then makes a new layer, at once when `wantsLayer` is on and otherwise at its next display
pass. Properties the host had set on the earlier AppKit layer, such as a background color, do not
carry over.
A layer the host supplied is refused and left untouched. That covers an assigned layer that is not
a `CAMetalLayer`, a view class that overrides `makeBackingLayer` and an AppKit layer to which the
host added a mask or a sublayer, including the layer of a view that is not a subview. The view being
the layer's delegate is no evidence that AppKit made it, because a host can set the same delegate.
Two cases still pass as AppKit's own and are replaced. One is a layer from `makeBackingLayer` that the
host assigned with the view as its delegate. The other is a sublayer of a private AppKit class with no
view as its delegate, along with anything the host put inside it. AppKit draws view content into such
layers. The layer of an `NSOpenGLView` or a glass effect view looks the same once its delegate is gone.
Some AppKit views, such as `NSVisualEffectView`, are refused as content views once AppKit has added
layers that look like host sublayers. Refused views, and a view that declines installation, report
`KHAOZ_GPU_REASON_WINDOW_COCOA_LAYER_UNAVAILABLE`.
Admission-only requests check that the view restores its previous hosting state before returning the
lease. The refusal identifies the failing Cocoa operation when a setter declines the change. A
missing content view reports
`KHAOZ_GPU_REASON_WINDOW_COCOA_VIEW_MISSING`. The private target can also lend a provider-owned
`CAMetalLayer`, which stays with the provider. Platform-owned windows must use their platform lease.
An admission-only call returns a zero device token after returning the lease. An explicit Metal
window request opens the candidate device through the same Cocoa lease. Opening
configures the layer on main with the selected Metal device, linear BGRA8, a two- or three-drawable
pool matching the frames in flight, and the requested display sync. Framebuffer-only is the default.
A provider-owned layer keeps its own geometry. Cocoa presentation takes exclusive custody of the
window and its attachment. A competing open reports `KHAOZ_GPU_REASON_WINDOW_COCOA_PRESENTATION_IN_USE`
with the Cocoa kind and Metal backend. Custody remains held through an inconclusive close.

Capture-source requests change the layer's `framebufferOnly` setting at the next AppKit-owner
frame boundary, after the existing frame has been scheduled. A change to the applied policy advances
the presentation generation. The presentation snapshot separately reports support, the requested
policy and whether the acquired drawable's texture can be read. A recycled texture keeps its own
usage. Reading the snapshot leaves drawable acquisition deferred. A swapchain copy records from
the bound drawable into mip zero and layer zero of a matching texture, after materializing any pending
clear. The submission orders the copy ahead of present and retains the Metal resources through completion.

`khaoz_gpu_device_frame_boundary_with_trace` services a Metal queue trace on the Cocoa window route.
It accepts a `khaoz_gpu_trace_arm_desc` with its size, version, two callbacks and their context.
An invalid size or version returns `DESCRIPTOR` with the device token before changing presentation
or calling either callback. A missing callback returns `INVALID_ARGUMENT` with the device token.

After scheduling present, the boundary queries the pending arm without reserving command buffer
allocation. Offscreen recording can continue while that query runs. If an arm exists, the boundary
reserves allocation only when no unsubmitted Metal buffer exists, then claims the arm and starts the
trace. An existing buffer leaves the arm pending. The trace includes command buffers created and
committed between the boundaries, including split frame work. The first boundary after a submitted
command list waits for the scheduled present buffer and stops the trace without asking for another arm.
A boundary with nothing submitted since the start, such as the one that resumes presentation after a
restore, leaves the trace running. Close stops it either way. Both callbacks run outside
internal locks while the queue reservation protects present from reentry and close. Run traces in a
process launched with `MTL_CAPTURE_ENABLED=1`, separately from Metal API validation.

Cocoa destroy runs on AppKit main. A host call in progress returns `WINDOW_QUEUE_BUSY` so the
owner can retry. After close admits, new GPU work stays blocked across retries. Close waits for
accepted render buffers, each scheduled present buffer and the retirement of each matching drawable.
An ordinary Metal device wait drains recorded commands and setup. Close owns the present buffers
and drawable receipts. A matching presented handler or release of that drawable retires its presentation. The handler's
timestamp is display evidence only. An acquired drawable with no scheduled present can be discarded
after its writers complete. Close uses a bounded GPU wait and returns `WINDOW_CLOSE_INCONCLUSIVE`
while retirement or mandatory cleanup remains pending. The refusal identifies the device, Cocoa
kind and outstanding operation, with any previously latched Metal error in `driver_result`.
Retry on AppKit main with the host alive. Successful cleanup restores only an engine-installed
layer still owned by the device. A layer the host has removed or replaced stays under host control.
The attachment and lease are released on main. If there was a device
fault, definitive teardown revokes the token before returning the original fault.

The device owns one stable presentation framebuffer token. AppKit publishes the content view's backing
pixels, scale and drawable availability on main. Every observed notification advances the acquisition
epoch before the observer reads AppKit. The device accepts a drawable only if its acquisition epoch
still matches. A sample can publish host metrics only if the epoch holds across all its getters. After
three interrupted reads, the layer keeps its applied contents scale and availability, new writes use
the fallback target, and the next owner boundary retries. Pixel and VSync requests still apply at a
boundary while host metrics are pending. Hidden, minimized and occluded views can still have a
positive pixel extent.

The swapchain extent comes from the content view's bounds times its backing scale when the device
opens. After that, only an explicit pixel request changes it, and the last request wins. AppKit has no
revision that dates a metric change against a request, so host notifications and polls never change
the extent. They drive availability, drawable invalidation, the layer's contents scale and the
published metrics. A backing-scale change renews the drawable and updates the contents scale at the
next owner boundary, and the extent follows only when the caller asks. A color-space change only
invalidates an acquisition in flight. A host whose swapchain tracks its window forwards each resize
as a pixel request, as `AppWindow` does. If notifications interrupt the open-time sample, the
descriptor's extent stands in and acquisition stays gated until an owner boundary applies a stable
host sample. That sample supplies the extent unless a pixel request arrived first. A sampled extent
over the Metal texture limit refuses that boundary with `INVALID_ARGUMENT` and stays unlatched, so
the next valid sample or a pixel request recovers. A refused boundary applies nothing, so a pending
VSync request waits for the boundary that recovers.
Pixel requests coalesce with live VSync requests. The owner applies them after scheduling the
current frame's present. Restore, expose and nested notifications renew the host sequence even when
the metrics are unchanged, so the next acquire waits for an owner boundary.

The first drawable write acquires with the layer timeout enabled. Known unavailable views skip
acquisition. A nil drawable or a texture that raced a host change or has the wrong pixel extent binds
a private render target for that frame. Recording and submission proceed and the boundary skips present.
A later frame can acquire again. Framebuffer metadata and snapshot reads leave acquisition lazy.
Drawable acquisition, layer updates, synchronous present calls and window metric sampling share
an admission gate with close. Cocoa notifications can sample while an acquire is in flight,
so a host change can invalidate the acquired texture.
While a host call is in flight on any thread, owner-thread destroy reports `WINDOW_QUEUE_BUSY`
with the device token and leaves the lease active for a retry. Once admitted, close prevents new
host calls. A write or boundary that reaches host admission after close reports `STALE` with the
device token before touching the host.

If an offscreen prefix has encoded work, the candidate commits it before acquiring the drawable.
The tail keeps the same uniform segment and protects the CPU-visible ranges of every submitted
prefix through final GPU completion. An abandoned
tail releases its reservation after any prefix work completes. An open timestamp
recording keeps its original command buffer so its receipt covers the full query batch. The
present boundary submits a separate buffer on the writer's queue and schedules exactly the
drawable written by the last accepted list. The boundary reserves the queue before withdrawing a
written drawable and commits its present buffer ahead of later submissions. Host calls run outside
the locks. Recording can proceed after withdrawal. A pending configuration excludes acquisition
during present scheduling and layer updates. An acquire refused during this interval reports
`WINDOW_FRAME_UNAVAILABLE` with the framebuffer token and can retry after the owner applies the
configuration. If acquisition begins first, the request applies at a later owner boundary.
A resize advances the framebuffer generation while the older present buffer and its writer retain
their ordered GPU work. The new generation needs no queue drain or displayed-present timestamp. Operations
that need the queue, including submits, split-prefix commits and unbounded waits, report
`WINDOW_QUEUE_BUSY` with the device token during the reservation and can retry after it ends.
Bounded waits report incomplete while the queue is reserved. The sized Metal presentation observation
counts each present buffer committed for scheduling in `present_attempts`. Its synchronous `present_result`
stays zero, and the Vulkan queue families and mode stay unavailable. A render receipt,
present-buffer completion and the drawable's presented callback are distinct observations. A callback
reports its actual drawable ID and time. A recorded frame sequence stops being submit-eligible
at the boundary, including when the boundary discards an acquired image with no accepted writer.

The [dispatch-only Vulkan window-system probe](../.github/workflows/vulkan-window-system-probe.yml) checks
Xlib/Xvfb and native Wayland through Weston nested under Xvfb on hosted Linux x64 and arm64. It checks pinned lavapipe and
SwiftShader profiles on hosted Windows. Select `vulkan-window-system-probe` in the `legs` input to `cross-platform-gpu.yml`.
Probe dispatches use an independent concurrency group. The Linux window jobs install SDL3, X11, Weston,
Xvfb, xauth, CMake and Ninja from the runner's configured archives. This keeps development dependencies
such as the D-Bus headers compatible with the image's installed libraries. Both architectures then
reinstall the exact Vulkan loader, development package, lavapipe and validation layer versions from the
fixed Ubuntu snapshot. The x64 runner selects the `amd64v3` index even when the image already supplies
the same loader version. The loader, lavapipe, validation layer and manifest digests must match the
architecture's SHA-256 list.
Each session runs the standalone WSI probe and the engine frame probe in separate processes.
The standalone probe records the selected WSI extension, adapter and queues, acquire/present results,
matching completion and validation sink evidence. The engine probe calls the windowed native export
and records the selected adapter, actual surface support results, queue indices, format and mode
counts, shader-free clears and presents across resize and restore, a minimize transition when the
session reports one, clean close, frame counters and validation status. It verifies two known
colors from fenced staging before present, including the sampled-image route used by frame taps,
and proves that refusing the old staging extent after resize leaves its pixels intact. It reports
row pitch and channel bytes separately from present progress and matching completion at close.
The probe keeps its window
and validation sink alive for one owner-thread close retry. If retry fails, the process exits before
unwinding its SDL host. Weston does a round-trip resize because xdg-shell leaves unminimize to the compositor. The deterministic fixtures cover
zero extent and same-size restore. The hosted Windows job temporarily registers one verified ICD
manifest at a time and the pinned Khronos validation manifest in the 64-bit registry because
the elevated loader ignores path overrides. The loader witness uses a headless instance and
device, so it can prove the manifest, loaded driver DLL and active validation layer even when WSI
discovery refuses. The same session then runs the [matched AppWindow comparison](../docs/CROSS-PLATFORM.md#vulkan-window-system-qualification)
on the Silk host and on the engine's SDL host. Both C++ probes link the provisioned SDL3. The engine's SDL host is the
vendored SDL3 linked statically in `khaoz_native`, so it needs a library with the platform domain. The verified stage
has it, and a job without a stage builds one with the GPU and platform domains for diagnostics.
Profile qualification requires both native probes and the application comparison against the verified Product CI RID
part. The Windows profiles also require the loader witness under the same registration, and the log of each AppWindow
process must name the pinned manifest. Every pinned profile must qualify.
The artifacts include both provider receipts of each host and the expected run record. Replay with `compare_receipts.py`
and pass the profile, window kind, managed receipt, candidate receipt and expected run record in that order, then
`--host silk` or `--host sdl` for the host they ran on. The receipts of the
[stock window host](../docs/CROSS-PLATFORM.md#gate-3-receipt) have the plain names. The other host has its name
before the provider, which today is `-sdl`.

On macOS, `khaoz_gpu_device_create_v2` can open a headless Metal device and command queue on the
system default GPU. Its frame depth freezes at creation. Requests for native diagnostic capture or
per-device validation receive typed refusals. Apple API validation is a process launch setting.
When a caller supplies a validation sink, the Metal creator delivers the actual device's
Objective-C class and highest Apple GPU family as informational observations during successful
creation. The family number is decimal. The diagnostic names are `MetalDeviceClass` and
`MetalDeviceAppleFamily`. The strings
are borrowed for each callback, and callback delivery happens outside the device registry lock.
`khaoz_gpu_device_describe_v3` reports the adapter name, completion fences, sampler anisotropy,
supported attachment sample counts, shadow maps and Metal color, extent and fragment storage-buffer limits.
Command lists open fresh command buffers, record Shared-buffer copies and uploads, and commit in submission
order. Recorded uniform uploads snapshot the caller's bytes and write the list's captured segment in command
order. Aligned writes use a blit, and partial words use a private byte-copy kernel. Begin refuses when the
queue's command-buffer slots are occupied so an unsubmitted recording cannot keep another Begin parked in
Metal during teardown. Each fence targets one commit on the queue. Reset clears the target while the earlier
work can still complete. A finite idle wait caps GPU waiting and uses try-once admission for the queue,
device state and device handle slot. It also tries the readback gate once when reserving setup or retiring
completed work.
Ordinary read maps drain submitted work. A uniform segment claim waits for its owner's receipt to publish
or be canceled on loss. Once published, the claim waits through the contiguous completion prefix for that
receipt before replaying deferred device writes. Receipt publication wakes the claim even while the submit
turn is held. Replay skips mapped bytes and resumes when that map closes.
Fenced buffer reads copy only after completion, keeping the destination unchanged when the fence or the source
window is busy. Healthy close drains the queue and revokes the device and child tokens. A fence poll that
already borrowed the device and was denied an activity lease reports pending across revocation unless it
observes latched loss. Fresh polls after revocation receive a stale-handle refusal. The managed adapter
publishes terminal fence state after native close returns. A command-buffer error latches device loss and
stops admission of further driver work.
The Metal graphics and compute entries compile bundled MSL stages with pinned Apple options and resolve
the supplied Slang entry names. Precise compute programs disable fast math. A per-device cache shares
successful stages by source, entry, stage and options. Programs retain their own reflected binding rows.
A pipeline checks the declared layout shape before native pipeline creation. Pipeline reflection checks that
the layout covers the stages using each binding before the pipeline can be used. Command lists emit
contiguous argument runs in each stage and namespace and use the list's captured uniform segment for buffer offsets.

Color and depth targets open lazily. Clear-only passes flush before rebinding, copying an attachment, resolving
or ending the list. The render route draws vertices and both index widths, with stream offsets and instancing.
Private images support array and cube slices, mips, sampling and color and depth attachments. A standalone
multisample color resolve optionally stores the source samples. Whole and subresource copies use the
named mips and slices and the tightly packed software pitches of Shared staging buffers. A cube contributes
six physical face slices, and whole copies match and traverse all physical slices. Private image copies
check the native pixel format pair before encoding. Combined depth and stencil uses packed staging layouts. A transfer between those staging layouts and a Private image
requires separate native planes.

Private image uploads accumulate in the device setup batch. A submission commits setup in front of
its own work. A drain reserves one submitted prefix and its pending setup, then waits for their completion
handlers to signal the receipts within the supplied budget. Fence polls and fenced buffer reads retain
the relevant handles through their individual slot gates. A short Metal gate protects the completion prefix
and staging reservations while the registry or general device state is busy. It releases before copying bytes
or updating the registry during failed buffer-map cleanup. A setup receipt retains its image and upload buffer
through completion. Healthy teardown waits for the submitted prefix and abandons setup after revoking the device's
handles.
Direct staging uploads write Shared memory and reserve only the bytes they copy against fenced buffer reads.
A mixed image and staging copy tracks only the accessed rows, so an update in the row gaps can proceed.
Ordinary maps reserve the staging allocation before waiting. Fenced maps use the supplied completion
target and staging use history, and return a null pointer while either is pending. Metal advertises timestamps
after creating a sample buffer on an adapter with a timestamp counter and a usable sampling boundary.
Timestamp markers close active encoders. A final-on-End marker follows owed clears and render finalization.
The submission keeps each pool's native resources alive until completion. An enabled Metal timestamp
capability reports 64 valid bits and zero in `timestamp_period_bits`, which means calibration is per batch.
Each Ready resolve supplies that batch's positive period. Vulkan's enabled capability and Ready resolves
both carry its fixed nonzero period.
The other RIDs report Metal unavailable. Legacy device creation selects Vulkan, and device-scoped
operations route by the token's owner.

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

`khaoz_gpu_device_read_counters` samples the headless Vulkan device from any thread without a
registry or device lock or a driver call. Initialize the output size and version before the call.
It reports cumulative drain and ring-stall counts and nanoseconds while the device token is live,
including after a fault or device loss. Explicit drains and ordinary read maps poll the submitted
cutoff and count waits for work still outstanding. Write-only maps and fenced probes leave the
drain pair unchanged. A frame boundary waits outside the device
and submission gates when the next uniform segment is busy. A device-level uniform update
counts each busy inactive segment whose write the GPU queue orders after earlier work. The
outstanding gauge falls when the upload submission retires. Each atomic reading is whole.
Frames begun and swapchain acquisition readings are zero on this headless provider.
A live Metal token returns the typed unsupported refusal and clears a correctly sized output record.

The candidate supports buffer and texture upload, copy, staging map and fenced readback.
Textures can be 2D images, arrays, cubemaps, cube arrays or CPU-mappable staging resources.
The device records the adapter's image format and usage profiles at startup. Texture creation
checks the format, usage and shape against these profiles. `KHAOZ_GPU_REASON_TEXTURE_FORMAT_USAGE`
identifies the requested format and usage before image allocation. Attachment sample
counts follow those same limits. A cube array requires the adapter's cube array feature.
Each cube contributes six consecutive image layers. Framebuffer attachments select mip zero and
face or layer zero through a 2D view. The storage view selects mip zero over all layers.

Buffer/image copies and image uploads refuse a multisampled image with
`KHAOZ_GPU_REASON_MULTISAMPLED_TRANSFER_IMAGE` and its handle. A copy checks its recording, both
handles, the named subresources and the sample counts, in that order, before a mapped staging side,
the depth pairing and the region. Staging subresources are checked before image subresources.
Two images must share a sample count, and two staging textures may declare different ones.
An upload checks its region and payload length before the sample count. Texture creation refuses
unknown usage flags as an invalid argument carrying the flags, after the nonzero shape, staging mix
and format checks and before cube geometry. Staging textures use a buffer
regardless of their declared sample count. The candidate aligns each mip to four bytes and limits
the padded buffer to `UINT32_MAX` bytes.

Texture transfers select mip levels and actual array layers. Regional color copies accept
formats with the same texel size. Depth transfers copy the depth aspect and transition both
aspects of combined formats. D32S8 uploads and staging rows use four bytes per depth texel. Staging maps expose mip zero
and layer zero. An ordinary map reserves its staging resource before waiting,
flushes setup, and drains for read modes.
A write map waits only through the staging resource's last submitted use before exposing
host memory. A fenced texture map checks the fence and last submitted use without draining.
The typed compute and graphics program entries accept sized stage payloads and binding rows.
A payload identifies its stage, SPIR-V or UTF-8 MSL kind, borrowed bytes, UTF-8 entry name
of up to 255 bytes excluding the terminator, and a checked precision flag. SPIR-V encodes its requested float policy
before crossing the ABI. The backend consumes or copies these spans before it returns.
Compute also carries three positive workgroup dimensions whose product fits in `uint32_t`.

The sized `khaoz_gpu_device_desc_v2` input freezes the uniform frame depth when the device opens.
The original device descriptor uses three segments.

A binding row carries the logical set and slot, resource kind, visibility and reflected Metal
namespace and index. Sampled textures and storage textures use separate resource kinds.
Layout elements carry dynamic-offset eligibility and resource-set bindings carry buffer byte
windows. Shared validation checks record headers before reading payload fields, then checks
payload shape, unique logical slots, resource kinds, stage visibility and workgroup dimensions
before dispatch. Only MSL payloads require a resource-kind-compatible Metal namespace and a
unique index within that namespace. The refusal reason identifies the failed check, with field
meanings documented in `khaoz_gpu.h`. The program handle is written on success. Vulkan uses the
typed entry for compute and its existing SPIR-V graphics entry for draws. The compute entry
matches the named SPIR-V entry and declared local size, then checks the adapter's local size and
invocation limits before creating the shader module.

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

The Metal candidate resolves the bundled MSL kernel, reflects its active arguments and checks the local
group against the adapter's per-axis limits and the pipeline's total thread limit. Its dispatch group counts
cover the full unsigned range. A zero group axis records no GPU work after recording and pipeline admission.
A serial compute encoder orders dispatches, and tracked buffers and images order render and blit handoffs
at encoder boundaries. Compute dispatch, buffer blits and unrelated mip generation preserve pending
attachment clears. Mip generation applies a clear owed to the texture's base level before the blit.
Dispatch checks the bound layout for each reflected active set before encoding.
A storage image binds the entire Private texture, including all array slices, with shader read and write access.
The candidate advertises compute in its feature mask.

`khaoz_gpu_commands_read_attachment_clear_state` reads the open or sealed Metal recording on its
recording thread. Initialize `size` and `version` in `khaoz_gpu_attachment_clear_state` before calling.
The count advances when a render encoder successfully begins with queued clears. The pending color
mask and depth/stencil flag describe the clears still queued. The query performs no encoding or GPU
wait. A new recording starts with an empty snapshot. Reads validate owner, command kind and record
header. Refusals preserve the caller's record. Vulkan reports the typed unsupported reason.

The Vulkan candidate reads the limits from the selected physical device. Compute recording
ends rendering before dispatch. Storage writes and read-only buffer accesses are tracked for
the sets reachable through the current pipeline layout. A conflicting draw or dispatch emits
one shader dependency barrier. Image layout transitions cover mip zero and every layer for a
storage view and the complete view for sampling. Storage alone does not add sampled usage.

`khaoz_gpu_device_describe_v3` fills a sized capability record. It retains the four
single-sample attachment usage masks and reports the implemented sample counts for each
format and attachment usage combination. The device-wide mask is the set callers can use
across the engine's render targets. These masks describe admission. Texture creation still
checks the requested extent and usage against the adapter. Timestamp valid bits, binary64
period bits, diagnostics availability and storage texture formats are zero while unavailable.
The Vulkan candidate advertises compute and completion fences in the feature mask.

`khaoz_gpu_device_describe_v4` uses the device token to return its `khaoz_gpu_backend` value
and the v3 capability record. Initialize the outer size and version. The capability record has
its own v3 size and version, and a refusal leaves the outer record intact.

`khaoz_gpu_framebuffer_describe` fills `khaoz_gpu_framebuffer_info` with the attachment shape used
to validate a graphics pipeline against the framebuffer. Set `size` to the record size and
`version` to `KHAOZ_GPU_DESCRIPTOR_VERSION`. `color_count` gives the number of active entries in
`color_formats`, an array of 64 `khaoz_gpu_pixel_format` values in attachment order with unused
entries set to zero. `depth_format` is `UINT32_MAX` when depth is absent. `sample_count` gives the
attachments' sample count.

Both candidates describe offscreen and device-owned window framebuffers. The query leaves GPU and
recording state untouched and can run while another thread records. A window reports one color,
no depth and one sample before or after acquiring an image. Vulkan uses the negotiated format
and reports `WINDOW_SURFACE_PROFILE` if the format is unavailable. Metal uses its configured BGRA8
UNORM format. A refused query preserves the caller's record.

`khaoz_gpu_commands_resolve_texture` takes a sized record with same-device source and
destination texture handles. It resolves color mip zero and layer zero from a multisampled
render target to a single-sample texture of the same dimensions and format. A
`preserve_source` value of one requires preservation of the stored source samples. Zero permits discarding them.
The shared entry checks the handle kinds, ownership, record header and texture shape
before dispatch, and reports a shape mismatch before a closed recording. An unsupported backend refuses after handle admission, before texture shape validation.
Both entries refuse reentry from a validation sink delivering for the same
device. The Vulkan candidate ends rendering before recording the resolve and retains both textures
through submission. Both settings keep source samples when the render pass stores the source attachment. The command list serializes
recording while the resolve driver calls run outside the shared device lock.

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
begin. A busy device, timestamp pool or fence slot can report Pending without waiting, as can busy
backend polling state. Metal samples the completion prefix under its try-once device state admission.
A published device fault takes precedence over contention. Backends recheck loss after polling and before reading ticks. Metal rechecks
again after sampling the end clocks, before reading its counter buffer or making the batch terminal.
Resolving retains the device through publication and pool release. Validation queued by a
poll is delivered at a later blocking boundary.

`khaoz_gpu_device_create_v2` freezes the optional compiler metadata and runtime invocation request
and the uniform frame depth before opening the selected backend. Its sized
`khaoz_gpu_device_diagnostic_desc` has a nested legacy descriptor with its own required header. Metal
uses `KHAOZ_GPU_DIAGNOSTIC_METAL_EXPLICIT_SETTINGS` to distinguish frozen settings from an ordinary
headless open. Frozen Metal devices expose counter metadata only when
`KHAOZ_GPU_DIAGNOSTIC_COMPILER_METADATA` is also set. Compute limits remain available in both modes.
`khaoz_gpu_pipeline_read_diagnostics` reads graphics or compute pipeline evidence outside measured
frames. The shared entry admits up to 1 MiB of bytes, 1 to 64 executables, up to 256 statistics
per executable, a total no greater than the product of those row limits, 1 to 256 UTF-8 bytes
per text field, 1 to 16,384 UTF-8 bytes for compiler flags and 1 to 4 enumeration attempts.
Backends enforce those limits before allocating or filling native arrays. Zero byte capacity
permits a refusal or a known size query without materializing evidence. Vulkan compiler reports use
the public `GpuPipelineCompilerReport` member names, numeric enum values and detached text. Metal
publishes a bounded hardware metadata object with `schema` equal to `khaoz.metal.hardware-metadata/1`.
The `timestampStatus`, counter `sets` and sampling `points` members appear only when counter metadata
is enabled. Compute snapshots also include `executionWidth` and `maximumThreads`. Its managed provider
combines those facts with the pipeline's retained construction identity. Metal's compiler metadata
request enables no native executable statistics or runtime invocation capture.
The ABI's Available status means a snapshot was published. A complete Vulkan enumeration with zero
statistics publishes an Unsupported compiler report that retains its executable rows. The result
reports the availability reason, written bytes and required bytes when known. On this raw read, failed calls and
unavailable results leave the byte span unchanged. The Vulkan candidate reports support in
`diagnostics_available` when the selected adapter advertises the executable extension and
feature. `khaoz_gpu_device_describe_diagnostics` reports the adapter UUID, driver version and
actual capture flags. Compiler capture must be requested before opening the device.

`khaoz_gpu_pipeline_read_budgeted_diagnostics` uses the same backend-specific payload as the raw read
with a separate counts record. Metal publishes a complete snapshot and its counts together, or refuses
with the caller's bytes intact. Vulkan count flags identify observed totals, whether the executable total is
definitive, and any refused index or count. Its Available result may carry an incomplete
Invalid report with admitted executable and statistic rows. Device loss during enumeration publishes this snapshot and its counts before returning
the typed device-loss refusal. A malformed or non-finite vendor statistic contributes an
Invalid metric to the retained count. A successful report fits in exactly its serialized
byte length. For an incomplete report the result reason remains available even when its
text does not fit in the JSON. The original read refuses an invalid metric with QueryFailed before serializing
that metric, and leaves the byte span untouched when enumeration fails.

Vulkan and Metal `khaoz_gpu_graphics_pipeline_create_v2` require and copy a witness into the compiled
pipeline. The witness is a compact UTF-8 JSON object of at most 32 KiB. The transport accepts unescaped
member names and object, array, string, unsigned 32-bit integer and null values. It admits up to eight value
levels and a `CompilerFlags` string of at most 16,384 decoded UTF-8 bytes. Vulkan requires literal
`CompilerFlags`. Metal accepts JSON escapes and valid surrogate pairs, preserving the original JSON bytes.
The caller owns the schema
and correspondence to the compiled pipeline. The managed Vulkan and Metal candidates supply a
`GpuPipelineConstructionIdentity` for graphics creation. If the Metal flags exceed the wire budget,
the native witness uses `metal.compiler-flags.sha256:` followed by the SHA-256 of the managed flag text
in UTF-8. The managed construction identity keeps the full flags and bundle names. The Metal compute
wrapper retains its identity in managed memory.
The legacy creation entry accepts no witness. Construction reads can report the required size
without copying it. Vulkan compiler reads include the same witness and retain vendor statistic types and text.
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
Resource layouts cache native descriptor set layouts by descriptor type, shader stage visibility,
writability and caller-offset policy in binding order. Resource sets allocate from shared pools with separate
budgets for each descriptor type and set slot. A set owns strong references to its layout
and resources. Its final reference returns the allocation to the pool, so a recording can
keep the full set alive through submission retirement. Resource sets support frame-backed
uniforms, read-only and writable structured buffers, sampled and storage textures, and samplers.
Graphics pipelines compile from the program's shader modules and entry points. Each ordered
set layout list shares one pipeline layout. Dynamic rendering takes the color and depth formats
from the pipeline description, and the driver cache lives in memory for the device's lifetime.
The pipeline and its layout stay alive through any recording that retains them.
Color and depth attachments and graphics pipelines share the framebuffer's sample count. The device
description reports separate masks for attachment-only and sampled attachment use. The common sample
mask intersects the engine's render target formats and color, depth and stencil framebuffer limits.
Pipeline admission uses the same attachment usage flags as texture creation, including the transfer
destination needed for the initial clear. Attachment creation queues a clear to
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
framebuffer attachment. Sets bind independently at each bind point. Each uniform offset adds
the current frame segment base to its resource window. The authored dynamic element also adds
the caller's offset. Device-level uniform uploads update every segment. A recorded uniform
write advances the segment after a prior writing submission, with queued transfers ordering
updates against earlier reads. Recorded uploads target the current segment. Public buffer
copies use the supplied offsets in the underlying allocation. Shader writes are visible to a later
staging copy. Recordings retain geometry buffers, pipelines, sets and attachments through submission completion.
Eligible color textures support recorded mipmap generation. Depth uploads and copies use the depth
aspect, and multisampled color attachments support explicit resolve.

Compute recording holds a per-list lock and releases the device mutex before entering Vulkan.
The same list lock orders other commands that touch the recording.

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

On headless MoltenVK an unbounded drain covering timestamp work holds queue admission from the
cutoff probe through `vkDeviceWaitIdle` for host query publication. A windowed MoltenVK device
attaches a fence to each timestamped submission and drains that fence alongside the submitted
timeline. It retains the recording and its query storage until the fence signals. Present fences
remain with window close. Successful drains collect recordings through their captured timeline value. Driver submission and destruction run as CPU work outside the wait budget.
Finite drains leave validation delivery for a blocking call. Fence polls and fenced buffer readback
return not-ready if a required handle slot or the device state gate is busy. Buffer readback validates
token generations, ownership, the staging window and device fault status before trying to borrow the
device, buffer and fence slots and enter device state. A busy buffer read leaves its destination untouched.
The published handle slots keep that metadata readable without locks. Fence polls, fenced texture
maps and buffer readback only observe completion. Ordinary maps recheck ownership after
flushing setup, and a rejected staging lease is released outside the device lock.
Submit, ordinary maps, explicit resource
disposal and successful drains release completed recordings outside the device lock.
`khaoz_gpu_device_frame_boundary` polls submitted work, waits if the next uniform segment is busy and releases
completed recordings' storage and retired resources. The next uniform write uses the segment opened
by the boundary. Vulkan waits on the busy segment's timeline value outside its gates and leaves
queued setup alone. It queries the live timeline even when caught up so an idle device can
observe device loss. A lost device retains work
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
unavailable. The candidate prelinks its required CoreCLR imports at startup so native library
resolution stays outside the frame path. The headless candidate reports `DriverCommandLists=true`,
`DriverConcurrentCreates=false` and completion fences. It reports timestamps when the selected
graphics queue has 1 to 64 valid counter bits and the physical device supplies a finite positive
tick period. A Vulkan recording retains its pools through completion. Resolving uses preallocated
query storage, a nonblocking fence poll and a query read without the Vulkan wait flag.

Product CI tests the driver-free GPU ABI on every RID. A hosted Linux x64 job uses the staged
shipping binary, native test binaries from the qualified Linux build and managed candidate
tests from the product build. The tests run with the Khronos validation layer armed and check
for zero validation errors. The pump's lines would otherwise be discarded, so an armed candidate test
process prints warnings and errors to the console and a failed zero-error check lists the latest ones.
The screen effects fault tests list them the same way, and the job uploads every render TRX, so a
hosted failure keeps its messages. The timeout fixture holds work behind a real timeline semaphore
so the first wait is inconclusive regardless of driver speed.

The textured-scene Vulkan proof runs `Golden3D_TexturedMesh` and its bundled-shader companion
in separate processes with `KE_VULKAN_TEXTURED_GOLDEN_PROVIDER=candidate` or `control`.
Each test pins the adapter, verifies the concrete provider and device and counts validation
errors through device teardown. The lavapipe result gate requires both named passing results
and the corresponding Vulkan evidence in their TRX outputs. Changes selected by the render segment
require these two processes. Partial scene scopes can use the verified Linux x64 asset from a
prior four-RID stage when the native inputs match the scope baseline, any Render.Tests changes are
in `Gpu/`, and Render.Tests is the only selected native test or project. The gate always runs
the current managed scene and trace tests. `Test: native-gpu-linux-x64` keeps both TRX results in
`vulkan-textured-results`.

When the run also builds native code, `Test: native-gpu-sanitized-linux-x64` runs beside it. It builds its
own ASan and UBSan library, repeats the candidate test against it and keeps its results in
`vulkan-sanitized-results`. With strict validation the same library then draws real `Scene3D` packets
through both renderers: the paired parity controls, the six combined rows that resolve with ambient
occlusion, and the combined point shadow scenario. A run without a native build skips the job.

The same job runs the `gpu-driver` CTest roster on the pinned lavapipe driver with ASan, UBSan and
LeakSanitizer. It checks native host-memory leaks across the same resource lifetimes using only
Mesa, LLVM, loader and validation-layer module suppressions. ASan and UBSan stay fatal in the
managed golden. Candidate allocation stacks there include managed runtime frames, so suppressing
those frames could mask native leaks. The golden's Vulkan validation checks for leaked Vulkan
objects at destruction. Host-memory paths reached only through the managed host have no leak check.

## Render domain

The `render` domain requires `gpu`. The [render ABI](include/khaoz/khaoz_render.h) supports multiple
renderers on one live GPU device. The creating thread owns registration, lookup, prepare, record
and destroy. It can destroy a renderer after device teardown. Renderer operations that require a
live device report loss as unavailable with the renderer and device identifiers.

Prepare borrows a version 1 frame packet and checks every block's bounds, size, stride and count
before reading any payload. The required frame view carries camera and frame timing inputs and
separates internal target and display sizes. The rigid stream carries a caller mesh key, an absolute transform or an integer anchor and local
transform, and separate early-cull and main-pass cull decisions. The key carries the scene slot and
generation. A stale key keeps its instance row and skips its draws. An early-culled row is omitted
from the upload, while its mesh retains its first-seen run position. A main-pass culled row keeps its
upload slot and breaks the visible draw span. Display lines carry pairs of 28-byte render-relative vertices and use the
view's unjittered matrix. The post and quality blocks carry lighting, background, tone, edge and
blit settings. Quality carries the frame's resolved sample count, FXAA choice and mip downsample choice.
Their producer revisions advance when the corresponding payload bytes change.
The native packet registry defines accepted kinds and their shapes. The managed writer registry emits
the version 1 blocks in wire order.
The fixed-width feature set uses bit `n - 1` for feature id `n`.

Frames with point lights supply the submission-ordered 104-byte light rows (kind 12) and the
184-byte cluster view (kind 13). An explicit PointLights (16) requirement needs a nonempty light
stream. Anchored positions and exclusion bounds stay local to signed integer anchors. The cluster
view supplies the inverse of the backend-corrected raster view-projection, the camera forward and the
fused-arithmetic policy. For a perspective grid, supply the log of far depth divided by near depth
and the 23 interior depths in increasing slice order. Render3D uses the managed cluster grid's values
to preserve byte identity across math runtimes. An absent inverse or invalid grid selects the complete
submitted light list. Point shadow settings (kind 15) carry the enable flag, budgets, layout and
receiver settings. The per-light request fields stay in kind 12. A request with point shadows enabled
implies feature 17. Supply the managed 90 degree perspective scale in kind 15 for byte-identical face
matrices across runtimes.

A frame with skinned draws carries three more blocks. The 160-byte skinned rows (kind 25) hold a skinned
mesh key, an absolute transform, colors, dissolve values, a motion key, the rigid row's flags and a bone range.
The mesh brings its material and alpha cutoff, as a rigid mesh does. The bone palette (kind 26) holds the
composed matrices the ranges point into. Render3D writes the bones of each live row in submission order and only as
many as its mesh has. The skinning settings (kind 27) say whether the scene deforms in the vertex shader or
before upload. Prepare refuses a range outside the palette, more than 128 bones and a count that differs from
the live mesh, and names the row. A stale key skips the draw.

Prepare also decides which skins later passes draw. A skin stays when the camera sees it, or when it casts and
a cascade or an eligible point light sees its rest sphere, grown by half for poses that leave the rest bounds.
The near plane of a cascade hides nothing, because casters in front of it are clamped onto it. A static point
light is eligible while its atlas exists, and dynamic ones, nearest first, while the frame's budget lasts. The
prepare results count the live skins the camera sees and those it culls. Shadow-only skins are in neither count.
What follows for a skin depends on the arm the skinning settings choose. Each view brings its own settings, so
the arm can change between two frames and between two views of one frame.

When the vertex shader deforms, the kept skins take consecutive 256-byte header slots (image kind 36) and a
compact copy of their bones. Record uploads the headers and one 8192-byte palette slot for each kept skin before
the first draw, into two uniform buffers that hold at least eight slots. A slot past a skin's own bones keeps
what an earlier frame left there, or zero in a slot never used. No load checks the bone indices of a mesh, so
callers keep them below its bone count. After the blob shadows, the skins the camera sees draw one by one in
submission order with `model.skinned` or `model.skinned-dissolve`, in the variant of the output. Both programs
share a frame set built from the shared `model.rigid` rows with the header at a dynamic offset, a palette set at
a dynamic offset and set 1 of the material. A changed row replaces that set and drops those of other outputs, so
none keeps a replaced buffer alive.

When the CPU deforms, prepare writes the 64-byte vertices of every kept skin into one stream (image kind 37) and
a 128-byte rigid instance for each (kind 38), both in submission order. The arithmetic is that of the managed
`SkinningMath.SkinVertex`, with the fused or plain multiply and add the settings name, so the bytes are those the
managed renderer uploads. It runs on the calling thread and a warm frame allocates nothing. The last two prepared
frames keep their streams. Record uploads both into vertex buffers for at least 4096 vertices and 64 instances.
The skins draw at the same place and in the same order with `model.rigid` or `model.rigid-dissolve` and the rigid
set of their material, each from its own base vertex and first instance. A bone index from the mesh's bone count
to 127 poses like an identity bone. A weighted vertex whose index is outside 0 to 127 cannot pose, so record
refuses a frame that keeps such a skin with `SKIN_BONE_INDEX` before anything is recorded, and names the vertex
and the mesh. An index is truncated first, and NaN counts as zero.

The buffers of both arms at least double when they grow, and a growth drops every set that names the replaced buffer.
A refused growth refuses the record and keeps the recorded buffers. The record results count the drawn skins, their triangles and the skin bytes of the frame. Those
are 64 for each bone of a kept skin and 128 for each drawn one when the vertex shader deforms, and the whole
stream and its instances when the CPU does. The skin counts, the upload bytes and the refusals are those of the
prepared frame. A skin whose mesh is unloaded between prepare and record draws nothing and still counts.

A kept skin that casts draws into the shadow maps in both arms, with its dissolve, complement and shadow inversion.
The cutoff of its material is ignored there, so a masked skin casts solid.

Every kept caster draws into every cascade. When the vertex shader deforms, the skins follow the rigid casters of all
cascades with `shadow.cascade-skinned`, `shadow.cascade-skinned-dissolve` or
`shadow.cascade-skinned-dissolve-inverted`. Each cascade and kept skin has a 256-byte slot in one uniform buffer that
holds at least eight, and record fills them all before the pass. A solid caster fills 64 bytes of its slot and a
dissolving one 160, and those are the bytes the record results count. When the CPU deforms, the skins of a cascade
follow its rigid spans, from the deformed stream and with the rigid program of their cast kind.

A pose is not part of the caster signature, so the atlas is drawn again in every view with a kept caster, even one
outside every cascade, and once more in the view after the last one left. Only a successful record moves that state.

In a point shadow row the skins that the light sees follow the rigid spans of each face, with `shadow.point-skinned`
and its two dissolving forms or, when the CPU deforms, with the rigid point programs. The vertex shader arm has one
256-byte slot for each kept skin and uploads them once for all faces. A dynamic light draws its skins into its base
row and a static one into its transient row, which its atlas gains in the frame after the light asked for it. Until
then the skins go into the base row when a moving rigid caster has that row drawn completely, or when the row still
holds what moved in an earlier frame. Otherwise they cast from the next frame on. The three pipelines and the first
slot belong to the atlas, so a refusal of one refuses the layout. A refused growth of the slots refuses the record.

Native does not yet write the motion of a skin. A frame with a live skin that writes motion, which temporal frames and
the MotionVectors view do, therefore refuses as Skinning (34) before anything is recorded, in both arms. A skin that is
stale at prepare never refuses a frame, but an explicit Skinning requirement needs a live one.

Environment settings (kind 6) carry the sky anchors, colors and up to eight directional discs.
For `BACKGROUND_SKY`, set `ENVIRONMENT_SKY`. For `BACKGROUND_ATMOSPHERE`, set both
`ENVIRONMENT_SKY` and `ENVIRONMENT_ATMOSPHERE`. Recording reports `FEATURE_UNPORTED` with
Sky (2) or Atmosphere (3) when the matching producer settings are missing. Physical atmosphere
allows zero through 16 aerial shadow taps. Prepare refuses more than eight discs or more than
16 active taps with the corresponding environment count reason and the supplied count.
The physical atmosphere record carries transport settings and the producer's sample at absolute
camera altitude, including the resolved sun and moon, transmission, opacity, fog and lighting.
The producer evaluates this sample with the managed math before prepare. Native packs the
384-byte atmosphere and 608-byte sky uniforms and applies the sampled key, ambient and fill before
recording shadows and rigid shading. The packet includes nine RGB irradiance coefficients for
directional indirect lighting. For directional mode without an atmosphere, block 6 can carry
authored coefficients even without a sky. Absent or all-zero coefficients in that case select
ambient RGB divided by the constant basis value 0.282095 in coefficient zero. An active
atmosphere preserves zero irradiance. The rigid frame stores the enable flag at byte 1376
and nine padded RGB vectors at byte 1392. Uniform mode clears all 160 bytes.
The atmosphere diagnostics report cumulative static rebuild and sky-view draw counts.
After submitting the frame, a caller can copy the LUTs as packed RGBA16F rows when the last
successful recording had atmosphere enabled. Texel copies require a live device. Size queries
and capacity checks use the recorded metadata.

Render3D writes into a pinned arena that grows at frame boundaries. Prepare returns the rigid
record count and an FNV-1a digest of the blocks in table order. For each block, the digest hashes
the 32-bit little-endian kind and byte size followed by the payload. Offsets, gaps and revisions
are excluded. Prepare packs into reusable staging storage and publishes the frame after packing
succeeds. A refusal preserves any previous prepared frame. Prepare packs the first-frame upload layouts, even when the packet
requires a feature outside that renderer's support. Record combines declared feature bits with the
features implied by the packet settings and refuses the lowest unsupported id before recording
any GPU commands. The native admission table lists settings that imply a feature and the native
producer for each supported id. A raw caller must declare requirements the packet settings cannot express.
Feature id 1 is reserved.

Native recording fits the directional cascades and refreshes their persistent single-sample
atlas before the opaque pass when the fit or casters change. The shadow settings carry four rows of
practical split depths, one for each possible live cascade count.
Each row starts at `(count - 1) * 4` and has `count` active depths. Store the hold angle in radians
between the live sun and the direction reported by the last successful directional diagnostic.
Positive infinity selects immediate adoption when there is no held direction. Render3D computes
the split depths and angle with the same routines as the managed renderer. The
opaque pass clears the scene attachments and draws rigid instances that sample the atlas while
writing the scene's single-sample or multisample attachments. Atmosphere records its LUTs before
the directional atlas. It rebuilds transmittance and multiple scattering when the physical
settings change and draws sky-view on every enabled recording. MSAA resolves raster depth color
and normals before the far-depth background draw, then resolves scene color after the last
scene color writer. Each resolve allows its
multisampled color source to be discarded after the last use. Hardware depth stays
multisampled. Post filters follow the [renderer support contract](../KhaozEngine.Render3D/README.md#renderer-selection).
Each active scene filter writes to the free ping. A bloom composite counts as one ping write.
Edge taps compensate for preceding ping writes when reading scene normals and depth. When Quality
requests mip generation, build the mip chain only on the last written source. The final blit corrects
the chain's vertical orientation.

For single-sample rigid motion set `QUALITY_MOTION` and supply temporal settings (kind 18).
Set `QUALITY_MOTION_VISIBILITY` on devices with at least five color attachments. Motion occupies
RG16F output 3 and clears both channels to 65504. The optional R8 key visibility output occupies
slot 4 and clears white. Both use `model.rigid-motion`, with variant `visibility4` for the fifth
attachment. Debug settings (kind 7) with `DEBUG_MOTION_VECTORS` replace the host image after
blit and before lines. Temporal sizing on its own remains independent of resolve.

Advance the frame index once per Begin. The primary view fixes the AA mode, debug mode, dimensions
and phase count. Native derives Halton jitter from the index and the unrounded display to internal
ratio. The producer evaluates the turn threshold with the managed normalized forward vectors and
acos. Native checks absolute eye travel and origin jumps and rebases the previous view across
one-cell steps. The raster matrix includes jitter. Overlay and motion matrices omit it.
The recorded temporal diagnostic holds the primary view's reset reason even on a later valid frame.

Set `active_at_begin` from the request at Begin. Beginning with motion off clears prior keys.
Eligibility follows the request when each draw was submitted. A prepared view fixes that
request for later draws only after its record succeeds, so a dropped view leaves them on the live
request as a managed frame without a render does. In a frame with motion or mixed
submissions, a keyed draw made while motion was off sets `RIGID_SKIP_MOTION_WRITE`. A wholly
inactive frame keeps its original rigid rows and tracks nothing per row. Shadow-only draws never
write keys. The last eligible submission wins, including culled draws and exact integer anchors.

Only a successful record delivers the packet's submissions. If a frame ended with eligible draws
that were never recorded, supply its complete eligible stream in kind 19 on the next active Begin.
This covers a dropped preparation, a refused record and draws submitted after the last recorded
packet. The primary view and its camera history still come from the last recorded frame. The key
tables retain their entry and bucket storage across frames. A successful record with motion off
retires the motion uniform, slots and previous matrix buffer together. A refused change retains
the live buffers and their capacities.

The temporal diagnostic reports motion upload bytes separately from the instance stream and
identifies the visibility attachment. The motion frame is 144 bytes. Per-instance float slots
index the compact previous matrix upload, with -1 for camera-only motion.

The history owner stages two display-size RGBA16F color and confidence pairs, two internal
R32F previous depth images and two internal R8 key visibility images. A repeated record of one
resolve index keeps its pair and the validity, certificate and jitter that the first record read. A
new index reads the previous write. A change of device, internal or display extent, or history
detail replaces the targets. Switching scene HDR reports DeviceReset and advances the pair on the
same fixed-format images. Disabling resolve releases the targets. Only a successful record publishes
these changes. Dropped preparations and refused records leave the prior temporal view, validity,
generation and pair intact. The motion-only route allocates no resolve history.

Each visibility image carries a certificate that says whether it was fully lit, and the owner keeps
the jitter it was rendered with. The next recorded frame reads both, and replacing the targets drops
both. The owner also holds the opaque copy, the split route's images, the outline set and one
resolve set per history slot, so none of them outlives the images it binds. Fine detail adds a color
pair at twice the display on each axis, an R8 classification and four RGBA16F child images at display
size, with the framebuffers and sets both slots need. They follow the same pair index. When a record
replaces the history of a frame whose reset rules allowed reuse, it reports a Resize reset, and motion,
the resolve and the published view all use that final validity. The motion upload then holds the invalid
form, although the prepared image keeps the form the packet asked for.

Record creates everything Fine adds before any pass prepares, after it settled an ambient occlusion
refusal. That includes the Fine pipelines and sets of a count probe or a debug view. What Display
history needs as well comes first, and a refusal there refuses the record. If the GPU refuses something
only Fine asks for, the frame resolves Display history. It reports that detail with
`KHAOZ_RENDER_HISTORY_FALLBACK_CREATION_FAILED` and the refusal as diagnostic kind 19, and a history that
was still valid resets with HistoryDetail. The next frame compares the detail that was recorded, so it
continues the Display history. Native tries again whenever a packet asks for Fine, so the caller decides
how long to hold a refused request. The rules of an ambient occlusion refusal apply to device loss and to
a failed allocation of the library itself.

A view of a resolving frame supplies temporal resolve settings (kind 24). The first view carries the
entry, sharpness, mip bias pair and camera travel. The producer computes them, because the entry
depends on its device limits and the other values must match .NET bit for bit. Later views carry zeros
and their own `internal_bloom`. That field replaces the Bloom flag in the target key of a resolving
frame, since the resolving view blooms at display size and only a later view needs bloom images at the
internal size. The bloom key decides only whether the crossfade source survives. While a frame
resolves a bloom change keeps the source, because managed then adds and drops the internal bloom
images in place. A bloom change alone never replaces the native scene targets. The prepared images of a resolving view
include the 256-byte resolve uniform, the 16-byte depth store uniform and the sharpen uniform. Its
post chain takes display-size texels, sharpens after tone mapping in HDR and before the palette in
LDR, and leaves outlines to the resolve. The two display-size chain images live beside the history,
because a later view of the same frame can replace the scene targets. They leave when the history is
replaced or released, since the chain's sets name its images. A grade or distortion set also names
an image from outside the history, so it leaves as soon as a resolving view runs without that
filter. A distortion set also leaves when a quality change replaces its field, whichever history slot
it serves. When a view of any kind replaces the scene targets, every history and display set that names
one of the old images leaves with that record, so no set keeps them alive. The history pair and the
display images stay.

The first view of a frame with `QUALITY_TEMPORAL_RESOLVE` resolves. Native supports Display and Fine
detail with a fused or split entry and one sample. The split entry writes five color
attachments in one pass and Fine writes six, so a device with fewer takes neither. Any other request
refuses with Temporal (10) before the command list is touched, so it never turns into a Display
image. Render3D sends none: a temporal scene is single sampled, and the facade picks a detail and an entry
that the device can record. Such a view records in this order after the opaque pass:

1. Blob shadows, the two ambient occlusion draws, then the background. A view that does not resolve draws
   its background after the depth and normal resolve instead.
2. The opaque copy of scene color, which holds the occluded scene and the background but no ground decal.
3. Ground decals and the distortion field.
4. With an outline, the outlined scene color and the outlined opaque copy, into the two scene pings.
5. The resolve. The split entry prepares at the internal size into four images and the next previous
   depth, then accumulates at display size. The fused entry resolves in one pass and then stores depth.
   Separate programs serve an upscaling accumulate and a record whose visibility certificates allow the
   visibility reads to be skipped. Fine detail overrides either entry and reports fused. It classifies
   each display pixel, then resolves the history pair and the four children in one pass. At equal
   internal and display sizes the classification also stores depth and visibility, and otherwise a third
   pass stores both. One program serves every certificate, because a certified one could round the
   stored detail differently.
6. The visibility store, unless Fine drew it. Its certificate holds when the view has no visibility
   attachment or no directional shadow with a positive strength.
7. With a counts request, the probe that samples the resolve into a 32 by 18 RGBA8 image, copied to a
   staging image. Fine detail has its own program, which reads the Fine pair before the update.
8. With Fine detail, the update that writes the children into the Fine pair.
9. The post chain at display size, starting from the resolved history color.

Lanes 30 and 31 of the model uniform carry the material mip bias and its scale on the resolving view and
zero on every other view. Diagnostic kind 18 reports the entry, validity, certificate, upscale and
sharpen that the last view recorded, and is absent when that view did not resolve.

The four resolve views draw after the blit, on the resolving view alone. They evaluate the resolve again
over the same inputs and read slots with `temporal.debug`, or `temporal.detail-debug` under Fine detail. A
later view of that frame draws its ordinary image. A frame that does not resolve refuses such a mode with
DebugView (33), so Render3D leaves the debug block out of a view that managed would not draw it over.

Diagnostic kind 20 returns the disoccluded, reactive and clipped samples of the last successful record
with `counts_requested`, out of 9216, and the frame index they belong to. The staging image outlives the
record, so later records without a request leave the counts readable. Reading them waits for the GPU.
Submit the list that sampled them first, and read them before the next record with a request, which
overwrites the image.

A nonempty distortion sprite stream (kind 16) requires distortion settings (kind 17).
Rows are 48 bytes in queue order with absolute positions. The producer supplies the camera
basis and inverse of the original unjittered display matrix. Native rebases positions and eye,
packs the 192-byte field uniform with the display matrix, frame time and clear red depth marker,
and uploads one instance stream. The field pass clears RG16F to zero and blends additively
against resolved scene depth. Full uses divisor 2 and Reduced uses 4. Divide each internal extent
by the divisor with integer truncation and clamp to at least one texel. The field is a named
pass target keyed by its texture description. A quality change that yields another extent replaces
the field together with the framebuffer and apply set built over it, and keeps the accumulation
set, which binds only the frame uniform, resolved depth and the point sampler. A quality change
that clamps to the same extent reuses the field, since every frame clears it and uploads its
divisor. The managed renderer reallocates on every divisor change, so the two differ there in
allocation count and never in pixels. An empty queue releases the field, its framebuffer and both
sets. These changes happen in the record's copy of the target cache, and only a successful record
publishes that copy. Applying the field counts as the first ping write, including for edge and
blit flips.

Shadow blob rows (kind 20) are the raw 32-byte requests in queue order. They draw only while the
shadow settings' effective mode is Blob, and Render3D leaves them out otherwise. Native applies the
blob opacity, strength, height fade, radius and softness from the shadow settings and drops a blob
that fades out. Ground decal rows (kind 21) are 168 bytes in queue order with absolute centres and the
Render3D shape, blend and pattern values. Both streams need decal settings (kind 22), which carry
the quality, the fused-arithmetic policy and the inverse of the jittered raster view-projection before
clip correction. The producer inverts that matrix, because the inverse must match .NET bit for bit.
BlobShadows (15) needs at least one blob that still draws and GroundDecals (18) a nonempty stream.

Native subtracts the render origin from each centre, bounds the decal's footprint on screen and packs
one 192-byte instance per decal. A decal with a void fallback gets a second instance after every
surface instance, for the background pixels its plane covers. Consecutive decals with one blend
share a draw. Both passes run `decal.ground` over scene color with a read-only depth test at the far
plane. Greater selects geometry and equal selects background. The 512-byte frame image holds
a 96-byte block at offset 0 for blobs and at offset 256 for ground decals, and each pass binds
its own with a dynamic offset. One upload before the shadow passes writes the image and both
instance streams into a single vertex buffer, so nothing overwrites rows a recorded draw still reads.
A larger buffer replaces the live one only after a successful record.

Blobs draw directly after the opaque receivers and read only depth. With MSAA that pass
resolves depth first and preserves the multisampled source, because the depth and normal resolve
reads it again. Ground decals draw after that resolve and the background, and read depth and normals.
The scene color resolve follows them. Both passes bind the atmosphere uniform, sky view and sampler,
and the frame block turns fog on when atmosphere is active.

Water settings (kind 28) name the parts of the water system a frame uses and carry what its planes
share: the inverse of the jittered raster view-projection before clip correction, the unnormalized key
light direction, the reflected sky palette with up to eight discs and the ocean sampling frame. The
palette travels here because environment settings carry it only for a Sky background, and water
reflects it over any background. Look rows (kind 29) hold one distinct look each, with its overrides
applied, and the row index is the look number. Plane rows (kind 30) keep queue order and absolute
centres. Each names its look and, when it draws through the focused grid, a row of focus axes (kind 31)
with 97 line positions per axis relative to the render origin. A plane on the clipmap grid carries its
level count instead, and the settings carry the cell size, ring size and geomorph band all planes share.
The producer computes the axes, the level counts, the angles and the palette, because their powers,
logarithms, sines and cosines must match .NET bit for bit. Prepare refuses a plane that names a missing
row with `WATER_ROW`, more than eight reflected discs with `WATER_DISC_COUNT`, more than ten levels with
`WATER_LEVEL_COUNT`, and more planes than a 32-bit buffer size can name at their largest grid with
`BLOCK_COUNT`.

Water (19) needs at least one plane, and `WATER_PLANES` and `WATER_CLIPMAP` as its only parts. Every look
must use procedural waves, and a plane whose swell displaces it needs either focus axes or clipmap levels.
The FFT ocean, optical fields, bathymetry, column light, volume records, caustics and bounded surfaces each
refuse the frame as Water. Packing subtracts the render origin, skips each plane whose box, grown by the
reach of its swell, lies outside the unjittered frustum, and writes one 1280-byte slot per queued plane,
zero for a skipped one. A flat plane becomes a quad and a displaced one a 97 by 97 grid or the rings of a
clipmap. Quads and focused grids take compact slices of their own vertex buffers, while the slot keeps the
queue index.

A clipmap grid is a square of cells at level 0 and one ring for each further level, with twice the cell
size and a hole where the finer level lies. Each level centres on the eye, clamped into the plane and
snapped to a multiple of twice its cell in absolute space, so a moved render origin changes the vertex
bytes but no ring. Toward its outer edge a ring blends into the lattice of the next one and meets it there
without a gap. The snap indices, the plane, the render origin and the scene's cell size, ring size and blend
band decide the whole grid, so the water pass keeps the last grid of each queue index in a slice of its
clipmap buffers and builds it again only when one of them changed. A slice keeps its largest size, a culled
plane keeps its grid, and more planes or a larger grid replace the buffers and build every visible grid again.

The water pass runs after the ground decals and before the scene color resolve, so on a resolving
frame the opaque copy holds no water. `water.surface` blends over scene color with the depth test on
and depth writes off, and reads the resolved scene depth. `water.clipmap` does the same from a 28-byte
vertex, and each program is created for the first frame that draws a plane through it. Planes draw in
queue order through one set per program whose slot is a dynamic uniform. The sets take the frame, cascade
and atmosphere rows of the rigid set once every pass has published them, and bind black one-texel textures
for the parts that are off.
`scene_draw_count` rises by one when any plane is queued, as the managed renderer counts the pass, and
`recorded_draw_count` by one per plane the view reaches.

New clipmap buffers and the grids in them replace the kept ones only after a successful record. A refused
record forgets each kept slice it had already written, because the host can still submit its command list.
Recorded diagnostics 21 to 23 hold the number of grids a view with water built and their vertex and index
bytes. A view without water has none of the three.

Ambient occlusion settings (kind 23) carry the radius, the strength and the inverse of the jittered
projection with a flag that says whether one exists. The producer inverts that matrix for the same
reason as the decal one. AmbientOcclusion (11) needs a positive finite radius, a strength above zero and
at most one, HDR and one sample. Render3D leaves the block out of a frame the managed renderer would not
serve, and the temporal settings carry the same effective radius and strength, both zero without the block.

The opaque pass then adds an RGBA16F image of indirect diffuse light after its other color attachments
and clears it to zero. Blob shadows draw with `decal.ground` variant `ambient-blob`, which dims that
image by the blob's alpha and keeps its coverage. Directly after the blobs, `ao.horizon` writes the
occlusion into an R8 image at half size rounded up, and `ao.composite` subtracts the occluded light from
scene color and keeps its alpha. Without an inverse projection neither draw runs and the extra
attachment stays. Both images are pass images of the current targets and stay out of the target key,
so switching ambient occlusion on or off keeps scene color and the source of a crossfade.

Record creates the images, uniform, framebuffers, sets and pipelines before any pass prepares. Without motion
these include the pipelines of both skinning arms, queued skins or not, so a skin that walks in cannot end the
occlusion. If the GPU refuses one, the frame records the ordinary opaque output. Its reset reason, motion
upload, resolve uniform and recorded settings are the ones a frame without ambient occlusion has, because
history compares what was drawn. `KHAOZ_RENDER_DIAGNOSTIC_AMBIENT_OCCLUSION_FAILURE` returns that refusal.
Native tries again whenever a packet asks, so the caller decides how long to hold a refused request. A driver
that runs out of memory is such a refusal, host memory included. Only device loss and a failed allocation of the
library itself refuse the record.

Transition settings (kind 8) carry active state, style, cover, reset generation and RGBA.
An explicit Transition requirement needs active settings and a supported style. A rising
FrozenCrossfade copies mip zero of the previous resolved color into a single-mip texture
before the opaque clear. A changed reset generation starts a fresh capture. A new capture
requires that every packet prepared since the last successful record kept its target key. The key
holds the internal size, color format, sample count, mip allocation, bloom allocation and the
motion and lit visibility attachments selected by quality and feature declarations,
which are the inputs that make the managed renderer replace scene color. A packet that declares an
unported attachment still refuses at record, after its prepare has ended the source. Changing
sample count, mip allocation or an attachment replaces the source even at the same dimensions and
format. So does changing bloom, except on a resolving frame.
An existing snapshot needs every packet prepared since its capture to keep the internal size and
color format. Both rules follow the first packet prepared with a new `frame_index`, recorded or
not, because the managed renderer replaces its targets at the first sized preparation of a frame.
A later packet with the same `frame_index` is another view of that frame. Managed sizes it while
rendering, so its target change takes effect only when its record succeeds. Render3D prepares such
a packet in the call that records it, from the scene as it stands at the draw, and the staging
covers a record that is then refused. A prepare that fails
leaves the index unclaimed for its retry. The images follow successful records only, so a dropped
first packet ends the history and leaves every image in place. Without a valid snapshot the overlay uses
black at the requested cover. Positive cover draws an alpha-blended fullscreen pass after the
display lines. The prepared images include the selected 16-byte transition uniform, distortion
frame, instances and apply parameters. Only a successful record marks the source resolved, advances
the crossfade state and consumes the pending copy. A refused record releases the snapshot image it
created.

Bloom allocates two single-mip targets in the chain color format at ceil-half resolution.
The bright pass reads mip zero because only that level contains the current scene. It releases
the pair and dependent bindings when disabled. The Post block carries the bright-pass
settings, intensity, clamped radius and Gaussian taps. Render3D computes the taps with the managed
packer so the native blur uniforms preserve the runtime's float exponential results on every RID.
The optional Palette block (kind 14) carries up to 64 RGBA float rows at 16 bytes per row. The palette
shader applies dithering when requested. Explicit post requirements must match the active flags,
and grading requires HDR, a caller key and positive strength at most one. An empty palette is valid.
GPU recordings retain the internal resources they use until completion, including when a target
generation changes.

Before the opaque pass, native recording uploads the used cluster prefix and the complete light
records at offset zero. Set 0 bindings 1 and 2 feed the 48-byte records and the 16 × 9 × 24 grid.
Growth publishes the new light record buffer before material sets refresh. Headers follow Z, Y, X
order and hold the offset and count for indices in submission order. A cluster above 64 lights
stores header 255 and uses the full light list. Empty queues skip both uploads and disable the grid.

Point shadow atlases belong to the point pass. Call `khaoz_render_begin_point_shadows` before preparing
a frame to adopt the previous successful record's demand. Enabled boundaries preserve that demand
until the next record, including a record with zero demand. Disabling clears it immediately.
The first request lights without a map.
At the next boundary the base atlas reserves keyed static rows and a dynamic budget. Point shadow
rows are drawn after the directional pass and before cluster and light uploads. Static casters keep
cached base rows. Moving rigid casters use transient rows or the complete-base fallback. A dissolving rigid caster
draws with `shadow.point-dissolve` or `shadow.point-dissolve-inverted` into either atlas. Its signature word
holds the threshold in sixteen steps, rounded half to even, beside the complement, the interior flag and the
cast kind. A static row therefore keeps its image while a dissolve moves inside one step. The atlas
pair is installed through bindings 9 and 10 after its receiver sets are ready. A new base layout
also needs the face pipelines of every cast kind, rigid and skinned, their interior placeholder set, the uniform
buffer, the dynamic set and the first skin slot before it can replace the live layout.
If growth or a resolution-only change fails, the live layout or the initial white fallback stays bound.
The boundary returns the live and refused dimensions, the refusal cause and whether to log a newly
refused shape.
The pass reserves a full pair of face rows per base row before publication. If the first write
cannot allocate its usual smaller ring, it can still draw every scheduled row with that reserve.
When the base row count drops, a transient refusal leaves the smaller base bound with the white
transient default. If the smaller base cannot be built or bound, the pass tries to bind both defaults
before releasing the oversized pair. A different requested pair allows a retry.
If later work cannot grow the ring on an established layout, recording keeps
the cached base maps and publishes the refusal in
`KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_LAYOUT`. Its `log_refusal` flag is set in the first successful
record to report the new refusal, even when another pass refused the frame that first encountered it.

`khaoz_render_copy_packed_image` is a diagnostic on the creating thread. It copies one CPU image
from the last successful prepare. Pass a null destination and zero capacity to query its size.
An inactive image has size zero. A short destination returns the capacity refusal, the image
kind and required and supplied byte counts. The diagnostics layouts follow the shaders.
The model, instance and post images reuse capacity across frames. Both candidate GPU backends
use identity clip correction, with Vulkan's negative-height viewport matching Metal's clip Y.

`khaoz_render_copy_recorded_diagnostics` reads a kind from the last successful record on the
creating thread. A null destination and zero capacity query the size. A known kind with no payload
in that record has size zero. Before any successful record the call reports `FRAME_NOT_RECORDED`.
After recording it refuses unknown kinds, and a short destination reports the requested kind and
the required and supplied byte counts. The scene raster sample count is one little-endian
`uint32_t` from the target generation used by the last successful record. Point cluster diagnostics
report the submitted count, stored or accepted references, overflow count, projection and depth
range. The prepared point image kinds expose the record bytes and padded cluster prefix.
The recorded point shadow diagnostics expose the workload, face ring and receiver lanes, and those of the skins the
slots of the cascades and of the point rows. The synchronous
`khaoz_render_copy_point_shadow_atlas` diagnostic reads initialized texels from either atlas between frames.
For both the atlas and the recorded atmosphere LUTs, size queries and short-buffer checks use metadata,
including after device loss or teardown. Texel reads require a live device. A loss during readback returns
`DEVICE_UNAVAILABLE` with the renderer, device and requested atlas selector or LUT kind.

The internal graphics interface in `src/render/gfx` records through the public GPU ABI in-process.
Use the host's recording thread and keep its borrowed device, command and target tokens live
through their use. The renderer registry owns resources created for it and checks generation,
owner and kind on lookup. Retirement revokes the tokens immediately and retains the GPU resources
until their dedicated final-use fence signals. Prepare probes the fence without blocking. Destroy
drains submitted work before releasing remaining owned resources. Use checked reset at explicit
retirement boundaries. Move assignment also checks release before
transferring ownership and preserves both wrappers' tokens if release refuses. The noexcept
destructor makes a best-effort release.
Validation sinks must return before calling the render ABI. Nested GPU refusals retain their
operation, status and structured fields independently of the thread-local diagnostic.
Compute pipelines have their own handle type and their own pipeline, set and dispatch calls, so a
dispatch leaves the bound draw state alone. A pass can dispatch between its draws and keeps its
framebuffer, clears and scissor. The GPU library orders each dispatch against the draws, dispatches
and copies that read its buffers and images. A compute pipeline takes its set layouts from the
registered program's reflected bindings, as a graphics pipeline does, and refuses like one.

The renderer creation descriptor declares the GPU backend and the ordered color formats, optional
depth format and sample count of the host framebuffer. The blit and line pipelines use that output
description. Raw ABI callers supply a matching framebuffer token. The backend detects an output
mismatch at the first draw to the host target. The managed facade compares its framebuffer's output
description to the declaration before recording the frame.

During scene construction, Render3D registers typed program records that match the declared backend's
shader format. A format mismatch,
malformed record or duplicate key leaves the entire table unregistered. The renderer copies
the records by program id and variant and creates the shader objects on first lookup. Eager
registration attempts every record and reports a token, GPU creation refusal or host allocation
refusal for each row. A host allocation refusal leaves that program available for a later retry.
Shader entry points name the compiled payload's entry. Render3D passes `main` for Slang SPIR-V and
adds the binary32 float-controls declaration to precise stages. It keeps the compiled MSL entry
names and passes the stage precision options to Metal. The graphics pipeline cache holds one entry
per distinct request for the renderer's lifetime. A request identifies the program, variant, output
attachments, sample count, pipeline state, the uniforms with a dynamic offset and any shared set 0
layout. The reflection does not say which uniforms take an offset, so the pass names them by set and
binding in ascending order. A name that repeats, runs out of order or is not a uniform of the program
is refused before the program is created. Blit and display lines use the host output description
from the renderer descriptor. Each pipeline assembles the reflected sets in slot order, with an empty
layout for any intervening slot. Draws can bind several sets with their individual slot and dynamic
offset.

Viewport targets, framebuffer aliases and resource sets share a generation keyed by size, color and
depth formats, sample count, mip allocation and optional motion and lit visibility outputs. The bloom and
ambient occlusion images are released on their own, so switching either replaces no scene target. Each
record works on a copy of the target cache that shares every image, framebuffer
and set with the published cache. Creating, replacing or releasing an entry changes the copy alone,
and the recorder publishes it after every pass records. A refusal discards the copy, so the published
cache still records the earlier frame without another allocation and its resolved color still holds
that frame. Passes request framebuffers by attachment handles and sets by name, pipeline layout and
bindings. A pass can also declare named targets sized from the viewport. Asking for another
description replaces the target with the framebuffers and sets built over it.
A generation change replaces these resources, and GPU commands retain the previous resources through
submission completion. A pass can keep persistent textures, such as shadow atlases, in its own state.
Each pass declares which owned handles to abandon during registry shutdown, when the GPU registry
may already have shut down. Color and post pings are RGBA16Float in HDR and RGBA8 in LDR, normals RGBA8, raster
depth R32Float and depth D32FloatS8UInt. The opaque attachments use the frame's sample count, and the pings
and resolved images one sample.

The recorder visits frame begin, before opaque, opaque, after opaque, post chain, final blit,
after blit, display lines and after lines in that order. A pass defines its slot, activation condition,
target accesses, preparation and recording in its own type, then joins the pass list in
`frame_recording_passes.cpp`. Passes in the same slot follow registration order. A read requires an
earlier writer in the same frame. The recorder allocates the shared viewport textures, checks the
active pass sequence, and prepares pass resources before emitting commands. Pass diagnostics are
published after all active passes record successfully.

The directional shadow pass fits cascades from the unjittered render-space camera or the fixed
capture domain in packet block 11. Packet block 4 carries the shadow settings and the camera and
light inverses computed by the host's numerics runtime. The pass keeps its sampled R32Float atlas
across frames. A frame-begin layout request commits the atlas and replacement receiver sets
together, so a failed allocation leaves the previous profile and bindings usable. Raw callers
apply replacements through `khaoz_render_configure_shadow_layout` before preparing the frame.
Each cascade uses a column scissor and a 256-byte dynamic uniform slot. Working depth and stencil
are discarded after an atlas draw. The pass culls casters by cascade, including casters in front of the light near
plane, and reuses the previous atlas while the fitted matrices and caster signature match.
A rigid caster is opted out, solid, dissolving or dissolving with an inverted shadow. A dissolve threshold, a
complement or the row's interior flag makes it dissolving. The signature compares that kind with the uploaded
threshold, complement and flag, and a caster span ends where the kind changes. A solid mesh draws with
`shadow.cascade`, `shadow.cascade-dissolve` or `shadow.cascade-dissolve-inverted` and culls front faces. A mesh
that cuts out its shadow draws with `shadow.cascade-cutout`, or `shadow.cascade-cutout-inverted` when its shadow
is inverted, and culls nothing. The cutout programs evaluate the dissolve too. The dissolving programs read the
render origin and the noise scale from their cascade's uniform slot, so a wide cascade gets coarser noise. The
first span of a kind creates its pipeline while the frame is prepared, so a refusal there refuses the record and
leaves the atlas for the next frame. The native renderer refuses an interior cut, so the interior set of these
programs holds the same placeholder the rigid set binds.
The recorder publishes the reuse state after the entire recording succeeds, so a refused
recording leaves its depth work pending for the retry.
The rigid receiver consumes bindings 7 and 8 and the shadow tail of the model frame upload.
Recorded diagnostics expose the pass decision, per-cascade workload, the two shadow upload images and the texels of
the atlas, which are read back between frames.

Binding a framebuffer uses its full viewport. Scissor rectangles constrain draws within it.
The fence probe is nonblocking. An unsignaled result can mean a pending fence or a busy device gate.
A device drain waits on submitted work and returns the GPU ABI's completion result. A fence-specific
blocking wait requires GPU ABI support.
The explicit frame-boundary operation follows GPU ABI support, which covers Vulkan and, on Metal, a device
with a window surface.
RGBA readback takes the source description from the caller. Submit writes to the single-level,
single-sample RGBA8 or RGBA16F source before calling it between recordings. The helper copies to a staging
texture and returns packed top-left-origin rows.

The `assets` ABI area mirrors textures, materials, rigid and skinned meshes and grade looks into the renderer.
Render3D packs each active nonidentity grade into the 256 × 128 binary16 atlas when the look
changes and registers it under a facade key. The Post block carries only that key and live strength.
The key is a hash of the look's samples, so no prepared or recorded view changes the next key.
Looks with equal samples share the key and the atlas a successful record published.
The grade variant binds the resolved atlas when its program, pipeline and bindings are ready. The
[grade fallback](../KhaozEngine.Render3D/README.md#renderer-selection) writes zero grade strength.
The grade request and its failure are staged with the record. A successful record publishes them
and a refused record discards them. A failure stays latched while the same registered look is
requested, and a look registered again under that key is tried again.
The recorded grade failure diagnostic reports its native status and reason. The packed tone diagnostic keeps the strength
resolved at the last successful prepare, even after the look is unpublished. Unpublishing revokes the
key immediately, and the host retires the asset token after the last submission that could sample it.
The atlas diagnostic reads the GPU texture through a staging copy.

RGBA8 textures
accept either the full mip chain or level zero alone. A full chain with multiple levels is generated
on a setup list and drained before creation returns. Rigid meshes hold the 64-byte model vertex
stream, the 12-byte outline-normal stream, the original GPU index width and their material token.
Skinned meshes hold the 96-byte rest vertex stream, the original GPU index width, a bone count, a
rest-pose sphere and their material token. A view names a loaded skinned mesh as its source. It draws
that mesh's vertices, or displaced ones of its own, with its own indices, sphere and material. The host
grows a sphere in place when an attachment reaches past it. A vertex stream also stays in host memory at 96 bytes
a vertex until its mesh is released, because a scene can deform on the CPU in any frame. A view that draws its
source's vertices shares that copy.

The default `model.rigid` registration supplies the set 0 layout through its reflected bindings.
An incompatible binding kind refuses material creation with `KHAOZ_ASSETS_REASON_PROGRAM_LAYOUT`.
Each of the 23 bindings has one producer responsible for its resource or its P1 fallback. Each
material binds albedo, normal, roughness and emissive at 3, 4, 5 and 20, paired with samplers
6, 18, 19 and 21. The default maps are white, flat, zero and white. Binding 22 carries the finite
linear emissive RGB and a zero fourth lane. A zero factor reuses the shared zero buffer. One
texture token may occupy several slots. Each slot retains it until material release.
The rigid and directional cutout shaders use the supplied finite, nonnegative alpha cutoff.
Values above one discard even opaque texels. The directional shadow pass cuts out only a material
with an albedo map, so a material without one casts its full shadow. Each recording owns its directional cutout sets
until it returns or unwinds. Submitted GPU commands keep the resources they reference until
completion, so disabling shadows cannot pin the previous atlas draw's albedo textures.
The `RIGID_MATERIALS` packed image has one 24-byte row per mesh in first-seen order.
It contains the 16-byte material uniform, float alpha cutoff and a 32-bit mask of bindings
different from the shared set 0 defaults, with bit `n` for binding `n`. A stale key has a zero row.
Asset sampling and shared binding generations determine when material sets are replaced.
Producers publish changed set 0 bindings during preparation. The recorder refreshes material sets
after all active passes prepare and before any pass records. A set that orders these bindings
differently reads each shared one by its `model.rigid` slot. Its pass builds the set at that same
point, so a binding published anywhere in preparation reaches it in the same frame. The set is
replaced only when one of its bindings changed. The recorder also keeps the shared rows of its last
successful record. Once a resource of those rows is in no row any more, the next record drops every set
in its targets that names it, even when the pass that built the set draws nothing. So a replaced shadow
atlas or light buffer leaves with that record, and a refused record keeps it. The resources the rows
start with live as long as the renderer, and sets may go on naming them.
A material that a skinned mesh uses also holds set 1 of `model.skinned`, whose reflected bindings come
from that program's default registration. Its 13 bindings are bindings 3 to 10 and 18 to 22 of the
material's `model.rigid` set in ascending order. Both sets are replaced together, so a new sampler, a new shadow
atlas or a binding published late in preparation reaches skins in the same frame as rigid draws.
Viewport resizing preserves material sets. All real maps use the clamped anisotropic wrap sampler
where supported. Missing maps use the shared linear wrap sampler. An anisotropy change replaces the textured sets
and returns a token for their previous sets and sampler. The host releases that token after the
last submission that uses it completes.

Frame packets identify resources by caller keys that are independent of the selected renderer.
Mesh keys encode the scene slot and generation. Native mesh creation registers the key and
returns a separate token for asset ownership. A duplicate live key refuses creation. Skinned keys are
apart from rigid ones, because a scene numbers its skinned slots on their own. Unpublishing
a mesh makes its key stale for frame lookup and preserves its GPU resources for earlier submissions.
An unknown or stale key resolves to an absent mesh. The recorder skips its draw while preserving the packet row.

Texture, material and mesh tokens are scoped to their renderer and generation. The host proves
completion before release, then releases views before their source, meshes before their materials, and
materials before their textures. Destroying the renderer drains the device before freeing renderer resources. The 1x1
cascade placeholder applies before the directional pass publishes its atlas. With cascade strength
zero, the shader returns before sampling it.

## Audio and image domains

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

## Physics domain

The optional `physics` domain supplies the `world`, `shapes`, `dynamics` and `checkpoint` ABI areas.
It links Jolt 5.7.0 as a static CPU library with float simulation, SSE2 on x64, NEON on arm64 and
cross-platform determinism enabled. Profiling and debug rendering are disabled in the shipping
build. Physics entry points and workers use round-to-nearest and preserve subnormals.
The shared FP guard holds exceptions and restores the caller's environment before returning.
The ABI exposes only engine records and opaque tokens.
The dynamics and checkpoint CTest executables isolate their process-wide allocation replacements.
The `physics.ShapeStorage` CTest checks that removal releases owned mesh and compound storage.
It verifies that reinstall restores a single live owner.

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

`khaoz_physics_read` exposes the following evidence selectors. The existing body,
contact and leaf-bound selectors keep their layouts.

| Selector | Read key and buffer |
| --- | --- |
| `KHAOZ_RECORD_LEAF_EVIDENCE` (5) | Tick ID and a `khaoz_leaf_evidence` buffer. A pending tick is readable by its preparing thread. |
| `KHAOZ_RECORD_LIVE_LEAF_EVIDENCE` (6) | Live geometry generation and a `khaoz_leaf_evidence` buffer. |
| `KHAOZ_RECORD_REBASE_LEAF_EVIDENCE` (7) | Live geometry generation and a `khaoz_rebase_evidence` request containing the target origin and row buffer. Previews the translated rows without changing the world. |
| `KHAOZ_RECORD_LIVE_ORIGIN` (8) | Live geometry generation and a one-row `khaoz_vec3` buffer. |

`cap` counts output rows, including for a rebase preview. Selectors 6 and 8 require a live world between
prepared ticks. A `khaoz_leaf_evidence` row adds `authored_drift` in metres to `khaoz_leaf_bounds`.
The drift bounds the static leaf in the row's frame. Infinity means no finite bound can be published.

Static shapes cover boxes, spheres, capsules, base-aligned cylinders and hulls, one-sided triangle
meshes and flattened convex compounds. Installation copies represented geometry, including authored
leaf and feature identities. Cooking audits shape-local correspondences within 1 mm. Hull correspondence
bounds distance to the represented solid and includes leaf pose drift. Exact vertex matches add zero
error. Other witnesses bound roundoff from the operations used to measure distance. The primitive
installation audit also covers the body's world placement and refuses drift above 1 mm. Static installs
and ordered box adds validate publishable leaf bounds before assigning a body ID. Shape tokens and
live and retained leaf bounds describe the installed representation. Rays, capsule sweeps and static
penetration queries address a stable world generation. They filter by mobility, layer and excluded
static IDs before comparing distance or penetration depth. Ordinary capsule sweeps accept either
side of a mesh by default and report the contact normal toward the capsule. Explicit back-face
culling tests the authored front normal against the sweep direction. Equal results prefer stable logical body,
authored leaf and feature IDs, followed by witness and normal ordering.
The native world bounds pending individual insertions with incremental broadphase maintenance.
Maintenance runs during installation and checkpoint reconstruction and leaves the simulation clock
and published geometry untouched.
[The physics pipeline](../docs/PHYSICS-PIPELINE.md) describes upright capsule contact at box faces and
when tangential sweeps continue past an initial touch.
Positive-distance rays against box, stock hull and cylinder leaves select the entering face in leaf
coordinates. At incident faces tied within binary32 rounding, the most opposed outward normal wins.
Mesh rays check only the winning hit's shared edges against the leaf's current authored drift bound.
The measurement is transverse to the ray, so packing can shift the seam without moving the returned
point or distance. Near a shared edge, the incident triangle that most opposes the ray supplies both
the normal and authored feature ID. Mesh adjacency is prepared when the shape is cooked.

Positive-mass rigid bodies use convex collision shapes. Nonpositive mass selects a kinematic
body that moves by velocity and appears in nonstatic queries, including when its shape is a mesh.
Jolt receives finite placeholder mass and inertia to construct kinematics. They still respond
as infinite-mass bodies during simulation. Velocity changes wake dynamic bodies. Installation and
velocity writes preserve accepted vectors. Linear and angular magnitudes are capped at 2^63 in
metres and radians per second respectively so Jolt's squared lengths stay finite. Values above that
ceiling return `VelocityMagnitudeOutOfRange` through the managed refusal.

The world owns ball sockets, hinges, sliders, distance joints and welds. Ball sockets and welds
apply frequency and damping to their translation, and welds also apply both to their rotation.
Distance joints apply tuning at their limits. Explicit slider tuning springs transverse motion,
the add-time relative rotation and axial travel stops. Explicit unlimited-hinge tuning springs its
pin and alignment while leaving twist free for swing or drive. A range covering -pi to pi is
equivalent to an unlimited hinge. An effective angular stop returns `UnsupportedSpringTuning`
for explicit positive frequency or damping because SixDOF supports spring alignment and has
rigid angular stops. World-anchor bodies are invisible to queries.
Removing a body retires its attached constraints. Driven joints accept updated targets. Contacts use
constant pair friction and apply each moving body's restitution on impact.

Rebase takes a target origin between steps. It stages translated bounds and retained tick rows
before shifting solver bodies, sleep samples and world anchors. The bulk refit preserves activation,
velocities and body-local cached contacts. Retained body poses are reconstructed from the shifted
centre of mass and captured shape offset. Published witnesses and leaf bounds move to the new
frame with the same completed tick ID. Rebase commits the origin and geometry generations together.
A static mutation lease captured in the prior frame refuses further use. The managed adapter receives
the translated body and contact rows in its reusable pending buffers as part of the native transaction.
A warmed rebase allocates no managed memory.

`KhaozEngine.Physics.Jolt` is the opt-in managed adapter package. Its explicit factory checks the
runtime ABI and the world, shapes, dynamics and checkpoint exports, then probes all four evidence selectors on
the empty world. A failed selector probe reports `MissingEvidenceRecords` even with a matching ABI. A refusal
carries its reason, RID and ABI values. A Jolt read lease belongs to its acquiring
thread, admits concurrent readers and keeps the owner alive until it releases. A selected query view retains
the exact source world, copies the requested logical static exclusions and rejects mutations. Removing
an excluded static leaves a later replacement visible to the view.
The view sorts its copied exclusions once. The native filter searches that list directly and uses
per-thread sorting storage for unsorted C ABI input. Warm singleton rays and sweeps allocate no
native memory for exclusions.

Certified capsule sweeps, complete contacts, feature incidence, neighborhoods, footprints and static evidence
read represented leaves. The independent native manifest gives each leaf's feature and vertex-entry counts.
Before publication, the adapter verifies complete identity and placement against the installed source and checks
conservative outward bounds. The owner and exact selected view authenticate the read, including when another
world or view has the same generation. A lease acquired through a Jolt view authenticates that view for
proof queries. An owner-issued lease can authenticate its views. Contact samples retain the admitted snapshot
and selection that produced them. Certified sweeps, contacts, features, neighborhoods and footprints
borrow private scratch from the owning world for the duration of the query. Static evidence also stages
its complete payload in borrowed scratch before visiting any faces. Each reader thread retains
one workspace per nesting depth, up to four per query family. Deeper calls use temporary storage.
Nested and simultaneous calls have separate loans. When a sweep first needs general
geometry, its workspace provisions the topology and exact predicate buffers it uses. Footprint proposal
checks reuse a box topology in their workspace, updating the extents and vertices for each box. When the
source faces exceed the footprint workspace's member limit or have no cached world form, the proof
visits validated faces using one temporary polygon and retains storage only for admitted members.
Axis-aligned contact faces keep their exact plane coordinate when projecting a witness.
Mesh contacts retain the source topology decision for the life of the installed shape. Admitted meshes
update vertices and normals in place and recheck the placement when the mesh moves. Contact and feature
readers of the same placement share the validated capture. The stored coordinate limit applies to
every selected sweep leaf. The general query limits apply when the selection contains general-family
leaves. A selection of only identity boxes uses the identity-box query domain. The prepared bounds
index checks unproved registrations against the selection within a separate examination ceiling.
Its closed aperture prunes before leaf filtering. Node
visits and intersecting leaf callbacks are capped independently of the 4,096 selected candidates. Inventory
scans, including unbounded queries, refuse when they exceed their scan budget.
A prepared step or rebase stages the matching evidence before publishing the new generation. A live
generation mismatch makes represented evidence unavailable. Shape geometry records carry the
primitive installation audit or the hull and mesh shape-local audit. Leaf evidence records pair each
placement with its current-frame authored drift. The bound for a static hull or mesh includes
world-pose drift and can exceed 1 mm at a far installation origin. All static bounds account for
changes in represented translation from the original installation frame. Footprint reads materialize
support forms for selected placements on demand, so a warmed rebase can republish validated
bounds without rebuilding every static's support geometry.
The transient footprint read keeps its acquisition token alongside the public result. Continuity evidence
retains both so a later lease over the same generation cannot authenticate an earlier read.

Certified sweeps keep the 1 mm cap. Jolt footprint proposals include exact identity-box endpoint contact. Authored
addresses are available to internal grading queries through a parallel output, with a separate selected
capsule-feature address. Public records and locomotion continue to use represented feature identities.
[Evidence and certification](../docs/PHYSICS-PIPELINE.md#evidence-and-certification)

Jolt publishes the original authored triangle index for each retained mesh face. Exact zero-area faces and
same-winding duplicates are omitted before packing. Installation reports `MeshCookingTriangleLoss` if no
faces remain or a remaining face fails Jolt's degeneracy check before or after packing. The check uses the
binary32 edge cross product and rejects squared length at most 1e-12. Installation also refuses if packing
loses a face's identity or winding.

Raw queries operate at the scale of the decoded triangle. Let `N` be its edge cross product and
`h = |N| / longest edge` its smallest altitude.

- A ray with a positive range can miss the interior when Jolt's binary32 determinant, about
  `range * abs(dot(unit direction, N))`, falls below 1e-12. At normal incidence this is the range
  times the cross length. Shorter rays and grazing angles reduce it. An admitted face has `|N|`
  above 1e-6, so a ray clears the limit whenever its range times the cosine of its angle to `N`
  exceeds 1e-6. A zero-range ray is tested with a unit direction and reports only a hit at its start.
- A moving sphere can pass the plane and still get only an edge or vertex hit. Jolt skips the
  plane test for cross length below 1e-6 or normal sweep displacement at most 1e-6. On a skinny
  face its barycentric test can also reject the interior when the binary32 Gram determinant of its
  chosen edges is at most 1e-6 times their squared lengths multiplied together.
- Sphere overlaps, sphere contacts and casts starting within one radius of the plane use a
  closest-point test. Below squared cross length 1e-10 it searches the perimeter. Even above that
  threshold, binary32 region tests can classify an interior point on a skinny face as an edge or
  vertex. A radius small compared with `h` can reach the face while missing every edge. For a
  closest point restricted to the nearest perimeter, the geometric distance overestimate is at
  most the inradius, which is less than `h`. A perimeter contact can also change the normal.

Certified support footprints and capsule geometry proofs use the represented triangles directly and
do not depend on raw face-interior hits. Static ray evidence (`RaycastStaticEvidence`) runs the
ordinary ray query, so it and the descent column bindings built from it inherit the ray limit above.

The primitive installation audit uses the exact rotations of the normalized authored body and leaf
quaternions. It encloses displacement to both the published pose and Jolt's composed collision transform,
including the centre shift for base-authored cylinders. The bound covers the float residue against
ideal box face planes for every authored quarter turn.

### Checkpoint area

The checkpoint area captures a world between steps for restore by the exact same native build and
schema. It retains the logical topology, body and constraint order, material and drive settings, origin,
the completed tick and Jolt solver state. Schema 10 retains each authored installation position in local and
exact absolute coordinates. Restore recovers the installation frame from these inputs, recooks each
shape and stages its original pose. It checks the saved frame, represented centre and installation audit.
After Jolt restores the solver state, each live static must match its recertified rotation and saved
current pose and centre. A shared completed static must also match that final solver transform.
Each accepted rebase folds the previous shift into the completed solver centres in binary32 order.
The checkpoint keeps their common frame and at most one pending shift, including for removed statics.
A new completed tick clears the shift. Restore checks the resulting frame, centre and body pose before
publishing evidence. The managed adapter reads one `khaoz_vec3` through `KHAOZ_RECORD_LIVE_ORIGIN`
at the restored live generation and verifies the envelope origin against it.
Restore accepts only trusted snapshots the engine emitted. Keep restore outside untrusted network,
content and save ingestion. Build and schema checks establish compatibility, and the unkeyed checksum
detects corruption. The host establishes checkpoint provenance separately.
Restore reconstructs an independent world and rebinds captured tokens. It validates spring joint
limits and springs before creating each joint and checks the
restored motor modes before publishing the world. The native world checks each rebound body, shape,
logical ID and mobility together before the adapter admits its evidence. A bounded read by restored shape token returns the archived authored leaves, vertices and indices.
The adapter rebuilds its authored-address inventories and admits the restored evidence under the new
world's write interval before returning it. An excluded view still filters out its excluded shapes.

[PhysicsTrace](../tools/PhysicsTrace/) runs the portable little-endian ordered world recipe. It hashes
named scalar fields for body state, queries, contacts and retained solver values without hashing ABI
padding. A comparison reports the first different field and tick. The command stream is portable
between RIDs. Checkpoint bytes are local to the native build that wrote them. The
[trace tooling tests](../tools/PhysicsTrace.Tests/) run in tooling validation without a native library.

## World data domain

Select `worlddata` to build the `worldstore` ABI, the internal C++ block store and the `worldmath`, `terrain` and `tiles` ABIs.

The [tiles ABI](include/khaoz/khaoz_tiles.h) hashes counted bytes and exposes checked, owned refusal
details. A semantic refusal uses `KHAOZ_OK` with its presence flag set. Transport errors use the core
status codes. Detail reads report the required byte count without copying a prefix into a short buffer.
The caller releases the detail token after reading or discarding the refusal.
World math uses the vendored CORE-MATH routines to round single- and double-precision
exp, sin, cos, acos, pow and log2 to nearest. Callers use the default FP controls.
Math calls preserve those controls and may raise IEEE status flags. The managed
[WorldTrace test](../KhaozEngine.WorldData.Tests/MathTraceTests.cs) compares the
[committed math trace digest](../KhaozEngine.WorldData.Tests/Goldens/math.trace.sha256) on all four
shipping RIDs.

On each shipping RID, `worlddata.TilesTrace` and [TileTraceMatchesGolden](../KhaozEngine.WorldData.Tests/Tiles/TileTraceTests.cs)
replay the [same TileWorld commands](tests/fixtures/tiles/inventory.json). Both compare fields before
hashing the ordered result frames. Resident transitions share membership, live and indexed marker
positions and unloaded hashes. The managed runner also checks source ownership, dirty state, unload
refusals and migration callbacks. Native publication and admission contracts have a separate digest
because they have no managed file-format equivalent. The test gates validate the single `KETT`
record attached to each runner and the named companion results before printing the verified record.

The two little-endian streams start with `KETT`, the schema version, the 20 raw bytes of the
control commit and a common step count. A command carries a step, opcode and byte-counted payload.
Each result repeats the step and gives the field count. Each field has an id, type, presence flag,
byte length and value. Types and presence use one byte each. Other framing integers use four.
An absent field has no payload. Scalar text is strict UTF-8. Type `0x10` preserves literal UTF-16LE
code units without a BOM, including unpaired surrogates. Floating-point values preserve their bits
and the sign of zero. Only generated NaNs use a canonical representation in the digest.
The [digest list](tests/fixtures/tiles/tiles.sha256) covers each result frame, each family's frames
and the whole ordered sequence, excluding file headers. World data uses the scalar HACL* SHA-256
implementation. The [vendor pin](third_party/README.md) and [file checksums](third_party/hacl/files.sha256)
identify the source. The [worlddata notices](notices/worlddata.json) include the attribution and
both licence files.

The [format comparison](../KhaozEngine.WorldData.Tests/Tiles/TileFormatCorpus.cs) checks the original
format 1 reader and a trusted live publication against frozen control rows and a separately loaded
managed world. It removes the reader's input copy before reconstructing a streaming source. Forced
saves go to empty directories. Dirty-only saves start from separate copies so clean files and
markers in unloaded regions can survive. The [fixture inventory](tests/fixtures/tiles/inventory.json)
names the public inputs, migration callbacks, expected rows and save checks. Standalone prefab
files stay in the managed tests.

For a local corpus, the diagnostic `TilePrivateCorpusTests.CompareSuppliedCorpus` takes absolute
paths in `M5_TILE_CORPUS` and `M5_TILE_OUT`. Supply a readable tree containing at least one
`world.json` and its regions and catalogs, with no links. Use a new output path outside the input
tree. The diagnostic writes the compared trees and a `receipt.json` with relative paths, source
bytes, hashes, decoded rows, validation findings and identities. Keep that output with the input's
private evidence. The normal test runs exclude diagnostics.

The internal JSON reader checks syntax with a [shared token reader](src/worlddata/json/token_reader.cpp)
before yyjson builds the document. It follows System.Text.Json with comments skipped, trailing
commas allowed and a maximum depth of 64. Only whitespace can separate a property name from its
colon. A raw U+2028 or U+2029 in a single-line comment is invalid. Both are allowed in strings
and block comments. Nodes and their text views borrow the document during the read callback.
Number nodes preserve their original tokens. Within that callback, fast_float rounds complete
JSON numbers directly to the requested IEEE width on every RID, including signed zero,
subnormals and signed infinity. Malformed tokens and valid numeric prefixes followed by extra
input have distinct statuses and leave the destination unchanged. Object and array traversal
visit each member or element in source order.
Use the array visitor for a full pass because indexed access can walk from the first element.
Lookup chooses last-wins or duplicate refusal and uses either exact names or .NET ordinal
case-insensitive matching for ASCII keys.

The TileWorld manifest reader uses [ordinal casing from .NET 10 with invariant globalization](src/worlddata/tiles/ordinal_fold_table.inc)
so every native build compares Unicode member names the same way. Original roots reject duplicate
keys, including unknown extensions. Migrated roots bind in source order. The managed loader uses
the host's ICU data when ICU is enabled. It can treat a case pair newer than that data as distinct
even when the native reader reports a duplicate. For example, ICU 74 treats U+1C89 and U+1C8A as
distinct. A newer ICU can also recognize a pair missing from .NET's bundled data.

The [generator](scripts/generate-ordinal-fold.cs) records the runtime version and keeps only mappings
accepted by `StringComparer.OrdinalIgnoreCase`. The WorldData test compares the compiled fold against
that comparer for every Unicode scalar in a child process with invariant globalization enabled.

The token reader marks unpaired surrogate escapes and ill-formed UTF-8 in strings and property
names. When a document has marks, the [JSON reader](src/worlddata/json/json_reader.cpp) gives
yyjson a same-length copy with only the marked spans blanked. In-situ parsing preserves each
string's byte position, so a checked read can identify a mark even when another string has the
same spelling. This keeps syntax checks independent of when a managed loader decodes text.

- Manifest and world metadata reads materialize root names during the format version lookup.
  A duplicate or an invalid name fails there in source order. After version admission,
  `JsonSerializer.ReadFromNode` writes the whole document before DTO binding. Any remaining
  invalid text fails then, including text in unknown members.
- Catalog schema evaluation reads property names on objects it checks and decodes strings for
  length, pattern and enum constraints. A type check alone leaves the text unread. Unknown
  properties produce `additionalProperties` findings without decoding their values. A string
  can therefore pass the schema and fail later during typed deserialization. The
  [catalog reader](src/worlddata/tiles/catalog.cpp) binds members in source order. A later
  duplicate can replace an earlier value or fail conversion, even though the schema pointer
  checked only the first exact spelling.
- Regions arrive as bytes. The serializer skips unmapped values, including nested names.
  An unmatched name with ill-formed raw UTF-8 can pass lookup. An unpaired surrogate escape
  in a name fails during unescaping at the object's path. Either fault in a mapped string
  fails at the member's path. On a syntax or binding failure, a [forward scan](src/worlddata/tiles/region_scan.cpp)
  uses the same token reader to recover the first failure in serializer order without building a region.

Manifest and catalog syntax failures carry the source and nullable path from the managed
document parse. A Unicode decoding failure during root lookup, node serialization or catalog
schema evaluation escapes the managed loader as `InvalidOperationException` without a JSON path.
The native readers preserve that distinction.

The internal catalog reader validates materials and archetypes before resolving steep
companions within that source. Steep checks run in material ID order, then relief checks run
in the same order. A failed merge leaves the previous catalog intact. Material IDs are
unsigned 16-bit keys and archetype IDs use ordinal comparison. The row codec keeps authored
order, lookup keys, editable IDs and file or label provenance separately. Decoded effective
rows cannot be passed off as validated file inputs.

The internal [live decoder](src/worlddata/tiles/live_input.cpp) accepts detached rows from
[TileLiveImage](../KhaozEngine.TileWorld/TileLiveImage.cs). Only tests request this projection.
It preserves resident order, catalog provenance, editable IDs, raw float bits and untrimmed
layers. A sparse request can sample the same coordinate repeatedly. Capture emits one row
per coordinate in first-seen order, including missing residents.
A scoped row covers only its selected planes, layers and lists. An omitted layer has
no field, a covered null layer has an absent field and an authored empty array has a present
field with zero bytes. An absent resident has a key without a body. Metadata and catalog
actions distinguish omitted, cleared and replaced values.

Canonical bytes belong to the same captured body as the raw rows. The managed writer runs
only on a detached complete copy with no null object or marker slots. The native decoder
owns the supplied bytes and rejects a canonical payload on an incomplete body. An omitted
list therefore cannot become an empty list for identity. Matching uses the frozen raw values
because trimming, sorting and masking turns can hide changes that affect a read.

Only comparison tests use the original TileWorld reader. The managed caller decodes the
manifest with `File.ReadAllText` and runs migrations before `khaoz_tiles_read_manifest`
publishes a fresh document without a catalog. The input tag distinguishes original text
from a serialized migration result. `khaoz_tiles_read_original_region` takes the requested
key, source path and raw bytes. It resolves the key, nullable hash and plane count from that
document and checks the raw SHA-256 before parsing. A mismatch preserves the expected
spelling. Loading every region does not open the catalogs.

Catalog loading is a separate request. `khaoz_tiles_begin_catalog` declares the source count
and publishes a building selection with binding zero. `khaoz_tiles_load_catalog_source` takes
exactly the next zero-based ordinal. The managed caller reads each file with `File.ReadAllText`
and sends UTF-8 of the decoded text, preserving BOM detection and replacement characters.
It waits for validation and merge before opening the next file. The single writer consumes
permission to append or finish on the live document token before attempting an append.
Only a successful append restores it. Any append failure, including overlapping storage or an
allocation failure, requires a new begin. Invalidation needs no allocation or publication
and leaves leased versions unchanged. A premature finish leaves the prefix incomplete.
Only `khaoz_tiles_finish_catalog` at the declared count publishes a complete selection and
fresh binding, even for zero files.
A live patch cannot take over a building selection.

`khaoz_tiles_copy_catalog` checks lineage and binding on the supplied lease. A retained
prefix stays ineligible for catalog products and identity after completion. The material
buffer starts with the total field count and the archetype buffer starts at field 29.
Concatenate them in that order to decode one [catalog frame](src/worlddata/tiles/catalog_rows.cpp).
Both capacities must suffice before either buffer is written. Schema refusal fields and
findings are length-prefixed rows. Each location uses field 171. A finding carries its
location, keyword and nullable property name in fields 173 to 175.

The comparison reader stages each request in a private document. It replays the prepared
manifest and the original resident bytes in publication order, so it never rereads a
previous file or reruns a migration. Only after all requested bodies have been copied
successfully does it adopt the document, lease and detached regions together. A failed
readback or a missing file discards the entire attempt. The next load starts from the
last adopted inputs and reuses the existing managed region objects. It replays an accepted
catalog from retained source text and provenance after the resident bytes, preserving
region revisions. A replacement request adopts the new selection only after readback.
The reader can reconstruct a streaming source and catalog from one lease without file IO.
The caller supplies the directory for subsequent explicit loads and saves.

`khaoz_tiles_copy_manifest` returns the [manifest rows](src/worlddata/tiles/manifest_rows.cpp)
and one loaded flag per known entry in manifest order. `khaoz_tiles_read_region` requires a
complete body. Its [region rows](src/worlddata/tiles/region_rows.cpp) and counts identify
the same immutable body revision, which can predate the document generation. A verified
source digest describes the raw file independently of canonical validity. Both operations
return the document lineage. Probe with zero capacities, then fill all disjoint spans on
the same lease. A short span reports every required size and leaves all destinations untouched.

The comparison reader attaches canonical region bytes before adopting a staged document.
It writes a complete detached copy with the managed region writer. Under the document's
single-writer contract, `khaoz_tiles_set_canonical` checks the producing lease, lineage,
coordinate, immutable body and block revision. It decodes the bytes and compares them
with the trimmed and stably sorted original, including tags and list slots. Only then
does it publish the SHA-256 digest against that revision. Edits to other blocks leave
the pair valid. A live patch supplies its own detached write alongside the captured
rows, including values that an original file could not load.

`khaoz_tiles_read_identity` computes scheme 2 on a single lease. World identity needs
complete world coverage and each resident's canonical digest. Each unloaded entry
takes its original UTF-16 hash and the invariant lowercase spelling from the same
managed capture. The reader checks the keys, presence and raw code units against the
lease. A null hash reports the region before hashing. Catalog identity needs the
exact completed selection and an empty hash span. Combined identity checks both
requirements. The scheme spells nonfinite numbers independently of the JSON writer.

Every tiles export checks each output against the other outputs and all input storage
before writing. This includes descriptors, read contexts, arrays and nested spans such as
file names, source bytes, patch rows, canonical bytes and hash text. Destination buffers
must also be disjoint from one another. An overlap returns `KHAOZ_ERROR_INVALID_ARGUMENT`
and leaves the shared storage untouched. Disjoint valid output records are still cleared,
including counts, digests and refusals.

Input failures without a world reason use `khaoz_tiles_input_failure` in the input contract
family. An inner cause is one length-prefixed row containing a byte for JSON (1), foliage (2),
clearance (3), null argument (4) or format (5), followed by a little-endian u32 world reason
for foliage and clearance or zero otherwise. The enclosing detail owns the identifiers.

`khaoz_tiles_apply_patch` accepts trusted live rows, the intended document token and its
expected base generation. Region ordinals count resident upserts in enumeration order.
The live header lists hashes only for unloaded regions and carries a copy of the
streaming source's marker index. Reloading a region requires a resident upsert
and an explicit removal of its source hash in the same patch. A source-only deletion
needs a header that omits the key and cannot leave a resident at that coordinate.
Conflicting membership evidence returns an admission refusal with
`KHAOZ_TILES_INCOMPLETE_SCOPE` and the region coordinate. The previous version stays current.
Original file loads retain their own verification hashes independently of this live index.

Each key has one net cause. A manifest identity edit such as a rename takes precedence
over a simultaneous residency change on the manifest. The resident and source keys keep
their own causes. An unchanged comparison retains the generation.
A patch that covers all residents carries the cause of the resident order block in
`has_order_cause` and `order_cause`, because an order can change through loads and unloads
published by earlier scoped patches and only the journal knows that history. Native publishes
a changed order with that cause. A row with an edit cause that adds or removes a resident in
the same patch makes it an edit. So does a change in the relative order of residents listed
both before and after the patch, whatever the descriptor says, because no load or unload can
reorder the residents that stay. A resident that only enters or leaves shifts the others and
keeps the descriptor cause. A removal that an earlier scoped patch already published is no
longer a membership change, so the order takes the descriptor cause there too.
The first patch that covers all residents creates the order block. The journal sends an edit
when no residency transition explains its members, as for a document without residents,
because that block comes from document creation and not from a load. A missing cause with all
residents, a cause without them, an unknown value or a nonzero reserved byte returns
`KHAOZ_ERROR_INVALID_ARGUMENT` before anything is staged.
The managed comparison journal freezes the coordinate and serial of each included
transition. A scoped patch stages the selected keys with their net actions and causes
even when it cannot establish global resident order. A load that needs a source hash
removed requires the header in the same capture. Without it the writer refuses
`KHAOZ_TILES_INCOMPLETE_SCOPE` with the region coordinate before publication.
The managed writer sends each row with the action and cause its batch names and never
supplies one. It sends a row for every unloaded hash the header lists, because a listed hash
without a row is published as an edit. A staged row or listed hash the batch leaves unnamed,
or a resident row whose projection keeps instead of upserting, gets the same refusal and
coordinate, and the generation stays where it was. An acknowledged entry that keeps both
actions, or any action that clears a resident the image still holds, is an invalid entry and
fails with an argument error instead.
The journal and the adopted image share one immutable comparison index.
[Managed comparison reads](../KhaozEngine.TileWorld/README.md#managed-comparison-reads)
retain the committed version through lease capture and repair.
Adoption installs that image's index and acknowledges only the pairs returned by its commit.
The journal prepares both before the pending commit is cleared, so a failure during adoption
leaves the commit pending and the next request finishes it.
Newer changes keep their own causes. A patch that fails before its commit, whether in
writer validation, as a native refusal or as a failed call, leaves the adopted index in
place. Its retry combines the outstanding entries with later changes before selecting a
new batch.
The native writer stages the complete patch before creating drafts and publishes data,
canonical overrides and read coverage in one worldstore version. Complete canonical
content is bound to its resident block revision. A partial replacement drops that override.

`khaoz_tiles_check_admission` checks a single lease against the original document token
and the operation's dependencies. A scoped refresh withdraws global access even if
the selected raw bytes match. An unexamined region cannot establish absence. An
uncovered field returns an admission refusal with the field identifier in its owned
detail. Document-only operations ignore the catalog binding. A catalog read requires
a complete selection and its exact binding. The writer keeps a binding only when the
catalog reference and all projected rows match. Replacing the selection allocates a
new binding even for equal rows. Clearing it returns binding zero. A retained lease
keeps its own coverage and selection after the document is destroyed.

Each document read and write callback runs with round-to-nearest and subnormals enabled.
The numeric helpers require the active FP scope. The reader passes it to the callback
with the root node, and the writer passes it to number formatting. The boundary restores
the caller's floating-point controls and status flags after the callback.

The canonical writer matches MapDoc and TileWorld token text. The compact and two-space
indented modes share .NET shortest round-trip numbers and default JavaScript string escaping.
Indented output defaults to LF on every host. The caller supplies key spelling and order
and chooses which properties to emit.

A document has one writer. Its first draft of a key copies the published block, and
subsequent drafts before publication use the same copy. A draft after a pending removal
starts with a default block. A draft reference is valid until the key is removed, the writer discards its drafts,
or the next publication succeeds. When edits and residency changes touch the same key
before a publication, the edit cause wins.

Publication assigns a new generation and shares unchanged blocks with older versions.
Readers acquire immutable versions using leases, including across document destruction.
Acquiring a lease and swapping the current version share a mutex. Building a version
and releasing retired blocks take place outside that mutex. The internal
`khaoz/worlddata/read.hpp` interface exposes the leased snapshot, changes and product
stamps to native consumers.

Change sets report net changes in block key order. Each row carries the kind in the
requested direction and the generation and cause of the latest change to that key.
An absent block keeps its last removal generation in the version. Product generations
take the maximum last-change generation of the declared input keys, counting zero for
a key that has never appeared. This invalidates products when an input disappears,
including when it was older than the other inputs. Reuse requires matching dependency keys
and their change stamp. For each product key and type, the cache retains the result used by the
latest requested snapshot within the document, even when that snapshot reuses an older product.
A matching historical product stays reusable while a caller holds it and can be rebuilt on the
next request after release.
Builders and dependency scans run outside the cache lock. Concurrent misses can each build,
and publication reuses an existing matching product if another caller publishes first. A failed
build leaves no new history. Builders borrow the snapshot and can return products that outlive it.

Create a document with a sized descriptor carrying the library ABI version.
`khaoz_worldstore_lease_current` returns a lease token and its generation.
`khaoz_worldstore_read_changes` takes two live leases from the same document.
On a short read, the required count is reported in rows and the destination is left
untouched. Release each lease with `khaoz_worldstore_release_lease`.

Terrain uses an ordinary worldstore document. Area 1 holds the config at kind 0,
sculpt cell size at kind 1 when tiles exist, and individual Z-major delta tiles at
kind 2, keyed by tile X and Z. Every terrain block uses index 0. Config and sculpt patches
copy their inputs. A patch applies removals before upserts and publishes once. Unchanged
tiles retain their generation, and sculpt metadata changes only when the layer becomes empty or
nonempty, or when the cell size changes. A failed publication discards its drafts.

A field sample holds one version for all requested channels and normal taps. Base height
combines biome shape and noise. The composited height adds features in authored order,
then the bilinearly interpolated sculpt delta. A caller may request both height fields together.
Empty biome spans use a meadow band, and an unset config uses the terrain defaults. The normal
step is 1 m for analytic terrain or the cell size when tiles are present. Terrain arithmetic runs at round-to-nearest with subnormals enabled and restores
the caller's FP controls and status flags.

`khaoz_terrain_sample_field_lease`, `khaoz_terrain_ground_lease` and
`khaoz_terrain_raycast_lease` use a retained worldstore lease. They sample the retained
version after later document edits or document destruction, until that lease is released.

The public C# `TerrainField` owns the document and the current publication's lease through
safe handles. Readers retain the lease that matches their routing and sculpt. The field syncs
changed config inputs and publishes removals with changed sculpt tiles in one patch. Mixed
feature lists apply built-in feature calls and managed callbacks over the retained base height,
then add the captured sculpt. Ground-cover callbacks and draw matrices also stay managed.

`worlddata.TerrainTrace` and the managed [terrain trace](../KhaozEngine.WorldData.Tests/TerrainTraceTests.cs)
read the same little-endian recipe. They compare named scalar rows against the
[PortableMath oracle golden](tests/fixtures/terrain/terrain.expected) and check its SHA-256 digest
on all four shipping RIDs. The digest canonicalizes NaNs and excludes managed draw matrices.

Native render jobs can read a chunk through
[`khaoz/worlddata/terrain_read.hpp`](src/worlddata/include/khaoz/worlddata/terrain_read.hpp).
A cache accepts one document lineage and one origin-cell scale in metres. The request
identifies a chunk by its integer X/Z origin cell and the number of intervals per axis.
The product owns `(resolution + 1)²` samples in Z-major order, with separate spans for
height, +Y-up normal, and biome shares with the dominant biome. Mesh X/Z coordinates
are local to the chunk, at `float(i) / resolution * scale`. Heights are in metres
relative to zero. Field lookups add each local offset to the float32 origin, matching
the managed chunk builder. `sample_position` returns a sample's world X and Z through the
same function the reader samples with, so mesh positions match sampled heights bit for bit.
It is compiled with the worlddata domain's floating-point flags rather than the caller's.

Before dispatch, the renderer acquires a lease through `TerrainNativeView.TryAcquireRendererLease`.
Acquisition synchronizes live config edits and borrows the version from the same managed publication as
the eligibility decision. On `CustomFeatures` or `MalformedSculpt`, keep the field on the managed
renderer. Native workers run without managed callbacks. While the managed borrow is alive, resolve the
token with `acquire_leased_version` and move the returned owner into a `version_lease` for queued work and
related reads.

A chunk read takes a configured snapshot. The config records whether its publication requires managed
sampling. This also protects callers that supply a bare token. Ineligible snapshots return
`RequiresManagedSampling` with the request and produce no grid, even when the cache holds an eligible
grid for the same chunk. Existing leases retain their own eligibility across edits and sculpt repair.
The product generation includes config,
sculpt metadata, and every tile used by the grid and its four normal taps, including
absent tiles. Warm reads borrow the dependency list for the sculpt cell size and allocate
nothing. Calls for the same chunk and snapshot generation share one in-flight read. They
receive the same grid or failure status, and a later call can retry a failure. A same-thread
read for an active chunk and snapshot returns `ReentrantRead` with the request before taking a
cache lock. Chunk builds call no user code, so that refusal is a guard rather than a supported
path. Calling either cache from a replacement allocation function or a new-handler is
unsupported and can deadlock, because publication allocates while it holds the product lock.
Calls for different keys or snapshot generations can build independently.

The product cache keeps the newest snapshot's grid strong and keeps older grids while readers
hold them. An older snapshot may rebuild after its last reader releases the grid. Unchanged
inputs produce identical sample bits. Retiring a key drops the cache's retention. Reads
already in flight can finish for their callers, and held grids stay valid.

`khaoz_terrain_ground` selects height, normal and walkability independently on one
version. Walkability compares the correctly rounded angle from +Y against an inclusive
radian limit. Unrequested fields are zero.

`khaoz_terrain_raycast` marches in parameter units with the supplied direction and
uses one version for every height sample. An origin at or below ground hits at the
origin. The final step clamps to the distance limit, and a crossing returns the
surface height after the requested bisections. Zero bisections report the coarse
crossing. A miss writes a zero record. A negative distance still checks the origin
and skips the march. A NaN distance, a nonpositive or NaN step, or a negative
bisection count returns `KHAOZ_ERROR_INVALID_ARGUMENT`.

Scatter checks unjittered cell centres against half-open bounds in Z then X order.
It rejects cell sizes at or below zero. With NaN or positive infinity, a NaN
centre can pass the bound comparisons even in a zero-width window, matching
managed scatter.
The first matching biome and override supply the density and kind mix. Exclusions
apply at the jittered point. Companions visit hosts in the supplied order and
hash their centimetre-rounded coordinates. Callers assign ID indices by ordinal
string equality. Each placement's variant is the index within the selected kind
mix. Keep the same live worldstore lease and settings for sizing and fill. A
short buffer returns the required placement count without writing any rows.
An empty result succeeds with a zero capacity.

Ground-cover candidate creation reads both jitter channels. Channel numbers 0
through 6 represent jitter X, jitter Z, density, model, scale, yaw and rank.
The decision kernel takes a sampled surface and model weights in pick order,
with a precomputed total. It copies the weights on acceptance before selecting
a model. If that allocation fails it returns `KHAOZ_ERROR_OUT_OF_MEMORY` and
leaves the decision untouched. Its evaluated-channel mask records the reads made
during that call, excluding the earlier jitter reads. Outside-surface and
zero-density decisions read no channels. Density rejection reads density only.
Acceptance reads all five remaining channels and returns the normalized normal,
root position, model index, scale, yaw and rank. The caller clips to its area,
samples the surface, notifies observers and builds instance matrices.

## Managed loader

`NativeLibraryGate` probes the app-local `runtimes/<rid>/native` asset first. On glibc Linux it
also probes the portable RID for the process architecture, so a distro-specific .NET RID can use
the shipped binaries. On supported hosts it falls back to a safe assembly-directory search for a
flattened asset. It checks the core exports and compares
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
Physics test projects require the host library with the `physics` domain. Test projects whose
restored references reach Terrain, TileWorld or MapDoc also require `worlddata`. The build checks
the actual exports before compiling, and a no-build run checks the copies in the test output. The Audio,
BugReports.Client, Native, Physics.Jolt, Render and WorldData test projects copy
test-only fixtures. Set `KhaozNativeFixturePath` to the native build directory when
`KhaozNativeLibPath` points to a separate verified stage. Physics lanes set `KhaozNativeLibraryOnly=true`
to copy the shipping library alone and leave fixture-dependent native tests in the native RID suites.
The Render platform replays run on the child process's main thread. They load the test fixture
built with the shipping platform objects and SDL event injectors. The offscreen presentation
refusal also runs against the staged shipping library. The startup refusals run with no library or against
`khaoz_native_stale_abi_fixture`, `khaoz_native_missing_export_fixture`, `khaoz_native_diagnostics_fixture`,
which has only the core exports, and `khaoz_native_platform_partial_fixture`, which is the platform fixture
without its metrics export. Their provider failure control runs against `khaoz_native_platform_fixture`. The
capture replay uses SDL's headless dummy driver, which supports relative mouse mode.

List a test project in [managed-tests.txt](ci/managed-tests.txt) using one repository-relative
project path per line. Each RID's native build runs the listed projects against its staged shipping
library. On Linux and Windows a path followed by `physics` runs in the `native-physics` job instead,
against the uploaded stage. Use the label for long physics suites, because every job that needs the
stage waits for the native build. Leave it off a suite that needs test-only fixtures, which the stage
omits, or references Render3D, whose shaders the second job would compile again.
Both jobs set `KE_NATIVE_TESTS=1` and use the filter
`(Category=Native|Category=NativePhysics)&VulkanFixture!=Required&GpuCandidate!=Required`.
The staged Jolt canary must pass. The Linux Vulkan candidate
gate runs cases marked `VulkanFixture=Required` with its dedicated loader fixture. The Linux Vulkan
candidate step and the macOS `Test: native Metal renderer programs` step require a passing real-bundle
renderer warm-up. The build job requires the WorldData test project
when the fixture build includes `worlddata`. Each listed project must produce a passing, nonempty result
with no skips. Suites with required witnesses check their names in the TRX so a passing unrelated
case cannot hide an omitted witness.

Product CI stages verified host parts before building selected physics or world-data tests.
Release CI uses verified Product CI artifacts for packaging. Standalone GPU, foliage, terrain and
tooling test jobs can qualify an in-job host library when a retained stage is unavailable.
Evidence runs that identify a specific GPU producer use its verified artifact.
On pull requests targeting main, GPU, terrain and navigation use their RID part from the
Product CI run or an attested retained part resolved by Scope. They keep their normal filters. A narrow CI filter uses the `NativePhysicsStageCanary` trait to
require one successful Jolt test before applying its regular filter. The PR receipt binds the
producer run, attempt, job and upload digest to the RID, ABI, digest and path of the native image
loaded in that canary's test host.

For a local Release test build, `scripts/build-release-tests.sh` uses a supplied
`KhaozNativeLibPath` first. Otherwise it resolves an explicit `KHAOZ_NATIVE_STAGE`, a verified
cache entry, or a matching hosted RID part. With CMake, Ninja and a C++ compiler available, it
can qualify a host library on a hosted miss. The physics-only and physics-plus-worlddata
qualifiers have separate cache receipts. The wrapper stops if it cannot provide the required
stage for a physics or world-data suite. Shared physics fixtures always construct a Jolt world.
Missing or incompatible native physics fails through the typed loader refusal.

## Verified staging and packaging

Each build stages its shipping library at `lib/<rid>/<library>` and the debug info at
`symbols/<rid>/`. Linux uses a separate `.debug` file with a GNU debuglink in the shared library,
macOS uses a `.dSYM` bundle and Windows uses a `.pdb`. Loader fixtures stay in the build tree.
Staging audits the stripped binary for exact exports, architecture and platform import closure.
Physics staging checks the private symbol table before stripping. Windows checks the linked Jolt
archive because PE images lack private symbols. Product CI also checks the qualified compiler flags
for disabled profiling, external profiling and debug rendering.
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
Pack verifies all tracked native inputs against the committed blobs and refuses untracked files
outside known build output directories. The managed output directories are `bin/` and `obj/`
beside each C# project in the committed `native/` tree. Pack uses that tree as its reuse key, so
managed-only changes outside `native/` can reuse the complete stage.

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
Keep symbols in the stage artifact. Pack verification uses an isolated feed outside the checkout.
Product CI packs the physics seam and Jolt adapter alongside the native package for
package-consumer smokes. The JIT and NativeAOT smokes and the source physics AOT probe all use Jolt.
The ordered physics recipe restores at tick 32 on each packaged RID. The gate compares the per-tick
digest receipts.
The off-by-default `physics-determinism-trials` manual input runs six replays per RID on the same
package, with two uninterrupted runs and one restore in each worker mode.

Cumulative distribution packs use the same complete four-RID stage. Set `KHAOZ_NATIVE_STAGE`
to select an explicit stage. Otherwise `scripts/pack-local-feed.sh` looks under
`${XDG_CACHE_HOME:-$HOME/.cache}/khaozengine/native-stage/<native-inputs-id>/` and populates
a cache miss from matching artifacts on a successful Product CI run.
A pull request run counts only
when its head repository is this repository, because a fork's pull request runs the fork's workflow
and its logged checkout and uploads cannot be trusted. If the stage is unavailable,
dispatch `product-ci.yml` on the ref to regenerate the artifacts. The release workflow resolves and
validates the stage before packing. A host-only stage supports development builds and tests.

Product CI selects the native jobs through the native compile scope rows. Each of the four RID
jobs builds once, runs CTest and runs registered managed tests against the staged shipping library.
CTest JUnit results must include each required case, with no skipped or failed results.
Register filtered wrappers through `khaoz_add_doctest` with `nonempty` or an exact case count.
Each selected optional domain declares its required CTest results in `ci/required-ctest/<domain>.txt`.
The platform window lease rows need `gpu` and `platform` together, because the lease builds only when both
domains are selected.
The required GPU roster is independent of CTest registration. Both ABI and driver groups
must contain cases, and their filters are case-sensitive. Driver-free jobs require the `gpu.Abi.` cases,
and the staged Vulkan job requires the `gpu.Device.` and `gpu.Wait.` cases. The macOS native suite also
requires every case in `gpu-metal.txt`, and with a window server the Cocoa cases named in
`check-required-tests.py`. A tooling test fails when CMake registers a GPU case that these lists lack.
When `render` is selected, driver-free jobs require every `render.Abi.` and `render.Cpu.` case in
`render.txt`, and the staged and sanitized Vulkan driver jobs require every `render.Device.` case. A
tooling test fails when CMake registers a render case that the list lacks. The managed GPU candidate job
also requires the Render3D packet digest round trip against the staged native library with the regular
Vulkan loader. The macOS native suite also requires `render.Metal.Assets` and `render.Metal.Gfx`, which
run the assets and graphics fixtures on Metal. Both treat API validation errors as fatal through
teardown, and `render.Metal.Gfx` also fails when its device has no validation layer.
The jobs build every optional domain in `areas.txt` in sorted order and validate the package
against that same domain set.
`Package: native` assembles and validates the four parts, checks the nupkg against its inventory
and reports the package and installed runtime sizes. Its receipt records the archive SHA-256
and source identity. The smoke jobs match the receipt against the downloaded bytes and their
checkout before restoring the exact version. The smoke runner requires an empty NuGet cache,
uses its own configuration and clears inherited native search overrides. The four supported
RID jobs require the expected RID, ABI and packaged binary and notice digests in both JIT and
NativeAOT. The headless Linux JIT smoke checks the loader cache and system library directories for
X11, Wayland, xkbcommon, ALSA, PulseAudio, PipeWire and Vulkan immediately before the probe. The
scan skips directories the loader's user cannot search and fails if a searchable directory cannot be
enumerated. Core queries exercise library loading without initializing any domain. The macOS smoke uses
a macOS 15 arm64 runner and also checks the portable publish layout. The Linux musl smoke requires
the typed unsupported RID refusal.
`Test: native-lint` checks declaration and export guard fixtures, vendoring, compile-command
includes, formatting, clang-tidy, generated bindings, the sanitizer build and the pack contract.
The include guard and clang-tidy share source selection. A CMake-generated Clang precompiled-header
translation unit is excluded only for a vendor-only target, with the expected source and output
paths and validated forwarding options.
`Test: native Metal renderer programs` runs the real-bundle warm-up on the Metal candidate inside
`Test: native-gpu-osx-arm64`, on the Linux-built Render.Tests staged against the current osx-arm64 stage.
It runs only when the native build ran, so the Metal job adds no macOS build of its own.
These jobs contribute to `CI passed`.

The Linux RID jobs and sanitizer leg provision build images before running CMake, Ninja and CTest
in containers with networking disabled. Each Linux RID job builds its manylinux image from scratch,
which takes about a minute. The manylinux Dockerfile sets dnf to drop a mirror that stays at or
below 150,000 bytes per second for 15 seconds and move to the next one. Its default only drops a
mirror below 1,000 bytes per second, and one mirror serving 59 to 126 kB/s stretched provisioning
to 32 minutes in
[Product CI run 48366050666](https://github.com/APKiwiOrg/KhaozEngine/actions/runs/48366050666).
The setting lives in that Dockerfile rather than the shared install script because the sanitizer
image copies the script, and any change to it rebuilds the sanitizer image from the snapshot mirror.
The manylinux image keeps no layer cache. Landings reuse their merge group's run, so no main run
builds it, and layers exported from a pull request or merge group ref cannot be read by other runs.
The sanitizer uses a pinned Ubuntu base and archive
snapshot for all domain packages, including the Wayland scanner in `libwayland-bin`. GitHub Actions
caches the sanitizer image layers so repeat lint runs can skip downloads from the Ubuntu snapshot mirror.
A cold build downloads every package from that mirror, which can serve 502 and 503 responses under load,
so apt retries each fetch up to ten times. A cold build has taken 59 minutes on a hosted runner, so the lint
job allows 90 minutes for the build and the lint run after it.
The isolated configure fixture checks that ordinary pkg-config queries work before and after SDL is configured.

The SDL report reads dependency and source evidence from the qualified build. It applies the
native ISA rules to SDL's Ninja compile commands separately from the shipping library's audit.
