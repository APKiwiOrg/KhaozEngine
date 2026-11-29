# M3 native physics spike

The spike builds `khaoz_native`, the native library used by the opt-in
`KhaozEngine.Physics.Jolt` adapter. Bepu remains the engine default. The adapter and its tests
are separate projects outside the solution. Neither is packable.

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
python3 native/scripts/check-runtime-floor.py osx-arm64 "native/out/build/$rid_preset/libkhaoz_native.dylib" "native/out/build/$rid_preset/compile_commands.json"
```

The hosted PR workflow records the checkout head with the loader results, checks the linked export
set on each supported RID and publishes the stripped libraries and separate debug symbols.
Native configure and build run with vendored sources and outbound networking denied. Build receipts
record the compiler, target flags, no-egress check, runtime dependencies and separate library and symbol
hashes. The floor audit checks per-file target flags against a RID-specific allowlist and records the
SHA-256 of both the library and its compilation database. Linux builds declare the baseline
architecture explicitly, and macOS uses the default Apple arm64 target. The audit accepts macOS
Clang forwarding for CMake-generated precompiled headers and requires compiler options directly
in the database. The audit also checks
system libc++ and macOS 15.0, system-only Windows imports and the glibc 2.28 ceiling on Linux.
Build failures publish their available receipts
in a separate diagnostic artifact.

The [cloth fixture packet](../tools/JoltSpike/cloth/README.md) grades both underlayers against
their visible geometry and physical bounds using only managed code. From the repository root:

```sh
build-slot --label m3-cloth-packet -- dotnet test KhaozEngine.Physics.Jolt.Tests -c Release --filter FullyQualifiedName~ClothFixturePacketTests
```

## Private package and smoke

`sh native/scripts/stage-library.sh <build-dir> <rid> <stage>` stages a stripped library in
`<stage>/lib/<rid>` and its debug information in `<stage>/symbols/<rid>`. Pack requires the four
libraries and includes them under `runtimes/<rid>/native/`. Each PR run checks the staged hashes,
packs the shared engine version with a `-joltspike.<run>` suffix and uploads the private feed for
the four hosted smokes. The macOS smoke runs on macOS 15 arm64. The Windows smoke uses a fresh
Windows Server 2025 runner without a redistributable install step.

To smoke an assembled stage locally on arm64 macOS, set `m3_stage` to the staging root, `m3_feed`
to a private feed directory and `m3_cache` to an empty package cache. From the repository root:

```sh
mkdir -p local-feed
build-slot --heavy --label m3-native-pack -- dotnet pack native/KhaozEngine.Native.csproj -c Release -p:KhaozNativeStage="$m3_stage/lib" -p:Version=0.0.0-joltspike.local -o "$m3_feed"
KHAOZ_NATIVE_FEED="$m3_feed" NUGET_PACKAGES="$m3_cache" KE_JOLT_SPIKE=1 build-slot --label m3-native-smoke -- dotnet run --project native/smoke/NativeSmoke.csproj -c Release -p:KhaozNativeVersion=0.0.0-joltspike.local -- osx-arm64
```

The adapter takes the package reference when `KhaozNativeVersion` is set. Product CI compiles the
outside-solution projects without a package version or a native stage. The smoke uses the app-local
NuGet runtime asset, probes for the expected RID and calls the generated ABI binding.

The Clang sanitizer job runs native CTest with address, undefined behavior and leak checks. The
managed stage preloads ASan into VSTest and its child processes. It disables leak scanning for
those processes because the .NET host keeps allocations until process exit.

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
