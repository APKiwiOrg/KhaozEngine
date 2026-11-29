# M3 native physics spike

The spike builds `khaoz_native`, the native library used by the opt-in
`KhaozEngine.Physics.Jolt` adapter. Bepu remains the engine default. The adapter and its tests
are separate projects outside the solution. Neither is packable.

The managed [installed geometry proofs](../KhaozEngine.Physics/README.md#installed-geometry-proofs)
share exact predicates and output rules while each adapter authenticates its own evidence.

## Build and validate

The native build needs CMake 3.28 or newer, Ninja and a C++20 compiler. The spike was developed with
CMake 4.5.1, Ninja 1.13.2 and LLVM 23.1.6 tools. It builds from [vendored sources](third_party/README.md)
without fetching dependencies. Jolt builds as a hidden static CPU library in float precision, with
cross-platform determinism, SSE2 on x64 and NEON on arm64. The build disables compute, profiling,
debug rendering and floating-point contraction. macOS targets 15.0 with the system libc++ and
extensive hardening. Windows uses the static C++ runtime. Hosted Linux builds use a glibc 2.28
environment and link libstdc++ and libgcc statically.

Choose a preset for the host from `macos-arm64`, `windows-x64`, `linux-x64`,
`linux-arm64` and `linux-x64-asan`. On Windows, use an x64 Visual Studio developer shell.
From the repository root on arm64 macOS:

```sh
mkdir -p local-feed
rid_preset=macos-arm64
build-slot --label m3-abi -- sh -c '(cd native && cmake --preset "$1") && cmake --build "native/out/build/$1" && ctest --test-dir "native/out/build/$1" -R abi --output-on-failure' _ "$rid_preset"
build-slot --label m3-loader -- dotnet test KhaozEngine.Physics.Jolt.Tests -c Release -p:KhaozNativeLibPath="$PWD/native/out/build/$rid_preset" --filter FullyQualifiedName~NativeLoaderTests
sh native/scripts/refresh-third-party.sh --check
python3 native/scripts/check-physics-abi.py --source
python3 native/scripts/check-physics-abi.py --binary osx-arm64 "native/out/build/$rid_preset/libkhaoz_native.dylib"
```

The hosted PR workflow records the checkout head with the loader results, checks the linked export
set on each supported RID and publishes the stripped libraries and separate debug symbols.

The [cloth fixture packet](../tools/JoltSpike/cloth/README.md) grades both underlayers against
their visible geometry and physical bounds using only managed code. From the repository root:

```sh
build-slot --label m3-cloth-packet -- dotnet test KhaozEngine.Physics.Jolt.Tests -c Release --filter FullyQualifiedName~ClothFixturePacketTests
```

## ABI and area ownership

The C11 umbrella is `include/khaoz/khaoz_native.h`. The core provides ABI version 4, signed 32-bit
status codes and a thread-local diagnostic string. The last-error call returns the byte count
excluding NUL. A non-null pointer and positive capacity receive a NUL-terminated prefix.
C++ exceptions stay behind the native guard.

Core, world, shapes, dynamics, cloth and checkpoint each own a header and an
`exports/<area>.txt` fragment. Their union controls the platform linker maps. Each physics area
registers its sources and tests in its own `src/physics/<area>/CMakeLists.txt`, using the
`khaoz_native_objects` and `khaoz_native_tests` targets. ABI translations belong in `src/abi`.
The root adds each physics area when its module list exists. ABI types use the `khaoz_` prefix.
Enum members and constants use `KHAOZ_`. The source check needs Clang (`clang` on PATH or
`CLANG` set to its executable). It parses the C11 umbrella for each supported RID and requires
each parse to reach every public header. Use printable 7-bit ASCII, C whitespace, LF line endings
and no BOM in public headers. Write non-Windows visibility attributes with literal values. Only
default visibility and Windows fixture dllexport count as exports.

Public headers forbid backslashes, `??`, `%:`, `#pragma`, `_Pragma` and `__pragma`. Block comments fit on one physical line.
Only directives may use `#`, once as the first nonblank character, and they contain no comment markers. Includes name `<stdint.h>` or `"khaoz_<name>.h"`.
Other directives are limited to `KHAOZ_` definitions and include guards, Windows and fixture checks, C++ linkage, `#else` and `#endif`.

The guard checks the generated C# separately. Keep vendor types and IDs inside `src/physics`.

Restore local tools with `dotnet tool restore` before generating bindings. ClangSharp 23.1.5 runs
on .NET 11. The adapter targets .NET 10. Run `sh native/scripts/generate-bindings.sh` for all active
areas or pass one area name. Each area uses a freestanding C11 parse with the same x64 Windows
consumer target. Bindings are Cdecl and share the internal partial `KhaozNative` type. A shared
record needs C11 `sizeof` and `offsetof` values checked against C# `Unsafe.SizeOf` and field offsets.

The managed gate resolves the library once in each process and retains the checked handle. It
first checks the app-local `runtimes/<rid>/native` asset. When that file is absent, .NET native
probing includes native directories selected from `.deps.json` and the adapter's assembly directory,
where flattened builds put the library. The platform fallback retains `SafeDirectories`.
A refusal carries its reason, the process RID, the expected ABI and the actual ABI when
available. Loader tests run missing, stale and current libraries in isolated child processes
with a working directory separate from the assemblies.

## World transactions and ticks

The internal adapter installs static boxes through an owning world handle. Explicit fixture selection
uses `PhysicsSpikeWorlds` with `KE_JOLT_SPIKE=1` for Jolt. Set `KhaozNativeLibPath` to the native build
directory when building an opted-in fixture project. An unavailable candidate fails at creation.
Production and the existing physics fixtures keep Bepu as their default.

World options supply the ABI version, gravity and positive body, pair, contact and scratch budgets.
The single-thread solver is the reference. Pooled steps share one synchronous admission and count
the caller in a budget of at most four threads. Solver entry and workers use round-to-nearest with
subnormals enabled, and entry restores the caller's floating-point state on exit. Dynamic rounding
is enabled per source file at these boundaries. The native audit checks the effective compile options
and keeps FP environment pragmas in the designated header. Contraction stays off.

Each ordered batch has a bounded byte payload, one result slot per operation and a diagnostic with
the failing index and logical ID where available. Preflight checks capacity and references at each
command. Static adds stage the box and body and validate the body's computed world bounds.
A remove can refer to a live body token or an earlier add in the same batch. Tokens check world
identity, object kind and generation. Logical IDs belong to the caller and stay distinct from the
recycled token slots. Failed preflight preserves the world, token generations and result span.

A step prepares an unpublished tick. Its preparing thread can read the pending poses and contact
witnesses to refresh managed evidence before accepting the tick. Capacity loss or rejection after
solver execution faults the world. The last completed tick remains readable for diagnostics.
A short copy writes zero records and reports the required count for the same tick. Body rows sort
by logical ID. Contact rows sort by normalized body and witness data, with zero feature IDs for the
box seed. Positions use metres in a right-handed, Y-up space and rotations use XYZW quaternions.

Read leases are thread-affine. Concurrent readers share a stable generation, and a nested read on
the same thread reuses its interval. Explicit leases cannot nest. Mutations and disposal wait for
admitted readers, and new readers wait behind queued writers. A static mutation lease holds the
writer across edits and revision reads. Dynamics, constraints and collision queries remain part of
the later spike areas.
