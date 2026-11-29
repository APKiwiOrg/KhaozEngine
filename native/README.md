# KhaozEngine native core

`khaoz_native` exposes an engine-owned C11 ABI from one C++20 library per supported RID.
`native/KhaozEngine.Native.csproj` owns the generated C# imports, the ABI handshake and native
module resolution. The project can compile independently of the native build. The native tests
are outside the default solution because they require binaries and test fixtures.

## Build and test

Use CMake 3.28 or newer and Ninja. Configure and build on the host that matches the RID.

| RID | CMake preset | Runtime requirements |
| --- | --- | --- |
| osx-arm64 | `macos-arm64` | macOS 15.0 and system libc++ with extensive hardening |
| win-x64 | `windows-x64` | x64 MSVC developer shell and static CRT |
| linux-x64 | `linux-x64` | manylinux_2_28 floor with static libstdc++ and libgcc |
| linux-arm64 | `linux-arm64` | manylinux_2_28 floor with static libstdc++ and libgcc |

```sh
cd native
cmake --preset macos-arm64
cmake --build --preset macos-arm64
ctest --preset macos-arm64 --no-tests=error
cd ..
mkdir -p local-feed
dotnet test KhaozEngine.Native.Tests -c Release -p:KhaozNativeLibPath="$PWD/native/out/build/macos-arm64"
python3 native/scripts/check-native-abi.py --binary osx-arm64 native/out/build/macos-arm64/libkhaoz_native.dylib
```

The `linux-x64-asan` preset enables AddressSanitizer and UndefinedBehaviorSanitizer. Builds use
vendored sources from the checkout. See [Native third-party dependencies](third_party/README.md)
for the offline hash check and explicit refresh command. A selected domain can list its manylinux
build packages in `native/ci/linux-packages/<domain>.txt`, one package per line. The hosted Linux
build installs the union for core and the selected domains before CMake runs.

### Platform domain

Pass `-DKHAOZ_NATIVE_DOMAINS=platform` to configure the vendored SDL3 static library. It builds
video, events, joystick and gamepad support with HIDAPI, including offscreen and dummy video
drivers. It retains Vulkan surface and macOS Metal view support for the engine's render backends.
The SDL audio, render, GPU, camera, dialog, tray, haptic, sensor, process and storage backends are
disabled. SDL's dynamic API is disabled. The platform registers both headless CTest cases through
`khaoz_native_tests`. A separate C executable links SDL for runtime dependency inspection.

Linux builds X11 and Wayland. X11 client libraries, Wayland client, cursor and EGL, xkbcommon,
udev and D-Bus load at use. D-Bus also carries Fcitx input method traffic. The build excludes
KMSDRM, libdecor and the Linux console keyboard path. X11 and Wayland handle their own keyboard
input, and the Linux joystick backend retains its evdev timestamps.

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

## Managed loader and CI

`NativeLibraryGate` probes the app-local `runtimes/<rid>/native` asset first and otherwise uses
a safe assembly-directory search for a flattened asset. It checks the core exports and compares
the exact ABI integer before returning a process-lifetime handle. A probe returns a typed status,
RID and expected and actual ABI integers when available. `Require()` carries those fields on a
refusal that adapters can translate to their own exception type. NativeAOT import fixup takes a
separate reference to the checked module so the runtime can release a losing concurrent fixup.

Product CI selects the hosted native jobs through the native compile scope rows. Each of the four
RID jobs runs CTest, checks the runtime floor and exact linked exports, and runs the isolated
managed loader tests against its own build. `Test: native-lint` checks declaration and export guard
fixtures, vendoring, compile-command includes, formatting, clang-tidy, generated bindings and the
sanitizer build. These jobs contribute to `CI passed`.

The Linux RID jobs and sanitizer leg provision their build images before running CMake, Ninja and
CTest in containers with networking disabled. The sanitizer uses a pinned Ubuntu base and archive
snapshot, including the Wayland scanner in `libwayland-bin`. Its isolated configure fixture
verifies that an unrelated pkg-config lookup works before and after SDL is configured.
