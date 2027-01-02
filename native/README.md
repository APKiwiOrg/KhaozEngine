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
SHA-256-pinned release archives on every shipping RID. CI caches the Linux and macOS archives by RID and recipe hash, verifies restored archives before extraction and downloads replacements for any
that fail verification. Failed downloads retry with increasing delays. Qualified staging compares
the recorded tool versions, compiler and build image with the recipe. The macOS and Windows image
rules allow the hosted image to roll, and so does the AppleClang rule. Windows builds select MSVC
toolset 14.44 and the recipe accepts only cl 19.44. The newer cl 19.52 compiles a loop that starts at
a negative constant wrongly: a counter that is only used as an unsigned 32-bit value keeps its sign in the
upper half of the register, so a pair `{-1, 0}` arrives as `{-1, -1}`. CMake runs that loop when it
configures an MSVC build and refuses a compiler that gets it wrong. Install the `v143` build tools
and open the developer shell with `-vcvars_ver=14.44` for a local build.
cl 19.44 has a fault of its own. When a loop compares the `std::bit_cast` of a wrapped unsigned number with a
constant, it can read the number without its sign, so the tile -64 counts as past the last tile. Turn a wrapped number
back with `static_cast`, which C++20 defines for every value and which this compiler gets right.
Qualified Windows builds with `worlddata` or `render` extract LLVM from the recipe's verified archive into the build
directory. The stage records the LLVM version and archive SHA-256. Pass `--archive-cache` to reuse the
download. Clang-cl builds the vendored CORE-MATH C files, and the pose loops of `render`, and links the matching static
builtins into the MSVC library. Each is a small project that the same Ninja builds
([`ClangClSubBuild.cmake`](cmake/ClangClSubBuild.cmake)). For a local CMake build, set `KHAOZ_NATIVE_CORE_MATH_CLANG_CL`
to that release's clang-cl. Another version builds with a warning, and the library is not a qualified one.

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

### Library for source runs

The Showcase and the tools of this repository run from source against a local library. Build it once with the
domains they need, from the repository root:

```bash
preset=macos-arm64
mkdir -p local-feed
(cd native && cmake --preset "$preset" -DKHAOZ_NATIVE_DOMAINS="gpu;image;audio;platform;physics;worlddata" && cmake --build --preset "$preset")
```

The library lands in `native/out/build/$preset`. Pass that folder as `KhaozNativeLibPath` to `dotnet build` or
`dotnet run`, which copies the library into the output. Staging skips native libraries and test fixtures whose size and
modification time match the destination so that MSBuild can confirm a finished build without copying them again.
Without the property a clean checkout has no native library, so it opens neither a window nor a GPU device.
Configuring the same folder with fewer domains later replaces the library.

### Local development build

`macos-arm64-dev` is `macos-arm64` with precompiled headers, for repeated builds on a Mac. Configure it once per
worktree and build the same folder, `native/out/build/macos-arm64-dev`, again after each change:

```sh
cd native
cmake --preset macos-arm64-dev -DKHAOZ_NATIVE_DOMAINS="gpu;image;render;worlddata"
cmake --build --preset macos-arm64-dev
ctest --preset macos-arm64-dev --no-tests=error -LE gpu-driver
python3 -B scripts/check-native-dev-sources.py
```

The `gpu-driver` tests also run in this build. They need `KHAOZ_NATIVE_VULKAN_LOADER` to name a Vulkan loader.

| Preset | Use |
| --- | --- |
| `macos-arm64-dev` | Repeated local builds and tests, and the working and final gates on a Mac. It cannot show a missing include |
| `macos-arm64`, `linux-x64`, `linux-arm64`, `windows-x64` | Shipping, hosted and qualified builds, and every gate in CI or on a host without a dev preset |
| `linux-x64-asan` | The sanitizer job and the lint jobs |

A precompiled header gives a source file includes that it does not name, so the file builds here and fails in a shipping
build. Every calculation is the same (see [Strict header check](#strict-header-check)), so a final gate builds with this
preset and takes the missing check from
`Build: native-osx-arm64` of Product CI, which compiles that commit without the headers, in a pull request as its merge
into main. See [Include check](../docs/CONTRIBUTOR-RULES.md#native-gate). Only the preset sets
`KHAOZ_NATIVE_PRECOMPILED_HEADERS`, and no other build reads the headers in `cmake/precompiled`. Shipping, hosted and
qualified builds never use them. A qualified build refuses the variable, and its receipt names the preset it used.

Pass the objects of an object library on with `target_sources(<target> INTERFACE $<TARGET_OBJECTS:...>)` and never with
`target_link_libraries`. On macOS CMake opens each link item to look for an install name, so a configure of a finished
build folder would take minutes longer.

The local working and final gates can [reuse SDL compiler and SDK probe answers](../docs/CONTRIBUTOR-RULES.md#native-gate)
between Mac worktrees. For a fresh probe from an existing folder, configure it directly with `--fresh`. CMake then deletes
the objects of the top folder as well, so the next build compiles them again.

[`PrecompiledHeaders.cmake`](cmake/PrecompiledHeaders.cmake) gives a precompiled header to each group of more than seven
C++ sources that share their compile options in a first-party target. Targets that link the GPU dependencies also get
Vulkan, volk and VMA. Below that size the header costs more to build than it saves. C and Objective-C++ sources build
without one, and so does a C++ source with the property `SKIP_PRECOMPILE_HEADERS`. CMake makes one header for each
target, so a second group takes the header of a helper target, `<target>_header_1`, which compiles nothing else.

A header is parsed with the options, flags and definitions its users share. Clang marks a function for strict floating
point when it parses it. With a header parsed without
`-frounding-math`, `std::isnan` compiles to other instructions in the world data sources and fewer library calls are
inlined. Contraction options are read at each use, so a source that only adds `-ffp-contract=off` keeps the header.
[`check-native-fp-scope.py`](scripts/check-native-fp-scope.py) refuses that option on the generated header, so give it
the lint database below.

[`check-native-dev-sources.py`](scripts/check-native-dev-sources.py) finds a missing include before a shipping build
does. Run it after a dev build that succeeded, because it refuses a build folder in which Ninja still has an object to
build. It takes every path under `native/` that changed since the merge base with `origin/main`, and every other
changed file that the build reads. An ignored input outside this build folder is `UNCHECKED` because a clean checkout
lacks it. A path passes only when the script can show that everything that reads it was parsed
or compiled without the precompiled header:

- Ninja's dependency log names the units that read a file, whatever kind of file it is.
- A file that decided the configuration, such as a `CMakeLists.txt`, a template or an export list, counts as read by
  every unit.
- The includes and the build files of the whole folder name the readers that this build does not compile, such as the
  sources of another platform or of a domain that is not configured.

| Exit status | Meaning |
| --- | --- |
| 0 | Every changed path passed |
| 1 | A `FAILED` line names a source that does not parse, or an `UNCHECKED` line names a path and why it was not shown |
| 3 | Nothing failed, but a `TOO MANY` line names a path whose units were left out |

The check parses 40 units at most, to stay within two minutes on a busy Mac. At load 70 a run took 127 s with 51 units
and 156 s with 92. It leaves out the paths with the most readers first, such as a build file or `khaoz_core.h`, which
more than 400 units read.
`--most-units` changes that number. `Build: native-osx-arm64` of Product CI decides about every `UNCHECKED` and
`TOO MANY` path. Markdown, C# and the tests of the scripts are left out, because no native build reads them.

The check also writes `lint/compile_commands.json` in the build folder. LLVM's clang-tidy cannot read the precompiled
headers of Apple's compiler, so this database leaves them out. It lists each first-party file once and names the macOS
SDK. `--database-only` skips the parse:

```sh
python3 -B scripts/check-native-dev-sources.py --database-only
CLANG_TIDY=/opt/homebrew/opt/llvm/bin/clang-tidy \
  python3 -B scripts/tidy-source.py -p out/build/macos-arm64-dev/lint src/gpu/vulkan/device.cpp
```

`scripts/tidy-source.py` starts it with our configuration and with our own rules, which need a switch that clang-tidy
calls experimental. Without the switch they are left out in silence. `test_tidy_rules.py` goes red when a new version no
longer knows the switch or a rule.

With this database [`lint_header.py`](scripts/lint_header.py) gives each source a precompiled header of the standard
library, when at least eight sources parse it with the same options. The `clang` beside clang-tidy makes it once from
the C++ library of the SDK, which clang-tidy reads too. It stays in the `lint` folder, about 20 MB for each set of
options. One source then reads about 90 headers and not 1,000. Without a `clang` there, as with the Python package of
clang-tidy, the lint parses each header.

The header brings all names and macros of these headers into the source, as in the dev build. A name of our own can
clash with one of them, so a lint that finds something runs again without the header, and only that counts. What the
header turns right in silence stays hidden: a missing include, an `#ifdef` branch that a macro of the library turns off,
or a call that an overload of the library takes over. `--without-header` leaves the header out. A final gate lints that
way, because nobody else lints what only a Mac compiles, and `Test: native-tidy` of Product CI never gets a header.
`test_lint_header.py` lints with and without one, which Product CI skips because it has no `clang` beside clang-tidy.

`custom-size-into-fewer-bits` finds a `size_t` that goes into fewer bits without a cast. MSVC refuses it (C4267), also
for a constant such as the size of a `std::array`, where `-Wshorten-64-to-32` keeps silent. Write the cast. Where a size
can really be too large, check it first.

`custom-noexcept-takes-memory` finds a `noexcept` that ends the program on Windows when memory runs out. There an empty
`std::map`, `std::set`, `std::list` or unordered container takes memory in its constructor and in its move constructor.
On the Mac and on Linux it does not. So a constructor of a class that holds one is not `noexcept`, and neither is a
function that makes one or returns one by value without catching the failure. The class can hold it through members of
our own, a base class, `std::pair` or `std::array`. For a move constructor write `= default` without `noexcept`, then
each compiler decides. `std::deque` takes memory there only in a debug build.

A move assignment of these containers takes no memory. A `std::optional` that holds one does, because it makes a new
container when it was empty. The rule finds that in a move constructor and in a move assignment that is
`noexcept = default`, for an optional that is a member of the class itself.

It stays silent for an assignment, an `emplace` or a `std::swap` in the body of a function, a `catch` handler, a lambda
capture, a default argument, a lambda in a default argument or in a written type, a destructor without a written
`noexcept`, a `noexcept` from a macro, a C array, `std::variant`, `std::tuple`, an optional in a member of a member, and
a container more than four classes deep. It also reports a container in a `requires` expression or a `typeid`, which
never runs.

`cmake --build` does not need `--clean-first`. Warnings are errors in every first-party target, so a file with a
warning has no object, and the next build compiles it again.

#### Strict header check

Most sources with `-frounding-math` share a header that is parsed with that option. It saves each of them about half a
second of processor time. The time that a source waits for its compile fell by between 1 and 11 seconds, measured over 32
sources on a busy Mac, because it opens far fewer files.

With a header Clang drops the strict mark of some library functions that hold no floating point value, and then optimizes
them differently, mostly by inlining. So these sources calculate the same as in a shipping build, but their machine code
is not the same byte for byte. Use `macos-arm64` for a comparison of bytes and for times that stand for the shipped
library.

[`check-native-strict-header.py`](scripts/check-native-strict-header.py) holds that to such functions. It compiles every
such source with and without its header and compares what Clang hands to its optimizer. Every function, constant, type
and attribute has to be the same. Their order counts only among those that name a section or hold a directive of inline
assembly, because code can read a section by position. Only a function that holds no floating point value may have
another strict mark. The check takes the sources from the compile commands of the build, so a source that gets the
option later is compared too, and it lists those that have the option and no header. It runs for every domain in the
[nightly Mac run](../docs/CROSS-PLATFORM.md#nightly-mac-run). By hand it takes a configured dev build. All sources take
several minutes there, so name those that you changed:

```sh
python3 -B scripts/check-native-strict-header.py src/worlddata/map/scene_foliage_capture.cpp
```

When it names a function and a source, take that source out of the header with
`set_source_files_properties(<source> PROPERTIES SKIP_PRECOMPILE_HEADERS ON)` in its `CMakeLists.txt`, and never ignore
the finding, because the local tests could then calculate something other than the library that ships.

### Deliberate faults

Use [the break runner](../docs/CONTRIBUTOR-RULES.md#writing-tests) to check a deliberate fault. It tries the
named tests in order, one CTest name or xUnit v2 entry per command. A catch needs one entry to give
`pass, fail, pass, fail` in clean, fault, clean, fault order. Other entries can show `did not fail` or `[not run]`.
C++ stops after a catch. C# checks the remaining entries too, so a missing case or failed clean test still matters.
Both failures must match. The runner prints and compares the failing cases when doctest reports their names.
For a command without case information it compares exit statuses. An expected hang needs two timeouts and both
clean runs must finish within a third of the limit. Four passes mean the fault survived if the
test reached it. A failed clean test or inconsistent result is `unclear`. A dash marks a step left out once it can
no longer prove a catch.

Tests run serially at a fixed path. Before each command the runner checks inode, change time and size, restores
modified or missing files, removes additions and installs the selected outputs. Home, cache and temporary directories
are private. The time limit covers the command even if a child keeps its output open. Each finished verdict prints
immediately. A change to the source tree or original build during testing invalidates the run and names a changed file.
The checkout comparison excludes its top-level `.worktrees/` folder. Check any reported change before rebuilding,
since the runner cannot safely undo it. The xUnit host uses the test project's dependency manifest to load native
packages and exits after writing the results, even if a foreground thread is still running.

A C++ fault is compiled with the dev build's own commands and an overlay that names the changed copy of its file.
Only objects that a named test links and that read the file are compiled. A fault counts as `not built` only when one
of those does not compile with it, or an image does not link with it. An error in a step of the runner itself ends the
run without a verdict. The first line of a run gives the number of objects to compile. More follow when a guard does not
build, when an object does not compile and when a fault changes what an object includes.

The clean side of a fault with a build of its own is the dev build's own objects, so a fault that changes neither code
nor line information gives the same bytes. Ninja calls an object current by its command and by the modification times
of its files, which leaves cases where the command would give something else now. The runner therefore compiles these
objects again without the fault, and ends the run when the bytes differ:

- The smallest object of each kind of command, which is one language, compiler, set of options and precompiled header.
- Each object that is older than the last change (`ctime`) of a file it read, of its compiler or of a symbolic link on
  the way to either. A file that is moved in or copied with its time looks old to Ninja. The message names the file.
- Each object that read other files with the fault than Ninja recorded, as when an include now finds a new file.

A change of one of these files while the faults compile ends the run as well.

It refuses to run while a variable is set that Clang reads for include folders or options and that no command shows,
such as `CPATH` or `CCC_OVERRIDE_OPTIONS`. `SDKROOT` and `MACOSX_DEPLOYMENT_TARGET` count too, unless every command
names the SDK or the target. The commands of the dev build name only the target.

The marks that tell whether a process loaded a changed object and ended normally are an object of their own, linked in
front of the first changed one. An object in an archive gets them by a partial link instead, because a program takes
only what it needs from an archive.

Objects use their precompiled header as in the dev build. A header that itself holds the changed file cannot show the
fault, so the objects that use it are compiled without it, once with the fault and once clean. An object without a
header takes several times as long, because it opens about a thousand library headers and each of them can take 10 ms
or more on a busy Mac. Eight compilers run at a time, since they wait for files more than for the processor. The runner
makes no header of its own for such objects, because one changes what the compiler inlines.

Limits on the evidence include the following.

- A guard shows entry into a function. Separate C++ builds show that the changed object loaded. C# shows which
  test cases ran. None of these guarantees that a particular line executed.
- A library that a program loads at run time by a path in its own code is not linked again. The verdict is `survived`
  although the fault never ran.
- A folder that was renamed into place after the dev build is not seen when its files are older than the build. Clean
  the dev build first.
- A dev build made with a variable that is gone now passes as clean when neither the compiled objects nor the list of
  files that an object read shows it.
- Fixed ports, external services, absolute paths and processes that escape the test can still share state.
- Tests that search parent directories of the output for the repository can fail on the clean run and give
  `unclear` because the working folder is outside the checkout.
- A flaky test can reproduce the four expected outcomes by chance.

#### C# example

From the repository root, save this as `bounds.toml` to check the radius test against a full diagonal.

```toml
project = "KhaozEngine.Render.Tests"

[[fault]]
name = "full-diagonal"
file = "KhaozEngine.Render3D/Culling/MeshBounds.cs"
old = "Radius = (max - min).Length() * 0.5f;"
new = "Radius = (max - min).Length();"
tests = ["KhaozEngine.Tests.Render3D.MeshBoundsTests.FromVertices_computes_aabb_center_and_radius"]
```

Use a finished native build with the domains the test project needs. This project reaches world data, so the
library needs `worlddata` even for this CPU test. The [local development build](#local-development-build)
above includes it. Keep both variables set for the Release build and the runner.

```sh
export KhaozNativeLibPath="$PWD/native/out/build/macos-arm64-dev"
export KhaozNativeLibraryOnly=true
sh scripts/build-release-tests.sh KhaozEngine.Render.Tests/KhaozEngine.Render.Tests.csproj
python3 -B scripts/native-break.py bounds.toml
```

The runner reuses the finished build's embedded resources, including its shader bundles. It refuses a missing
resource or a fault in a source that is also embedded. A failed clean test reports its exception type, message
and first stack frame when available.

### Test runners and sanitizers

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
targets, Jolt and CORE-MATH, including the Windows clang-cl sub-builds. It also keeps Jolt FP options
out of shared translation units.
[`check-native-fp-scope.py`](scripts/check-native-fp-scope.py) confines direct FP environment writes
in first-party source to [`FpScope`](src/common/fp_scope.hpp) and explicit test probes, and requires
FP environment access when compiling a translation unit that uses the guard. Windows boundaries
force-include the [shared pragma header](src/common/fp_environment.hpp). Such a unit can't include
`<numeric>`, because the MSVC header turns precise semantics off, so the check refuses it on every
platform. It follows quoted includes through first-party headers and identifies the file that includes
`<numeric>`. Product CI audits each shipping RID's compile database against its source snapshot and
also audits the Linux sanitizer build.
The guard preserves pending exception flags on entry and restores the caller's flags on return. It
uses the floating-point control and status registers used by native scalar arithmetic.
The register boundaries were checked in Clang 23 and GCC 15.2 disassembly on ARM64 and x64.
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
The platform makes the pointer of a touch from the finger events and ignores the mouse events that SDL makes
from it. SDL sends their release to the window under the mouse, so it would be lost when the mouse leaves
during a touch. SDL's translation stays on all the same, because it moves SDL's own mouse place to the
finger. The next real mouse event takes its delta, and a click without a move its place, from there. The
tracked finger belongs to its window and is forgotten on a lift, a cancel, a focus loss and an input reset.
Its last place is kept during capture too, so motion after a capture starts from the finger. Fingers that
SDL reports for a mouse, a trackpad or a pen are ignored, because those already give pointer events.
Two-axis wheel records are independent of native gesture samples. Cocoa and Win32 hooks run on the UI owner
thread and enqueue window-scoped gesture records in SDL event order. Wheel records identify whether they need
a fallback gesture sample. Cocoa preserves precise scrolling, phase, momentum and magnification, while Win32
preserves message-time wheel anchors and Control state. A window gesture status query reports attachment and
the first typed failure. Hooks detach before SDL destroys their window. SDL receives the macOS key repeat
and scroll momentum hints before video initialization. If SDL selects Cocoa, the platform applies process-local
overrides before creating the first window, including when another part of the process created NSApp first.

SDL would keep the display awake from the first window on, so the platform sets the hint that allows a screen saver.
It then asks SDL to hold the screen saver off while a window that is visible and not minimized is in fullscreen or
has no border, which is how borderless fullscreen looks to SDL. The state is read again after each window event,
after a border change, which gives no event, and after a window is destroyed. A refusal by the desktop is not an
error of the window.

The fullscreen flag follows SDL enter and leave events. `KHAOZ_PLATFORM_WINDOW_MAXIMIZED` is SDL's own flag,
which a minimized window does not have and a fullscreen one can. On X11 it can come a turn after the window's
return from a minimized state. Show, fullscreen and geometry controls validate the owner and handle under the
runtime mutex, then release the mutex for SDL. All platform ABI calls refuse owner-thread re-entry with
`KHAOZ_PLATFORM_REASON_OPERATION_IN_PROGRESS` until the active call returns. This keeps the window and SDL
runtime alive while a host callback runs.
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

`khaoz_platform_message_box_show` opens an error box with one button around `SDL_ShowSimpleMessageBox` and returns when it
is closed. It needs no window and starts no platform session, so it can report that neither could be created. Call it on
the UI owner thread, which is the main thread on macOS. The runtime mutex is free while the box is open, and other
platform calls on that thread report `KHAOZ_PLATFORM_REASON_OPERATION_IN_PROGRESS`. If no driver can show the box, the
call reports `KHAOZ_PLATFORM_REASON_OPERATION_FAILED`. The offscreen and dummy drivers never can. On Linux the box is SDL's
own X11 dialog, on a Wayland desktop through XWayland. That dialog breaks lines only at `\n` and is as wide as the longest
one, so the caller breaks the text. SDL's Wayland driver only knows `zenity`, which the disabled process backend can't start.

The gamepad sample carries engine button bits and normalized axes. Player slots, deadzones and rumble policy are host-owned.

The owner-thread presentation query borrows a tagged Cocoa window, Win32 window, X11
display and window, or Wayland display and surface. The values stay valid while the SDL
window is live. Offscreen windows return `KHAOZ_PLATFORM_REASON_NO_NATIVE_HANDLES`.

Linux builds X11 and Wayland. X11 client libraries, Wayland client, cursor and EGL, xkbcommon,
udev and D-Bus load at use. D-Bus also carries Fcitx input method traffic. The build excludes
KMSDRM, libdecor and the Linux console keyboard path. X11 and Wayland handle their own keyboard
input, and the Linux joystick backend retains its evdev timestamps. Configuration writes the
extracted timestamp source before Ninja records its compile dependency.

SDL prefers Wayland when the compositor has `fifo-v1`, and without libdecor its window there has a title bar
only if the compositor draws one. Before `SDL_Init` the platform therefore looks for
`zxdg_decoration_manager_v1` in the compositor's registry. When it is missing, `SDL_HINT_VIDEO_DRIVER` becomes
`x11,wayland`, and SDL takes the first of the two that opens. It goes on to Wayland only when the X11 driver
does not open, not when that driver fails later. A hint or an environment variable that is already set skips the
question. So do an inherited `WAYLAND_SOCKET`, which one connection uses up, and a session that names another
type and no Wayland display. The question loads `libwayland-client.so.0` at use and ends after 500 ms at the
latest, because libwayland's own roundtrip has no limit.

The bundled build disables SDL's optional `.note.dlopen` metadata because the Ubuntu 24.04
runtime-floor auditor cannot decode that FDO note type.

The Linux build-tree CMake adaptation gives SDL its own Wayland and D-Bus package queries. They
use verified header and library paths and installed version metadata. The vendor sources stay
unchanged, and other domains can use CMake's normal pkg-config commands. The image's
`wayland-scanner` reads copies of the vendored protocol XML in the build directory. The copies leave out
`frozen`, which no scanner knows, and `deprecated-since`, which the image's 1.21 does not know. Neither
changes the generated code. The scanner runs with `--strict`, so any other content that its DTD refuses
fails the build. A qualified build also checks each copy against its vendored file. Configuration requires the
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

[`khaoz_core.h`](include/khaoz/khaoz_core.h) defines the fixed-width status type, Cdecl entry points and
thread-local UTF-8 diagnostics. The library-wide ABI version has a header of its own,
[`khaoz_abi_version.h`](include/khaoz/khaoz_abi_version.h), because every other native source includes `khaoz_core.h`
and a new number would compile them all again. Include it only where the number itself is compared or returned. Library
code asks `khaoz::current_abi_version()` in [`abi_version.hpp`](src/abi/abi_version.hpp), and a native test that fills a
descriptor asks `khaoz_native_abi_version()`. Error codes carry the stable failure contract.
`khaoz_last_error_message` returns the full byte count excluding NUL. A non-null destination with
positive capacity gets a NUL-terminated byte prefix. The diagnostic store substitutes an ASCII
fallback for invalid UTF-8. C++ status-returning entry points use the ABI guard to translate
exceptions. Domain APIs use sized, versioned descriptors and checked opaque handles owned by the
native allocator. Core queries initialize no domain state. A call that answers "too small" has either
not done the work yet or keeps the result for the second call, so no caller pays for one result twice.

The guard first clears the upper halves of the vector registers on an x64 processor with AVX. .NET 10 can enter a
native call with them in use ([dotnet/runtime#133784](https://github.com/dotnet/runtime/issues/133784), fixed in
.NET 12), and code built for SSE is then slow wherever it alternates with the VEX code of the C library, `std::fma` for
example. On Linux with Intel a call with many fused sums took up to 6 times as long. The guard does it for every door
because it depends on how .NET compiled the caller. A door that does real work without the guard does not have it.

The maps, sets and lists of the Microsoft library allocate when they are built empty and when they are moved. A
`noexcept` constructor or function that builds one outside a `try` ends the process on Windows when that allocation
fails, and every test on a Mac still passes. So leave `noexcept` off a constructor that holds such a container, and
build it where the guard can turn the failure into a refusal.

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
`khaoz_native_tests` for native tests and SYSTEM includes for vendor headers. `khaoz_native_core_objects`
holds the core sources that every domain may call. The [checkpoint identity](#checkpoint-area) covers it, so a
source belongs there only when physics needs it too. Link
`khaoz_native_warnings` to first-party targets. A warning is an error. Clang builds also refuse a local name that hides
another one, because the Windows build does. GCC goes without that check, because its form also reports constructor
parameters that are named like their field.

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

The source check also reads the token kinds in `src/abi/worldstore_tokens.hpp`. A token opens the table whose number
it carries, so each kind needs a number that no other kind has, and bits 36 to 39 must differ from the physics kinds.

## GPU domain

Product CI builds the `gpu` domain into all four desktop RIDs. This package ships the C++ Vulkan
and Metal backends that every game runs, for headless work and presentation: Vulkan on Windows and
Linux, Metal on macOS. A RID without this library has no default backend, and creation refuses there.
The [Gate 3 receipt](../docs/CROSS-PLATFORM.md#gate-3-receipt) verifies the exact
package and each loaded runtime against the same tree.

The library loads without a Vulkan driver. Device creation resolves the system
loader and requires a Vulkan 1.3 graphics queue, timeline semaphores, synchronization2 and
host-visible memory. A missing instance-version export is treated as a Vulkan 1.0 loader.
An error returned by that export carries the original function name and result. A caller can pass a name or a synchronous selection callback. The managed
wrapper applies the same environment selector and frozen adapter pin as the managed provider.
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
waits. A render-finished semaphore belongs to its image. With KHR or EXT swapchain maintenance, its matching
instance dependencies and device feature, a present fence gates semaphore reuse and generation retirement
alongside all graphics use and recording references. A fence poll error preserves the remaining retirements for a
retry. Out-of-date and surface-lost presents still enqueue their waits. An out-of-memory
enqueue rejection keeps the graphics signal available for retry.

A driver without swapchain maintenance opens too, and `device_features` in the v2 presentation read then reports
`KHAOZ_GPU_WINDOW_DEVICE_PRESENT_QUEUE_IDLE` in place of a present fence. Reusing a render-finished semaphore never
waits on this route, because an image comes back from acquire only after its previous present released it. A replaced
generation waits for the present queue to go idle once its graphics work has finished. That wait runs inside a frame
boundary and blocks it. Close waits the same way before it releases anything. The wait holds the submission gate only
when graphics and presentation share a queue. It has no timeout of its own, so close enters it only after the graphics
wait has finished inside its budget. Device loss ends the wait, and any other failure keeps the window for a close
retry. Vulkan promises the release of presentation engine references only with the maintenance extension, so this
route is best effort.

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
commands on either C++ backend. It does not submit pending setup, wait for presentation or
revoke handles. Its timeout is capped at the backend close budget. Use zero for a non-waiting
probe. Timeout reports `WINDOW_CLOSE_INCONCLUSIVE`, and a lost device returns success at once.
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

The C++ Metal backend admits Cocoa attachments on the AppKit main thread. A foreign caller
supplies a live `NSWindow` and permits reversible attachment to its content view. An existing
`CAMetalLayer` is retained. The C++ backend installs its own layer when the view has no backing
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
window request opens the C++ backend device through the same Cocoa lease. Opening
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
Retry on AppKit main with the host alive. A window that stops presenting and stays on screen can keep its last
drawables for good, so order it out once the refusal names `CAMetalDrawable.retirement`. They then come back within
milliseconds. Before that a frame can still be unfinished, and macOS does not give back the drawable of a frame that
finishes in a hidden window. The close of a lost device waits for no drawable, so its window can be ordered out as soon
as `driver_result` carries the Metal error. Successful cleanup restores only an engine-installed layer still owned by
the device. A layer the host has removed or replaced stays under host control.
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

If an offscreen prefix has encoded work, the C++ backend commits it before acquiring the drawable.
The prefix takes the uniform writes held so far, and those alone are no encoded work.
The tail keeps the same uniform segment and protects the CPU-visible ranges of every submitted
prefix through final GPU completion. What the prefix used stays used for the tail's uniform writes. An abandoned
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
reports its actual drawable ID and time.
Earlier presents refuse the boundary with `WINDOW_QUEUE_BUSY` only while 64 of them have unfinished GPU work. A
finished present stops counting even while its drawable is still alive, because `CAMetalLayer` decides when a
presented drawable goes. A new window can hold every drawable of its first two seconds at any frame rate, a later one
holds a few. Only close waits for them.
A recorded frame sequence stops being submit-eligible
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
has it, and a job without a stage builds one with the GPU, platform and render domains for diagnostics.
Each Linux session also runs one C++ AppWindow pass through `khaoz_gpu_wait_fixture` with
`KE_GPU_FIXTURE_NO_PRESENT_FENCES=1`. The fixture forwards to the pinned driver and hides the surface and swapchain
maintenance extensions and their feature. The pass resizes, enters borderless fullscreen, returns and closes under
synchronization validation, and `present_idle.py` requires its receipt to name the present queue idle route. It proves
that route alone and never counts towards a profile. Windows has no such pass, because the fixture is POSIX only.
Profile qualification requires both native probes, the application comparison and on lavapipe the scene comparison
against the verified Product CI RID part. The Windows profiles also require the loader witness under the same registration, and the
log of each AppWindow process must name the pinned manifest. Every pinned profile must qualify.
The artifacts include both provider receipts of each host and the expected run record. Replay with `compare_receipts.py`
and pass the profile, window kind, managed receipt, candidate receipt and expected run record in that order, then
`--host silk` or `--host sdl` for the host they ran on. The receipts of the
[stock window host](../docs/CROSS-PLATFORM.md#gate-3-receipt) have the plain names. The other host has its name
before the provider, which today is `-silk`.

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
order. Recorded uniform uploads snapshot the caller's bytes and write the list's captured segment
[in command order](#recorded-uniform-writes). Begin refuses when the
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

Metal and Vulkan share one upload block pool (`src/gpu/upload_blocks.hpp`). Writes of a recording pack into
blocks of 256 KiB, or the next power of two that holds the write, taking the smallest free one that fits. A write
above 8 MiB gets a buffer of exactly its length that is not kept. Blocks come back when the GPU finishes their
submission or the recording is discarded, at most 8 MiB stay free, a returning block that does not fit pushes
out the ones that have waited longest, and a free block is released after 256
completed submissions without reuse. That count is never a time, and leaves a steady frame its blocks with dozens
of submissions per frame across the three default frames in flight. Used and free blocks count as staging
capacity.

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
On Vulkan, an empty pipeline set layout leaves its slot unused on draws and dispatches. Any
recorded set in that slot remains available when another pipeline uses it. Skipping the slot also
skips its dynamic offsets and resource accesses.
A Metal device that cannot create its command queue puts its own name in `device_name`. The library
owns that text. It lasts until the calling thread ends or has the next such refusal.
The core thread-local error buffer also carries a human-readable diagnostic.

A device loss ends work without a refusal. The device keeps the first Vulkan call that returned
`VK_ERROR_DEVICE_LOST`, or Metal's first failed command buffer, with its driver result. From then on recording,
upload, submit, wait, frame boundary, close drain and destroy calls succeed, do nothing and put
`KHAOZ_GPU_REASON_DEVICE_LOST` with that first call in the refusal record. Fences read as signaled. Fenced buffer
reads, timestamps, pipeline reports and pipeline cache reads refuse with the same call and result. So do Vulkan
maps and every Vulkan creation except a fence and a framebuffer. A Metal map succeeds with that record, and Metal
still creates.
`khaoz_gpu_device_read_loss` returns the call, the result and Metal's own description at any time. A frame
boundary that loses the window surface succeeds with `KHAOZ_GPU_REASON_WINDOW_SURFACE_LOST` once.

`khaoz_gpu_device_read_counters` samples a Vulkan or Metal device from any thread without a
registry or device lock or a driver call. Initialize the output size and version before the call.
It reports cumulative drain and ring-stall counts and nanoseconds while the device token is live,
including after a fault or device loss. Explicit drains and ordinary read maps poll the submitted
cutoff and count waits for work still outstanding. Write-only maps and fenced probes leave the
drain pair unchanged. On Vulkan a frame boundary waits outside the device
and submission gates when the next uniform segment is busy. A device-level uniform update
counts each busy inactive segment whose write the GPU queue orders after earlier work. The
outstanding gauge falls when the upload submission retires. On Metal the claim of a segment by
`khaoz_gpu_commands_begin` waits and counts the stall. A device-level uniform update also waits and counts one
when submitted work still reads the written bytes of the only segment, or of a segment that an unsubmitted
recording holds. A submit does the same for [the uniform writes it lands](#recorded-uniform-writes), only
without a window. Otherwise a device-level update counts each segment that has to take its bytes later, and
the gauge falls when the claim of that segment writes them or when the buffer is released first. Each atomic
reading is whole. Frames begun and swapchain acquisition readings are zero on a headless device.

`khaoz_gpu_device_read_memory` is a cold read that takes locks. It returns the bytes that live buffers and textures
asked for, the staging and uniform ring bytes behind them, the peak payload and the number of live resources. A
resource leaves the totals when the library frees it, after the last GPU work that uses it. On Metal the command
buffer keeps a texture alive for that work, so its bytes can leave at the release. `committed_bytes` is what the
driver gave: the `vkAllocateMemory` blocks of the allocator on Vulkan and `MTLDevice.currentAllocatedSize` on
Metal. Do not add the two. `live_allocation_count` is the number of those blocks on Vulkan, because drivers cap how
many can be live. Metal has no such number and gives `KHAOZ_GPU_ALLOCATION_COUNT_UNKNOWN`. The Vulkan allocator shares
blocks of up to 64 MiB and keeps one empty block per memory type for reuse. Render targets, depth and storage textures
from 1 MiB, and every other resource from 16 MiB, get their own allocation, which the driver gets back with the
resource. When device memory is full, such a target can land in slower memory while a shared block still has room.
`architecture` says whether Metal memory is unified and is unknown on Vulkan. A Vulkan device still answers when its
window close gave up or a submit had an unknown outcome. A Metal device refuses with `KHAOZ_GPU_REASON_STALE` once its
close has started, also when that close gave up.

The C++ backend supports buffer and texture upload, copy, staging map and fenced readback.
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
regardless of their declared sample count. The C++ backend aligns each mip to four bytes and limits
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

The C++ Metal backend resolves the bundled MSL kernel, reflects its active arguments and checks the local
group against the adapter's per-axis limits and the pipeline's total thread limit. Its dispatch group counts
cover the full unsigned range. A zero group axis records no GPU work after recording and pipeline admission.
A serial compute encoder orders dispatches, and tracked buffers and images order render and blit handoffs
at encoder boundaries. Compute dispatch, buffer blits and unrelated mip generation preserve pending
attachment clears. Mip generation applies a clear owed to the texture's base level before the blit.
Dispatch checks the bound layout for each reflected active set before encoding.
A storage image binds the entire Private texture, including all array slices, with shader read and write access.
The C++ backend advertises compute in its feature mask.

`khaoz_gpu_commands_read_attachment_clear_state` reads the open or sealed Metal recording on its
recording thread. Initialize `size` and `version` in `khaoz_gpu_attachment_clear_state` before calling.
The count advances when a render encoder successfully begins with queued clears. The pending color
mask and depth/stencil flag describe the clears still queued. The query performs no encoding or GPU
wait. A new recording starts with an empty snapshot. Reads validate owner, command kind and record
header. Refusals preserve the caller's record. Vulkan reports the typed unsupported reason.

The C++ Vulkan backend reads the limits from the selected physical device. Compute recording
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
The C++ Vulkan backend advertises compute and completion fences in the feature mask.

`khaoz_gpu_device_describe_v4` uses the device token to return its `khaoz_gpu_backend` value
and the v3 capability record. Initialize the outer size and version. The capability record has
its own v3 size and version, and a refusal leaves the outer record intact.

`khaoz_gpu_framebuffer_describe` fills `khaoz_gpu_framebuffer_info` with the attachment shape used
to validate a graphics pipeline against the framebuffer. Set `size` to the record size and
`version` to `KHAOZ_GPU_DESCRIPTOR_VERSION`. `color_count` gives the number of active entries in
`color_formats`, an array of 64 `khaoz_gpu_pixel_format` values in attachment order with unused
entries set to zero. `depth_format` is `UINT32_MAX` when depth is absent. `sample_count` gives the
attachments' sample count.

Both C++ backends describe offscreen and device-owned window framebuffers. The query leaves GPU and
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
device. The C++ Vulkan backend ends rendering before recording the resolve and retains both textures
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
unavailable results leave the byte span unchanged. The C++ Vulkan backend reports support in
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
and correspondence to the compiled pipeline. The managed wrappers of both C++ backends supply a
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
from the pipeline description.
The pipeline and its layout stay alive through any recording that retains them.

One `VkPipelineCache` per device serves graphics and compute pipelines.
`khaoz_gpu_device_seed_pipeline_cache` gives it the bytes of an earlier run, once and before the
first pipeline. A driver that refuses them returns `KHAOZ_GPU_REASON_PIPELINE_CACHE_SEED`, and the
device goes on with an empty cache. `khaoz_gpu_device_read_pipeline_cache` reports the adapter identity
that keys a cache file, the size, and the bytes when the caller's buffer holds all of them. A lost
device refuses the read. The caller owns the file, and the library opens none. Both calls run
outside the device mutex, and teardown waits for them. A device that captures compiler statistics
compiles without the cache.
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
updates against earlier reads. Recorded uploads target the current segment and
[may run ahead of their recording](#recorded-uniform-writes). Public buffer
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
managed wrapper logs warnings and errors through the shared pump, which reports a strict
error at creation, submission or wait. The native error count remains available in every armed mode.

Public registration seats the C++ Vulkan backend under `GpuBackendKind.VulkanNative`. It requires the shared native
package at the engine version and reports the RID and both ABI values when its runtime is
unavailable. The C++ backend prelinks its required CoreCLR imports at startup so native library
resolution stays outside the frame path. The headless C++ backend reports `DriverCommandLists=true`,
`DriverConcurrentCreates=false` and completion fences. It reports timestamps when the selected
graphics queue has 1 to 64 valid counter bits and the physical device supplies a finite positive
tick period. A Vulkan recording retains its pools through completion. Resolving uses preallocated
query storage, a nonblocking fence poll and a query read without the Vulkan wait flag.

Product CI tests the driver-free GPU ABI on every RID. A hosted Linux x64 job uses the staged
shipping binary, native test binaries from the qualified Linux build and managed candidate
tests from the product build. The tests run with the Khronos validation layer armed and check
for zero validation errors. The pump's lines would otherwise be discarded, so an armed candidate test
process prints warnings and errors to the console and a failed zero-error check lists the latest ones.
The screen effects fault tests list them the same way. The render jobs upload their TRX files to
keep the failure messages. The wait fixture holds submissions on the CPU until a blocking wait,
an idle call or an explicit test release. A poll sees held work as incomplete regardless of driver
speed. The fixture raises `KE-fixture-early-release` if the library releases a buffer, image, command
pool, command buffer or descriptor set before observing completion of its last submission.
It raises `KE-fixture-held-fence` if the library resets a fence, destroys it or submits more work with it while its
submission is held. That covers both names of `vkQueueSubmit2` and comes before any injected submission failure.

The textured-scene Vulkan proof runs `Golden3D_TexturedMesh` and its bundled-shader companion
on the C++ backend with `KE_VULKAN_TEXTURED_GOLDEN_PROVIDER=candidate`.
Each test pins the adapter, verifies the concrete provider and device and counts validation
errors through device teardown. The lavapipe result gate requires both named passing results
and the corresponding Vulkan evidence in their TRX output. Changes selected by the render segment
require this process. Partial scene scopes can use the verified Linux x64 asset from a
prior four-RID stage when the native inputs match the scope baseline, any Render.Tests changes are
in `Gpu/`, and Render.Tests is the only selected native test or project. The gate always runs
the current managed scene and trace tests. `Test: native-gpu-linux-x64` keeps the TRX result in
`vulkan-textured-results`.

When the run also builds native code, `Test: native-gpu-faults-linux-x64` runs the renderer fault
suite beside it in three parallel parts. Each part uses the staged library and the wait fixture
under lavapipe with sync validation. Each validates its exact required rows and uploads
`vulkan-render-faults-<part>`. `CI passed` requires a successful matrix and checks the TRX from all
three parts. Candidate runs that reuse a native stage skip this matrix.

`Test: native-gpu-sanitized-linux-x64` also runs when native code is built. It builds its
own ASan and UBSan library, repeats the C++ backend test against it and keeps its results in
`vulkan-sanitized-results`. With strict validation the same library then draws real `Scene3D` packets
through both renderers: the paired parity controls, the six combined rows that resolve with ambient
occlusion, the combined point shadow scenario, the character scene and the combined casting skins, both
in each skinning arm. A run without a native build skips the job.

The same job runs the `gpu-driver` CTest roster on the pinned lavapipe driver with ASan, UBSan and
LeakSanitizer. It checks native host-memory leaks across the same resource lifetimes using only
Mesa, LLVM, loader and validation-layer module suppressions. ASan and UBSan stay fatal in the
managed golden. Candidate allocation stacks there include managed runtime frames, so suppressing
those frames could mask native leaks. The golden's Vulkan validation checks for leaked Vulkan
objects at destruction. Host-memory paths reached only through the managed host have no leak check.

### Recorded uniform writes

A recorded write to a uniform buffer moves to the front of its recording if no command recorded before it uses a
byte of its range. Otherwise it stays in its place and ends an open render pass. Every draw reads the same bytes
either way, because nothing ahead of a moved write touches them.

A use is a draw or a dispatch, for each uniform it binds, with the segment, the set's offset, the dynamic offset
and the bound size. Both sides of a buffer copy and a write that stayed in its place are uses too. A set that is
bound without a draw is not, and neither is a moved write. Moved writes keep their order among themselves.
[`uniform_slots`](src/gpu/uniform_slots.hpp) keeps the uses in whole slots of 256 bytes, which can only keep a
write in its place.

- Metal holds the bytes in the recording. Submit copies them into the recording's segment under the state gate,
  before the commit, so a dropped list leaves nothing and a read map shows them only after the submit. The uses
  come from the recording's use list, so a draw pays nothing for them. A write that stays behind a use goes through
  a blit, and partial words through a private byte-copy kernel.
- Vulkan records the copies into a second command buffer of the recording's pool, which the same queue submit runs
  first. One barrier orders them after earlier submissions, one orders the recording after them, and one comes
  between two copies that share a slot. List timestamps don't cover them. A draw appends 16 bytes for each uniform
  range it moves to. The next uniform write marks the slots of that list, or the draw that finds 4096 entries in it.

Without a window more lists can be open than the ring has segments. A Metal submit then waits while submitted work
still uses a range it is about to write. With a window each open recording reserves its segment and has waited for
its last owner at begin, so no submit waits.

| Other use of a uniform buffer | Vulkan | Metal |
| --- | --- | --- |
| Vertex or index | Refused at creation | Allowed. A fetch always reads segment 0, so the buffer's writes never move |
| Structured, read or write | Refused at creation | Refused at creation |
| Indirect | Refused at creation | The flag is accepted, but no call reads arguments from a buffer |
| Staging | Refused by map, which takes plain staging buffers only | The flag adds nothing. A map open at submit refuses the submit |
| Copy to or from another buffer | A use, on segment 0 | A use, on the list's segment |
| Copy to or from a texture | No call takes a buffer | No call takes a buffer |

## Animation area

The `render` domain owns the [animation ABI](include/khaoz/khaoz_animation.h), which evaluates skeletal animation
with no GPU device and no renderer. A skeleton, clip, mask or animator is a token from one process-wide table that
checks kind and generation. A release ends the token at once, and a step that borrowed the contents keeps them.
A replace publishes new contents under the old token.

`khaoz_animation_step_batch` advances and poses any number of players and layer stacks in one call. The caller
holds the clocks and passes them in each step, so the native side owns only scratch and the last pose. A batch is
validated and computed whole before anything is written, so a refusal moves no clock and no animator. A warm step
allocates nothing. Any thread may step an animator, one at a time.

The evaluator keeps the operation order of the .NET runtime's quaternion, vector and matrix code in binary32, with
the fused multiply and add of the calling runtime, and takes `acos` and `sin` from CORE-MATH. A build with `render`
links `khaoz_core_math` whether or not it selects `worlddata`.

The four pose loops are in `pose_passes.cpp`, and the fused form that uses the processor's instruction is in
`pose_passes_fma.cpp`. cl builds that second file slower than C#, so Windows builds it with the pinned clang-cl, as a
sub-build beside the CORE-MATH one, with the floor and the floating point of the cl files. Its FMA code is marked
function by function, and the start asks the processor for FMA and saved AVX registers before it calls in. Without
them the slow fused form runs, with the same bits. Every function in the headers of these loops has internal linkage,
so no copy clang-cl builds can stand in for one that has to run on every processor.

The qualified build holds these rules. The flag audits require precise floating point, no contraction and the static
runtime for both files, and refuse any other forwarded option in the clang-cl sub-build. After a Windows build with
`render`, [`native_pose_object.py`](scripts/native_pose_object.py) reads the symbols of that object with the recipe's
`llvm-objdump`. The object may define its four entry points, the constants whose name is their value and one zero from
the C runtime headers, and may take from elsewhere only the names listed there, each with its reason. Any other public
or weak symbol fails the build, as do thread-safe statics and code that runs when the library loads. Static data stays
inside the object and is allowed. [`native_pdb_lines.py`](scripts/native_pdb_lines.py) then asks DbgHelp for the source
line of each entry point, so a crash inside them resolves through `khaoz_native.pdb`.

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

Pass `KHAOZ_RENDER_RECORD_MEASURE_PASS_TIMINGS` to opt in to CPU timings on `khaoz_render_record`.
`pass_timings` returns nanoseconds for the shadow depth, model, transparents and post groups.
Each group includes the preparation and recording of its active passes. The results exclude record
admission, frame target allocation and publication. With the flag clear the recorder reads no clock
and these fields are zero. The flag sits outside the prepared packet and its digest.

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
matrices across runtimes. A frame whose water dims lit receivers or throws caustics on them supplies the
cluster view too, with or without lights.

A run of a ground mesh draws after all rigid runs in the variant of the output: first the runs of `ground.splat`, then
those of `ground.tile`, `ground.relief` and `ground.relief-hex`, each group in submission order. It shares the instance
stream and the visible spans with the rigid runs. Set 0 is one set of nine shared `model.rigid` rows: the frame, the
point lights and clusters, atmosphere and underwater light. A frame that writes motion takes the motion form of each
program, whose set 2 is the camera's motion alone, so ground that moves by itself writes the motion of the world. Ground
ignores dissolve in the main pass and follows it in the shadow maps. Tile ground needs feature 38 and splat ground
features 37 and 39. Diagnostic kind 64 lists the mesh, the material, the program and the drawn instances of each ground
run of the last record, for a renderer that keeps its uploads. Kind 65 reads back the scene color of the last record at
its internal size, after a multisample resolve and before a temporal one.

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

In a view that writes motion, every skin also reads where it was in the last frame. The pose belongs to its motion key:
the world and the composed bones that the last frame submitted, with the world moved to this frame's render origin. A
skin without a key or without a last pose, one whose last pose has another bone count and every skin of a view without
history use their own pose of this frame, which leaves the motion of the camera. The record decides about the history,
not the preparation.

When the vertex shader deforms, record uploads one 8448-byte slot for each kept skin: the last world and then the bones.
The skins draw with `model.skinned-motion` or `model.skinned-dissolve-motion` and a fourth set of the motion frame and
that slot at a dynamic offset. The buffer holds at least eight slots, and the record results count all it holds, as the
managed renderer uploads. When the CPU deforms, record uploads the last position of each deformed vertex, 12 bytes each,
into a buffer for at least 4096. It is the third vertex stream of `model.cpu-skinned-motion` and
`model.cpu-skinned-dissolve-motion`, whose second set is the motion frame. The positions are deformed while recording,
with the arithmetic of this frame's vertices. Both uploads count as skin bytes. A recorded frame without motion lets go
of both buffers. Diagnostic kinds 28 and 29 return what was uploaded, and kind 30 reads back the motion target of the
last recorded view.

A skin that is stale at prepare never refuses a frame, but an explicit Skinning (34) requirement needs a live one.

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
recording shadows and the lit draws, rigid and skinned. The packet includes nine RGB irradiance coefficients for
directional indirect lighting. For directional mode without an atmosphere, block 6 can carry
authored coefficients even without a sky. Absent or all-zero coefficients in that case select
ambient RGB divided by the constant basis value 0.282095 in coefficient zero. An active
atmosphere preserves zero irradiance. The rigid frame stores the enable flag at byte 1376
and nine padded RGB vectors at byte 1392. Uniform mode clears all 160 bytes.
The atmosphere diagnostics report cumulative static rebuild and sky-view draw counts.
After submitting the frame, a caller can copy the LUTs as packed RGBA16F rows when the last
successful recording had atmosphere enabled. Texel copies require a live device. Size queries
and capacity checks use the recorded metadata.

Render3D writes into a pinned arena that grows at frame boundaries. Prepare returns counts for
blocks, rigid instances and drawn or culled skins. Call `khaoz_render_packet_digest` on demand for
the FNV-1a digest of the blocks in table order. For each block, the digest hashes the 32-bit
little-endian kind and byte size followed by
the payload, including record padding. Offsets, gaps and revisions are excluded. The managed
diagnostic returns null until the current arena contents have prepared successfully. Prepare
packs into reusable staging storage and publishes the frame after packing succeeds. A refusal
preserves any previous prepared frame. Prepare packs the first-frame upload layouts, even when the packet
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
opaque pass clears the scene attachments and draws the rigid instances. The skins follow after the blob shadows.
Both sample the atlas and write the scene's single-sample or multisample attachments. Atmosphere records its LUTs before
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

For single-sample motion of rigid and skinned draws set `QUALITY_MOTION` and supply temporal settings (kind 18).
Set `QUALITY_MOTION_VISIBILITY` on devices with at least five color attachments. Motion occupies
RG16F output 3 and clears both channels to 65504. The optional R8 key visibility output occupies
slot 4 and clears white. Rigid draws use `model.rigid-motion` and skins the motion programs above, with variant
`visibility4` for the fifth attachment. Debug settings (kind 7) with `DEBUG_MOTION_VECTORS` replace the host image after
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
packet. The skinned rows of such a frame go in kind 32 and the bones they point into in kind 33, by the same
rules. Rigid and skinned keys are apart, so one key on a rigid draw and on a skin is no collision, and a stale
mesh key keeps its pose. The primary view and its camera history still come from the last recorded frame. The
key tables and the bones of each frame retain their storage across frames. A successful record with motion off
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
3. Textured billboards, beams, trails, overlay meshes and silhouettes, followed by ground decals, water, depth-tested debug lines and the distortion field.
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

Display fills (block 40, feature 29) and depth-tested lines (block 41, feature 30) carry
28-byte render-relative vertices in submission order. Fills require complete triangles and
depth lines require complete pairs. Prepared images 60 and 61 return those vertex bytes.
The effects ranges are blocks 40 to 59, prepared images 60 to 87, recorded diagnostics
40 to 63 and render or asset refusal reasons 80 to 97.
Empty queues omit their blocks and draws. Depth lines use the jittered matrix and the
internal colour and depth targets after water, before the colour resolve. They test depth
with less-or-equal and leave it intact. Fills draw on the host with the unjittered matrix
before the display lines. Both use the alpha-blended `effects.line` shader.

Display and textured billboards, beams, trails and overlay meshes require the 160-byte effect settings in block 42. Supply the
raw camera forward of the current view. Supply the saved display billboard right and up with
the valid flag once the first additive submission or the first recorded billboard view sets
that basis. The caller keeps it across views until the next Begin. Set reserved lanes to zero.

Display billboards (feature 22) use 48-byte rows in block 43. Rows carry absolute centres, half-size in world units, tint and blend (0 alpha, 1 additive). Additive sprites
draw in submission order, then alpha sprites draw far to near using absolute camera depth.
Equal depths keep submission order. NaN depths sort first. The camera basis stays fixed across
views after its first use in a Begin, including when an additive submission captures it early.
Native expands the sorted rows after rebasing. Prepared image 62 contains the resulting 36-byte
vertices in draw order. The draws use the host target and the unjittered display matrix after
display lines, with fog evaluated per blend.

Textured billboards (feature 23) use 64-byte rows in block 48. The absolute centre, half-size,
UV rectangle, tint and keyed texture describe one sprite. Native sorts both blends by depth,
then groups consecutive equal texture and blend pairs. Prepared images 66 and 67 hold the
36-byte vertices and the runs. Each live run samples its texture with the linear sampler and
uses the current view's fog and billboard basis. The draws use the model target after the
opaque copy with the same depth and attachment rules as beams. A stale key skips its run.
A cached set that names an unloaded texture leaves at the next successful record, including
a view with no billboards, or when the asset retires. Refusal 83 puts the zero-based billboard
row in `descriptor_value`, the minimum texture key in `expected` and the supplied key in `actual`.

Beams (feature 24) use 96-byte rows in block 44 for their two absolute endpoints, full width
in world units, colours, shape and animation. The shape lanes carry core fraction of the
half-width, glow falloff exponent, end taper fraction of length and zero. The animation lanes
carry pulse speed in radians per second, pulse amplitude fraction, scroll speed in cycles per
second and zero. Native rebases the ends and skips rows that become
degenerate. Image 63 contains the resulting 84-byte vertices. The additive beam pass draws to
the model colour after the temporal opaque copy, testing depth and preserving every other
attachment. The pipeline uses the motion shader when the model target has motion.

Trails (feature 25) use 32-byte style rows in block 45 and 32-byte samples in block 46. Each style
names a contiguous range of at least two samples and a blend (0 alpha, 1 additive). Each sample
carries its absolute position, half-width in world units, facing and alpha. Native rebases before building corners from neighbouring samples
and emits additive strips before alpha strips. Image 64 returns the 40-byte vertices in draw order.
The passes share the beam depth and attachment rules, and use each blend's fog uniform.
Refusal 82 puts the zero-based style row in `descriptor_value`. For too few samples,
`expected` is the minimum and `actual` is the supplied sample count. When all styles would
exceed capacity, they are the remaining capacity and the number of segments requested by that row.

Overlay meshes (feature 26) use 72-byte rows in block 47 for the mesh key and absolute
world transform. They sort by absolute view depth, far to near, with submission order for
ties. Prepared image 65 contains a 256-byte slot per sorted row. Its first 128 bytes carry the
clip-corrected raster matrix and the world matrix with render-relative translation. A stale
mesh keeps its slot and is skipped. Each live mesh records one indexed alpha draw after trails
with the same depth and attachment rules, including the motion variant.

Particles (feature 20) use 112-byte rows in block 49 and the effect settings in block 42.
The settings carry a fresh right and up, the inverse of the jittered raster matrix before clip
correction, soft fade distance and the full-quality flag. The particle pass runs after water
and before depth lines. It tests hardware depth without writing it and samples the resolved
linear depth for soft fades, including at 4x MSAA. Prepared images 68, 69 and 70 contain the
96-byte instances, the 192-byte frame uniform and the draw runs. Native sorts by absolute
view depth, with equal depths in submission order, then rebases the positions. The facade
adds the recorded sprite count to the frame instance count. Runs combine only adjacent
instances with the same atlas and motion-sheet keys. Zero selects a neutral texture. An
unloaded key also selects the neutral texture and leaves the instance's flipbook playback
intact. Sets name both keys and the resolved depth target. A successful record drops sets
naming unpublished textures or replaced depth targets even while the queue is empty. An
asset release also drops the sets that still name its image.

The particle row carries the absolute centre, size, velocity, rotation, tint, shape and
fade lanes. An active flipbook specifies positive row and column counts, two texture caller
keys, frame, motion strength and the loop and UV flip flags. Native wraps or clamps the frame
and packs the motion strength to 1/64 steps with ties to even. Without a motion key, strength is
zero. Refusals 84 and 85 identify the zero-based particle row in `descriptor_value`. Reason 84
reports the violated grid bound and supplied dimension in `expected` and `actual`. Reason 85
reports the largest allowed key and supplied key.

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

Silhouette rows (kind 37) are 96 bytes in queue order: a mesh key, an absolute transform, the color and the width
in metres. Silhouettes (27) needs at least one row. Each row owns a 256-byte slot (image kind 43) with the jittered
raster view-projection and the transform relative to the render origin. A row with the interior flag also carries the
window of the cut there, which applies to the pushed out position. A row whose mesh is gone keeps its slot and
draws nothing. Record uploads the slots once, into a buffer that at least doubles when it grows.

The hulls draw in queue order after the opaque copy of a resolving frame, so the resolve sees them as transparent
content, and before depth and normals resolve. `outline.silhouette` pushes each vertex along the welded normal of its
mesh and culls front faces, which leaves a rim around the model that wrote the depth. A frame that writes motion uses
`outline.silhouette-motion`. The draws blend over scene color, test depth without writing it and leave every other
attachment as the opaque pass wrote it, so the pixels of a rim keep the motion of what is behind it. Any transparent
draw on the model targets builds its pipeline through the same helper. The managed renderer profiles this stage as
`effects.silhouettes`.

A target outline takes two blocks, and a third for the poses of skinned parts. Group rows (kind 38) are 40 bytes: the
color, the width in display pixels, what hides the border, the range of its parts and the base 2 logarithm of how far
the internal image exceeds the displayed one, which the producer takes so that it matches .NET bit for bit. Part rows
(kind 39) are 120 bytes: a mesh key, a transform with the exact integer anchor of a rigid row, the dissolve pair, the
kind of mesh, the interior flag of a rigid part and the bones of a skinned one. Prepare refuses a range that ends
outside the part rows with `OUTLINE_PART_RANGE` and names the group. Groups can share parts. Each takes a slot of its own
for every part, and a pose for every skin of them that draws. The first group whose slots, poses or deformed vertices no
longer fit their buffer is refused with `BLOCK_COUNT`, and so is the first skin, in view or casting, whose pose slot or
deformed vertices do not fit.

The outline bones (kind 60) are 64-byte matrices, composed like those of the bone palette. They are a stream of their
own, because an outline keeps the pose its caller gave it, which can differ from the pose of the body, and needs no
body at all. A skinned part names its range. Prepare refuses a part whose bone count is not that of its mesh, or whose
range ends outside the stream, with `OUTLINE_PART_BONES` and names the part. It reads neither the count nor the range
of a part that draws nothing, because the managed renderer drops such a part before it reads the pose. The skinning
settings (kind 27) choose the arm of a frame for its skins and its outlines together, so they travel with either.

TargetOutlines (28) needs at least one part, and refuses an occlusion value or a kind of part that the header does not
name. A part whose mesh is gone or that has dissolved completely draws nothing, and a group left without a part costs
nothing. The parts that draw take consecutive 256-byte slots (image kind 44) in submission order, with the unjittered
view-projection, because the border goes over the resolved image, and with the window of the interior cut on a part that
has the flag. Each group that draws has a 48-byte composite
uniform (kind 45). Record uploads the slots and the poses once, before the first mask.

With GPU skinning each skinned part that draws takes the next 8192-byte palette (image kind 46), whatever slot its
part has: its bones, then identities. A vertex that names a bone past its mesh therefore stays at rest, which the
palettes of drawn skins do not promise. With CPU skinning prepare deforms the parts into one stream (image kind 49),
and each draws from its first vertex. A bone past the mesh is an identity there too, where the managed renderer
throws, and a bone past `KHAOZ_RENDER_MAX_SKIN_BONES` refuses the record with `SKIN_BONE_INDEX`. The palettes grow
from four slots and the stream from 256 vertices, both at least doubling, and a refused record keeps the buffers it
found.

The outlines draw after the blit and the debug view and before the lines, one group after another into the same masks.
`outline.rigid-full` writes the union of the parts into an R8 image with a depth of its own, and ignores partial
dissolve. `outline.rigid-visible` then draws the parts again against the depth of the scene, which it only tests, and
writes what stays visible and how far away it is. A group nothing hides skips that draw. A part with a palette draws
through `outline.skinned-full` and `outline.skinned-visible` instead, and deformed vertices through the rigid
programs, so one group can mix them in any order. A part whose material cuts out samples its albedo, any other a white
texel. `outline.composite` blends the border over the host target from both masks and the resolved depth. With MSAA
each mask has a multisampled twin and resolves. The coverage images carry mip levels where scene color does, and the
logarithm picks the level that is as fine as the display.

The masks belong to the frame targets, at the internal size and sample count. The first group that draws makes them, a
frame without an outline never does, and they leave with the targets. Diagnostic kinds 31, 38 and 39 read back the
coverage, the visible coverage and the visible depth that the last group of the record left. The managed renderer
profiles these stages as `outline.uploads`, `outline.mask`, `outline.mask-resolve`, `outline.mask-mips`,
`outline.visible-mask`, `outline.visible-resolve`, `outline.visible-mips` and `outline.composite`.

Water settings (kind 28) name the parts of the water system a frame uses and carry what its planes
share: the inverse of the jittered raster view-projection before clip correction, the unnormalized key
light direction, the reflected sky palette with up to eight discs and the ocean sampling frame. The
palette travels here because environment settings carry it only for a Sky background, and water reflects
it over any background. Look rows (kind 29) hold one distinct look each, with its overrides applied, and
the row index is the look number. A look that lights the water column also carries the extinction,
scattering and albedo derived from its color and clarity, so that fit has one implementation, in
Render3D. It also says whether its bodies dim the key light on the lit receivers inside them, and how far
the shadow of a caster widens per metre under water. Plane rows (kind 30) keep queue order, absolute centres
and the absolute floor of the body. A plane without a floor says so in a flag of its own. Each names its look and, when it
draws through the focused grid, a row of focus axes (kind 31) with 97 line positions per axis relative
to the render origin. A plane on the clipmap grid carries its level count instead, and the settings
carry the cell size, ring size and geomorph band all planes share. A frame with a plane whose look has FFT waves
names the spectrum of its sea there and carries the choppiness, the water depth and the gain, bias and dissipation
of the foam. A plane with an optics field names a row
of bindings (kind 35), which holds the key of the field, the absolute corner and reference height of the
rectangle it covers and its size. The producer computes the axes, the
level counts, the angles and the palette, because their powers, logarithms, sines and cosines must match
.NET bit for bit. A bathymetry row (kind 34) names the depth field under the whole view by its key and carries
its absolute rectangle. A look also carries its caustic opt-in and strength. A frame with a body that takes part in
the caustics, which needs both and procedural waves, sends the inverse of the unjittered view-projection before clip
correction (kind 36) and says whether there is one, because .NET inverts a matrix along another path on x64 than
on arm64. Prepare refuses a plane that names a missing row with `WATER_ROW`, more than eight
reflected discs with `WATER_DISC_COUNT`, more than ten levels with `WATER_LEVEL_COUNT`, and more planes
than a 32-bit buffer size can name at their largest grid with `BLOCK_COUNT`. A bounded surface that names a missing
look is refused with `WATER_ROW` too, and more of them than a 32-bit slot buffer can hold behind the planes with
`BLOCK_COUNT`.

Water (19) needs at least one plane or bounded surface, and `WATER_PLANES`, `WATER_CLIPMAP`,
`WATER_COLUMN_LIGHT`, `WATER_OPTICS`, `WATER_BATHYMETRY`, `WATER_VOLUMES`, `WATER_CAUSTICS`, `WATER_OCEAN` and
`WATER_BOUNDED` as its only parts. Planes need `WATER_PLANES` and bounded surfaces `WATER_BOUNDED`. A body whose look
has FFT waves needs `WATER_OCEAN`, and a plane with them needs either focus axes or clipmap levels, as one with a
swell does. The looks of the planes alone decide which bodies dim their receivers and which throw caustics, so
`WATER_VOLUMES` and `WATER_CAUSTICS` ask for nothing more. Packing subtracts the render origin, skips each plane whose box,
grown by the reach of its swell, lies outside the unjittered frustum, and writes one 1280-byte slot per queued
plane, zero for a skipped one. An ocean plane is never skipped, because nothing bounds its waves. A flat plane becomes a quad and a displaced one a 97 by 97 grid or the rings of
a clipmap. Quads and focused grids take compact slices of their own vertex buffers, while the slot keeps the
queue index.

Every slot also carries the bathymetry's corner, reciprocal size and texel spacing, with the resolution of the
live asset. The corner stays absolute, because the shader adds the render origin back before it looks up a depth.
The rectangle of an optics field moves with the render origin, like the plane, and takes its mode and extent from
the live asset.
Shoaling and surf read the field only over the FFT ocean, so procedural water draws the same with and without
one. The slot of an ocean plane also carries the tile, the slope variance and the mean wave number of each cascade,
the number of the smallest map level, and the depth its waves break in, which is the significant height over the
breaker index. A procedural plane beside it has zeros there and reads no map. A bathymetry key without a live field counts as none. A plane whose optics key has none is not drawn, both
when it was gone at prepare and when it goes before the record. Render3D refuses that frame earlier, with the
exception the managed renderer throws.

A bounded surface row (kind 61) names a flat mesh and draws inside the domain that mesh holds. It carries the key of
the mesh, its look, the matrix from mesh space to render-relative space, the inverse as .NET computed it, and the still height of its water. Its uniform slot follows the slots of all queued planes, the unseen
ones included. Its two matrices take a 256-byte slot of an image of their own (kind 50), of which the shader reads 128
bytes. A surface counts as a plane does for the ocean, the bathymetry and the color copy of column light. It is no body
that dims or lights receivers, and it has no optics field.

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
vertex. Both read the scene depth or a bilinear optics field. `water.triangle` and `water.clipmap-triangle`
have the same vertices and read a triangle field. Each program is created for the first frame that draws a
plane through it. Planes draw in queue order, and the slot is a dynamic uniform, so planes share one set for
each program and optics field. A field's set leaves with the release of the field, or before that with the first
record in which no queued plane names it, and all sets are replaced when a row they share changes. The sets take the
frame, cascade and atmosphere rows of the rigid set once every pass has published them. They bind the bathymetry when
the view has one, the ocean map when it has ocean water, and black one-texel textures for the parts that are off.
`scene_draw_count` rises by one when any plane is queued, as the managed renderer counts the pass, and
`recorded_draw_count` by one per plane the view reaches. Both rise by one per bounded surface.

Bounded surfaces draw after every plane, in queue order, through `water.bounded`. It reads the position of the 64-byte
model vertex and discards what lies outside the triangles of the domain. Nothing culls them. Set 1 names the buffer of
the transforms and the domain, once per mesh, and the slot of the surface is its dynamic offset. A frame looks the set up
once for each mesh, because that search passes every set of the renderer, however many surfaces show the mesh. The set
leaves with the release of the mesh, or before that with the first record in which no surface names it. So a pool that
was drawn gives its domain back with its reservation, also when no view follows. A surface whose key has no live mesh or
whose mesh has no domain is not drawn, and the ones behind it keep their slots.

A look that lights the column composites the bed itself, so it reads scene color while it draws into it.
Directly before the water pass, a frame with such a plane or bounded surface copies the scene color, whether or not
the view reaches the plane. With MSAA that is a resolve into the single-sample scene color that preserves
the multisampled source, which the water still draws into and the final resolve overwrites. Otherwise it
is a copy of the base level into `water.column-color`, a one-level image of the scene format and
internal size. The copy belongs to the frame targets, is replaced with them, and leaves with the first
recorded frame that has no such water. It holds the ground decals, which the opaque copy of a resolving
frame does not. The column also reads the cascade atlas and the frame block, whose shadow strength is
zero without a shadow map. Its noise phase is the frame index modulo 64 on a resolving frame and zero on
any other. Recorded diagnostic 24 holds the number of planes, seen or not, and bounded surfaces that light the
column, and which of the two copies ran. A view without either has none.

Directly before the water pass, a view with ocean water evolves its sea in the same command list, whether or not
a plane of it is in view. The list writes the parameter block for the frame's own effect time, dispatches `ocean.row` and
then `ocean.column`, and the water of the frame reads the result. The GPU library orders the two dispatches and the
draws, so the ocean needs no list of its own and nothing ever waits for it. `LastWaterStats` therefore never reports a
stall. The work buffer, the foam, the RGBA16F map with two layers per cascade and the two kernels belong to one shape:
points per side, cascades and whether `WATER_CLIPMAP` asks for the smaller levels, which bounded water reads too.
Those live in a second image, because a storage binding covers one level, and the base levels are copied into it before
the chain is made. A new shape creates
all of it first, starts without foam and replaces the old one when its record succeeds. A new spectrum of the same
shape gets a set of its own and keeps the foam. A view without an ocean keeps everything, and a renderer that never
sees one creates none of it.

The foam grows by the time since the last recorded ocean, at most 0.1 seconds. A step back, a pause and a step that is
no number count as zero. A view that is dropped or refused leaves that time where it was. The foam is written in place,
so a host that submits the list of a refused record has grown it by one step, and the next record grows it by its own
step from there. That is accepted. The map and its levels are written again by every record, so nothing else remains
of such a list. Recorded diagnostic 36 copies the image the water samples, each layer with its levels in turn, and 37
the foam, one float per texel of each cascade. A record whose spectrum key has no live spectrum of the packed shape is
refused with `KHAOZ_ASSETS_REASON_STALE`.

A larger slot buffer, new clipmap buffers and the grids in them replace the kept ones only after a successful
record, and the sets of every water program that name the old slot buffer leave with it. A refused record forgets
each kept slice it had already written, because the host can still submit its command list. The cascade atlas,
the static rows of the point shadow atlas and the static atmosphere tables follow the same rule. Recorded
diagnostics 21 to 23 hold the number of grids a view with water built and, for a renderer that keeps its
uploads, their vertex and index bytes. A view without water has none of the three.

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

Record creates the images, uniform, framebuffers, sets and pipelines before any pass prepares. These include the
pipelines of both skinning arms, queued skins or not, so a skin that walks in cannot end the occlusion. If the GPU refuses one, the frame records the ordinary opaque output. Its reset reason, motion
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

Every body whose look has underwater sunlight, lights the column or throws caustics becomes a 48-byte record in queue order,
also when its floor stands at its surface. Column light brings its extinction, and any other look its absorption.
The first 4096 bodies count and the rest are reported as dropped. The records are binned into the camera
grid of the lights, which is prepared once for both. Binding 15 of set 0 holds a count for each cluster, 32
record numbers for each cluster and the records, 652,816 bytes with the caustic window at the end. The used prefix is uploaded with the clusters of the lights, and only by a frame with bodies. A cluster
above 32 bodies stores 255 and no numbers, and its fragments scan every record. The number of records stands in the
last word of the cluster camera in the frame block, and at zero no shader reads the buffer, so what an
earlier frame left in it does not matter. A frame with bodies keeps the grid when its lights cannot be assigned.
Without the inverse there is no grid and no body dims anything. The producer's fused policy, the order of
every operation and what its minimum and maximum do with a NaN decide which clusters hold a body, so
[`water_volume_bounds.cpp`](src/render/water_volume_bounds.cpp) follows the managed builder step by step.

Prepare plans the caustics of a view as [Water caustics](../docs/RENDER-PIPELINE.md#water-caustics) describes them. The
plan takes the inverse from the packet and repeats every other operation of the managed
one in its order of single and double precision. Two bodies share a look when they name the same row, so two rows with
equal values stay two looks. A sun at or below the horizon, a rectangle that is empty or not finite and a strength of
zero leave the counts and take the layers away.
Packed images 47 and 48 hold a 256-byte slot for each body with a layer and the 12-byte corners of its patches, slice by
slice. They have the bytes this view uses and no spare capacity.

A record of a view with such a body runs one pass between the point shadows and the cluster upload. It sizes the field
and map atlases for every body that takes part, whether or not the window or the sun reaches it, to one, two or four
layers. They never shrink. Larger atlases, the slot and instance buffers and the sets are created first, and they
replace the recorded ones when the record succeeds. The new map takes binding 16 of set 0 before the lit sets are
built. A refused record puts the last row back and binds it to the lit sets again, so the larger atlases leave with it,
and the next record tries again. The recorded atlases stay. When the refused record had begun to draw over them, their
texels can no longer be read back, because the host can submit its list.
The pass uploads both images, clears the field to zero and draws a quad per body, then clears the map to one and draws a
quad and the patches of each body. A scissor keeps each draw in its layer. `scene_draw_count` and `recorded_draw_count`
rise by three per body with a layer. The programs `water.caustic-field`, `water.caustic-subtract` and
`water.caustic-sheet` are created for the first body that gets one, and a view without a body that takes part creates
and draws nothing.
The record of a body with a layer carries the number of the layer plus one and the depth of its deepest slice. The
corner of the window, its reciprocal extent and the number of layers the atlas holds go up as the last four words of the
buffer, after an image with records and only when a body got a layer. A lit fragment reads them only through a record
with a layer, so words an earlier frame left there do not matter.
Recorded diagnostic 33 holds the counts and those four words, for any view with an opt-in. Diagnostics 34 and 35 copy the field and the map as
packed RGBA16F rows once a record has drawn them, also after a view that drew none, but not after a refused view that
drew over them.

An interior cut row (kind 62) names an interior field by its key and carries where it lies: the render-relative corner of
its window, the cells per metre, the render-relative height of code zero and the codes per metre. The cells per side come
from the field, so no packet describes a window without one. Which instances the cut applies to is a flag of their rows,
which Render3D sets only where the bounds of a mesh can reach an interior.

The first pass of a frame owns row 14 of set 0. It publishes the field of the frame there, or the texel that cuts nothing,
before any pass builds a set that reads the row, and a refused record puts the recorded row back. The window takes bytes
1344 to 1375 of the frame block. A key without a live field leaves it zero, and so do a window that is not finite and a
field that is released between the preparation and the record. No shader therefore reads a window without its field.
The cascades, the point faces, the silhouettes and the outlines read the field through a set of their own and the window
from their own uniform slots. They build that set after every pass has published its rows, and one that names a replaced
field leaves with the first record of the next one, also when its pass sits that record out.
Neither shadow map can see from its casters that another field cuts them. The owner of the row counts the fields that took
it, the cascades draw again when that count moved and report changed caster data, and the point pass mixes it into the
signature of each light.

A foliage draw row (kind 71) is 56 bytes: the key of a batch, one of its patches, how many plants of the patch can show,
the uniform row of its submission, and the absolute bounds and radius the camera culls it by. Render3D picks the patches and
the counts, because it keeps the placements the thinning reads. The rows stand in submission order. A uniform row (kind 70)
holds the 288 bytes of one submission: its fades, wind and interactors, the pixel scale, and the same of the frame before.
Render3D finishes all of it, because that state rolls with the submissions and views that Render3D counts. Caster rows
(kind 72) look like draw rows and name the patches that cast, in view or not. Prepare refuses a uniform row that is missing
with `FOLIAGE_SLOT`, a patch past the table of its batch with `FOLIAGE_PATCH`, a count of zero or past its patch with
`FOLIAGE_COUNT`, a caster row whose patch casts nothing with `FOLIAGE_CASTER`, and a row whose anchored flag says otherwise
than its batch with `FOLIAGE_ANCHOR`, and names the row. It skips a row whose batch is gone, which can happen after the
submission.

Prepare keeps the draw rows whose sphere meets the camera volume (image kind 89), all of them
under the unculled flag, and gives each uniform row a 512-byte slot (image kind 88) aligned to the
renderer's 256-byte dynamic uniform offset boundary.

A frame with a row in view or a caster row whose batch and mesh still stand uploads the whole slot buffer once, before any
pass that draws plants. The buffer starts at four slots and at least doubles when it grows, and a refused record keeps the
one it found. When the frame has no history to read, each slot repeats its own submission as the one before, so no plant
reports motion. The plants draw over the targets of the opaque pass, after its rigid meshes and the ground and before the
blobs and skins, one draw a row. A mesh without maps, cutoff and tangents takes `foliage.opaque`, whose set 0 leaves the
material out, and any other takes `foliage.lit`. Both have a form that writes motion, with the block of the last view at
set 2, and forms for the ambient target. `foliage.lit` declares the interior field and never cuts by it, so plants stand
inside a cut in both renderers.

The plants of a batch with an anchor are relative to it and draw with `foliage.prepared-opaque` and
`foliage.prepared-lit`, which take the block of the anchor behind the sets of the plain ones. Batches of both kinds can
follow each other in any order. The block holds the anchor from the render origin, subtracted in double and rounded once,
and then the anchor itself. A record writes it once for each batch it draws or casts, before the first pass that reads it.
Every record writes its own, a later view of the same frame included, because a uniform buffer has a segment for each
submission in flight and a second one would read an old one. Diagnostic 76 holds the blocks a record wrote.

Recorded diagnostic 68 counts the patches, plants, triangles and uploaded bytes. A batch placed in the scene goes up while
the first view that submits it is prepared, and the first record with a row of it in view or casting names its bytes,
because the managed renderer uploads it there. A refused record leaves them to the next one. A staged batch counts none
there, because its host counted the bytes of every write. Diagnostics 69 and 70 hold the uploaded slots and
one row a draw.

The casting patches draw into the cascades after the rigid casters of all cascades and before the skins the vertex shader
deforms, in submission order, whether the camera sees them or not. A patch stays out of a cascade that its bounds miss.
The near plane does not count, because a caster in front of it is clamped onto it. `foliage.cascade` culls front faces, and
`foliage.cascade-cutout` culls nothing and takes the albedo of a mesh that cuts out its shadow. Both read the submission,
so a blade casts with the wind, lean and thinning it is drawn with, and a slot per cascade with 144 bytes: the light, the
camera and the render origin. The camera is in there because it decides how small a blade has to be for its wind to stop.
Anchored plants cast with `foliage.prepared-cascade` and its cutout form, with the anchor at set 3. The solid form has no
binding at set 2, and the pass empties that slot for it.

Wind changes plants without a trace in the caster signature. The atlas is therefore drawn again in every view with a
casting patch, and once more in the view after the last one left. As with skins, only a successful record moves that state.

A lamp sees the casting plants where they were planted, as rigid casters. The create call of a batch keeps their
transforms, so nothing about them crosses with a packet. A still row is keyed after its rigid casters by the mesh and the
exact transform of each plant the light reaches. Wind, walkers and motion therefore leave it alone, and a density that
shows another number of them does not. The mesh counts by its token, so a key that moved to another mesh draws the row
again. Rigid casters count by their key alone. Each patch counts once with the longest range that was submitted. In a face the plants
follow the rigid spans and precede the skins, with the program of solid casters, and neighbours of one mesh share a draw.
They never count as movers, so a transient row holds none.

The plants of a batch take 128 bytes each in one buffer of their own, relative to the render origin. It is made and
written in the first record that draws a point row while the batch casts, and dropped with the batch. It is written again
when the origin moved, when a mesh came after its batch and its plants take their room, and after a record that wrote it
was refused. A plant whose mesh is not there yet takes no room. Anchored plants need none of this. `foliage.prepared-point` draws them
from the buffer of their batch, with the anchor at set 1, so their runs count plants of the batch. Their still rows are
keyed by the transform from the anchor and the anchor, never by the sum, and a render origin that moves changes neither. Refusing the buffer, like any other resource of the casting
plants, refuses the record as the managed renderer does, and the maps and what is known about them stay. The index that finds the casters near a light holds plants and rigid casters. It buckets them by the 8 metre column
they stand in, in one pass over all of them, and a light only looks into the columns it reaches.

Recorded diagnostic 71 counts what cast. 72 and 73 hold the cascade slots and one row a draw, 74 the plants written for
the lamps and 75 the runs they drew. A batch with an anchor adds nothing to 74.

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
also needs the face pipelines of every cast kind, rigid and skinned, the uniform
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
The model, instance and post images reuse capacity across frames. Both C++ GPU backends
use identity clip correction, with Vulkan's negative-height viewport matching Metal's clip Y.

`khaoz_render_copy_recorded_diagnostics` reads a kind from the last successful record on the
creating thread. A null destination and zero capacity query the size. A known kind with no payload
in that record has size zero. The kinds that copy an upload have none unless the description of the renderer asks for
them with `KHAOZ_RENDER_RENDERER_KEEPS_UPLOADS`. These are the shadow uploads (2, 3, 8, 9 and 10), the clipmap grids
(22 and 23), the skin slots (25 and 26), the last poses (28 and 29) and the foliage (69, 70 and 72 to 76). Render3D asks
for its paired tests only, so a frame of a game copies none of them. The other values have a fixed size, and a record
allocates nothing for them.
Before any successful record the call reports `FRAME_NOT_RECORDED`.
After recording it refuses unknown kinds, and a short destination reports the requested kind and
the required and supplied byte counts. The scene raster sample count is one little-endian
`uint32_t` from the target generation used by the last successful record. Point cluster diagnostics
report the submitted count, stored or accepted references, overflow count, projection and depth
range. The prepared point image kinds expose the record bytes and padded cluster prefix.
Water volume diagnostics (kind 32) report the kept and dropped records, the stored references and the clusters
that overflowed, all zero without a body. Prepared image kind 42 is the uploaded prefix.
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

A mesh of `ground.splat` is terrain, with or without its material. It casts into the cascades and the point faces only when
block 4 sets `terrain_casts_shadows`, which counts for the point faces also when the block asks for no key shadow. A change
of it redraws the cascade atlas and every kept face that terrain touches. Every other mesh casts whatever it says, tile
ground included.
A rigid caster is opted out, solid, dissolving or dissolving with an inverted shadow. A dissolve threshold, a
complement or the row's interior flag makes it dissolving. The signature compares that kind with the uploaded
threshold, complement and flag, and a caster span ends where the kind changes. A solid mesh draws with
`shadow.cascade`, `shadow.cascade-dissolve` or `shadow.cascade-dissolve-inverted` and culls front faces. A mesh
that cuts out its shadow draws with `shadow.cascade-cutout`, or `shadow.cascade-cutout-inverted` when its shadow
is inverted, and culls nothing. The cutout programs evaluate the dissolve too. The dissolving programs read the
render origin and the noise scale from their cascade's uniform slot, so a wide cascade gets coarser noise. The
first span of a kind creates its pipeline while the frame is prepared, so a refusal there refuses the record and
leaves the atlas for the next frame.
The recorder publishes the reuse state after the entire recording succeeds, so a refused
recording leaves its depth work pending for the retry.
The rigid receiver consumes bindings 7 and 8 and the shadow tail of the model frame upload.
Recorded diagnostics expose the pass decision, per-cascade workload, the two shadow upload images on request and the
texels of the atlas, which are read back between frames.

Binding a framebuffer uses its full viewport. Scissor rectangles constrain draws within it.
The fence probe is nonblocking. An unsignaled result can mean a pending fence or a busy device gate.
A device drain waits on submitted work and returns the GPU ABI's completion result. A fence-specific
blocking wait requires GPU ABI support.
The explicit frame-boundary operation follows GPU ABI support, which covers Vulkan and, on Metal, a device
with a window surface.
Readback takes the source description from the caller. Submit writes to the single-sample source before
calling it between recordings. The helper copies to staging textures and returns packed top-left-origin rows, each
array layer in turn from its base level down. A buffer comes back as its bytes.

The opaque, ground and shadow passes share one lookup per packed rigid mesh at the start of a recording.
Shadow preparation reads the geometry, cutoff and albedo from that lookup. The recorder takes the current
material and ground sets after the active passes publish their shared rows and the store refreshes the sets.
The packet's asset generation still applies, and every recording resolves the meshes again.

The `assets` ABI area mirrors textures, materials, rigid and skinned meshes, texture arrays, ground materials, grade
looks, optics fields, bathymetries, ocean spectra, interior fields and foliage batches into the renderer.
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

An optics field holds the R32F texels of a bilinear depth lattice or of a packed triangle atlas, with its
extent and its mode. A bathymetry holds a square of RGBA16F texels with metres of depth in red. Every side
is 2 to 1024 texels. Render3D builds and checks both payloads, and native never reads a texel. One key
can name a field of each kind. An optics key is the slot and generation of the public handle. A bathymetry
key is a number for its object and the object's revision, because two fresh objects both stand at revision 1.
Neither field changes once it exists. An edited or replaced bathymetry is a new asset, so its upload never
waits for the device, and the old one retires after the first record that carried the new one. Unpublishing
drops the key at once and keeps the texture until the host releases its token.

An ocean spectrum holds the initial amplitudes of one to three cascades of 32, 64, 128 or 256 wave numbers a side,
with the tile, slope variance and mean wave number of each and the significant height of the whole sea. Render3D bakes
it, because its powers, exponentials and logarithms belong to .NET, and only when a value of the sea state it depends on
changes. Its key is a hash of those values. It is uploaded, replaced and retired as a bathymetry is.

An interior field holds the RGBA8 texels of a square of 1 to 4096 cells a side, one packed floor and top a cell. Render3D
packs them, and nothing in the call says who did. Its key is the version of the managed field, which counts every field of
the process. It is uploaded, replaced and retired as a bathymetry is, and a recorded view without a field retires the last
one too, because the managed renderer frees it there.

A foliage batch holds the packed 96-byte plants of one batch and the table of its patches. A patch names a mesh key, a
range of plants, their bounds, the range of their roots, the heights their motion depends on, and whether they cast. One
call hands over the whole batch, and nothing in it says who packed the bytes. Native keeps the order and refuses a range
past the plants, an empty patch, a value that is not finite, and casting patches that share a plant or do not ascend.
The key is a number the scene gives its batches in turn.
A batch can stand at an anchor of three whole coordinates in metres. A flag says so, its plants are then relative to the
anchor, and a batch without the flag that states one is refused. The block of 256 bytes that tells the anchor to the
shaders and the set that binds it leave with the batch.
Render3D creates a placed batch while it prepares the first view that submits it, and lets its own copy go then. The GPU
buffer and the rest transforms of the casting plants are the only copies from there. The spheres of the casting plants and
their rows for the lamps come from those transforms in a later record, once their meshes are there. A placed batch
the device has no room for keeps the copy of Render3D, stays out of the frame with a logged error and is tried again by
the next view. Unpublishing drops the key at once and keeps the plants until the host releases the token. A record
finds only meshes, skins and foliage batches that stood when its frame was prepared, so a key that moved to another one
in between draws nothing. What was staged stands from its publication, however long ago it was begun, and draws as what a
create call made, so features 36 (foliage) and 47 (progressive upload) refuse no frame.

A rigid mesh takes one water domain, which `khaoz_assets_mesh_attach_water_domain` uploads into a structured buffer
beside its streams. It has no kind, key or token of its own and leaves with the mesh. Native checks the size, the header
and the triangle count, and Render3D checks the points. A second domain is refused with `DUPLICATE_KEY`, and a domain
the device refuses leaves the mesh as it was.

A texture, a texture array, a material that glows, a ground material, a rigid mesh of any program and a foliage batch can
also be made over many frames. `khaoz_assets_staged_begin` takes the
descriptor of the create call with null streams and makes every buffer and image at once, so a device without room refuses
there. `khaoz_assets_staged_write` writes the next bytes of one stream, front to back, and refuses a range that starts
anywhere else. The host keeps the budgets and picks the size of each range. A texture without smaller levels is an ordinary
one after its last texel. The levels of the others come from a transfer: `khaoz_assets_staged_submit` generates them for a
list of written textures and signals a fence, and `khaoz_assets_staged_ready` polls it without waiting.
A texture array takes its layers in turn, each with every level from the base down, and is an ordinary one after its last texel.
`khaoz_assets_staged_publish` gives a mesh its key and its material, a material its textures, a ground material its key
and its arrays, and a foliage batch its key. What is refused there keeps its written bytes for the next try. A foliage batch
hands over its patches at the start, takes its plants as they come, each held to finite values, and counts no instance
upload in a frame, because the host already counted the bytes of each update. A stream that is not finished is
refused with `INCOMPLETE`, which names the stream and both byte counts. The bounds of a mesh come from its written
vertices, bit for bit as in the create call. Until then no frame, material or mesh can name the asset. A cancel is an
ordinary release, which the host defers past the submissions that wrote it. `khaoz_assets_stream_read` copies a stream of a
rigid mesh, the plants of a published foliage batch or the levels of a texture back, whichever way it was made.

A texture array holds RGBA8 layers of one size with a level count of its own. The caller supplies every level of
every layer, layer by layer from the base level down, or the base level of each alone, and then a setup list generates the
others. An array of one layer is still an array to the shaders. `khaoz_assets_ground_read` copies an array back in the order it was
given, or the params of a ground material. `khaoz_assets_texture_array_read_level` copies one level of one layer.

A ground material belongs to a family, which decides its arrays, the size of its params block and its binding sets, so
nothing is read out of the other fields. `KHAOZ_ASSETS_FAMILY_TILE` takes an albedo array and 2,080 bytes for
`ground.tile`. `KHAOZ_ASSETS_FAMILY_RELIEF` takes an albedo and a surface array and 4,144 bytes for the relief programs,
whose block starts with the tile one, so it serves `ground.tile` too. `KHAOZ_ASSETS_FAMILY_SPLAT` takes an albedo and a
normal array of exactly five layers and 112 bytes for `ground.splat`. The material also holds a sampler description and
a caller key. Native checks the size of the block and never reads it, because the caller packs it. The surface array
holds only the layers that have a surface, so it can have fewer. A reserved word of these descriptors is zero and
anything else is refused with `KHAOZ_ASSETS_RESERVED`. A rigid mesh loaded for ground names the material and one of the
programs of its family in place of its maps. It does not keep the material alive: once the material is unpublished or
released the mesh draws nothing and still casts its shadow, as in the managed renderer, and a mesh may name no material
at all from the start. An array that a material names refuses its release with `KHAOZ_ASSETS_REASON_IN_USE`.

Each ground material owns set 1 of its programs. That set names the cascade map, its sampler and both point shadow maps,
which are rows 7 to 10 of the shared `model.rigid` set. It is replaced in the same step as the material sets above, and
only when one of those four rows changed. When a new shadow map cannot give every ground material its set, the map is not taken.

RGBA8 textures take a nonzero caller key and an exact mip level count from one to the full chain.
For multiple levels, the create call generates the requested levels on a setup list and drains it
before returning. Staged textures become usable by key when the last upload or mip submission
completes. Unpublishing removes the key immediately. The token can still serve material references
until the owner releases it. Rigid meshes hold the 64-byte model vertex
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
with an albedo map, so a material without one casts its full shadow. Each recording owns its directional cutout sets,
those of casting plants included, until it returns or unwinds. Submitted GPU commands keep the resources they reference
until completion, so neither disabling shadows nor a release without a later view can pin the albedo textures of the
previous atlas draw.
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

### Model files (glTF)

`src/render/gltf/` reads a glTF or GLB model into checked tables. The [glTF ABI](include/khaoz/khaoz_gltf.h) owns
a token per document. `GltfLoader` in `KhaozEngine.Render3D` reads models through this ABI.

Call `khaoz_gltf_open` with the model bytes. With `KHAOZ_GLTF_OPEN_FILES`, a file starting with the GLB magic uses the
binary container. Other files use UTF-8 JSON without a byte order mark and have no binary chunk. Without that flag
the model must be GLB. With `KHAOZ_GLTF_OPEN_LOAD_IF_LOCAL` the reader also loads a model that has no requests.

With external files enabled, the reader asks for each path once. A request carries the decoded, normalized path
relative to the model's folder, the number of levels it climbs above the folder, and the stated URI, table and
index of its first reference. Before opening a resource the caller checks its parent traversal and applies
any file policy. The caller reads regular files into bounded buffers
using `KHAOZ_GLTF_MAX_FILE_BYTES` and `KHAOZ_GLTF_MAX_EXTERNAL_BYTES`, and supplies them to `khaoz_gltf_load` in
request order. The reader performs no file I/O. A refused load keeps its requests and accepts a retry.

The caller owns the model and external bytes. They stay in memory, valid and unchanged from open or successful load
until release. Never use a mapped file or return the storage to a pool during that interval. The token owns decoded
data URIs, the image URI strings and the last successful build. Only one call may use a token at a time. A competing
call returns `KHAOZ_GLTF_REASON_BUSY`. Calls on different tokens can overlap.

`khaoz_gltf_surfaces` returns encoded image locations, material rows and the single material selection.
`khaoz_gltf_build` takes a kind mask for geometry, coverage, rigs, skeletons, animation clips and named nodes. Each
load has one work counter. Each build starts a fresh counter and shares its corner, vertex and key budgets across
the whole mask. `khaoz_gltf_read` copies the result into caller arrays after validating every output capacity.
A short array returns `KHAOZ_ERROR_INSUFFICIENT_CAPACITY` before any array is written.

A rooted path, and one holding a colon, a backslash or a control character, is refused. So is a part that names a
Windows device (`CON`, `NUL`, `COM1` and the rest, with any extension) or ends in a dot or a space, on every platform
alike.

A refused file returns `KHAOZ_ERROR_INVALID_ARGUMENT` with a reason, table, index and applicable diagnostic values.
A failed allocation returns `KHAOZ_ERROR_OUT_OF_MEMORY`. Refusal details carry no file name or path.

The limits are constants in `limits.hpp`, with no option. Each has its own reason.

| Limit | Most |
|---|---|
| Model file, and each external file | 256 MiB |
| All external files together, each path once | 512 MiB |
| JSON chunk or entire text file | 16 MiB |
| All buffers together, by declared length and by content, data URIs decoded | 512 MiB |
| JSON nesting, `extras` included | 64 |
| Entries of any one table | 65,536 |
| Primitives of all meshes | 65,536 |
| Attributes of one primitive | 64 |
| Node depth | 256 |
| Elements of one accessor, with or without a view | 16,777,216 |
| Bytes all accessors decode, at 32 bits for each component and 4 bytes more for each element of a sparse one | 1 GiB |
| Elements all checks visit, counted for each use | 268,435,456 |
| Potential triangle corners across a build | 8,388,608 |
| Welded and skinned vertices together across a build | 4,194,304 |
| Animation keys across a build | 8,388,608 |
| Entries of a sparse part | the accessor's count |
| Each label, listed extension name or external URI | 4,096 bytes |

The content checks cache the facts from each accessor scan and each paired weight scan, which counts the elements of both. When the facts report an
out-of-range index, a triangle pass finds the largest drawn index for that accessor and primitive mode. It caches the
maximum so later primitives can compare it against their own vertex counts. If the maximum is out of range, one final
pass identifies the first bad drawn corner before refusing the file. Separate output budgets bound instance and
animation sampler expansion. Duplicate member names are found by sorting. The tests check counts of visited elements
and compared names.

Numbers from the file go through checked arithmetic and every index is checked once against its table. Integers are
digits only and fit 32 bits. A float is finite. Node transforms, matrices, base colour and emissive factors are rounded
to a float once. Weights, accessor `min` and `max` and the other material factors are read as `double` and narrowed,
which is how `GltfLoader` rounds them.

It refuses, among others:

- A GLB whose first chunk is not JSON, a binary chunk anywhere but second, a chunk that is empty or unpadded, and any
  byte after the declared length. Other chunks after the first are skipped.
- JSON that is not strict (comments, trailing commas, invalid UTF-8, a member name twice), a required extension it does
  not know, an extension object missing from `extensionsUsed`, and a primitive or morph target without an attribute.
- A view, accessor or sparse part that does not fit its bytes, a stride or alignment the format forbids, and an element
  outside its accessor's `min` or `max`. An accessor offset has only to be a multiple of its component size. SharpGLTF
  asks for four in the typed arrays it opens, so it refuses some files that this reader reads.
- A normal or tangent further than 0.00674 from unit length, a node rotation further than 0.00769, skin weights that do
  not sum to one, a joint or vertex index past its table, a node with two parents, a cycle and a node transform that
  cannot be decomposed.
- NaN or infinity in a position, joint, weight, texture coordinate or colour, and in the times and values of a channel
  that moves a node. The format forbids them in a vertex attribute.
- An image in a view with a GPU target.
- A base colour factor or metallic factor outside 0 to 1, and an emissive strength below 0. Roughness, emissive factor,
  occlusion strength, normal scale and alpha cutoff have no range here.

An image is known by its first bytes. PNG and JPEG are readable. Anything else is noted as unreadable and is no
refusal. Names are labels, never joined into a key or a path.

`load_geometry`, `load_groups` and `load_material_parts` turn a checked document into welded meshes. Whole geometry
uses mesh order, then node order within a mesh. Groups use node order and then unplaced meshes in mesh order.
Unplaced meshes use the identity matrix. Parts use the first reference to each material, with one shared part for
primitives without a material. The caller can supply a base colour for every material. `load_named_nodes` returns
named nodes, including empties, in node order.

A build also refuses a product that is not finite, so nothing it hands out is. `arithmetic_overflow` names the node that
moves a position past every float, the primitive of a skinned tangent, the material of an emissive factor or no table
for a welded normal or tangent. `invalid_world_transform` names a node whose own world matrix is not finite.

Each geometry call admits up to 8,388,608 potential corners before allocating output. The reader visit budget
includes those corners, even when repeated indices later remove a triangle. A primitive with no candidate triangle
is left out of the instance and material walks. Modes 4, 5 and 6 produce triangles. A geometry call with no remaining
triangles returns `no_triangles`.

Skinned geometry budgets count every vertex of each eligible primitive, including unindexed vertices. Index-only
reads charge corners without charging vertices. Animation budgets count the keys of each translation, rotation and
scale channel with a target node, even when a later channel replaces it. Reusing an accessor or sampler charges
each use to the output and reader visit budgets.

`load_skinned` flattens eligible primitives into one directly indexed mesh. `load_skinned_part_geometry` groups
them by material in first use order. A primitive needs positions, joints and weights to contribute to either call.
The first eligible mesh chooses the first skin attached to it in node order, falling back to the first skin in the
file. The same skin supplies every part. These calls refuse a missing skin, a selected skin above 128 joints, or
the first out-of-range joint index in part and vertex order. `load_skinned_part_indices` returns the same rebased
index lists without reading any vertex or requiring a skin.

Skinned vertices retain their local positions and authored normals. Missing normals use the up axis. The four
weights are divided by their sum unless it is below 1e-8, when all four are zero. Tangents accumulate in triangle
order. An authored tangent takes precedence, and tangent calculation never changes the stored normal.

All skinned parts share one skeleton and one pair of inverse-bind and rest-world matrix arrays in joint order. Missing
inverse binds use identity. Supplied matrices keep their stored fourth column. They are read, checked and handed out
from their base data alone, as SharpGLTF does: a sparse part is ignored, and an accessor without a view is zeros,
which the matrix rule refuses. Only the joint nodes ask for a world matrix. `load_attachment_skeleton` builds the
first skin's skeleton without decoding geometry or applying the draw joint cap. The joint set includes every ancestor
and follows the managed depth sort, including its ordering of ties. Rest poses decompose the local matrix. A
decomposition failure retains the translation and uses identity rotation and unit scale.

`read_animations` returns one clip per animation. Tracks use the file's logical node indices in first channel order. A
`KHR_animation_pointer` path under `/nodes/` names a node like a `node` member does and counts as a channel. Its
number is read as `int.Parse` reads it. A pointer to a node that the file does not have loads, and only
`read_animations` refuses it, with `index_out_of_range`. A later channel for the same node and property replaces the
earlier one, while both contribute to the duration. A rotation sampler over a sparse accessor is refused with
`animation_sparse_rotation`, as SharpGLTF cannot read one. Morph and other non-pose channels alone produce no track.
Clip arrays hold the original times and values, with cubic tangents discarded and only step channels marked as step.
The duration is the maximum of the last time of each contributing channel and zero. A channel's presence is
independent of its key count.

Material part calls can also return a coverage source record. Each primitive use gives its mesh, ordinal in the mesh,
node or unplaced marker, part, element range and triangle range. For rigid parts, each surviving corner records its
source accessor index. The corresponding displayed vertex comes from the part's index list. For skinned parts, each
source vertex records its joint indices and weights before normalization. Its displayed vertex is in the primitive's
contiguous vertex range. The triangle range identifies that primitive's surviving triangles in the part's index list.
Source triangle numbering starts at zero for each primitive use and skips discarded triangles.

An occurrence also carries its baked world matrix, or identity for an unplaced or skinned mesh. Each material part
carries its source material index and whether its alpha mode is opaque. Skinned coverage requires every eligible
mesh to resolve to the same skin, with no mesh referencing two distinct skins. Record storage is allocated only when
requested. Rebuilding and validating coverage topology belongs to the managed caller.

`material_record_of` answers what a part draws with, as the managed loader picks it: the image of base colour, normal,
metallic roughness and emissive, the alpha cutoff and the emissive factor. A texture gives the image of
`MSFT_texture_dds`, else of `EXT_texture_webp`, else of `KHR_texture_basisu`, else its `source`.
When that extension is optional and its bytes are neither PNG nor JPEG, a usable core `source` takes its place.
The material row and its textured flag describe the same texture selection. A material has the selected image only
if it holds at least twelve bytes of PNG, JPEG, DDS, WebP or a KTX2 with a valid header, which is what
SharpGLTF calls a valid image. SharpGLTF refuses a whole model with any other one, where this reader loads it and
leaves the map absent. Base colour and metallic roughness need a `pbrMetallicRoughness` object. An opaque material has
cutoff 0, every other one its `alphaCutoff`. The emissive factor is the file's times the emissive strength, and a
factor of zero leaves the emissive map out. A part without a material has no map and only zeros.

`single_material` picks the material of the loads that give one mesh: the first in file order with a map, else the
material of the first primitive that has one. `image_of` hands out an image as its encoded bytes where they lie, in
the model file, in a data URI or in a given file, and for an external file also its URI as the text states it and its
request. Nothing is decoded or copied. Decoding, the shared image cache and the identity of an image stay with the
managed caller.

The geometry calls compose each world matrix once, parents first. A failed transform check is reported when the
call uses the affected matrix. Geometry uses every mesh node, including one with no triangle candidates. Named-node
loading uses every named node. The caller supplies the managed arithmetic flags for the fused steps and inverse form.
Positions use the world transform. Normals and tangent directions use the transposed inverse, or the world matrix
when inversion fails. Identity placements skip the transform step. Welding preserves the first corner for each key.
Finalization still normalizes usable normals and tangent directions, smooths missing normals and derives missing
tangents from sums accumulated in triangle order. Probing uses a per-process seed and stops
with a refusal after 256 probes for a single lookup or insertion.

`render.Cpu.GltfDamage` answers more than 20,000 damaged copies of two models built from a constant seed, reads all
that each accepted one reaches, and passes it to the geometry, named-node, skin and clip calls under the address and
undefined behaviour sanitizers. `render.Cpu.GltfAbi` exercises the token, external requests, image selection, buffer
checks and build budgets. `render.Cpu.GltfMemory` fails every C++ allocation in turn in the reader and at the ABI. `render.Cpu.GltfParity` and `render.Cpu.GltfRepositoryModels` compare the reader with lists
written through SharpGLTF, described in [`tests/fixtures/gltf/README.md`](tests/fixtures/gltf/README.md). The
repository case takes the checkout from `KHAOZ_REPOSITORY_ROOT`, by default the one it was built from, and skips when
no model is there. `render.Cpu.GltfSkinParity` and `render.Cpu.GltfSkinRepositoryModels` compare skinned meshes,
skeletons, clips and the coverage record with C# lists in all three arithmetic forms, for the models under
`tests/fixtures/gltf/skin-models` and for `Player.glb`. `render.Cpu.GltfMaterialParity` and
`render.Cpu.GltfMaterialRepositoryModels` compare the material records and the single material of the built and
repository models with `materials.txt`, which `GltfLoader` wrote. `render.Cpu.GltfRefusalFiles` checks the reason
for each damaged model of `refused.txt`, whose exceptions from `GltfLoader` are tested in `KhaozEngine.Render.Tests`.
`render.Cpu.GltfGeometryParity` compares the built models with managed geometry and named-node bits across all three
arithmetic forms. `render.Cpu.GltfGeometryRepositoryModels` checks all 24 repository models once any is present.
It reports a skip when the root has none. Hosted checks require it to pass.

### Producers area

A producer makes drawable data in one call, so that a chunk or a foliage batch takes one native call instead of
several per vertex or instance. The sources are in [`src/render/producers`](src/render/producers) and belong to the
`render` domain. The doors are in [`khaoz_producers.h`](include/khaoz/khaoz_producers.h), the `producers` area. A
producer that reads the world does so through the C++ headers in `khaoz/worlddata` and compiles only when
`worlddata` is selected too. A render library without it still exports every door, and each of those answers
`KHAOZ_ERROR_UNSUPPORTED` and writes nothing. `render.Cpu.ProducersUnsupported` proves that in every build. A door
that reads no world data works in every render library.

Every door takes a sized, versioned descriptor or read context. All pointers, counts and strides are checked before
use and no exception leaves a call. A door may run on any thread. A door that reads the world takes a lease token and
its own share of the leased version, so the caller may release the lease once the call returns.

No door does work that it throws away. The size of a result is known only when it is made, so a caller that brought
the buffers would guess, and a wrong guess would cost the whole calculation again. Two kinds of door make rows:

| Door | Result |
| --- | --- |
| `khaoz_producers_ground_cover`, `khaoz_producers_tile_ground`, `khaoz_producers_tile_interiors_meshes`, `khaoz_producers_tile_interiors`, `khaoz_producers_prop_cluster` | A `khaoz_producers_token`, the counts and pointers to the finished rows |
| `khaoz_producers_terrain_chunk`, `khaoz_producers_foliage_patches` | Written into the caller's buffers, whose size follows from the descriptor and is checked before the work |

`khaoz_producers_tile_interiors_generation` makes none and answers with a fixed size.

The rows of a token stay readable and unchanged until `khaoz_producers_release`, which every render library exports.
Threads may hold any number of results side by side. A token holds the finished rows and never the lease or a version,
so an old world does not stay in memory with it. `KHAOZ_OK` always comes with a token, also for a result without rows.
The one exception is a call that only asks and makes no result. A refusal writes nothing and hands out no token, except
that a short buffer writes the counts it needs. An ended or repeated token answers `KHAOZ_ERROR_STALE_HANDLE` and a
token of another area `KHAOZ_ERROR_WRONG_KIND`, as in [`worldstore_tokens.hpp`](src/abi/worldstore_tokens.hpp), whose
table [`producer_results.cpp`](src/render/producers/producer_results.cpp) uses. In C# `NativeProducerResult` of
`KhaozEngine.Render3D` ends the token with its scope. Its callers copy the rows once into the arrays they keep.
`render.Cpu.ProducersMemory` makes each allocation of these calls fail in turn and finds no token and no memory left.

`khaoz_producers_terrain_chunk` meshes one streamed terrain chunk: the surface grid, the four skirts, the splat mix
and ramp colour of each vertex, the indices and the bounds, with the same bits as the managed loop of
`TerrainChunkBuilder`. The ramp colours and the biome tilts come from the descriptor, so their one source stays in C#.
A field that needs managed sampling is refused. The call owns its `chunk_sample_cache`, so no sample outlives the
mesh that was made from it.

`khaoz_producers_foliage_patches` reads no world data. It sorts foliage instances into square cells and into one patch
per cell, mesh and shadow policy, ordered by thinning rank with equal ranks in input order, and packs the 96 byte
instances of the vertex stream. `Scene3D.CreateFoliageBatch` and the map's foliage preparation both go through it. A
refused instance writes a `khaoz_producers_foliage_refusal` with the reason and the index of the first one in input
order, from which the facade raises its `ArgumentException`. Both capacities have to be at least the instance count,
the most that a layout can need. The order of the instances, the packed bytes and the patch table are those of the C#
code it replaced. The one exception is the patch bounds. .NET fuses the multiply and add of `Vector3.Transform` on
processors that can and not on others, so the library computes both and keeps the box around them. A bound can
therefore be a few units in the last place wider than the managed one and never narrower.

`khaoz_producers_prop_cluster` reads no world data. It merges the placed props of one cluster into one world-space
mesh, thins it when a cell is given and hands over what the upload copies: the vertices, their outline normals and the
indices in their final width, with the bounds, a flag that every first attribute component is finite and the number of
corners that named a missing vertex. The rules are those of `PropHlod`, with one difference. No sum fuses, so every
system gives the same mesh, while `Vector3.Transform` fuses on processors that can. A vertex can therefore differ from
`PropHlod` by its last bits, and one that lies on the border of a cell can join the next cell. The turn is that of
`PortableTurn`. A cell is looked up in a fixed number of probes and then in a tree, and one pass over the merged
vertices is all that a thinning does. `render.Cpu.ProducersProps` runs both paths on props built by hand. The tile
ground and the merged props share [`outline_normals.cpp`](src/render/producers/outline_normals.cpp).

`khaoz_producers_tile_ground` meshes the ground of one tile region and plane, full or coarse, from the `ground`,
`height` and `materials` channels, with the same bits as the managed rules that the test reference of
`TileGroundMesher` holds. Only the last region of the signed tile range differs: the managed rules wrapped to the
region on the other side for the material and jitter of its far corners, and the channel reads nothing there. The host keeps the material slot map and passes it as a table sorted by material, so a
material without a row is refused. Besides the mesh in triangle order the call hands over what the upload copies: the
vertices merged by every byte of vertex and outline normal, in the order of their first use, and an index for each
mesh vertex. One range per tile or coarse cell says which vertices are whose, which is what the managed surface audit
replays. The merge looks a vertex up in a fixed number of probes and then in a tree, so no set of positions makes it
quadratic.

The three `khaoz_producers_tile_interiors` calls make the interior height field of one window, with the same texels
as `InteriorHeightFieldBuilder.Build` over the C# reference `TileWorldInteriors.Collect`, from the rows of
[`read_world_interiors`](#world-interiors). Roof meshes stay with the host, so a build is two calls.
`khaoz_producers_tile_interiors_meshes` builds the interiors and names the mesh keys, and its token keeps both.
`khaoz_producers_tile_interiors` takes that token and the geometry of the meshes, so the interiors of a world are built
once for each build. It refuses another number of meshes than names. `khaoz_producers_tile_interiors_generation`
builds nothing and is what a frame asks first. A world that the collector does not take is an answer of that call and
not a refusal. A mesh is checked and sampled once per call. The sums of a placed vertex are fused when `fused_transforms` says that the caller's `Vector3.Transform`
fuses them. The raster is written for rectangles: a room fills the cells that lie whole inside it, and each roof
triangle visits only the cells of its own bounds. What it leaves out is listed in the
[package README](../KhaozEngine.TileWorld.Render3D/README.md#static-interior-cuts).
`render.Cpu.ProducersInteriors` runs the planner and the raster on rows built by hand.

`khaoz_producers_ground_cover` expands the cover of one tile region, every foliage layer in document order, from the
`cover` or `cover_flat` channel: each plant's transform, position, thinning rank and model, and the model names as
UTF-16. Six values of a transform, its rotation and scale, may differ from the managed build by four units in the
last place of the scale. Every other value has the same bits. Inputs that only the managed build serves, such as tiles
outside 0.01 to 1000 metres or a layer that the channel refuses, answer `KHAOZ_ERROR_UNSUPPORTED`, and a call with
`KHAOZ_PRODUCERS_GROUND_COVER_CHECK_ONLY` answers the same without building anything.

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
`KHAOZ_IMAGE_JPEG_WORKSPACE_BYTES` reserve on each RID. A JPEG with more than 256 scans is refused as unsupported before
its pixels are decoded, because stb passes over the whole picture for each scan and a scan takes only 12 bytes of file.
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
cross-platform determinism enabled. Jolt uses C++ exceptions and RTTI on every platform so macOS
shares the standard exception type information from libc++. Profiling and debug rendering are disabled
in the shipping build. Physics entry points and workers use round-to-nearest and preserve subnormals.
The shared FP guard holds exceptions and restores the caller's environment before returning.
The ABI exposes only engine records and opaque tokens.
The dynamics and checkpoint CTest executables isolate their process-wide allocation replacements.
The `physics.MeshAudit` CTest breaks a packed mesh once for each reason the audit refuses it. The
`physics.MeshSeamsDoNotAllocatePerTriangle` CTest keeps the preparation of ray seams in flat tables sized by the
triangles, because a server pays it for every ground mesh at start.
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

The checkpoint area captures a world between steps for restore by the same native build identity and
schema. Restore refuses other build identities. The identity covers what the objects behind a checkpoint are made of,
which are the physics objects, Jolt and the core ABI objects that physics calls:

- The effective compiler commands for all three targets, including inherited options, ordered include paths and
  precompiled-header arguments. CMake files count through the commands they generate.
- The source files and every header of ours or of Jolt that those commands can read, including forced and precompiled
  headers. The walk follows literal includes in every conditional branch.
- The compiler binary, version and target, the SDK settings and the build configuration.
- The linker flags and the link options of `khaoz_native`. Its list of objects does not count.

The same inputs and preset give the same identity in any folder. The dev preset has its own identity because its
precompiled headers change the compiler commands and supply additional source text. Changes to map, render, GPU,
audio or platform sources leave the identity alone when they do not affect the three targets or their inputs.

The [rules](src/physics/checkpoint/CMakeLists.txt) make Ninja run the identity step from CMake's compile database.
The step reads the input contents afresh, writes `checkpoint_build.hpp` and tells Ninja which files it read. Edits
and new literal includes in a tracked file count without a configure. A configure also reruns the step, including
after a file was replaced with another that kept the same or an older modification time. Use a fresh build to ship
after such a replacement since Ninja can still reuse objects that it considers current.

The step stops the build where it cannot follow what a compiler reads:

- a macro include, `__has_include`, the trigraphs `??/` and `??=` and each other unusual directive, and a quoted include
  that it cannot resolve
- a file or folder outside the checkout and the build, in a command or an include
- a definition that holds the path of the checkout, because the value leaves that path out
- an environment variable such as `CPATH` or `CL` that adds folders or options which no command shows

The headers of the compiler and its SDK count by their version and settings, not by their contents. The coverage check
below catches project or generated files the compiler found through search paths outside that walk.

Two checks hold that nothing is left out:

- [`check-checkpoint-reads.py`](scripts/check-checkpoint-reads.py) checks the primary sources from the compile database
  and the headers Ninja records. It requires the dependency from `checkpoint.cpp` to the identity header and refuses
  headers from `/usr/local/include` and generated inputs other than that header and the CMake precompiled-header files
  for the three targets, those of a helper target `<target>_header_N` included. Every qualified physics build runs it,
  as does the native gate.
- The test program `khaoz_native_physics_allocation` links these objects and no others. A call from them into another
  source of ours does not link. Add the target of that source to the rules, the program and the check.

[`test_checkpoint_identity.py`](scripts/test_checkpoint_identity.py) holds the identity of a small tree. The order and
form of what is hashed must not change, because a checkpoint stores the result.

Only `checkpoint.cpp` finds the header, so an object cache loses that one object to a change. A tool that parses the
sources of a folder that was only configured has to build the target `khaoz_checkpoint_identity` first, as the lint jobs
of Product CI do. A qualified build accepts exactly this command in the library's closure and refuses any other text.

The checkpoint retains the logical topology, body and constraint order, material and drive settings, origin,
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

Ground navigation maps copy row-major layer and capture data into native storage. Layers use
64 by 64 cell pages and leave fully blocked pages unallocated. Each cell retains its directed
exits. A map with columns sorts the links of a cell by kind (stair, hop, drop) and then by the Z, X and
height of the target. The order breaks price ties, so it must not depend on the numbers of the layers,
which an edit far away can change. The other maps keep the caller's order. Release the opaque map token with
`khaoz_nav_map_release` when the caller is finished. A view returned by `khaoz_nav_map_exclude`
shares the map and holds its own token. The first view to request an area builds its refusal bits
once, retaining only pages with refusals. Every nonzero exclusion also refuses cells and edges
where the captured footprint is missing. An integral image over the captured columns clears
unaffected cells and exits before the exact footprint check.

`khaoz_nav_check_segments` checks a swept capsule footprint against the captured surface bands.
Its walk rule also resolves both endpoints and follows the directed exits or a cross-layer stair.
Within the engine the same checks can be advanced one operation at a time for quota-based work.
`khaoz_nav_list_cells` returns admitted goal candidates in layer, Z and X order, and
`khaoz_nav_read_columns` returns the column prefixes and surface rows for an in-bounds rectangle.
Both report the required count before writing when capacity is insufficient. Additional exclusions,
segment checks and column reads require a capture. The native parity test reads the committed Managed
GroundCorpus sets directly.
Qualified source snapshots include those sets from the same commit, and the text of map format 10, which the world data
tests compare with their values. `TEST_INPUTS` in `scripts/native_source.py` lists all that such a snapshot takes from
outside of `native/`, and a test that reads another file there fails on the hosted runners until it is on that list.

What a map holds makes one of three kinds, and one search class serves them all:

| Kind | Layers | Columns | Ends of a question | Radius | Route of a point question |
| --- | --- | --- | --- | --- | --- |
| Baked | `accepted`, `exits` | Yes | Admitted by the footprint, then their own cell | The baked one | Cell centres, straightened when asked |
| Guarded | `accepted`, `exits` | No | Their own cell | The baked one | Cell centres |
| Plain | Neither | No | Snapped to an open cell | Any, for each question | Pulled tight |

A map without columns may have layers of different origin, cell size or yaw. Its price bound then counts
metres in the world and not steps. The map measures every step and link once when it is made, because
rounded centres can lie farther apart than a step costs. A cheap link lowers the bound to the next double
below its ratio, also when it ends on a closed cell. A link of infinite price turns the bound off.
Between layers of one frame a region is bounded by its members, otherwise by the square around its anchor.
A baked map refuses layers of different frames.

A plain map answers every question of `GridPathPlanner`. Its rules, down to the rounding:

- An end snaps ring by ring around its own cell, up to the snap radius in cells, rounded up. The first ring
  with an open cell wins, in it the nearest centre, and on a tie the earlier cell in Z then X. A goal whose
  own cell wins keeps its exact position. A snap radius below minus one cell finds nothing, and one that is
  not a number looks only at the own cell.
- A goal on the start's layer in a clear line needs no search while the bound is one, so no link is cheaper
  than its length. Such an answer has no opened cells, and its price is the length of the line.
- The pull keeps the farthest cell in sight within a run of walked cells. It never passes a link. A stair
  or hop landing in the goal's cell moves to the exact goal. A drop keeps its landing, and the goal follows.
- Far from the origin the centre of a snapped start can round into another cell, which the search then
  starts from, even when it is closed. A cell past the end of its row is the next one in the map's order.
  Past the last cell the answer is unreachable.

A goal of chosen cells walks its square like any other region on a map without columns, so it costs the
same units.

The internal ground search uses the same cursor for bounded slices and an uninterrupted request.
It follows directed exits and the stored link order, keeps exact accumulated prices and returns raw
cell-center routes. It resolves start and point-goal layers in map order, and tests reach membership
in the goal's bounded window on each layer. Each map builds
weak components from every admitted exit and link once. Excluding areas leaves those labels valid
because it only removes edges. Components above 32,768 cells omit the member list.

Each search takes a reusable workspace of patches of 16 by 16 cells. Discovery and reconstruction touch
the patches reached by the request. The open queue orders by estimated price and then by insertion.
Each search returns an answer backed by workspace storage, valid until the next request on that
workspace.

The search is a template over its ground, and [`search.cpp`](src/worlddata/nav/search.cpp) instantiates it. The ground
class answers what lies at a place: the open cells of a column, the exits, links and areas of a cell, and the bound of a
price. Everything that decides a route exists once in the search: the goals, the push order, the prices, the limits, the
slices, partial ends and the way back. `map_ground` answers for whole maps of all three kinds, `world_ground` for the
loaded blocks of a [path world](#path-worlds). The footprint, the check of a line and the straightening ask the same
classes. An operation that needs a block which is not loaded ends the search.

`khaoz_nav_find_paths` runs a batch of route questions in order, each on a search that the caller made
with `khaoz_nav_search_create`. A question admits the start, and the goal of a point question, by the
body's footprint and resting layer. A refusal there answers unreachable. It then searches and, when
asked, straightens: a waypoint goes only where the walk rule admits the centre line and both side
lines, 0.499 cells to each side. Side lines along an axis stay inside their cells, oblique ones also
judge the neighbour rows. The last waypoint and both ends of a hop, a drop or a layer change always
stay. Nothing is moved or added.

A `work_limit` stops a question between two operations and `resume` goes on with it, in the work units
and the order of the managed requests. Every goal and every view can be stopped this way. A point question
of a plain map has no managed units. It pays the units of the search, 2 for each cell that a line of sight
tests, 3 for each line that the pull tries and 1 for each cell of its runs. A search
holds one question at a time and a new start gives it up. It keeps its view alive while it computes,
so the caller may release the view in between. A second call on a search that is in use is refused,
never queued. A route that does not fit the waypoint buffer waits in its search, and a resume with
more room copies it without new work. A refused question names its reason in its answer and leaves
the rest of the batch alone. A warmed search allocates nothing for an equal batch.

`khaoz_nav_find_starts` gives for each point the cell in which a search from there would start and
whether the body may stand there. A plain map reads the radius and the snap radius of the question for it. A caller uses it to decide whether a finished route still serves a
body that has moved.

### Squares and blocks of a path map

`khaoz_nav_square_write` cuts a square of 256 by 256 columns out of baked maps and gives it as bytes. The maps are
those of the whole path world or of a window of it.
`khaoz_nav_square_read` checks such a file and makes the chosen ones of its 16 blocks of 64 by 64 columns, the
unit in memory. `khaoz_nav_blocks_facts` reads a block back, and a [path world](#path-worlds) answers questions
over loaded blocks.

**The version of the file is open.** It stays 1 while the format changes, until the section for the inputs of a bake is
filled. Do not keep files of today.

A block never names a layer, because layer numbers belong to a whole map:

- A surface has a **rank**, counted from below among those of its column that the body may stand on.
- For each of the 8 neighbour columns a stand knows the rank there that lies in the same layer, or that none
  does. A **note** is written only where the answer is not "the same rank". Inside a block a missing note also
  covers a neighbour without a stand of that rank. Across the edge of a block "none" is always written, so a
  block says it without the other one.
- The raw steps are stored beside the notes. A diagonal step needs both cells beside it in the same layer, and
  the check of a straight line reads the raw step without that rule.

| Section | Content |
| --- | --- |
| Head | `KENP`, version, columns for each side, square, cell size, origin and exact edge of the path world, rules version, number of bodies, length, SHA-256 over all other bytes, then the length of each section |
| Blocks | A digest for each block, and the blocks of other squares that this one relied on with the digest that it saw |
| Inputs | Empty, for what the bake read |
| Ground | The captured columns with height, headroom and areas of each surface, and the water |
| Body | Its numbers and the caller's digest of what shaped it, then where it stands, raw steps, notes, heights at rest, links and refusals |
| Own columns | Only the columns in which the body does not have the captured ones |
| Descents | How the body tries a drop out before it leaves the edge, in 12 bytes: the seconds of a slice, the most slices, and the most faces that one look at the live shapes takes. Then the record of each drop down a slope, and nothing when the square has none |

The last three repeat for each body. A height is the difference of its bits to a height before it, with the
sign in the lowest bit, and the four byte positions of a number lie apart, so that Brotli finds what repeats.
The caller packs the file.

**Digest of a block.** It covers the columns, where the bodies stand and rest, and the notes, steps and links
that lead into another square. A block without anything has a zero digest, whether its square exists or not. The
relied blocks are those around the square and every one on the way of a link that leaves it, because the refusals of a
step or a link are read from the columns beside it. Around a drop they reach twice the radius of the body that takes
it, also where it stays in the square, because the bake proves its whole way over that width. They are in no digest,
so a change does not run on through the world. The reader works out both, the digests and which blocks the list has to
name. Whether a rank in another square is there, and whether a relied digest still holds, only the other file can
tell.

**Records of slopes.** A drop over an edge needs its link, the ground and the 12 bytes. A drop down a slope is proven
over the shapes themselves, so a body compares the live shapes with what the bake saw. `khaoz_nav_square_desc` takes
the records of each map as `khaoz_nav_descents`, in any order and with a face again for each drop that passes it. The
file has them once for each block of the source, in the order of the links, so a record needs no name of its own:

- **Names.** The owners of the faces, each as the bytes of two names in UTF-8, and whether the shapes drift, which means that
  they can hold a corner off its authored place.
- **Points.** Each corner once. One that floats hold exactly takes 12 bytes, every other one 24.
- **Faces.** Each face once for each block. Ground comes first and goes by its address and part at its source and by
  its owner. The name of the source is not in the file, because it ends in a digest over the ground of a whole world.
  Every other face goes by the number of its solid in the block. With drift a face also says where the shapes hold it,
  how far that is off, and for ground its three authored corners.
- **Drops.** The rectangle of columns around both ends and twice the radius, a bit for each of them that says whether a
  steep face is within the radius, and the faces with one byte each of what they are to this drop: on the way, above,
  steep, landing, source and target. A face with none of them is the side of a solid that has another side on the way.

The reader refuses a drop down a slope without a record and a record without such a drop as
`KHAOZ_NAV_PIECE_REASON_DESCENT`. It also refuses a face, point or owner that nothing uses, two faces of one name, a
set of a drop that is empty or does not fit its others, a rectangle without both ends, and a name that is no UTF-8 or
holds nothing but what .NET counts as white space, which no owner there can have. Of every solid that a record
has, a face lies on the way, and of one with flat sides it has all that the block has. Of a mesh of loose triangles it
has those over its way alone. A block holds at most 4,096
faces for a body, and a drop 1,024. The writer checks the same and refuses two faces of one name that differ. The
records are in no digest, because no other square reads them. So an edit of the shapes that leaves every column as it is
shows in no digest either. Until the file says what a bake read, whoever bakes has to write such a square again.

All lists of a square come from one bake: the ground, the maps, the water and the records. The writer finds a record by
the two ends of its drop, so it cannot tell one of another bake, just as it cannot tell heights and links of two bakes
apart. What protects a body is the look at the live shapes. A record that fits them is right wherever it comes from, and
a shape that no record knows stops a body on its way as it does on a whole map.

**Windows and the edge.** A footprint may not pass the edge of the path world, and the stored refusals say so. The
edge is a bound of its own, because the last column can be cut. A window ends where the bake cannot look further, so
its last columns are refused without a reason in the world. The writer takes a window only when it holds the
square, its relied blocks and the reach of the widest body around each of them, up to the edge, where both have to
end on the same bits. It cannot see a link that the bake left out because its landing was outside. So a window
also has to hold what the longest drop from those blocks can reach.

**Refusals of areas.** There is a plane for each area that refuses something in the square, and one for every
view with exclusions, which also refuses where the footprint finds an empty column. An area's plane leaves out
what that one holds already. A step or link into a refused stand is refused itself, because its footprint covers the
one at its end. A search relies on that and asks only for the cells beside a diagonal.

**Own columns.** A body that swims stands on a float surface which its footprint reads too. A body can also
stand on heights that no captured surface has. Then its own columns only carry the ranks, and the footprint
keeps to the captured ones.

**Connected areas** of a block are worked out when it is made, from its own steps and links alone. They have
one label for each surface, the number of stands with each label, and a list of the stands in other blocks that each
area leads to. From the 255th area on they share a label, which then says nothing about what is connected.

**What is refused.** A call that refuses its file or its maps returns `KHAOZ_OK` with a reason, the section, the
body and the column. The reader checks size and hash first and takes memory only for what the file is long
enough to hold. It holds at most 8 MiB, 8 bodies and 524,288 surfaces for the ground and for the own columns
of each body. A stair leads to a neighbour column, and a hop or drop at most 1,024 columns far. No link costs
less than its distance, so the search over blocks can keep a price bound of one.

The writer refuses what would pass these limits. It also refuses maps of different frames, a window that is too
small, an open cell that is not accepted, two stands of one height in a column, numbers with which no drop can be tried
out, and an origin from which a cell centre rounds to another place than in the path world.

Path world creation, writing and reading refuse a body whose height is less than its step, even with headroom
checks disabled. `KHAOZ_NAV_PIECE_REASON_LOW_BODY` names the body by its zero-based index. The sections are
`HEAD` for creation, `MAP` for writing and `BODY` for reading. The reader visits bodies in file order and checks
each body's identity before its height, so an earlier refusal or an identity mismatch takes precedence.

### Path worlds

A [`path_world`](src/worlddata/nav/path_world.hpp) is an immutable list of blocks. A world publishes a replacement
list in one operation. A route search uses one list until it stops or finishes. List construction and updates run
on the loader thread. Releasing the last reference to a published list or a held block queues its storage on
the associated budget. An update drains the queue outside the publication locks, including an empty update.

| Call | What it gives |
| --- | --- |
| `khaoz_nav_world_create` | A world with the selected blocks from `khaoz_nav_square_read`, seen by its first body |
| `khaoz_nav_world_change` | One update with additions, replacements and removals |
| `khaoz_nav_world_view` | A view of the live world for a body and its excluded areas |
| `khaoz_nav_world_path` | Starts or resumes a path world question, optionally retaining the route's blocks |
| `khaoz_nav_route_step` | Checks the retained route before each step. A route that changed or that the budget called in releases its blocks |
| `khaoz_nav_world_read_drop` | What a body needs before it drops from one stand of its route to the next: both ends at rest, an edge or a slope, how to try it out, the columns under both feet, and the record of a slope |
| `khaoz_nav_drop_hold` | Holds one or two blocks of a route independently until its body lands. Zero when the route has let go |
| `khaoz_nav_world_check_levels` | Whether each body is on the level of the leg that it follows |
| `khaoz_nav_world_stands_under` | The stand under each body |
| `khaoz_nav_world_budget_counts` | Old bytes, distinct old blocks, holds by kind, changes that waited and bytes queued for disposal, for the default budget when passed zero |
| `khaoz_nav_world_budget_drain` | Frees queued storage on the loader, using the default budget when passed zero |

A retained route covers the blocks within the body's radius and half a cell along its walking legs and at airborne
endpoints. The half cell on each axis is there because the height at which a body rests between the middle of a column
and its border depends on the next column too. Those are the same blocks that a question asks for before it delivers the
route, unless it closed missing blocks. Ask `khaoz_nav_route_step` before each step all the same, also before the first:
a change in between can have replaced a block, and one that the budget refused can have asked old searches and routes to
let go. Then the search answers `CHANGED` and the route zero, although the published list is still the same.

Each view and hold has its own release call. A view of a path world also works with the start, segment, cell and
column calls. The ordinary path batch can use it for a one-off question. Use `khaoz_nav_world_path` for a question that
can need another block. A resume must use the same interface that started the question. The world call can also
give the stand of each waypoint and whether its incoming step leaves the level.

A list holds blocks from one file hash per square. All resident blocks of a square must be replaced or removed together
to adopt a different file. A loaded block is unavailable when its file relies on a digest that differs from a loaded
neighbour. If the neighbour confirms a digest of the first file and disagrees with none of its loaded blocks, the first
file is considered older. Without that evidence both files are unavailable. A later update can make them usable again.
A cross-block link is checked against the landing stand's rank and resting height before the list is published.

A cell is a column of the path world with the rank of a stand in it. A step leads to the rank that the note of its
direction names, and without a note to the same rank. Over the same bake a question gives the raw route of the whole
map: the same cells, kinds, price bits, status and partial end. These things can differ:

- Of two stands at the same distance from a point the lower one is taken. A whole map takes the layer with the
  smaller number.
- The area check follows outgoing joins from the start and stops at an unavailable block, a shared label, 32,768
  stands or 64 block and label pairs. It proves that a goal cannot be reached only when walking the area and comparing
  its stands with the goal costs less than searching. Otherwise the search finds out, with the same status.
- So `certified` and the number of opened cells can differ.
- The work units can differ, and with them the call on which a sliced question is ready. A question looks at each
  column once and not once for each layer of a map. It pays for the level of a point only where its column has several
  stands, and it does not compare the area of the start with the goal when both are the same.

A column beyond the edge or in a square that does not exist is empty. A streaming question that needs an unavailable
block stops before committing that operation and returns its coordinates. Resume supplies the same question, body,
areas and world. It continues where it stopped on the current list. If a block it read was replaced, removed or made
unavailable, the result is `CHANGED`. This also applies when resuming a finished answer with a larger waypoint
buffer. Its next resume starts the same question over. For a goal of chosen cells each loaded block of the goal's
square counts as read from the start, because the caller read the cells there. After `CHANGED` it has to choose them
again and ask a new question. A search that answered `CHANGED` holds no block.

A search does not ask for a block that a step only touches. Before a route is delivered, each block within the body's
radius and half a cell of its legs has to be there, and the question stops at the first one that is not. When it has
come, the same route is delivered. A list notes for each block in which directions an existing block is missing, so a
question asks only beside those. A goal with an extent needs the columns whose centres lie in its square, and not the
blocks around them.

The caller can turn on `close_missing` when a block will not come. A closed block has no ground for a stand or for a
footprint. The question then takes no stand, step, landing or straightened line on which the body touches one, as on a map
without that ground. A route can keep a column or two away from the border of the loaded blocks, or find no way there.
It only keeps the footprint clear of a closed block, so beside such a route the level of a body can still answer `BLOCK`.
If no goal cell is usable, a region draws the search nearer only when a column centre in its square is in a closed
block. A point draws the search nearer when its own column is closed, or when its column has a stand at that height
and a closed block is the only obstacle to the body's footprint. The result then ends on the nearest reachable ground.
Turning it on when resuming starts the question over, because its steps so far did not ask. The answer reports
when a closed block decided something. If a block beside the route goes before it is delivered, the result is `CHANGED`.

The distinct-block limit defaults to 256. A footprint counts a block only when the body touches it.
The `BLOCK_LIMIT` state ends the question when it would need another block.
Areas that lead into an unavailable block cannot certify that the goal is unreachable.

The path world forms of the start, segment and rest calls name the unavailable block of each item that needs one.
The world cell and column calls report the first unavailable block and write no rows for that request.
Starts, segments, rests, levels, cells and columns take the current list for one call without charging the hold budget. The
shared map forms keep their existing layout and status values.

Each server can create a budget and share it across its worlds. Worlds without an explicit budget share the process's
32 MiB default. An update that would exceed the limit marks the oldest affected searches changed first and then marks
the oldest affected routes. A running search can finish its current call and a route lets go at the mover's next step.
A drop keeps its blocks. When retained bytes would still exceed the limit, the update leaves the current list in place
and returns the `OLD_BLOCKS` refusal. Retry after the holders release their blocks. Each publication records the
lifetimes of departing blocks so an older list can be charged without scanning its resident blocks.

A budget has two locks. The server's lock is short, because the tick takes it for each new search, route and drop. Under
it a hold is noted and a counted list is published. The count itself, the marks and the release of old lists happen
under a lock that only the loaders share. A publication looks at the holds that came since its count. When they no
longer fit in, it counts again and publishes nothing before that, so the limit is never passed. After eight counts that
new holds overtook it gives up with the same `OLD_BLOCKS` refusal, and the loader can repeat the call at once.
`khaoz_nav_world_budget_counts` takes the loaders' lock and waits for a change that is being counted, so it does not
belong in the tick.

Updates to one world are serialized. Different queries, readers, movers and the loader can run concurrently. A query
holds no publication lock while computing. A search handle takes one caller at a time and a release lets any call that
already acquired that handle finish.

**Lines.** A footprint counts its columns from the edge, as in a whole map, so every rounding is the same. A line follows
its level from column to column by the notes and arrives on the stand of its end or not at all. It crosses a diagonal
by the raw step, where a route also asks the two cells beside it. If either of those cells lies in an unavailable
block, the route follows the question's usual rule for missing blocks.

**Heights between the centres.** `khaoz_nav_rest_heights` tells at which height a body rests at a point, for a mover
that walks on the path map alone. It takes the stand where the body is or was last. The point can lie in the next column,
and the answer names the stand there. Headroom checks keep stands far enough apart vertically for the heights to
match at a shared border. Without those checks, a step and a stair to different stands of one column can give
different border heights. The same applies when a series of stairs turns around a corner and reaches another stand
above the first. Each cell is cut into four quarters, and the height is bilinear in each:

| Corner of a quarter | Height |
| --- | --- |
| The centre of the cell | The stored one, bit for bit |
| The middle of a border | The middle of both cells when a step or a stair joins them, in either direction. Otherwise the own one |
| The corner of the cell | The mean of all cells around it that steps or stairs join with this one, also over a third cell |

Where all four cells are joined that is the usual bilinear height. Both sides of a border that a body can cross see the
same values, so the height does not jump there. A wall, a drop or the edge of a footbridge has no part in it. When
stairs or steps climb around one corner until they come back over their beginning, one side of it can still differ.
`khaoz_nav_find_rests` finds the level nearest to a height that the caller gives, and whether the footprint fits there.
Both tell how deep the water in the column of the point stands over the feet. They allocate nothing.

**The level of a leg.** Ranks of two columns say nothing about each other, so a mover cannot compare the rank of a
waypoint with the rank under a body: a footbridge has rank 1 and its ramps rank 0. `khaoz_nav_world_check_levels`
[follows the level](src/worlddata/nav/leg_level.cpp) of the waypoint where the leg ends, by the notes, along the leg to
its point nearest to the feet and from there to the side to them. When the leg stays on one level, it begins at the
nearer end. There are three ways to the side, the straight one and one around either corner. One of them that says yes
is enough, so the answer does not depend on how the map lies.

| In the column of the feet | Answer |
| --- | --- |
| The level has a stand, and the feet rest on it: it is the nearest one to them, the lower of two, and the body is not under it | `YES` |
| The level has a stand, and the feet do not rest on it | `NO` |
| The level has a stand, and only the unknown slope of another floor leaves it open | `UNSURE` |
| The level has none, and another stand lies within a step of the feet | `NO`, the body is on another level |
| The level has none, and no other stand is that near | `UNSURE` |
| The world has no such column | `UNSURE` |

A wrong yes takes a waypoint on another floor. So only a stand says yes. Without one, beside a wall, over an edge or
behind a hole, a height alone cannot tell floors close above each other apart, however the level got there. The
creature goes on towards the waypoint, which always lies on a stand, and asks again. In the middle of that column the
answer is yes for feet within half the body's height of the height at rest, less half the millimetre below, so a body
that stops there loses a few ticks. One that cannot stop takes the walk to the next waypoint as the answer, or it
turns back to this one again and again.

*Heights.* The stands are compared by the height at which the body would rest at the very point of its feet, the one of
`khaoz_nav_rest_heights`. The height in the middle of a column is not enough: towards a corner a level can rise or fall
by a step and a half, which is more than the room between two floors of a low body. So a body at its very height at rest
on the stand of a waypoint is on the level of the leg in the whole column.

*Other floors.* A body is under a level that lies at least its height over the feet. It is on another floor when it fits
between the level and a captured surface that the feet are nearer to, whether or not anybody may stand there. Any other
body below a level is on its way up to it. A height is at least twice the radius here, and a step at least a
millimetre, or a body without one would lose its own level to rounding. Floors just the body's height apart can lie a
millimetre closer. Two rounded heights stay within that up to 16,384 m above or below zero, so the ground has to lie
there. Along X and Z the answers are the same 30 km out.

Only the height in the middle of its column is known of a surface. Towards the feet it can rise or fall by a step for
each cell, and on a slope a capsule rests above the floor straight under it, by up to
`radius * (sqrt(1 + 2 * (step / cell)^2) - 1)`. Where the feet could be on such a slope the answer is `UNSURE`. Under
the level a body needs its own height below it, right at the feet too, so the ground under a low floor is no question.
In the middle of a column only feet about half the body's height off the height at rest, or more, leave anything open,
so a creature that goes on gets its answer there. Ground nearer above a stand than the body's height is no floor
either, because a stand has that room free. A stand with steps to all sides rests as its floor slopes, and its height
at the feet says it. Between the middles of the columns that a step joins the ground counts as even: the bake has no
hollow or hump between them, and neither does a route.

*Rims.* The column under the middle of the feet decides, as it does for the start of a search and on a whole map. So a
body that hangs on the rim of a deck, with its middle beyond the edge, is on the level below. It goes on, comes down and
follows its route. `UNSURE` would hold it there when the waypoint lies right under it.

*Holes.* A level never goes on behind a hole: what stands there may be another deck behind a rail.

*Cost.* The heights at the feet take the neighbour columns, about as much work as all the rest. A block therefore stores
for each stand [how far its height can be from the middle one](src/worlddata/nav/rest_spread.cpp) within its column, and
the exact heights are only worked out where that range leaves the answer open. The range comes from the block alone. A
stand at the border of its block has none, so no neighbour can make it wrong and the order in which blocks come does not
matter. It takes four bytes for each surface and body, and nothing in a level block.

Ask for a body that something carries, or that has come down in the column where it lands. In the air over a deck the
answer can be yes. On the way to the first waypoint `from.rank` is `KHAOZ_NAV_NO_RANK`, and a greater one is refused as a
wrong argument. A leg gets `NO` when the list does not have the stand from which its level is followed: the one at its
nearer end, or where it ends when the level changes on the way.

The stand under a body has the rank that `khaoz_nav_find_rests` names when both can answer. It reads the column of the
feet alone, so it also answers where a block that the rest question needs around them is not loaded.

A view answers from the newest list. A route's ranks count in that list as long as `khaoz_nav_route_step` calls the
route current. `BLOCK` says that no way gave a yes and that one needs a block that exists and is not loaded. Every
column on the three ways lies within the body's radius of the leg when the feet do, the columns beside the feet lie
within half a cell more, and a current route holds the blocks of all of these, so such feet never get it. A question
that closed missing blocks is the exception: its route can pass closer to one. Ask with `close_missing` for the bodies
on such a route. A missing block then counts as one without any ground, the heights end level towards it as towards a
wall, and `BLOCK` never comes. A follower that takes a waypoint early stands farther from its next leg for some ticks.
It can get `BLOCK` or `UNSURE` there, and steers on until it comes closer. During a drop the route may be old. Pass the
drop then: the blocks that it holds answer, also when the newest list has others in their place, and every other block
that exists counts as missing. A landing in the last column before a block that the drop does not hold gets `BLOCK`
between its middle and that border, unless the body closes missing blocks.

**What a list checks.** A file cannot know which stands another square has. So a new list follows each step, note and
link that leaves one of its blocks, and refuses it with the column where the stand is missing. It looks again only at the
blocks beside the new ones. It also refuses a block of another frame, other rules or bodies, or of a square that does
not exist, one with a surface beyond the edge, and a cell centre that rounds into another column. The edge must begin
between two columns, because a point finds its column from there, as in a whole map.

The connected areas of the blocks are joined over the list, from both sides of every border, since each block only
knows its own ways out. An area that leads into a block which is not loaded counts as large.

Select `worlddata` to build the `worldstore` ABI, the internal C++ block store and the `worldmath`, `terrain`, `tiles` and `map` ABIs.

The internal [file snapshot reader](src/worlddata/files/file_read.hpp) opens a caller-selected path
or reads an admitted handle. It measures the opened regular file before allocating and probes one
byte past the measured extent. A changed extent reports the original length and bytes consumed.
The finished-path entry point follows links with the caller's authority.
The [confined folder reader](src/worlddata/files/folder_read.hpp) instead opens each component
relative to a held parent. It follows up to 40 links within the caller-selected root, enters at most
64 folders below the folder it starts in, admits hard links and mounted files, and keeps only path and
identity between reads. Content references use
the same walk and return a resolved path within the selected content root. The caller's starting
directory is located beneath that root by folder identity, even when the caller uses an alias.
On POSIX, identity includes the device, inode and birth time in nanoseconds. When birth time is
unavailable, it is zero. This lets a save distinguish a new folder from a previously saved
destination whose inode was recycled.
Absolute links compare the drive or share as text and verify alternate component spellings
against entries under trusted ancestors. Windows verifies the identity of a directory reopened
from a fallback handle name.
On Windows, files backed by storage filters retain their file or directory kind. Name-surrogate
reparse points go through the link policy.
The separate [folder writer](src/worlddata/files/folder_write.hpp) holds a nonwaiting lock
on the persistent lock file. It tells the caller when POSIX locking is unavailable and the save
can proceed without exclusivity. It creates files exclusively, flushes and closes a fresh file
before it can be renamed, and reports whether a rename took effect. Its visitor classifies one
entry at a time without following links.
Linux flushes files and directories with `fsync`, with unsupported directory barriers counted
as complete when the filesystem reports `EINVAL`. On macOS, use the process-exit flush for
staged region payloads and the power-loss flush for the manifest and directory barriers.
These use `fsync` and `F_FULLFSYNC` respectively. An unsupported full flush falls back to
`fsync`. First-save parent barriers cover the parents on the world's file system. POSIX uses
a volume barrier through the world handle if a writable parent denies a directory flush.
Parent folders the caller cannot write into can be skipped when a directory flush is denied.
Windows reopens a directory relative to its held handle for listing and verifies its identity.
It flushes file contents and requests handle-relative replacement or removal with POSIX semantics.
Filesystems that refuse those flags use the classic operation. Windows covers process exit.

The [tiles ABI](include/khaoz/khaoz_tiles.h) hashes counted bytes and exposes checked, owned refusal
details. A semantic refusal uses `KHAOZ_OK` with its presence flag set. Transport errors use the core
status codes. Detail reads report the required byte count without copying a prefix into a short buffer.
The caller releases the detail token after reading or discarding the refusal.

`khaoz_tiles_capture_world` keeps the original `world.json` bytes and their disk revision in
memory. `khaoz_tiles_open_world` admits that snapshot with the file's BOM and replacement
decoding, or with the optional UTF-8 output of a migration. The opened token provides the
manifest rows and the original bytes even after the capture is released. The reader admits
up to 128 MiB of manifest bytes and 256 planes. Above 1 MiB it counts JSON values and names
before the tree is built, up to 2,097,152. A limit refusal identifies the bound, its maximum
and the observed value.
The source in a refusal is display text, and callers can retain the exact path spelling they supplied.

Native tile lookups for marker names, archetype IDs and interned row text use SipHash-1-3 with
a process key from the operating system. Temporary duplicate checks use ordered containers while
visiting the original rows in file order.

`khaoz_tiles_read_region_file` returns authenticated bytes, and `khaoz_tiles_load_file_region`
decodes those bytes against the live plane count. Each region file is limited to 64 MiB. The
decoded file uses the same JSON value limit as a manifest. Each read tries the normal region filename,
then the lowercase digest-qualified `.new` name, then the normal name again. If none match,
the refusal describes the first normal attempt. Non-hex digests cannot generate a staged name.
`khaoz_tiles_share_region` gives the caller independent shares of the decoded layers and row blocks.
The shares stay valid after the region token is released.

`khaoz_tiles_open_prefab` reads raw UTF-8 JSONC from a caller-supplied path and returns
`KHAOZ_TILES_FILE_PREFAB_ROWS` in the prefab writer's row format. The token owns the rows
until `khaoz_tiles_release_file`. No file handle stays open. The reader checks dimensions,
placements and dense-layer lengths before handing over any rows.

`khaoz_tiles_save_prefab` encodes canonical prefab JSON and reads it back under the
file limits before writing. It follows the caller's parent
path and publishes a flushed, closed sibling file by replacing the destination. A folder
barrier records the replacement. A refused write removes its own scratch file, and a
publication whose durability could not be established reports `Uncertain`.

`khaoz_tiles_hash_region_blocks` borrows the immutable layer and row blocks. It streams
canonical region JSON into the digest in the same order and spelling as the region writer.

`khaoz_tiles_open_catalog` reads a caller-selected file of up to 64 MiB with BOM detection and
UTF replacement fallback. It validates the schema before binding catalog entries and returns
`KHAOZ_TILES_FILE_CATALOG_ROWS` through the file token. Every row's source text is empty because
the caller already owns the source name for the file.

`khaoz_tiles_resolve_content_path` resolves a relative reference with forward slashes against a base
directory inside a caller-selected content root. It follows safe links and returns an absolute real path in UTF-16
code units without a terminator. A short buffer gets the required count and no path prefix.

`khaoz_tiles_lock_world` takes the save lock of a world folder without waiting and can create the folder. `exclusive`
is zero on a drive without locks. The token holds the lock until `khaoz_tiles_release_file`, which frees it even while
a child process started in between still has the lock file open. `khaoz_tiles_finish_save`
completes a stopped save under that lock. `REPAIR` promotes staged regions whose exact names and bytes match the
manifest, and removes obsolete staging files. `VERIFY` also needs a readable manifest and
checks every region under its normal name. Both flush the manifest and its folder before they rename or remove anything. Region
files that the manifest does not name stay, because a stopped addition and a stopped removal look the same. The reply
counts promoted, removed and leftover scratch files. A failed directory listing names the
directory in the refusal source during planning and recovery.

`khaoz_tiles_plan_version_save` reserves the lock for one operation. The plan compares the
destination's manifest against the caller's known revisions, verifies retained region bytes and
encodes and reads back the replacement in memory. A resident region kept by canonical equality
passes the write path's limits and readback unless the tracked home revision already proves it
under the same layout. A carried region needs a matching entry and
payload in the destination, and must decode under the new layout. The caller can read the old and
new manifest snapshots and the region receipt before committing. Releasing the plan ends the
reservation. A commit spends the plan and ends its reservation. The caller releases its token
once after any outcome.

The native commit first flushes the selected manifest and its folders before recovering any
stage it needs. An interrupted publication can be visible before it is durable. The barrier
preserves the prior revision's payloads until the published revision is durable. Each changed
region is written to a new exclusive scratch file, flushed, closed,
then renamed to its digest-qualified stage. A matching stage from an earlier attempt supplies no
durability evidence. The regions directory barrier records the stages before publication. On a
first save, the world folder and parent barriers record the path to the regions folder, even
when an earlier attempt already created it. A save that adds the first region to an empty
world also records the regions directory entry before publication.

The manifest scratch file is flushed and closed before it replaces `world.json`. This rename
selects the new revision. POSIX then flushes the published manifest and world directory before
promoting any new region or deleting a departed region. Windows uses the handle-relative rename
as the process-exit boundary. Cleanup flushes the directories it changed. A normal region file
can be removed only when a manifest known to this save named it. Exact obsolete stage and scratch
names can be cleaned once the new manifest barrier has completed.
A blocked deletion leaves an unlisted normal region file. Recovery preserves it, and so does a save that starts
from the committed revision. The reply names only the first file that failed, which can be a stage. Never remove
a stage by hand, because it can be the only copy of a selected region. After `SavedWithLeftovers`, a normal region
file can go by hand only when `world.json` no longer lists its region.
A later addition at the same coordinate can replace it.

`Refused` leaves the prior revision selected and removes this attempt's scratch files and
unselected stages where the filesystem permits. When the revision changed, it removes only
its scratch files. `Uncertain` reports a publication whose durability
could not be established and stops before cleanup. A retry can accept either known revision.
`SavedWithLeftovers` records a durable new revision with pending cleanup. `Saved` completes both.
The process-exit guarantee applies on supported platforms. Power-loss durability applies on
local ext4 and APFS with a device that honours flushes. Windows and network filesystems have
the same ordering with no power-loss guarantee.

Ten doctest cases run the production transaction against a disk model that keeps visible and
durable state distinct. `worlddata.TilesSaveModelRetries` checks region selection after each
stop, each modeled power cut and a second interrupted save. `worlddata.TilesSaveModelBarriers`
checks what each omitted barrier can lose. `worlddata.TilesSaveModel` runs the other eight save
contracts. The entries run independently under Windows page heap.
`worlddata.TilesSaveKills` verifies the same save runner in separate processes on hosted runners
with `KE_SAVE_KILLS=1`. Without that opt-in it reports a skip. Product CI sets it where the world data tests run, in
`Test: native-worlddata-<rid>` for Linux and Windows and in the build job for macOS, and refuses a skip there through
`check-required-tests.py --require-save-kills`.
`KE_SAVE_STRACE=1` also checks the order of the flushes in a real system call trace. It needs `strace` on
Linux, which the offline build image does not have, so it runs by hand.

World math uses the vendored CORE-MATH routines to round single- and double-precision
exp, sin, cos, acos, pow and log2 to nearest. Callers use the default FP controls.
Math calls preserve those controls and may raise IEEE status flags. The managed
[WorldTrace test](../KhaozEngine.WorldData.Tests/MathTraceTests.cs) compares the
[committed math trace digest](../KhaozEngine.WorldData.Tests/Goldens/math.trace.sha256) on all four
shipping RIDs.

On each shipping RID, `worlddata.TilesTrace` and [TileTraceMatchesGolden](../KhaozEngine.WorldData.Tests/Tiles/TileTraceTests.cs)
replay the [same TileWorld commands](tests/fixtures/tiles/inventory.json). Both compare fields before
hashing the ordered result frames. C# cannot hold a layer of another length than a region or an empty
object slot, so the managed runner asks those worlds over legal stand-ins and takes each failure that
needs the broken content from the frozen oracle. A native
region holds a short layer but no empty slot either. The native runner puts an object of an unknown
archetype there and takes only the failures at such a slot from the recording. Resident
transitions share membership, live and indexed marker positions and unloaded hashes. The managed runner also checks source ownership, dirty state, unload
refusals and migration callbacks. The test gates validate the single `KETT`
record attached to each runner and the named companion results before printing the verified record.

The two little-endian streams start with `KETT`, the schema version, the 20 raw bytes of the
control commit and a common step count. A command carries a step, opcode and byte-counted payload.
Each result repeats the step and gives the field count. Each field has an id, type, presence flag,
byte length and value. Types and presence use one byte each. Other framing integers use four.
An absent field has no payload. Scalar text is strict UTF-8. Type `0x10` preserves literal UTF-16LE
code units without a BOM, including unpaired surrogates. Floating-point values preserve their bits
and the sign of zero. Only generated NaNs use a canonical representation in the digest.

A product query that fails emits these two fields in place of its product fields. A query that succeeds emits
neither.

| Field | Type | Value |
| --- | --- | --- |
| 900 | U8 | The `khaoz_tiles_outcome_kind` value, 1 to 4 |
| 901 | UTF-8 | The managed parameter name, absent when the exception carries none |

The frame leaves out key, plane and index, because the managed exceptions carry nothing else that both sides can
compare. Live tests check those. The oracle and the managed replay both call
[TileOutcomeRows](../KhaozEngine.WorldData.Tests/Tiles/Oracle/TileOutcomeRows.cs), which accepts the four exact
exception types and rethrows any other. The native replay uses
[tiles_outcome_rows.hpp](tests/tiles_outcome_rows.hpp).

The [digest list](tests/fixtures/tiles/tiles.sha256) covers each result frame, each family's frames
and the whole ordered sequence, excluding file headers. World data uses ARMv8 SHA-2 on macOS arm64 and
supported Linux arm64 processors, and the x86 SHA extensions on supported Windows and Linux x64 processors.
The scalar HACL* implementation handles other processors. The [vendor pin](third_party/README.md) and [file checksums](third_party/hacl/files.sha256)
identify the source. The [worlddata notices](notices/worlddata.json) include the attribution and
both licence files. `sha256_stream` in [sha256.hpp](src/worlddata/common/sha256.hpp) takes the same input piece by
piece, for a reader that never holds a whole file, and gives the digest of everything it has so far.

Before a runner replays a command, and before the CI gate accepts a receipt, a validator compares the
inventory's declarations with its own registry. The registries are written by hand in
[C++](tests/tiles_inventory.hpp), [C#](../KhaozEngine.WorldData.Tests/Tiles/TileInventory.cs) and
[Python](scripts/check-required-tests.py). None of them reads its values from another, from the inventory
or from the fixture generator, so a wrong declaration fails even when a receipt hash was recomputed over
it. Each registry fixes:

- The control commit and tree, the schema and `opcodeVersion` 1.
- All 25 families in opcode order, with their names, inclusive step ranges and exact common and pending
  counts, zeros included.
- The active families, which are the ones with common steps.
- Every retained step with its opcode and ordered executing sides, 420 common and 9 pending.
- One SHA-256 over the retained common records and one over the pending records. A record is the u32 step
  and opcode, the input bytes, the full expected frame and then the optional `nativeInput` string in UTF-8.
  A u32 byte length precedes each block, and a presence byte precedes the length of the optional string. The
  two `residencyCanonical` strings follow the common records as two more counted UTF-8 blocks. The digests
  cover the bytes that never reach a stream.
- The product segments that have landed, each with its first and last step.

The gate alone fixes `companions`, in the Python registry, because it is the only consumer that requires
their results. It holds the 96 managed and 37 native names and needs one passing result for each, and for
the six W0c witness cases.

No validator compares `engineFormat`, `formatCasesSha256`, `oracleApi`, `originalReadback` or
the `*Oracle` source records. Other managed tests check
`formatCasesSha256`, the two hashes in `catalogSchemaOracle` and parts of `engineFormat` and
`originalReadback`. The rest documents where the frozen rows came from.

The validator also matches every common entry with the streams by step, opcode, input bytes and complete
result frame. Edit, Unload, Delete and Reload frames keep only fields 2, 4, 5 and 6 for that comparison,
because the managed writer owns the others. Every other frame is compared whole.

Steps after the retained set come from the reviewed
[product step list](tests/fixtures/tiles/required-product-steps.tsv). Write and
review its records before generating any fixture. The list is tab separated with LF line endings and holds
one record per step in payload order.

The list must hold exactly the landed segments, every step from the first to the last, in the numeric order
of the 33 registered segments. To land a segment, add one line with its first and last step to the landed
list in all three registries. Segments can land in any order. A segment or a trailing step that disappears
from the list, the inventory and both streams together still fails, because the landed lists name it.

| Column | Value |
| --- | --- |
| `opcode` | Family number. |
| `segment` | First step of a landed segment. Its last step stays inside the same hundred. |
| `step` | Command step, contiguous within its segment. |
| `operation`, `case` | Names in printable ASCII without spaces. |
| `pair` | Edit pair id, or `-` for a control. |
| `phase` | `control`, `before` or `after`. The two rows of a pair are adjacent, share the segment and operation, and use an id that no other pair has. |

A product entry in the inventory repeats `operation`, `case`, `pair` and `phase` from its record. The
generator copies them from the list and stops when the list and the oracle's cases name different steps. The
native replay checks the operation name against the payload, while case, pair and phase names rest on review of
the list. Its executing sides are `managed` and `native-` followed by the lowercase family name. No digest
covers product entries, so an entry that carries `nativeInput` or another further field is refused. The
first segment of a family also adds the opcode to the active list in each language.

Steps 14001 to 14014 replay the [tile coordinate arithmetic](src/worlddata/tiles/tile_math.hpp). It has no C
export, so the native side calls the C++ functions and the managed side calls the shipping `TileCoord`,
`RegionCoord`, `TileRect` and `TileWorldSpace` conversions, with `BigInteger` for the wide values. Regions
floor, tile offsets and region origins wrap, and a rectangle whose origin, size or far edge leaves the signed
32-bit range is refused. A float converts to an integer as in C#: toward zero, saturating, with NaN as zero.
Squared distances and inclusive rectangle areas can pass 2^64, so `wide65` keeps one carry bit and compares it
before the low 64 bits. It is exact for differences up to 2^32 - 1 and extents up to 2^32.

A Coordinates payload is a u32 operation followed by 32-bit operands. Operations 2 to 5 can repeat the operand
group, and each group adds its fields to the result in order. Operations 1 and 6 take one group. The native
replay also compares the operation number with the name in the inventory entry.

| Operation | Operands of one group | Result fields |
| --- | --- | --- |
| 1 `region-of` | Tile x, z | Region x, z, then local x, z |
| 2 `region-rect` | Region x, z, offset x, z, margin | Moved region x, z, origin x, z, far edge x, z, then the rectangle grown by the margin. A refused edge or rectangle is absent. |
| 3 `truncate` | f32 value | i32 value |
| 4 `tile-space` | f32 tile x, z, tile size | World x, z, then tile x, z back in f32 and in f64 |
| 5 `square-sum` | Tile x, z, goal x, z | Low u64, u8 carry, then the order against the previous group, absent for the first |
| 6 `area` | Inclusive corners x0, z0, x1, z1 | Low u64, u8 carry |

Steps 14100 to 14115 replay the [corner and bilinear reads](src/worlddata/tiles/ground_lattice.hpp). Their payload
is a u32 operation, a u32 world count, the worlds and then the queries. Every value is 32 bits wide, and counts come
before their rows.

| Block | Values |
| --- | --- |
| World | Plane count, f32 plane height, f32 tile size, counted known-unloaded region x, z, then counted regions |
| Region | Region x, z, then its counted planes |
| Plane | Height count, fill in centimetres and counted index and height edits, then the length of a zeroed overlay shape layer. A length of -1 is an unallocated layer and has no fill or edits. |

A runner publishes every world on one document before the first query. It then answers all queries on each world in
order, so the rows of an earlier world come from a retained read. The shape layer only has to stay unread.

| Operation | Query | Result fields |
| --- | --- | --- |
| 7 `read-corner` | Mode (0 legacy, 1 strict), tile x, z, plane | 1 and 2 height in centimetres and metres, 3 and 4 owner, 5 source plane, 6 source centimetres, 7 authored. Strict adds 8 availability, 9 inspected count, one 10 and 11 pair per inspected key, then 12 and 13 blocking owner. |
| 8 `sample-bilinear` | f32 world x, z, plane | 1 height in metres |

Fields 3 to 7 are absent without an owner, 1 and 2 when strict finds none, and 12 and 13 when it does.

Steps 15001 to 15015 replay the [cell cuts and lattice positions](src/worlddata/tiles/ground_triangles.hpp). Their
payload has the frame of steps 14100 to 14115: a u32 operation, a u32 world count, the worlds and then the queries.
Every world is published before the first query.

| Block | Values |
| --- | --- |
| World | Plane count, f32 plane height, f32 tile size, then counted regions |
| Region | Region x, z, then its counted planes |
| Plane | Six layers in the order heights, underlay, overlay, overlay shape, overlay rotation, settings |
| Layer | Length, fill, then counted index and value edits. A length of -1 is an unallocated layer and ends there. |

| Operation | Query | Result fields |
| --- | --- | --- |
| 1 `is-drawable` | Tile x, z, plane | 1 drawable |
| 2 `describe-cell` | Include NoDraw (0 or 1), tile x, z, plane | 1 drawable, 2 underlay, 3 settings, 4 authored shape, 5 raw rotation, 6 overlay, 7 effective cut, 8 split, 9 triangle count, then per triangle 10 to 12 the A, B and C labels and 13 its overlay flag |
| 3 `lattice-position` | Label, tile x, z, plane, origin x, z | 1 to 3 the position in metres |

A field that the managed call never reads is present as zero.

Steps 15100 to 15105 replay the [region mesh](src/worlddata/tiles/ground_mesh.hpp) with the payload of steps 15001 to
15015 and one more operation. The native side calls the kernel. The managed side sizes and fills the C export on one
lease and compares it with `TileGroundTriangles.Build`.

| Operation | Query | Result fields |
| --- | --- | --- |
| 4 `build-mesh` | Region x, z, plane | 1 position count, 2 index count, then 3 to 5 for each position in metres and 6 for each index |

Steps 15200 to 15207 replay the [drawn ground sample](src/worlddata/tiles/ground_height.hpp) with the payload of steps
15001 to 15015 and two more operations. The native side calls the kernels. The managed side calls the C exports and
compares the bilinear height with `HeightAt`.

| Operation | Query | Result fields |
| --- | --- | --- |
| 5 `sample-ground` | f32 world x, z, plane | 1 found, 2 height in metres |
| 6 `sample-both` | f32 world x, z, plane | The fields of operation 5, then 3 the bilinear height in metres |

A miss has a height of zero. In operation 6 the two samples fail apart, and fields 900 and 901 replace only the fields
of the one that failed.

Steps 15300 to 15309 replay the [ground ray](src/worlddata/tiles/ground_ray.hpp) with the payload of steps 15001 to
15015 and one more operation. The native side calls the kernel. The managed side calls the C export and compares it
with `TileRaycast.Pick`.

| Operation | Query | Result fields |
| --- | --- | --- |
| 7 `raycast-ground` | f32 origin x, y, z, f32 direction x, y, z, f32 limit in metres, plane | 1 found, 2 to 4 the tile x, z and plane, 5 to 7 the point in metres, 8 the distance in metres |

Fields 2 to 8 are absent after a miss.

Steps 16001 to 16008 replay the [flag map kernel](src/worlddata/tiles/collision_map.hpp) and its two
[C exports](src/abi/tiles_map_abi.cpp). The native side publishes every patch of a step on one document through
the kernel and on another through the exports. It reads each version only after the last publication, so an
earlier read has to survive the later ones. The managed side applies the same patches to the shipping
`TileCollisionMap`, reads it after each one and compares it with the copies that the exports return for its state.

Their payload is a u32 operation, the i32 plane count, the counted tiles to read as x, z and plane, and then
patches to the end. A patch holds the counted regions to remove, the counted regions to write and the counted
final key order. A written region replaces every plane. It lists its nonzero flags as an index and the raw bits,
and the index counts tiles by plane, then Z, then X. The listed order is input to the kernel, and the managed
replay checks that its own map reaches the same order.

| Operation | Result fields after each patch |
| --- | --- |
| 1 `flags-at` | For each tile, whether its region is stored (1) and its u16 flags (2) |
| 2 `key-order` | The same, then the key count (3) and the x (4) and z (5) of each region in key order |

Steps 16100 to 16114 replay the [movement rules](src/worlddata/tiles/movement.hpp) and their two
[C exports](src/abi/tiles_movement_abi.cpp). Their payload has the same shape, with the counted queries in place of
the counted tiles, and every published version answers all queries in order. Every query value is 32 bits wide. The
native side asks the kernel and the exports. The managed side asks the shipping `TileCollision` after each patch and
the exports after the last one.

| Operation | Query | Result field |
| --- | --- | --- |
| 3 `can-stand` | Tile x, z and plane, body size | 1, whether the body can stand there |
| 4 `can-step` | Tile x, z and plane, direction, body size | 1, whether the body can take the step |

A query with a bad size or direction emits fields 900 and 901 instead. The case names use these words:

| Word | Meaning |
| --- | --- |
| own, mirror | The bit on the tile that a step leaves, and the bit for the same wall or corner on the tile that it enters |
| leg | One of the four straight crossings around a diagonal |
| lane, cross wall, lane wall | The track of one tile of a 2x2 body, a wall across it, and a wall between the two lanes |
| ahead, behind | On the tiles that a 2x2 body enters, and on the ones that it leaves |
| limit wrap | A step from the signed 32-bit limit to the opposite edge of the world |

Steps 16200 to 16209 replay the [full bake](src/worlddata/tiles/collision_bake.hpp). Their payload is a u32 operation, a
u32 world count, the worlds and then one u32 mode per bake, which is always 0. Every world answers all bakes in order. A
world of these steps is a world of the cell steps with two more blocks:

| Block | Values |
| --- | --- |
| Archetypes | Their count, then for each one its key, collision kind, size x and size z |
| Objects | For each region in order the count of its slots, then for each slot 0 for a null object, or 1 and the key, x, z, plane and turn |

A key is one UTF-16 unit. An object can also hold 0 for empty text and -1 for null. Kinds, sizes and turns are raw
values. Operation 5 `bake-collision` emits these fields, or fields 900 and 901 when the bake fails:

| Field | Value |
| --- | --- |
| 1, 2 | Plane count and region count |
| 3, 4 | Region x and z, for each region in map order, followed by its flag runs |
| 5, 6 | Length and u16 bits of one run of equal flags. The flags of a region go by plane, then Z, then X, and a run can cross into the next plane. |
| 7 | Operation count |
| 8, 9, 10 | Action, region x and region z of each operation, in order |

The native side asks the kernel. The managed side asks the exports and compares each world with the bake in place behind
`TileCollisionBaker` while it is live. An archetype that keeps its id is edited on the live catalogs.

Steps 16300 to 16308 replay the [rebake](src/worlddata/tiles/collision_rebake.hpp) as operation 6 `rebake-collision`.
Their payload holds the worlds of the bake steps, the counted prior maps and then rebakes to the end. A map is its
plane count and its counted regions in map order. Each region gives its x and z, then the flags of every plane, encoded
as a ground layer. A rebake is six values: the index of its map, the x, z, width and height of the rectangle, and the
plane. Every world answers all rebakes in order with the fields of operation 5.

These maps never had a region removed, so the native order is also the order of the managed dictionary. The native side
asks the kernel and reads every prior map again at the end. The managed side borrows live maps that stay as they are and
asks the export. It runs `TileCollisionBaker.Rebake`, the rebake in place, on copies of them while the world is live. The
frozen rebake changes a map before some exceptions. What it holds then is not a row, and the rebake in place changes nothing.
[TileRebakeParityTests](../KhaozEngine.WorldData.Tests/Tiles/TileRebakeParityTests.cs) compares it with the oracle.

Steps 17001 to 17012 and 17100 to 17106 replay the [path search](src/worlddata/tiles/pathfinder.hpp) and its two
[C exports](src/abi/tiles_path_abi.cpp). Their payload has the shape of steps 16100 to 16114, and every published
version answers all queries in order. A query is the start x, z and plane, the plane to search, the body size and the
radius, then the goal of operations 1 and 3 or the counted goals of operations 2 and 4 as x, z and plane. The native
side asks the kernel and the exports. The managed side asks the public `TilePathfinder` after each patch and the
exports after the last one. Each search keeps one scratch for a whole step, so a small window also runs in storage that
a larger one has used.

| Operation | Result fields |
| --- | --- |
| 1 `find-path` | 1 reached, 3 to 5 the x, z and plane of the end, 6 expanded cells, 7 searches, 8 step count, then 9 to 11 the x, z and plane of each step. Field 2 is absent. |
| 2 `find-path-to-any` | The same, with the index of the winning goal or -1 in field 2 |
| 3 `size-path`, 4 `size-path-to-any` | What operations 1 and 2 ask for without any scratch: 1 distances, 2 parents, 3 queue entries and 4 goal cells |

Fields 6 and 7 are what the query adds to the `CellsExpanded` and `SearchesRun` counters of the managed scratch. A
query with a bad radius, window or size emits fields 900 and 901 instead. In the case names a tile is absent when no
stored region holds it, and a goal is outside when the window does not reach it.

The managed side reads the distances and the parents off the arrays of a new `TilePathfinderScratch`. It does not
read the queue and the goal cells, so there it repeats the cell count and the length of the list. The arrays of the
largest radius take about 600 MB, so that side searches with the default radius there and only counts the cells of the largest
one.

Steps 18001 to 18011 replay the [object placement](src/worlddata/tiles/placement.hpp). The native side calls the kernel,
and asks `place_object` for each attached object whose key resolves. The managed side calls the C exports and compares
them with `TileObjectPlacement`. Their payload is operation 1 `place-object`, the counted worlds and the queries. Every
world is published before the first query.

| Block | Values |
| --- | --- |
| World | A world of steps 15001 to 15015, then its counted archetypes, then the counted object slots of each region |
| Archetype | Key, size x, size z, f32 yaw offset in degrees, roof |
| Object slot | 0 for an empty slot, or 1 and an object |
| Object | Id, key, x, z, plane, quarter turns |
| Attached query | 1, region x, region z, slot, x and z of the local origin |
| Supplied query | 0, an archetype, an object, x and z of the local origin |

A key is one character, 0 for empty text or -1 for null. The key and the roof of a supplied archetype name nothing. They
show that a supplied query ignores a listed archetype under the same key.

| Fields | Value | Present |
| --- | --- | --- |
| 1 | Whether the archetype resolved | Always |
| 2 to 5 | Region x, region z, slot, object id | Attached |
| 6 to 9 | Tile x, z, plane, quarter turns | Always |
| 10, 11 | The turned footprint in tiles | Resolved |
| 12 | Roof | Attached and resolved |
| 13 to 15 | Yaw in radians, then the cosine and sine of the planar basis | Resolved |
| 16 to 18 | The anchor in world metres | Resolved |
| 19, 20 | The anchor in metres from the local origin | Resolved |
| 21 to 36 | The matrix, M11 to M44 | Resolved |
| 37 to 40 | The orientation as x, y, z, w | Resolved |

A query that fails emits its outcome fields instead. In the case names a turn is one quarter turn, `held` marks the world
before the edit, and a lifted plane has no heights of its own. A tile or an origin is its x, then its z. Corner heights
run southwest, southeast, northwest, northeast around the tile under the anchor. A name leaves out plane 0, turn 0, a
missing offset and the origin of tile 0 0. Attached objects are asked for in slot order from slot 0, in region 0 0 unless
the name gives another.

Steps 19001 to 19009 replay the [walk rows](src/worlddata/tiles/walk_rows.hpp) and the reach of the catalog. The native
side calls the kernel. The managed side reads the rows through the C export and builds the same table from the live
document with `TileObjectPlacement`. The reach has no C export, so that side repeats the frozen rule. Their
payload is operation 1 `read-walk-surfaces`, the counted worlds and the queries. Every world is published before the first
query.

| Block | Values |
| --- | --- |
| World | A world of steps 18001 to 18011, then a surface list for each of its archetypes |
| Surface list | -1 for no list, or the counted slots |
| Surface slot | 0 for a null slot, or 1, f32 height, a mask of the extents given, then f32 min x, max x, min z, max z |
| Row query | 0, region x, region z, plane |
| Reach query | 1 |

The mask has bit 1 for min x, 2 for max x, 4 for min z and 8 for max z. The word of an extent that is not given is zero.

| Fields | Value | Present |
| --- | --- | --- |
| 1 | The reach in tiles, the whole answer to a reach query | Always |
| 2 | How many rows follow | Always |
| 3 to 7 | Region x, region z, plane, object slot, surface slot | Always |
| 8, 9 | Object id, and the archetype key in UTF-16LE | Always |
| 10 to 12 | Anchor tile x, z, plane | Always |
| 13, 14 | The turned footprint in tiles | Always |
| 15 | Whether the row is valid | Always |
| 16 to 19 | Mesh min x, max x, min z, max z | Valid |
| 20, 21 | The anchor in metres from the southwest corner of the region | Valid |
| 22 to 26 | The anchor in world metres as x and z, its height, the height of the surface over it, and the top | Valid |
| 27, 28 | The cosine and sine of the planar basis | Valid |
| 29 | Roof | Valid |

A row query that fails emits its outcome fields instead. O keeps no such table. Its oracle writes one row for each step
of the object and surface loops in `TryHeightAt` and `Raycast`, with the values they test a point against. In the case
names a deck is a filled slot, given by its height in metres. A reversed slot has its min at 1 and its max at -1.
Queries are for region 0 0 and plane 0 unless the name gives others, and `held` marks the world before the edit.

Steps 19100 to 19111 replay the two [walk queries](src/worlddata/tiles/walk_queries.hpp) with the payload of steps 19001
to 19009 and two more operations. The native side calls the kernels. The managed side calls the C exports and compares
them with `TileWalkSurfaces`.

| Operation | Query | Result fields |
| --- | --- | --- |
| 2 `sample-walk-surface` | f32 world x, z, plane | 1 found, 2 height in metres |
| 3 `raycast-walk-surface` | f32 origin x, y, z, f32 direction x, y, z, f32 limit in metres, plane | 1 found, 2 to 4 the tile x, z and plane, 5 to 7 the point in metres, 8 the distance in metres |

A height that is not found is zero, and fields 2 to 8 of a ray are absent after a miss. A query that fails emits its
outcome fields instead. The case names use the words of steps 19001 to 19009. A deck is given by its height over the
ground under it. A tile alone is asked for at its middle, and a ray goes straight down with a limit of 10 metres unless
the name says otherwise. Heights that end at corner 1 1 are a layer whose last element is that corner.

Steps 20001 to 20008 replay the [lowest corner](src/worlddata/tiles/lowest_corner.hpp) of a range. The native side calls
the kernel. The managed side calls the C export and compares it with `TileCollisionBoxes.LowestCornerCm`. The corners under
world extents have no C export, so that side repeats the frozen rule. Their payload is operation 1
`lowest-corner`, the counted worlds of steps 15001 to 15015 and the queries. Every world is published before the first
query.

| Block | Values |
| --- | --- |
| Range query | 0, plane, x0, x1, z0, z1 |
| Extents query | 1, plane, then f64 min x, max x, min z and max z in world metres, each as its low and its high word |

| Fields | Value | Present |
| --- | --- | --- |
| 1 to 4 | The x0, x1, z0 and z1 that the extents give inside the loaded regions | Extents |
| 5 | The lowest height in centimetres, 32767 for an empty range | Always |
| 6 | How many corners were read | Always |

A query that fails emits its outcome fields instead. In the case names a range is its x corners, then its z corners, and one
number stands for both ends. The highest and the lowest x or z are the ends of the signed 32-bit range, and `every-corner`
is the range between them. A region is its x, then its z, and its own corners are given by their local x and z. A level
region has one height on plane 0, and a lifted plane has no heights of its own. A name leaves out plane 0, and `held` marks
the world before the edit.

Steps 20100 to 20109 replay the [collision boxes](src/worlddata/tiles/collision_boxes.hpp). The native side calls the
kernel. The managed side calls the two C exports and compares them with `TileCollisionBoxes` on the live document. Their
payload is operation 2 `place-boxes`, the counted worlds and the queries. Every world is published before the first query.

| Block | Values |
| --- | --- |
| World | A world of steps 18001 to 18011, then the collision kind and the box list of each of its archetypes |
| Box list | -1 for no list, or the counted slots |
| Box slot | 0 for a null slot, or 1 and a box |
| Box | f32 min x, max x, min y, max y, min z, max z and yaw in degrees |
| Supplied query | 0, an archetype and an object of steps 18001 to 18011, then a box |
| Slot query | 1, region x, region z, object slot, box slot |
| Region query | 2, region x, region z, plane |

| Fields | Value | Present |
| --- | --- | --- |
| 1 | How many boxes follow, for a region query | Always |
| 2 | Whether the box was placed, for the other two | Always |
| 3 to 7 | Region x, region z, plane, object slot, box slot | Placed and not supplied |
| 8 | Object id | Placed and not supplied |
| 9 to 14 | Centre x, y, z, then half extents x, y, z | Placed |
| 15 to 17 | Bottom, top, and the turn in degrees | Placed |
| 18 to 21 | Orientation x, y, z, w | Placed |

A query that fails emits its outcome fields instead. In the case names a box runs from its min y, which stands for the
height over the ground under the anchor. A reversed box has its min at 1 and its max at -1. Turns count quarter turns of
the object, an offset belongs to its archetype and a box yaw to the box, and each is 0 unless given. Queries are for region
0 0 and plane 0 unless the name gives others, and `held` marks the world before the edit.

Steps 20200 to 20209 replay the [authored physics rows](src/worlddata/tiles/physics_rows.hpp), the collision boxes and the
walk decks of one region. The native side calls the kernel. The managed side calls the C export and compares its boxes with
`TileCollisionBoxes` on the live document. Their payload is operation 3 `read-physics-rows`, the counted worlds and the
queries. Every world is published before the first query.

| Block | Values |
| --- | --- |
| World | A world of steps 19001 to 19009, then the collision kind and the box list of steps 20100 to 20109 for each of its archetypes |
| Query | Region x, region z, plane, f32 deck thickness |

| Fields | Value |
| --- | --- |
| 1, 2 | How many boxes and how many decks follow, the boxes first |
| 3 | The `TileColliderKind`, 3 for a box and 4 for a deck |
| 4 to 6 | Region x, region z, plane |
| 7, 8 | Object slot, then the slot in the box list or the surface list |
| 9 | Object id |
| 10 to 15 | Centre x, y, z, then half extents x, y, z |
| 16 to 19 | Orientation x, y, z, w |

A query that fails emits its outcome fields instead. The case names list objects in slot order and follow the names of
steps 19001 to 19009 for decks and of steps 20100 to 20109 for boxes. Queries are for region 0 0 unless the name gives
others.

`TileAuthoredProjectionTests` reads the same commands and frames in the tile physics tests. It compares the authored
object and walk surface rows from `khaoz_tiles_read_colliders` with the frozen rows. It checks the order, kind, id, pose
and half extents. The native trace also covers invalid deck thicknesses, short layers and empty object slots.

Steps 21001 to 21007 replay the [water mask cut](src/worlddata/tiles/water_mask.hpp). The native side calls the kernel. The
managed side calls the C export and compares it with `TileWaterBodies`. Their payload is operation 1 `cover-mask` and the
counted masks. A mask is its width, its height and one word for each cell, 0 or 1, by z and then x. Each mask is cut in
rectangle mode and then in component mode, and each cut gives all of these fields.

| Fields | Value |
| --- | --- |
| 1 | How many rectangles follow |
| 2 to 5 | The x, z, width and height of each rectangle, in cells |
| 6 | How many bodies follow, which is 0 in rectangle mode |
| 7, 8 | The first rectangle of each body and how many it has |

In the case names a mask is its rows from z 0 on with a slash between them, and `#` is a covered cell. A mask without cells
is its width and height.

Steps 21100 to 21109 replay the [water of a document](src/worlddata/tiles/water_bodies.hpp). The native side calls the
kernel. The managed side calls the C exports and compares them with `TileWaterBodies` on the live document. Their payload is
the operation, the counted worlds and the queries. Every world is published before the first query, and every query runs
on every world.

| Operation | Query | Fields |
| --- | --- | --- |
| 2 `is-water` | Tile x, tile z, plane | 1, whether the tile is water |
| 3 `read-water` | Region x, region z, plane | 1 to 8 as for a mask in component mode, in world tiles, and 9 after each field 8, the f32 surface height in metres |

A world is one of steps 15001 to 15015, then its counted materials as key, id and kind, then the counted keys of its known
but unloaded regions. A query that fails emits its outcome fields instead. In the case names water is key 4 and soil key 9
unless the name gives keys, tiles and corners are in world tiles, and a tile that no name covers is void. Queries are for
region 0 0 and plane 0 unless the name gives others, and `held` marks the world before the edit.

Steps 22001 to 22008 replay the
[clearance mesh checks and samples](src/worlddata/include/khaoz/worlddata/tiles_mesh.hpp), which have no C export. The
native side runs the kernel. The managed side runs the shipping `ClearanceMesh` and `ClearanceSamples`. Their payload is
a u32 operation and the counted meshes. A mesh is its counted positions as f32 x, y and z, then its counted i32 indices.
A mesh of operation 2 ends with its counted f32 pitches.

| Operation | Result fields |
| --- | --- |
| 1 `validate-mesh` | For each mesh, 1 accepted, 2 the parameter at fault and 3 the first element at fault. An accepted mesh adds 4 to 6 the lowest corner of its bounds, 7 to 9 the highest one, 10 the position count, 11 to 13 for each position, 14 the index count and 15 for each index. |
| 2 `sample-mesh` | For each pitch of each mesh, 1 accepted and 2 the parameter at fault. An accepted pitch adds 3 the point count and 4 to 6 for each point in visiting order. |

Field 2 is absent without a fault. Field 3 is absent as well when the number of indices is at fault. The managed
exception names its element only in the message, so the managed side finds it by offering each element alone. In the case
names a position or an index is its place in its list, counted from zero, and the letters of an edge are the authored
corners of its triangle.

Steps 22100 to 22108 replay the [clearance solid](src/worlddata/tiles/clearance_solid.hpp) beside the samples of the same
mesh, again without a C export. The managed side runs the shipping `ClearanceSolid` and `ClearanceSamples`. A mesh in
their payload is followed by its f32 cell size, its u32 product mask (1 samples, 2 solid) and its counted f32 points.

| Operation | Result fields |
| --- | --- |
| 3 `prepare-geometry` | For each mesh, the products of its mask. Samples give fields 1 to 6 as in operation 2, at a pitch of the cell size. The solid gives 7 accepted, 8 the parameter at fault and 9 the i64 cell count that the budget refused. An accepted solid adds 10 the depth at each point. |

Fields 8 and 9 are absent without their fault. A product outside the mask has no field at all, and points without an
accepted solid give none. A cell in the case names is its place along x and z, counted from zero. A one-point triangle
uses one position three times, so it fills one cell.

Steps 22200 to 22207 replay the [clearance probe](src/worlddata/tiles/clearance_probe.hpp), which has no C export either.
The managed side runs the shipping `ClearanceProbe` and `Matrix4x4.Invert`. A matrix is its 16 f32 values from M11 to M44.

| Operation | Payload | Result fields |
| --- | --- | --- |
| 4 `world-bounds` | Counted meshes, each with its counted matrices | For each matrix, 1 and 2 the lowest x and z, 3 and 4 the highest |
| 5 `invert-obstacle` | Counted matrices | For each matrix, 1 inverted, then 2 to 17 the inverse |
| 6 `probe-depth` | Counted pairs. A pair is the subject mesh, its f32 pitch and its matrix, then the obstacle mesh, its f32 cell size and its matrix, then the counted f32 tolerances | For each tolerance, 1 inverted, 2 the parameter at fault, 3 found, 4 the depth and 5 to 7 the world point |

A singular matrix of operation 5 has field 1 alone, and a singular obstacle has fields 1 and 2 alone. Field 2 is absent for
any other obstacle. Fields 4 to 7 follow only a penetration. In the case names a subject is its points, and the 8x8 cell
solid has cells of 0.5 from -2 to 2 in x and z and fills the heights from -1 to 1. A tolerance belongs to every pair named
since the last one.

.NET inverts a matrix and adds a product in more than one way, as the kernel section below says. These rows hold only
inputs on which all ways agree, and the native replay runs every step in all four forms. The answers that differ are in
[clearance-forms.json](tests/fixtures/tiles/clearance-forms.json), outside the streams. Each entry has the payload of an
operation and one result frame for each form, with the operation in place of the step. The frames come from the shipping
probe on .NET 10.0.16: `fusedCofactor` on osx-arm64, `fusedSse` on osx-x64, `sse` there without FMA and `cofactor` there
with `DOTNET_EnableHWIntrinsic=0`. `TileProbeParityTests` finds the form of its own runtime and compares that frame, so
it fails when a .NET update changes one. `TilesProbe` compares the kernel with all four frames. The oracle generator does
not write this file, because one runtime shows one form. To capture it again, run `TileProbeRows.Answer` on each input
under each of the four runtimes, encode the rows with `TileRowCodec.EncodeFrame` and the operation as the step, and then
run `TilesProbe`.

Steps 22300 to 22310 replay the [clearance schedule](src/worlddata/tiles/clearance_plan.hpp), which
`khaoz_tiles_prepare_clearance` hands out. The payload is u32 operation 7 `plan-clearance` and the counted worlds of one
document. The native side makes all plans first and reads them once the document is gone. The managed side takes fields 1
to 4 from the export. The export has no more than those, so fields 5 to 13 come from the shipping
`TileWorldClearance.Check`, which shows them through its issues and overlaps on chosen meshes.

| Part of a world | Words |
| --- | --- |
| Settings | 0 for none. Otherwise 1, the waiver text and the counted rules, each with its subject and its obstacle tags |
| Counted archetypes | The key as one unit, the id text, the mesh text and the tags |
| Counted regions | Region x, region z and the counted slots. A slot is 0 for a null object, or 1, the key and the tags |

A text is its unit count and its UTF-16 units, one per word, and a tag list is its count and its texts. A count of -1 is
null. In a slot, key 0 is an empty text and -1 is null. Object ids count every slot of a world from 1, null ones included.

| Fields | Value |
| --- | --- |
| 1 | The mesh count |
| 2 to 4 | For each mesh, its ordinal, its reference as raw UTF-16 and its products as U8, 1 samples and 2 solid |
| 5 and 6 | The count of pieces that a rule needs, then the ordinal of the mesh of each. A blank reference has none, so its field is absent |
| 7 | The rule count |
| 8 and 9 | For each rule, whether the catalog lacks its subject tags, then its obstacle tags |
| 10 to 13 | For each rule, the subject count with each i64 object id, then the same for the obstacles |

A world whose check fails emits its outcome fields instead. In the case names an archetype is its key, and its id and its
mesh are the same letter unless the name gives them. A subject is tagged s and an obstacle o, and the rule is s over o.
The objects are in region 0 0 without a tag list of their own. All of that holds unless the name gives others.

Steps 22400 to 22413 replay the [clearance rules](src/worlddata/tiles/clearance_query.hpp). The native side holds each plan
until its document is gone, and then runs the kernel on every world in all four forms of the arithmetic that the probe steps
describe. The managed side takes its rows from `khaoz_tiles_check_clearance`, in the form of its own runtime. It also runs
the shipping `TileWorldClearance.Check` and the [managed adapter](../KhaozEngine.TileWorld/README.md#clearance-snapshot)
of the native check, each on fresh meshes. Of both it compares the code, the region, the tile and the overlap of each issue,
or the exception with its parameter, and both have to ask for the same meshes in the same order. They show the other fields
only in their messages, so those are compared with the frozen check alone.

| Operation | Payload | Result fields |
| --- | --- | --- |
| 8 `check-clearance` | The counted worlds of one document | The fields below for each world |
| 9 `sort-ids` | Counted lists of counted i64 ids, each as its low and then its high word | For each list, 1 its count, then 2 the original place of each id in sorted order |

A world is one of steps 18001 to 18011, followed by these words:

| Part of a world | Words |
| --- | --- |
| Settings | The f32 cell size, the waiver text and the counted rules, each with its name, its subject tags, its obstacle tags and its f32 tolerance |
| Archetypes | For each one, its id, its mesh and its tags |
| Objects | For each one, its tags |
| Counted sources | A mesh text and u32 0 for geometry, 2 for none, 3 for none on success or 4 for a refused argument. Geometry is followed by a mesh of steps 22001 to 22008 |

Texts and tag lists are as in the schedule above.

| Fields | Value |
| --- | --- |
| 1 | The issue count |
| 2 | For each issue its kind as U8: 1 rule, 2 mesh, 3 overlap |
| 3 and 4 | A rule issue: the rule name, and whether its obstacle side is the missing one |
| 5 to 10 | A mesh issue: the archetype id, the mesh, the reason, the requested cells as I64, the parameter at fault and the element at fault. The reason is 1 for a blank mesh, 2 to 4 as in the sources, 5 for refused geometry and 6 for too many cells. The mesh is absent when it is blank, the cells are there only for reason 6, and the parameter and element only for reason 5 |
| 3 and 11 to 18 | An overlap: the rule name, region x and z, tile x and z, plane, subject id, obstacle id and depth |
| 19 to 23 | Behind the outcome fields of a check that failed: the region x and z that lists the object, its slot, its i64 id and its plane |

The names follow the ones of the schedule steps, and a number behind an archetype is the object id. The rule has a
tolerance of zero and the cell size is 1. An archetype covers one tile and has no yaw offset, and an object is not turned.
A dot is one point half a metre above its anchor. A slab is 2 by 2 metres and stands at its anchor height with a flat top
2 metres up. All of that holds unless the name gives others.

Steps 22500 to 22509 replay [clearance reports](src/worlddata/tiles/clearance_result.hpp), which hold every identifier behind
an issue. Both sides take their rows from `khaoz_tiles_check_clearance` and `khaoz_tiles_read_clearance_issues`, and read
each result once its plan and its document are gone. The native side does so in all four forms. The operation is 10
`report-clearance`, and its worlds are those of operation 8. An issue has the fields of operation 8 with another field 6,
and then fields 24 to 31:

| Fields | Value |
| --- | --- |
| 6 | A mesh issue: the mesh as the archetype holds it, so a blank one keeps its text. Null is absent |
| 24 and 25 | A rule issue: the tag count of the missing side, then each tag |
| 26 | A mesh issue: the ordinal of the mesh in the order of the loads. A blank mesh has none, so its field is absent |
| 27 to 31 | An overlap: the key of the subject, the key of the obstacle, then tile x, tile z and plane of the obstacle |

The names follow the ones of the rule steps. A position, an index and its place are counted from zero, and `u-` stands
before a UTF-16 unit in hexadecimal. In step 22501 a mesh of three positions has them at 0 0 0, 1 0 0 and 0 0 1. The worlds of
steps 22504 to 22509 have two planes and the earlier ones have one. The ground has a height of zero, and each plane is 3
metres above the last. An object stands on tile 0 0 of plane 0. All of that holds unless the name gives others.

Steps 23001 to 23019 replay the builders of the [Height](src/worlddata/tiles/height_channel.hpp) and
[Ground](src/worlddata/tiles/ground_channel.hpp) channels, which have no C export. The native side calls the builders on
each version of one document, and holds every version until the last answer. The managed side makes each row from the live
document, with `CornerHeightCm`, `TryReadCornerHeight`, `TryDescribe` and `LatticePosition`. Their payload is a u32
operation, the counted worlds and then the queries. A world is one of steps 15001 to 15015 with the counted known unloaded
regions before its regions. A query is region x, z and plane. Every world answers every query.

| Operation | Rows |
| --- | --- |
| 1 `build-height` | The 67 by 67 corners |
| 2 `build-ground` | The 68 by 68 cells, then the triangles |

A channel has too many rows for a stream, so an answer holds a digest over all of them and shows a few in full:

| Fields | Value |
| --- | --- |
| 1, 2 | The corner or cell count, then the triangle count of Ground |
| 3 | SHA-256 over every row in the order of the channel, triangles last |
| 4 to 6 | The origin x and z in tiles, and the metres per tile |
| 7, 8 | Before each shown row, its x and z in the region, with a halo row below 0 or past the core |
| 10 to 17 | A corner as legacy reads it: centimetres, metres, whether it has an owner, the owner x and z, source plane, source centimetres and authored |
| 20 to 27 | The same as strict reads it |
| 30 to 35 | Availability, the x and z of four inspected regions as 31 and 32, their count, then the blocking owner x and z |
| 40 to 49 | A cell: underlay, overlay, settings, authored shape, raw rotation, effective cut, split, drawable, triangle offset and triangle count |
| 50 to 58 | A triangle: label, x, y and z for each of A, B and C, then the overlay flag, the source x, z and plane, and the ordinal |

The digest takes the fields of a row in that order, little-endian at the width that the channel stores, with a flag as one
byte. A field without a meaning goes in as zero, in the digest and in a shown row. Those are the owner of a sample without
one, an inspected region past the count and the blocking owner of an available corner. The shown rows are the first and
the last row, both ends of the core and one row on each seam. After them come the rows that the edit or the special case of
the step touches, or one of each kind when it touches a whole seam. A shown cell is followed by its triangles.

Steps 23100 to 23114 replay the builders of the [Materials](src/worlddata/tiles/materials_channel.hpp) and
[Water](src/worlddata/tiles/water_channel.hpp) channels in the same way. The managed side loads each catalog and edits it
live, and takes water from `TileWaterBodies.Collect` on the live document. A material from a file gets one in a temporary
folder, and both sides give its name without that folder.

| Operation | Payload | Rows |
| --- | --- | --- |
| 3 `build-materials` | The counted catalogs, each with its counted materials. A material is fields 70 to 96 as words. The flag of a text or a scalar comes first and its value follows only when the flag is set. A text is its counted UTF-16 units | 1 the material count, then 70 to 96 for each material |
| 4 `build-water` | The one of operation 3 `read-water` in steps 21100 to 21109 | 1 the body count, 2 the rectangle count, 4 to 6 the origin as above, then 60 to 62 for each body and 63 to 66 for each rectangle |

| Fields | Value |
| --- | --- |
| 60 to 62 | A body: surface height in metres, rectangle offset and rectangle count |
| 63 to 66 | A rectangle: x, z, width and height |
| 70 to 72 | A material: lookup key, record id and the kind as its number |
| 73 to 79 | Name, color, texture, normal texture, roughness texture, height texture and source name as UTF-16 units |
| 80 | Whether the source is a file |
| 81 to 84 | Texture repeats per metre and height blend sharpness, each as its value and whether it is present |
| 85 to 89 | Whether there is a feather record, then its width and its breakup as value and presence |
| 90 | The anti-tiling as its number |
| 91 to 96 | Whether there is a steep record, its material key, then both thresholds as value and presence |

Every row is shown, so these steps have no digest. The value of an absent scalar is part of the rows and is zero. The native
side checks the range of each text before it reads it. In the case names a key belongs to a material, and a corner or a
height is in the units of the water steps.

Steps 23200 to 23216 replay the builders of the [Walk](src/worlddata/tiles/walk_channel.hpp) and
[Reach](src/worlddata/tiles/reach_channel.hpp) channels in the same way. Their payload is a u32 operation, the counted
worlds of steps 19001 to 19009 and then region x, z and plane queries. The managed side places each surface in the live
document, as in those steps. O has no Reach. Its oracle scans every resident region and takes no list from the builder,
because two sides with the same list would agree on a missing deck. It adds up the box from the ends of the deck, where
the builder takes the four corners.

| Operation | Rows |
| --- | --- |
| 5 `build-walk` | One for each surface slot |
| 6 `build-reach` | One for each source |

| Fields | Value |
| --- | --- |
| 1 | The row count |
| 4 to 6 | Walk only: the origin x and z in tiles, and the metres per tile |
| 100 to 106 | A surface: region x, region z, plane, object slot, surface slot, object id, then the archetype key in UTF-16LE |
| 107 to 111 | Anchor tile x, z and plane, then the turned footprint x and z in tiles |
| 112 to 119 | Mesh min x, max x, min z and max z, the anchor x and z in the region, then the anchor x and z in the world, all in metres |
| 120 to 126 | The anchor height, the height of the surface over it, the top, the cosine, the sine, roof and valid |
| 130 to 134 | A source: region x, region z, plane, object slot, surface slot |

Every row is there in full. A field that an invalid row does not define goes in as zero. Queries are for region 0 0 and
plane 0 unless the name gives others, a tile is its x and then its z, and `held` marks the world before the edit.

Steps 23300 to 23317 replay the builders of the [Objects](src/worlddata/tiles/objects_channel.hpp) and
[Archetypes](src/worlddata/tiles/archetypes_channel.hpp) channels and of the
[world description](src/worlddata/tiles/world_description.hpp) in the same way. The managed side places each object of the
live document as steps 18001 to 18011 do, lists the archetypes that `TileWorldCatalogs.Archetype` finds by their key, and
edits one document from world to world. No load accepts an empty archetype key, so the catalogs of these steps are put
together from rows.

| Operation | Payload | Rows |
| --- | --- | --- |
| 7 `build-objects` | The counted worlds of steps 18001 to 18011, then region x, z and plane queries. A key above 65535 is a code point that takes two UTF-16 units | 1 the object count, 4 to 6 the origin as above, then 140 to 154 for each object |
| 8 `build-archetypes` | The counted catalogs, each with its counted archetypes: lookup key, record id, mesh, LOD mesh, size x and z, yaw offset, collision, roof, tags, source name and file flag. The flag of a text or of a tag list comes first and its value follows only when the flag is set. A text is its counted UTF-16 units, and a list is its counted texts | 1 the archetype count, 2 the tag count, then 160 to 171 for each archetype and 172 for each tag |
| 9 `describe-world` | The counted worlds: plane count, tile size, plane height, the counted residents in the order of the document, then the counted unloaded regions, each as x and z | 1 the resident count, 2 the unloaded count, 180 and 181, then 182 and 183 for each resident and 184 and 185 for each unloaded region |

| Fields | Value |
| --- | --- |
| 140 to 142 | An object: slot, id, then the archetype key as UTF-16 units |
| 143 to 146 | Anchor tile x, z and plane, then the stored rotation |
| 147 to 150 | Resolved, roof, then the turned footprint x and z in tiles |
| 151 to 154 | The anchor x and z in the region and the anchor height in metres, then the yaw in radians |
| 160 to 163 | An archetype: lookup key, mesh, LOD mesh and source name as UTF-16 units |
| 164 to 167 | Whether the source is a file, roof, then the footprint x and z in tiles before any turn |
| 168, 169 | Yaw offset in degrees, then the collision as its number |
| 170 to 172 | Tag offset and tag count, and for each tag its UTF-16 units |
| 180 to 185 | Plane count, metres per tile, then the x and z of a resident and the x and z of an unloaded region |

Every row is there in full. The placement of an object whose key resolves to nothing goes in as zero.

Steps 24001 to 24020 replay the [object pass](src/worlddata/tiles/cover_objects.hpp) and the
[sample](src/worlddata/tiles/cover_surface.hpp) of [ground cover](#ground-cover). The oracle is
[a copy of `TileFoliageSurface`](../KhaozEngine.WorldData.Tests/Tiles/Oracle/CoverSampleOracle.cs) over plain values.
The managed side of the trace runs that copy over live documents, catalogs and layers, because this test project does not
reference the renderer. `TileFoliageOracleParityTests` in `KhaozEngine.Render.Tests` compiles the same file and compares
it with the shipping surface.

| Operation | Payload | Rows |
| --- | --- | --- |
| 1 `sample-cover` | The counted worlds, then the queries that each of them answers. A world is one of steps 18001 to 18011, the collision and tags of each archetype, the tags of each object slot, the counted materials as key, id and kind, the counted unloaded regions and the counted layers. A layer is its plane, origin x and z, cell size, width, height, counted density, counted allowed underlays, the switches for indoors and solid objects, door clearance and edge fade. A query is region x and z, layer, a flag for smooth normals, then the point as world x and z | 1 to 7 for each sample, or 900 and 901 for a failed one |

| Fields | Value |
| --- | --- |
| 1 | Height in metres |
| 2 to 4 | Normal x, y and z |
| 5 | Density from 0 to 1 |
| 6 | The first rule that took the density: 0 none, 1 zero raster, 2 absent region, 3 void underlay, 4 underlay not allowed, 5 water, 6 indoors, 7 solid object, 8 roof, 9 door, 10 edge fade |
| 7 | The material that the rules read, or zero |

The region of a query is the one that the native side collects the objects for. It takes them from every region of the
world.

Steps 24021 to 24029 replay the [batch](src/worlddata/tiles/cover_channel.hpp) of a region, its
[lattice](src/worlddata/tiles/cover_settings.hpp) and the [matrix](#instance-matrix) of a plant. The oracle is
[a copy of the distribution](../KhaozEngine.WorldData.Tests/Tiles/Oracle/CoverBatchOracle.cs) over the copied sample. The
managed side runs the live distribution over that sample, and `TileFoliageOracleParityTests` compares both copies with the
direct and the captured build of the renderer.

| Operation | Payload | Rows |
| --- | --- | --- |
| 2 `build-cover` | The counted worlds, then the queries that each of them answers. A world is one of steps 24001 to 24020, then for each layer the seed, spacing, scale range, root offset and counted models as key and weight, then a flag that is one when the captured build of the managed side has other rows. A query is region x and z, a flag for smooth normals and a quality | 1 to 3, then 10 to 21 for each instance, 30 to 33 for each layer and 40 for each model |
| 3 `lay-lattice` | Counted rows of region x and z, tile size and spacing | 50 to 54 for each |
| 4 `transform-cover` | Counted rows of position, normal, scale and yaw, then the 16 elements that the managed evaluator made of them | 60 to 75 for each |

| Fields | Value |
| --- | --- |
| 1 to 3 | How many instances, layers and models |
| 10, 11 | Layer and model of an instance |
| 12 to 20 | Position, normal, scale, yaw and thinning rank |
| 21 | Whether a reader draws it at the quality of the query |
| 30 to 33 | Model offset and count, instance offset and count of a layer |
| 40 | The key of a model as UTF-16 units |
| 50 | 0 addresses, 1 an area without a width or a depth, 2 refused |
| 51 to 54 | First and last address on x, then on z. An empty area has 0 and -1, a refused one zeros. |
| 60 to 75 | The matrix row by row. M11, M12, M13, M31, M32 and M33 are one when they are within the bound of the held element. |

Steps 24100 to 24112 build [world interiors](#world-interiors) and take the
[five steps of a reader](#from-the-rows-to-an-interior-cut) on their rows. Those steps are in
[tiles_interior_steps.hpp](tests/tiles_interior_steps.hpp), one function each, over the public headers alone. They are the
worked example for a renderer. The oracle calls `TileWorldInteriors.Collect` itself, which stands
[beside it](../KhaozEngine.WorldData.Tests/Tiles/Oracle/TileWorldInteriors.cs) as the reference and in no package. The
generator refuses a checkout whose collector is not the pinned one, apart from its namespace. `Collect` throws as soon as a region stands at an end of the coordinate range, so
only native tests cover rooms there.

Steps 24113 to 24116 ask the [indoor fill](#indoor-fill). `TileInteriorFill` is internal to the renderer, which this test
project does not reference, so the oracle is
[a copy over plain regions](../KhaozEngine.WorldData.Tests/Tiles/Oracle/InteriorFillOracle.cs).
`TileInteriorFillOracleParityTests` in `KhaozEngine.Render.Tests` compiles the same file and compares it with the shipping
fill.

| Operation | Payload | Rows |
| --- | --- | --- |
| 10 `collect-interiors` | The counted worlds. A world is one of steps 18001 to 18011, then collision, record id key and mesh key of each archetype. The counted mesh sets follow, each with its counted meshes, and a mesh is its key and a mesh of steps 22001 to 22008. Then the windows that each world answers: mesh set, least x and z, cell size and cells | 1 the room count, 2 the roof count, 3 the finding count, 100 to 102, then 103 to 113 for each room, 114 to 130 for each roof and 131 to 136 for each finding |
| 11 `fill-interior` | The counted worlds of steps 15001 to 15015, then the seeds that each of them answers as tile x, z and plane | 1 the run count, 140 to 149, then 150 to 152 for each run |

| Fields | Value |
| --- | --- |
| 100 to 102 | `cell_metres`, then base and step of the height encoding |
| 103 to 110 | The outline of a room as x and z: southwest, southeast, northeast, northwest |
| 111 to 113 | Floor and ceiling in metres, then the number of readable roofs |
| 114 to 130 | A readable roof of the rooms in their order: the matrix row by row, then the number of its samples |
| 131 to 136 | A finding: the code of the managed issue, object id, archetype key, then tile x, z and plane. A coarse step has zeros and no key |
| 140 to 142 | The number of the refusal reason, then the region in its key |
| 143 to 149 | Plane, tile count, bounds as x, z, width and height, then whether the fill was cut off |
| 150 to 152 | Tiles that follow each other in x: the first x, z and their number |

A wrong digest names no row. Set `KETT_ROWS` to an existing empty folder and run both drivers, and each writes every row of
these steps there. Files of an earlier run would count as this one's, because the native driver stops at its first
difference. Then [compare-tile-rows.py](scripts/compare-tile-rows.py) with that folder names the first step, row and field
that differs, with both values. A float is written as its bits. A text stands in quotes, with `\u` and four digits for a
unit that is not printable ASCII, and an absent one is the bare word `absent`:

```sh
KETT_ROWS=/tmp/rows ctest --test-dir "$build" -R 'worlddata\.TilesTrace'
KETT_ROWS=/tmp/rows dotnet test KhaozEngine.WorldData.Tests -c Release --no-build --filter "FullyQualifiedName~TileTraceTests"
python3 native/scripts/compare-tile-rows.py /tmp/rows
```

**Map surface pages**

The private world data reader opens directory, index and patch files by their lowercase SHA-256
names. It checks the opened file's length, end of stream and raw byte digest before using the bytes.
The folder source resolves its UTF-8 root at construction, using the current working directory and
normalizing relative segments before it follows links. A folder, pipe or device at the payload path
is a corrupt store. The reader refuses pipes without waiting for a writer. On Windows ordinary roots
are normalized before joining the digest path, which is given the `\\?`
prefix for deep roots. An already extended root is kept verbatim. A file where an ancestor folder is
expected reports a missing payload. An unresolvable root reports `Corrupt` on read. C# expands
existing Windows 8.3 names when it opens the map, while the native source retains the alias.
The memory source uses the same snapshot checks.

The directory and index decoders use the shared JSON reader in strict mode with a depth limit of
16. They check the closed tree before reading typed fields. Directory entries and patch metadata
retain their stored order. Index entries must be in patch-key order. The sparse manifest index
treats a covering unread page as unloaded. A resident page covers only its verified surface and
range, with the verified entry count for index pages. The lookup visits pages in managed traversal order
and charges metadata checks before testing node bounds. For an input of N bytes, the supported 64-bit
Release builds request at most `(45 + 24 + 16 + 3)N + 16 KiB` of live decoder heap. The terms cover
JSON parsing, simultaneous child-vector blocks, duplicate names and path growth. The later typed
rows and uniqueness checks fit within 40N plus the same fixed space. The root reserves its child
slots once to avoid growing a large flat list.
Manifest overlap detection uses a reverse sweep of compressed X intervals. It finds the earliest
overlapping page in the managed manifest order, then scans its successors once for the second page.

The Release `worlddata.MapPages` and managed `MapPageTests` suites compare grouped SHA-256
traces over the same generated inputs. `pages-recipes.tsv` covers 117 directed recipes over 2,074
inputs. Two seeded groups cover 10,000 valid directory pages and 10,000 valid index pages. Ten other
groups cover 80,000 directory pages and 20,000 index pages, with one to three edits to each input. `pages.tsv` and `page-questions.tsv` include a sample
answer per group. `page-killer.tsv` holds the two manifests that drive the managed sort into heap sort. With `KE_MAP_PAGES_ROWS` set to an existing directory both
drivers write the rows of the seeded pages there.
With `KE_MAP_PAGES_OUTPUT` set to an existing directory, the tests write the traces there for
comparison or an intentional fixture refresh.

**Map root**

`read_map_root` in [map_root.hpp](src/worlddata/map/map_root.hpp) reads a `map.json`, a whole map or
the manifest of a tiled one, into an unchangeable `map_root` or returns the first refusal. It builds
no tree of the file, and no exception leaves it. A file above 128 MiB is refused by its size before it is
read, as in C#. Then it refuses in C#'s order:

1. Text that is no JSON, comments and trailing commas allowed, depth 64.
2. A root that is no object.
3. Two member names of one object that differ only in case, outer objects first. The ordinal
   comparison folds names only up to the first differing scalar. An object with a name outside of ASCII
   has each name folded once instead, before the names are sorted.
4. The format version. An older map is refused as a missing migration, since the migrations are C#'s.
5. The schema, for unknown, missing and null members.
6. In a whole map the embedded patches, within 256 patches and 8,388,608 bytes.
7. Text that no `string` can hold, anywhere in what is left to read, without a path. C#'s serializer writes the
   rest of the root before its first converter runs. The members that a manifest keeps apart and the embedded
   patches are no part of that rest. A manifest's foliage is written out and read on its own before it.
8. Values of the wrong type or range, in the order of the file.

The native reader omits C#'s whole-document validation. It can therefore accept a root
that only that validation refuses, or report a later refusal when several inputs are invalid.
A native value refusal gives its structured reason and field path where available. The
managed serializer can also report a line and byte position.

The result holds the id, version, bounds, tile size, sculpt cell size, surfaces and embedded patches.
A manifest also holds directory pages ordered by ordinal surface ID, minimum Z and minimum X, and
tiles ordered by (z, x). The refusal of a tile that a manifest lists twice names
`root_options::source_directory`, which the caller passes normalized as C# does. `member` gives
the place of any other root member.

Two digests come with it, C#'s `OfManifest` and the native root digest `kemap/native-root/2`, both
byte for byte. The one exception is a hand-written number that C# itself rounds wrongly
([#2373](https://github.com/APKiwiOrg/KhaozEngine/issues/2373), described with the JSON reader below).
A value C# cannot write leaves a reason in place of the digest. If preparing the
canonical input refuses, the digest carries that typed refusal, as C# refuses a surface that it
cannot hash, such as a paint priority on a support floor.

`root_options::feature_types` names the terrain features the game registers, the engine's four when it
is empty. A feature of the game's own is copied as the file has it and `unknown_feature` says so. Its
digests equal C#'s for a file that C# saved, because the reader cannot know the members that the
game's class would add or reorder.

Refusals carry C#'s reason and identifiers. Text that is no JSON also has C#'s line and byte position.
A wrong value has no position, since C# counts it in a copy of its own. The stored foliage reader
and the prefab, building intent and standalone transform converters supply their own refusal names.

The syntax pass keeps where each larger container ends in [json_spans](src/worlddata/map/json_spans.hpp), and
later passes step over it. Without that every pass would read a value once for each container around it, so a
small file with deep nesting would take minutes. The digest of an embedded patch is computed once for the root
and its identity, however many surfaces have its id.

The reader keeps a copy of the file and streams each root and surface digest in 64 KiB pieces.
For a file of F bytes of valid UTF-8 the requested heap is bounded by

    F + 1 + 65,536 + 6 (65,536 + 12 L + 72) + 12 L + 3 J
      + N name + 3 E + T tile + H + S surface + U tag + A asset + 4 R
      + P patch + B patch_byte + D page + M member + 3 K + 24 C + 5 Q

L is the longest token and J the longest field path, both in bytes. N is the most members in one
object and E the most bytes of escaped names in one object. T counts manifest tiles and H covers
their heap-allocated hash strings. S, U, A and D count surfaces, domain tags, native assets and
directory pages. R covers retained text such as surface identifiers, tags and asset identifiers.
P and B count embedded patches and their payload bytes. M and K count the members and name bytes
held along a path while writing open objects such as a game's terrain feature. C counts the containers whose
end is kept, fewer than one for each 56 bytes of the file. Q is the most bytes of names in one object that has
a name outside of ASCII.

The per-item costs and peak allocation checks are in
[`test_map_root_memory.cpp`](tests/test_map_root_memory.cpp). A file in another encoding or with
ill-formed UTF-8 can take up to 6 F bytes to decode.

`root-public.tsv` holds C#'s answer for both forms of each of the five
[public maps](#public-map-oracles).

The type table `root_types.inc` and the schema table `root_schema.inc` are generated from the C#
serializer and schema. `MapTypeTableTests` fails when they differ, and writes them again with
`KE_MAP_TYPES_UPDATE` set to `native/src/worlddata/map`. `MapRootTests` does the same for the
answers in `tests/fixtures/map/root-*` with `KE_MAP_ROOT_OUTPUT`. Both sides generate the trace's
documents from `root-grammar.txt`. The full trace has 22,900 roots generated as valid and 201,502
with one to three of 13 damages. The default test reads the ones in `root-seeds.tsv`, a tenth of
them: one for each pair of damage, reason and field path, an even spread, and the ones in
`MapRootTests.Kept`, whose fault C#'s answer alone does not tell apart. `EveryGeneratedRootMatchesNativeFixtures`
(category `Diagnostic`) reads all of them and writes the list again with `KE_MAP_ROOT_OUTPUT`. The
native full run is `--test-suite=map_root_diagnostic --no-skip`.

**Map root blocks**

A block of `map.json` with a C# converter of its own is read through
[root_block.hpp](src/worlddata/map/root_block.hpp). Its reader gets a
[json_value](src/worlddata/map/json_value.hpp), which is the shared token reader just before the
value, so no tree of the file is built. The text behind it is already checked for syntax, depth,
UTF-8 and member names that differ only in case, and it outlives the block, so a block may keep
views into it. The reader also gets the path of the value using the submitted member name.
The root retains the decoded blocks after computing both digests.

- A reader refuses through `reject` with C#'s reason and identifiers, including a field path
  only where the C# document reader reports one.
- C# converters compare member names exactly, after their escapes are read.
- A JSON null reaches a reader only where the schema allows it, which is `foliage`.
- `write` gives the members to [form_writer](src/worlddata/map/normal_form.hpp) in C#'s written
  order. The writer sorts them for the native root digest, so a block has one writer for both.
- C# measures a block's byte limit on its own compact copy of the value. `copy` in written order
  into a string gives that length.

`supportRecipe` is the smallest of the six readers and the example for another one.

**Map tile files**

The internal tile codec reads placements, NPC and player spawns, and sculpt tiles into typed
lists in file order. Record strings occupy one UTF-8 buffer. The byte order mark selects the
input encoding, and ill-formed byte sequences become U+FFFD, as with `File.ReadAllText`.
The reader checks JSON syntax, duplicate members, the closed schema, DTO values, and sculpt
delta counts in that order. It keeps binary32 values as read, including negative zero and
subnormals. Invalid JSON has the authored line and byte position. A wrong value
has no position because C# counts it in its normalized DTO copy. C# fails on `"sculpt": null` and
`"sculpt": [null]` with a bare exception and no refusal
([#2379](https://github.com/APKiwiOrg/KhaozEngine/issues/2379)), and the C++ reader refuses both.

In a whole-map file the same record codec reads the members retained by `map_root`.
The terrain override converter recognizes exact member names and keeps the last sculpt
tile at a repeated coordinate. The list exposes those tiles in ascending (Z, X) order.

The tile validator gives findings in managed order. It checks each row's IDs and values before
ownership, then moves to the next row. Ownership uses binary32 division and floor, and the origin
corner owns a sculpt tile even if its other cells cross the document tile edge.

The tile hash streams the compact managed tile body into SHA-256. Entity rows sort by
UTF-16 ordinal ID, sculpt rows sort by (Z, X), and tags retain their authored order.
The hash omits the schema annotation and null optional record members.

The tile loader accepts exactly 64 lowercase hex digits before constructing a path.
Tiles use signed decimal coordinates under `tiles/s_<x >> 4>_<z >> 4>/`. The loader opens
a file once and checks the size on that handle against the 128 MiB budget, which the parser has as well.
The rows of the four lists are counted before one is made, and more than 1,048,576 are refused. C# has both
limits in `MapDocumentLimits`. Like .NET, the loader resolves
the dot segments of the directory by text before it opens the file, and a refusal keeps the
path as given.
A checked read validates the tile and can opt into canonical digest verification.
A pinned read always verifies the canonical digest before the identity checks.
Pinned content and identity retain the ordered tile findings. Only the outer
refusal adds the expected hash and corrupt status.
A caller can supply a lower byte ceiling for the snapshot. The reader checks the size of the
opened file against that ceiling before allocating the snapshot.

The world hash composes the manifest digest and one coordinate-and-hash row per occupied
tile, strictly ascending by (Z, X). A tiled world uses the pinned index without opening
files. The whole-map path buckets authored records by tile and hashes the same tile bodies.

The authored content digest keeps IDs and per-record digests while processing one pinned tile
at a time. It covers the four content lists independently of the tile size, with placement
display names omitted, and refuses the first duplicate within each record kind.

The authored identity combines the native root digest, authored content digest, patch digests
in key order, a caller-supplied asset closure hash, and resolver and builder options. Pinned
reads take verified patch facts from their caller. Whole authored identity refuses an
unloaded tile index before evaluating resolver or builder options. A manifest without
tile entries is complete. The world hash uses the index when tiles are unloaded.

For F encoded bytes, the tile parser's requested heap is bounded by 144 F + 128 KiB
on the supported Release libraries. An empty row takes three bytes of the file and up to
264 bytes of heap, so a list is counted first and allocated once. The decoder's temporary
strings, the retained text and the names of one object take less. The row size limits used
in this bound are checked in [the allocation suite](tests/test_map_tile_memory.cpp).
Validation stores up to four findings in one byte per invalid row, with shared
identifiers and a copy of the ID capped at 193 bytes. The first finding is the tile
refusal, and the others materialize on request in managed order. The requested
validation heap is bounded by a further 96 F + 4 KiB, including the duplicate sets,
owned ID bytes and both buffers during growth. The allocation suite
checks full invalid tiles and injects failure in tile parsing, validation and digesting, in the
tile storage, the split of a world into tiles, the content digest and both identities.

The seeded trace compares authored-order fields, tile and world hashes, the content
digest and the authored identity projection. For each file form it covers 1,000 valid
inputs, seven member-edit kinds over 2,000 inputs, and two byte-edit kinds over 1,000
inputs, including 500 that decode with replacement. The wide trace compares 12 maps
with one to 12 occupied tiles, a cross-tile duplicate, and 50 member-edit kinds across
150 inputs. It compares every finding's authored identifiers and each accepted
record snapshot, tile and world hash, content digest and identity. The 12-tile map
runs through whole, fully loaded and pinned storage at the same grid size. The
directed tests cover signed shard names, binary32 ownership and wrong hashes.

**Open map**

`open_map` in [open_map.hpp](src/worlddata/map/open_map.hpp) opens a tiled folder, a one-file map or the bytes of
one, and shows it as generations. A generation is one picture of the map that never changes. `lease` gives the
current one to any thread, and a lease answers the same for as long as it is held.

- The [store](#the-block-store) holds names, no contents: one block for the root, one for each tile and each
  directory page that `map.json` names, one for each embedded patch. A version copies its list of blocks, so a
  window that reads a thousand files must not make a thousand versions.
- The content of a file hangs in the block's [content_cell](src/worlddata/map/content_cell.hpp). The name of the
  file holds its hash, so the content cannot change. A cell reads once at a time, and the second thread takes what
  the first one read. A directory page stays in memory, a tile only as long as somebody uses it. A refusal is not
  kept, the next question reads the file again.
- `reload` reads the file again. The same bytes keep the generation. Other bytes build the next one beside it,
  with the cells of every tile and page whose hash is the same, and show it at the end. A refusal or a lack of
  memory leaves the old one.
- A number from `name_numbers` stands for each tile, page and patch in the store, whose keys are smaller than the
  names of a map. No number is given twice while the map is open. Reloads remove obsolete blocks from
  the current generation. The reader keeps their name-to-number entries until the document closes,
  so a long-lived document that reloads many distinct names retains those entries.

The snapshot ID is C#'s: `manifest:` and the SHA-256 of `map.json` as it was read, or `doc:` and the SHA-256 over
the root digest and the digests of the patches in the order of their keys. `open-maps.tsv` holds both and the root
digest for the public maps, written by `MapRootTests` with `KE_MAP_ROOT_OUTPUT`.

An open map was read, not checked: the checks of the whole document are still C#'s, and `map_lease::checked` says
so. A number of the root that is not finite cannot be hashed and is refused as `ValueNonfinite` at `$`.

A save can replace the files of a generation that is still held. A file that is missing or damaged can therefore
mean an old generation. `changed` hashes the file of the map again and says whether that is so.

[generation_files.hpp](src/worlddata/map/generation_files.hpp) reads the pages, patches and tiles of a generation
into their cells, each held against the hash that names it. A tile passes every check of a tile as well, so nobody
gets one with a number that is not finite. `hash_generation_identity` is C#'s `MapAuthoredIdentityV2` over a
generation. It reads the whole map, one file after the other, and names the first file that is missing or damaged as
C# does. The checks of the whole document are missing here too, and with them the look at the plant files.
`worlddata.MapIdentitySeeds` holds 101 answers against `generation-identities.tsv`, written by
`MapGenerationIdentityTraceTests` with `KE_MAP_SESSION_OUTPUT`.

**The boundary of an open map**

[khaoz_map.h](include/khaoz/khaoz_map.h) opens a map from a folder, a file or bytes, leases its generations, reloads
it, and reads the facts, digests and tiles of a lease. `MapReader` in
[KhaozEngine.MapDoc/Interop](../KhaozEngine.MapDoc/Interop/MapReader.cs) is the managed side. It is internal, and
only tests use it so far.

- A document, a lease and the detail of a refusal have tokens as the block store has them. A lease reads on after its
  document is closed. Reloads of one document take turns. A failure to allocate the returned lease
  can occur after a successfully read generation has been published.
- A map that is refused is no failed call: the status is `KHAOZ_OK` and the refusal record is present. A lack of
  memory is a status, never a refusal. The caller sets no limit.
- A refusal is a reason, which is the number of `MapDocumentRefusal`, and a detail that is read record by record.
  Each field of a record carries its own name, so a new field changes no layout. A check that collects can find a
  fault in every row of a tile, so its findings are written only when they are read.
- A text above 192 bytes was cut by the native refusal. The managed side ends it with an ellipsis, so that it reads
  like no other whole name.

`worlddata.MapAbi` checks the tokens, the arguments and the short buffers, `worlddata.MapLayout` the layout.
`refusal-record.tsv` holds one refusal with every field, as bytes and as the row that `MapReaderTests` must read
from them. The same tests hold every public map against the managed reader, by facts, tiles and digests, and the
refusals of damaged files by everything that they name.

**Questions to an open map**

`surface_session` in [surface_session.hpp](src/worlddata/map/surface_session.hpp) is one acquisition over one
lease, for one thread. `find` gives the patches of a scope, `read` one patch by its key, both with the patches,
empty ranges, unreadable patches and first limit of C#'s `OpenAcquisition`. `incidents` names the records whose
shape touches a patch that the session gave.

- The ground search grows the window by one cell on each side, as in C#. Standalone paint uses the painted floor's
  grid and covers at least one cell and at least 0.3125 m in world space. If the paint has no transform, the search
  uses the painted floor's pose. Heights are compared as exact rationals, so a patch whose highest corner lies on
  the lower bound is found.
- A page that cannot be read makes its whole range unavailable. The search goes on, and its answer is incomplete.
  An answer above a limit holds the limit and no patch.
- The directory and index pages stay in the cells of the map, so a second session reads them from memory. A patch
  stays only while somebody holds it. `pages_read` counts what this session took from files.
- `reserved` lists every patch that was asked for, also those that are empty or could not be read.
- A lack of memory ends the session. The map and its cells stay whole, and the next session asks again.

`check_scope` and `scope_digest` in [surface_scope.hpp](src/worlddata/map/surface_scope.hpp) are the checks of
C#'s `MapSurfaceScope` and its `Digest`, which is the name of a request.

A one-file map carries no pages. [resident_pages.hpp](src/worlddata/map/resident_pages.hpp) makes them for the
first question to a generation, as C#'s `BuildResidentIndex` does, with the patches of the root in their cells.
[surface_incidence.hpp](src/worlddata/map/surface_incidence.hpp) finds the records whose shape touches another
patch, in exact numbers. It follows a link to each record once, where C# follows every path, and finds the same
patches. Native code also stops at 2^26 units of work, about a second, and at 2^20 rows, with `MaxIncidenceWork`
and `MaxIncidentRows`. C# has no such limit. A coordinate that leaves the exact numbers is
`GeometryNotRepresentable` here and an overflow exception in C#.
Cells of a room or an opening that lie side by side are looked at as one rectangle. In the metres of a floor with a
small scale such a rectangle can be too large for the exact numbers, and then its cells are looked at one by one.

One difference from C# is wanted. When two rows of a damaged directory name the same page file, the page fits at
most one of them and is corrupt for the other. C# keeps a page by its hash and checks it for the row that asks
first, so its answer for the second depends on what was read before.

`worlddata.MapSessionSeeds` asks 130 questions of six tiled maps, two in three with damaged files, and 66 of the
same maps as one file. It holds every answer, limit, page count and reserved key against `session-answers.tsv`, and
the index of each one-file map against the pages that C# wrote for the same map. `worlddata.MapIncidenceSeeds` holds
the records beside each patch of 48 made maps against `session-incidence.tsv`. `MapSurfaceSessionTraceTests` writes
the files with `KE_MAP_SESSION_OUTPUT`.

**Windows of an open map**

[Scoped acquisition](src/worlddata/map/scoped_acquisition.hpp) asks a pinned session to discover a
window, then follows record references by depth, anchor and ordinal ID. Only an unread anchor
charges the record depth and read allowances. [`window_expansion`](src/worlddata/map/window_expansion.hpp)
gives all records from a patch that meets the window and asks what touches it. When a record reference
brings that patch into the window, its records start again at depth zero. A patch outside the window
keeps the incoming depth and gives only what the window needs. Such a patch is `space_patch_read::aside`. Its payload is
whole, `map_effective_view::holds` tells which of its records count, and the terrain mesh takes its paint
for the fade and none of its faces. A scene keeps the same list for each patch that no window held whole
(`scene_native_patch::held`), and its views give only the records in it. All stored records keep their pose.

Before a scene reads anything, [`scene_ground_search`](src/worlddata/map/scene_ground_search.hpp) asks the index of the
scene for every patch that one of its windows will find, by the rule of the search that finds it: the main window, the
two metres around each seat on the ground, and the windows of plants. `search_reach` says for one floor how far beside
a window its search can find a patch, and the scene asks as far as its widest floor needs. So each patch that a view
meets is whole. A view also asks for patches by their slots alone, on each moved support floor and on the floor and the
ceiling of each footprint under it (`effective_bound_slots`). Their ground may lie beside the window, so
[`scene_slots`](src/worlddata/map/scene_slots.hpp) asks for the same slots, also for the footprints of placed buildings
that end at ground of the map (`scene_built_footprint`), and the scene reads the patches in them that it does not have
yet. It seeks the requested ranges for each floor and reads their hits in slot Z then slot X order, including across
index pages. Bound slots covered by a known-empty range reuse that coverage after the candidate check. The opened map
keeps the cells of these footprints. `footprint_bytes` counts them, and no limit refuses them because the opened map of
C# keeps none and opens as well. So from about 227 cells on C++ holds more for such a room than C# counts for it. A patch with a list is read again, as a whole, when any of its records lies over the scene
(`scene_reach`). A view that meets a patch which its scene did not read whole is incomplete with
`unloaded` (`acquisition_window::holds_whole`) and takes nothing from it. `window_expansion::whole` is the only way by
which a patch becomes one that the window meets. The window over painted buildings asks for cells and heights alone
(`acquisition_request::ground_alone`). A list of names is charged before it is made and stays charged in the inventory
of the product that keeps it (`held_bytes`).

[`scene_paint`](src/worlddata/map/scene_paint.hpp) supplements these windows with paint for floors already held by the
scene. Capture adds widened per-patch world boxes to the scene spatial index. The window uses the index and then the
exact painted-floor lattice test, which looks at least one cell and 0.3125 m farther in world space. Turned windows
account for the extra area of their enclosing rectangles. Generated paint borrows geometry from the prefab or
instance override when selected. A model support resource can supply the target floor. A patch found only by the
wider paint search contributes paint without bringing its records or searching for incident records. Each window
uses its own roles. An object, marker or plant seat may request paint inside a main window scoped to floors.
A contained seat shares the main window's ground-slot search.
Capture counts staged generated floor rows against the metadata limit. The published catalogue keeps only floors and
patch rows used by paint.

The acquisition captures the surfaces used by geometry and follows paint targets iteratively. Footprint bounds preflight every fresh slot before any of their patches are
read. Bound slots are visited by footprint ID, cell, lower then upper bound, and slot Z then X.
An unposed footprint skips cells outside the exact touching range when every corner of its slot is
representable. The remaining cells still pass the exact interior overlap test.

The immutable acquisition holds the bytes behind its membership view and shares patch objects with
the map's cells. An incomplete acquisition keeps its facts and unavailable rows. A capacity or
exact-coordinate refusal publishes read counts and an empty set of facts. Its scoped digest covers
the request, present patch digests, record witnesses, known empty ranges and policy versions.

The session interface exposes observations of pages read, reservations and identity. Native
reservations are sorted and append-only, and native patch digests are verified before the session
returns them. The collector checks payload keys and observations at the interface used by both
native and composed sessions. The managed trace covers 44 directed windows and 160 seeded
windows across six maps in both forms, including 108 membership queries through the acquired views.

**Effective windows**

An [effective context](src/worlddata/map/effective_source_input.hpp) supplies authored surfaces,
borrowed local patches, digests, record poses and storey owners. The generated source pins that context,
indexes transformed patch and incident bounds, and refuses a present cell that collapses after freezing
its turned corners. A generated payload consumes its authored record count only on its first read in a
session. Incident lookup charges the same metadata inspections as a full traversal before querying the
index. The index holds a wall by the box around both of its chains, and a link by the box around its
owners, openings and portals. Without one of them the record is not in the index and comes only when its
patch is read for another record. A wall that still has one chain stands where that one lies, and only a
window there says what is missing.

A composed source groups native descriptors by pose in encounter order and visits the generated
source last. Each posed group uses an inverse-turned discovery rectangle with a freeze-quantum
halo, rounded one float step outward. The final query still uses its original window and height
limits. The groups share one allowance for page visits, metadata checks and range operations.
Newly decoded pages are reported separately. All native groups use the engine's pinned session,
so the C# refusals for a foreign acquisition source that cannot report its work are unreachable.

Native and effective acquisitions share reservation checks, discovery and breadth-first record
expansion. Effective bound collection follows the patch and cell order, checks each gross range
before filtering it, and captures the column of each acquired posed support floor. It then reads
fresh bound keys in key order. The published view owns its poses and storey owners and shares
the patches it reads. The effective witness uses policy version 2 and includes the context digest by default. Generated discovery reports
generic capacity at the same boundary as the managed source. Direct checks and composed native
reads retain their named allowances where the managed source supplies them.

The managed traces compare 49 directed and 60 seeded effective windows, including composed
resident and tiled inputs, and 24 observed local windows against the native halo. Complete
windows also compare cold membership at three points.

**Scene acquisition oracle**

`MapSceneAcquisitionTraceTests` captures whole, tiled and loaded-tile scene sources for all five
public maps. It traces the joined scene after acquisition, including the ordered witness, effective
poses and placement seats, water, annotations, roofs, paint, foliage and the separate surface view.
The cases include 60 seeded village windows, isolated reach and seat requests, damaged payloads,
a changed manifest at publication and paired capacity boundaries. Each logical work count is
recorded beside the CLR preparation and retained byte counts.

`KE_MAP_SCENE_OUTPUT` names the directory to write `scene-windows-*.tsv`. Without that variable
the tests compare the fixtures. An `O` row records a capture. `W` rows record a window and its
answer. `L` rows add the allowance for a capture and `F` rows describe explicit foliage seats.
Each ordered list column contains a count and the lower-case SHA-256 of compact JSON entries in
UTF-8, each followed by LF. The empty list hashes the empty stream. Small full-scene rows append
the JSON array of those entry strings. Float fields are eight lowercase hex digits for binary32
or sixteen for binary64, including signed zero. Dictionary entries with identifier keys use
ordinal order. Work columns retain their numeric values, and finding text is excluded.

`scene-shared-admission.tsv` also traces replacement across three acquisitions. One admission holds
patch scope, prepared face and selected resource counts across calls. Preparation reserves native
inventory and workspace until the returned scene or the temporary scope is released. A replacement
prepares with the previous scene still charged. The trace compares the logical counts and refusal
fields, and checks native preparation against the managed byte allowance. Public window
ceilings also distinguish decoded patches borrowed from the pinned generation from
materialized prefab patches owned by an effective product.

**Canonical water leaves**

The water planner selects owner-local cells in body and cell order. A draw crop or motion halo
selects cells, then each leaf acquires the complete cell extent and compiles it with its own water
work meter. Paired leaves and sliced schedules retain identical dependency witnesses, body digests
and work in the managed comparison. The leaf owns one arena for retained exact rational limbs.
Opening-plane preparation admits four faces per named cell before constructing the plane.
Room clipping releases discarded exact limb storage between half planes, and retained
occupied parts and region polygons carry row and corner charges.

A scoped water compile admits each native patch and query-limit profile once. Consecutive
leaves with the same selected owners, declarations and native queries share their resolution.
The store checks stored payload file stamps before borrowing cached queries or products.
Required preparation can release the cache while keeping the admitted counters and plan order.
Node containers can allocate even when empty or moved on MSVC. Keep their construction inside
the allocation refusal boundary and clear existing storage during noexcept eviction.

Water query and scoped result receipts charge fixed byte sizes per native row. Query preparation
counts the retained exact rational limbs before allocating one contiguous block at eight bytes
per limb. During compilation the query charges temporary 512-word blocks, using the requested
word count for a larger block, and releases those charges with the temporary geometry. The query
inventory names its separate descriptor, diagnostic text, digest and legacy domain costs.
Published queries look up spatial groups and fragment IDs in sorted arrays. Scoped cells
and occupied geometry pack their retained text before releasing the temporary lookup tables.

A point read uses its exact height in the resolved occupied part. A column gives portal bands
precedence, then merges overlapping intervals of one owner and returns the wet intervals in height
order. If a column piece overlaps two owners, the refusal names the first owner kept by the
membership walk and the candidate owner. Unavailable geometry, body refusals and wet intervals that
cannot be represented at the published resolution carry their typed status.

`MapWaterQuerySeeds` compares whole, tiled and shaped point and column answers. `MapWaterQueryFindings`
checks typed refusals and the C# refusal digest from a cropped turned cave. `MapWaterQueryAdmissionSeeds`
checks staged byte refusals. `MapWaterScopedAllocations` interrupts publication and checks held bytes.

**Native scene dependencies**

[Scene-native acquisition](src/worlddata/map/scene_native.hpp) takes the selected patch keys
from a pinned generation. It visits them in surface, Z and X order, skipping any already
returned by an earlier window. Each remaining key opens one full 64 by 64 cell window on its
surface and follows the normal scoped dependencies across surfaces. Only that surface counts
toward discovery metadata. Record and page allowances still apply to the full dependency
traversal. The first unavailable window stops the acquisition, with corrupt ahead of missing
within the window.

The result borrows descriptors in first-arrival order and holds each verified patch payload
and digest in key order. Directory, index and payload cells keep their usual generation
ownership. The reader makes no additional cache of completed windows.

`worlddata.MapSceneNative` compares 44 managed answers on six public maps, a dense tiled map
and a resident record chain. It checks three patch damages and their precedence, keys
covered by one window, and tight scope, page, patch and record allowances. The allocation
suite sweeps the native reader and checks that another call can still use the same generation.
`MapSceneNativeTraceTests` writes the inputs and answers with `KE_MAP_SCENE_OUTPUT`.

**Scene discovery**

Discovery projects resource corners in binary64, expands each XZ side by the freeze quantum and
one outward representable step, and leaves Y unbounded. Placement discovery unions render, LOD
and light extents, shape reach and the placement origin. A KECL v1 shape is scanned once per
verified collision or selection resource. The traversal checks counts against remaining bytes,
uses a fixed 16-level compound stack and retains no vertices. Opaque resources give zero reach.
Dependency visitation preserves declared order and repetitions. A light, marker or water body with an entry in
`nativeResourceTransforms`, as an unpacked building leaves it, is found at its transformed place.
A roof link is found at its roof. A roof group has no bounds as soon as a link or a building of one of
its rooms can bring it in, and `scene_resource::bounds` is empty. Any other group is found at the patches
of its rooms, or everywhere when it has none.

The scene scan accounts for rows, total and per-resource memberships, scanned bytes and metadata
bytes in the managed order. Surface metadata reads only directory and index pages. Stored pages
charge their file bytes and four times their size for transient decoding. Resident and stored rows
then charge the same index metadata. Tile metadata charges the file size before the pinned tile
reader opens it, then the non-sculpt row count. The pinned decoder records the authored byte length
of each sculpt delta array, which the metadata scan charges in tile Z then X order.

Published scenes keep their descriptors, transforms and storey text in counted arrays. The scene
admission charges the owned source rows, published view and lookup storage with fixed native row
sizes. The child rows of placed buildings belong to the enumeration and are freed with it as soon as
the annotations, markers, seats and roofs are built. The product keeps only what its views still
read of them: the patches with their records, the names and the lists. These stay charged from then
until the publication takes them over. A child row leaves out its reference list, which
`remapped_prefab_slots` makes again. Generation and asset storage stays shared across scene
acquisitions.
The storage check compares the owned rows with their debit and the modeled cost of copied
immutable text and fixed owners, which the managed inventory excludes.
Decoded tiled patches share a payload debit while their owners share the decoded bytes.
Resident patches are borrowed from the pinned map. A generated context and its patch
views share the context's inventory through the window and dependency cache.
Publishing an effective product releases the prefab construction rows and authored
selection tables. Published rows borrow from storage pinned by the product or the scene.
The product keeps geometry, the final poses and placement rows, and the digest prefix
used to rebuild poses against the same geometry.

| Tile input | Managed reader | Native pinned reader |
|---|---|---|
| Missing file | Missing, file exception | Missing, `PinnedContentUnavailable` |
| Truncated JSON | Corrupt, JSON exception | Corrupt, `SchemaMalformed` |
| Non-object placement | Corrupt, `SchemaObjectRequired` | Corrupt, `SchemaMalformed` |
| Wrong sculpt delta count | Corrupt, `SchemaArrayLengthMismatch` | Corrupt, `SchemaMalformed` |
| Canonical digest mismatch | Corrupt, `DigestMismatch` | Corrupt, `DigestMismatch` |
| Wrong sculpt delta count with the placement row limit already exhausted | Capacity exceeded, `MaxMetadataRows` | Corrupt, `SchemaMalformed` |

The pinned reader can return damage before the scene account reaches the row and second-scan
limits. A pinned digest failure retains the file-size charge, since the typed rows are unavailable
to the scene account. The managed metadata reader charges its second sculpt scan before comparing
the digest.

The trace checks all five KECL shape tags over 20 directed inputs and 80 seeded shapes, 36 made
point, light and rectangle poses, five public asset closures, and 11 public prefab and synthetic
water children. It compares surface metadata for five maps in both forms and covers the tile
damage and allowance boundaries separately.

**Water**

The root retains the water media, bodies, domains and cover anchors in authored order.
The root codec and patch prism codec share the domain reader and writer. The water writer sorts media
by key and bodies by id in UTF-16 ordinal order, preserving the order of equal keys. Rectangles,
rings, vertices and covers keep their authored order. Ring addresses reduce before the denominator
limit is checked. Body levels and medium speed scales write either sign of zero as zero, and a
missing display name stays absent.

The water trace compares the compact block digest and both root digests against C#. For each root
form it covers 1,000 valid roots, 2,000 roots with one to three member edits, and 1,000 roots with
one to three byte edits. The directed fixture covers 50 kinds in each form. The allocation suite
checks the retained block's live heap against a linear input bound and injects failure at every
allocation of a whole-root read with water.

The private water work meter checks pieces before vertices and counts traversal slots and cells
together before a read. It preserves attempted domain, pair and traversal counts on a refusal.
Footprint and triangle counts retain the last accepted charge. A wide traversal keeps its exact
requested capacity through decimal range and its finding count through Int64 range.
`worlddata.MapWaterWork` compares 17 directed charge and validation sequences against C#.

The exact polygon kernel keeps half-open ring ownership and the reference vertex order for convex
clips, hole subtraction, chords and horizontal splits. Semantic polygon coordinates remain wide.
The drawing adapter narrows exactly when both coordinates fit and uses the posed-coordinate freeze
for both coordinates when either fails. Retained limbs belong to their preparation part.
`worlddata.MapWaterPolygon` compares 28 directed geometry and drawing rows against C#.

The water domain prepares rectangles before rings, preserves piece order, and normalizes each
world ring counterclockwise. Ring simplicity charges each candidate during the shared edge sweep.
The overlap sweep admits both sides in source order and charges its candidates even when they
belong to the same domain. Convex decompositions are cached only after successful triangulation.
`worlddata.MapWaterDomain` compares 16 directed and 32 generated domain sequences against C#.

Water footprints charge the full cell list of each matching record before merging its rows.
Adjacent row runs extend across slots only when their X spans match. The first source of each
cell supplies the rectangle owner, including at a duplicate cell. The lowest representable
lattice row retains its separate rectangle. `worlddata.MapWaterFootprints` compares eight row
merge sequences and four scoped reads against C#.

Water containment reads cover records in their authored order. Footprint rectangles outside a
water body's extent return before their pair work begins. For bodies with more than eight pieces,
containment shares one exact bounds index across rectangles. It charges visited nodes and sends
the intersecting candidates to the exact sweep in authored piece order. The rectangles and exact
sweep use the same pair allowance. The footprint trace checks a disjoint rectangle, a visit at
the limit, one additional visit and an intersecting rectangle. The synthetic 11,690-piece lake
fits the native prepared-byte allowance and exceeds the managed allowance.

Hydraulic connectivity follows alias owners to the canonical apertures and joins only where the
exact aperture bottom is below the level. Unavailable and invalid apertures preserve their order
and read facts. `worlddata.MapWaterConnectivity` compares six aperture and six cover cases against
C#.

Water cell refinement clips ordered lower and upper faces to the footprint and retains exact
coverage areas and separation. It checks source faces before clipping, charges candidate pairs
before intersecting, and checks output faces before unique vertices. `worlddata.MapWaterRefinement`
compares nine refinement and refusal cases against C#.

Water bound reads reuse the planned patch context. The bound reader returns exact surface and
opening faces in face-key order. Their keys borrow the immutable acquisition and remain valid when
the patch compilation context is released. `worlddata.MapWaterBoundSource` compares nine native
and posed reads and capacity cases against C#.

The water sweep preflights lattice slots and cells before reading across them. Within a patch it
combines complete rows that fit the per-read allowance and splits an oversized row into runs.
A face-free run keeps its compatibility read for the legacy recipe. Five additional bound-source
trace rows check the chunked reads and the retained counts on a refusal.

Occupied water skips refused cell plans while gathering bound contexts across the acquired
footprints. It reads both bounds for an included cell before reporting a bound refusal. The
region phase retries an unavailable occupied partition with the same meter and evidence.
Water and strict room coverage reject non-finite or unordered authored prism heights before compiling
the outline. The refusal names the prism, its space and the offending height.
Room pieces preserve the parent path and canonical boundary at equal heights. Wet polygons
are split into free, closed and unresolved regions. Closed contours retain ceiling contact
along exact fragment edges, including boundaries around holes.
`worlddata.MapWaterOccupied` compares five directed partitions, and the seeded body trace
exercises slopes, roofs, nested and posed rooms, and low allowances.

**Standalone resource transforms**

The root retains authored pose order and binary64 components, including signed zero. The codec
writes poses by kind name and owner ID in UTF-16 ordinal order. Equal keys keep their authored
order. The prefab capacity pass counts the compact submitted JSON and visits collections before
the serializer checks values.

**Building intent**

The root retains roof links, groups, lights, markers, roofs and storeys in authored order. The writer
sorts each collection by ID, except references, which sort by scope, kind and ID. Equal keys retain
authored order. Tags retain authored order, empty optional roof and storey collections are omitted,
and marker bindings write the members of their submitted kind.

**Scene generations**

The scene captures one pinned map generation and verified asset closure. Its surface, patch and
record indexes refer to the pinned directory and index pages. It reads each stored placement tile
once and keeps the tile alive while admitting its placements. Published owners retain their own
placement text and refer to frozen prefab and annotation rows. Payload reads stay with the window.

Capture admits prospective owner rows before expansion. A metadata child projects one remapped
descriptor in scratch, and generated geometry stays backed by the verified prefab. The capture
shares one layout for every unchanged prefab resource. Owner edges, resource bounds, patch and
record indexes and the median spatial tree are built once for the generation.

The stored generation identity is the pinned manifest hash. The resident identity hashes the
globals without patch lists, the resident surface snapshot, the ordered tile hashes and the
published metadata. The trace compares five public maps in both storage forms. Shore also
compares the exact limit and the first excessive count or byte for the reached capture budgets.

**Scene demand**

A scene window queries the generation's median tree for its draw channels, physical surface
scope and requested seats. Each query limits the hit count before sorting the keys for admission.
The first occurrence of a key charges its row and visits its producer and siblings. The owner
queue follows owner and resource dependencies, attached native patches and records, and the
surface bounds required by seating.

The merge visits selected owners by ordinal ID. It borrows prefab instance rows from the
generation, keeps the first selected pose and water medium per key, filters roof references
through the selected resources, and includes the root storeys. Placement seats run before
support-marker seats. A seat charges the faces of the cells that it compiles to the scene admission,
in patch order and before each compile. A support-marker point is converted to exact coordinates when
its owner is visited. Foliage metadata still validates marker points during
capture. Once a generated surface names a native surface dependency, the bounds query admits
patches whose surfaces match any dependency ID. The managed trace includes zero-channel foliage
requests, resource limits, delayed marker refusals and a record that shares a native surface ID.

**Scene foliage density**

Scene foliage acquires the raster chunks needed by the requested generation rectangles. The
foliage demand mode carries discovery admissions forward and defers merging until density has
been admitted. Acquisition visits layers and density keys in request order and charges a stored
pack before each logical read. An undeclared density chunk is empty. An unreadable pack marks its requested density
chunks unavailable. Acquisition continues through the remaining chunks and layer metadata
before reporting an incomplete input. A later capacity refusal keeps its own cause.

The pinned pack source checks the manifest length and file digest, then the KEFOLPK1 header,
row order and digest of each density block. It checks the verified rows against the manifest
before serving a view. Density views keep the pack live. Requests for the same pinned file
reuse its verified wire buffer while any view holds it, even across distinct logical layers.

**Prefabs**

The root retains authored instances, bindings, overrides and transfers. The writer orders instances
by ID, bindings and overrides by child kind and key, binding transfers by instance and bound child,
and attachments by placement, kind and resource ID. Attached children sort by local child key.
Overrides retain their authored payloads. Children supply identity local transforms and empty
reference lists when omitted. The shared patch codec reads and writes embedded patches and the
one-cell envelope used for standalone topology records.

The native digest checks the managed clone's written-byte ceiling. A canonical scalar uses at
most 32 bytes in place of at least one submitted byte, or retains its compact escaped string.
The writer adds at most 96 bytes of defaults per child, which has at least eight distinct submitted
syntax bytes. A 64-fold bound therefore skips counting for small sets. Larger sets are counted as
written, including embedded raw patches and escaped strings in bounded chunks. A clone refusal leaves the root and its
blocks available with a typed refusal in place of the native digest. The manifest digest is written without a clone and
keeps its value. Nested overrides are bounded by the JSON reader depth. A set
can be read at that limit even when the serializer cannot write it inside the root digest.

The prefab block trace compares all three compact block digests and both root digests with the
managed document and manifest readers. Each form covers 1,000 valid inputs, 2,000 with one to three
member edits, and 1,000 with one to three byte edits. The 81 directed kinds cover all three blocks, nine topology
record types and both embedded patch codec routes. Seventeen paired capacity cases exercise admission
at the limit and the first count over it. The allocation suite injects failure at each allocation
of a root read and checks short invalid rows against the block heap bound.

Prefab read storage grows with admitted rows. A valid vector row uses its own input token text:
a 144-byte override has at least 24 bytes of wrapper, a 400-byte boxed child at least 36 bytes,
an ordinary building, attachment or pose row at least 24 bytes for at most 224 bytes, and a
16-byte string view at least two bytes. Even when a vector's old and doubled storage coexist,
32 times the compact input covers these disjoint row costs. A child payload is boxed only for
an Add or Replace, so a Remove or Transform does not carry its storage.

For a block with compact input size `N`, the other local admission costs fit within
`96N + 128 KiB`. Intern nodes and their text take at most 40 bytes per input byte.
The depth-bounded walk uses one path, short frames and one escape buffer. Temporary normalized
object members, sorted pointers and the writer buffer use the rest. A wrapped patch or topology
record has an additional arena of at most `128P + 8704` bytes for `P` encoded bytes, plus scratch
of at most `96Pmax` for the largest current decode, from the shared patch bound. Each standalone
record adds at most 256 bytes to its written envelope. Water children use the separate water bound
on their wrapped text. A set that takes the digest copy can also hold its written bytes and a
second admitted set. The allocation tests exercise the early bad row, path growth and the full
set with nested overrides, attachments, transfers and both patch routes.

Effective resolution can borrow one authored selection for a tiled window. Each absent list takes
its root value, and an explicit empty list selects no rows. Enumeration retains the selection
owner so its tile rows and acquired patches remain valid during context installation. A supplied
patch digest belongs to the borrowed patch object. The context calculates the digest when the
selection supplies only the patch.

**Verified asset graph**

The map reader admits payload-1 manifests with exact member and resource-kind spellings. It keeps
asset metadata and dependency lists in authored order during validation. Each round requests the
lowest pending resource ID by UTF-16 ordinal order. This gives stateful sources the managed read
sequence even when a manifest introduces a lower ID. The caller supplies bytes or a typed refusal.
Paths are opaque to the graph. The reader hashes the lent bytes of each reply and parses a manifest
from them, without a copy. Two IDs with the same path and digest still produce separate reads.

After all reads, the reader checks descriptor references and dependencies, then removes nodes with
no incoming edges. The cycle refusal lists every blocked ID in ordinal order. The closure digest
uses the managed compact JSON projection of the resources, including every authored dependency
occurrence. A verified graph publishes read-only bytes and descriptors for later typed payload
decoding. Callers may cap rounds, entries and cumulative reply bytes. An entry is a resource
declaration, asset descriptor, descriptor reference or authored dependency occurrence. The caps
are off by default. Structured refusals use the native single-field text limit, while cycle IDs
retain their full text.

The trace checks five scenes in two storage forms, 77 directed cases and 72 seeded graphs with
zero to three damages. The allocation suite checks unpublished drafts and retained dependency
order.

**Prefab asset files**

The native envelope readers retain the prefab, light and support records with their strings and
patches in the returned file. Prefabs accept their logical ID or an escaped versioned ID computed
from the submitted bytes. Light and support files opt into typed decoding when `resourceSchema`
is their first property. An unclaimed file stays opaque. A claimed file must carry the schema
for its role, even if its remaining bytes are malformed.

These readers use the managed 256 MiB payload ceiling and JSON depth 64. They preserve the
managed member and collection checks, canonical ordering, and the difference between support and
prefab byte refusals. Support patches are checked against their declared native floors in
patch-key order. Duplicate patch keys are refused in file order. Support then checks its
scoped references against the declared surfaces, patches and records. Building child semantics,
slot checks and verified leaf attachment checks run downstream of the prefab envelope.

The managed trace compares prefab addresses, canonical text and structured refusals across 86
directed cases and 144 seeded files. The directed cases include light and support leaves from
five public maps. The native allocation suite sweeps failure through the three owning readers.

**Prefab reference walks**

The native walker reports typed child and support reference occurrences in the order of the
managed walker. Patch keys, corner owners and record lists use their codec order. Chain vertices,
portal intervals and water covers keep their authored order. Record references carry the record ID
and the full anchor on both visits. Explicitly scoped light and roof references have their own visit.

A callback can read the JSON pointer when needed. Each path stores at most three list positions and
formats into fixed storage. Lists already in order use no scratch. Other lists use one pointer per
entry. Callers discard partial observations if a callback stops the walk or the walk returns a refusal.
The managed trace covers 50 directed inputs across all nine topology kinds and 36 seeded surface
inputs with shuffled, member-edited and byte-edited lists.

**Prefab slots and world remapping**

The slot validator checks unique paths and occurrence counts before comparing individual targets.
Local targets resolve within the supplied scope. Record references require one scope for the ID
and anchor. A supplied record pose must match its Local surface and record targets. The Local form of
`$parent` takes the complete supplied parent reference, including its patch coordinates.

World remapping preserves the authored child key and replaces the payload ID and Local references
with their bindings. Roof and materialization annotations use the same bindings. The output slots
follow codec order after remapping. Support splits use sorted surface and patch keys to translate
child pointers into the source file. They emit surfaces without embedded records, followed by
each record with its mapped anchor. Local IDs use `placement/resource/local` and World IDs stay
exact. The returned product owns its text and patch data.

The managed trace compares slot targets, refusal fields and remapped child bytes across 60 directed
cases and 32 seeded cases. The seeded cases vary all nine topology kinds, ordering and input damages.
Allocation sweeps cover child remapping, asset annotations and support splits.

**Verified prefab assets**

A verified asset graph retains the manifest declarations and the bytes of the resources that a later
step decodes: colliders, selections, surfaces, lights and prefabs.
The typed closure opens support and light leaves in asset ID order, using each descriptor's
authored attachment order. It then admits prefab definitions in resource registration order.
Each definition passes closure-free checks before resolving its implicit support and light
targets and verifying its declared leaf dependencies.

Implicit targets use the support's surface and record descriptors without cloning patch geometry.
The closure retains one typed payload per resource, including the result of detecting opaque
attachments. Unmodified instances can reuse the validated definition. Capture structure checks
the canonical child digest. Resource pins are checked at the document's materialization step,
which can reuse the verdict stored by the closure.

The managed comparison covers five public scenes in whole and tiled form, 28 directed synthetic
cases and six generated asset shapes with six cases each. The trace includes the child and frame
digests, typed leaves and structured refusals. One sequence reuses a building before an instance
supplies different suppressions. The allocation suite sweeps the complete draft and frame hashing.

**Prefab ownership and numeric IDs**

A root with a prefab set reserves world IDs by child kind. Identity validation checks instance
bindings, transfers, globals, surfaces, records and placements in managed order. Active transfers
require exactly one live standalone owner. Attachment checks use the standalone record anchor and
descriptor pin, including records supplied by the tiled index.

Numeric validation counts exact transferred bindings once, then checks retired transfers and
placements. A single number can produce range, duplicate and high-water findings in that order.
The result carries all findings and the maximum observed number. The authored high-water mark stays
as supplied. Native uses ordered lookups and builds indexed paths on findings. The trace covers 43
directed inputs and 32 seeded inventories across ownership and numeric checks.

**Prefab expansion inventory**

Prefab validation admits implicit support surfaces, records and lights against `MaxChildren` before
constructing their rows. Captured attachments are excluded. The refusal includes the prefab ID,
the total implicit child count and the limit. Document validation also admits the running sum across live
instances at `$.prefabs.instances`. Expansion uses the caller's `MaxChildren` for that sum.

Reconciliation reuses verified child digests, canonical sizes and collection counts for untouched
definitions. Overrides refresh the modified children. Reference and anchor validation uses the
effective child set, and captured-frame stamps are refreshed when the child or owner changes.

Expansion and product preflight share an inventory over a verified asset closure, a root and its
authored placements. It charges captured bytes and dependencies, authored
geometry and placements, retained instances and overrides, attachment rows, intent and water in
managed order. It checks all ten caller limits in priority order at each managed checkpoint.
Payload text uses UTF-8 byte counts. A native negative limit returns `AuthoredValueMismatch`
with the limit name in `Budget` and the rejected value in `ActualCount`. The managed call raises
an argument exception. Overflow returns `PrefabExpansionCount` with the signed 64-bit limit
and the owning operation.

The inventory borrows the prefab, support and light definitions already decoded by the verified
closure. Standalone placements can skip opaque leaves. A retained prefab placement requires them unless its local attachment rows suppress the
edge. Retired attachment rows still suppress their advertised leaves. Completed prefab and leaf
counts are reused. A cached count that would exceed a limit replays the original checkpoints to
recover the first refusal and its actual count. Child byte measurement uses the canonical writer's
count sink, including patch and record values. It stays separate from the inventory's authored
text and snapshot byte charges.

The managed traces cover 53 directed count and overflow inputs, 18 generated inputs with shared
prefab expansion and retained edits, and 47 canonical sizes across all ten child kinds.

**Prefab child and annotation rules**

Child validation checks the key and local transform before required typed members and payload
identity. Placement transforms and numbers have one owner. Surface children validate duplicate
patch keys in authored order, then require each patch to belong to the child and contain only
geometry. A prefab-local prism leaves instance ownership to expansion. The asset pass checks slot
target syntax after these rules, before walking and binding the targets.

The lamp reader and prefab children use the same light and shadow exclusion checks. The lamp file
checks its own owner token after the shared rules. Marker validation keeps every finding in
managed order and promotes the first. A Support height uses positive zero. Roof links check
the roof, rooms, groups and height in that order, using authored order within each list.

Child validation reuses the payload codec limits and checks one patch at a time. Its scratch
index is proportional to the number of patch keys. The native marker and shadow checks also
accept individual typed records for document validation. Managed traces cover all ten child
kinds across 93 directed cases and 36 seeded inputs. Ten marked rows compare the prefix before
slot binding and retain the managed slot refusal for integration.

**Prefab document structure**

The document check verifies resolver identity and the support recipe before the prefab set.
It checks transfer keys before visiting instances, then validates bindings, overrides, attachments,
building intent, standalone prism storeys and native poses. A removed instance uses ordered
transfer rows indexed by child key. The storey pass uses patch key order and looks up live transfers
by instance and world ID. Structured refusals preserve the managed identifiers and finding order.

The root reader checks submitted collection sizes and topology dimensions. The document pass
checks the canonical byte limit at the end of each respective section through the writer's count
sink. A compact submitted prefab set can pass while its canonical form exceeds the byte limit,
because child writing can add default members.

With a verified closure, the checker resolves instance pins and reconciles declared definitions,
retained Add and Remove intent, and captured owner and child poses. Support and light bindings
are checked from typed keys without splitting their geometry into child payloads. Repeated
instances share the verified definition and its binding inventory. An instance with overrides
has its own reconciled view over the same geometry. Complete documents collect effective marker
ID collisions first, then name collisions, each in ordinal order.

The managed traces cover 74 authored document, capacity and seeded inputs, and 33 verified
instance inputs. They include captured frame digests, implicit support and light bindings, and a
late refusal among 48 instances of one prefab. The allocation runner checks draft cleanup with
and without a closure.

**Partial paint regions**

The paint compiler reads an acquired effective surface view and one target. It cancels shared
material edges before applying source poses. A cell filter limits unposed target patches, and an
open bounds sweep finds the source pieces that can meet each target face. Equal-priority material
conflicts are checked before occlusion. The owned result retains ordered material polygons on the
original face keys and a digest over their exact coordinates.

The compiler checks patch, face, pair, region and vertex limits in managed order. A bounded cell
or pair producer keeps the requested demand on its capacity cause when it has no measured count.
Temporary polygons stay wide. Published points narrow only after the target plane supplies
their exact height. Preparation charges the managed live inventory before compiling patches,
building the bounds sweep or partitioning a face. Each completed target holds its region bytes
against the same allowance while later targets compile.

The managed trace compares 37 directed and 24 seeded cases. Three preparations compare the peak,
retained bytes and first refusals below the peak and at a zero allowance. The native allocation
suite interrupts compilation and checks that the same view can produce a complete answer again.

**Effective prefab owners and geometry**

The enumeration keeps the managed encounter order and retains the authored root and verified
assets. It publishes resource keys as kind and ID pairs, with pre-seat poses, owners, roof
references and attachment pins. Metadata leaves world payloads unpublished and defers missing
external light owners. Its local reference descriptors share immutable geometry. Full
enumeration checks captured standalone pins and publishes remapped children.

The context installs the full enumeration in child kind and ordinal ID order. It shares patch
heights, cells and presence through the retained enumeration. A changed record list gets a new
header over those arrays. Generated surfaces and patches are rehashed before the authored
surfaces and patches are added. Scoped callers can supply their admitted authored patches with
their immutable owner. The context supplies the existing effective surface source input.

The managed trace covers 47 whole-map, tiled-manifest, captured and generated cases in both
modes. It checks the ordered rows, exact pose bits, descriptor pins and installed digests.


**Effective annotations**

The annotation stages read the admitted authored rows and the remapped prefab children. Generated
water stores its raised binary32 height and exact world corners. Local lights use their explicit
frame when present, then their placement owner for authored lights. Prefab lights use their final
frame. Authored entries precede generated entries.

Roof intent filters inactive world placements before sorting and checking its references against
live placements and room records. A live transferred placement wins over an inactive reservation.
Marker capture keeps the authored order, follows it with prefab markers in ordinal order, and
collects duplicate IDs before duplicate names. Support sampling runs after marker capture.

**Effective map product**

Placement supports share one initial source per resolution. The resolver prepares local bindings
in world space, samples the admitted window, and refuses support from a placement whose own
height is still missing. It applies accepted height deltas to placements and their resources
only after every placement resolves. The new context retains the sealed patch, record, surface
hash and storey storage and computes a digest over the changed transforms.

Marker heights sample the final source. The annotation digest includes value provenance for
payload-2 markers. Support witnesses are retained beside the marker and placement results.
The product compiles sorted partial paint targets from one window when a native source is
present, or from the complete effective context when all patches are local. Resident membership,
roof policy and plant queries receive the existing intent, paint and blocker views.
The managed trace covers 32 whole, tiled, directed and seeded products. Seeded products run in
the native seeds program. The allocation suite interrupts preparation and checks that the same
context can produce a complete answer again.

**Map foliage**

Scene generations retain per-patch support-floor bounds, first surface poses, placement and layer
proxies, and exceptional-owner seat poses. The layer indexes return the managed candidate counts
and owner order. Floor searches grow their read rectangle until it reaches no new surface and
visit newly reached buckets as it grows.

The metadata trace compares 72 window queries over whole, tiled and loaded tiled public map inputs.
A window counts every generation chunk whose model reach intersects its draw bounds. Candidates
outside the raster count without opening a support scope. The selected read rectangles, seat
scopes and named bindings feed scene discovery under the same prepared-byte allowance. The
window trace compares 90 scopes and six capacity refusals.

The retained foliage kernel accepts the acquired product, density packs and witness counts.
It serves floor, paint and clearance lookups through spatial indexes, narrows future surface
requests to the retained query allowances, and hashes the input and window identities separately.
Clearance looks up seats after an enabled rule or mask reaches its owner. Each exceptional
owner takes one point preparation per chunk and counts against the remaining scope and face allowances.

The inline reader retains density in 32 by 32 byte chunks. The manifest reader retains pack and chunk
references and checks their counts, lengths, digests and offsets. Both root digests cover the same
authored projection with the raw density digest for each chunk. The projection preserves authored layer
and metadata order and writes chunks by Z then X. Stored packs sort by UTF-16 ordinal layer ID, Z and X.
Stored references carry each pack's region, digest and byte length for the residency pass.
Inline records with repeated chunk keys keep their authored order within the key. C#'s clone refuses them
when computing the native root digest, so that digest carries the refusal.

The foliage codec measures the compact section before it materializes records. It preflights list counts
across the layers and checks the decoded density budget before reserving any layer data.
The codec's heap bound is 216 times the input bytes plus 64 KiB of fixed scratch. The allocation suite
checks both complete forms and worst-case reserves from tiny chunk, pack and metadata entries. Its fault
injection checks that each failed allocation leaves the root unpublished.

The Release fixtures compare the pre-validation document and manifest loaders on both sides.
The direct codec rows separately exercise refusals that the root reader handles first. Each trace compares
canonical storage and authored bytes, any root digests, and the refusal fields supplied by C#. The absence
of a field remains part of the comparison. Each form has 1,000 valid roots, 4,000 roots with one to
three member edits and 2,000 roots with one to three byte edits. The generated trace covers 14,000 inputs across 38 form and edit groups.

**Map number traces**

The [map number fixtures](tests/fixtures/map/) use the C# exact arithmetic as the reference.
`numbers.tsv` records the case count, overflow count, predicate fallback count and SHA-256 for
each operation and operand class. Both drivers recreate the operands from the group seed and
hash little-endian signed 64-bit result words. `numbers-edges.tsv` shows individual border cases
with input parts, status, exact-path flag and result words. Floating-point results are stored as bits.

`refusals.tsv` records the managed document refusal names and numeric values.
The private native map readers use those values and allocate storage only for identifiers that are set.
A failed allocation reports out of memory, and copying a refusal makes an independent record.
Each diagnostic string retains up to 192 UTF-8 bytes on a code point boundary and marks truncation. A list of
names, such as the resources of a dependency cycle, keeps every name whole. A check that collects its findings
returns `findings_refusal`, the first one promoted and all of them in C#'s order.
Refresh the table with `KE_MAP_REFUSALS_UPDATE` set to the fixture directory when the managed enum changes,
then run `worlddata.MapRefusals` and the managed `MapRefusalTests`.

To refresh the fixtures after an intentional reference change, run the managed test in Release
with `KE_MAP_NUMBERS_UPDATE` set to the absolute fixture directory. Rebuild the managed test to copy
the new fixtures, reconfigure the native build to pick them up, then run both checks without the
update variable.

```sh
KE_MAP_NUMBERS_UPDATE="$PWD/native/tests/fixtures/map" dotnet test KhaozEngine.WorldData.Tests -c Release -p:KhaozNativeLibPath="$build" --filter 'FullyQualifiedName~MapNumberTests'
ctest --test-dir "$build" -R '^worlddata\.MapNumbers$'
```

For a mismatched group, set `KE_MAP_NUMBERS_DUMP` to its operation and class, such as
`sign/full`. Set `KE_MAP_NUMBERS_OUTPUT` to a different output file for each driver. Both write
the individual result rows in the same order for a text diff.

Wide water fractions keep one 64-bit limb per part inline. Larger parts use the caller's result
span. The caller supplies a separate scratch span for intermediate arithmetic. Both spans stay
separate from live operands. Arithmetic publishes its result only when the supplied storage fits.
Negation, absolute value, minimum and maximum can share a large operand's result storage, which
must outlive the returned value. `wide_rational_storage::result_limbs` and
`wide_rational_storage::scratch_limbs` give sufficient capacity from the longest operand part
in limbs. Pass `true` to `scratch_limbs` for comparison, which needs no result span.
Binary64 input needs at most 17 result limbs and no scratch. C# was faster when adding fractions from about
16 limbs per part, a size the recorded map never reached, and the next stage will count how
often arithmetic leaves the inline path.

Binary64 conversion truncates the numerator and denominator to
their leading 53 bits, saturates each part to infinity when required, then divides them.

`wide-rationals.tsv` and `wide-rational-edges.tsv` carry the same proof for wide water fractions,
including results beyond fixed predicate storage, narrowing limits and every binary64 exponent.
The readable rows show rational parts in hexadecimal. Use `KE_WIDE_RATIONALS_UPDATE` to refresh
the files, and use the same dump variables to diagnose a differing operation and class.

```sh
KE_WIDE_RATIONALS_UPDATE="$PWD/native/tests/fixtures/map" dotnet test KhaozEngine.WorldData.Tests -c Release -p:KhaozNativeLibPath="$build" --filter 'FullyQualifiedName~WideRationalTests'
ctest --test-dir "$build" -R '^worlddata\.MapWideNumbers$'
```

**Surface patch payloads**

The private map patch codec reads one bounded JSON payload against an expected patch key.
It checks the 1 MiB input cap and the 16-container depth limit before building a JSON tree.
The decoded patch owns packed heights, cells and presence words and shares one copy of each metadata string.
The patch writer preserves the managed field order, stable UTF-16 ordinal record ordering and little-endian arrays.
Both the patch digest and one-record envelope digest use the managed `kemap/surface-patch/1` domain.

Decoder arena allocations have a limit of 128 times the input bytes plus 8 KiB. The JSON tree
and Base64 scratch are temporary. Managed malformed-JSON coordinates are absent from native refusals
because the shared JSON reader reports a parse result without coordinates.
For an input of N bytes, the patch decoder requests at most `(45 + 128 + 3 + 32 + 3 + 5)N + 16 KiB`
of live heap on supported 64-bit Release builds. The terms cover JSON parsing, arena blocks,
record IDs, findings, Base64 scratch and diagnostics. Both decoder bounds exclude caller storage
and allocator bookkeeping. The 45N JSON term covers up to 20N for simultaneous yyjson value
buffers, 22N for saved text faults and 3N for the input copy. The tests hold the bounds against
dense inputs and fail each allocation in turn on valid, damaged and folder-backed reads.
The writer checks its size where the managed codec does: after each record, after every 64 entries of
a record list and at the end of that list. Capacity also wins when the bytes already written exceed
the limit as a writer refusal unwinds. Numeric properties are validated before their names are
emitted. Allocation failure stays out-of-memory. The byte count depends on when the writer empties
its buffer, so the traces compare the reason and omit that count.
A prism outside the binary32 range fails during encoding. C++ reports `ValueNonfinite` and
the managed writer throws an untyped `ArgumentException`.

The patch traces compare encoded bytes, patch and record digests, refusal identifiers and finding order.
`patch-inputs.tsv` contains directed input payloads. `patch-cases.tsv` contains their expected replies,
including the count and size boundaries generated by the test drivers.
`patch-groups.tsv` pins the seed, case count and digest for each group. Both sides make the seeded cases
with the same integer generator. The valid corpus covers all nine record kinds, corner and edge
entries, and small pools of shuffled IDs, surfaces, slots and addresses, so that each sort key of the
encoder decides between entries. A damaged patch is such a patch with one to three damages, to its JSON
members and elements or to its bytes.

A case count says how many patches one seeded rule ran over, not how many checks differ. `dimensions`
is one rule over 4,096 sizes, `rich` one generator over 12,000 patches, `members` ten kinds of member
damage over 25,000 patches. Four byte-damage groups cover 10,000 patches each, and `bytes-cut`
covers 200 seeded truncations.
With `KE_MAP_PATCH_OUTPUT` set to an existing directory both drivers also write the rows of each group
there, for a text diff.
Set `KE_MAP_PATCH_UPDATE` to the fixture directory and run the managed `MapPatchTraceTests` to refresh.
Then copy the refreshed fixtures with a managed build, reconfigure the CMake build and run
`worlddata.MapPatch` and `MapPatchTraceTests` without the update setting.

**Map foliage chunk preparation**

The retained window can generate one chunk of compact plant columns from a layer and key. It acquires
support and clearance on the first in-raster candidate, or when an empty in-raster chunk needs its digest.
Each call owns its preparation, columns and admission work, so calls can share a window across threads.
The dependency digest covers the selected support and clearance inputs, density, models and their resources.
A wholly off-raster chunk prepares nothing and binds the raster and policy.
An area query clips each chunk to a half-open rectangle and returns chunks in Z then X order.
All chunks share the query sample and retained-byte allowances. A refusal returns the work
charged before it and publishes no chunks.

Solid and roof masks share
the centre answer for a present cell's canonical support owner and occupied space. Each cell keeps
one fixed-size answer, including the reason or status. The native preparation face limit bounds the
size of the table. Managed preparation accounts for the answer in its per-face byte charge.
Capacity refusals are retryable. Equal sort keys keep their input order by row position. Optional cell
proof and clearance storage can fall back to exact selection on allocation failure.
Doors use a spatial index of the sample point. A rule door can use its distance bound, clipped to
the original proxy. A targeted door retains the original proxy because selecting its target can
refuse outside the radius. Dense hits use the same ordered door list as the exact path. The index holds at most
two 48-byte nodes per door, with one candidate index per door in the worker's scratch space.
Support grids enumerate acquired patches and the set presence bits inside the grid window.
The area limit still applies to the full window. Failed acquired patches are checked in patch
order before compiling any faces of that grid.

The isolated plant reader tests can also supply a validated layer and effective view directly. These inputs
include one density entry per advertised chunk and one owner entry per exception mask. An unloaded
density chunk has a null entry, and a mask whose owner is outside the captured window has an empty
entry. Preparation refuses a mismatched length or fewer placement candidates than supplied blockers.
World paint targets come from the acquired surface records. Posed paint is handled by the supplied
partial-paint regions. A caller with a scene admission can retain each compact world-paint source once
while building the floor grids. Each use still charges the source faces, checks the patch limit, and clips
against the current target. Geometry that cannot be retained is compiled directly. A posed floor applies
world paint before transforming the logical faces. Its
grid locates samples in local cell units and interpolates height and normal in binary32 before applying
the pose. Clearance uses the transformed centres and scales cardinal distances by the effective cell
size. Blocker placement tags use ordinal case-insensitive matching. Edge fade retries a capacity
refusal because the refusal can come from a temporary allocation failure. Equal sort keys keep their
input order by row position. The cell proof and cache can fall back to uncached selection on allocation
failure, and the world-paint cache can fall back to direct compilation. Other interruptions report
missing memory, including diagnostic storage.

A single unit-metre support grid can share a proved support decision per present cell. The flat array
records either a constant occupied space or the reason exact selection must continue. Only a matching
physical face can start a proof. The proof checks the prepared window, touching rooms, aligned
footprints, other floor faces, the cell's triangles and the height interval in managed order. A posed
sample grid goes through exact selection. On a plain grid, the proof checks a posed room's bounds and
rejects cells touching the certified bounds of other posed lattices. Allocation and capacity refusals
are retryable.
Both binding kinds and the cardinal fade neighbours use this path.

The plant trace fixtures compare nine ground themes and six clearance and instance themes against
managed output. The posed themes reuse 32 seeds each. A turned legacy floor exercises the logical
fallback path. The plant-cell fixtures count each proof result per theme. Directed proof rows cover
28 cell shapes and exclusions, six two-point sequences, 13 warmed edge samples and eight line scenes
sampled on each side of their boundaries.
The same decision fixtures also run with both implementations' cell caches disabled.
The scene plant trace compares 452 chunk rows and 140 area results, including twelve painted seeds with surface
and space bindings. The compact inventory charges shared string references once. In particular, one interned
string can supply both the layer ID and policy ID while the managed reader holds two separate strings.
Window planning remembers owner rows by their numeric index and keeps the order of the first sight in each
layer. Bucket probes and owner rows debit a 1,048,576-step allowance across the window. A refusal carries
`MaxFoliageOwnerWork`, the first refused count and the allowance.
The earlier generation capture admits at most 2,097,152 applicable rule checks across placements under
`MaxFoliageRuleChecks`, before it projects any rules for the refused placement.

A native chunk or area call shares 1,048,576 units of `MaxFoliageClearanceWork`. A mask search at a cold
cell center and a door search with targeted doors each charge 1 plus one unit for each group of 64
prepared rows. Both readers charge one unit before evaluating a hit in the original level and rank order
and 32 units before a target lookup, including a reused lookup. The first blocking answer stops the
pass. The fixture records each call's count and both boundaries for a mask-only and a targeted-door case.

`window_preparation` makes the products of one window, or none. `window_inputs` holds what they share: the generation,
the scope, one ledger and `window_manifest`, which compares `map.json` with the opened map before the first read and
again after the last read of the whole window. An acquisition on its own still compares at both ends itself. The steps
come in the order of `MapRenderResidency.Build`. Each `advance` does one piece, so a window can be given up in between.
A refusal ends the window: every product gives its rows and inputs back, and nothing can be read. After the last piece
the products are whole and no longer change.
`window_plants` is the first product: one capture of the inputs, then one chunk for each piece. The inputs go with the
last chunk. Then the models of all chunks get their numbers in one table, in ordinal order, and each chunk its view.
Every chunk of a whole window carries its own charge, so it can go before the window or stay after it.

`window_owner` holds the rows of a whole window behind a token of the kind `prepared_window`. The renderer and the
producers read them through `khaoz/worlddata/prepared_window.hpp`: `share_plant_chunk` shares one chunk without a copy.
The rows never change, so any thread may read a share. It keeps its chunk after the window has dropped it and after
the token has ended, and the ledger gets the bytes back with the last share. Each share also keeps the ledger, so a
whole window lets go of the names in it and keeps the counts. `worlddata.MapPreparedWindow` checks the rows, the
bytes, the refusals and many threads. `tests/prepared_window_fixture.hpp` makes such a window from the public map
`shore` with two kinds of trees, for the tests of others.

`summarize_plant_chunk` derives from the rows of one chunk what the renderer needs of them: the anchor, the
bounds over all posed models, the ground rectangle of each run of up to 128 rows and the digest. The answers
equal `NativeMapFoliage.Group` and `MapFoliageRenderHandoff` bit for bit. A chunk without plants has no summary.
`plant_row_bounds` works out the bounds in the vector lanes of `render/animation/lanes.hpp`, all rows of a chunk in
one form. A processor without the fused instruction takes the slow form, which gives the same bits. The lanes put
minus zero below zero, as `Math.Min` does, so a bound of zero keeps its sign.
`flat_array_digest` writes the numbers of the digest straight into one block of 4096 bytes and hashes it when full.
The bytes are those of the indented form of `Utf8JsonWriter`.

**Ground shapes and answers**

`map/ground_surface.hpp` checks a surface against its decoded patch and `map/ground_shape.hpp` compiles it, as
`MapSurfaceCompiler` does. A shape is one block of memory that nothing changes afterwards: the vertices with their
lattice address, exact place and float offset, the faces in face key order with normal and paint, the fallback cells
and the anchor. The counting pass sizes that block, so the face budget refuses before anything is allocated. The same
memory resource serves a patch-sized point index of at most about 50 KB. The boundary row lives on the stack.
A shared corner or side middle is found by its
place in the patch. A reused corner is copied from the stored vertex, so only the shared middles of cell sides compare
heights. Neither can differ for a decoded patch, in C# either, which is why a directed row calls the check itself.
`map/ground_lattice.hpp` holds the frame math, among it the cell under a world point.
Exact arithmetic uses the native wide integer operations where the compiler supplies them. The general divider
normalizes the divisor and uses two half-word quotient digits when a full word instruction is unavailable.
MSVC x64 uses its word division intrinsic in the same algorithm. Directed number rows compare that algorithm with
the bitwise reference, including one and two corrections in the half-word estimates.

`map/ground_query.hpp` answers points against one shape. It looks in the cells whose closed square holds the point,
lowest cell first, which gives the first face in key order. Each batch computes the patch origin once. Metre cells
use the coordinate directly, including a shift and mask for a power-of-two denominator. The first-face, cell, and
parent queries share one evaluator. It uses the same integer areas for containment and height when dyadic coordinates and a common height scale pass
the 126-bit bound before multiplication. Otherwise it uses the interval predicate and wide height arithmetic.
A height is exact and only its reduced value has to fit 64-bit parts. The cell under a place and the cells of a window need
only their whole numbers to fit, and not the fraction that gives them. Affine sides and exact values also use
bounded arithmetic for inline coefficients when their operand lengths prove the sums fit.
Split-parent faces whose centres have non-dyadic horizontal coordinates use the wide evaluator. `map/ground_legacy.hpp` keeps the float recipes of the old tile ground and
of the foliage support grid. Turned and scaled surfaces are not covered.

The float results follow the managed order of operations. Normals use the tile vector math, which rounds where
`Vector3` does, and the old tile ground keeps its float offsets beside the exact place. The files with float work
build with the world data FP options. Interval arithmetic is inline at its predicate callers so their float
options apply to the bound calculations. Directed rows compare the resulting endpoint bits with the original interval
operations for NaNs, infinities, signed zeros, subnormals, and finite bounds.
Pairwise interval bounds keep the first of equal candidates, including their zero sign.

`ground-cases.tsv` holds single cases with their surface, payload, queries and reply: one for each check and border of
the shape, the queries, the frame functions and the old tile height, and the first cases of the seeded themes.
`ground-groups.tsv` pins for each group the case count, the number of faces or points, the kinds and the SHA-256. The
shape groups are 9 themes with 21,204 patches, and their kinds are refusal numbers. The point groups are 5 themes times
9 places with 530,457 points: 0 outside, 1 inside a face, 2 inside a fan, 3 a cell corner, 4 a side that two cells
share, 5 a side on the outline, 6 a line inside a cell, 7 a vertex on a cell side and 8 a vertex inside a cell. Kind 9
marks the points put 2^-40 beside a place, which also count under one of the 9. The frame, old tile height and table
groups have 20,000 cases each.

Both drivers make the seeded surfaces, payloads and points from the same integer generator. To refresh the two files,
run the managed test with the update setting, rebuild the managed project so that it copies them, reconfigure the
native build and run both sides without the setting.

```sh
KE_MAP_GROUND_UPDATE="$PWD/native/tests/fixtures/map" dotnet test KhaozEngine.WorldData.Tests -c Release -p:KhaozNativeLibPath="$build" --filter 'FullyQualifiedName~MapGroundTraceTests'
ctest --test-dir "$build" -R '^worlddata\.MapGround$'
```


**Map spaces**

`map/space_effective_view.hpp` borrows the surface frames, roles and indoor spans, acquired patch
reads, witness records and the query scope. The effective-context bit is independent of the
per-surface and per-record poses. Membership takes a slot that was never read and that no empty range
covers for empty only when the acquisition is complete and no limit of height, space or role can have
hidden a patch. A search that ended early and named nothing refuses a point that would resolve.
A surface pose freezes its footprint polygons, physical and opening faces, raised spans and portal
vertices. A prism uses the pose of its record for its rings and height limits. Acquisition and
lower-cell classification still use the authored patch and slot.

The space primitives convert observer coordinates to exact world coordinates, prepare affine edges and triangle
planes, and classify lower cells before compilation. Preparation indexes anchored records, resolves space
owners, and makes sparse patch masks for closed footprint contact, indoor spans and portal chain endpoints.
Measurement checks each acquired ground cell before adding its physical faces. The first cell over the
patch limit stops the walk before any later cell can produce a diagnostic. Preparation validates the
borrowed inputs before publishing cells in witness order, and prepares opening planes, portal
segments and room rings once. Closed footprint contact uses exact polygon tests when either lattice is posed.
A posed target cell must be at least four coordinate quanta wide to certify the search range. The scene
allowance charges span faces and four chart faces per selected posed legacy fallback before compilation.
Prepared posed cells are indexed by exact bounds and retain their acquisition rank. A ceiling with an opening reference discovers cells on the opening's surface,
then validates the authored ceiling patches at their centres in demand order. When those surfaces differ,
the first matching patch reserves one eight-byte stamp per acquired read. Each bound counts its own distinct
reads. The stamps are reused across footprints and released before preparing portals. A resolved ceiling
uses the opening face set for the discovered slot when available and the discovered physical faces otherwise.
Failed bound associations retain
their point-time status. Footprint cells
exclude the authored high column and row
edges even when rows run toward negative Z. General rings use winding and use the two incident edges at a
vertex. Triangle heights use closed containment. Direction prefers the first half-open hit and otherwise uses
the first closed hit.

`space-primitive-groups.tsv` compares eight observer placements, 38 polygon placements, 33 triangle placements
and ten lower-cell cases over 192 seeds each. `space-primitive-cases.tsv` keeps the first four seeds readable.
Set `KE_MAP_SPACES_UPDATE` to the fixture directory when running the managed `MapSpacePrimitiveTraceTests` to
refresh the files. Run `worlddata.MapSpaces` and the managed primitive test without that setting to compare. Set
`KE_MAP_SPACES_DUMP` to an existing directory on either side to write all rows.

`space-prepared-groups.tsv` compares 3,034 preparation rows across 75 scenes, with 64 seeded scenes
and 11 directed variations. It includes cell ranks, bound associations, height planes, portal junctions
and prism containment. Six posed scenes cover distinct surface and record transforms, both indoor span
windings and a turned legacy floor. The 33 directed preparation rows include the patch face limit and
the four-quantum range certificate.
`MapPreparedSpaceTraceTests` and `MapSpacePreparationRefusalTests` write these fixtures with the same
update setting. The C++ prepared comparison runs as `worlddata.MapSpacesSeeds`.

The prepared observer answers points or batches with caller-owned scratch. It queues footprint, portal and
indoor demands before selecting an interval. Per-query stamps charge each patch, physical cell and opening
once. The shared point kernel selects portals first, then clips and carves prisms and applies effective
ancestor pruning. Observation keeps the acquired witness and exact observer point even on a refusal.

`space-observation-groups.tsv` compares 6,789 observations across 73 scenes and all seven membership statuses.
The first two seeded scenes and the nine directed scenes have readable rows. The scope fixture supplies
the acquired frame and witness for both sides. `MapSpaceObservationTraceTests` refreshes these files.

The prepared roof buffer admits the borrowed scene header before checking the roof inventory and acquired
geometry. The header uses the C# byte formula and funds the native intent rows and their ID index. The
planner and compiler spend the remaining allowance using fixed native row sizes so refusal byte demands
are stable across platforms. A scoped scene's native byte demand is at most its C# demand, so the native
reader admits the scene at the same limit that C# does. An untouched acquired patch must stay within
the managed planning index's 256 bytes per read at every stage. Its 64-byte descriptor and two
eight-byte index entries peak at 80 bytes. The demand index and its masks are released before a
ceiling stamp can replace that index. Only the first demand for a patch reserves its mask, and only
selected patches get a compiled product. An opening uses the remaining bound associations.
Measurement, lookup and sweep storage is admitted before allocation and can refuse before the header
is ready. Raised span and chart faces are reserved before physical patches and openings are compiled
against the remaining face allowance. A posed patch charges transformed vertices, faces and offsets
before it allocates them. The roof scene prepares all four affine triangles of each posed legacy chart. A refusal retains
the completed geometry counts. Posed prism sweeps admit their temporary storage through the scene byte
allowance. Portals that name the same anchored band share its prepared segments. Complete-policy roof
preparation validates each prism against its parent's exact occupied pieces before planning membership.
It charges the scoped validation workspace, checks vertical separation, and checks unrelated pieces
for positive-volume overlap. The overlap query counts its 32-bit candidate rows before allocation.
Convex rings and the first uncovered fragment borrow the existing polygon. Validation and membership
construction spend one face allowance.
Prism validation checks all local rings before checking the transformed rings. Ring geometry
refusals name the piece kind, field path and index. The footprint planning pass defers cell
geometry refusals to emission order. The first refusal includes faces already admitted and the
producer's geometry identifiers. Temporary validation storage is released before membership rows
are built.

A shared roof buffer keeps its geometry and concealment rules immutable. Each worker's scratch retains the
prepared state and exposes live rows until its next query. The acquisition and authored IDs outlive the state
and the results. Sorted room and group references let the buffer visit only the links reachable from a
resolved room. Auto conceals a roof when the observer's exact Y is strictly below any of those links' heights.
Concealment switches off colour and camera boom blocking. Shadow casting and sky picking stay enabled.
The two explicit modes select the same visible or concealed channels independently of membership.

`MapPreparedRoofTraceTests` writes `roof-scenes.tsv`, `roof-cases.tsv` and `roof-groups.tsv` with the
same update setting. `worlddata.MapRoofSeeds` compares 905 admission, validation and observation rows over 89 scenes,
including preparation counts and the four channels in every mode. The strict cases cover concave and
nested rooms, a prepared-byte refusal, peer overlap, parent containment and vertical separation.
The posed cases cover a roof link over a
turned room, the chart face boundary and a byte refusal before a transformed patch copy. The byte case
uses the storage accounting of each runtime and compares the refusal kind.
`room-byte-growth.tsv` records the header and both minima of scenes in which one thing stands at two counts.
`MapRoomGrowthByteTests` writes the managed minima with the same update setting. The native test checks that each
native minimum grows by exactly the lines of its things. The rooms row includes 256 prisms.
Room membership allows 256 prisms per window under `MaxMembershipRooms`. Additional record-anchor patch
reads use the scope's `MaxRecordReads`, which defaults to 64. The composed effective-window policy allows
1,536 carried topology records under `MaxWindowRecords`. Both fixed limits are absent from the scope digest.

`roof-byte-limits.tsv` records four pairs of native and managed minima. They include an open top and
an opening below a separately named ceiling, each with 384 distant one-cell patches. Both readers
check the last refused byte and the first accepted byte. The native test also tries the managed limit.
`worlddata.MapRoofAllocations` checks that the masks and their charge are released together, the first
query, scratch reuse across a change of membership and complete-policy recovery after failed allocations.

Placement cells divide each 64-tile region into equal half-open cells no wider than 1,024 metres.
Discovery keeps the binary64 boundaries. Each local cell rectangle is relative to a whole-metre
anchor. A roof cell reacquires physical coverage from its required resource metadata, then extends
it to encompass any acquired prism. The replacement keeps the previous scene alive until it succeeds.
`worlddata.MapPlacementCells` compares 111 grid cases with the managed reader.
`worlddata.MapPlacementCellSeeds` compares 12 acquisitions, including the scope frame, patch
witnesses and candidate-patch refusals.

Placement routing validates caller layer assets and LOD counts against the captured asset graph.
Each window shares its checked policy index with its cells. Routing returns ordinary, clustered
or animated placements in acquired scene order. Animated assets cannot belong to a clustered layer
or an acquired roof. `worlddata.MapPlacementRouting` compares the caller policy checks and ordered
routes with the managed reader.

Placement render rows carry the asset and placement identities, a whole-metre submission anchor,
the finished binary32 matrix and absolute binary64 bounds. Their 32-byte content stamp follows
the row kind, geometry and verified render resources. A roof index addresses a separate evaluator,
so a change in roof visibility can reuse the placement rows. `worlddata.MapPlacementRows` compares
matrix and bounds bits, the unwelded managed cluster digest, and roof row identity.

`window_placements` is the product of a window that prepares its rows and the canonical cells selected by clustered
placements: the routes, one cell for each piece, the rows, and last the roofs of the window itself. It publishes
ordinary rows first, then cells in layer and grid order with members in placement ID order. Each
cell retains its source scene and any roof evaluator. The optional roof index addresses the row's evaluator when it
contains that placement.
An object is a roof when the map or any standing building of the map names it, whichever buildings the window sees.
`scene_roofs` holds these names once for a source and answers where a scene fills its roof list. So an object has the
same cohort, cell and stamp in every window. `roof_name_bytes` counts 64 bytes and the length of each name, and no limit
refuses them, so the rows of a map keep the whole of their own limit. The names of a removed building count for nothing. A name without an object
is refused where its building is loaded. A window in which such a roof has an animated asset is refused with the ID of
the object, also when the building that names it is far away.
`worlddata.MapPlacementWindowSeeds` compares 99 windows with the managed preparation, 49 of them with cells and plants
on one ledger: the rows, the counts, the byte peak and the first of two refusals. 31 of the windows are on eleven small
maps with a door that a building beside the window, far away in its cell or in the next cell calls a roof.
`worlddata.MapPlacementWindowAllocations` compares the storage that the products of each window hold with their
charge. It also fails the allocations of a window with cells and plants, each one near the ends of a piece and some
between them, and checks two roof products held concurrently and the peak of an interrupted roof preparation.

The scene of the window, the inputs and the chunks of the plants and the cells count on one ledger. Patch scopes,
prepared faces, selected resources and paint targets accumulate across them. A chunk asks the ledger before
each compilation, because its paint takes faces that its own limit does not know. So does each cell of the old tile
recipe in a support grid: like the managed compile it reserves 768 faces, however few it has. Prepared bytes follow the window,
cell scenes and roof evaluators that own them. Preparation reserves routing, publication and roof
storage before allocation. Roof planning and validation use temporary workspace, and finished roof
buffers retain the record index, spaces, geometry and intent. Placement inventory charges use fixed
object sizes and row counts across the supported standard libraries. What a whole window keeps
is charged with the size of its own objects, lists and texts.

The cold point adapter plans exact demands for each query. Its bound context compiles each demanded
physical cell and opening once and can serve repeated queries against the same acquisition. Opening masks
deduplicate those cells before compilation. A failed allocation refuses with capacity exceeded and leaves the
boundary or prism cache available for a later attempt. Missing memory in a part of a question ends the
whole question, since the refusal it replaced may have been one that the managed code reads on past. A point budget
counts only the demanded cells of acquired patches outside the shared context. A portal source patch past
that budget refuses only when the context is prepared, so an earlier rule still wins, while a footprint cell
past it refuses at once. The raw
column preserves portal order and carved room intervals. Reused results keep room paths across outside
answers, refusals and shorter columns. Support inspects all captured floors, groups
reachable spaces through incident apertures, and applies the height, normal, seam and current-face rules.

`space-cold-groups.tsv` compares the cold point, raw column, reused context and support against the
managed entries. The trace includes exact bounds, fragment and boundary digests, candidate order,
height and normal bits, and the first aperture used to reach a support owner. `worlddata.MapSupportSeeds`
replays the trace. `space-cold-refusals.tsv` checks typed refusals and names the outcomes C# reports as
text, with their native reasons and identifiers, including the surviving owners of an occupied overlap.
Refresh both with `MapColdSpaceTraceTests` and `KE_MAP_SPACES_UPDATE`. `space-point-refusals.tsv` holds the
refusal that a point gives first, with every field. `MapSpacePointRefusalTests` refreshes it.




The [format comparison](../KhaozEngine.WorldData.Tests/Tiles/TileFormatCorpus.cs) checks the original
format 1 reader and a publication of a live document against frozen control rows and a separately loaded
managed world. It removes the reader's input copy before reconstructing a streaming source. Forced
saves go to empty directories. Dirty-only saves start from separate copies so clean files and
markers in unloaded regions can survive. The [fixture inventory](tests/fixtures/tiles/inventory.json)
names the public inputs, migration callbacks, expected rows and save checks. Standalone prefab
files stay in the managed tests.

The streaming comparison asks both worlds for every [compared product](../KhaozEngine.TileWorld/README.md#compared-products)
after each edit, save, unload, failed load, deletion, restore and catalog repair. It publishes the control through a second
document and checks that the native rows agree. The fixtures also check relevant public answers and frozen reference rows.
[TileProductCheckpointTests](../KhaozEngine.WorldData.Tests/Tiles/TileProductCheckpointTests.cs) does the same on a world with
a ramp, water, decks, boxes and a clearance overlap. It holds one borrow while the world is edited, published again and saved,
and it reads a finished bake and a prepared clearance check after the document's counterpart has closed.

For a local corpus, the diagnostic `TilePrivateCorpusTests.CompareSuppliedCorpus` takes absolute
paths in `M5_TILE_CORPUS` and `M5_TILE_OUT`. Supply a readable tree containing at least one
`world.json` and its regions and catalogs, with no links. Use a new output path outside the input
tree. The diagnostic writes the compared trees and a `receipt.json` with relative paths, source
bytes, hashes, decoded rows, validation findings and identities. Keep that output with the input's
private evidence. The normal test runs exclude diagnostics.

The diagnostic [TileReadWorkloadTests](../KhaozEngine.WorldData.Tests/Tiles/TileReadWorkloadTests.cs) times public C#
entry points and direct native reads on a generated world or on the world folder in `M5_WORLD`. Run it in Release
with `DOTNET_TieredCompilation=0`. Its rows go to the test output, or to the folder that `M5_WORKLOAD_OUT` names, which
must not hold a finished run. There they get the name `tile-reads.tsv` only after every answer of both sides has matched,
so a failed run leaves `tile-reads.tsv.partial`. The columns are the case, the side, the part, the calls, the total
microseconds and the nanoseconds per call of the fastest of seven equal measurements, the managed bytes that the calling
thread allocated in it, and the microseconds of the measurement before the seven, which also compiled the code. A busy
machine slows whole runs, so compare two builds in turn and over several runs. The part is `open` for opening a read,
`kernel` for the native call and its public answer on a read that is already open, and `whole` for the public operation,
which on the native side also opens the read. With thousands of questions such a native `whole` row asks each eighth of
them. It finds a current copy of the world, with two exceptions. The rebake opens the first read after an edit, so it
publishes the edited region. The clearance check starts without a copy, makes one and ends it. Any other operation that
finds no copy also pays the `open` row for the first of a document. A case that managed code cannot call says `not there`.
The diagnostic label `managed` identifies the C# entry point, which can itself call C++. The snapshot path timing uses
a copied flag map. Production path searches read the live map.

The rows after the clearance check come from [TileEditWorkload](../KhaozEngine.WorldData.Tests/Tiles/TileEditWorkload.cs) and
have no counterpart to compare with. They are what a change costs: a value of a layer by index and through `foreach`, the
first write to a layer that the last publication shares and the writes after it, one step of an editor stroke with its
rebakes, without and with a publication, the interiors of the world, a region from its file, and the opens after a region
came or went and beside the largest foliage raster. A world without a room gets its lowest storeys made indoors for the
interiors.

The folder also gets the measured world, so that a native program can load the same one. A world without a clearance rule
is measured with a made-up one, and the exported header holds it. `header.rows`, `catalog.rows` and one `region-NNN.rows`
for each region hold the header, the catalog and the complete region rows, including the layers. The index
`world.tsv` has one tab-separated record per line. The `tile_size`, `plane_height` and `planes` records hold their
values. The `header` and `catalog` records hold a file and byte count. The `region` records hold the file, byte count,
x and z of each resident, in arrival order. The folder is as private as its world.

The program `khaoz_native_tiles_channel_costs` from [measure_tiles_channels.cpp](tests/measure_tiles_channels.cpp) reads
those rows, hands over the world and builds every channel of one region on plane 0, the world description, the interiors of the world and an
indoor fill of 4,096 tiles. It times the object pass, the lattice and the samples of one batch of
[ground cover](#ground-cover) alone. One more row takes the same samples with 10,000 doors that are too far away, which
the object pass leaves out. A world without foliage gets a made-up layer with every rule on and one plant for each square
metre. The program is built with the tests and is not one. Its arguments are the folder and, if wanted, the region x and z.
Without them it takes the region with the most ground cells. It prints rows with the columns of `tile-reads.tsv`, one
call each, where the bytes are zero because no managed memory is involved.
The last column is the first build and the time before it an equal second one. A second row for each channel and for the
interiors, its `warm read`, times the public read alone when the cache holds the product. It includes the request check.
The interiors are those of the whole world. The fill starts in the middle of the chosen region, in a copy of the world
in which all 4,096 tiles of that region are indoors on plane 0.

Two groups of rows cover more than one region. The rows `after a foliage edit` change one density value and publish the
world again. Then they read the cover generation of every region and build every batch, and the three parts of all batches
follow. The batches and these parts are timed once, so their two times are the same number. The rows with 204,800 objects
leave the folder aside. They build one batch in a made-up world of 1,024 regions, in which a long archetype makes every
region count.

Native tile reader tests build a whole world with `product_document`. It sends changed parts and regions through
`handover_document` and publishes the prepared lease. Tests of malformed reader input draft the bad rows explicitly,
and tests of original files use the file readers. The frozen trace compares retained versions from one writer and
fresh hand-overs against the recorded answers. For an invalid body it verifies the public refusal, then drafts that
body over a legal version to exercise the reader.

A first hand-over takes the header and all loaded and known regions. An ordinary edit sends changed rows and shares the
remaining payloads. Preparation still merges the version's block entries. A residency change also rebuilds the loaded
order, and removing the last stray can scan other loaded regions. Publication itself swaps the prepared version into view.

The internal JSON reader checks syntax with a [shared token reader](src/worlddata/json/token_reader.cpp)
before yyjson builds the document. It follows System.Text.Json with comments skipped, trailing
commas allowed and a maximum depth of 64. A caller can change this with the options `strict`, which
refuses comments and trailing commas and is off by default, and `max_depth`, which is 64 by default
and cannot go higher. Only whitespace can separate a property name from its
colon. A raw U+2028 or U+2029 in a single-line comment is invalid. Both are allowed in strings
and block comments. The token reader also gives the text of `true`, `false` and `null`, and `position()`
is the byte offset where it stands. After a refusal that is the offset at which System.Text.Json reports
the fault. yyjson takes its memory from `operator new`, so a failed allocation throws `std::bad_alloc`
and never looks like bad JSON. The writer counts its bytes in `bytes_written()` and has no limit
of its own.
Nodes and their text views borrow the document during the read callback.
Number nodes preserve their original tokens. Within that callback, fast_float rounds complete
JSON numbers directly to the requested IEEE width on every RID, including signed zero,
subnormals and signed infinity. `Utf8JsonReader` rounds some exact halves away from the even
neighbour: a whole number written with 20 digits or more, trailing zeros included, such as
`16777217.000000000000` for a single, and a number near zero written with at least 113 digits for a
single or 768 for a double, where the zeros after the point count. The core keeps the correct
rounding everywhere, so such a hand-written number can differ from C# in its last bit
([#2373](https://github.com/APKiwiOrg/KhaozEngine/issues/2373)). No writer of the engine makes one.
Malformed tokens and valid numeric
prefixes followed by extra input have distinct statuses and leave the destination unchanged. Object and array traversal
visit each member or element in source order.
Use the array visitor for a full pass because indexed access can walk from the first element.
Lookup chooses last-wins or duplicate refusal and uses either exact names or .NET ordinal
case-insensitive matching for ASCII keys.

The TileWorld manifest reader uses [ordinal casing from .NET 10 with invariant globalization](src/worlddata/common/ordinal_fold_table.inc)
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
`faulty_raw_text` gives the bytes of a marked string as they stand in the input. Nothing has checked
them, so they never go to `unescaped`.
The token reader gives names and strings as their raw text, and `unescaped` in
[js_escape.cpp](src/worlddata/json/js_escape.cpp) takes the escapes out for every caller that reads with it.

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

Each resident region holds immutable object and marker row blocks. Their text is stored as UTF-16 units, and
repeated texts share a place within their block. Region copies use strict UTF-8 on the wire when the units form valid
text, and raw UTF-16 when a surrogate has no partner. The block boundary refuses rows or texts that cannot fit in a
32-bit allocation. The original region reader reports `KHAOZ_ERROR_UNSUPPORTED` when its valid text would exceed
that limit.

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
File versions retain their selection independently of handed-over worlds.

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

`khaoz_tiles_copy_manifest` returns the [manifest rows](src/worlddata/tiles/manifest_rows.cpp) and one loaded flag
per entry. File versions keep the original manifest order. Handed-over versions list known regions by block key with
their hashes and flag 0, then residents in arrival order with null hashes and flag 1. `khaoz_tiles_read_region` takes
a resident key. Its [region rows](src/worlddata/tiles/region_rows.cpp) and counts identify the same immutable body
revision, which can predate the document generation. A verified source digest describes the raw file. Both calls
return the document lineage. Probe with zero capacities, then fill all disjoint spans on the same lease. A short span
reports every required size and leaves all destinations untouched.

`khaoz_tiles_read_identity` computes scheme 2 on a single lease. The first identity read of a resident hashes the
canonical region serialization without save validation. File versions use the same serialization. The digest stays
with the immutable region block, so later versions that share the block reuse it. Each unloaded entry takes its
original UTF-16 hash and invariant lowercase spelling from the caller. The reader checks the keys, presence and raw
code units against the lease. A null hash reports the region before hashing. Catalog identity needs the exact completed
selection and an empty hash span. Combined identity checks both requirements. The scheme spells nonfinite numbers
independently of the JSON writer.

World saves encode canonical region and manifest JSON from a leased version. Manifest region rows
go by Z and then X. A verified retained region keeps the selected manifest's hash. A rewritten
region gets the SHA-256 of its canonical bytes. A marker from the document's source carries forward
only for an unloaded region. Loaded markers take precedence by name. Among loaded regions the
last one by Z and then X wins, and names are ordered by their UTF-16 units.

A prefab has no version, so all of it comes as rows, whose layers are little-endian elements.
Every list and every entry of one can be null, and a null entry has no rows after its presence.

| Fields | Rows |
|---|---|
| 180 to 183 | Name, width, height, plane count |
| 184, 185, 186 | Whether the planes are there, their count, then for each whether it is |
| 187 to 192 | The layers of a plane: relative heights, underlay, overlay, its shape, its rotation, settings |
| 193, 194, 195 | The same for the objects |
| 196 to 204 | Archetype id, x, z, plane, rotation, size x, size z, tag count, tag |
| 205, 206, 207 | The same for the markers |
| 208 to 213 | Name, x, z, plane, tag count, tag |

A save checks the document before it writes any bytes. `KHAOZ_TILES_FAMILY_WRITE` has the reasons
for what no file can hold, such as a number that is not finite, whose field names the place. What
the next load would refuse, such as an object outside its region, has the reason and the
identifiers of that load. A refused plan returns no plan token.

[SavedWorldJudgeTests](../KhaozEngine.TileWorld.Tests/TileWorld/Saves/SavedWorldJudgeTests.cs)
compares saves of worlds and prefabs with the frozen fixtures and their recorded allowances. It
also checks changed world bytes against an independent C# encoder. [test_tiles_write.cpp](tests/test_tiles_write.cpp)
checks the encoder rules on every platform.

Every tiles export checks each output against the other outputs and all input storage
before writing. This includes descriptors, read contexts, arrays and nested spans such as
file names, source bytes, plane blocks, map flags and hash text. Destination buffers
must also be disjoint from one another. An overlap returns `KHAOZ_ERROR_INVALID_ARGUMENT`
and leaves the shared storage untouched. Disjoint valid output records are still cleared,
including counts, digests and refusals.

Derived tile products have one [admission path](src/worlddata/tiles/product_read.hpp). A product reads a
version only after `admit_product` has checked its family and lineage, geometry, order and resident bodies.
The order must name each resident once. The check allocates nothing. A catalog or clearance request also requires a
completed catalog selection and its exact binding. A clearance request interprets an absent clearance block as an
empty plan.

| Reason | Gap | Identifiers |
| --- | --- | --- |
| `KHAOZ_TILES_WRONG_FAMILY`, `KHAOZ_TILES_WRONG_LINEAGE` | Another document. | None |
| `KHAOZ_TILES_INCOMPLETE_SCOPE` | A missing geometry block or invalid resident order. | Field name |
| `KHAOZ_TILES_UNCOVERED_FIELD` | A listed resident has no body. | Region and field name |
| `KHAOZ_TILES_CATALOG_UNAVAILABLE`, `KHAOZ_TILES_WRONG_BINDING` | No complete selection, or a different one. | None |

A version never changes, so what a read has proved about it stays true. The version keeps each
[proved fact](src/worlddata/tiles/version_facts.hpp) as one bit that is only ever set. A failed proof sets none and runs
again, so every refusal keeps its reason and its place in the order. Two threads that prove a fact at the same time only
do the work twice. A new publication starts without any bit, even when it shares every block. The geometry, order and
resident checks run once per version. Lineage and catalog binding are checked on each call. The region
[request](#region-requests) and [generation](#generations) checks use the remaining facts. The order check takes one
pass per 65,536 regions without allocating.

| Fact | Holds when | Otherwise |
| --- | --- | --- |
| Complete | The geometry, order and resident checks pass. | `check_complete` returns the first gap, or `WRONG_FAMILY` for a missing or foreign state. |
| Readable | Every region body holds every plane of the world, each layer is absent or has at least 4,096 values, and no object slot is null. | The caller checks the regions that it needs one by one. |
| Compact | The tile size is 0.001 to 1,000 metres, no footprint side is longer than 120 tiles, and half the longest side plus the largest deck radius is at most 62 tiles. | The version is wide, which is a fact of its own. Without a selected catalog neither is known. |
| Consistent | Every region body names its own region and belongs to a resident, the order names no region twice, the unloaded regions are exactly the ones with a source block and no resident, file versions account for each listed source, and the strays block exists exactly when a body holds a stray object. | `first_mismatch` returns the first block key that disagrees, or the key of a missing state block. A complete version has one only when it was drafted by hand. |

Inside the compact bound the ground under an object comes from its own region and the ones around it. A deck radius runs
from the anchor to the farthest corner in tiles and is rounded up to a whole tile. A deck with its extents out of order
does not count, and an infinite one makes the version wide.

The strays block exists while some region body holds a stray object, one whose tile lies in another region. A live edit
can leave one behind. So can the file of a region whose origin wraps, such as (67108864, 0). Both writers trust the
block of the version they start from and touch it only when the answer changes. The format 1 reader fills an unloaded
region, which can add a stray but never take one away. Prepare checks the remaining regions for strays when an edited or removed region held the last known stray. The change is an edit when an edited region gained or
lost its strays, and residency otherwise.

A `product_view` keeps the regions and memberships that its call has already looked up, in a few slots on the stack. It
belongs to one call on one thread, and a kernel hands it on to the ground reads of each object. An archetype key in UTF-8
is hashed and compared as its UTF-16 units without building that text, by the same
[decoder](src/worlddata/tiles/manifest_text.cpp) that spells the keys of the index. Malformed UTF-8 resolves to nothing.

An admitted read can still reach a value that the managed read throws on. That result is a
`khaoz_tiles_product_outcome` and never a refusal. It gives the exception kind, the managed parameter name, the
layer, list or far edge, and the key, plane and index with a presence bit for each. The index is unsigned, so any slot
that a request can name comes back as it was given. The checked accessors make the managed checks in the managed order
and only when a product reaches the value:

| Managed read | Accessor | Failure |
| --- | --- | --- |
| Document plane, before the region lookup | `check_plane` | Argument out of range, `plane` |
| Region plane | `plane_at` | Argument out of range, `p` |
| Ground, overlay or settings element | `layer_value`, or `tile_value` for the whole getter | Index out of range at the row-major tile index |
| Stored height at a resolved corner | `stored_height` | The region plane check, then index out of range at the row-major corner index |
| Object slot | `object_at` | Null reference at the original slot |
| `TileRect.X1`, `TileRect.Z1` | `rect_x1`, `rect_z1` | Invalid operation, with the axis as the field |
| Any other argument check | `fail_argument` | Argument out of range with the named parameter |

An unallocated layer reads as zero, except for heights. `tile_value` and `layer_value` do not accept heights,
because the document has no plain getter for them. `CornerHeightCm` falls back to the west, south and southwest
regions, and lifts plane 0 when the plane has no heights. `stored_height` does neither. Its caller resolves the
owning region and index first. For an unallocated layer it returns no value and records no failure, and the caller
applies the lift.

A short layer fails only past its end and extra elements stay unread. No region holds an empty object slot, so only a
slot past the end of the list fails. Null walk surface and collision box slots are skipped by the products that enumerate them. The first recorded
failure is kept.

Product exports share [tiles_product_io.hpp](src/abi/tiles_product_io.hpp). `clear_product_records` settles every
overlap between inputs, destinations and output records before the first write, for any number of arrays. It then
clears each record that shares no storage. `read_product` admits a world lease and passes it to `deliver_product`,
which evaluates, records a failure or delivers. A refusal skips the evaluation and a failure skips the delivery, so
neither leaves a partial payload. The height and the ray queries share `answer_query` in
[tiles_query_io.hpp](src/abi/tiles_query_io.hpp), which does all of this around one kernel. A read of another document
family admits its own lease, then calls `deliver_product` directly if it can end in an outcome. `khaoz_tiles_read_map`
cannot, so it calls `copy_product` alone. `copy_product` reports every required count and fills all arrays or none.
`read_measured_product` serves lists that can be far longer than what they are made from. It measures the product first,
and builds it only when `size_product` has found room for every array. A flag map read admits its lease with
`acquire_map` in [tiles_map_io.hpp](src/abi/tiles_map_io.hpp). A product that is too large to compute twice is delivered
into a [handle table](src/abi/tiles_handles.hpp) and copied from there.

Managed tile products pass the lease and its read context together. `TileProductOutcome` rebuilds managed exceptions
from the outcome enums.

`khaoz_tiles_read_corner` repeats one of the two managed corner reads. Both search the owner, west, south and then
southwest region, and both take the height from the first resident one. A plane with its own heights returns the stored
value. Any other plane lifts the plane 0 value by the plane number times the plane height, rounded to a whole
centimetre with ties to even. The lift wraps in signed 32-bit arithmetic before it saturates to 16 bits.

| Mode | Managed read | Rules |
| --- | --- | --- |
| Legacy | `CornerHeightCm` | Reads past unloaded regions and wraps to the opposite edge at the signed minimum. Without a resident it returns the lifted zero and no owner. It fills only `legacy`. |
| Strict | `TryReadCornerHeight` | Skips the west or south step at the signed minimum and stops at the first known unloaded region. It fills availability, the inspected keys without repeats, the blocking owner of a miss and `strict`. |

`legacy` and `strict` come from separate calls, because either search can reach a short layer that the other never
reads. `khaoz_tiles_sample_bilinear` answers what `HeightAt` does, from four legacy corners in the order southwest,
southeast, northwest, northeast. It converts each corner to metres once, then interpolates the south edge, the north
edge and between them. An admitted read always finds a height unless a corner fails.

`khaoz_tiles_hold_query_view` admits and retains one version for the raw `khaoz_tiles_query_*` calls. A catalog-bound
read context lets the same view answer walk-surface questions. The caller keeps the view until all readers have
returned. The corner and lattice scalar calls have bounded traversal and borrow their inputs for the duration
of the call, so the managed imports suppress the GC transition for those two calls. A call with a released view is not
detected.

`khaoz_tiles_query_body_height` answers the drawn ground under a point, or the bilinear height where nothing is drawn.
With `with_walk` it answers the highest walk surface there when that is higher. It then needs a view with a catalog and
refuses any other with `KHAOZ_ERROR_INVALID_ARGUMENT`, as the walk queries do. `khaoz_tiles_query_walk_hits` returns every
surface that a ray lands on, nearest first, for a caller that filters them.

`khaoz_tiles_lowest_corner` answers what `TileCollisionBoxes.LowestCornerCm` does, the ground search under a collision
box, for a range with both ends included. The [kernel](src/worlddata/tiles/lowest_corner.hpp) goes through the resident regions in
document order and never through the space between them, so a range over the whole signed domain costs no more than the
regions in it.

- A region is read for its own corners in the range, then for the seam to its east, the one to its north and the corner
  northeast of it, each only where the region beside it is not resident. Those are all the corners that a legacy read takes
  from a region.
- The seams wrap like the managed arithmetic, so the last region column supplies the first column of the domain. A region
  whose own origin wraps supplies nothing, because no corner is looked up under its key.
- `corners_read` counts each corner once, at the region that supplies it. Up to three seams meet in the southwest corner of
  a missing region. Each of them reads it, because the first read in document order decides which failure is reported.
- Every other corner has the base height, zero lifted to the plane. That height is compared once, when the range holds more
  corners than were counted. The number of corners in the range is exact beyond 64 bits.
- An empty range answers 32767 and 0 before the plane is checked. Any other range on a plane outside the document fails,
  even when it reaches no region.

`loaded_corners` has no C export. It holds the bounding corners of all resident regions and turns world extents in double
into a range inside them. An extent past the bounds stops at them, and NaN takes the lower one.

Three exports repeat [TileGroundTriangles](../KhaozEngine.TileWorld/TileGroundTriangles.cs) through one
[native kernel](src/worlddata/tiles/ground_triangles.hpp). `khaoz_tiles_is_drawable` answers `IsDrawable`.
`khaoz_tiles_describe_cell` answers `TryDescribe`. With `include_no_draw` 1 it also describes a tile with an underlay
that is marked `NoDraw`, as a pick sees it. The
order of the reads is part of the contract, because the first one that fails decides the outcome. A tile that stops
early never reaches a short layer behind that point.

| Tile | Reads in order | Fields left at zero |
| --- | --- | --- |
| No underlay | Underlay | All |
| Marked `NoDraw`, without `include_no_draw` | Underlay, settings | All except the underlay and the settings |
| Drawn, without `include_no_draw` | Underlay, settings, the southwest, southeast, northwest and northeast corners, overlay shape, rotation, overlay | None |
| Any underlay, with `include_no_draw` | The same without the settings | Settings |

`drawable` repeats the managed return value. With `include_no_draw` it is set for every tile that has an underlay,
marked `NoDraw` or not. The [cell rules](#ground-cells-and-triangles) say how the authored shape, the split and the
effective cut differ. A cell has at most four triangles, so a buffer of four always suffices. One that is too short
for the cell returns `KHAOZ_ERROR_INSUFFICIENT_CAPACITY` with the required count, a clear cell and no triangle.

`khaoz_tiles_lattice_position` answers `LatticePosition` at the document's tile size. The step to a corner and the
distance from the origin tile both wrap in 32 bits before the conversion to float. A label above 7 reads as the
southwest corner, as in the managed call. A corner is placed as it stands and only a midpoint is averaged, from its
two placed ends, so every tile that shares a corner gets the same bits.

In C++ `describe_ground` also places each triangle, from the southwest corner of the tile's own region or from an
origin the caller names, and leaves `triangle_offset` at zero. It writes no triangle when a read fails and only
`triangle_count` of the four slots otherwise. The public `lattice_position` has no outcome to report, so it throws
`std::out_of_range` when a corner cannot be read and never returns a zero position for it. `locate_lattice_point`
records the same failure as an outcome.

`khaoz_tiles_read_ground_mesh` answers `Build` for one region and plane. Its
[kernel](src/worlddata/tiles/ground_mesh.hpp) visits the 64 by 64 tiles with Z outer and X inner and takes the placed
triangles of each cell from `describe_ground`. Every triangle gets three positions of its own, A, B and C in that
order, so the indices count up from zero and both arrays have the same length. A region needs at most 49,152 elements
in each. Positions are metres from the region's southwest corner. The origin is subtracted before the conversion to
float, so a distant region gets the bits of the same region at the world origin. The origin wraps in 32 bits like the
managed one, so a key outside the tile range reads the region it wraps to.

A region that is missing or draws nothing is a mesh with both counts zero. The first read that fails ends the whole
mesh with an outcome and zero counts. When either array is too short, the call reports both required counts and fills
neither, so two null arrays with zero capacities ask for the sizes.

`khaoz_tiles_sample_ground` answers the height of the drawn triangles at a point and shares its records with
`khaoz_tiles_sample_bilinear`. Its [kernel](src/worlddata/tiles/ground_height.hpp) takes the triangles of the tile under
the point from `describe_ground`, so the height follows the split and the effective cut that the ground is drawn with.
The bilinear height crosses both. They also part ways where there is no ground to stand on:

| Query | `khaoz_tiles_sample_ground` | `khaoz_tiles_sample_bilinear` |
| --- | --- | --- |
| Plane outside the document | A miss | An outcome that names `plane` |
| NaN, infinity or a tile outside the signed 32-bit range | A miss | A height from the tile that the C# conversion gives, which can be NaN |
| Missing region, void tile or `NoDraw` tile | A miss | A height from the corners |
| A layer that ends before the read | An outcome | An outcome when a corner needs the layer |

A miss has `found` 0, a height of zero and no outcome. The first two rows are settled before any layer is read. The
range check applies to the tile coordinate and its upper bound is exclusive, because the largest signed value rounds up
to 2147483648 as a float. The largest float inside is 2147483520.

The point gets three weights in every triangle, from the lattice labels in tile units. The triangle whose least weight
is highest wins and a tie keeps the earlier one. That order is part of the answer, because two triangles can give one
point of their shared edge different bits. Rounding can also carry the sum past the vertices, so the height is clamped
to the lowest and the highest vertex of its triangle.

`khaoz_tiles_raycast_ground` answers `TileRaycast.Pick` without a tile filter. Its
[kernel](src/worlddata/tiles/ground_ray.hpp) walks the tiles under the ray and tests the triangles that
`describe_ground` places in each, from both sides and with `NoDraw` tiles included. Vertices are placed from tile
(0, 0), because a nearer origin gives other bits far away.

| Rule | Value |
| --- | --- |
| Direction | Need not have unit length. A squared length below 1e-12 is a miss. One past the float range leaves no direction, so the ray reads its first tile and finds nothing. |
| Step to the next tile | The axis whose crossing comes first. Two equal crossings step Z. |
| Vertical ray | Below 1e-6 on both axes of the unit direction, divided by the tile size. It tests only its first tile. |
| Axis without crossings | Below 1e-9 in the same units |
| End of the walk | A crossing past the limit, or 100,000 tiles. The limit itself is inside. |
| Triangle | A determinant below 1e-9 is parallel. Each edge has a slack of 1e-5, so a point can lie just outside the tile. |
| Answer | The nearest triangle of the first tile that has one within the limit. A later tile never replaces it. |

Layers are read only for a tile that the ray reaches, so what the walk meets first decides between a miss, a hit and an
outcome. A plane outside the document is an outcome at the first tile. A zero direction and a negative or NaN limit
read no tile and miss on any plane. A NaN or infinite origin or direction is not refused. The walk starts on the tile
that the C# conversion gives and finds nothing.

[vector_math.hpp](src/worlddata/tiles/vector_math.hpp) repeats the .NET 10 `Vector3` dot product, cross product, length
and normalization with the same rounding steps. No product is fused with a sum, on any processor. The dot product adds
x and y, then z and a zero, and the zero decides the sign of a hit at distance zero.

`khaoz_tiles_pick` answers what a view or a camera points at, on a held view with a catalog. `kind` asks for the
surface, the objects or both. The caller lends the scene for one call, and no kernel keeps any of it:

| Input | Content | Counts for |
| --- | --- | --- |
| Regions | The Gameplay regions of one plane, sorted by signed x, then z, and whether each one draws its ground | The surface |
| Water | The prepared rectangles that the view draws | The surface |
| Cut | The RGBA8 field of the interior cut and its float uniforms | Both |
| Cut archetypes | The ids that the cut applies to. An object box carries that answer in its own `cut` | The surface |

The [surface](src/worlddata/tiles/pick_surface.hpp) is the nearest of three, at a distance in metres with the limit inside:

- **Ground:** the ground ray over the listed regions that draw their ground, without `NoDraw` tiles.
- **Water:** the nearest rectangle, and of two at one distance the one with the lower tile x, then z. A level ray never
  hits water. Water wins over ground only when it is strictly nearer.
- **Walk surface:** the nearest one of an object in a listed region whose point is not cut away. It wins a tie with both.

[Objects](src/worlddata/tiles/pick_objects.hpp) take two calls, because only the caller knows the box of a model.
`khaoz_tiles_pick_object_candidates` names the objects of the plane under the ray and up to 8 tiles beside it, in region
and slot order, and numbers their archetypes as it meets them. The caller supplies one local box for each archetype, at
its number, and hands the boxes and the candidates to `khaoz_tiles_pick` with the same view and ray. A candidate whose
slot holds another object is skipped, and one whose number has no box refuses the call.

- Equal keys of one region share one text, so a search looks an archetype up once for each region.
- The ray turns once for each archetype and quarter turn, not once for each object.

- Distances are in units of the length of the direction. A box entered at the limit or past it is a miss.
- Hits come nearest first, and at one distance the lower object id comes first.
- A cut box reports its first visible point, and none when all of it is cut away.
- `starts_inside` says that the ray begins in the box, which the camera probe leaves out.
- Which regions are Gameplay is not asked here. `TileWorldView` asks it for each hit after the call.

A collision [flag map](src/worlddata/tiles/collision_map.hpp) is a registered document of its own, with its own
lineage and no catalog binding. It stores one block of u16 flags per region, by plane, then Z, then X, with 4096
tiles in a plane, and one block with the plane count and the key order. That order is the enumeration order of the
managed dictionary, which gives a new key the slot of the last removed one. The keys alone cannot give it, so the
writer sends it and nothing sorts it.

`apply_map_patch` takes the document and its registered lineage. The first patch has a zero lineage and
generation, and each later one names the publication it replaces. A denied patch returns `KHAOZ_OK` with one of
these reasons, checked in this order:

| Reason | Cause |
| --- | --- |
| `KHAOZ_TILES_WRONG_FAMILY` | The document holds a publication that is not a flag map, a tile world for example |
| `KHAOZ_TILES_WRONG_LINEAGE` | The patch, the published map and the writer do not share one lineage |
| `KHAOZ_TILES_STALE_BASE` | The generation is not the published one |

A patch returns `KHAOZ_ERROR_INVALID_ARGUMENT` when its plane count is below one or differs from the published map,
when a region appears twice or has other than 4096 flags per plane, or when the final order and the stored regions
do not match one to one. Every check runs before the first draft, and a failure while drafting discards the drafts,
so the publication stays as it was. Unchanged regions keep their blocks. A patch that changes nothing keeps the
generation, and removing a region that the map does not hold changes nothing.

`admit_map` checks the family, the lineage and then the zero binding before any map block is read. A world lease
fails the family check even with its own lineage, and a map lease fails the same check in both world admissions. A
tile in a region without storage or on a plane outside the map reads as `Blocked`. No call converts a document from
one family to the other. Preparing a tile world on a map is refused with `KHAOZ_TILES_WRONG_FAMILY`, and a manifest load
into one with `KHAOZ_TILES_STALE_BASE`, as on a published tile world.

`khaoz_tiles_patch_collision_map` runs that patch for the live document token of the writer. Its rows upsert a
region with every flag or remove one without any. An unknown action, a nonzero reserved value or a bad span returns
`KHAOZ_ERROR_INVALID_ARGUMENT` before admission. The lineage and generation that it returns name a publication for
later patches and reads. They open nothing, so a lineage or a lease token in place of the writer's token returns
`KHAOZ_ERROR_WRONG_KIND`.

`khaoz_tiles_read_map` copies the map of one lease: the keys in map order, then the flags by key, plane, Z and X.
Its context holds the map's lineage and binding zero. Sizing and filling pass the same `admit_map`. `copy_sizes`
then works out both counts from the region and plane counts alone, so a short key or flag array returns both required
counts without collecting a flag and writes neither array. A map with a count past 32 bits returns
`KHAOZ_ERROR_UNSUPPORTED` with every count clear. The counts carry the plane count, because an empty map has no flags
to derive it from. No managed read can fail here, so the call has no outcome record. Only comparison tests use the two
exports, in [TileMapParityTests](../KhaozEngine.WorldData.Tests/Tiles/TileMapParityTests.cs) and through the copies of
[TileMapReads](../KhaozEngine.WorldData.Tests/Tiles/TileMapReads.cs). A live collision map has
[storage of its own](../KhaozEngine.TileWorld/README.md#collision-map-storage).

`khaoz_tiles_can_stand` and `khaoz_tiles_can_step` answer as `TileCollision.CanStand` and `CanStep` on one flag map
lease. A body covers size by size tiles, with its lowest x and z on the given tile. Tile offsets wrap in signed
32-bit arithmetic, and a tile without storage is blocked, so a step out of the map is an answer of 0.

- A body can stand when none of its tiles is blocked and no wall lies between two of them. A wall counts from
  either of its two tiles. The outer edges do not count.
- A straight step needs no wall on the edge that it crosses, again from either tile, and an open target.
- A diagonal step needs an open target, no corner bit on the origin or on the target for the corner between them,
  and all four straight steps around that corner.
- A larger body needs the step for each of its tiles, and it has to be able to stand where it arrives. The step
  alone does not see a wall along the direction of travel that ends up inside the body.
- The blocked flag of the tile that the step leaves does not refuse the step.

An admitted call with a size below 1 ends in an argument outcome for `agentSize`, and one with a direction above
`KHAOZ_TILES_DIRECTION_NORTHEAST` in one for `d`. The size is checked first, and both come before the flags are
read. The rules in [movement.hpp](src/worlddata/tiles/movement.hpp) take a `collision_map_view`, return a plain
bool, allocate nothing and expect the caller to settle those two checks, so a native search can ask them for every
step. Only comparison tests call the two exports.

`khaoz_tiles_map_bake` puts the same flags directly into blocks for a live map. It returns independent shares in world
order that the caller releases with `khaoz_tiles_block_release`. An optional mask replaces the ground rule with one
bit per tile, in world, plane and row order. The object pass follows ground with or without a mask. The flags of one
block have to fit 32 bits, not those of all blocks together. A world without regions bakes with any positive plane count.

`khaoz_tiles_map_rebake` builds a delta from dirty rectangles, by region and plane. It resets ground under the joined
masks and applies nearby objects. World and map membership changes, coordinate refusals and malformed region data
use the original order of the rectangles. The delta owns the changed flags, unpublished region blocks and table
nodes for the exchange. The caller adopts the returned shares before publication.

The first `khaoz_tiles_map_exchange_bake` publishes the edit under the map's writer lock. The second restores it
using the same delta, with no allocation on either exchange. Restoring nested edits in reverse order returns each
map revision to its predecessor. The caller allows one writer and makes no direct flag writes between staging and
publication. A release drops the token in any state and leaves the map as it stands.

`khaoz_tiles_bake_collision` repeats the frozen managed `TileCollisionBaker.Bake` with its default ground rule. It
needs the exact catalog of the context. The [kernel](src/worlddata/tiles/collision_bake.hpp) adds and bakes every
resident region in captured order and only then applies the objects by region and slot. That order decides which failure
is reported when a world holds more than one.

| Reached value | Outcome |
| --- | --- |
| A plane count below 1, before anything else | Argument out of range, `planeCount` |
| A region in the last signed row or column, when its ground is baked | Invalid operation with the region and the axis, Z first |
| A plane the region lacks, a short underlay or short settings under an underlay | The outcome of the [checked accessor](#world-data-domain) |
| A footprint whose far edge leaves the signed range | Invalid operation with the region that lists the object and the axis |

- A tile is blocked when it has no underlay or when its settings carry `Blocked`. The settings of a tile without
  underlay stay unread, and `NoDraw` alone leaves the tile open.
- A solid blocks its turned footprint and a diagonal blocks its anchor. A wall and a wall corner set the bits on their
  own tile and the mirrored bits on the tiles behind them. That one step wraps in 32 bits.
- A solid writes only the stored tiles of its footprint, and it never goes over the empty space between them. So a size
  far beyond the world costs no more than the world does.
- An object is skipped before its plane is looked at when its archetype is missing, and after that when the document does
  not have its plane. Other collision kinds block nothing.
- A flag outside the resident regions is dropped. No footprint and no mirrored bit adds a region.
- The origin of a region key past the tile range wraps, as in the managed bake. Its ground then goes to the region that
  owns those tiles, and its own flags stay clear.

The result is the first product with a handle of its own. It holds copies only, so it outlives the lease, the document
and later edits. `khaoz_tiles_read_collision` copies the regions in map order with their range in the flat flags, the
flags, and the operations that lead from an empty map to that order. A full bake only adds regions. A refusal, an
outcome or an error leaves the handle zero. `khaoz_tiles_release_collision` retires it once. A read that has already
found the result finishes, and every later one gets `KHAOZ_ERROR_STALE_HANDLE`. A world whose flags would need more than
32 bits to count returns `KHAOZ_ERROR_UNSUPPORTED` before the bake allocates anything.

A full request leaves the prior map, its context, the dirty rectangle, the plane and the reserved bytes zero. One with
`KHAOZ_TILES_COLLISION_INCREMENTAL` repeats the frozen managed `TileCollisionBaker.Rebake` on a copy of a flag map, which
the request names by its lease and its own context. The request record is checked first. The world is admitted next and the map last, and
both publications are held until the call ends. The [kernel](src/worlddata/tiles/collision_rebake.hpp) keeps the managed
order:

1. An empty rectangle returns the map as it is, before the rectangle or the plane is checked.
2. The rectangle grows by one tile on each side. Every stored region that it touches and the world does not hold is
   removed. Then every resident region that it touches and the map does not hold is added, with its ground on every
   plane. Both passes go by Z, then X.
3. The plane is checked. The tiles of the grown rectangle lose their flags on that plane and get their ground again, row
   by row.
4. The grown rectangle grows again by the largest side in the whole catalog, and by two tiles at least. In each region
   that it now touches, an object on the plane is applied when its footprint, grown by one tile, touches a cleared tile.
   It is applied whole, so it can also set bits outside the cleared tiles.

Every other flag stays, custom bits included. The outcomes of a full bake apply to the regions, the ground and the
objects that a rebake reads. It adds these:

| Reached value | Outcome |
| --- | --- |
| The dirty or the grown rectangle, when growing it leaves the signed range | Argument out of range, `n`, with the growth as the index |
| A plane outside the map | Argument out of range, `plane`, with the plane |
| A footprint, when growing it leaves the signed range | Argument out of range, `n`, with the region and the slot |

The result lists every region that the map holds afterwards. Its operations are the removals and additions alone, and a
region that is only cleared has none. An added region takes the slot that the same rebake freed last, then the end, as
in the managed dictionary. A live map can also have a slot that an earlier removal freed. Its published order does not
show that slot, so only the operations, replayed on the live map, give the order there.

The prior map never changes. A map with another plane count than the world returns `KHAOZ_ERROR_UNSUPPORTED` unless the
rectangle is empty. So does a result whose flags would need more than 32 bits to count. Both are refused before a flag is
copied. Only comparison tests call these three exports. The product
[bakes in place](../KhaozEngine.TileWorld/README.md#collision-bakes) with `khaoz_tiles_map_bake` and `khaoz_tiles_map_rebake`.

`find_path` in [pathfinder.hpp](src/worlddata/tiles/pathfinder.hpp) answers as `TilePathfinder.FindPath` for a single
goal and `FindPathToAny` for an ordered list. It floods a square window around the start breadth first, tries the
neighbours in `khaoz_tiles_direction` order and asks `can_step` for every move. The planes on the start and the goals
are ignored.

- A single search stops when it discovers the goal, in the middle of a level. An unreached goal gives a partial walk to
  the reached tile with the least squared distance to it, then the shortest walk, then the lowest Z and X. The start
  counts as reached. The squared distance keeps all 65 bits.
- An ordered search decides between levels, and once before the first expansion. The shortest walk wins, then the
  lowest index. It gives no partial walk.
- The radius is checked first, then the window edges, then the size. The size only matters to a search that tests a
  move. A start on its goal, an empty list and a list that holds the start accept any size.

The caller lends a `path_workspace` of four separate arrays. The distances, the parent directions and the queue need
one element per window cell, and an ordered list needs one goal cell per goal. A start on its single goal and an empty
list need no element. `path_requirements` receives all four counts, both when the search runs and when the scratch is
too short. A failed argument is an outcome and clears them. A list with more goals than a signed 32-bit index can name
returns `KHAOZ_ERROR_INVALID_ARGUMENT`. None of these refusals changes the arrays or the active search, so an earlier
result can still be read.

Each completed search has an id that the process issues once, and the workspace keeps its own copy of the window, the
endpoint and the length under that id. A search that finds no id left returns `KHAOZ_ERROR_UNSUPPORTED` and leaves the
workspace as it was. `read_path` checks a result against that copy and writes no step before every check has passed:

| Gap, in this order | Status |
| --- | --- |
| The id is zero or not the active one | `KHAOZ_ERROR_STALE_HANDLE` |
| The result differs from the active record, the record describes no valid window or the arrays no longer cover it | `KHAOZ_ERROR_INVALID_ARGUMENT` |
| The output is shorter than the walk | `KHAOZ_ERROR_INSUFFICIENT_CAPACITY` |
| A parent is no direction or lies outside the window, a distance does not fall by one, or the walk misses the start | `KHAOZ_ERROR_INVALID_ARGUMENT` |

The kernel expects arrays, goals and records that share no storage, and one caller at a time for the workspace.

`khaoz_tiles_find_path` runs the search on one flag map lease, and `khaoz_tiles_read_path` copies its walk. Both take a
`khaoz_tiles_path_workspace`, which names the four arrays and their capacities and holds the active record and the
counts in use. The caller owns all of it, so there is no handle and nothing to release. The search id alone ties a
result to a workspace. Active and used are zero before the first search, each completed search writes them, and reading
the walk needs them and the arrays as that search left them. It needs no lease.

- Before the first write, each call compares every span with every other one, the goal list and the four arrays
  included. Only its input records and the goal list can share storage with each other. An overlap returns
  `KHAOZ_ERROR_INVALID_ARGUMENT`, leaves the shared bytes alone and clears the other output records. A request or a
  workspace of another size names no arrays, so what it may point at is not compared.
- A search then checks the context and its lease, the two descriptors and last the rules above. The radius and the window
  come before it reads or copies a goal. A search that opens no window still needs an admitted context.
- A single search has a goal and no list, and an ordered one has a list and a zero goal. Anything else, an unknown mode
  or a nonzero reserved byte returns `KHAOZ_ERROR_INVALID_ARGUMENT`. The reserved word in the active record of the
  workspace counts too, for a search as for a read.
- An outcome, a refusal and short scratch leave the workspace and its arrays as they were, so the last walk can still be
  read.
- `khaoz_tiles_read_path` checks the chain before it looks at the capacity of the output, so a required count always
  belongs to a walk that can be read. A short output stays as it is.

Comparison tests exercise these snapshot exports directly and through the internal
[path adapter](../KhaozEngine.TileWorld/README.md#path-search-comparison). Public searches use the live map below.

`khaoz_tiles_map_create` owns a live collision map. Each region retains one block of 16-bit flags, with every
4096-cell plane stored consecutively. `khaoz_tiles_map_set_regions` changes the region table as a batch. A block
holder can read its flags after a region is removed or the map is released. A search holds the table and its block
owners once, while the writer can still update individual flags atomically. Release the map only after every
call with its view has returned, because a call checks its rows before it takes its hold.

`khaoz_tiles_map_can_move` answers a span of stand and step questions under one hold. The whole span must be valid
before it writes an answer. `khaoz_tiles_find_paths` runs a span of searches, with per-search argument outcomes
and one step array in walk order. The caller keeps the scratch arrays separate and can reuse them across batches.
The first `clean_cells` distances are -1, and a search restores them after reading out its walk. When scratch
is too short, the batch reports its largest cell and goal requirements. When scratch fits, it also reports the
total step count. A capacity failure clears the answers and the caller can retry with the same scratch.

`TileCollision.CanStand` and `CanStep`, `TilePathfinder` and the reach classes are calls into these exports on the live
map. `khaoz_tiles_find_reach` answers the three reach questions of `TileReach` and `TileInteractionReach`
([reach.hpp](src/worlddata/tiles/reach.hpp)). `ANCHORS` lists the tiles to act on a footprint from, in the order that
breaks ties. `CONTAINS` asks about one tile, reads only the tiles that decide it and builds no list. `NEAREST` walks to
the first of the shortest walks among the anchors, in the same call.

- The arguments are refused before the target is looked at. A tile on another plane, an empty footprint and, for
  `NEAREST`, a footprint farther than radius plus agent size answer no without reading the map. A client can name a
  target that it has never seen, so that refusal has to stay cheap.
- A footprint whose far edge does not fit 32 bits sets `far_edge`, and only when the question gets as far as its tiles.
- With policy zero an anchor past the range of an int is left out, and a larger body is not asked whether it can stand.
  With a policy bit the offsets wrap and a larger body has to stand.
- `ANCHORS` and `NEAREST` write the anchors into the caller's buffer, and `NEAREST` searches it as its goal list. A
  short buffer reports all needs, which count anchors as goals, and the caller asks again.

`khaoz_tiles_place_object` gives the pose of one object, as `TileObjectPlacement` does. `khaoz_tiles_yaw_radians` gives
only the yaw and reads no document. The [kernel](src/worlddata/tiles/placement.hpp) has two sources of values:

| Mode | Values | Needs |
| --- | --- | --- |
| Supplied | Tile, plane, sizes, turns and offset from the request. No archetype is looked up, so a listed one under the same key changes nothing. | The world |
| Attached | The object in one slot of a resident region, and the archetype that its key resolves to | The world and its catalog |

| Value | Rule |
| --- | --- |
| Turned footprint | An odd number of quarter turns, negative ones included, swaps the two sizes. |
| Yaw | `-(turns * 90 + offset) * (pi / 180)`, float at every step |
| Planar basis | Exact axes for a whole number of quarter turns below 1e15, otherwise the cosine and sine of the yaw. The turns are counted in double. |
| Anchor | The middle of the turned footprint, at the bilinear ground height of the object's plane |
| Local anchor | The same middle from the origin of the request. The tiles are subtracted as 64-bit integers before the conversion to float. |
| Matrix | The rotation about Y by the unsnapped yaw, then the anchor as translation, for row vectors |
| Orientation | The identity when the planar basis is a quarter turn, otherwise the rotation about Y by the yaw |

- The yaw and the planar basis disagree on purpose. Past 2^24 turns the yaw has lost bits that the quarter count still
  has. An offset too small to change the yaw still makes the count uneven, and then the basis is not snapped.
- The matrix never snaps. One quarter turn has a cosine of `b33bbd2e` where the planar basis has zero.
- The orientation belongs to a box whose sizes already turned, so its quarter turns are the identity. A half turn is
  one of them. The test is on the basis and not on the count, so an offset that rounds to an exact axis also passes.
- The unused components of a turned orientation are zeros with the sign of its sine.
- The matrix adds its products in the order of the .NET 10 `Matrix4x4` product. A negative zero in the rotation can come
  out positive, and an infinite or NaN component of the anchor makes the rest of its column NaN.

An attached object without a resolved archetype is a miss. The row has `resolved` 0 and names the region and the slot. It
has `has_object` 1 and the id, tile and turns of the object if there is one, and it stays blank after that when the region
is not resident. A slot past the end of the list and a height that cannot be read are outcomes with a clear row.

`khaoz_tiles_place_box` places one collision box, as `TileCollisionBoxes.TryPlace` does. `khaoz_tiles_read_placed_boxes`
lists the boxes of the objects that one region holds on one plane, by object slot and then box slot. The physics builder
sorts the objects first. One [kernel](src/worlddata/tiles/collision_boxes.hpp) serves both.

| Value | Rule |
| --- | --- |
| Centre | The middle of the bounds, turned by the planar basis of the object and added to its anchor in world metres |
| Turn | The turns of the object, the offset of its archetype and the yaw of the box, added in this order. A cardinal turn is reported as 0. |
| Half extents | Half of the bounds. They swap when the whole turn takes x onto z. |
| Top and bottom | `max_y` and `min_y` over the ground height at the anchor |
| Lowered bottom | A box with `min_y` at or below zero, a negative zero included, reaches down to the lowest corner under its turned plan when that is lower. The corners stay inside those of the resident regions. |
| Orientation | The identity for a whole turn that is cardinal, otherwise the rotation about Y |

- The turn is added twice. The double sum decides whether it is a whole number of quarters. The float sum is the one that is
  reported and that the sine and cosine take. A box yaw of 0.000001 degrees on a half turn is no quarter turn in double and
  180 degrees in float, so it is reported as 180 with the orientation of a half turn.
- Bounds that are not in order, a NaN and a yaw that is not finite place nothing before the document is read, even on a
  plane that it lacks. An infinite bound is in order. It places nothing in the end, but only after the reads, so a height
  that cannot be read is an outcome for it.
- Everything up to the final values is in double, so bounds whose float sum overflows still give their middle. A box places
  nothing when a half extent or the height rounds to zero, or when a turned corner reaches the largest float, because the
  declared physics bounds widen by one float.
- The corners turn through the two products of the .NET 10 `Vector3.Transform`. The first of them can overflow for a corner
  that would fit, and then the box places nothing.
- The list holds solid and diagonal archetypes that are no roof. A single box is placed whatever the kind and the roof are,
  as the live call does. The caller supplies all of its values, or names a region, an object slot and a box slot.
- Slots count every entry of both lists. A null box and one that places nothing have no row, and the slots after them do
  not close up. `khaoz_tiles_place_box` gives a clear record with `found` 0 for them, and for a region that is not resident
  or an archetype that does not resolve.
- A height that cannot be read, and an object or box slot past the end of its list are outcomes. A list with an outcome
  has no rows. On a plane outside the document it fails only at a box that reads a height there.

The box is in legacy world metres and does not follow an origin.

`khaoz_tiles_read_physics_rows` lists what the physics builder makes for the objects of one region and plane, its authored
collision boxes in one array and its walk decks in another. Both ascend by the Z, X and id of the object, and by its slot
when all three are equal. The caller picks the order of regions. The builder adds the boxes of every region before the
first deck, so a caller joins the arrays of several regions one kind at a time.

| Value | Rule for a deck |
| --- | --- |
| Centre | The middle of the bounds in double, rounded to float, then turned by the planar basis of the object and added to its anchor in float |
| Overflowing centre | The same sum in double from the unrounded middle, for each of x and z on its own |
| Top | The ground height at the anchor plus the surface height, summed in double and rounded to float |
| Bottom and centre height | That rounded top less the thickness, and less half of it |
| Half extents | Half of the bounds and half of the thickness. The two along the ground swap when the turn takes x onto z. |
| Orientation | The identity when the turn is cardinal, otherwise the rotation about Y |

- A box row is a box of `khaoz_tiles_read_placed_boxes` without its bottom, top and turn. A deck has to pass the same
  final check as a box.
- A solid or diagonal archetype that lists no box gets a fallback collider from the builder, over its footprint or its
  anchor tile. It has no box row, so a missing collision height goes unnoticed here. Its decks have their rows. A roof
  has neither boxes nor decks.
- The bounds of a deck need a min below the max. Walk rows accept equal ones.
- A thickness that is not finite and positive gives no deck and is no error. `TileColliderOptions` refuses it.
- Decks read the ground under an object before they look at its surface slots, so an object with only null slots can
  fail, while walk rows read a height for a valid slot alone. A roof, an archetype that does not resolve and one without
  a slot read nothing.
- All boxes are placed before the first deck, so an outcome can belong to a box of a later object. An outcome leaves
  both arrays empty.

`khaoz_tiles_read_colliders` reads the complete plane-zero list in collider-kind order, then by region Z and X,
anchor Z and X, and object id. The source slot breaks ties among objects. Walls, blocked tiles and fallback solid
and diagonal boxes have rows alongside authored boxes and walk decks. Each row carries its absolute pose and
widened bounds. Ground mesh positions are region-local, with three positions per triangle and each triangle wound
for the physics front face. The complete-list digest includes these vertices, indices and poses in the existing
collider hash format.

`khaoz_tiles_read_ground_snapshot` reads drawable plane-zero tiles with their tile-local triangles, widened ground
heights and the `drawn-ground-v1` fingerprint. It can also return the `tile-content-v1` digest. Both reads take
a held version and copy into caller-owned arrays. A short buffer reports the required counts before writing any
array. The arrays can be used after the caller releases the version.

Both public forms of `TileWorldColliders.Build` use these reads. Their transfer buffers are scoped native memory.
The managed list seeds weak vertex and index arrays from the mesh output and keeps the captured plane-zero
ground available for rebuilding those arrays. Bounds, collider hashes and movement fingerprints come from the
native answers. `AddTo` still registers each static in list order.

`khaoz_tiles_read_walk_rows` lists the walk surfaces of one region and plane. Each row holds what `TileWalkSurfaces` places
one surface by. The [rows and frames](#walk-rows-and-frames) are those of the internal Walk channel, with the archetype
keys in a second array of literal UTF-16LE bytes. Each key is in it once. A short array reports both required counts and
leaves both arrays as they are.

- A row belongs to the region that lists its object, however far the surface reaches and wherever the anchor tile lies.
- Null slots and extents out of order keep their row and their ordinal with `valid` 0. An extent of zero width is in order,
  and a NaN one is not.
- A missing extent is half of the footprint before the turn. A turn never swaps the extents.
- Only an object with a valid slot reads the ground, once. A height that cannot be read is an outcome without rows.
- A plane outside the document, a region that is not resident and a catalog without a surface give no rows and no outcome.
  No object is read for them.

`walk_reach` in the [kernel](src/worlddata/tiles/walk_rows.hpp) is the search window of `TileWalkSurfaces` in tiles: the
farthest extent corner in the catalog, rounded up, plus the longest footprint side and one, at most 4096. It is -1
without a surface. It counts archetypes that are not placed, extents out of order and the side of an archetype whose
slots are all null. A NaN corner does not count. A renderer has to bound its own reach, because this one covers points
and not whole draw volumes. The reach has no C export.

`khaoz_tiles_read_placed_boxes`, `khaoz_tiles_read_physics_rows` and `khaoz_tiles_read_walk_rows` count in 64 bits before
they build a row, because a region can list one archetype with many slots many times. The count goes over the same objects
and slots by the same rules, so it also ends in the outcome that the rows would end in. Short storage gets every required
count and costs no row. A count past 2^32 - 1 ends the call with `KHAOZ_ERROR_UNSUPPORTED` and clear counts. Only a call
with room for everything goes over the slots a second time.

`khaoz_tiles_sample_walk_surface` answers `TileWalkSurfaces.TryHeightAt`, and `khaoz_tiles_raycast_walk_surface` answers
`Raycast` without its two filters. The filters stay managed, because the ABI has no callbacks. Both take the records of the
ground queries. Their [kernel](src/worlddata/tiles/walk_queries.hpp) places a surface as its walk row does, with inclusive
edges, but builds no rows.

| Rule | Height | Ray |
| --- | --- | --- |
| Answer | The highest surface over the point | The nearest landing from above, at the limit or before it |
| Regions, in this order | Those within reach of the point, by Z, then X | Those whose box, grown by the reach, meets the ray before its limit, in document order |
| Objects | An anchor tile within reach on both axes | An anchor tile whose southwest corner is within reach of the shadow of the ray on the ground |
| Ground under an object | Read once a surface covers the point | Read for every such object with a surface slot, null slots included |
| Always a miss | A plane outside the document, a NaN position, and one 2^28 tiles from the origin or farther | A plane outside the document, a negative or NaN limit, an origin that is not finite, a squared direction length below 1e-12 or past the float range, and a level or rising ray |

- The reach is `walk_reach`. Neither query finds the part of a surface beyond its cap of 4096 tiles, a surface that a
  negative footprint moves farther than the reach from its tile, or an object listed by a region that lies far from it.
- A height that cannot be read where the table says that one is read is an outcome. The first failure ends the query, and the two queries visit regions in
  different orders, so they can fail differently at the same place.
- The first of equal answers stays. The height shows that only through NaN, because a first NaN top is kept and a later one
  is not. A ray never lands on a NaN top, and a hit does not name its object.
- The limit can be infinite. The tile of a hit is the floor of its point, so it can lie beside the footprint.
- The edges of a region wrap in 32 bits in the ray test. A vertical ray over the last column of the tile range finds
  nothing, while an oblique one does.

`khaoz_tiles_water_mask_rectangles` cuts a mask into disjoint rectangles, as `TileWaterBodies` cuts the water tiles of one
region and plane. It takes the mask itself, so it needs no document and no lease. The managed mask is indexed `[x, z]`, and
this one has cell x, z at byte `z * width + x`.

| Mode | Answer | Order |
| --- | --- | --- |
| `KHAOZ_TILES_MASK_RECTANGLES` | `Rectangles`, without bodies | The order in which a scan by z, then x opens the rectangles |
| `KHAOZ_TILES_MASK_COMPONENTS` | `Components`, with a body for each | The bodies by the first cell that the scan meets, and the rectangles of a body in the order they open |

- A run of covered cells extends the rectangle that ends in the row before it when both have the same x and width. Any other
  run opens a rectangle, so a bare row in between ends every one.
- Cells belong to one body through their four sides. Cells that meet only at a corner do not.
- Both modes give the same rectangles. Equal runs in neighbouring rows touch, so a rectangle never spans two bodies, and
  component mode only groups them.
- Rectangles are in mask cells. A mask has no heights, so `has_surface` is 0 on every body.
- Either axis can be zero, and the answer is then empty. A negative axis, a count that is not width times height, a cell
  above 1 and an unknown mode are `KHAOZ_ERROR_INVALID_ARGUMENT`.

The [kernel](src/worlddata/tiles/water_mask.hpp) passes over the mask at most three times, however many bodies it has, and
allocates one block beside its two results.

`khaoz_tiles_is_water` answers `TileWaterBodies.IsWater`, and `khaoz_tiles_read_water` answers `Collect` for one region and
plane. Both need the catalog, because the kind of a material decides.

- A tile is water when it draws and its underlay is the key of a `Water` material. The id inside the material plays no part,
  a key without a material is no water, and neither is a tile with only a water overlay.
- The bodies are those of component mode over the 64 by 64 tiles of the region, in world tiles. Water that crosses the edge
  of a region gives a body on either side, and each has its own height.
- The surface lies 2 cm under the highest corner that the rectangles of the body touch, far edges included. The corner in
  metres and the drop round one after the other. `has_surface` is 1 on every body, so a height of 0 is a real one.
- A corner on a far edge belongs to the neighbour behind it. While that one is not resident, the corner comes from the west,
  south or southwest, as in every legacy corner read. So the answer depends on the regions to the east, north and northeast,
  resident or not, and on the northwest one while the north one is not resident. A lease keeps its answer when a neighbour
  loads or unloads.
- All tiles are read by z, then x, before the first corner. Corners are read body by body and rectangle by rectangle, by z,
  then x. The first failure in that order is the outcome, and it leaves no body at all. A region without water reads no corner.

`validate_mesh` and `sample_mesh` in [tiles_mesh.hpp](src/worlddata/include/khaoz/worlddata/tiles_mesh.hpp) repeat
`ClearanceMesh` and `ClearanceSamples` for the clearance check and for a reader of
[interiors](#from-the-rows-to-an-interior-cut). They have no C export. A mesh is refused for the first of
these reasons:

| Checked, in this order | Fault | Element |
| --- | --- | --- |
| The number of indices is no multiple of three | `partial_triangle` | None |
| There are no indices | `no_triangles` | None |
| A position is infinite or NaN, whether a triangle uses it or not | `position_not_finite` | The first such position |
| An index is negative or names no position | `index_out_of_range` | The first such index |

An accepted mesh owns its copy of both lists, so the caller can change or release the input. Its bounds cover every
position and order negative zero below positive zero, as `Vector3.Min` and `Vector3.Max` do.

Sampling goes through the triangles in authored order. The longest edge of a triangle runs from its start to its end, and
AB wins a tie, then BC. The points come in this order:

1. Rows parallel to the longest edge, each with both ends. The first row is that edge, and the last one stops short of
   the apex.
2. The apex.
3. The points between the start and the apex, then between the end and the apex.

A triangle whose edges all measure zero has one point, its first corner. That includes edges so short that their squares
underflow. Lengths, weights and points round to float at every step. The number of steps is the length divided by the
pitch in double, rounded up, and at least one. A float quotient would lose a step where the double one is just above a
whole number.

The pitch has to be finite and at least 0.01. `for_each_sample` visits the points without storing them, so the solid can
share it. `count_samples` counts them first by walking the rows alone. `sample_mesh` refuses more than 2147483591 points,
the length of the longest .NET array, before it stores any. The managed sampler has no such check. It would walk about two
billion points for an edge whose length overflows, and then run out of memory. The managed solid visits the
points without storing them, so past this number it only takes longer.

`build_solid` in [clearance_solid.hpp](src/worlddata/tiles/clearance_solid.hpp) repeats `ClearanceSolid`. It divides the
planar bounds of a mesh into square cells and fills each cell that holds a sample, from the lowest corner of the mesh up
to its highest sample. These samples are at most half a cell apart, while the ones of `sample_mesh` for the same check are
at most a whole cell apart. `lay_out_solid` makes every check first and allocates nothing:

| Checked, in this order | Fault | Requested cells |
| --- | --- | --- |
| The cell size is outside 0.02 to 1, or NaN | `cell_size` | Zero |
| The grid has more than 4194304 cells | `too_many_cells` | The count, at most the largest i64 |
| Half the cell size gives more than 2147483591 samples | `too_many_samples` | The count |

The last check is a deliberate difference from the managed solid, which has no such limit. The cell budget is planar, so
a tall mesh can pass it and still have billions of samples, and the managed solid visits them all before it answers. A
comparison with the managed solid has to leave such a mesh out.

An axis has as many cells as its extent divided by the cell size in double, less 0.0001 and rounded up, and at least one.
A coordinate up to 0.0001 cells below an edge belongs to the cell above it. A sample outside the grid moves into the
nearest cell of the edge, but `depth_at` finds nothing more than 0.0001 cells outside.

`depth_at` returns the least of the distance down to the base, up to the top of the cell and sideways to the nearest empty
cell. The last one counts cells, one for a straight step and the square root of two for a diagonal one, less half a cell.
Everything outside the grid is empty. The base is inside with a depth of zero, and the top is outside. A height of NaN
over a filled cell gives NaN.

`prepare_clearance_geometry` validates one mesh and prepares the samples, the solid or both. Each product has its own
outcome, so a refused solid leaves the samples usable, and a cell size can suit one product alone. A caller that needs no
samples after a refused solid asks `build_solid` first and `sample_mesh` afterwards, on the same mesh.

`clearance_world_bounds` and `clearance_depth` in [clearance_probe.hpp](src/worlddata/tiles/clearance_probe.hpp) repeat
`ClearanceProbe` for placed pieces. The bounds cover the eight corners of the mesh bounds in the world. They order
negative zero below positive zero, and a NaN corner makes its axis NaN. `clearance_depth` moves each sample to the world,
rounds it to float there and then moves it into the frame of the obstacle, because one combined matrix gives other bits
far from the origin. It returns one of three outcomes:

| Outcome | Meaning |
| --- | --- |
| `clear` | No depth is greater than the tolerance. An equal depth is clear, and a NaN tolerance finds nothing. A negative one finds even a depth of zero. |
| `penetration` | The deepest sample with its depth and its world point. The first of equal depths wins. |
| `singular_obstacle` | The determinant of the obstacle matrix is zero, which C# reports as an `ArgumentException` for `obstacleToWorld`. The inverse comes first, so this holds without samples as well. A NaN determinant is no failure and leaves every depth at zero. |

.NET takes the SSE form of `Matrix4x4.Invert` where it has SSE, and a plain cofactor form elsewhere. It adds a product in
one fused step where the processor has one, in `Vector3.Transform` and in the SSE form. So a turned obstacle far from the
origin can have another inverse on arm64 than on x64, by up to 0.00024 metres at 2,000 metres, and an almost singular
matrix can fail on one of them alone. `runtime_math` holds both choices as an argument, so the kernel gives the bits of
.NET on every machine without asking the processor. The caller finds them by what the runtime answers, as
[TileRuntimeMath](../KhaozEngine.TileWorld/TileRuntimeMath.cs) does. The
[shared inverse](src/common/matrix_inverse.cpp) keeps both forms available for glTF geometry while it needs to match
the managed loader.

`plan_clearance` in [clearance_plan.hpp](src/worlddata/tiles/clearance_plan.hpp) repeats what `TileWorldClearance.Check`
settles before it loads its first mesh. It needs the exact catalog and settings of the context. Without a rule the plan is
empty, and no object is read. Otherwise the order is:

1. All objects, in resident order and then by slot. An object with an unknown key or with the waiver tag is left out. The others form one piece for each `Id` of their archetypes, which can
   differ from the keys, and the first object of a piece supplies its archetype.
2. The rules, in authored order. A side is missing when no archetype of the catalog has any of its tags. An archetype
   that nothing places counts as well. A missing side drops the whole rule. Every other rule lists its subjects and its
   obstacles, and an object can be both.
3. The pieces that a rule needs, by `Id` in ordinal UTF-16 order. A piece without a mesh reference, or with one of white
   space alone, is an issue in its own place. Every other mesh gets its ordinal where a piece first names it, and it needs
   the samples of all its subjects and the solid of all its obstacles.

Ids, tags and references are compared by their units, so a different case or a trailing space makes another one.

The plan keeps its version alive, and `khaoz_tiles_prepare_clearance` returns it as a handle. The plan needs neither the
lease nor the document any more, and a later edit or catalog selection leaves it as it is.
`khaoz_tiles_read_clearance_inputs` copies the meshes in load order. A caller has to load them one at a time in that order,
because a load that throws ends the check there. `khaoz_tiles_release_clearance_plan` retires the handle once, and
`acquire_clearance_plan` in [tiles_plan.hpp](src/abi/tiles_plan.hpp) shares the plan with a later native step, so the
plan can outlive its handle.

An archetype whose `Id` is null has no outcome. When the scan reaches such an object, the prepare call returns
`KHAOZ_ERROR_UNSUPPORTED` and no handle, and the public check throws an `ArgumentNullException` for `key`.

`check_clearance` in [clearance_query.hpp](src/worlddata/tiles/clearance_query.hpp) does the rest of the check. It takes the
plan and one input for each of its meshes, which is the borrowed geometry or the reason why the source gave none. Another
number of inputs throws a `std::logic_error`. The issues come out in this order:

1. The missing sides, in the order of the rules, the subject side before the obstacle side.
2. One mesh issue for each piece without usable geometry, in the order of the pieces. Its objects take no part in any rule.
   A mesh is checked once, but each piece fails for itself. The solid comes first and only a piece with an obstacle needs
   it, so a mesh with too many cells still serves a piece that has subjects alone.
3. The overlaps, by rule, subject id and obstacle id.

Each rule places its subjects in the order of the plan and then its obstacles, and an object is placed once for the whole
check. This happens even when the other side is empty. All objects of a piece use the archetype that the plan gives the
piece. The first object whose ground cannot be read ends the check, and so does the first probed obstacle without an
inverse. Such a failure leaves no issue, because the public check throws for it. An overlap names the region of the
anchor tile of its subject, which can differ from the region that lists the object.

`sort_as_list` in [list_sort.hpp](src/worlddata/tiles/list_sort.hpp) puts each side into id order with the steps of the .NET
10 `List.Sort`. That sort is not stable, so objects that share an id come out in an order that `std::sort` and
`std::stable_sort` do not give. The order of the findings depends on it.

`find_overlaps` puts the obstacles of a rule into buckets of 16 metres in x and z. An obstacle over more than 1024 buckets
stays out of them and is considered for every subject, and a subject over more than that considers every obstacle. A pair
is probed when its planar bounds touch, shared edges included, whichever planes its objects stand on. Two objects with the
same id are never probed, even when they are different objects.

A mesh whose heights need more samples than a .NET array holds ends the check as a `tall_piece`. The public check then
names the mesh in a `NotSupportedException`, where visiting that many samples would keep the caller waiting.

`khaoz_tiles_check_clearance` runs the check on the handle of a plan. The caller gives one descriptor for each mesh of
`khaoz_tiles_read_clearance_inputs`, in that order, with the geometry or with the reason why the source gave none. It also
gives the two facts of `runtime_math`, which the library never works out itself. Every descriptor is checked before any
mesh is read:

| Input | Status |
| --- | --- |
| Another number of descriptors, or an ordinal that is not the place of its descriptor | `KHAOZ_ERROR_INVALID_ARGUMENT` |
| Geometry beside an outcome other than loaded, or an unknown outcome | `KHAOZ_ERROR_INVALID_ARGUMENT` |
| A fact other than 0 or 1, or a reserved byte that is not zero | `KHAOZ_ERROR_INVALID_ARGUMENT` |
| A descriptor of another ABI version | `KHAOZ_ERROR_UNSUPPORTED` |
| Settings with a cell size outside 0.02 to 1 | `KHAOZ_ERROR_UNSUPPORTED` |

The managed `TileClearanceSettings` constructor refuses a size outside this range. A loaded mesh without a position or
an index passes these checks and becomes a mesh issue.

After the check, a result with more than 2^32 - 1 issues, tags or bytes of text returns `KHAOZ_ERROR_UNSUPPORTED` as well,
and so does a used-up range of handles. Each overlap repeats the name of its rule, so one long name can lead there. The
result is measured before any of it is copied, by the pass that also copies it.

The call shares the plan until its result is complete, so another thread can release the plan or its document during the
check. [materialize_clearance_result](src/worlddata/tiles/clearance_result.hpp) then turns the places in the plan into
records with their own texts. The result is a handle of its own kind. It refers to neither the plan, the document nor the
geometry, and `khaoz_tiles_release_clearance_result` retires it once.

`khaoz_tiles_read_clearance_issues` copies the issues, the tags of the missing sides and the text. A mesh issue keeps the
reference as it is authored, so null, empty and white space stay apart. Two texts that are equal take their place in the
text array twice. The records hold what the managed messages say, but no message.

A check that ended early has no issue. Its failure is in the counts, in one of three kinds:

| Kind | Fields | What the public check throws |
| --- | --- | --- |
| Placement | The object by region, slot, id and plane, and the outcome of the height that could not be read | The exception of that outcome |
| Singular obstacle | The object | An `ArgumentException` for `obstacleToWorld`. No world leads there, because a yaw always has an inverse |
| Too many samples | The ordinal of the mesh | A `NotSupportedException` naming that mesh |

The public check calls these exports through the internal
[clearance adapter](../KhaozEngine.TileWorld/README.md#clearance-snapshot), which loads the meshes.

Input failures without a world reason use `khaoz_tiles_input_failure` in the input contract
family. An inner cause is one length-prefixed row containing a byte for JSON (1), foliage (2),
clearance (3), null argument (4) or format (5), followed by a little-endian u32 world reason
for foliage and clearance or zero otherwise. The enclosing detail owns the identifiers.

A [block](src/worlddata/tiles/native_block.hpp) is one counted piece of native memory, aligned to 16. It holds the values
of one layer, one byte or two for each, or the rows of one list of a region, of objects or of markers.
`khaoz_tiles_block_create` makes one from a copy of what it is given and returns its token and address. A layer is made of
the given values, or of zeros, at any length whose bytes fit 32 bits, and one without elements has an address too.

The caller may write a layer through that address until the first prepare that names the token. A changed layer
needs a new block. A token left alive keeps its address through the exit handlers of the process. Every layer of a
managed tile document is such a block. See the [TileWorld README](../KhaozEngine.TileWorld/README.md#layers).

Layers and rows share one token table. `khaoz_tiles_block_release` lets a token go once, on any thread. A block lives
until its last holder leaves. A zero, released or unknown token returns `KHAOZ_ERROR_STALE_HANDLE`. A token of
another kind returns `KHAOZ_ERROR_WRONG_KIND`. `khaoz_tiles_block_usage` counts living blocks, their bytes and their
holders. A token is one holder, and so is each layer of a stored region. Versions that share the region count once.

A block of rows starts with one fixed record for each object (40 bytes) or marker (28 bytes) and has its texts right
behind the last one, so a whole list is one token, one copy and one life. A text of a row is a place in those texts,
offset and length in UTF-16 units. The units are never checked or changed, so half a surrogate pair stays. A null text has
the length `KHAOZ_TILES_NO_TEXT` and the offset 0, and an empty one may stand at the very end. The tags of a row are one
run: their count, then the length and the units of each, both numbers in two units with the low half first. A null list
has no run and an empty one has the count 0.

The block copies the rows and texts first and then checks the copy, because what a caller sends may stand at any address
and may change under the check. A place outside the texts, a run that does not end where its place does, a size that 32
bits cannot count and a block of rows without a row are `KHAOZ_ERROR_INVALID_ARGUMENT`. This is the only check of rows.
[`row_list`](src/worlddata/tiles/rows.hpp) reads a block and checks only its kind, and `row_builder` makes a list in C++
and stores equal texts once. A hash only finds a candidate there, and a compare of all units decides.
The readers of a region ask [`region_things.hpp`](src/worlddata/tiles/region_things.hpp) for its objects and markers, so
only that header and the writers of a region know how it stores them.

Prepare takes its own share of each block before creating a draft. Keep each input token alive until the call
returns. A concurrent release can leave prepare with a full set of blocks or a stale handle. A stale handle leaves both
the newest and shown versions unchanged.

`khaoz_tiles_check_admission` checks one lease and its read context. A membership query distinguishes resident, known
unloaded and absent regions. A field read of a resident may request a layer mask for one plane, plus objects and
markers. A plane outside the region returns `KHAOZ_TILES_UNCOVERED_FIELD` with the region, plane and field name.
Document-only operations ignore the catalog binding. Catalog reads require a complete selection and its exact
binding. A handed-over version uses the generation of the catalog block as its binding, with zero for an absent
catalog. A retained lease keeps its membership and catalog after the document closes.

Each document read and write callback runs with round-to-nearest and subnormals enabled.
The numeric helpers require the active FP scope. The reader passes it to the callback
with the root node, and the writer passes it to number formatting. The boundary restores
the caller's floating-point controls and status flags after the callback.

The canonical writer matches MapDoc and TileWorld token text. The compact and two-space
indented modes share .NET shortest round-trip numbers and default JavaScript string escaping.
Indented output defaults to LF on every host. The caller supplies key spelling and order
and chooses which properties to emit.

### The block store

A document has one writer. Its first draft of a key copies the block of the newest version, prepared or published, and
subsequent drafts before the next version use the same copy. A draft after a pending removal
starts with a default block. A draft reference is valid until the key is removed, the writer discards or abandons its
drafts, or the next version is prepared. When edits and residency changes touch the same key
before the next version is shown, the edit cause wins, also over versions that were only prepared.

A new version gets a new generation and shares unchanged pages of its ordered block table with older versions.
Preparing a version copies the paths to its draft keys. Each page owns its blocks, and a change comparison skips
shared pages. A subtree records its live count and newest generation, including removal stamps.
Readers acquire immutable versions using leases, including across document destruction.
Acquiring a lease and swapping the current version share a mutex. Building a version
and releasing retired blocks take place outside that mutex. The internal
`khaoz/worlddata/read.hpp` interface exposes the leased snapshot, changes and product
stamps to native consumers.

A tile region keeps each [layer](src/worlddata/tiles/layer.hpp) of a plane in a counted block. Versions between which the
region did not change hold the same blocks, and a draft of a region starts with those of the stored one. No version
changes one. An edited layer is a new block, so an older version keeps the values it was published with. The last holder
frees a block on whichever thread it runs. An absent layer uses token zero.

A hand-over names the blocks of each changed region by token. Two layers in one block are equal without a look at their
values. A region whose blocks all match keeps its generation. A refused prepare leaves no new holder behind.
A region with an object outside of it or of its planes is marked for the checks that look for one. An unchanged object
block with an unchanged plane count keeps its marks, so an edit of the ground reads no objects.
Resident order keeps a coordinate index and an arrival-ordered index. A hand-over updates just the places that
leave or are appended. A view that requires a contiguous copy builds it only when requested.
A version drafted without a hand-over or a file load walks its regions to check membership, order and sources, and
passes none of that on to the next version. The first interiors check of a world walks the regions with objects outside
the plane range to identify roofs, and so does the first one after a change of the catalog, the tile size, the plane
count or the plane height.

Change sets report net changes in block key order. Each row carries the kind in the
requested direction and the generation and cause of the latest change to that key.
An absent block keeps its last removal generation in the version. Product generations
take the maximum last-change generation of the declared input keys, counting zero for
a key that has never appeared. This invalidates products when an input disappears,
including when it was older than the other inputs. Reuse requires matching dependency keys
and their change stamp. A caller can give the generation itself instead of a list. Then the generation alone decides, so it
has to change whenever the product does, and such a product never answers a request with a list. For each product key and
type, the cache retains the result used by the
latest requested snapshot that has been published within the document, even when that snapshot reuses an older product.
A matching historical product stays reusable while a caller holds it and can be rebuilt on the
next request after release.
Builders and dependency scans run outside the cache lock. Concurrent misses can each build,
and publication reuses an existing matching product if another caller publishes first. A failed
build leaves no new history. Builders borrow the snapshot and can return products that outlive it.

#### Versions that nobody else sees yet

Tile world saves take a held tile version and a native folder lock. The planner verifies the destination
revision, checks carried regions, encodes the next manifest and region files and reads them back before
writing. Commit durably stages changed regions by digest, publishes the manifest, then promotes region
files and cleans up. Readers verify the hash selected by the captured manifest and can load a matching
staged payload. A committed outcome is acknowledged by C# before cleanup errors reach the caller.

A writer of the internal C++ store can build a version, check it and only then show it, or throw it away.

| Call of the writer | Effect |
| --- | --- |
| `prepare` | Makes a version of the drafts that `lease_current` does not give out. The next drafts start from it |
| `publish(checked)` | Shows that version to everybody, without a copy. Returns false and changes nothing unless it is the newest version of this document and no draft waits |
| `publish()` | Prepares the drafts and shows the result. Without drafts it shows the newest prepared version. With nothing prepared it shows a new version with the same blocks, which terrain relies on |
| `discard_drafts` | Drops the drafts. A prepared version stays |
| `abandon` | Forgets the drafts and every version that was prepared since the last publication |
| `next_generation` | Gives the generation of the next prepared version, for a block that has to name it |
| `lease_newest` | Gives the writer the base the next draft starts from |

`draft`, `remove` and these calls belong to the one writer. Any thread may call `lease_current`. The lease of a prepared
version is an ordinary one, which the writer hands to whoever checks it. Any thread may read it, and it may outlive the
document. There is one newest prepared version, and an older one lives only as long as somebody leases it.

`khaoz_tiles_prepare_version` takes the changed parts and regions of an authored world and returns a lease of its hidden
version. The caller supplies the newest generation and the document lineage, or zero for both and a header on the first
call. The native writer checks the records, block kinds, layer lengths, region membership, plane counts and final loaded
count before drafting. It shares the validated layer and row blocks. Callers release their tokens independently of leases
and stop writing through layer pointers when handing them over.

Equal geometry, manifest, foliage, clearance, catalogs and region order keep their block generations. A region keeps its
generation when its block shares match the base. The catalog block generation is the binding. A stale base names the
newest version in the result. A refusal or an allocation failure leaves that version and all input tokens available for retry.

`khaoz_tiles_copy_manifest` lists each known region of a handed-over version by block key with its source hash and a clear
loaded flag. Loaded regions follow in arrival order, with null hashes and set loaded flags.
File versions keep the supplied manifest order and report loaded flags for those slots.

`publish(checked)` refuses after another `prepare`, a waiting draft, an `abandon` or a newer publication, so nobody shows
by accident a version that was not checked. For the published version that is still the newest it returns true and does
nothing.

Generations come from a counter that only goes up, so they can have gaps. The number of an abandoned version is never
given again, because the product cache and the shared builds recognise contents by document and generation. A generation
that a caller gives to the cache itself has to keep the same promise. `diff` works between any two versions of one
document, abandoned ones too.

`abandon` lets go at once. Blocks that only the abandoned versions had are freed when their last lease ends, on the
thread that ends it. When `prepare` runs out of memory, the drafts and both versions stay as they were.

The product cache holds a product strongly only for a published version. Otherwise the product of a version under check
would push out the one of the visible version, and a reader of that would build it again on every read, after an
`abandon` until the next edit. A reader of a prepared version holds its product itself, and a second reader finds it as
long as the first does. Without a holder every read builds again. Once the version is published, its products count like
those of any other. To keep a product of the check, read it once more after the publish before letting go of it.

Prepare builds on the newest version, whether it is hidden or shown. `khaoz_tiles_publish_version` shows the newest
version through its live lease. `khaoz_tiles_abandon_versions` forgets hidden versions and reports the shown generation,
lineage and catalog binding. The next prepare then builds on the shown version. An abandoned lease remains readable.
Legacy tile and terrain writers start from the shown version and refuse while a hidden version waits. Unchecked
store publication also refuses in that state.

#### The exports of the store

Create a document with a sized descriptor carrying the library ABI version.
Keep its token with the single writer. Only that token can publish, acquire the current
lease or destroy the document. Each document also gets a nonzero 36-bit lineage from a
separate process-wide sequence. It carries no token tag. A failed registration consumes
its reserved lineage and exhaustion returns `KHAOZ_ERROR_UNSUPPORTED` without wrapping.
Tile publication receipts, read contexts and copy counts use this lineage to identify the
owner. Passing it as a document token returns `KHAOZ_ERROR_WRONG_KIND`. This separation
prevents accidental writes through a reader within the process.
`khaoz_worldstore_lease_current` returns a lease token and its generation.
`khaoz_worldstore_read_changes` takes two live leases from the same document.
On a short read, the required count is reported in rows and the destination is left
untouched. Release each lease with `khaoz_worldstore_release_lease`.

### Terrain reads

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

The product cache keeps the newest published snapshot's grid strong and keeps older grids while readers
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

### Canonical terrain acquisition

The reader takes a complete acquired surface view and returns ordered canonical
faces with exact triangles, anchors, original vertex indices and paint coverage.
It applies whole-face overrides by ascending priority and descending source ID,
then transforms the physical patch. Wall strips resolve both acquired chains
and preserve their front and back face keys. The wall pass resolves the requested
addresses of each source patch in one walk. It retains requested fractional
vertices and the current fractional boundary rows needed to check shared heights.
Integral corners are checked during the walk and resolved from the stored height
table on demand, including corners beside holes. The wall pass sorts references
to the acquired strips and skips the chain index when there are no strips. A
disabled capture returns empty geometry without taking an allowance. Published
partial paint regions remain separate from physical faces.

The managed trace compares five public scenes over two windows and both whole
and tiled sources. Each encoded face field and the cumulative compilation count
match the managed trace. The native capture fits within the managed peak and
reports the first face limit with its exact demand. The reader borrows the
view's owner IDs and releases its draft on refusal.

### Terrain paint partitions

The map reader can prepare the exact render coverage of an acquired canonical
triangle. It emits the published paint regions in their original order, then
the uncovered polygons with base paint. It keeps the vertices on the canonical
plane. A wall emits its uncut triangle with base paint. Palette selection,
material lookup and mesh subdivision belong to later stages.

The input keeps the region IDs alive. The output owns its polygons. Native
storage is charged to the scene before allocation, including the clipping
workspace. Bare nondegenerate faces reuse their exact vertices in normalized
order. Painted faces release temporary rational limbs as clipping advances. A
refusal drops the entire draft. The managed oracle covers the regular material
and shape arrangements, a wide turned face and painted complement, a degenerate
face and intermediate byte refusals. The native allocation test interrupts each
allocation of the wide painted face and retries on the same ledger.

### Terrain sheets and feather outlines

Exact three-dimensional edges connect patches of the same owner or patches
joined by a validated seam of the same role. A point contact leaves the sheets
separate. The ordinal-lowest sheet represents each connected component.
Seam validation checks shared vertices once per source patch during sheet
connection. Each seam collects lattice addresses from the cells on its edges,
then resolves paired vertices directly from the stored corner or its incident cell
edges. These lookups calculate the subdivision step before checking exact position
and height. Their work is independent of the edge division count. An undeclared
endpoint is reported before any pair findings. Between seams, the source keeps
validation metadata and authored subdivision counts.
Exhausting `MaxPreparedBytes` while checking or retaining a seam source ends
the preparation. Geometry findings still leave the affected seam disconnected.
Feather outlines cancel opposing runs of matching visible material, including
bare coverage, and preserve the source edge order. Index preparation tries
eighth-, quarter- and half-metre cells in that order. Each fine grid must fit
the workspace and average at most 32 entries per outline edge. The one-metre
fallback checks workspace alone. Each earlier table uses part of the optional
workspace allowance. Samples outside the indexed range use the complete
outline.

The managed outline trace covers nine arrangements over four sizes and four
first-demand refusals. It compares the returned edge order and seam findings,
including duplicate pairs and mismatched heights. Two additional arrangements
sweep the byte allowance for subdivided and invalid seam sources.

### Terrain mesh rows

The mesh pass admits each canonical fan triangle's full refinement before
building any vertex grid. Hard materials emit the original fan triangles.
Feathered materials use the managed subdivision grid and smoothstep against
the sheet outline. Before testing distances, each sample charges the candidate
cell's edge count or the full outline count. One `MaxTerrainFeatherEdgeChecks`
allowance of 2,097,152 covers all mesh parts in the window. Every output triangle
carries the canonical face key and
numeric material IDs. Vertices carry anchor-relative binary32 positions,
the canonical normal and the feather weight. The indices follow emitted
winding and point to consecutive vertices.

The mesh trace checks feather work alongside geometry for 24 shape and coordinate
arrangements and 18 first admission refusals. It includes hard coverage, walls,
zero material, collapsed binary32 positions, reversed winding and feathered
polygons. The feather index trace compares two workspace limits and the first
edge refusal after the inclusive allowance.

### Terrain window product

The first pass publishes the acquired canonical faces and ordered render
coverage for material admission by the adapter. The second pass reads that
same view, groups drawable coverage by ordinal and emits one part per owner, optional patch and anchor. Each part
names its vertex and triangle ranges and absolute bounds. The indices within
a part are local to its vertex range.

Both terrain passes use a workspace of the scene admission. The published
geometry owns its native storage charge. The scene records compiled faces
cumulatively even when a later preparation is refused. Triangle counts from
admission size the part workspaces. Required work can drop the optional feather
index and retry against the full outline.

The content stamp covers the ordered vertices, indices, material IDs and face
keys. The dependency stamp uses the acquired patch or wall record and the
coverage, contributing paint IDs and priorities, and feather outline used by the part. Unrelated window changes can
leave both stamps equal. Resource identities and palette capacity are checked
by the adapter before refinement.

The managed window trace compares eight scenarios across whole and tiled
reads. It checks submitted rows with their full face keys and reproduces the
palette-aware upload digest separately. The same refinement fits the managed
peak for invisible and mixed material windows. The native allocation sweep
checks both passes.

### Public map oracles

`tests/fixtures/map/maps/` holds six generated scenes. Each scene has a monolithic
`whole.json`, a paged `tiled/` directory and the shared asset root at the scene
directory. The managed builder also supplies the original in-memory document.
WorldData.Tests checks the bytes regenerated by that builder, reads the same
logical products from all three forms and checks the answers against `answers.tsv`.
The tiled read measures the pinned source directly for root, authored content,
patches and whole identity. The world hash comes from the fully loaded document.

Three more maps stand beside them, each with one building in which something has no box of
its own and borrows the box of the building (`MapScenesBuildings`). In `lamp` a light of
the building hangs on an object in another square. In `wing` a wall of a turned and scaled
building ends on the floor of the map, far beyond everything else in it. In `fence`
nothing has a box: a floor without ground, a storey and a water medium. They have no rows
in `answers.tsv`, because only the converter and the window of a map folder ask about them.
The render test walks over the whole folder, so `render-answers.tsv` has rows for them too.

Complete expansion counts authored and expanded work before checking ownership,
document completeness and numeric IDs. It resolves one product against the
retained root, tiles and patch payloads. When the document declares foliage,
expansion fingerprints the authored inputs without density data and checks
foliage owners and support against the completed product. The managed replay
compares five public scenes in three storage forms and seven ordered refusal cases.

Scene acquisition admits foliage density before merging the selected owners and
loading native patch dependencies. Its effective product discovers only the
declared and acquired native surfaces. The scene keeps the product and the main
surface view alive and indexes the union of their patches by key. Explicit
foliage seats contribute their facts to the scene witness without expanding the
main surface view. A refusal retains the facts known at that stage and omits
known-empty ranges.
The builder inputs for whole identity are `public-map-scenes`, version 1,
`map-scenes/1` and resolver version 2.

The tests specify their windows and probes in
[MapScenesWindow.cs](../KhaozEngine.WorldData.Tests/Map/MapScenesWindow.cs) and
[MapScenesQueries.cs](../KhaozEngine.WorldData.Tests/Map/MapScenesQueries.cs).
The full window spans world XZ (-8, -8) to (16, 12) and draw Y -64 to 32.
The point queries run in world frame zero. Ground selection allows a 60 m drop
and zero step up. The grid visits X first, then Z, then elevation. Exact border
probes follow the grid. The scenes cover a portal, shaft and room in a cave
column, a river spanning four patches, rotated two-storey prefab copies with a
roof group, shore plants on two supports and a flooded cave below a river. Yard holds what the others
lack: lights, spawns, areas, attachments, transfers, an indoor floor, every cell flag, changed and
unpacked buildings and water that was moved with one. Its full window is larger, and two more windows
lie on the moved pool and on the place it left.

Each answer row starts with map, product and part. Both tables sort all rows
by that key using ordinal comparison at each level, including refusals.
The remaining fields are the value. Lines beginning with `#` are comments.
Digest rows quote the C# digest directly. Other successful rows contain the
lowercase SHA-256 of a UTF-8 stream without a BOM. In the tables and hash
streams, fields use single tabs with no trailing tab and every row ends in
LF, including the last.

In a hash stream, integers and enum values are decimal and booleans are
`0` or `1`. Binary32 and binary64 are eight and sixteen lowercase hex
digits respectively, with sign and payload bits intact. A rational is
numerator then denominator. A vector is binary32 X, Y, Z. An exact point is
three rationals in X, Y, Z order. A bounds value is binary64 min X, Y, Z
then max X, Y, Z.

A string starts with a presence byte. `-` stands alone for null and `+`
precedes the bytes of a present string. Bytes 32 through 126 are literal
except for percent. Percent and all other bytes use percent followed by
two lowercase hex digits. A nullable number or structure starts with a
separate boolean field. `0` has no payload fields and `1` is followed by
the fields of the value.

Each compound value occupies fields in a single row.

- A patch key contains surface ID, slot X and slot Z.
- A face key contains owner ID, optional patch key, primitive index, parent
  triangle, child index, side.
- An occupied fragment starts with a presence boolean, then ID, space ID,
  lower owner, lower role, lower semantic digest, upper owner, upper role,
  upper semantic digest when present.
- A compatibility tag starts with a presence boolean, then patch key, slot
  cell and policy string when present.
- A placement contains placement ID, asset ID, kind, optional numeric ID,
  position vector, binary32 yaw in radians, binary32 scale, tag count and
  that many tag strings in list order.

`worlddata.MapResourcePoseSeeds` and the managed pose trace check 200,000 seeded
poses and points in eight groups. The digest covers validated and composed poses,
transformed exact points, rotated normals and the fields of any refusal. A present
pose freezes XZ to the nearest 2^-20 metre with ties to even and rejects coordinates
outside the inclusive one-million-metre limit. Height makes the same freeze and
then passes through binary32.

`worlddata.MapPosedSurfaceSeeds` reuses the ground generator with five poses across
240 patches. The 108 complete cases cover 432 cell probes. The other cases
preserve the coordinate and collapsed-triangle refusals. The digest checks the
turned vertices, normals, cell range, candidate order and sampled legacy and
indoor span heights. A proved interior uses one candidate. The slow search visits
nine cells in row and column order and builds the corners before excluding an
unread patch. Authored edges 1 and 2 are open in either row direction.

#### World-data hash streams

Every variable-length list begins with its decimal count, in the header or
record named below. A zero count adds no list entries. Lists follow the
order published by the measured C# operation unless specified otherwise.
A product with no keyed items emits no item rows, such as `plants` for a
map with no layers. Summary parts such as `water/status` still emit their
header and zero counts.

- **Acquisition.** The parts are `border` and `full`. The header is status,
  scope digest, complete-for-scope flag, whole-world-complete flag and four
  counts in required, present, known-empty, unavailable order. Each list
  writes one row per key with its group name as a string, resource kind,
  resource ID and optional metadata digest. The group strings are `required`,
  `present`, `known-empty` and `unavailable`.
- **Patch faces.** The part is `surface/slot-x/slot-z`. The header is patch
  key, role, integer anchor X, Y, Z and counts for vertices, faces and paint.
  Each vertex row is surface ID, lattice X, Z and denominator, exact world
  point and submission offset vector. Each face row is face key, role, vertex
  indices A, B, C and normal vector. Each paint row is face key, underlay,
  overlay, overlay covers and feather.
- **Wall faces.** The part is `wall/strip-id`. The header is integer anchor
  X, Y, Z and counts for vertices and faces. Vertex rows are exact world
  point and submission offset vector. Face rows have the same layout as patch
  face rows.
- **Points.** The parts are `space`, `ground` and `water`. Each stream begins
  with a row containing the probe count. Every probe row begins with the
  position vector and the status of the corresponding query. Space then
  writes space ID, optional occupied fragment, parent count and parent IDs,
  domain-key count and domain keys, and the lower compatibility tag. Ground
  writes binary32 world Y, space ID, optional face key, optional normal
  vector, optional Via record, and the compatibility tag. A present Via
  record is the referenced ID and its anchor patch key after the presence
  boolean. Water writes body ID, space ID, medium, binary32 lower Y, upper Y
  and nominal surface Y, the upper-is-free-surface flag, lower and upper
  boundary IDs and the optional occupied fragment.
- **Placements and roofs.** The part is `roofs`. The first row is the
  placement count, followed by one placement per row. The next row is the
  count of roof queries, one per observer and mode, with observers in fixture
  order and mode in numeric enum order. Each query row writes the observer
  vector, mode, status, space ID and roof count. Each roof row writes
  placement ID and the colour-visible, cast-shadows, camera-boom-blocks and
  sky-picking-blocks flags, in that order. With no placements or roof queries
  the stream is two rows, each containing only `0`.
- **Plants.** The part is `layer-id/chunk-x/chunk-z`. The header is layer ID,
  chunk X, chunk Z, status, dependency digest, decision count and sample
  count. All decision rows precede the sample rows. Both row types start with
  candidate address (layer ID, support owner ID, X, Z). A decision continues
  with occupied space ID, reason and distribution kind. A sample continues
  with distribution version, policy ID, policy version, binary32 policy
  normal-boundary height, occupied space ID, asset ID, optional face key,
  visible material, material-resource count and material resource IDs,
  position vector, binary32 rotation X, Y, Z, W, scale and thinning rank,
  then the sixteen binary32 transform components in row-major order.
- **Water cells.** The `status` part has one row with compile status and cell
  count. Each cell part is the lowercase digest of the canonical water cell
  key as defined by
  [MapWaterScopedCompiler.CellId](../KhaozEngine.MapDoc/Water/MapWaterScopedCompiler.cs).
  Its stream begins with body ID, space ID, fragment ID, storage-owner tile
  X, Z, cell X, Z, geometry policy, binary32 surface Y, medium key, medium
  kind, binary32 wade-speed scale, render material, payload digest and region
  count. Each region starts with a row of space ID, kind, optional occupied
  fragment and triangle count. Each triangle row contains exact points A, B,
  C.

Refusal values are readable `name=value` fields. Their order is `reason`, `source`, `path`, `field`, `line`, `byte-in-line`, `patch`,
`status`, `subject`, `expected`, `actual`, `expected-bytes`,
`actual-bytes`, `version`, `supported`. Reasons, statuses and subject
kinds are enum names. The patch is surface ID, slot X and slot Z joined
by slashes. Supported versions are comma-separated decimals. Source and
storage paths use forward slashes and are relative to the test copy when
absolute. Exception prose is excluded. The three malformed monolithic
files are under `refusals/`. To test a tiled refusal, copy the river
directory and replace the payload of floor slot (-1, -1) with
`refusals/wrong-hash.json`, or remove that payload for `missing-payload`.

#### CPU render hash streams

Render.Tests owns `render-answers.tsv` because its existing references and
friend access reach the optional MapDoc.Render3D adapter. The world-data
test project remains GPU-free. The render oracle uses CPU placement-cell
inventory, terrain preparation and water preparation.

- **Placement cells.** The `count` part is a row with the cell count. A cell
  part is `layer-id/x/z/plane/cohort` and starts with layer ID, cell X, cell
  Z, plane, cohort, coverage bounds and member count. Each member row
  contains a placement, its roof flag and its effective pose as binary64 X,
  Y, Z, yaw in radians and scale.
- **Meshes.** The part is `owner-id/part-id/lod`. The header is owner ID,
  part ID, LOD, resource bounds, payload digest, vertex count and index
  count. Each vertex row contains binary32 position XYZ, normal XYZ, colour
  RGBA, UV and tangent XYZW. Each index row has one unsigned decimal 32-bit
  index. A terrain mesh then emits one face-key row per triangle (index count
  divided by three) and one row per material layer through end of stream. A
  material row is material ID, resource ID, binary32 tint RGBA and binary32
  tiles per metre. A water mesh ends with one string of lowercase hex for its
  clip bytes, two digits per byte in byte order.

The render motion padding is 1 m and its water look has zero swell and
procedural waves. The render window allows 4,096 candidate patches because
a roof placement-cell read spans a full placement region.

Set `KE_MAP_SCENES_RENEW` to an empty directory when running `MapScenesTests`
to write the fixtures and answers there. Set `KE_MAP_SCENES_PRINT` to
`map|product|part` with detailed console test logging to print the unhashed
rows of that result, or its value when it has none. Set `KE_MAP_SCENES_RENDER_RENEW` to an output
file when running `MapScenesRenderTests` to emit the render answers, or set
`KE_MAP_SCENES_RENDER_PRINT` to `map|product|part` with detailed console test
logging to print a specific underlying render stream.

### Map folders

[Map format 10](../docs/design/MAP-FOLDER-FORMAT.md) stores a map as a folder with one small file for each square of
64 m. That page is the law for the files, the digests and safe reading. The native code follows it here:

| Code | Work |
|---|---|
| `folder_names`, `folder_source` | makes the name of a file from numbers, opens it without a link and gives its bytes out only after length and hash are right |
| `folder_lines`, `folder_cells` | the one canonical form of a line, checked without taking memory for it |
| `folder_pages`, `folder_name_pages`, `folder_settings` | the start page and all other pages, and `map.json` |
| `folder_reach_forms` | the canonical binary64 plant rectangles and reverse references in a reach page |
| `folder_numbers` | which square has given a number |
| `map_folder` | opens a map, gives its pages, finds a name or a number and compares the models |
| `folder_pieces`, `folder_row_form` | the rows of one piece: their order, their limits, their numbers, and whether each has the bytes that a save writes |
| `folder_squares` | the squares and plants that somebody has asked for, each file read once |
| `folder_library`, `opened_folder` | one folder for all its windows: the newest revision that a window has opened, with what each window needs once |
| `square_store`, `shared_pieces`, `held_piece` | the pages and pieces that windows share, and what one window holds and pays of them |
| `retained_reach_rows` | the ordered rows and text that a finished window keeps for the squares it read from a reach page |
| `folder_convert` | converts an open format 9 map with its checked models into all format 10 files in memory |
| `folder_links` | every name in a format 9 map with the place of what it means, and what each thing covers |
| `folder_check`, `folder_check_rows`, `folder_check_squares`, `folder_check_links` | opens finished files as one whole map and compares it with the format 9 map that they come from, value by value, then the square of each row by the table of the format, then the names and boxes with what the pages say |
| `folder_writing` | the only bytes of each file from its rows, in memory. The rows stand in order already, and no file grows over its limit |
| `folder_page_sources`, `folder_buildings` | what a row of another square can ask for: poses, floors, chains, the records that a link names, the owners of lights, and what a building brings after its own changes |
| `folder_child_links` | every name that a child of a building or of a model holds |
| `folder_areas`, `folder_reach` | the squares and the box in centimetres that a thing touches, and the rows of all that reaches into another square |
| `folder_wide_records` | the warning of a save and of the converter for a record over more than 256 squares |
| `folder_reach_sources`, `folder_plant_links`, `folder_back_links` | plant rectangles, reverse dependencies and external roof references from effective scene owners |
| `folder_homes` | the square of every name and number, and the names that a square uses from another one |
| `folder_page_set` | `write_pages`, which makes every page from the pieces, the start page last |
| `folder_digests`, `thing_digests`, `model_digests` | every digest of the format, from rows that are already checked |
| `folder_scene_source`, `folder_scene_loads` | a map folder as the source of one window, and the one place that reads for it |
| `folder_scene_rows`, `folder_ground` | the answers out of the squares that are loaded, and the ground of a window |
| `folder_standing_records` | the records whose real shape touches a window, whatever ground lies there |
| `folder_scene_owners`, `folder_square_capture` | the answers about objects, buildings, lights, markers, water and roofs, and the part that is captured out of each square |
| `folder_reading`, `folder_read_files` | the only way of a window to a square, with the list of all that it has read, and every file behind it with its hash |

`map_folder::open` reads `world.jsonl` and `map.json` and nothing else. Every call takes a `folder_budget`. It is charged
before memory is taken, for the bytes of a file, for the rows that are kept and for the room that a check needs in
between. `used()` is what the open map and its pages hold, `peak()` the most at one time. A call that is refused leaves
the budget as it was. A refusal is a `folder_failure` with the fault, the file, the expected and the found length and
hash, and the line. An empty answer always means that no page names such a file. `staged_files()` counts files that still
have the name of a save that did not finish, `reads()` the files and bytes that were read.

`map_folder::check_models` compares the boxes of every model on the page `models` with those of the caller. It answers
`models_changed` with the first model that differs, and `missing_target` with a model that the caller does not have.
Until it finds no difference `models_unchecked()` is true. Nothing calls it yet, and a map without models opens and reads
as before.

`over_budget` and `out_of_memory` say something about this moment and nothing about the file. `folder_refusal` turns
every exception into an answer, so each way in which a library or a system reports a lack of memory ends there. A wrong
file is called damaged only after a look whether a save ran. Without room or memory for that look the answer is one of
these two.

`folder_squares::load` reads a window: its squares, then the squares of everything that reaches into them, then the
squares of the names that these use, as the reach pages say. `load_plants` reads the plants that can stand in it. The
state of a square is `not_loaded`, `empty`, `loaded` or `damaged`. A damaged square keeps its failure, and its neighbours
load without it. A square that found no memory is still `not_loaded`, and so is one that a save has replaced since the
map was opened: `newer_revision` ends a load at once, also when it has met damage before. After a window the numbers of
all squares that were read are checked together: each has one name, at most one thing that lives, and comes from the old
mark or from the mark of its square. No square is opened just for that, so a number of a square that nobody has read is
accepted.

A caller passes the same `folder_library` to `folder_scene_source::open` for each window of one map. Windows on
different threads can use that library together. The path overload creates a library for one window. `open`
reads `world.jsonl`, and when its bytes match the open revision, the window shares its checked settings and
models. `square_store` gives it the region, reach, things, ground, plant and name pages. A complete checked file
can be reused after a save when its name, length, hash and settings hash still match.

- **Nothing is kept for later.** The store has weak pointers only, and a piece dies with the last window that holds it.
  Whoever wants the squares of the last window for the next one keeps the last window until then. Only the newest opened
  map stays in the library.
- **A neighbour never decides whether a window opens.** Each window charges what it would have charged alone: the most
  that reading the file takes at one moment, and then what stays of it. So two windows over one square count it twice in
  their budgets. `counts()` of the store counts it once.
- **A decoded ground square is shared.** Its address, things and ground file references, and settings hash identify its
  authored floors, transforms, storeys and placed patches. The floor addresses stay stable. Each window assigns its own
  floor numbers in discovery order. Both a cold and warm window pay the peak of holding the raw file and decoding the
  square together. They then release the raw charge and keep only the decoded charge. The source hashes and lengths stay
  in the window's file observations.
- **A reach page is shared while windows read it.** Its hash covers the whole file. `retained_reach_rows::keep` charges and
  copies the ordered rows and their text for the selected squares while the page is still charged. It then releases
  the page and its charge. An unread square has no view. A square that was read can have an empty view, including in
  a region with no reach page. The file reference stays in the window's read list. A later window reads the file
  again if no window still holds the full page.
- **No lock is held while a file is read.** Two windows that want the same file at the same moment both read it. The
  second one throws its own away and takes the piece of the first, so it is never held twice. `read_twice` counts that.
- **A window holds one revision.** All hashes come from the pages of its `opened_folder`. At its end it asks
  `superseded`, which reads `world.jsonl` once more. `newer_revision` means that a save ran meanwhile and the window has
  to begin again. The caller finishes with `end_reading` after its last question and checks `ended()` before using
  the finished window. What is finished stays right for its own revision while it holds the squares.
- **A confirmed save takes precedence over a load refusal.** Each open window reserves its start-page byte count
  for a revision check. The check runs before storing a terminal load refusal, even when the ordinary budget is
  full, and a changed revision always names `world.jsonl`. The window releases the reservation at its end.
- **Whether a finished window is still right for a newer revision is a question of file hashes.** It is, when every file
  that it has read stands there with the same hash. The digests of the squares do not answer that, because they leave out
  what pictures and paths do not need, such as the boxes on a reach page.
- **A file that is wrong never comes into the store,** so the next window reads it again. A good file that a window holds
  stays good for others while somebody edits it on the disk, until the start page names another one. A terminal
  refusal belongs to the window that met it. The store publishes files only after reading and checking them.
- The opening compares the models, once for each revision and library. A library has one set of models for its whole
  life.

`worlddata.MapFolderLibrary` stops a save after each of its steps, compares windows alone and beside others over a row
of limits, and opens windows on several threads. `worlddata.MapFolderLibraryMemory` holds the charges against the real
memory and lets every allocation fail once.
`worlddata.MapReachRowsSeeds` compares four kinds of reach rows across the public maps and a generated map with 256
floors. `worlddata.MapReachRowsMemory` checks the retained allocation and the budget for keeping the whole page and
the copied rows at the same time. `worlddata.MapFolderSharing` compares sequential and concurrent windows with
format 9, checks their budget answers with and without a neighbour, and checks the terminal revision refusal.

A row is checked by the readers and writers that format 9 has for its type. It is read and written again, and other bytes
are `malformed`. So a value that format 9 refuses is refused here too. Rows are read in parts of 64 KiB, and each
comparison charges 64 bytes for each byte of its text. The most that a text was seen to take is 38, a list of single
digits in the place of walls. `map.json` goes the same way when the map opens.

`write_pages` takes `map.json`, all pieces and the checked models, and never looks at an old page. It writes nothing to a
disk. The code of format 9 says what a building, an object with floors or a light covers. A position is computed as
`MapEffectiveTransform.Compose` does it, from the binary32 numbers of the rows, so packing or unpacking a building
changes no place. A name of nothing that lives is `missing_target`, with `names` for the row and for what it looks for,
and a name or a number that is there twice is `number_refused`, both at the row. `folder_homes` also knows the floors,
rooms and lights that the model of an object brings: `home_row::object` names that object, and no page gets such a name.
`each_child_link` gives every name that a living child of a building or a model holds. `page_sources` goes from each of
them that stands outside, a floor, a chain or the owner of a light, to its home and looks there. Only an object whose
model names something in the world, and a building that somebody asks, is spread a second time.
One patch in the files of two squares and an object far outside of its square are left to a rebuild. The rows of one square at a time stand in the types of format 9. The budget is charged
for them, for what stays of every row and for the text of each page before it grows. `write_pages` makes the pages of
the whole map at once, so its time and memory grow with the world. A world of 4,200 dense squares without plants, 9,165
files, takes 15 to 21 s on a hosted Linux runner and 32 to 40 s on Windows, with less than 0.8 GB of memory. Only a
conversion or a rebuild does that, never a player who opens a map.

The converter charges its row lists, indexes, source reads and returned file texts to one
`folder_budget`. A tile is sized before the read and the reader enforces that ceiling on the
opened file. Structured tile rows have their own debit before parsing. The converter measures
the indented settings before allocating their output text. Refusals return no output files and
restore the caller's used-byte count.
A successful conversion reports every footprint that changed patches, with its id and both patch
keys. The length of the list is the number of relocated footprints.
`unnamed_files` has the path of every file under `tiles` that the old `map.json` does not name. It is empty when there is
none, and not set for a map in one file or when the folder does not give its list. What such a tile holds is not in the
new map.

A caller opens the map in C# first. Its `MapDocumentValidator` refuses maps that the native reader accepts, for example
one with an indoor floor in a room that nobody has.

Tags of an area, a spawn or a player spawn that are null become an empty list, as C# reads them after a save. An area
without a name is refused with its place in the list, and an object whose tags are null with its name.

`convert_folder` gives its files only after `check_folder` has compared them with the old map. The check takes nothing
from the converter but the files. It reads every page and every piece from the start page on, refuses a file that no
page names, and puts the rows into a map of format 9 again. Then `expand_map_input` resolves the old and the new map as
a whole, one after the other. The check compares the rows that people wrote, the numbers with their names and marks,
every patch and record, the hash of every plant chunk, and what each map adds up to: every object with its pose, its
seat, its attachments and its roof, and every floor, room and painted region. Lists that format 9 keeps in the order of
the file and a save sorts are compared without their order.

`folder_check_squares` works out from the types of format 9 where each row, patch and chunk has to stand, by the table
of the format and not by the routing of the converter. Every row of the `ids`, `numbers` and `places` pages is compared
with the same answer, with its square, its kind and whether the name is only kept. A name can be kept in more than one
square, and then each of them is right. The floors of `map.json` keep their order. The digest that an outline has in a
transform or in an attachment is worked out from the old map: made again when it fits there, and the old bytes when it
does not.

**No row is compared by its text**, because the text of both maps comes from the same writer, and a value that it loses
would be gone on both sides. The digest of a patch is made from that text too, so it counts as little.
`folder_check_types` compares a row with a typed record member by member. A new member does not compile there before it
is compared. `folder_check_values` reads settings, areas and floors out of the JSON of both maps by the type table. A
member that a file leaves out has the value that C# gives it.

`converted_folder::checked` counts the facts of each kind that are equal, that differ in an agreed way and that differ.
Agreed are the digest over the whole map that a floor held in format 9, and the new anchor and digest of a moved
outline. Any other difference is `self_check` with the kind, the name and the square of the first one. An old map that
format 9 does not open as a whole is `unreadable_source` with its `refusal_reason`.
`check_report::transform_pins` and `attachment_pins` count the digests of the old map that format 9 never compares: right,
wrong, and unknown when the map has no such owner. A wrong one stops nothing.

The names and boxes of the `reach` pages are compared too, in both directions: a row that is missing and a row that
nothing in the map asks for are both a difference. Every thing that has a name of its own has to stand in both maps, so
an empty folder agrees with nothing. `check_report::ways` counts how a reader gets to each name, and its sum is the
number of names that the rows gave. `link_reader` finds the names with `walk_prefab_child`, the walk that
renames the parts of a building, and not with the code that makes the pages. A scene of format 9 is captured for the
places, and `scene_observer` sees each thing with the names that the capture follows. The two lists have to hold the
same names. Each name that a row gave has to end on one of the ways, else the check fails. `known_gaps` says which ones the capture leaves out, each with its reason. An anchor leads to a record only
when its floor stands with the record: the record is a row of the map in that very patch, or one building or one model
brings both. The links that have to lead back are the reverse owner edges of the capture, and the World roofs of a
building, which only the pages follow back.

Every member of an `in` row but its digest is compared: the thing, the patch of its anchor, both squares and the box. The
area comes from the capture and from the points of the records, for a building and for an object over all their parts.
What no transform moves has its exact corners, and everything else has the widened box of format 9. Rounded outward to
whole centimetres it has to be the box of the row, and each square that it touches needs one row. The page and the
capture add the same numbers, so there is no margin. The `plant` rows are held against the rectangles of the capture, bit
by bit.

The patch of a floor that stands in a square is the exception. Nobody knows that floor before one of its rows was read, so
the row carries a box that every window touches from which a search finds the patch. `search_area` makes it for the page
writer. The check calculates the same box a second time from the frame, the transform and the cells of the floor in the
map, and never takes it from the page. The row of a floor with a turn has the mark `reach_entry::turned`, and it stands in
the square of the floor too when its box touches that square. `turned_reach` says how much further a window has to look
for these rows alone. `folder_squares` does not do that yet.

The paint margin takes the larger world cell size of the painter and the painted floor. The converter pads only the
paint extents of a building or model before uniting the children's boxes. A paint target with a square of its own
carries a back row to its painter's square when they differ. The reach digest identifies the target cell unit and pose.

What the model of an object brings stands on no page. For these things the owner of the capture has to be the one that
the page writer finds. The first corners of a plant chunk give its exact square, and the names of its layer have to lead
there. The `models` page names what the capture finds in use and what the files of the standing buildings hold. Every
square with a row, a patch or a chunk, and every square that a row of a `reach` page names, has an entry in its region,
and no other square has one.

**The check does not cover the digests on the pages, nor the boxes of the `models` page.** The same functions would make
them a second time and could not find a fault. `worlddata.MapFolderDigests` holds the digests against written answers of
C#.

Rows that no walk visits are transfers, attachments, transforms, roofs, storeys, floors and plants. `link_reader` lists
their names by hand, and `visit_text_names` finds them a second time in the text of the rows by the shape of a member.
A new member with a name is then a difference, before anybody has told the check about it. A member with another shape
is not found that way, so `worlddata.MapFolderLinks` sorts every text member of the type table into names and others.

`check_folder_links` runs this part and the squares alone. A failure of a name or a box has a `link_gap` with the kind
of the row, both names, both squares and a `row_fault`: a thing that only one of the two maps has, a row that is missing
or too much, or another box.

A map in which rows name things that nobody has is refused with all these names at once: `convert_failure::missing` has
every one with its square, and how many there are of each kind. A name that nobody has inside of a building or a model
is only counted, in `converted_folder::missing`, because format 9 opens the map, but a light without its object is
refused there too. Four kinds of rows may outlive what they name and do nothing in format 9: a transform without a row
of its owner, a retired attachment, a transfer without its building and a roof whose object is gone while something
keeps its name. They are carried over, and `converted_folder::resting` counts all but the attachments.

A model, one of its files, a material or the file of a building that is not there is a name without a target too, and so
is the floor of a patch. `from_models` tells the first four from a thing of the map. The set of models that the caller
gives may then be incomplete, and the map may be good. Format 9 stops at some of them, and then the names come from the
rows of the map alone. A name that the model of an object could bring is undecided in that case and only counted.
`convert_failure::cause` says why format 9 stopped.

Without a set of models nobody can say which of them are missing, so that is `unreadable_source` at `models`.

A caller that measures can ask for `convert_work::write_only`. Its answer has no `checked`, which says that nothing was
compared. `write_time` and `check_time` give the time of both parts. A refusal names the row in `kind` and `subject`,
and in `target` the thing that the row names and the map does not have.

The check runs without the limits of a whole expansion, which guard a player. Its time grows with the patches. A floor
of many patches with outlines of one space is the exception: a seat walks all outlines that touch each other, as in
format 9, so the time grows with the objects times these patches. Its memory is charged from the length of the files,
the number of their list elements and `count_map_expansion`, and the old map is gone before the new one is opened.

`check_rooms` runs the check of the editor, `validate_prism_coverage`, over the rooms of the old map: each room with an
outline of its own lies inside of its parent, and no two rooms share a place. Format 9 opens a map that breaks this, and
both maps would be wrong in the same way, so the comparison cannot see it. Such a map is `unreadable_source` with the
outline or the room in `subject` and its parent or the other room in `target`. Whatever saves a map in format 10 has to
call `check_rooms` too. It takes the rooms in groups that touch, because the limits of that check hold for one call: 256
rooms, 262,144 pairs, 1,048,576 looks at a cut piece and as many cuts. A group that reaches one of them, or that needs more than 1 GiB, is
not checked. `convert_folder` then answers `converted_with_unchecked_rooms` and `check_folder` answers
`rooms_not_checked`, each with the number of these rooms in `check_report::unchecked_rooms`. Neither is the type of a
clean answer, so a caller that asks only for that one cannot take the map for a checked one. A budget that is too small
for a group is `over_budget` and never such an answer.

The digests copy the exact bytes of the rows and never write a value again. A plant layer with a number comes from this
format and gets `kemap/foliage-batch/3`.

A window asks a `scene_source`, and its readers do not know the format. `scene_generation` answers for format 9 and
`folder_scene_source` for a map folder. **Two questions are still refused in a folder,** with the operation `FolderScene`
and never answered as if nothing was there: the pose of something that is neither a floor nor a record, and all patches
of a floor of `map.json`. No product uses a folder yet, and `compare_manifest` does not look whether a save ran.

`folder_scene_rows` never loads. What nobody has read is the answer `not_loaded`, with the squares, reach pages or names
that are missing. `folder_scene_loads::settled` loads them and asks again, so a reader sees only complete answers. The
squares of a window come in one go with the first question about a box. Every other square comes when somebody asks for
it, and no ring of squares is read in advance: on three made-up maps every fifth square of such a ring was for nothing.
`found_by` answers what a window finds by the rule of the last search, before the scene reads anything. Format 9 asks its
index, in the window made wider by the longest search of any floor. A folder has no such number. It takes the squares
of the window with everything whose row reaches there, the slots that the search looks at on each floor of `map.json`,
and further out only the rows of turned floors, which have a mark. The rule itself is the same class for both.
`patches_in` names the patches of a floor in some slots, for what views ask for by their slots alone. A folder looks in
the squares that these slots cover, and for a moved floor in its home square. They count like all squares of the window,
so a damaged one ends it. The capture of a square does not know whether the floor above a room of a building is ground of
the map. It keeps every name that no building of the square has, and `scene_slots` leaves out those that are not.
`stored_ground::over` names the records that touch a window in metres of the world, also where no ground lies or only
ground that they do not touch. Format 9 names none. A folder takes the records of the squares under the window and those
that a row names there, and then the shape decides: a wall by the box around its lines, stairs by the box of each thing
that carries them, an opening and the cells of a room by each cell, and a ring by its outline with its transform. Every
view asks it. Before that the scene asks it once for each of its windows, and `scene_lone_records` reads what no patch of
the scene holds, with everything that it names and for its own sake alone: its patch is no ground of the scene, brings no
other record, and nobody searches around it. Every session asks, unless it is opened with `around_patch`. Such a search
covers the whole slot of one patch and is no window.
Every file goes through that class, and it ends a window in one place: a damaged file is `corrupt`, a save that ran is
`stale`, too little room is `capacity_exceeded` with `MaxFolderBytes`, and no memory is `out_of_memory`. From then on
every question gets the same end, because something can have been kept in part. After `end_reading` every load is
refused. Every load also checks the numbers of the squares that it has brought against those of all squares before them,
so a number that stands twice ends the window whoever brings the second one.
Every question can be the first one that has to read, also the one for the roofs when the owners are merged. So nothing
between a question and the end of its window is `noexcept`, and the window ends with the reason of its source.

An empty answer means that the map has nothing there, whatever was read before. A name out of a model stands in no page,
so `row` and `roofs_of` also look for the object at the front of such a name and read it. The name of an object can have
slashes, and another object can have a longer part of the name as its own. So the next one is tried until one really
brings the thing.

A name leads to its square through the `ref` row of a square that has been read, and only without one through the pages
of the names. A window of format 9 gives every storey of the map, and one of a folder only those that its records name.

The density of the plants stands in one file for each layer and region, and a file is read when somebody asks for a chunk
in it. A chunk belongs to the region of its first corner, so a window asks the region beside it too when a plant from
there can reach in. `foliage::density_source` is the interface for both formats. A layer of a folder also has its number
from `map.json`, which decides how a batch is named.

`scene_plants` is the interface for what keeps plants away: the floors on which a chunk can grow, the owners of masks and
rules around it, and the ground that such an owner needs for its seat. Each square of a folder has a
`scene_foliage_metadata` of its own, made by the capture of format 9, and the `plant` rows of the reach pages lead to the
squares from which something reaches in. A layer of format 9 always has all its masks. A folder knows only those of the
squares that it has read, so a plan asks at its end for the layer as its own queries have met it, and the answer does not
depend on what was read before. A mask of a floor of `map.json` stands in the square that it covers, and each counts
alone, so a far mask of the same floor brings nothing.

The kernel counts the samples of a raster from 0. A folder with a layer whose `firstX` or `firstZ` is not 0 opens, and a
window of it is refused with `raster_start`, because its plants would stand in the wrong place.

What touches the patches under a window is looked up for all of them at once. A window that asks for rooms does that
before it chooses its patches, because the record of one patch can put another one into a room. A patch beside the window is read for one
record, and what touches it is looked up only when somebody asks. `folder_scene_rows::around` takes the squares that
the patch covers and the squares whose records have a row there. That finds every wall at the border, because the row of
a record reaches a centimetre over it. Only a floor with a scale above 600 needs a wider box.

`folder_scene_owners` gives each square to the code that captures a whole map, `scene_owner_capture`, as a part of one.
What a part leaves open is answered when somebody asks: an edge into another square through the `ref` and `back` rows, a
light that hangs on an object outside, and the box of a thing without one of its own. A wall, a room, a storey or a floor
without cells has the box of its whole building or object, with every point and every light where it really stands. In
the squares around the building that is the box of its `in` row. In the home square no row has it, so `whole_box` makes
it, which also makes the rows. Format 9 leaves far points and lights outside out of that box. Nothing of a building
without any point is found by a place, only by a name. A roof link stands at its roof, and a roof group comes with its
link or with a room of a building.

`read_squares` lists each square that a window took something from, with the parts in the order of the digests, and
`searched` the rectangles in which it looked. A square that is not there is in no list of squares but in such a
rectangle, because somebody can build there later. Both are filled where a square is handed out and not by the readers.
`files` names every file that the window was made from, with its hash. Only these hashes tell whether a whole window is
still right, because the digests of the squares leave out which building far away gives a house its roof. A page that the
map does not have yet is in the list without a hash, because the first thing that reaches into such a region makes it.

A window of a map folder never says that it holds the whole world. Its status is `complete_for_scope` also in a small
map, where a window of format 9 says `whole_world_complete`, because nobody counts the things of a folder.

A limit of format 9 never stops a window of a folder earlier. One visit of `MaxPageReads` stands for up to 256 patches
of a floor, as many as a page of an index holds.

`worlddata.MapFolderDigests` holds every name against a written answer, seventeen single edits against the kinds that
they may change, the digest of every thing in six public maps, and all digests in the pages of every public map in
`tests/fixtures/map/format-10/`. The answers and the revisions in `docs/design/MAP-FOLDER-FORMAT.md` have to be
the same. `MapSceneFoliageKernelTraceTests` writes the answers of `foliage-batch/3` from the
parts of format 9. `worlddata.MapFolderRead` opens the same maps and changes their pages, `worlddata.MapFolderSquares`
loads their squares, changes the rows and every value of `map.json`, and `worlddata.MapFolderDamage` damages files.
Each expects the fault, the file and the line. `worlddata.MapFolderConvert` converts every public map, compares
every file byte for byte and checks the digest of each patch untouched by footprint relocation. It also accounts for
every format 9 document member, and refuses floors that state another digest than their patches have.
`worlddata.MapFolderConvertFiles` damages a tiled map: a tile that C# refuses is refused with the same reason, and files
that nobody names and digests that nobody compares are counted. `worlddata.MapFolderConvertSeeds` compares all files of 12 seeded
maps with the independent format writer, including a number above 2^43 on its legacy number page.
`worlddata.MapFolderConvertPlants` checks settings-surface masks, the authored product grid,
empty reached regions, and the named plant fan-out refusal.
`worlddata.MapFolderCheck` holds the files of one map against sources with one other row for each kind, moves rows into
other squares, changes the pages of names, numbers and places, and damages files.
`worlddata.MapFolderCheckRooms` converts made-up maps with rooms in right and in wrong places, and one with more touching
rooms than the check takes at once. It counts the steps over maps of three sizes, which have to grow like the rooms.
`worlddata.MapFolderValueSeeds` changes and removes the values of a map one by one. The check has to see a change exactly
when format 9 writes the map in another way.
`worlddata.MapFolderLinks` runs the link check over every small map of `folder-names.tsv` whose pages can be made. For
each map that C# opens and the pages refuse, the list of names that nobody has must hold the refused name and no other.
It also changes the names and boxes of one map and the members of its rows, and each change has to be found with its
squares and its direction. The models of the border map leave a beam on a floor of the map, far away from their object.
A link whose opening lies two squares beside both of its rooms stands on the page of that square, where format 9 finds it.
`worlddata.MapFolderConvertScene` captures made-up maps in format 9 and compares every plant rectangle to the last bit,
for owners of every kind, and every link back between squares, which the link check sees as well. A roof group that only
format 9 shows is named by no link and has no room of a building, and the new map keeps it. The walls of a building
and the ground of a moved floor are found at the same distance in both formats.
`worlddata.MapFolderWriting` writes every file of the same maps again and compares the bytes.
`worlddata.MapFolderForms` checks the form and order of plant and back rows with one damaged row for each rule,
the optional product grid, and the plant owner bindings stored in settings.
`worlddata.MapFolderPlantPages` verifies reverse owner edges, the separate external-roof rows from standing
buildings, the limit of rule checks of a square and the end of the world.
`worlddata.MapFolderSearchBoxes` reads the numbers of the margin from the format text and holds `search_reach` and
`search_area` against them, for small and large cells, turned floors and floors far away. An edge that lies one step of a
float beside a border reaches the square behind it, and the step before does not. 7,200 windows with binary32 edges around
turned and scaled floors show that whoever finds the cells of a patch also meets its box.
`worlddata.MapFolderRecordBorders` ends, begins and turns walls on the borders and in the corners of squares and a hair
beside them, also on a moved and a turned floor. Made-up maps with random walls, strips, openings and links hold the
rows against `incident_rows`: whatever format 9 finds at a patch stands in the square of the patch or has a row there.
A room that fills its square gets no row, and a row whose box does not touch its square is refused.
`worlddata.MapFolderPages` makes every page of these maps from their pieces, compares the bytes
and takes the target of a name away. `MapUnpackedMarkerTraceTests` writes the rows of a building that C# unpacks, and
its marker must keep its place. `worlddata.MapFolderBorder` does the same with a made-up map whose things reach over the
border of two regions: walls on floors outside, things on the floor that a model brings, lines, openings and lights.
`worlddata.MapFolderWindow` opens the same ground in both formats, in the public maps and in a made-up one with many
squares, and compares the floors, patches, records and meshes of every window. Floors without any cell stand only in the
window of format 9.
`worlddata.MapFolderOwners` and `worlddata.MapFolderOwnerSeeds` compare whole windows at every thing of the public maps
and of made-up ones, in their order: objects, records, seats, lights, roofs, the room at points, the triangles of the
ground and the water. Refusals are compared with all their values, and a folder has to open with the limits with which
format 9 just opens. Format 9 has the boxes and the places of a folder there, and each window that it fills otherwise
without them needs one of the known reasons. A run counts what it met of each kind and fails when one was never there.
`worlddata.MapFolderEnds` ends a source at its first, middle and last question of each kind and asks a folder cold.
`MapFolderBorderTraceTests` writes its rows, the points of its things and what format 9 finds in each square.
`MapFolderNameTraceTests` writes more than sixty small maps with a good or a bad name: whether format 9 saves, captures,
shows and resolves each, and what format 10 answers. `worlddata.MapFolderNames` makes the pages of all of them, and of
maps in which the file of a building or of a support holds the name.
`worlddata.MapFolderDense` writes a made-up world of 60 squares, each with 200 objects
and four floors, and lets the writer make its pages. It opens them, loads a window of 42 squares and finds names and
numbers among many pages. `worlddata.MapFolderMemory` compares what is charged with what is allocated and lets every
allocation fail once. It also opens three made-up worlds with 256 to 9,216 squares. Opening reads two files in each of
them, and the same window reads the same files, the same bytes and takes the same memory. Only the rows of the start
page grow, one for each region.

### Tile region read interface v1

[`khaoz/worlddata/tiles_read.hpp`](src/worlddata/include/khaoz/worlddata/tiles_read.hpp)
declares the internal C++ contract alongside the terrain reader in `khaoz/worlddata/read.hpp`.
The [worked reader](tests/test_tiles_contract.cpp) consumes example rows. The generation reads and the checks
that every read makes are in [region_request.cpp](src/worlddata/tiles/region_request.cpp), and the blocks behind
each generation are in [channel_inputs.cpp](src/worlddata/tiles/channel_inputs.cpp). The region read and the reads of the
world description and of the interiors are in [read_products.cpp](src/worlddata/tiles/read_products.cpp). They keep what
they build in the cache of [channel_cache.cpp](src/worlddata/tiles/channel_cache.cpp). The lattice position and the two
triangle rules are in [ground_triangles.cpp](src/worlddata/tiles/ground_triangles.cpp), and the
placement by key is in [placement.cpp](src/worlddata/tiles/placement.cpp). The Height and Ground
channels are built in [height_channel.cpp](src/worlddata/tiles/height_channel.cpp) and
[ground_channel.cpp](src/worlddata/tiles/ground_channel.cpp), the Walk and Reach channels in
[walk_channel.cpp](src/worlddata/tiles/walk_channel.cpp) and
[reach_channel.cpp](src/worlddata/tiles/reach_channel.cpp), the Water and Materials channels in
[water_channel.cpp](src/worlddata/tiles/water_channel.cpp) and
[materials_channel.cpp](src/worlddata/tiles/materials_channel.cpp), and the Objects and Archetypes channels in
[objects_channel.cpp](src/worlddata/tiles/objects_channel.cpp) and
[archetypes_channel.cpp](src/worlddata/tiles/archetypes_channel.cpp). The world description is built in
[world_description.cpp](src/worlddata/tiles/world_description.cpp). The native
[render producers](#producers-area) call this reader for ground and cover and read world interiors for the cut.
[Native tile world reads](../docs/design/TILEWORLD-NATIVE-READS.md) explains the callers, read costs and table rules.

The two channels of [ground cover](#ground-cover) are built in
[cover_channel.cpp](src/worlddata/tiles/cover_channel.cpp) and the rows of [world interiors](#world-interiors) in
[interior_volumes.cpp](src/worlddata/tiles/interior_volumes.cpp). The [indoor fill](#indoor-fill) is in
[interior_fill.cpp](src/worlddata/tiles/interior_fill.cpp).

`read_region_products` takes a single version lease and a request for signed region
`(rx, rz)`, plane, channel mask, expected document lineage and exact catalog binding.
Before any lookup, including a cache hit, the contract requires a complete resident
publication of the right family, lineage and binding. A zero mask or unknown bit is
invalid. A refusal identifies the request, reason and offending block key when present.
An absent plane, missing target, wrong family, wrong lineage, incomplete coverage,
wrong catalog, unreadable region and reentry have distinct reasons.

#### Region requests

`check_region_request` makes the check for the region read and the generation read. The read of the world description runs
the steps from `WrongFamily` to `IncompleteCoverage` in `check_description_request`, and `check_interiors_request` makes
the check of the [interiors](#world-interiors). A refusal returns
`KHAOZ_ERROR_INVALID_ARGUMENT` and fills the record. An empty lease returns `KHAOZ_ERROR_STALE_HANDLE` and leaves the
record empty. Each step runs only when the ones before it pass:

| Reason | Refused when | Key |
| --- | --- | --- |
| `InvalidMask` | The mask is zero or has an unknown bit. | None |
| `WrongFamily` | The version holds no tile world. | None |
| `WrongLineage` | It belongs to another document. | None |
| `IncompleteCoverage` | The publication has a gap, or a block contradicts its residents, their order, its unloaded regions or its stray objects. | The region with the gap, or the block. A gap of the whole publication has none. |
| `WrongCatalog` | No catalog is selected, or not the expected one. This holds for every mask, also for one without a catalog channel. | None |
| `AbsentPlane` | The world has no such plane. | None |
| `MissingTarget` | The region is unloaded or absent. | The requested region |
| `ManagedOnlyInputs` | A Cover bit is set and a [setting](#what-refuses-a-batch) stops the whole batch. | The geometry or the foliage block |
| `ManagedOnlyInputs` | A region that a requested channel reads is unreadable. | The first such region |

The first row that applies gives the reason and the key, so a foliage layer that stops the batch comes before an
unreadable region.

The region reader uses `ManagedOnlyInputs` for inputs outside its contract. A resident region is readable for a
channel when all of these hold:

- It holds plane zero and the requested plane.
- Each layer that the channel reads on the requested plane is absent or has at least 4,096 values. So are the heights
  of plane zero, if the channel reads heights.

For a Cover bit, the planes of all foliage layers take the place of the requested one, and all six tile layers of those
planes count.

The region and generation reads check this before any build, for every region that a requested channel depends on.
If one is not readable, the whole read is refused with the key of the first such region by signed `rx`, then `rz`.
So one bad region never hides behind a partial result, and nothing of that read is cached. Public document queries
also refuse a region plane-count mismatch during hand-over. Set `PlaneCount` before adding regions.

`KHAOZ_OK` means every requested slot in the caller's fixed `tile_region_products` aggregate
is filled and the refusal reason is `None`. A semantic refusal returns
`KHAOZ_ERROR_INVALID_ARGUMENT` with `reason` set. Every other status is a transport failure
with a default `region_read_refusal`, so its reason is `None`: `KHAOZ_ERROR_STALE_HANDLE`
for an empty lease, `KHAOZ_ERROR_WRONG_OWNER` for a cache already bound to another document,
`KHAOZ_ERROR_OUT_OF_MEMORY` for a failed allocation and `KHAOZ_ERROR_INTERNAL` for a builder that meets a value
the check should have refused. Every status other than `KHAOZ_OK` leaves all slots empty, even when only one channel
failed to build. The tiles C exports instead report a semantic refusal as `KHAOZ_OK` with a presence flag. This reader
is internal C++ and follows the terrain reader `read_chunk_samples`, so a caller that checks only the status never
reads an empty slot.

`read_region_generations` takes the same admission and refusals as `read_region_products`. It
builds and allocates nothing and returns the generation each built channel would carry. A
masked-out channel is zero. A requested channel never is, because every channel reads the
header or the catalog. Every status other than `KHAOZ_OK` leaves all generations zero. To learn
whether packed rows are still current, compare for equality with the generations they were
packed from, for the same lineage, region and plane. A channel's generation does not depend on
which other channels the mask asks for, so generations read with different masks compare.

#### Generations

The generation of a channel is the newest change of the blocks that its rows rest on. A removed block counts with its
removal, and one that never existed counts as zero. `inputs_of` gives the list for the stamp and the request check of a
channel, and Reach searches the regions of that list. The other builders sample through kernels of their own, which have
to stay inside it:

| Channel | Blocks |
| --- | --- |
| Height | Geometry, region and source blocks of the ring. The source tells an unloaded region from an absent one. |
| Ground | Geometry, region blocks of the ring |
| Water | Geometry, catalog, region blocks of the requested region and of the centre, east, north, northeast and northwest of the ring |
| Materials, Archetypes | Catalog |
| Cover, CoverFlat | Geometry, catalog, the foliage and strays blocks, region blocks of the ring when no object or door clearance from outside it can reach the region, otherwise every region block |
| Walk, Objects | Geometry, catalog, region blocks of the ring when near, otherwise every region block |
| Reach | Geometry, catalog, the strays block, region blocks of the ring when near, otherwise every region block |
| World description | Geometry, order, every source block |
| World interiors | Geometry, catalog, order, every region block |

The **ring** is the requested region and the regions of the tiles at -1, 0 and 64 from its origin on both axes. Halos and
fallback steps end inside them. The steps wrap like the kernels do, so at the ends of the coordinate range the ring holds
the other end of the world. A region whose origin wraps onto another one lists itself and the regions around that origin.
Water needs no region to the west or south, because its rim starts at its own tiles. Only the northwest corner looks west,
into the northwest region, while the north one is missing.

The height under an object is sampled at its anchor in float world coordinates, which far from zero round by whole
regions. A deck can also be longer than a region. So for Walk, Objects and Reach the ring is enough only when a request is
**near**:

- Both region coordinates are within 32,768 of zero, and the version is compact.
- For Walk and Objects, the requested region holds no stray object. For Reach, no region does.

Then a sampled tile is at most one off, and with the west and south fallback it lies at most 62 tiles before the
region and 61 past it. A deck reaches no further. The limit of 4,096 tiles that the public walk queries put on their
search plays no part here.

Cover has [a bound of its own](#the-bound-of-cover).

Whether a request is near depends only on its coordinates and on blocks that are in both lists. So when two versions use
different lists, one of the shared blocks changed between them, and rows that differ always have different generations.
Anything else that chooses a list would need a new proof.

#### The product cache

One `tile_product_cache` serves one document. The first read that passes the check binds it, and a refused one does not. It
holds the newest product of each channel for each region and plane that was read from a published version, under the key
exactly as it was asked. So
a region key whose origin wraps has products of its own. Cover and CoverFlat have one product for all planes of a region.
Materials, Archetypes, the world description and the interiors have one product each for the whole cache. Nothing else
limits it, and a region that unloads keeps its products until `retire`. For one region and plane Height takes about
0.5 MB. Ground takes about 0.7 MB when every cell is drawn without a cut, and up to 1.4 MB when every cell has one. A
batch takes 44 bytes for each plant.

The generation is the whole stamp of a product, because it changes whenever a row does. So after an edit elsewhere the new
version finds the same object again. A product of an older version is found as long as somebody holds it. When it is gone, a
read of that version builds it again, and the result never replaces the newer product.

A read that finds everything still makes the whole request check. After that it costs one generation and one lookup under a
lock for each requested channel, and it allocates nothing. The first read of a new version also proves the facts that the
version then remembers.

A refused read builds nothing. A read that fails in one channel returns no slot and leaves no entry for that channel, so the
next read tries again. The channels are built in the order of their mask bits, and those before the failed one stay.

Reads on several threads share their builds, in [product_flight.cpp](src/worlddata/store/product_flight.cpp). A read takes
its channels one by one. It looks for the finished product, then waits for a running build of the same channel, region,
plane and version, and otherwise builds. So two reads share exactly the channels that both ask for, and reads of one batch
from two planes share it too. Reads of two versions never wait for each other. A running build is found by its key,
product type and version, as the cache tells products apart by key and type, so a reader never gets a product of another
type. When both build a channel with the same generation, the cache keeps one of the two products. A read never waits
while a build of its own runs, so two reads cannot wait for each other either.

A read that waits gets the same product, or the status of the failed build. It never gets a refusal from another read,
because it has passed its own check before. The text of an error stays on the thread that built. After a failure the next
read builds again.

A read from inside a build could wait for itself, or two builds for each other when each reads the other's cache. So a
thread that builds for any tile cache is refused with `ReentrantRead`, after its own check and before any lookup. The builders
read no cache, so this guards against a mistake.

#### Products and rows

Each requested slot independently retains an immutable channel and all storage behind
its spans. Disabled slots are empty. Keep the handle while using any row or text.
Destroying the document leaves retained handles valid. Products never own a version. The
reader contract allows no callbacks or steady-state allocation. Use each channel's
generation for reuse. Stamp every inspected block, including selectors, competing owners,
never-present inputs and removal tombstones. Change sets distinguish removal from
modification and residency from edits.

`tile_product_cache::retire` is `noexcept` and may run on any thread, beside reads and other
retires. It drops only the cache's own reference to the masked channels of that region and
plane, and never touches a held handle. A later read on the same lease rebuilds the same rows
with the same generation. Unknown bits do nothing. A build that runs at that moment finishes for its callers and is not
kept. A read that is under way can still build its remaining channels afterwards, and the cache keeps those. To empty a
region, retire it after its last read has returned.

Materials and Archetypes are whole-catalog channels. For one catalog binding every request returns the same shared
product, whichever region and plane it names. `retire` names no binding, so either bit drops that channel's products
of every binding for every region.

Cover and CoverFlat belong to a region and to no plane. `retire` drops the region's batch whichever plane it names.

A region covers 64 by 64 tiles. Its signed integer tile origin and float32 metres per
tile define the local frame. East is +X, up is +Y and north is negative world Z.
Subtract origins in widened integer arithmetic before float conversion and scaling.
`lattice_position` wraps that difference to 32 bits instead, as the managed read does. Only an
offset outside the signed 32-bit range differs.
Keep Y absolute in metres. Use corners directly and average the two endpoint positions
for an edge midpoint. For a distant anchor add half the rotated footprint to the raw
tile delta before scaling. Legacy world-space queries retain their own arithmetic.

Height and Ground carry a halo around the region, one corner wide for Height and two cells
wide for Ground. Both index with `(z+halo)*stride+x+halo`, using the channel's own constants. At the
ends of the signed 32-bit tile range they differ, as the managed reads do. A Ground halo cell past the
end has every field zero. Every corner is read at its wrapped tile, so a Height halo corner past the end,
or the far corner of the last Ground cell, comes from the other end of the world. A region key whose
origin wraps reads the tiles of the wrapped origin.

Water has the rows of [`khaoz_tiles_read_water`](src/worlddata/tiles/water_bodies.hpp) and adds the origin. It has no
halo, because its rectangles end at the edge of the region. So a pool across a seam is a body in both regions, each with
its own surface. The rim is read at wrapped corners, so at the ends of the tile range it can come from the other end of the
world, like a corner of Height. Rectangles are in world tiles, so subtract the origin, which is the wrapped one for a region
key that wraps. A region without water gives a channel without rows, not a failure.

Materials has one row for each entry of the catalog and depends on no region or plane. The values are those of the record
after its live edits, and nothing is filled in:

- An absent scalar has the value zero. Look at `present` and take the default of the reader, such as the 40 and 55 degrees
  of `GroundMaterialSteep`, because a stored zero is another value.
- `has_feather` and `has_steep` say that the record exists, also when it holds no value. Then its scalars are absent. Without
  a steep record `steep_material_key` is zero, which no material has.
- A null text is absent and an empty one is present. Text that is not well formed keeps its units, as the managed string
  does, so a reader must expect a lone surrogate.
- `kind` and `tiling` can be numbers outside their enum, because an edit is not validated. Only `material_kind::water` is
  water.
- An empty catalog gives a channel without rows.

Objects has one row for each object that the region stores on the plane, with its values as they are stored:

- `object_slot` counts over all planes. The same slot names the same object in Objects, Walk and Reach.
- A key that resolves to nothing keeps its row with a clear placement. An unknown key and an empty one are present, and a
  null one is absent.
- `raw_rotation` can be negative or above 3. The turned footprint and the yaw of the placement already contain it.
- An object can stand outside the region that stores it, and its row stays with that region. Its anchor does not tell. It
  can lie inside the 64 tiles then, and outside them for an object that stands inside with a large footprint. A region key
  whose origin wraps measures from the wrapped tile.

Archetypes depends on no region or plane. Its rows hold the values of each record after its live edits:

- `key` is the lookup key. An edit can change the id of the record, and no object finds the archetype by that id, so the
  row leaves it out.
- The order of UTF-16 units is not the one of UTF-8 bytes or code points. A surrogate pair comes before U+E000 to U+FFFF.
- A side of the footprint can be zero or negative, and `collision` can be a number outside its enum, because an edit is not
  validated and the managed code does not clamp them.
- The tag ranges follow each other in the order of the rows. A row without tags has the offset where the next ones start.
- An empty catalog gives a channel without rows.

| Mask | Rows and indexing |
| --- | --- |
| Height 1 | 67 by 67 corners from -1 through 65, core 0 through 64. Read `(z+1)*67+x+1` for a corner or axial normal tap. Legacy height uses signed 16-bit centimetres and float32 metres. Strict availability distinguishes a resolved owner, a missing owner and a known unloaded blocker. Preserve source plane, source centimetres, authorship and up to four unique inspected regions in owner, west, south, southwest order. `blocking_owner` is meaningful only when availability is `Missing` or `KnownUnloaded`. A miss names the primary owner unless a known unloaded candidate blocked the search. |
| Ground 2 | 68 by 68 cells from -2 through 65, core 0 through 63, at `(z+2)*68+x+2`. Underlay and overlay are lookup keys. Keep settings, authored shape, raw rotation, effective cut, split and drawability. Slice the triangle span by element offset and count. Each triangle has ordered A/B/C lattice labels and local positions, overlay flag, source world tile and ordinal. Request a neighbour on the same lease for taps past either halo. |
| Walk 4 | One row per source region, plane, anchor object and surface slot, with a signed 64-bit object id, archetype lookup key, anchor world tile, rotated dimensions in tiles, mesh bounds, region-local and legacy world anchors, anchor Y, local height and absolute top in metres, yaw cosine and sine, roof and validity. |
| Reach 8 | Unique references to `(rx, rz, plane, object_slot, surface_slot)`, sorted ascending by that tuple with signed coordinates. Invalid Walk rows never appear. Resolve Walk on the same lease and deduplicate that tuple across windows. An overhanging deck belongs to its source. The [box](#reach-sources) around the turned deck decides, edges included, so a deck can be listed that only comes close. |
| Water 16 | Each region-clipped body carries absolute float32 surface Y in metres and a rectangle offset and count in elements. Signed world-tile rectangles use x, z, width and height with exclusive far edges. Bodies and rectangles keep the managed discovery and row scan order. Stamp drawable ground, underlay material and every rim tap across seams. |
| Materials 32 | The whole effective catalog. Rows sorted by lookup key for binary search. The editable record id is separate. Rows carry kind, name, color, texture paths, source name and file provenance, scale, relief, feather, anti-tiling, steep companion and threshold presence. `steep_material_key` is a lookup key in the same channel, never a record id. `texture_repeats_per_metre` counts texture repeats per world metre and is unrelated to `tile_origin.metres_per_tile`. Catalog value edits leave id-only Ground reusable. |
| Objects 64 | One row per object of the requested plane in slot order, objects whose key does not resolve included. `object_slot` counts as in Walk. A row without an archetype has `placement.resolved` false and keeps its slot, id, key, tile and raw rotation. Other placements are those of [`place_object`](#placement-by-archetype-key) for the object's own key, and `origin` is the one their anchors were scaled with. Tags, the solid flag and door clearance are not in the row. They belong to ground cover placement, which reads the managed document. The generation changes with the catalog, the scale and every corner height that an anchor was sampled from. Under a large footprint those corners can lie in a neighbouring or diagonal region. |
| Archetypes 128 | One row per key that an object can resolve, sorted by the UTF-16 units of the key. An empty key can never resolve, so its row is left out. A catalog with a null lookup key is [refused before it is copied](../KhaozEngine.TileWorld/TileCatalogRows.cs). `size_x` and `size_z` are the footprint in tiles before any turn. Slice `tags` by element offset and count. A missing tag list and an empty one both give `tag_count` zero. A null tag inside a list keeps its element with `present` false. |
| Cover 256, CoverFlat 512 | One batch per region over the foliage layers of the whole document, with smooth or with flat ground normals. Instances, layers and model keys are described under [ground cover](#ground-cover). |

#### Ground cells and triangles

`settings` holds the `tile_setting` bits. `authored_shape` and `effective_cut` are raw
`tile_cut` bytes, and an unknown value draws as `Full`. Only the low two bits of
`raw_rotation` turn the cut. A cell without an overlay has a `Full` effective cut, while an
authored diagonal half still forces its split.

`split_sw_ne` and `triangulate` apply those rules to plain values and need no snapshot. The
split takes the authored shape. A `DiagonalHalf` gets its diagonal from the authored rotation,
and every other shape gets it from the corner heights. The cut passed to `triangulate` is the
authored shape when the cell has an overlay key, otherwise `Full`. It fills the slots from the
first, in `ordinal` order, and returns how many of the four it wrote. The rest keep their values.

A cell is `drawable` when it has an underlay and `NoDraw` is not set. Every drawable cell owns
triangles, halo cells included, because an overlay's feathered edge reads its neighbours'
triangles. A feathered core cell walks its neighbours and each neighbour edge probes just past
it, so Ground needs the second halo cell. A Ground cell in an absent or unloaded region has
every field zero, so its underlay is 0 and it is not drawable. Cell ranges are contiguous,
never overlap and follow cell index order. A region mesh walks the core cells 0 to 63 on each
axis and must not draw the whole span, which would repeat the neighbours' ground. `ordinal`
counts from zero within its cell. Triangles wind counterclockwise seen from above.

A cell with no underlay or with `NoDraw` set has zero triangle count and offset, and zero cut
and split. Its lookup keys, settings, authored shape and raw rotation keep their stored values,
because NoDraw ground still tints its neighbours.

The triangle's overlay flag is the raw triangulation flag, and a `Full` cut sets it on both
triangles even without an overlay. A triangle paints the overlay only when `cell.overlay` is
not zero and its flag is set. Otherwise it paints ground from the underlay. There the managed
mesher blends the materials of the tile's four corners, so the cell's own underlay is not its full
look. See the [mesher](src/render/producers/tile_ground_mesher.cpp) and
[corner material](src/render/producers/tile_ground_source.cpp) sources.

#### Walk rows and frames

A resident object on the requested plane whose archetype resolves and has at least one surface
slot emits one row per slot, null slots included. No other object emits a row. `object_slot`
indexes the region's complete object list over all planes and `surface_slot` indexes the
archetype's list. Rows ascend by `(object_slot, surface_slot)`. `valid` is true when the slot
is not null and `mesh_min <= mesh_max` holds on both axes. An invalid row defines `source`,
`object_id`, `archetype_key`, `anchor_tile` and the rotated footprint, and every other field is
zero. Stamp all anchor height samples even outside reach.

`anchor_local_x` and `anchor_local_z` are the anchor in region-local metres. `mesh_min_x`,
`mesh_max_x`, `mesh_min_z` and `mesh_max_z` are mesh-local metres about the anchor, before yaw,
with a null extent already resolved from the unrotated footprint. With `(dx, dz)` the
region-local offset from the anchor:

- Region to mesh: `x = dx*cos - dz*sin`, `z = dx*sin + dz*cos`.
- Mesh to region: `dx = x*cos + z*sin`, `dz = -x*sin + z*cos`.

Edges are inclusive. Quarter turns use exact axes, and one turn is `cos 0, sin -1`.
`legacy_world_x` and `legacy_world_z` are float32 world metres, as a height query
measures them. They lose precision far from the origin, so never place anything with them.

The [builder](src/worlddata/tiles/walk_channel.cpp) keeps the rows of `khaoz_tiles_read_walk_rows` as they are and adds the
origin. A region key whose origin wraps measures its local anchors from the wrapped tile.

#### World map surface

`khaoz_tiles_open_map_surface` takes a catalog-bound lease on the source's owner thread.
The returned handle holds the version and caches water surfaces for the life of that source.
`khaoz_tiles_read_map_surface` can sample the held version concurrently after the original
lease and document are released. A read covers the caller's stride-aligned grid in south-to-north
row order. It returns a material key, the four-corner mean height and the water surface per cell.
The caller resolves colours through its own palette. A void cell has material `UINT32_MAX` and
NaN heights. A dry cell has a NaN water surface. The cell buffer must match the grid size and
stays intact if the grid or a sampled value is refused.

Validated live rows let the sampler read each span directly within its region. At unit stride the
next row reuses the upper corner heights from the preceding row. Other versions retain the
individual checked reads and their outcomes.

#### World identity

`khaoz_tiles_hash_manifest_regions` composes the scheme 2 terrain identity from a supplied
header and region hashes. A held version optionally adds the foliage identity for a saved world.
Only the supplied hashes count toward the terrain identity. The call sorts by row and then column,
keeps input order for repeated keys and reports the first missing or repeated hash.

#### Reach sources

The [builder](src/worlddata/tiles/reach_channel.cpp) looks for decks in the regions that `inputs_of` lists for the stamp,
and nowhere else. It reads no height. The request check lets Reach pass over a short height layer, and the stamp leaves out
the ground under an anchor beyond the ring.

A deck touches the region when the box around the turned deck does. The box is in tiles from the origin of the requested
region, in doubles. Its centre is the anchor tile minus that origin plus half the turned footprint, and its sides are the
smallest and the largest offset of the four turned corners on each axis. Each offset goes outward by one double before it
is added to the centre. Rounding can put it that far off, which is up to 2.4e-7 tiles for an anchor at the other end of the
world. The box touches when it meets 0 to 64 on both axes, edges included.

- A deck turned by an odd angle can be listed for a region that only its box meets. A deck that meets the region is never
  left out. Test the row itself where that matters.
- An extent can be infinite, and then the deck has no end on that side. Square to its direction it keeps its own width.
- The world has ends here. Anchor tile and origin are subtracted in 64 bits and never wrap, so a deck on the last tile of
  the world is not next to the first one.
- Only the origin wraps. A region key whose origin wraps onto another region lists the same decks as that one.
- Two regions can hold objects with the same id, so a deck is named by its source and never by the id.

#### Placement by archetype key

`place_object` places one archetype of the version's catalog on a tile. The caller passes the key, not
an object, so a renderer that draws an override passes the key of the override. The footprint, the
anchor and its height then follow that archetype. Keys compare by ordinal, and an empty key resolves
to nothing. An unresolved key gives a clear row.

`anchor_local_x` and `anchor_local_z` are metres from the tile origin of the request, scaled by its
`metres_per_tile`. `anchor_y` is the absolute ground height in metres under the middle of the turned
footprint. `yaw_radians` is unsnapped, with one quarter turn at minus half pi. Its cosine and sine
are the pair of the walk formulas above, but a walk row snaps them for a quarter turn.

The function throws `std::out_of_range` when a resolved archetype stands on a plane that the document
or a sampled region lacks, or over heights that end early.

#### Ground cover

`Cover` is the batch of a view with `SmoothNormals` and `CoverFlat` the one of a view without. The option changes
`normal` and, through the root offset of a layer, `position`. All other values, the number of rows and their order are
the same.

- **One batch per region.** Layers of different planes can alternate in the document, and the managed view draws them
  as one batch in that order. So a batch holds every layer, whichever plane the request names. The plane only has to
  exist, or the read is refused with `AbsentPlane` as for every other bit. Every plane gives the same shared product
  and the same generation. Ask once per region: a reader that asks per plane draws the batch once per plane.
- **Equal generations.** Both channels rest on the same blocks, so in one version their generations are equal. Tell
  them apart by the bit and never by the generation.
- **Foliage is one block.** An edit of any layer, its density included, changes the cover generation of every region.
- **All objects count.** The rows are those of the direct managed build, which sees every object. The captured build of
  a background view cuts footprints one tile outside the region. The two can differ for a plant whose position rounds
  onto the tile past the edge.

| Table | How a reader finds its rows | Empty |
| --- | --- | --- |
| `instances` | In the order of the document. The rows of one layer are its `instance_offset` and `instance_count`. | A region without cover |
| `layers` | By the `layer` of an instance, which is also its number in `TileWorldDocument.FoliageLayers`. A layer without an instance here keeps its row, with the offset where the next ones start. | A document without foliage layers |
| `models` | By the `model` of an instance, which counts over the whole table. The models of one layer are its `model_offset` and `model_count`, in the layer's own order. A layer always has one. | A document without foliage layers |

Offsets count elements. An empty batch is a channel without rows and not a failure.

Inside a layer the rows keep the scan order of `GroundCoverDistribution`, lattice Z and then X. They are not sorted by
`thinning_rank`. So a reader that thins skips each row whose rank is not below its limit, and does not stop at the
first one.

| Column | Reader |
| --- | --- |
| `position` | The distance of the [thinning](../KhaozEngine.Terrain.Render3D/GroundCoverRenderer.cs), the bounds of a batch, the matrix |
| `normal`, `scale`, `yaw_radians` | The matrix. The normal has unit length and points up, the scale is uniform and positive, and the yaw is from 0 up to one turn. |
| `thinning_rank` | Quality and distance thinning |
| `model` | Mesh parts, motion and shadow of the model. A key that the catalog lacks keeps its rows, and nothing is drawn for them. |
| `layer`, `instance_offset`, `instance_count` | A walk over one layer, and whether it is empty here |
| `model_offset`, `model_count` | Which layer a model belongs to. Equal keys have equal ranges, so a model that two layers share is bound once. |

A layer's id, plane, density, spacing, scale range, root offset, allowed underlays, exclusions, door clearance and
edge fade are not in the table. Their effect is in the rows. Today's view reads the plane, the clearance and two of the
exclusions again only to mark regions dirty, which the generation replaces.

**Positions are float32 world metres,** unlike the rows of the other channels, because the managed distribution
computes its lattice, its jitter and the thinning distance there. Do not add the origin of the region. Far from zero
they are as coarse as the managed ones. The root offset moves a position along the normal, so it can lie just outside
the region.

##### Cover builder

[cover_channel.cpp](src/worlddata/tiles/cover_channel.cpp) builds the batch of one region in the order of
`GroundCoverDistribution.Run`: for each layer the area, the lattice, then the candidates by lattice Z and X.
[cover_settings.cpp](src/worlddata/tiles/cover_settings.cpp) holds the limits of the settings and of the lattice, and
[cover_transform.cpp](src/worlddata/tiles/cover_transform.cpp) makes the matrix of a row. The builder makes no request
check. A value that it meets and cannot use gives a failed outcome and no batch. It does not look for the others that
the check refuses, such as a short layer in a region that the batch does not rest on. Both channels are the same
build with another normal.

A region has one object pass for all its layers. The key of a model is stored once for a whole batch, so a reader that
finds a batch in the cache copies no text.

##### The bound of Cover

The ring is enough for a batch when an object outside it can take no plant from the region. The bound that Walk, Objects
and Reach use does not say that. It counts half of a footprint, because it asks how far the anchor in the middle is off,
while a solid or a roof reaches in with its whole length. A solid of 100 by 1 tiles that starts two regions away covers
tiles of the region, although that bound calls it near. So Cover asks for all of these:

- The tile size and every door clearance is finite, and the tile size is from 0.001 to 1,000 metres. A batch of cover
  itself [starts at 0.01 metres](#what-refuses-a-batch).
- Both region coordinates are within 32,768 of zero.
- No region holds a stray object.
- The longest side of any archetype is at most 62 tiles, and half of it plus the largest door clearance in tiles is at
  most 62.

An object outside the ring starts at least 65 tiles before the region or 64 past its end, and a sample looks at most two
tiles past the edges. All of this rests on the geometry, the catalog, the foliage and the strays block, which both lists
name.

##### Cover kernels

[cover_objects.cpp](src/worlddata/tiles/cover_objects.cpp) looks once at the objects of the regions that the caller
names. For each plane with a layer it keeps the tiles under solid objects, the tiles under a roof on a higher plane and
the doors that come closer to the region than the largest clearance on that plane. Any other door takes no plant, and
without this cut each sample would measure to every door of the world.

An object far away is left out by its anchor, before the search for its archetype by text. That search would take most of
the time of a batch when every region counts. The anchor has to be more than the longest side of any archetype, the
largest clearance and two spare tiles away from the window that the samples look at. The distance counts around the ends
of the world, as the window does. World metres are floats, so the middle of a door is off by up to one tile in each 2^22
from zero. The distance grows with that, by one tile in each 2^20. For a region within 16,000 of zero that adds nothing,
as long as the clearance is not thousands of tiles.

[cover_surface.cpp](src/worlddata/tiles/cover_surface.cpp) samples one layer at one point: height, smooth or flat normal,
density and the first rule that took the density. Both follow
[`TileFoliageSurface`](../KhaozEngine.TileWorld.Render3D/TileFoliageSurface.cs) over every object, not the object index
of the renderer.

There are two rules for whether the overlay of a tile covers a point, and both stay, because the managed surface has
both:

- **Under the point** the drawn triangles decide. A tile without an overlay counts as whole, and a point that is off a
  triangle by at most 0.00001 of its size still belongs to it. Height and normal come from the same triangle.
- **For the edge fade** the middle of each neighbour decides, and only a neighbour with an overlay is asked. That rule
  measures the distance from an edge as a cross product with a tolerance of 0.000001.

One rule for both would change the material of points on a cut, or fade toward other neighbours.

**The plants of a build share what they read.** Several plants stand on one tile, so one
[sampler](src/worlddata/tiles/cover_surface.hpp) takes all samples of a build and ends with it. It keeps two things:

- The cut of a tile with the heights of its corners.
- The finished smooth normal of a corner, which up to four tiles share. A flat normal reads none.

Each is read when a plant first needs it and in the order of a sample on its own. So a value that no plant asks for
cannot refuse a batch, and the first one that fails names the refusal. The blend between the corners belongs to one
plant and is not kept. The neighbours of the fade are not kept either, because their rule cuts a tile another way.

There are 256 slots for each of the two, 64 columns by 4 rows, and 20 KB together. The scan goes along the region
row by row, so it comes back to most tiles before another one takes their slot. The first and the last column of
corners take each other's slot, and each layer reads its tiles again. The key of a slot is the whole coordinate of the
tile with its plane, so a lost slot costs one more read and never gives another value. A tile past the edge of the
region needs no rule of its own.

The tiles of an object pass are not the 64 by 64 of the region. A sample can lie on the north edge, and world metres are
float, so with 1.2 m tiles the west edge of region 15 falls on the tile before it. The pass covers each tile that a
point of the region can fall on, and one more to every side for the fade.

The caller promises three things:

- The view has its catalog, no layer is null, and the [checks of a batch](#what-refuses-a-batch) have passed. The kernels
  do not check settings again.
- A sample lies in the region of its object pass, on the plane of its layer.
- The named regions hold every object that reaches a tile of the pass. For a region with `rx` and `rz` within 131,072 of
  zero, these tiles lie at most two past its edges. Farther out float edges can lie hundreds of tiles off, and only the
  whole world is a safe list. An unloaded or absent region in the list is skipped.

A sample fails only outside the tiles of the world, where the managed one throws too. The
sample allocates nothing.

##### Instance matrix

`cover_transform` scales, turns about Y, tilts the Y axis onto the normal and moves to the position, for row vectors.
It has to equal `SurfaceTransform` of the [managed evaluator](../KhaozEngine.Terrain/GroundCoverCandidateEvaluator.cs)
in every bit. Both take the portable sine and cosine and add the terms of each product with exact fused steps on every
processor. The cross products and the normalisation of the two side axes stay plain, as in .NET.

Most factors of the three products are zero or one. Without them six fused sums are left, and each element adds a
positive zero, because the whole product gives no negative one. A factor of zero counts for nothing only beside a finite
number. The settings let the largest float through as a scale, which can overflow in the matrix. So a row whose matrix
is not finite takes the whole product.

##### What refuses a batch

The managed build throws at the first bad layer and then has no cover for the region. So one bad layer refuses the
whole batch, before a generation or a finished product is returned. The checks run in this order:

1. The tile size is outside 0.01 to 1,000 metres. The key is the geometry block. This is stricter than the managed
   build. On smaller tiles it throws only for some points of very steep ground, where the smooth normal between three
   corners points down. A sample may lie 0.00001 outside its triangle, so an upright corner can weigh against two that
   are almost level with the ground. From 1 cm on no height of the format is steep enough for that.
2. A layer has a setting that the constructor of [`TileFoliageLayer`](../KhaozEngine.TileWorld/TileFoliageLayer.cs)
   refuses, it stands on a plane that the world lacks, or its lattice over the region leaves the signed 32-bit
   addresses or has more than 4,000,000 of them. The key is the foliage block. A live patch takes the settings as they
   come, a density of the wrong length included, so this check cannot rely on the publisher. The edges of the region are
   taken in float32 metres, as the managed build does. When two opposite ones round to the same value, the batch is
   empty and the addresses are not checked. The last region on an axis, whose far edge leaves the signed 32-bit range,
   is refused here too.
3. A region is unreadable: a tile layer has fewer than 4,096 values on plane zero (heights only) or on the plane of a
   foliage layer (all six), in any region the generation follows. That is the ring, or every region when the ring is
   not enough.

A document without foliage layers has an empty batch, and none of these three can refuse it. An object footprint is
measured in 64 bits, so one that ends past the last tile is cut there, while the managed rectangle throws.

#### World interiors

`read_world_interiors` returns what the C# reference `TileWorldInteriors.Collect` derives from the document, for the
whole world. It
knows no window and no mesh, because both belong to the renderer. It is no channel of a region, since an empty world
has no region to ask for. Such a world gives a product without rows. `read_world_interiors_generation` returns the
generation without a build, as `read_region_generations` does.

Both use the statuses and the refusal type of the region reads, so a renderer has one path for all of them. The
`request` in a refusal holds the expected lineage and binding, and its other fields are zero. The checks run in this
order, and the first that applies wins:

| Reason | Refused when | Key |
| --- | --- | --- |
| `WrongFamily`, `WrongLineage` | As for a region | None |
| `IncompleteCoverage` | As for a region | The region or the block |
| `WrongCatalog` | As for a region | None |
| `ManagedOnlyInputs` | The tile size is outside 0.001 to 1,000 metres. | The geometry block |
| `ManagedOnlyInputs` | A region lacks a plane of the world, has a height layer with fewer than 4,096 values or a settings layer with any other number than 4,096, or stores a roof on a plane that the world lacks. | The first such region |

Settings are stricter than for a region, because the C# reference walks the whole layer. It puts surplus values
on the tiles north of the region. The limits of the tile size are those of [the bound of Cover](#the-bound-of-cover),
and the reference has none.

| Table | Order and how a reader finds its rows | Empty |
| --- | --- | --- |
| `volumes` | By z, then x of the first tile of each rectangle | No indoor tile that is safe |
| `roof_references` | `roof_offset` and `roof_count` of a volume, in the order of the volumes. Each value is an element of `roofs`. | No volume has a roof. A volume without one has the count zero. |
| `roofs` | By object id, equal ids in the order of the document. Roofs that no volume names are in it, because an unreadable one is still reported. | No object resolves to a roof |
| `unsafe_walls` | One row per wall object that takes its tile out of the interior, ordered as the roofs. Two walls on a tile are two rows. | Every wall is safe |

- `tiles` and the footprint of a roof are world tiles. The footprint starts at `anchor_tile`, and its size can be zero
  or negative, because a live edit is not validated. Add far edges up in 64 bits.
- `sides` are the same edges in world metres on the lattice of the cells. World Z is the negated tile Z, so `north_z`
  is the smaller one. Use them for outlines and for the touch test. A tile times the tile size is another float for
  sizes such as 1.2 m. A footprint with a negative size keeps its raw edges, so its `west_x` or `north_z` is the greater
  one, and the touch test takes them like that.
- `cell_metres` is the largest cell of at most 25 cm that divides the tile size. A window takes it as its cell size.
- A volume runs from `lowest_plane` through `top_plane`. `ceiling_y_metres` can be below `floor_y_metres`, when an
  authored upper plane dips under the lower one.
- `archetype_key` is what the object stores. `archetype_id` is the id inside the record that the key resolves to. A
  live edit can make them differ, and an edited id can be null, which is absent. `mesh` can be absent or empty, and
  both mean no mesh. Equal texts share a range, whichever rows name them.
- `local_to_world` is `TileObjectPlacement.LocalToWorld` bit for bit, in float32 world metres.

A held handle keeps its rows and text after the lease, the cache and the document are gone. The cache keeps only the
newest interiors of its document, so `retire` has no bit for them.

##### The interiors builder

[interior_volumes.cpp](src/worlddata/tiles/interior_volumes.cpp) looks at the whole world once. It makes no request check, so
its caller has to. `interiors_generation` is its stamp.

The check looks at every region, because the readable regions of a [region request](#region-requests) prove less: they
may have surplus settings and roofs on a plane that the world lacks. A version remembers the proof, so only its first read
pays for it. A version that fails is looked at again by every read.

- Walls are judged against the stored tiles, and only then do all the unsafe ones take their tiles out. Otherwise the wall
  beside such a tile would be safe or not by the order of their ids.
- An edge between two tiles belongs to the walls of both, on the same plane only. So a room one tile wide is safe when
  another wall closes its opposite side.
- The storeys above a span are looked up in the stored settings. A tile that a wall takes out still keeps the roofs of the
  room below it away.
- The cell size starts from the shortest decimal text of the tile size, read back as a double. So tiles of 1.2 m have cells
  of 0.24 m and not of the next float.
- The world has ends here. No wall, storey or rectangle goes on at the opposite one. Only the heights past the last tile
  are those of the first one, as in the Height channel.
- A region key whose origin wraps puts its tiles where that origin is, as the managed coordinates do.

##### From the rows to an interior cut

These steps give a renderer the result of `Collect` on the live catalog, except for the broken rooms of step 3. The
view's [producer](#producers-area) follows them. Line numbers are those of
[TileWorldInteriors.cs](../KhaozEngine.WorldData.Tests/Tiles/Oracle/TileWorldInteriors.cs) unless another file is named.

1. **Check the window** (line 53). It needs a finite corner, a finite and positive cell size, 1 to 4,096 cells and a
   far corner that is finite and beyond the first. Its cell size is for sampling the meshes (step 2). A row touches the
   window when `west_x` and `north_z` are at most its far corner and `east_x` and `south_z` are at least its near one,
   so an edge that only touches counts (lines 268 to 273). `InteriorLattice.Corner` gives the far corner.
2. **Load each mesh key once per collection** (lines 168 to 191), for all roofs in order. Ask the mesh source again in
   every collection, because a file can be exported again without an edit of the document, and no generation shows
   that. Sample a mesh at half the cell size of the window. A roof is unreadable when its key is absent or blank, when
   the source has no mesh, when `validate_mesh` refuses the mesh (no triangle, a partial one, a position that is not
   finite, an index out of range), when that half is below 0.01 m, or when the samples are too many for a managed array.
   It stays out of all assignments. [`sample_mesh`](src/worlddata/include/khaoz/worlddata/tiles_mesh.hpp) gives the managed
   samples. The highest point of a readable roof is its highest sample plus `local_to_world.rows[3][1]`. Take the
   samples and not the vertices, because a sample between two vertices can round above both. Keep the checked mesh with
   its samples. The field clips the triangles of the roofs, and a second load could give another export.
3. **Take the encoding from all volumes of the world** (lines 59, 68 to 76 and 87 to 98). Leave broken rooms out first
   and log one line for each, for which the example lists them: a ceiling below its floor, or two opposite `sides` that
   round to the same value far from zero. `Collect` keeps them, and the [field
   builder](../KhaozEngine.Primitives/InteriorCut/InteriorHeightFieldBuilder.cs) then throws in the frame (lines 26 to
   28). The base is the lowest floor. The top is the highest of each ceiling and of its own readable roofs. A tall roof
   that no volume names does not count, and a distant room without a roof does. No volume gives 0 and 0. The step is
   0.01 m up to a range of 655.35 m, and the range divided by 65,534 above it. A top below the base has no encoding, and
   neither has a world in which one of these heights is not finite, a roof with a broken matrix included. The
   reference throws there.
4. **Only then cut by the window** (lines 77 to 84 and 253 to 259). Keep the volumes whose `sides` touch it, in order,
   each with its readable roofs in order. The outline is southwest, southeast, northeast, northwest.
5. **Report in this order** (lines 99 to 104, 159 to 161 and 183 to 184): each touching unsafe wall, then the first
   touching unreadable roof per `archetype_id`, then an encoding step above 0.01 m. Test the touch before the id, or a
   distant roof hides a near one.

`Collect` runs again when the window moves or the generation changes. The generation follows every region block, so
any edit and any region that loads changes it. A reader therefore compares what it makes with what it holds, and
keeps its field when they are equal.

#### Indoor fill

`fill_interior` finds the room around an observer, as
[`TileInteriorFill`](../KhaozEngine.TileWorld.Render3D/TileInteriorFill.cs) does. It takes a held lease, the expected
lineage and the tile of the observer. The result owns its rows, so the caller keeps it without a handle. The call uses
no cache and allocates nothing.

- The fill goes over tiles with the `Indoors` setting that share an edge, on the plane of the seed. Two rooms that
  meet at a corner are two rooms.
- `tiles` holds the first `tile_count` tiles by z, then x, for a binary search. The rest of the array has no meaning.
  `bounds` is the smallest rectangle around them.
- `cut_off` is set when the fill holds 4,096 tiles and reaches one more. A room of exactly 4,096 tiles is complete, so
  do not read the flag off the count. A fill that is cut off holds the same tiles as the managed one. A roof over any
  other tile stays visible.
- A seed that is not indoors, or whose region is unloaded or absent, gives `KHAOZ_OK` with no tile and empty bounds. A
  seed on a plane that the world lacks is refused with `AbsentPlane`.
- The fill ends at the last tile of the world and does not wrap.

It checks `WrongFamily`, `WrongLineage`, `IncompleteCoverage` and `AbsentPlane` in this order and needs no catalog.
While it runs it can be refused with `ManagedOnlyInputs`, for the first region it reaches that lacks the plane or
whose settings layer ends before the tile. The `request` in a refusal holds the expected lineage, and the region and
plane of the seed. Every status other than `KHAOZ_OK` leaves no tile. The fill has no generation. Run it again when
the observer moves to another tile and when a new version is opened.

[interior_fill.cpp](src/worlddata/tiles/interior_fill.cpp) uses the rows of the result as the queue of the walk and sorts
them at the end. The neighbours come as in the managed fill, west, east, then the smaller and the larger z, because in a
fill that is cut off their order decides which tiles it holds.

#### World description

`read_world_description` returns the plane count, the tile size and the loaded and unloaded regions of one version. It
takes no catalog binding, because nothing in it depends on the catalog. It reports statuses and refusals as
`read_region_products` does, and every status other than `KHAOZ_OK` leaves the result empty. The `request` in a
refusal holds the expected lineage, and its other fields are zero. The cache keeps only the newest description of its
document, so `retire` has no bit for it.

`resident` and `known_unloaded` are each sorted by z, then x. They say nothing about the document's own order. The
generation comes from `description_generation`. It changes when a region is created, loads, unloads or is deleted, and
when the plane count or the tile size changes. It can also change when no field does, for example with the plane height.
An edit inside a region leaves it alone.

The builder asks for the membership of a region and not for its source block. A region that was loaded from a file keeps
that block, and it is listed as resident only.

#### When to open a read

Opening a renderer lease checks the document and catalog clocks. After a change it hands over the affected regions
and document parts and shows the version. An unchanged world with the same catalog selection reuses the shown version.
Open a lease on load, unload and `MarkDirty`, when the renderer has dirty work to process.

#### Taking a lease into native code

The managed side passes on the raw token of a `TileRendererLease`, with its lineage, generation and catalog binding.
Before native code queues any work, it turns the token into a version of its own:

1. Take the owning version with `acquire_leased_version` from `khaoz/worlddata/read.hpp` while the lease is alive, and
   move it into a `version_lease`.
2. Compare its `generation()` with the generation of the lease.
3. Put the lineage and the binding of the lease into every request. Each region read compares both before it looks up a
   region. A call of `read_region_generations` builds nothing, so it can check them before the work is queued.
   `read_world_description` compares the lineage only. `read_chunk_samples` of terrain takes neither, so there the
   caller's step 2 is what finds a wrong version. A cache that has served one terrain document does refuse another.
4. Let the token go. From here on the managed lease may end.

A bare token never goes into a queue. It names the native lease shared by the managed holders of that version.
The managed document holds both the shown and newest versions. The token answers `KHAOZ_ERROR_STALE_HANDLE` once
its last managed holder is gone. Native workers keep their own version alive through edits, later
publications and the end of the document. Tiles and terrain are separate documents, so work that reads both takes one
lease of each. [test_tiles_read.cpp](tests/test_tiles_read.cpp) shows the whole path with both.

#### Text and ownership

Materials, Archetypes, Walk and Objects each own literal UTF-16LE bytes. A text range has a presence flag
and zero-based byte offset and length, with no terminator. Absence requires two zeros.
Present empty text has zero length and a valid offset. Check both values for evenness
and their widened sum against the span size before dividing by two for code units.
World data owns shared geometry, collision-facing bounds and source residency. The
renderer owns mesh packing, LOD, water optics, render residency and job scheduling.

## Mesh outline normals

`khaoz_assets_outline_normals` builds the rigid outline stream with no renderer or GPU. Pass all the
material parts of a prop together to share angle-weighted geometric normals across exact positions.
The grouping equates both signs of zero and all NaN payloads in a position component. The corner
angle uses the same portable arccosine as `PortableMath.Acos`. The call validates the sizes and
strides of every part before building and writes the normal streams only on success.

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
`[NativeTheory]` from `KhaozEngine.Tests.Native`. Both supply `Category=Native`. `[WindowsNativeFact]` is a
`[NativeFact]` that only a Windows host collects, because a skipped case fails the native suites.
`PosixNativeFactDiscoverer` is the opposite, for a case about POSIX files. An unset
`KE_NATIVE_TESTS` skips them. A test that also has to run without it, such as `SavedWorldJudgeTests`,
has the trait on a plain `[Theory]`. Source test runs with no staged library use the explicit managed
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
test-only fixtures. When `KhaozNativeLibPath` points to a separate verified stage, set
`KhaozNativeFixturePath` to the native build directory or the extracted managed fixture archive. Physics lanes set `KhaozNativeLibraryOnly=true`
to copy the shipping library alone and leave fixture-dependent native tests in the native RID suites.
The Render platform replays run on the child process's main thread. They load the test fixture
built with the shipping platform objects and SDL event injectors. The offscreen presentation
refusal also runs against the staged shipping library. The startup refusals run with no library or against
`khaoz_native_stale_abi_fixture`, `khaoz_native_missing_export_fixture`, `khaoz_native_diagnostics_fixture`,
which has only the core exports, and `khaoz_native_platform_partial_fixture`, which is the platform fixture
without its metrics export. Their provider failure control runs against `khaoz_native_platform_fixture`. The
capture replay uses SDL's headless dummy driver, which supports relative mouse mode. On Windows the host state
replay and the [Vulkan window life replay](../docs/CROSS-PLATFORM.md#vulkan-window-system-qualification) use SDL's real driver.
Product CI requires the Vulkan replay on the pinned software driver in its Windows managed native job.
Each visible step records a fresh present. The required-results checker verifies the completion record
written after close, including the active adapter and pinned lavapipe driver and compiler.
The host state and window life replays stay in the serial `NativeDeviceLifecycle` collection. The other
window replays start a child on a driver that opens no window and leave the test host's state alone.

A child that needs a given native library, or none, starts from a read-only copy of the test output. Cases that run at
the same time share one copy per library, and the last one to finish removes them. Give a class with several such cases
`IClassFixture<NativeTestStage>`, which keeps its copies until the class ends. Without it each case makes its own. A test
host holds a lock on an `.owner` file beside each copy. A copy whose lock is free was left by a crashed or cancelled run,
and the next host that makes a copy removes it. On macOS and Linux a child that writes beside its assemblies fails. Windows
only protects the files already there. Have a child write to a temporary directory of its own.

List a test project in [managed-tests.txt](ci/managed-tests.txt) using one repository-relative
project path per line. Each `Test: native-managed-<rid>` waits for its own
`Build: native-<rid>` and runs the listed projects against that shipping library. On macOS the
managed and physics projects are compiled together on Linux at the Mac workspace path for
`CallerFilePath` fixture lookup. The Mac checks the archive against the checkout tree and refuses
missing test assemblies. It verifies the native stage for the current commit, copies its library
beside each test assembly and under `runtimes/osx-arm64/native`, and checks both copies against the
verified inventory before running VSTest. The native build also uploads the `native-managed-fixtures-<rid>` tar
with the fixture libraries, tile ordinal executable and `CMakeCache.txt`. The tar preserves the
executable mode on Unix and lasts as long as the shipping stage, so a retry after seven days needs
the native build again. A path followed by `physics` runs in `native-physics` on Linux and Windows
and in the physics step of `native-managed` on macOS, using the uploaded library alone. Use the label
for long physics suites that need neither test-only fixtures nor the Render3D shader build.
Both jobs set `KE_NATIVE_TESTS=1` and use the filter
`(Category=Native|Category=NativePhysics)&VulkanFixture!=Required&GpuCandidate!=Required`.
The Windows Render invocation also selects `WindowsVulkan=Required`.
The staged Jolt canary must pass, and the physics step also requires the test that reads the floating point
controls of the platform. The Linux Vulkan candidate
gate runs cases marked `VulkanFixture=Required` with its dedicated loader fixture. The Linux Vulkan
candidate step and the macOS `Test: native Metal renderer programs` step require a passing real-bundle
renderer warm-up. The build job requires the WorldData test project
when the fixture build includes `worlddata`. The physics job requires the TileWorld physics test project and its suite.
Each listed project must produce a passing, nonempty result
with no skips. Suites with required witnesses check their names in the TRX so a passing unrelated
case cannot hide an omitted witness.

Product CI stages verified host parts before building selected physics or world-data tests.
Release CI uses verified Product CI artifacts for packaging. Standalone foliage, terrain and tooling
test jobs can qualify an in-job host library when a retained stage is
unavailable. That library has no `gpu` domain. The GPU jobs on Vulkan and Metal test the C++ backends, so
they fail without a retained stage. Evidence runs that identify a specific GPU producer use its verified
artifact.
On pull requests targeting main, GPU, terrain and navigation use their RID part from the
Product CI run or an attested retained part resolved by Scope. They keep their normal filters. A narrow CI filter uses the `NativePhysicsStageCanary` trait to
require one successful Jolt test before applying its regular filter. The PR receipt binds the
producer run, attempt, job and upload digest to the RID, ABI, digest and path of the native image
loaded in that canary's test host.

For a local Release test build, `scripts/build-release-tests.sh` uses a supplied
`KhaozNativeLibPath` first, then an explicit `KHAOZ_NATIVE_STAGE` or a matching cache entry.
The wrapper passes `--allow-local-build` and `--allow-reused-objects` to enable a local stage from the
native gate's dev preset for the host RID. When this worktree already has a configured build with native
objects and its committed `native/` tree differs from the locally known `origin/main` tree, it builds
locally before looking for a hosted part. This avoids searching hosted runs for a changed tree when most
of the build can be reused. A cold worktree, a matching main tree, or an unknown main tree tries hosted
parts first and builds locally on a miss.

The local stage takes the gate's working build receipt if it still stands. Otherwise it runs the same
configure and build step with all domains and the `khaoz_native` target. Both use the same worktree build
folder and lock. The targeted build leaves the test programs and the full build receipt for the gate,
which reuses the library's objects when it builds the remaining targets.

Ninja knows only the headers that a source read last time. When a new native file could hide one of them, the
shared build step makes Ninja compile everything again that names it. A native build is refused when a file under
`native/` changed while it configured or compiled, even when the change was taken back, or when an object read a file
there that Git does not know. After a build that was refused or stopped, or that somebody followed by one by hand,
the next one compiles whatever names a file that changed since then, and keeps all other objects. It also configures
anew, unless the last build ended well and nobody configured since.

Incremental staging requires the committed `native/` tree and checks it again before publishing.
It reuses byte checks in the worktree for files with the same committed blob and filesystem identity.
It checks the linked exports and binary identity, then saves a copy in `khaozengine/native-host/<native-tree>/<rid>-gate-build/`
under `XDG_CACHE_HOME` (default `~/.cache`). The receipt records the tree, RID, preset, domains, ABI,
library SHA-256 and incremental build marker. Packing and hosted jobs use qualified stages.

The qualified local fallback builds the requested domains in a fresh snapshot. It covers hosts without
a dev preset, requests for other RIDs and callers who omit `--allow-reused-objects`. These local builds
need CMake, Ninja and a C++ compiler. The wrapper stops if it cannot provide a required stage for a
physics or world-data suite. Shared physics fixtures always construct a Jolt world.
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
The Linux build recipe installs [ccache 4.14.4](https://github.com/ccache/ccache/releases/tag/v4.14.4)
from the SHA-256-pinned static archive for its RID. ccache is a build tool outside the stage toolchain
identity. Pass `build-qualified.py --objects DIR` to reuse compiled objects. The build takes the
installed ccache from `PATH` or an explicit `--ccache` path. Use `--compile-all` with `--objects`
to compile every object and populate the cache at ccache compression level 9. Compression changes
storage only, so an ordinary build can reuse the same object keys. The build runs with direct mode off and checks the
compiler by content. Its preprocessor adds a digest of the arguments, expanded text and source and
header bytes, including system headers, to the data that [ccache compares](https://ccache.dev/manual/4.14.4.html#_the_preprocessor_mode).
The compiler audits remove only the configured ccache launcher.

The receipt and RID inventory report `reused_objects` from that build's ccache statistics.
The receipt also reports `cache_misses`, the compiled objects that went into the cache, forced compiles included.
A build without an object cache reports zero. Unavailable statistics prevent qualification.
Host tests and GPU test suites can pass `--allow-reused-objects` to accept a stage with reused objects or
an older stage without a count. GPU qualification records carry the count from the selected stage.
The local feed, releases, packaged GPU qualification and GPU qualification that requires an exact
Product CI dispatch require an explicit zero count. The feed, releases and packaged GPU stages also require
all four RIDs to have been built by the run itself. Gate 3 requires zero in its stage records and feed inventory.

### Object cache of Product CI

The Linux jobs `Build: native-linux-<arch>` and `Test: native-worlddata-linux-<arch>` of a pull request
or merge group restore the objects that the last build on `main` saved and compile with `--objects`.
The key is `native-objects-v1-<build or worlddata>-<rid>-<hash>-<run id>`, restored by prefix. The hash
covers the build recipe, the manylinux Dockerfile, its package lists and their install script. A failed
restore compiles everything. Every other event compiles everything, and no pull request or merge group saves.
A build that compiles everything still runs GCC through ccache, with `--compile-all`. ccache adds
`-fdiagnostics-urls=always` to each GCC command, and GCC writes its options into the debug file, so a build without
ccache has another build ID.

An explicit qualified Mac build can use the recipe ccache with `--objects`. It runs the launcher for
C, C++, Objective-C and Objective-C++, with direct mode disabled. The compiler check hashes the
actual Apple Clang drivers and macOS SDK identity. A cached build verifies that CMake selected those drivers
or their Xcode stubs. Mac builds remove `CCC_OVERRIDE_OPTIONS`. The preprocessor wrapper hashes flags and the
raw bytes of dependency files, including SDK headers. Qualified Mac builds record the toolchain in their
build receipt. A clean library run builds the Mac without ccache. Apple Clang builds of Jolt
omit timestamps in its precompiled header, including builds without ccache. GCC builds of Jolt use
`-fno-var-tracking`, because GCC 14.2 can write other variable locations for the same source, which gives an equal
library another build ID. A debugger shows fewer local variables inside Jolt there. The engine's own
precompiled headers remain disabled in qualified builds. Before each Mac cache lookup, ccache runs the preprocessor
for the translation unit, so `Build: native-osx-arm64` still catches missing includes with warm objects.
A same-repository PR or merge group restores the newest main archive matching the Xcode and SDK digest
when the Mac verdict permits it. A miss, failed restore or changed archive compiles from nothing. The cache folder
is the ignored `native/out/mac-native-objects`. When the build produces new cache entries, the job uploads the
objects used by the build for three days. The summary records size, upload time, reuse, total objects and build time.
The producing jobs warn and summarize when an upload, promotion or save fails.

A library run is Product CI dispatched with `native-library`. It builds the native library alone: the four
`Build: native-<rid>` jobs, the world data jobs, `Package: native`, the Linux package smokes, `Test: secrets`
and `CI passed`. Linux compiles everything with `--objects DIR --compile-all`. `Test: native-object-bytes-linux-<arch>`
then compares the library and symbols from nothing byte for byte with those that the landing tested, which can
hold reused objects. The landing is the newest first-parent commit that changed `native/`, and its runs are the
pull request and merge group runs whose head is that commit or one of its parents. Every one of them that holds a
library is compared, and one that differs makes the result `different`. When they are equal, or no run has such a
library, the job saves the objects of that platform, on `main` only. When one differs the job is red, saves
nothing and names the files in its `native-object-compare-<rid>` artifact.

Another pull request can build the same native inputs, so its run says nothing about the library that landed. It
stands in only where no run of the landing holds a library, because it built none or its artifact expired after
seven days. The newest such run is taken, and the summary says that it is not the library the landing tested.
A run of the landing that was rerun after it had passed can have held that library. While it runs or after it
failed the result is `unreadable`, unless another run differs.

`no-partner` means that no run holds such a library. A run that built none, one whose artifact expired and one
from a fork hold none. A run that does hold one and cannot be read, such as after a missing log, a changed log
format or an artifact that differs from its logged digest, makes the result `unreadable`, unless another run
differs. The job is then red and saves nothing. Maintenance can still trim old generations. An unreadable
finding triggers neither a difference purge nor a switch issue. Rerun the failed job within the day for which the
compiled objects are kept, or dispatch a new library run.

```sh
gh workflow run product-ci.yml --ref main -f native-library=true
```

The command compiles all four platforms from nothing. The separate library run started by a push to `main`
can take over Windows and macOS stages on a Linux runner when a stage exists whose source has the same
repository tree and native inputs as this commit. The Windows stage requires zero reused objects. A Mac stage
keeps its verified count, including a positive one, through `Package: native`. A merge group that
reused its pull request run leaves no other stage. A stage of another tree is built again, even with the same
native inputs. `Scope` looks first at the runs of this commit and of its parents. A search that takes over
six minutes ends with no stage. The build job checks the tree again, names this commit in the
inventory entry's `source`, keeps the origin in `taken_over` as its run, attempt and commit, and uploads the stage
under the usual name. No Mac or Windows machine runs. `Test: native-worlddata-win-x64` then checks that the job of
that name passed in the run and attempt that made the stage. Without such a stage the job builds as always.

The library runs of one ref share the concurrency group `product-ci-native-library-<ref>`. A running one is
never cancelled, and a newer one replaces a waiting one, since it contains the older sources. A rerun joins the
group of its ref and replaces a waiting run too, so rerun a job when none waits, or dispatch a new library run.

[`native-library.yml`](../.github/workflows/native-library.yml) holds everything that needs write rights, and
GitHub takes it from `main`. A push to `main` that changes `native/` dispatches the library run with takeover.
Before dispatch, Ubuntu can promote the Mac object folder from the successful same-repository PR or merge
group that tested the exact landing tree. It checks the producing job's upload digest and build receipt against
the qualified stage. A refusal leaves the previous archive available and the dispatch continues. The Mac archive
key includes the Xcode and SDK digest. The next cache maintenance run keeps the newest generation. Promotion
takes no Mac runner time.
At 18:10 UTC the same workflow dispatches a clean run unless the newest finished Mac comparison covers the current
native tree and is `different`, or `equal` and at most four days old. The artifacts of a landing live seven days, so
a refresh after four days still finds its partner. An `unreadable` comparison starts a run, and a replaced, carried
or partnerless run is no finished comparison. The three-hour lead leaves room for builds, comparisons and typical
queueing before Nightly Mac at 21:10 UTC.
`Test: native-object-bytes-osx-arm64` compares the shipping object digests with those in the authenticated
landing build's `shipping-objects.txt`. The linker output and precompiled headers are outside the comparison.
Another Xcode or SDK is `no-partner`. Mac reuse requires an equal comparison at most seven days old with no
later red comparison. Both `different` and `unreadable` are red. A red comparison still counts when its run or a
rerun of it was cancelled, an equal one does not. While a clean run is being rerun its verdict is open, so the
Mac reuses nothing. Only dispatches titled `Product CI native library clean` can give a Mac verdict.
Nightly Mac reports the last passing comparison and its age, reuse status and the reason it is off. It also warns
when the newest native landing has no Mac cache entry.

The end of a library run wakes nothing, because the token of a workflow started it and GitHub sends no event for
such a run. The second job, `Deploy: native object caches`, wakes when Product CI or Shader stage cache completes.
It takes nothing from the run that woke it. It asks GitHub for the finished library runs of `main` and for the
artifact `native-library-done-<run>-<attempt>`, with which the job marks each one it is done with. It takes the
oldest one after the last mark. A rerun counts only while no newer one is done. One job works at a time.

Maintenance keeps the newest archive on `main` for each Linux object job and platform, the Mac build,
each shader runner OS and architecture, and the sanitizer objects. It trims even when no library is due.
Of the downloads that `DOWNLOAD_CACHE_PREFIXES` names, the Windows NuGet packages and the build tool archives of Linux
and macOS, an older copy goes only after a job has restored a newer one. A branch that still needs the older copy goes
on without it. On Windows that took about 15 seconds more for NuGet, which starts from the newest copy. Windows keeps no
copy of its build tools, because its jobs needed 12 to 16 seconds to restore and install them and 5 to 10 to install
them straight from their releases.
An incomplete or failed cache listing
leaves the archives alone. If the pages disagree, maintenance logs the deferral and exits successfully unless a
difference purge is due. A failed list request leaves the job red. An archive already removed counts as deleted.
A due library run also supplies its `native-object-compare-<rid>` artifacts as data. When a `status` says
`different` it deletes all entries of that platform created at or before the end of that run and opens the switch
issue, or comments on the open one, with the differing files and every landing since the last good comparison of
a library run. A comparison is good when the bytes were equal to
those of the landing and a run of the landing reused objects, since any other says nothing about the cache. It
reports a difference once, also after the issue was closed. A library run that failed for any other reason reports
no difference. When GitHub lets the job down it leaves no mark, and the next one tries again.

The repository budgets 8.5 GB for lasting caches and 10 GB during fills. One entry of each kind came to 5.9 GB on 2
January 2027. The four Linux object jobs held 2.14 GB of it, the Mac objects 0.54 GB, the sanitizer objects 0.47 GB,
Windows NuGet 1.55 GB, the build tool archives 0.21 GB, shader stages 0.12 GB and the other caches 0.85 GB. NuGet grows
with every save, because a new copy starts from the one before. One replacement each for the native, sanitizer and
shader archives brings the total to 9.2 GB. A landing that also changes the build recipe and a project file reaches 10.9
GB, which is over GitHub's limit of 10 GB. The next trimming, at the end of the next Product CI or Shader stage cache
run, removes the older objects. The older downloads go at the first trimming after a job has restored the new ones, and
until then up to 7.6 GB stay.
A second library run can save more archives before then.
[GitHub evicts archives in order of oldest access](https://docs.github.com/en/actions/reference/workflows-and-actions/dependency-caching#usage-limits-and-eviction-policy)
when the cache exceeds its quota. An evicted archive can cost a rebuild. The same object checks still apply to any
cache hit.
Make room before adding a cache family and check both budgets. Windows caching waits until its budget is settled.

Three things turn reuse off, and `Scope` reads them in each pull request and merge group run.

- The newest comparison verdict on `main`. Linux reuses only when its byte check in the latest library run succeeded, or was
  skipped in a run where nothing failed. A red check, a check skipped because a build or a world data job failed,
  and a cancelled run offer no reuse. While a run is being rerun it offers none either, since its verdict is open.
  A run that has not finished its first attempt is passed over, and so is a waiting run that a newer one replaced,
  which has no job. Without any library run there is no Linux cache, so reuse stays allowed. Mac reuse starts
  once a clean comparison with a partner succeeds and follows the Mac verdict described above.
- An open issue with the label `native-object-cache-off`, for the platforms its title names, such as `linux-x64`.
  A title that names none turns off every platform. Only people with write access can set the label.
- An entry under `native-objects-` on the run's own ref or, for a pull request, on its base branch when that is not
  `main`. A pull request that changes the workflow can save one, and GitHub restores it before one of `main`. Other
  runs cannot read it and go on reusing. The summary names the ref. Reuse returns when the entry is deleted or
  GitHub evicts it.

A run that cannot read one of them compiles everything. The way back is a green library run and, for an open issue,
its closing. After a real difference, every library run for the same native inputs stays red while the artifact of
the landing exists, whatever other pull requests build. Reuse then stays off until a later native landing has a
green comparison. The pull request run of that landing compiled everything, since reuse was off, and ran the same
compiler commands, so it is an honest partner. Once the artifact of the landing has expired, after seven days, the
wrong library can no longer be compared. A Linux comparison can then take another run or find no partner and allow
Linux reuse again. The Mac requires a successful clean comparison with a partner. The issue also holds reuse off until
someone closes it.

Let the pull request that repairs the cause close the switch issue (`Closes #<number>`). Reuse then comes back by itself
with the first green library run after the landing, and every day that the issue stays open longer costs each pull
request the full build. If the difference needs no repair, close it by hand with the reason. No job closes it, because a
green comparison does not show that the cause is gone. With reuse off both sides were compiled from nothing, so they are
equal even while the cache would still serve a wrong object.

The first and the last need no write right and do not wait for the job of `native-library.yml`. The switch issue is a
record and a message. Only the trimming and that message depend on that job, so they come with the next Product CI
run that ends.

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
a cache miss from a successful Product CI run. See
[Version, package and release rules](../docs/CONTRIBUTOR-RULES.md#version-package-and-release-rules) for hosted lookup requirements.
A host-only stage supports development builds and tests.

Product CI selects the native jobs through the native compile scope rows. Each of the four RID
build jobs builds once and runs CTest. Splitting the jobs by RID lets a stage consumer start when its
own build passes. The shipping package still waits for every stage.

The world data tests are about a third of the native compile time. On Linux and Windows
`Test: native-worlddata-<rid>` builds and runs them beside the build job, so nothing that waits for a stage waits for
them. It compiles the world data sources a second time with the same flags and makes no stage. The build job leaves the
tests out with `build-qualified.py --without-tests worlddata`, and its flag, floating-point and required result checks
take the same option. A world data result that shows up in the build job as well is an error. macOS keeps these tests in
the build job, because hosted Macs are scarce. A library of a run without a passing world data job for each of the three
platforms is refused by the stage lookup, and so by later runs, the local feed and a release.
The native build, world data and sanitizer jobs run CTest cases side by side, four at a time and three on the Mac, as
many as the runner has processors. The `gpu.Metal.`, `render.Metal.` and Cocoa cases hold one CTest lock, so only one
of them runs at a time, beside any others. Metal truncates the files of its shader cache while another process has
them mapped, and windows share the window server and the pasteboard. On a Mac the `gpu.Device.`, `gpu.Wait.` and
`render.Device.` cases hold it too, because MoltenVK compiles their shaders with Metal. `khaoz_add_doctest` in
[`Doctest.cmake`](cmake/Doctest.cmake) sets the lock by the name, and a case registered with `add_test` calls
`khaoz_lock_mac_display`. So a new case that opens a Metal device or a Cocoa window needs one of these names. Give a
folder that a case writes a random name, never a fixed one or one from the clock. Page heap does not stand in the way
on Windows. It is set for the program and not for one process, Windows names each dump after its process, and the
largest case keeps about 315,000 blocks alive, under 3 GB at two pages each. The presets stop a case after 300 s.
CTest JUnit results must include each required case, with no skipped or failed results. The six
`gpu.Metal.MetalTimestamp` cases are the one exception. On a GPU without timestamp counters, such as the hosted
Mac's, `skip_case` in [`doctest_skip.hpp`](tests/doctest_skip.hpp) prints the reason and the process exits with
CTest's `SKIP_RETURN_CODE`, so CTest reports a skip and the check accepts it for these names only. A failed case and
a missing executable have other results and stay red. A physical Mac runs all six.
On Windows `khaoz_native_tests.exe` runs with page heap. Windows Server 2025 gives each heap block its own pages with
the standard setting too, so both settings act alike:

- A write into a released block, or past the last page of a block, stops at once with `0xc0000005`.
- A write past the end of a block inside its last page stops with `0xc0000421` and stop code `f` when the block is
  released, also when that is at process exit. Without page heap it goes unnoticed.
- A second release stops with `0xc0000421` and stop code `7`.

Its 294 tests take 11.5 seconds with page heap and 9.4 without
([#2260](https://github.com/APKiwiOrg/KhaozEngine/issues/2260)). A test with millions of small blocks takes 10 to 40
times as long with it. So the comparisons over the generated map files run in `khaoz_native_map_seed_tests`, from the
same objects. AddressSanitizer covers them on Linux.

A crash of this program leaves a crash report in the job log and in the `native-crash-report-win-x64` artifact, or in
`native-worlddata-crash-report-win-x64` when it is the world data job. The other
native test programs leave none. They run without page heap, and a crash in one of them is red and prints the name of its
case. The dump never leaves the runner, because a dump holds the memory and the environment of the process and both the
log and the artifacts are public. The report holds the exception, the heap block it is about, the stack of the stopped
thread, the stacks of every thread and the modules. It names a block in use with the stack that allocated it and a released block with the stack that
released it. Page heap drops the stack of the allocation when a block is released, so the report cannot have it. When no
block can be named, the report says why. Registers, stack words and other contents stay out. After heap damage a pointer
can hold bytes of data. An address where the process had memory is a real address and no content, so the report shows it,
and also one near null. For every other address it says `outside every library`. When the debugger fails or stops early,
the report says that it is incomplete.

[The page heap script](../scripts/windows-page-heap.ps1) arms page heap and writes the report. It takes the block from
page heap's own records in the dump ([`windows_page_heap.py`](../scripts/windows_page_heap.py)), because `!heap -p -a` of
Microsoft's debugger [prints nothing since version 10.0.22621](https://github.com/microsoft/WinDbg-Feedback/issues/99).
Before the tests start, each run damages a block on purpose (`crash-report` in
[`test_crash_report.cpp`](tests/test_crash_report.cpp)) and fails unless the report names it. No native test has run at that
point, so the fault then lies in the crash report and not in the product. A new Windows can change the layout of page heap's
records, which the reader takes from the public symbols of `ntdll`, and a new debugger can change its output.

When that happens, every landing is red until the report is repaired. One small pull request gets landings moving again. It
takes the call with `-Check` out of [`native-windows-ci.ps1`](../scripts/native-windows-ci.ps1), which both Windows native
jobs run, and names an issue for the repair. Its own run is green, because a pull request runs its own version of the
script. Page heap stays on without the call and a crash is still red, but its
report can be wrong or missing until the repair puts the call back.

The script also sets `KHAOZ_TEST_CRASH_DUMPS` to the name of the program, and [`doctest_main.cpp`](tests/doctest_main.cpp)
lets Windows write a dump only in the program with this name. doctest itself ends a crashed process with `exit(1)`, which
leaves nothing to read, so its handler is off on Windows. The runner prints the name of the crashed case instead, and the process keeps its real exit code. Windows
ends a process over a damaged heap, a refused CRT parameter or a failed `/GS` check without asking it, so then only the
CTest name and the stack name the case. No crash or failed assertion opens a dialog.

Register filtered wrappers through `khaoz_add_doctest` with `nonempty` or an exact case count.
Each selected optional domain declares its required CTest results in `ci/required-ctest/<domain>.txt`.
The platform window lease rows need `gpu` and `platform` together, because the lease builds only when both
domains are selected.
The required GPU roster is independent of CTest registration. Both ABI and driver groups
must contain cases, and their filters are case-sensitive. Driver-free jobs require the `gpu.Abi.` cases,
and the staged Vulkan job requires the `gpu.Device.` and `gpu.Wait.` cases. The macOS native suite also
requires every case in `gpu-metal.txt`, and with a window server the Cocoa cases named in
`check-required-tests.py`. That script also names the physics cases of Linux and macOS alone. A tooling test fails when
CMake registers a case of any domain that no list names, or a list names one that CMake does not register.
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
includes, formatting, generated bindings and the pack contract. `Test: native-tidy` runs `scripts/tidy-source.py` in
three parts, each on every third source. [`Test: native-sanitized-linux-x64`](#sanitizer-cache) builds the
same preset with ASan and UBSan and runs CTest.
The include guard and clang-tidy share source selection. A CMake-generated Clang precompiled-header
translation unit is excluded only for a vendor-only target, with the expected source and output
paths and validated forwarding options.
`Test: native Metal renderer programs` runs the real-bundle warm-up on the Metal candidate inside
`Test: native-managed-osx-arm64`, on the Linux-built Render.Tests staged against the current osx-arm64 stage.
It runs only when the native build ran, and it adds no macOS build of its own.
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
snapshot for all domain packages, including the Wayland scanner in `libwayland-bin`. The
[cache workflow](#sanitizer-cache) keeps the image layers, so other runs can skip downloads from the Ubuntu
snapshot mirror.
A cold build downloads every package from that mirror, which can serve 502 and 503 responses under load,
so apt retries each fetch up to ten times. A cold build has taken 59 minutes on a hosted runner, so the lint
and sanitizer jobs allow 90 minutes for the image and the work after it.
The isolated configure fixture checks that ordinary pkg-config queries work before and after SDL is configured.

#### Sanitizer cache

[`build-sanitized.sh`](scripts/build-sanitized.sh) compiles through ccache. It reuses an object only for the same
compiler, options and source with every header it includes, and never stores a failed compile. It does not use ccache's
direct mode, which checks the headers of the last compile and so misses a new header that now comes first.
[`preprocess-for-cache.sh`](scripts/preprocess-for-cache.sh) adds a digest of the arguments and of the text before and
after macro expansion to what ccache compares. The expanded text can stay the same while a column moves, and ccache
skips lines that start with ten underscores. Tests always run.
Nothing that ships reads the cache, and the qualified shipping builds compile every source from nothing.

Only [Native sanitizer cache](../.github/workflows/native-sanitizer-cache.yml) saves it, on `main` after a change of
the native tree. Pull requests and merge groups read it. Its daily run compiles everything from nothing and runs the
tests, so a wrongly reused object shows within a day. When the scheduled run does not pass it deletes the
sanitizer archives on `main`, also when its checkout failed. Once they are gone, every build compiles from nothing
until a run on `main` saves new objects. An archive that could not be deleted leaves that step red.

The SDL report reads dependency and source evidence from the qualified build. It applies the
native ISA rules to SDL's Ninja compile commands separately from the shipping library's audit.
