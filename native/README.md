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
cross-platform determinism, SSE2 on x64 and NEON on arm64. The build disables compute,
debug rendering and floating-point contraction. The spike's Release packages use the
`KHAOZ_COST_PROBES=ON` default, which enables Jolt's external profiler for diagnostic evidence.
The separate cost scoring build sets `KHAOZ_COST_PROBES=OFF`. macOS targets 15.0 with the system libc++ and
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
SHA-256 of both the library and its compilation database. The Linux and Windows configure presets
declare the baseline architecture, and macOS uses the default Apple arm64 target. The audit accepts macOS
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

## Wearable cloth candidate

The opt-in client adapter stages one pose per live cloth for each shared world tick. Cloth uses
one rigid collision step at 120 Hz. Patches with material coordinates predict once per tick and solve four coupled material iterations before one Jolt particle step. Distance-spring patches use 16 Jolt substeps. Binding uses the
authored fitted material as its seed and validates intrinsic lining, outer and rim geometry
against the posed supports. The fixed band follows separate skin targets.

The proof reads represented leaf geometry and live or pending transforms for ordinary world
colliders, including statics installed by gameplay. Meshes use represented triangle surfaces
and cylinders have an outward convex approximation. Conservative swept bounds discard distant
statics and cap the tracked scene to 64 leaves. Each sweep includes its previous visible endpoint and the closing reconstructed geometry. Registered moving supports use the same geometry as their installed
colliders and a complete pose set. Cosmetic-only supports collide with cloth and stay out of
rigid queries and replay evidence. Outfit swaps can retire them through the cloth support
removal command. A shared gameplay support keeps its ordinary rigid behavior and contributes its
kinematic leaves to the rigid evidence manifest. Its managed logical ID fits in a rigid body handle.

The visible proof tests actual adjacent fixed intervals and the requested presentation. It
checks moving supports and non-neighbor folds. Supports are proven in ascending engine token and leaf
order, so the order of the caller's support list never changes a tick. The native support list is sorted the
same way. One traversal of each interval gathers every crossing face and support pair and every closing
contact before any correction, so a correction for one support cannot hide another support's hit. Each
gathered crossing requires a position row or the fit refuses. The velocity solve retains interior
sweep witnesses and adds fresh closing contacts after position reproof. A hit at the closing endpoint
can lose its velocity response if position correction moves it out of that closing sample range.
The bounded face solver projects the active
capsule contact inequalities together through the detailed mapping to free material nodes.
It limits total node displacement to 4 mm, checks skin and strains and proves the resulting
sweep under shared candidate and subdivision budgets. The fit can visit at most 32,768 strain edges across all projection passes. The projection uses the closest face or edge witness and validates
the free nodes against the posed skin, max distance and backstop. The world writer applies
validated positions and a bounded normal velocity correction to Jolt's pending cloth state
before publishing the tick. The next tick starts from those positions. During a refused
interval the last published surface stays readable. Publication resumes after an endpoint refit
and a clear continuous tick. The posed fallback uses the same checks during handoff.

Every fixed tick, bind, retained rebind, teleport and display update passes one final check before
publication. The checks cover pins, max distance, backstop, edge and material strain, the support
sweep and folds. A fractional display prediction that refuses can try the last fixed material with
pins posed at the closing sample, using the remaining proof budget. A clear sample outside its skin
bound reports `SkinConstraint`. A clear sample outside its strain bound reports `ExcessStrain`.
Refused samples keep the last accepted display generation. The replacement scene gathers
statics over both the old visible surface and the replacement bound. A retry retains its
original prediction refusal and witness for the receipt.

Native publish copies accepted material in source order. Refused endpoints advance the private
solver recovery history while rigid publication completes. A failed material prediction holds that cloth at
its last solver state while other cloth and rigid bodies advance. Reading its pending generation returns
`KHAOZ_ERROR_UNSUPPORTED` and the session reports `InvalidMaterial`. The next valid pose seeds both skin
buffers and starts interval revalidation. The previous sample of a new publication comes from the last accepted generation. Coordinate re-expression translates
material, proof and published histories with the epoch and keeps any refused interval active.
Teleport recreates the solver body from the fitted reset positions so Jolt computes
both local bounds before discovering destination contacts. The soft-body contact callback records the contacted rigid and its material witness.
After rigid stepping, particle friction uses the motion of that world-space point. Posed supports
supply their authored transform pair and ordinary colliders supply their actual rigid transforms.
Stock cloth friction is zero. Face contact uses individual normals, support motion and physical closing
loads. Every interior sweep witness survives position reproof and transfers its impulse even when the
closing surfaces have separated. Box, hull and mesh face contacts use the closest represented facet.
Clearance missing at the opening supplies no friction. The ABI writes velocity changes to the pending
particles. Particle friction caps its requested tangential displacement at 1 mm, then projects
the displacement onto the max distance and backstop bound and scales its velocity change by the
share that survived. Backstop projection can produce an applied delta above 1 mm because the
path does not recheck the cap after projection. A displacement that cannot be brought inside the bound is dropped, and the
final check refuses a tick whose material is still outside. The ABI exposes
the pre-friction position, normal response and applied deltas for qualification receipts.

A material triangle constrains its two tangent lengths and their cosine independently. The membrane compliance uses rest area and the three authored stiffnesses. Hinges and membranes share a skyline Cholesky solve with per-tick multipliers and strain damping. Skin and long-range constraints run in Jolt on the predicted material. Authored normal
air drag projects the gravity-predicted velocity along rest-area weighted current face
normals and decays the projected velocity at the coefficient divided by density. Contact discovery bounds include this prediction.

The ordinary headless suite checks the complete frozen gate result and generation retention.
The strict check runs four detailed cape drape rows (flat and raised, direct and batch) on each RID
with `KE_JOLT_CLOTH_QUALIFY=1`. It runs after package smoke in the same macOS 15 job and in
dedicated qualification jobs on Linux x64, Linux arm64 and Windows x64. The strict route
requires zero refusals across warm-up and measurement and a passing frozen score for those
four rows. Its receipt records the first refusal, failed gates, and material and contact
captures at loaded bearing, re-entry deadlines, withdrawal and final plumb.
On refusal, `ReturnedVisible` is the restored raw surface and `AttemptedMaterial` retains the
projection that failed validation.

## Untimed cost receipts

See [Jolt spike evidence](../tools/JoltSpike/evidence/README.md) for the hosted campaign inputs,
packaged fixture coverage and six-bar collector.

`tools/JoltSpike/Cost` runs the same installed tile and active-dynamics recipes through Bepu and
Jolt. Each tick applies commands, steps, runs the contact controller and ground probes, copies
body and query results, and orders them by logical index. The receipt records the common input
digest and observed work for each case. The warmed window excludes installation. Product CI
compiles both cost projects and keeps its ordinary tests on Bepu.
The physics smoke receipt records caller-thread allocation by tick phase for both backends.
The Jolt regression runs the same replay and requires zero caller-thread allocation for the full
warm tick in each recipe.

Build the detached fallback host before running the cloth smoke or the cost receipt tests.
The host uses the pinned reference checkout and fake GPU resources. Product projects retain
their existing dependencies.

```sh
sh tools/JoltSpike/cloth/export-reference.sh "$PWD" "$fallback_host" --fallback-host
KhaozNativeLibPath="$PWD/native/out/build/$rid_preset" build-slot --label m3-cost-smoke -- dotnet run --project tools/JoltSpike/Cost -c Release -- --mode smoke --workload physics --fixture tools/JoltSpike/Cost/Fixtures/physics-ticks.json --output "$physics_receipt"
KE_JOLT_FALLBACK_HOST="$fallback_host" KhaozNativeLibPath="$PWD/native/out/build/$rid_preset" build-slot --label m3-cost-smoke -- dotnet run --project tools/JoltSpike/Cost -c Release -- --mode smoke --workload cloth --fixture tools/JoltSpike/Cost/Fixtures/wearer-32.json --output "$cloth_receipt"
```

The cloth smoke runs the 1, 2, 4, 8, 16 and 32-wearer rungs at 144 and 60 Hz. Each rung
executes body-only, full fallback and mixed cohorts with the same frozen body poses. The 32-wearer
mixed cohort requests one cloth, 15 swing and 16 held wearers. The cloth owner uses the fitted
two-support hanging panel. The other 31 wearers use the archived layered wardrobe with body
capsules, armour, plates and four lower-tail chains. The full fallback cohort uses the same
outfits. Both paths prepare one displayed cape per wearer. Accepted Jolt geometry uses the
published proxy to pose the bound normal and tangent, then stages the accepted positions in
the archived garment's model-vertex upload buffer.

A separate count-only control submits the layered owner at frame zero. The reference requests
live cloth and records its transfer disposition, proxy and detailed work. The candidate records
the merged proof support count, bind result and generation. The reference currently refuses
transfer at the SweepWork gate and Jolt exhausts its narrow candidate budget. Moving layered
cloth requires an admitted layered fit and its fixed-tick and display support histories.

The primary cohort's stationary handoff retrieves the archive's paired proxy and detailed
surface on that frame alone. In the short smoke, the 144 Hz transfer publishes and the 60 Hz
reference endpoint exceeds the visible material strain limit. In the long campaign, the archive
certifies the fitted endpoints at both rates. The transfer from the last accepted Jolt display
intersects support at both rates and the candidate retains its previous publication.
Geometry comparisons and digests follow the caller interval.

The caller clock runs from posed input through upload preparation. The separate probe-free
scoring pass reads caller wall ticks, caller thread CPU and managed allocation. In the
attribution pass, fixed counters accumulate exclusive caller wall ticks and phase switches.
Jolt's external profiler attributes identified soft-body collision and constraint scopes on
the executing thread. Worker records sum phase counts and thread CPU independently of the
caller wall partition. The combined contact and velocity function and the remainder of the
vendor update stay unattributed. Count-only smoke reads no clocks.
GPU submission and T4 cost require a renderer.

Cost measurement requires an approved hosted campaign branch at the exact source SHA. Configure cost
artifacts with `-DKHAOZ_COST_SOURCE_SHA=<detached-head>`. The build embeds the full digest of
the compilation database that generated it. The audit checks the exact staged library,
Release configuration, compiler database digest, FP, ISA, variant and runner identity.
Set `--artifact <library> --receipt <audit>` on `check-physics-build-flags.py`. Use
`--determinism off` for the optional flag attribution variant.

Run separate physics passes with the same inputs and runner. Build the scoring binary
with `-DKHAOZ_COST_PROBES=OFF` and its managed adapter with `-p:KhaozCostProbes=false`.
The scored ticks use the enclosing wall-clock pair. Build the attribution pass with probes
enabled in both layers. It reports phases, caller and process allocations, pool CPU, solver
and bridge heap traffic and arena requests. Native bridge traffic includes the shape cook
objects, backing geometry and solver evidence. The Bepu result names the reason its
unmanaged attribution is unavailable. Installation uses its prebuilt input lists and has a
separate window from first-use runtime and JIT work.

Use `--pass scoring` or `--pass attribution` in the admitted CLI and
`--mode combine --scoring <receipt> --attribution <receipt> --output <receipt>` to pair the
results. Supply `--fixture <packet>` when combining a replay that used a different permitted
physics recipe. The combine step requires the exact case, backend and tick sequence from the
approved fixture in each pass, including the alternating backend order. It also checks the
workload digests, runtime and runner. Only the deterministic combined receipt can contribute
to go scoring.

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
those processes because the .NET host keeps allocations until process exit. UBSan's vptr check is off
because Jolt builds without RTTI, so its classes carry no type information to check.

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

The internal adapter installs collision shapes through an owning world handle. Explicit fixture selection
uses `PhysicsSpikeWorlds` with `KE_JOLT_SPIKE=1` for Jolt. Set `KhaozNativeLibPath` to the native build
directory when building an opted-in fixture project. An unavailable candidate fails at creation.
Production and the existing physics fixtures keep Bepu as their default.
The paired tile, low-lip, captured stair and support fixtures use the same controller commands and
geometry inputs for both backends. The candidate compares the frozen support digest after mapping
its installed body handle to the fixture's logical body ID.

World options supply the ABI version, gravity and positive body, pair, contact and scratch budgets.
The single-thread solver is the reference. Pooled steps share one synchronous admission and count
the caller in a budget of at most four threads. Solver entry and workers use round-to-nearest with
subnormals enabled, and entry restores the caller's floating-point state on exit. Dynamic rounding
is enabled per source file at these boundaries. The native audit discovers sources that include
`fp_scope.hpp` directly and also checks the world test that changes the environment. It checks
effective compile options and keeps FP environment pragmas in the designated header. Contraction stays off.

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
by logical ID. Contact rows sort by normalized body and witness data. Their diagnostic feature IDs
are currently zero. Positions use metres in a right-handed, Y-up space and rotations use XYZW quaternions.

Read leases are thread-affine. Concurrent readers share a stable generation, and a nested read on
the same thread reuses its interval. Explicit leases cannot nest. Mutations and disposal wait for
admitted readers, and new readers wait behind queued writers. A static mutation lease holds the
writer across edits and revision reads.

## Installed geometry and queries

The shape area installs boxes, spheres, capsules, base-aligned cylinders, convex hulls, flat convex
compounds and one-sided static meshes. Compound children keep their authored traversal order, which
supplies the leaf IDs. Shape installation returns a body token, a distinct shape token tied to the
body's lifetime and the resulting geometry generation. The native body helper accepts static,
kinematic and dynamic bodies with an authored pose. Kinematic targets schedule movement for the next
step.

`khaoz_physics_shape_geometry` copies immutable solver geometry in each leaf's centre-of-mass frame.
The leaf pose places that frame in the authored body frame. The adapter reads the actual primitive
dimensions and convex radii. Boxes, cylinders and convex hulls use zero rounding radius. Hull faces
rank by their sorted sets of authored vertex IDs and retain the solver's outward winding. Vertex IDs
are their indices in the original hull point list. For large inputs, exact orientation predicates
construct the authored convex hull. Only vertices incident to at least three distinct supporting
planes count toward the stock cap. A point cloud without four non-coplanar points refuses with
`ShapeGeometryAuditFailed`, including when padding takes the input over the cap. The stock cook
receives every genuine corner and its represented faces use the usual correspondence audit. For a
partition, exact supporting planes and closed face adjacency authenticate the proposed boundary. A
hull beyond the cap can install as one authored leaf backed by audited convex pyramids. The pyramids
share one interior apex and cover the outer faces. Ordinary queries find selected partitioned hulls
through the installed body registry and resolve their authored boundary. A ray beginning inside the
solid hits at distance zero. Penetration requires positive signed depth. Closed capsule sweeps
include initial tangency at faces, edges and vertices, including zero range. Exact contact tests
start from the query pose and the installed body and leaf poses. They account for subsequent
centre-of-mass motion before comparing the capsule axis with authored faces, edges and vertices. A
separating plane can discard a parallel sweep, and positive overlap at an exterior axis yields its
penetration depth. Split faces supply neither hits nor feature IDs. The authored partitioned hull
stays ineligible for a complete selected proof. A partition that cannot preserve its outer boundary
refuses with `HullPartitionUnavailable`.

The mesh decoder reads the pinned Jolt 5.7 packed tree through `MeshShape::SaveBinaryState`. It
walks the stock node and triangle codecs and fetches each authored ID through
`MeshShape::GetTriangleUserData` with per-triangle data enabled. This associates each ID with the
vertices used in collision without modifying the vendor. The ABI converts mesh winding to the
engine's clockwise front convention. Missing triangles, invalid topology, incomplete ID
correspondence and geometry or local COM drift above 1 mm refuse installation.
`khaoz_physics_install_shape` writes a `khaoz_operation_error` with a shape-specific reason for
unsupported shapes, invalid mesh input, cooking triangle loss or represented geometry audit failure.
Geometry holds carry `KHAOZ_ERROR_UNSUPPORTED` and leave the caller's install result and live geometry
generation untouched. The managed exception exposes the specific reason. The exported
`max_vertex_error` records the measured per-leaf discrepancy against the authored geometry, including
local COM drift. The proof adapter uses the decoded solver geometry and retains the native drift audit
as an install admission check. The independent `KHAOZ_GEOMETRY_MANIFEST` record counts installed children,
solver hull faces and authored mesh triangles. It also counts the expected entries in each hull's face loops.

`khaoz_physics_read` copies leaf poses and outward bounds by logical body, leaf ID and geometry
generation. `KHAOZ_RECORD_LEAF_BOUNDS` addresses a pending or completed tick.
`KHAOZ_RECORD_LIVE_LEAF_BOUNDS` takes a geometry generation in the tick argument and reads the live
scene between steps, including installation and removal. The proof publisher checks the complete
install manifest, shape tokens, generation and outward bounds before admitting this geometry to the candidate
index. A step copies native records into reusable managed buffers and stages a separate proof snapshot.
It publishes both inside the same writer interval as the native tick. Native pending and completed
readbacks retain capacity across swaps, including the ordered contact trace. The snapshot is stable for the
read interval, and completed body and contact reads return independent copies.
An incomplete stage faults the pending tick and retains the last completed tick and generation.
Every two-phase evidence copy checks its written and required counts before consuming the payload.
Mismatches throw `PhysicsEvidencePublicationException` with the count diagnostics.
Static edits invalidate the prior generation immediately. The first proof query in the new interval
captures the live rows under its read gate. A static mutation lease keeps streamed edits together for
readers. Completed tick rows retain their collider geometry and poses after movement or removal.
Managed completed bounds come from the same native publication.

The owner and its selected views expose the shared certified sweep, capsule feature, support neighborhood
and support footprint proofs. Contact queries reconstruct signed samples from the installed leaves and
their finite features. Ambiguous configurations and exhausted work limits refuse without publishing a
prefix. Footprint proposals reconstruct the first contact from the selected represented features.
The first authenticated publication for an installed static leaf captures its represented polyhedron
and footprint geometry. Later snapshots reuse those forms while the placement is bit-identical.
Removal retires the installed form, and rebase rebuilds it in the new frame. Each footprint request
still evaluates the proposal start, path and endpoints against that geometry. The publisher prepares
separate bounds trees for static and moving leaves. Bounded queries traverse overlapping bounds and
restore installed leaf order. Unbounded evidence selection scans the leaves once in installed order.
Disposal releases index storage for both publication buffers. The snapshot retains inadmissible leaves
so selection refusals still apply outside the query bounds. Proposal and member evaluation share faces and heights
within the footprint capacity. Dense queries recycle proposal scratch per source and retain only
member polygons between source walks. The workspace drops surplus polygons before returning to the pool. Queries borrow proof scratch
per world and querying thread. The direct contact controller's read token identifies a single
acquisition. Evidence and disposal are tied to that acquisition even within one world generation.
Validation authenticates the requested receiver and the acquisition. Caller-owned leases retain
their separate identities.
Ordinary cast tolerances do not supply proof evidence. An exact endpoint contact is part of
the closed proposal path. Support and closest-feature proofs carry authored addresses as internal
evidence alongside the public result IDs. Both backends map cooked hull faces, edges and vertices
to the same source boundary inventory.
Coplanar fragments and their internal diagonals share the source patch address. Retained corners
locate a generated corner when its represented position lies on the finite patch. Unproved
addresses remain -1 in every compound leaf. The frozen digest projects repeated authored addresses
to the first matching control slot. Mesh addresses come from authored triangle incidence. Bepu
preserves source triangle and corner order, so its closest-feature proof derives those addresses
from the installed triangles during capture.
Static geometry capture uses stable installed
leaf and feature addresses. Static evidence rays retain the selected ordinary hit's installed leaf
under the same read lease. `PhysicsEvidenceCurrentnessException` identifies stale or mismatched
result metadata, and `PhysicsContactCapabilityException` carries an unsupported contact layer mask.

`khaoz_physics_query` takes one ray, capsule sweep or capsule penetration request, or a batch of
independent requests, with one result row per request. Selection uses the exact live geometry
generation, mobility and layer masks, and logical body exclusions. Managed statics default to
layer bit 0. Kinematics count as nonstatic. An inside-solid ray reports zero distance at its origin.
Initial convex capsule overlaps report zero sweep distance in either cast direction. Mesh sweeps
retain one-sided triangle tests. Penetration selects the deepest static contact.
Equal distances resolve by logical body, leaf, feature and witness after selection. Field bits state
which hit data is present. Short or refused reads preserve the caller's result span.

A selected query view retains the exact source world and snapshots the logical IDs of live static
exclusions. IDs are distinct across managed remove and add, even when the solver reuses a slot.
The view supports concurrent reads and refuses mutation. Disposing the source waits for its readers
and invalidates the view. A view can be disposed independently of the source.

## Rigid response and rebasing

The spike installs convex dynamic shapes with solver-derived inertia and keeps the authored pose
separate from the solver's centre of mass. Nonpositive mass creates kinematics that ignore gravity,
keep their assigned velocity and participate in nonstatic queries. Velocity writes wake the body.
The managed reference uses four collision steps and eight velocity iterations. Rigid contacts use
constant pair friction. Dynamic restitution reflects a fraction of the approach velocity removed by
the solve, matching the bounded bounce used by the Bepu seam. The spike-internal material command
sets the stored friction and restitution for an installed body.

Ball-socket, hinge, slider, distance and weld constraints use body-local offsets and solver-local
caches. World attachments use private empty bodies outside the broadphase. Hinge and slider drives
use radian and metre targets respectively, with velocity and force or torque caps. The distance
drive applies a capped impulse along the anchor line and starts along a fixed world axis if its
anchors coincide. Per-frame retargeting uses a single command without heap allocation. Removing a
body also removes its joints.

Jolt uses fixed compliance for passive ball-socket, unbounded hinge and weld joints. Authored spring
settings still tune supported limits and drives.

The writer validates the target and recomputes outward bounds from the rebased live and completed-tick
collider poses before applying a rebase. The managed adapter reads the proposed live bounds with
`khaoz_physics_preview_rebase` and stages the proof index before it accepts the new frame. A refused
stage preserves the previous origin, geometry generation and completed tick. The [pinned translation hook](third_party/README.md) moves
registered bodies, refits their broadphase leaves and translates the sleep samples without
restarting the timer. World attachments
translate by the same delta. Contact witnesses in the retained tick translate too. The solver's
cached contact points, relative pair positions, joint frames and impulses remain in their existing
coordinates. The completed tick ID stays the same. The new origin and geometry generation become
visible together when the writer leaves. A failure during execution faults the world and preserves
the preceding diagnostic publication.

## Same-build checkpoints and canonical traces

`khaoz_physics_checkpoint_read` copies a byte packet between steps. An undersized destination
receives the required byte count and stays untouched. The packet identifies its exact native build
and checkpoint schema and includes a length and integrity check. Keep the opaque packet with that
build and configuration. Use fixture streams to replay on a different machine or build.

Restore rebuilds the rigid topology, body allocation order and solver constraint order before
loading the solver recorder. It retains authored shape geometry, live material and drive state,
the origin, logical IDs and the last completed tick. The restored native world has a fresh identity.
Use `khaoz_physics_checkpoint_rebind` to recover live body, shape and constraint handles from the
source checkpoint. Rebinding requires the source token to have been captured and its restored object
to be live. A refused restore returns a zero world handle. Checkpoint operations report their
structured failure through the calling thread's `khaoz_physics_checkpoint_failure`. A recorder
write failure is reported after Jolt releases its body locks. The managed adapter rebinds its
ownership records and verifies the live evidence against the reconstructed geometry before returning
the new world. Rigid checkpoints support worlds with engine-registered rigid bodies.

Ordinary queries recheck a candidate's current body bounds under the body read lock. Equal hits
use a final scalar-bit tie break. The trace retains the completed rigid body state, queries in
fixture order and normalized contact rows ordered by logical body IDs and scalar bits. It also
captures live solver settings for gravity, authored geometry, body response and sleep, and connected
constraint frames and drives. Retained sleep timers, sleep test spheres, joint impulses, the
distance joint's retained normal and the live contact cache are included because later steps reuse
them. The trace records the sorted velocity-solver contacts for each island and collision substep
before batch splitting. Island and contact keys use logical IDs and authored shape addresses,
including engine-assigned partition piece IDs. Checkpoint restore retains the order of the last
completed tick.
Each tick stores named scalars and a SHA-256 over their little-endian encoding. The trace reader
verifies the stored digest against the fields. Cosmetic and managed movement
data stay outside the trace.

The command-line driver loads the same private preview package as the smoke executable when
`KhaozNativeVersion` is set. The commands below run the checked-in fixture and compare two traces.

```sh
dotnet run --project tools/JoltSpike/Trace -c Release -p:KhaozNativeVersion="$KHAOZ_NATIVE_VERSION" -- run --fixture tools/JoltSpike/Trace/Fixtures/ordered-world.bin --workers single --output "$trace"
dotnet run --project tools/JoltSpike/Trace -c Release -- compare "$expected" "$actual"
```

Use `--restore-tick 32` to sample the restored world's retained tick and then continue the checked-in fixture.
Comparison prints `mismatches=0` on equality. A mismatch names the first tick, scalar path and
expected and actual bits and exits with status 1.

Fixture schemas 1 and 2 start with ASCII `KJFX`, a 32-bit schema and a 32-bit operation count.
Each operation starts with a one-byte tag. IDs are 32-bit unsigned, vectors are three binary32
values and other scalars are binary32. Multibyte fields are little-endian.

| Tag | Operation | Fields in order |
| --- | --- | --- |
| 1 | Install body | Fixture ID, geometry byte (1 for box), position, full dimensions, mass (negative for static), sleep threshold |
| 2 | Evict static | Fixture body ID |
| 3 | Remove dynamic | Fixture body ID |
| 4 | Assign velocity | Fixture body ID, linear velocity |
| 5 | Install world-attached hinge | Fixture constraint ID, fixture body ID, anchor, angular velocity target |
| 6 | Retarget | Fixture constraint ID, target |
| 7 | Replace material | Fixture body ID, friction, restitution |
| 8 | Rebase | Origin |
| 9 | Ray | Start, direction, range |
| 10 | Capsule sweep | Start, direction, range, radius, segment length |
| 11 | Advance | Timestep |
| 12 | Sample | No payload |
| 13 | Install hull (schema 2) | Fixture body ID, position, unsigned 32-bit vertex count, vertex vectors |
