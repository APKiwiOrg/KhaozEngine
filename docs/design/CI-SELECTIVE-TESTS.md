# CI Selective Tests Design

The per-area test split shipped in 13.0.3. Program issue: [#207](https://github.com/APKiwiOrg/KhaozEngine/issues/207)
(which also records the rejected alternatives: per-area workflow files, consumer smoke leg).

## Historical baseline

Before the per-area split, a typical push through `ci.yml` took about 4.5 to 5 minutes.
[Run 29624878784](https://github.com/APKiwiOrg/KhaozEngine/actions/runs/29624878784) recorded 22 seconds
for restore, 108 for build, 78 for tests, 27 for determinism and 22 for pack. The monolithic
`KhaozEngine.Tests` project held 5,610 tests, alongside four small satellite projects.
Every push ran the whole suite. Splitting the test assemblies gave CI dependency boundaries
it could use to select the affected tests.

Goals:

1. Push and PR cost (wall clock and billed minutes) proportional to what the diff actually affects.
2. Test layout aligned to the package dependency layering, so "affected" is meaningful and stays
   meaningful as the engine grows (the split is the durable asset, the CI wiring rides on it).
3. Full validation unchanged where it gates publishing: tag runs and the weekly hosted sweep still run
   everything. Since Decision 7 a tag run proves that by citing the successful `workflow_dispatch` run of
   `ci` at its exact commit, and repeats everything itself only when no such run exists.

Non-goals: changing `cross-platform-gpu.yml` legs or tiers (only its paths update), tiering the
self-hosted Metal leg (watch item in #207), any consumer smoke leg (declined in #207), per-area
workflow files (rejected in #207, hand path gates rot: the 10.18.1 miss).

## Decision 1: cluster set

`KhaozEngine.Tests` splits into nine per-area test projects plus a small rump plus shared-helper
projects (three as implemented: `TestSupport`, `TestSupport.Services`, and `TestSupport.Gpu`, the
last split out mid-implementation, see "As implemented" below). Folder assignments (recon verifies
each folder's dominant references and corrects mismatches before the move):

| New project | Monolith folders |
|---|---|
| `KhaozEngine.Foundation.Tests` | Primitives, App, Localization, Logging, Platform, Http, Content, Persistence, Diagnostics, Updates + root foundation/determinism files |
| `KhaozEngine.Simulation.Tests` | Ecs, Simulation + root ECS files (except the Netcode-coupled integration file, which goes to Server) |
| `KhaozEngine.Server.Tests` | Netcode, Replication, Sharding, WorldStore, NetWorld, ServerStatus, ServerAdminEndpoint, Identity, Social, Commerce, Benchmarks + `Simulation/FixedTickHostSimulatorIntegrationTests.cs` |
| `KhaozEngine.Render.Tests` | Gpu, Render2D, Render3D, Windowing, Snapshot, Terrain, Telegraphs, ParticlesRender3D, Imaging (owns `Gpu/goldens/`) + `Dungeon/DungeonKitAssetTests.cs` (validates the dungeon kit against a direct copy of the Showcase asset dir, no Showcase project reference, #211). The `Showcase/` folder tests moved out to their own project, see below |
| `KhaozEngine.Gui.Tests` | Gui |
| `KhaozEngine.MapEditor.Tests` | MapEditor, MapEditTool, MapDoc |
| `KhaozEngine.Game.Tests` | Game, Locomotion, Navigation, Dungeon (minus the kit-asset file), Collision, Physics, Objectives, Progression + root collision files |
| `KhaozEngine.Audio.Tests` | Audio, Sfx (Sfx tests the `KhaozEngine.Sfx.Tool` exe, referenced directly) |
| `KhaozEngine.Particles.Tests` | Particles |
| `KhaozEngine.Showcase.Tests` (added by #211) | `Showcase/` (the `ShowcaseStrings` catalog test and the `ShowcaseMenu` widget test). Split out of Render.Tests because it is the ONLY test project that references the `KhaozEngine.Showcase` demo app, which transitively pulls in Audio. Keeping this project tiny is what stops an Audio- or Showcase-adjacent change from dragging the heavy Render.Tests into the affected set |
| `KhaozEngine.Tests` (rump) | ArchitectureTests and the genuinely cross-cutting remainder, kept deliberately small |
| `KhaozEngine.TestSupport` (new, no tests) | Planned as shared fixtures/builders/custom attributes (e.g. `GpuFact`, the `AllocSensitive` fixture) used by 2+ clusters, referencing nothing beyond `KhaozEngine.Primitives`. As implemented it ended dependency-free instead, see "As implemented" below |
| `KhaozEngine.TestSupport.Services` (new, no tests) | The package-coupled cross-cluster fakes (Updates, ServerStatus). References those two leaf packages, and is referenced ONLY by the test projects that need the fakes (Foundation, Gui, Game, Server) |

### Recon corrections (what moved relative to the first cut)

The mapping recon (835 files scanned, full tables in the working notes) corrected the priors:
Benchmarks benchmark Ecs+Replication+Sharding tick perf, so they live with Server, not Foundation.
Updates has zero package dependency on Gui (it was grouped by folder adjacency only), so it lives
with Foundation and its fakes go to `TestSupport.Services` (Gui and Game consume them
cross-cluster). One Simulation file pulls in Netcode and moves to Server. One Dungeon file
validates Showcase kit assets and moves to Render. `ParticlesRender3D` stays in Render (it is the
Particles-to-Render3D seam and needs both). Real test count is ~5,867: 240 `[GpuFact]` and 17
`[SqlServerFact]` sit on custom Fact subclasses on top of the 5,610 plain `[Fact]`/`[Theory]`.

The existing satellites (`Localization.Analyzers.Tests`, both `DecouplingTests`,
`Physics.HeadlessLoaderTests`, `tools/*.Tests`) are untouched.

## Decision 2: moves preserve namespaces

Files move with their declared namespaces unchanged (C# namespaces are independent of project
membership). Consequences, all deliberate:

- Every `FullyQualifiedName`-based filter survives untouched: `~DeterministicFp` in ci.yml,
  `~Golden` in cross-platform-gpu.yml.
- Assembly names DO change, so every `InternalsVisibleTo Include="KhaozEngine.Tests"` grant is
  retargeted to the new owning test project in the same commit as that cluster's move, or dropped
  where compilation proves it dead. The final sweep found 45 csprojs plus one source-level attribute
  carrying the old grant, well past the ~20 guessed here. Of the three `.Render3D` companion grants
  guessed dead in this paragraph, two were refuted: `Particles.Render3D` and `Terrain.Render3D`
  compile internal-facing types into their companion assemblies under base namespaces
  (`ParticleSceneExtensions`, `Scene3DChunkSink`), so wave 3 retargeted them to
  `KhaozEngine.Render.Tests` (`Terrain.Render3D` also picked up `KhaozEngine.Game.Tests` in the Game
  wave). The third, `Telegraphs.Render3D`, was genuinely dead: its one public type (`GroundTelegraphs`)
  needs no internals grant, so the stale grant was dropped, exactly as planned here.
- Every split project pins `<RootNamespace>KhaozEngine.Tests</RootNamespace>`. Two test files load
  embedded resources by their `KhaozEngine.Tests.*` manifest names (Localization coverage, Gui
  patch-notes parser), and manifest names derive from RootNamespace, not AssemblyName. Pinning it
  everywhere keeps resource names and future namespace inference consistent with the preserved
  namespaces.
- xUnit collection definitions are per-assembly. Three collections cross clusters (`AllocSensitive`
  spans five, `ClipboardSerial` and `AmbientLocalization` span Foundation+Gui): each landing
  assembly gets its own thin `[CollectionDefinition]`, with any shared fixture class in
  `TestSupport`. This paragraph originally claimed cross-assembly serialization is unnecessary
  because `dotnet test` runs assemblies sequentially. REFUTED post-ship: on net10, root
  `dotnet test` runs the 16 test assemblies in PARALLEL (proven by interleaved per-assembly output
  in run 29634904849). No collection correctness depended on the wrong claim, but two absolute-time
  consequences did surface, see "As implemented".

## Decision 3: minimal references per test project

Each new test csproj references ONLY the engine projects its tests use (recon computes the union per
cluster from using directives, compile errors at the green gates catch the misses). This is the whole
point of the split: selection precision comes from honest reference sets. The rump ended with ZERO
`ProjectReference`s instead of the "potentially everything" guessed here: `ArchitectureTests` parses
`*.csproj` XML directly rather than compiling against the projects it checks, so it needs no reference-
graph edge to do its job. That is the opposite of the prediction above: the rump ran only when its own
files change, not on nearly every selective run, which under-selected it for a csproj-only change
elsewhere that its rules would have caught. Fixed under #212 by a targeted rule in
Product CI: whenever the diff touches any `*.csproj`, the rump is included in the full
run (see Decision 4). It parses XML, so running it is cheap.

`KhaozEngine.TestSupport` is `IsPackable=false`, ships nothing, and is exempt from the README catalog
and `check-doc-versions.sh` (the guard checks packable projects only, verified during
implementation). Not to be confused with `KhaozEngine.Localization.TestKit`, which is a shipped
package and stays one.

## Decision 4: project dependency scope

Product CI runs on main pushes, pull requests targeting main, merge groups, the nightly schedule at
03:17 UTC and manual dispatch. A new pull request commit cancels the previous run and its reusable
jobs. Merge-group runs use the synthetic head SHA as their concurrency key. Pushes, label removals
and retries have separate concurrency groups. A pull request checks out GitHub's test merge commit.

Scope compares a pull request with its base and a main push with the last passing run of this workflow
on an ancestor. For `merge_group.checks_requested`, it compares `base_sha` directly with `head_sha`
from the merge group payload. The diff includes all queued changes in the synthetic head. It
considers both paths of a rename. The rules in `.github/ci-scope.txt` follow the
transitive `ProjectReference` directories and preserve path case. A project graph change, linked
source, shared build input, missing or malformed rules, or an unknown path requests a full run.
Project-file changes also run the architecture tests that inspect the solution and project XML (#212).
The build helper checks the segment inventory and rules against the actual graph, including
conditional references. A valid rule set with a stale project mapping fails the check. Files known
to be prose may skip compilation and still run whole-tree convention guards.

Native correctness uses the same scope rules on pull requests, merge groups and main pushes. GPU selects
the dependency closures of canonical-solution test projects with device-gated tests. Foliage
selects `map-doc` and `render`, terrain selects `tile-world-physics`, and Windows console selects
its two probe compile roots with `foundation`, `windowing` and `game`. Every full scope selects all four workflows. Foliage and Windows
console publish their own required verdicts. Each verdict requires Scope and every selected test
to pass. Shared assets,
the GPU build scripts, the Windows console smoke script and the shader build tool are full overrides. The tool
reaches shader-owning projects through a build-only reference in a targets file, which the scope graph does not
read, and a tool change can change every embedded bundle.

The Product CI tooling fixture derives the GPU project roster and checks each workflow's actual
segment inputs and foliage build list. The build helper audits closure rows against the project
graph, so an added reference with a stale row fails validation. Pull requests compare with
their own base. On a main push, Scope reads workflow history with a read-only token to find the
last passing ancestor. For GPU, only a passing push or schedule can be the comparison base,
since a dispatch can test a narrower scope. The Scope summary explains a skip before the test
jobs get runners. Weekly full and manual paths run independently of Product CI.

On pull requests targeting main and on merge groups, Product CI calls the scoped GPU, terrain and
tooling workflows after Scope and any required native build. Merge groups use the same call routing
with the queue diff and without pull request hold labels. Scope selects the tooling suites from its NUL-delimited
diff. Each selected suite must pass and upload its TRX evidence. Renderer requires a passing FFT
fact in addition to its headless test run. Items and navigation require their named facts to pass
without skips. Coverage requires a nonempty inventory and passing tests, including CLI process
tests, without skips. Physics Trace requires at least one executed test in its TRX. Its archive is
named `tooling-physics-trace-<sha>` because the native trace comparison in the same run downloads
every `physics-trace-*` archive. Retries can
replace evidence from previous attempts. Renderer, Coverage, Items and Navigation require the native
stage. A Physics Trace-only call can validate without a successful stage build. The macOS renderer
row has its own call and native build dependency. The other tooling call declares both Linux x64
and Windows x64 dependencies because GitHub evaluates a fixed `needs` list, so Linux-only suites
can still wait for Windows when both stages are being built. The macOS terrain row has its own
call so Linux and Windows terrain can start while macOS builds, and it runs when GPU Metal does
not cover the golden. Each reusable workflow includes the call's selection in its concurrency
group so sibling calls in the same run can proceed together.
Every selected lane contributes to `CI passed`.

Scope resolves the Linux x64, macOS ARM64 and Windows x64 parts needed by the calls. If the run
builds native libraries, the calls consume current RID artifacts. Otherwise they use qualified retained
parts for the same native tree, and a missing part selects the native build jobs. A hosted producer
requires a successful Product CI run. Each moved lane verifies the
producer upload and records its existing Jolt canary's loaded image path, RID, hash and ABI.
If a recorded artifact has expired on retry, the lane resolves another qualified producer by
native tree and records the replacement receipt. A miss directs the operator to Product CI.
The [native stage rules](../../native/README.md#verified-staging-and-packaging) define which tests
can use a stage with reused objects and which qualification paths require a fresh compile.

### Linux check

The dispatch-only `linux-check.yml` calls `product-ci.yml` with `linux-only: true` so the branch check
uses the same job definitions. Scope runs the pinned shared matcher with a synthetic pull request
against the merge base of the branch and `origin/main`, since a normal dispatch selects everything.
The build planner uses the same base and pull request scope mode. It receives no pull request payload,
so it selects no separate GPU, terrain or tooling workflow. The native matrices keep Ubuntu rows.

The caller job ID `check` gives the verdict the name `check / CI passed`, distinct from the required
`CI passed` check. The run belongs to `linux-check.yml`, so lookups for `product-ci.yml` runs cannot
use its artifacts or verdict as Product CI evidence. The finish step also receives `full: false` even
when shared files select every Linux job, so the branch check never writes a reusable full-pass marker.

Product CI builds the Linux library with the pinned compiler of the build image. `foliage-conformance` builds it with
the GCC of its Ubuntu runner when no hosted stage has these native sources, and a newer GCC can refuse what the older one
accepts. The job `Runner's own compiler` of `linux-check.yml` makes that build on the same runner label when the branch
changes library sources. It keeps going after an error, so one run lists all of them. `check / CI passed` does not know
this job, so the result of a branch check is the conclusion of the whole run.

`python3 -B scripts/linux-check.py --tooling` sets `tooling-only` on the dispatch. It starts just
`Test: tooling`, even when the branch diff would leave that job out. No other job starts: not Scope,
not the secret scan, not `CI passed` and not `Runner's own compiler`. Without `CI passed` the run uploads no full-pass marker, and as a
Linux check run it gives no verdict that a merge group can reuse. It has its own concurrency group, so it does
not cancel a Linux check of the same branch.

The same launcher accepts `--windows managed` for the selected managed Windows test parts and
`--windows native` for an MSVC build and CTest, including world data. The native check always builds
the branch's sources. Its job summary lists compiler errors with file and line. The managed check
uses the same branch scope matcher and Windows build and test steps as Product CI. It uses a retained
Windows library from the same native tree when available and builds one on a miss.
Both native test jobs use Product CI's Windows native action, including its pinned tools,
compile flag checks and CTest selection. The world data job uses Product CI's timeout for
that build and suite.

## Decision 5: product and release validation

The job `Linux x64 product` of `product-ci.yml` builds one Release solution, or takes the output of the compile
job described below. The solution combines selected test and compile-only roots. A full run includes every
canonical solution root and every tracked project outside it, found by `scripts/outside-solution-projects.py` (#1847). Two selected segments
that share a root compile it once in that solution. This job also checks conventions, runs the native
physics canary and lists test names for full landings. Foundation and FloatingPoint determinism rerun
under tiering 0 and 1 when their assemblies are selected.

The default-filter tests run in parallel jobs named `Test: product (N)`. Scope asks
`scripts/ci-product-build.py` for one part per started 1,200 seconds of selected weight, capped by
`MAX_TEST_PARTS` and by the number of test assemblies. That constant is the only place that names the
number. The workflow matrix, the merge group lookup and the desktop qualifications all ask the planner.
A selection with no test assembly runs no parts. The
planner uses each test segment's optional `seconds` weight in `.github/ci-projects.json`, or 30 when
absent. A weight is the processor time that the tests of the assembly get on a hosted runner, times 2.5.
Do not use the sum of their durations: up to twelve tests share four processors, so a duration also holds
the wait for its neighbours. The planner gives the heaviest assembly to the lightest part first, breaking
equal weights by project path. This keeps long assemblies from accumulating on one runner. The shared
`product-build` action sets up and builds Release for these jobs and guards the package graph and Debug
outputs. Each test part keeps solution-level parallelism and verifies a TRX for every selected
assembly. It lists the assemblies with the minutes that each ran, the longest first, and like `Linux x64 product`
it prints its processor. Both are a report and set no limit. The filter excludes LiveSocket, Diagnostic and tests that require a native GPU fixture.

When the run has built the native library of the platform, its native jobs test every project in
`native/ci/managed-tests.txt`. The test parts and the ARM64 tests then leave out the cases that those jobs select and
keep every other case of these projects. Without a native build the filter stays the ordinary one. A project
outside that list keeps its native cases here, because no native job knows it. `scripts/ci-product-test.sh` holds the
filter, and `scripts/tests/ci-product-native-once.test.py` checks it against the one of the native jobs.

The Windows product parts use the same selected test projects and packing algorithm. Every managed
test project needs a Windows part or a `windowsExclusion` entry with its reason and execution lane.
`windowsSeconds` overrides Linux weights where measured Windows costs differ. The Windows planner
uses up to three parts with a 20-minute job limit, including setup, unpacking and tests. The third
part gives the full suite more time on slower runners. Move an excluded project into Product CI
when Nightly Windows finds a fault that passes on Linux.

`Build: Windows product test output` compiles the selected roots once on Windows alongside native
staging. The build runs for managed-only changes too. The Windows checkout keeps source paths used
by `CallerFilePath` fixtures and builds Windows apphosts. Each part takes its verified Release
archive from that job and stages the current or retained Windows native library if needed. It uses
the common product filters and leaves `Native` and `NativePhysics` to the managed native jobs when
those jobs cover the project in the same run. The Jolt provider suite runs in the Windows managed
native job with its staged library and fixtures.
Each Windows part runs at most two test projects at a time to limit contention on the runner.

Set the Linux weights with `scripts/ci-test-weights.py`, never by hand from one run. The hosted runners differ by up to a
factor of two, so a part that takes long says as much about its machine as about its tests. The tool reads the test
results of several runs and solves the cost of each project and the slowness of each machine together. It can only do
that when the runs split the projects in different ways, for example a full landing beside pull requests with a smaller
selection, and it refuses otherwise. A spread of more than about 10 percent for a large project means that its tests
changed between the runs. Name such projects with `--changed` and the older runs with `--before`. Use only runs whose
parts passed, and either runs with a native build or runs without one, because the first leave native cases out. A test counts as one busy processor while it sleeps or waits for a process of its own, and the setup of a
fixture does not count, so check the balance of the parts in the next run.

```sh
gh run download <run-id> -p 'product-ci-linux-x64-*' -D /tmp/khaozengine-weights/<run-id>
python3 -B scripts/ci-test-weights.py /tmp/khaozengine-weights/<run-id> /tmp/khaozengine-weights/<other-run-id>
```

When a run builds the Linux library and has more than one part, `Build: product test output` compiles the
selected roots once while the native build runs, so the parts and `Linux x64 product` have nothing to compile when
they start. Scope decides this in its output `ready-build`, after the lookup of retained stages, because a missing
stage still turns the native build on. In every other run each of these jobs compiles its own roots, and the compile
job is skipped. `CI passed` accepts that skip only when `ready-build` is false, or in a run that a removed label
starts, because it builds nothing. The compile job builds every root that
`Linux x64 product` builds without it, also those that no test uses, so nothing goes uncompiled.

The job compiles with `KhaozNativeStageLater=true`, and
[`ci-product-output.py`](../../scripts/ci-product-output.py) packs the Release output of each part's test
projects. `Linux x64 product` reads the outputs of its canary, determinism and SQL suites, and in a full run those of
every test project, `tools/` included, because it lists their test names. The planner names them as `output_roots`.
Its own archive, `product`, holds only the ones that no part has, and the job unpacks the archives of the parts for the
rest. An archive of all of them would hold every part a second time.

The archive `packages` holds the own assembly of every other project that the job compiled, and every job that takes an
output unpacks it. The Render tests search all compiled packages for a shader compiler or a shader bundle, and they skip
a package that is not there. Without this archive they would check only the packages beside their own output and stay green.
A new test that reads other files from the build output of another project needs them in this archive.

All archives are in one artifact, `product-test-output`, because a workflow cannot repeat an upload
step and a list of uploads would name the number of parts again. It lives for one day, so rerunning only failed
jobs works for that long. After that, rerun all jobs. A rerun of the compile job replaces it. A job reads the artifact of its own run. It
refuses an archive whose manifest has another commit, run, name, number of parts, project list or checkout path than
its own plan, and an archive that is missing or lacks a project or an assembly. The path counts because tests find their fixtures
through `CallerFilePath`. The manifest leaves out the run attempt, because a rerun of some jobs alone uses the output
of the first attempt.

The job then restores the projects it took and runs the target `StageNativeTestOutput`. It puts the library where a build
of the project would have put it and checks the required domains of each output before the first test starts. Only
the part with the shader build tests installs spirv-val and restores slangc, because those tests run both.
`KHAOZ_REQUIRE_SPIRV_VAL` stays set in every part, so a missing tool fails.

Live catalog, account and journal/world-store/commerce tests use the same build and one disposable
SQL Server. Each suite has its own database environment, with separate journal and commerce
databases for the server suite. Each selected filter must execute every fact. The water segment
checks the same frozen differential corpus in both tiering modes in the jobs `Linux x64 water` and
`Linux ARM64 water`, each with a Release build of the water roots and the Jolt canary. The x64 job
also checks census output isolation against its already built ordinary physics DLL, a separate census
build and a private test package. The package verifies that the normal DLL stays unchanged and free of
census code.

`Linux ARM64 water` proves that the numbers do not depend on the processor. The kernel is C# with square
root and fused multiply-add, so Linux on ARM64 shows what a Mac would, without taking one of the few hosted Macs. The
job also runs the ordinary tests of the projects in `ARM64_SEGMENTS` of the planner, whose results rest on
floating point: MapDoc.Physics, Movement, TileWorld.Physics and WorldData. It takes those of them that the scope
selects, so it also runs without the water segment. The native jobs run only the native cases of these projects on ARM64,
and this job leaves those to them when the run has built the library.
What only a Mac can show stays in `Test: native-managed-osx-arm64`. That job requires
`ConfiguredHostedArchitecturesHaveANativeControlToken`, because macOS reads the floating point controls through its own
library and layout, and the Jolt canary. It runs whenever `Linux ARM64 water` does, since all of these projects are
registered native test projects and so select the native build.

The job `Test: tooling` runs the script and hook fixtures on full runs and changes that
reach their inputs. It reads no build output and starts right after Scope. The native build recipe is
one of those inputs because the Gate 3 roster test reads the native job names and runners from it.
Package wrappers and their shared policy scripts force a full run because the census proof exercises
their refusal to pack a census build.

`Test: secrets` scans the full checkout history with gitleaks on every Product CI run. It runs
independently of scope and prior-verdict reuse because the same tree can have different histories.
`CI passed` requires the scan to succeed. See
[Repository secret scanning](../SECURITY-BASELINE.md#repository-secret-scanning) for handling findings.

Native build runs cover the four hosted RIDs, native lint, the verified package and its supported
and unsupported RID smokes. Each build runs CTest, the native desktop checks and the linked GPU ABI
checks, then uploads the shipping stage. Each `Build: native-<rid>` is a separate job so consumers can
start when their stage is ready. On Linux and Windows `Test: native-worlddata-<rid>` builds and runs the
world data CTest cases beside the build, so stage consumers do not wait for them. macOS runs them in its
build job to use one hosted Mac. A local final gate on a Mac builds with precompiled headers and takes its
[include check](../CONTRIBUTOR-RULES.md#native-gate) from `Build: native-osx-arm64`, so that job has to compile
without them and to run for every change under `native/`. `Test: native-managed-<rid>` tests its own build's
stage and managed fixtures. `Build: native-managed test output for macOS` starts after Scope for native builds and
compiles both sets of registered tests on Linux at the hosted Mac checkout path. It also runs in a native Linux check, so
an error of the compiler shows there first. `Package: native` needs all four builds.
Linux and Windows run the long physics suites in one matrix, `Test: native-physics-<rid>`, after the builds for its rows pass.
macOS runs those suites in its managed job after the stage and Linux-built test output are available, including when managed tests
fail, to keep one hosted Mac for both. The Mac verifies the test archive's tree and every registered assembly,
then stages and checks the current library before VSTest. The same Mac job first draws the render packet on the Metal candidate with the
output of `Build: GPU test output`. A red `Test: managed native render packet on Metal` or
`Test: native Metal renderer programs` leaves the job red under that step name, and the managed and physics tests still
run after it. Without a native build the job runs the packet alone on the retained stage. The build archives CTest reports in `native-results-<rid>`
and the world data job in `native-worlddata-results-<rid>`. The archive of the build also holds
`shipping-objects.txt`, the SHA-256 and path of each object that it compiled for the library, so that
two builds can be compared without the identifiers and time stamps that a linker adds. In a library run both Windows
archives hold `object-fill.json`, which says with which Visual C++ tools the job filled its object store.
The managed and physics jobs keep their TRX reports in `native-managed-results-<rid>` and
`native-physics-results-<rid>`. The shipping recipe lives under `native/` and is part of the stage identity.
The native build and lint contracts are in the [native README](../../native/README.md).

Linux and Windows native builds of a pull request and of a merge group reuse compiled objects. Only a library run on
`main`, a dispatch with `native-library`, hands them over, after it compared its Linux library from nothing with the
library that a pull request or merge group tested, and its Windows objects with each other and the stored ones. That
run routes none of the change lanes, leaves out every job that does not build, package or check the library, and passes
`full: false` to `ci-finish`, so it never marks its tree as tested. Its jobs and the switch that turns reuse off are described under
[Object cache of Product CI](../../native/README.md#object-cache-of-product-ci). A failed dispatch counts as a
failed full run to `ci-scope`, so a red library run makes the next push to `main` run in full.
The clean library dispatch also compares the Mac shipping object digests. Its 18:10 UTC schedule starts a build
unless the newest finished comparison covers the current native tree and is `different`, or `equal` and at most four
days old. On a native push to `main`,
the Native library workflow can promote the exact landing build's Mac objects from Ubuntu. The automatic
library dispatch can package the landing's tested Mac stage for CI, including when it reused objects.

Linux product builds stage a verified host part when they include a physics test or a test project
that reaches Terrain, TileWorld or MapDoc. This covers outside-solution compile roots and GPU
candidate build roots as well as selected test roots. `Linux ARM64 water` receives the linux-arm64
part, with world data. `Build: product test output` stages none, and the jobs that take its output do it. Native build jobs upload current parts.
Scope reuses verified retained parts where
possible and schedules a native build on a lookup miss. `Linux x64 product` runs the Jolt canary to
verify its staged library. Each test part stages the domains its own roots require. Physics, ABI and
core runtime inputs select physics-dependent segments even where the managed project reference
graph has no direct edge to those inputs.

The render segment requires the Linux x64 native Vulkan and macOS ARM64 Metal candidate gates. This includes the scene
and shader proof tests, shader inputs and both GPU projects. A partial render selection can reuse a
verified stage when its native inputs match the scope baseline, any Render.Tests changes are in
`Gpu/`, and Render.Tests is the only selected native test or project. Changes to the image or
windowing tests in Render.Tests trigger fresh native validation. Pushes use the last passing commit selected by the pinned scope action.
Pull requests use the merge base of the checked-out tree and the PR base. Merge groups use the
queue's base commit. The reuse path runs the current scene proof on both Vulkan providers and
checks the native renderer packet and refusal on the Vulkan and Metal candidates. Both native
renderer legs require passing TRX rows. Full runs and explicit native selections build and
validate the native artifacts. The resolver refuses unverifiable or expired
stages. A full Product CI dispatch can produce fresh artifacts. Native build runs also exercise the
driver rosters and sanitizer tests. The sanitized GPU scenes have their own Linux job, which a run
without a native build skips. The native GPU jobs and the Metal steps of `Test: native-managed-osx-arm64`
take the managed test output from `Build: GPU test output`, which builds only their two test projects, because they are the last jobs
of a run and must not wait for the product tests. The additional candidate build roots are included when Product CI
requests its candidate gate. The foliage workflow builds the roots selected for foliage.

The last job, `CI passed`, waits on every job and writes the run summary. A full-scope merge group
or PR without a skip label selects all change validation lanes and tooling suites and gives a full
verdict. Standalone GPU runs own Vulkan sync validation. The full audit exempts only the exact skipped setup, summary and call-wrapper
names. Held, label-removal, partial and [reused merge group](#merge-groups-reuse-an-exact-tree-pr-run) runs
receive scoped verdicts.

A passing full run records its tested tree. A nightly can reuse a trusted, unexpired full pass on
the same tree from Product CI. A push requires a full pass from a push or merge group, where the
landing suites can run. Scope still checks package declarations and the project inventory before
reusing a verdict. A recent conflicting full failure or inconclusive lookup blocks reuse. Scoped
runs create no full-pass marker. Product CI, foliage and Windows console can use their own passing
merge-group run at the exact push SHA when the queue's base is also the workflow's last passing
branch baseline. Product CI skips the test jobs after that verified empty diff. If the bases differ,
Scope compares the push with its last passing landing baseline to include intervening untested
changes. An untested push selects its GPU, terrain and tooling calls from that scope. Product CI
dispatch runs the full product suite. GPU and terrain retain their own weekly schedules and manual
dispatches, and tooling retains manual dispatch and the benchmark prerequisite call. The
[shader stage cache](../SHADERS.md#ci) has its own main workflow so it can publish even when
Product CI reuses the landing verdict.

`ci.yml` retains the pre-tag dispatch and tag paths. Its release gate uses an exact-commit dispatch
as described in Decision 7. The product tree marker has no role in releasing packages.
The release test lane takes the host part from the full stage used for packing. A fresh hosted
lookup binds the archives to the Product CI producer jobs' logged artifact IDs and digests. The run's
latest attempt must have succeeded. A partial retry can carry forward producers from an earlier attempt.
Before requesting producer evidence, hosted lookups filter by the consumer's committed native
tree. Push, schedule, dispatch and merge-group runs package their head, so that tree must match.
A merge-group producer is eligible once its head is an ancestor of the consuming checkout. A pull request
run packages GitHub's merge into main. Its head tree, a recent local merge with that head as a
parent, or the predicted merge with main's first-parent tip at run creation can qualify it as a
candidate. The prediction compares native tree IDs at the head, base and merge base. If one side
kept the merge base's native tree, the prediction uses the other side's tree without fetching
blobs. When both sides changed native inputs or the prediction is unavailable, the run stays on
the producer evidence path. The logged checkout, producer attempt and upload digests still
determine acceptance.

Hosted consumers use a full, blobless checkout. A pull request head must appear in the checkout's
ancestry or in a fetched repository branch, and reconciliation uses that history to predict the
merge. Host-part lookups use the same binding. The separate water and Server jobs use the same
resolver as the non-PR GPU, terrain format, physics rebase and navigation research jobs.

Each resolver invocation reserves up to three minutes for retrying GitHub rate limits, server
errors and dropped connections, and briefly re-reads a run's job listing that
counts a job it does not list yet, which happens while a run is still adding jobs.
For rate-limited 403 and 429 responses, the resolver honors
`Retry-After` or the primary rate-limit reset when available. Without either, it waits at least a
minute before retrying. A wait that exceeds the remaining budget fails immediately with exit 26
and names the endpoint and wait. A verified-stage miss gives the Product CI dispatch hint.

## Decision 6: GPU selection and landing coverage

Changes reaching `map-editor`, `render`, `tile-edit` or `world-map-gui` select GPU validation.
The weekly GPU schedule runs the two Linux Vulkan full suites. The
[nightly Mac run](../CROSS-PLATFORM.md#nightly-mac-run) runs the full suite of `metal-native` and the
[nightly Windows run](../CROSS-PLATFORM.md#nightly-windows-run) runs the full suite of `windows-vulkan-native`.
An explicit dispatch runs all four full suites by default.

| Leg | Pull request | Merge group | Selected push | Scheduled full suite and dispatch |
| --- | --- | --- | --- | --- |
| `metal-native` | golden subset | the tests that need a Mac, three shards | full suite, one job | full suite, four shards, nightly or on dispatch |
| `vulkan-native` | golden subset | golden subset | golden subset | full suite and sync validation |
| `windows-vulkan-native` | golden subset | golden subset | golden subset | full suite, ten shards, with headless C++ Vulkan provider contracts in `rest` |
| `windows-latest / FXC shader validation` | yes | yes | yes | yes |
| `direct3d11-native` | no | no | no | full suite |

The [Windows Vulkan leg](../CROSS-PLATFORM.md#windows-vulkan-leg) holds the Windows place on the landing path,
because Vulkan is the backend a Windows game opens. The FXC check of the shaders for Direct3D 11 needs no
device. It has its own job beside the first Windows leg of a run, so neither waits for the other, and the full
Windows suites leave its tests out. `CI passed` needs both GPU calls, so every selected job is
required. The calls partition the leg table by Metal membership. Each merge-group shard is required by the Metal `full suite`
summary. A GPU-selected pull request runs `Build: Metal test output` on Linux for the three landing shards.
Only `CI passed` waits for it. A full merge group runs `Build: Metal landing test output` on Linux alongside
native staging to supply its own archives. The macOS jobs restore their shard solutions and stage the
verified host library.
The Linux checkout matches the macOS checkout path so test fixture lookup through `CallerFilePath` works.
See the [GPU matrix](../CROSS-PLATFORM.md#ci-matrix-githubworkflowscross-platform-gpuyml) for test filters.

GitHub Actions runs data for 165 runs from 2026-12-07 18:00 through 2026-12-09 01:30 UTC measured a
median 168 macOS runner minutes and 6.5 macOS jobs per passing Product CI pull request. The Metal job
used 81 minutes, including a 69-minute test step. The renderer tooling macOS job used 36 minutes,
including 30 minutes for its headless step. Keeping the full suites for landing saves capacity in the
five-slot macOS pool. See [#1910](https://github.com/APKiwiOrg/KhaozEngine/issues/1910).

### The tests of a landing that need a Mac

A merge group runs on Metal what only a Mac can show, and leaves out the ordinary tests, which passed on Linux in the
pull request. In merge group `52763819474` those were 36,855 of the 58,754 tests that passed on Metal. In
the 75 failed Product CI runs between 6 and 31 December 2026 no ordinary test was red on the Mac alone. The three shards
have the plan `metal-landing` in [`gpu-test-shards.py`](../../scripts/gpu-test-shards.py). It takes

- `KhaozEngine.Render.Tests` whole,
- every test in another project that draws. `GpuFact`, `GpuTheory` and `WorldMapGpuFact` give the trait
  `GpuDevice=Required`, so a new test is chosen without an edit, also in a project that never had one,
- every class or assembly with the trait `MacLanding`. Its value is the shipped project whose macOS code or macOS results
  the tests cover, so the source says why a test is in the set.

| Shipped code | Tests with `MacLanding` | Measured seconds |
| --- | --- | --- |
| App data paths, pasteboard, icon, browser, session and streams of Platform, Updates, Diagnostics, Determinism | `KhaozEngine.Foundation.Tests`, whole | 48 |
| Gestures and windows of Windowing | `KhaozEngine.Windowing.Tests`, whole | 1 |
| Floating point controls of Determinism | `KhaozEngine.FloatingPoint.Tests`, whole | 2 |
| Floating point controls of Physics | `TileWaterTraceMemoEnvironmentTests` | less than 1 |
| Crash reports and start failures of Game | `GameAppCrashReportTests`, `StartupFailureMessageTests`, `StartupFailureProcessTests` | 11 |
| Directory sync of MapDoc | `MapTiledDurabilityTests` | 10 |
| File rules in the saves of TileWorld | `VersionedSaveDeletionTests`, `VersionedSaveRefusalTests`, `VersionedPrefabAndHashTests` | 1 |
| Foliage and terrain results that have to be equal on every system | `FoliagePlatformPinsTests`, `ContactTerrainGoldenTests` | 1 |

The seconds are the summed test durations of that merge group. The set stays under two minutes. A test that the managed
native job of the Mac runs in every pull request that can change its code stays out, such as `SavedWorldJudgeTests`.
A change of `KhaozEngine.TileWorld` always selects that job.

The convention check `mac tests of a landing` turns red for a shipped file that asks for macOS or loads a library of
macOS while no test of the set names its project. Give the class that covers it the trait
`[Trait("MacLanding", "KhaozEngine.Project")]`. `RENDER_COVERS` in
[`check-mac-tests.py`](../../scripts/check-mac-tests.py) names the projects that `Render.Tests` covers.
The check reads names of projects, so it does not see whether a test reaches the new branch. It also refuses the trait
for a project whose change alone starts no Metal job, because the landing would not run the test. `FileSystemPackStoreTests`
of Catalog has none for that reason. Catalog ships no code for macOS. Only the test uses a file flag of macOS, and the
nightly run covers it.

A fault that only managed code on a Mac shows, in a test outside the set, is found by the nightly run on a Mac. That run
and a dispatch keep the whole solution, `rest` included. A selected push without queue coverage does too.

### A landing names every test that no job runs

A skipped test is green, so a test that every job skips looks like one that passes. In the merge queue `CI passed`
reads the result files of the landing with [`tests-without-a-run.py`](../../scripts/tests-without-a-run.py). It turns
red for a test that passed in no job, unless
[`tests-without-a-run.json`](../../scripts/tests-without-a-run.json) has it with a reason and the place where it runs
instead.

- **Skipped in every job.** The message names the test, its project and each job that skipped it with the reason.
- **Selected by no job.** Such a test leaves no skip behind. In a run with every suite, `Linux x64 product` therefore
  lists the names of all tests in the test projects it builds, `tools/` included, and the check compares. The `groups`
  of the list are left out of these names by their trait: `Diagnostic`, `LiveSocket` and `NativeRendererGpu=Required`.
- **A list that is out of date.** An entry is red when its test ran after all or no longer exists. An entry can name a
  class or a namespace, but then none of its tests may run. Where two projects have a test of the same name, `project`
  says which of them the entry means.
- **A missing result file.** A job that runs tests uploads its TRX or CTest files in a step named
  `Keep test results: ARCHIVE`. The check asks the run for these steps, so it knows each archive it must have, and a
  rerun of a job replaces its archive. The product parts keep separate `product-ci-linux-x64-N` and
  `product-ci-win-x64-N` archives.
  A request that fails, breaks off or brings damaged data is repeated after 5, 15
  and 45 seconds, or as late as GitHub asks for with a rate limit. If a file is still missing then, or GitHub still
  shows a job as open, the message says that, and blames no test.
- **A Windows project with no passing test.** A full landing needs a passed result from a Windows
  product part for every project assigned to those parts. Linux and native-only Windows passes leave
  this requirement open.

Only a landing in which every suite ran is judged. A short landing is judged together with the pull request run that it
reuses, if that run has the full-pass marker. Any other landing prints the names and stays green, also when a result
file is missing or damaged, and the next full one is judged. So a landing can turn red for a test that an earlier one
brought in, and the message says so.

The pull request's `CI passed` also looks for unlisted tests with no run. It compares a full PR run with the newest
successful Product CI merge group carrying a full-pass marker. A test that passed in that landing is covered. For any
other test, a landing job must have results for its project and have passed tests that other jobs skipped for the same
reason. The job must have no skips for that reason. A test that skips for `KE_GPU_TESTS` meets the rule in every project
whose source has a test that draws, even when the last landing drew nothing there, because a landing finds these projects
in the source. A test that no job of that landing ran and that
the PR takes off the list produces a warning when it meets the rule, because the PR may have removed the condition
that kept it from running, and only the landing can show that. An unknown project produces a warning too. An entry of
the list whose test ran in the PR fails the check, because a landing runs the same jobs and refuses it. The check
cannot see a reason that only the Mac of the landing has, such as its virtual GPU, so a new GPU test that skips there
alone still reaches the landing. A job that has not finished, failed or was cancelled, and a result file of the PR run
that is missing or damaged, are an error, so that an incomplete run never looks like one without gaps. When the
landing cannot be read instead, the check warns that it did not compare and stays green, because no change of the PR
can repair that.

Scope's `pr-full` output tells the PR check when every PR suite was selected. A selective or held PR and a
label-removal run have an incomplete inventory, so they skip gap detection. When a PR changes a listed test's source file, including on a selective run, the check posts a notice
with its roster entry and asks whether it still holds. The landing still judges whether any listed test ran.

The check does not see everything:

- **A test that runs on one backend only.** It counts as run when one job passed it. The full suites of the
  [Gate 3 run set](../CROSS-PLATFORM.md#gate-3-receipt) cover every backend.
- **A row of a theory.** A theory counts as run when one of its rows passed. A row that every job skips is not named.
- **A test that only a Windows or macOS build has.** The names come from the Linux build, so the check does not notice
  when no job selects such a test.
- **A test that returns early.** It counts as passed. A test that lacks something it needs has to skip with its reason.
- **A native test that no CTest run selects.** Only C# names are listed. `native/ci/required-ctest` requires the GPU and
  render cases by name.

### Merge groups reuse an exact-tree PR run

The queue builds one group at a time, one PR per group. Before the queue, main had not moved between a
PR's last green Product CI run and its landing in 19 of 27 landings (runs API and first-parent main
history, 2026-12-05 to 2026-12-09). In that case the PR run had already tested the exact landing tree,
so the group reuses it for the PR-tier lanes and runs only the per-landing extras. The design
estimate puts a reused group near 45 minutes instead of 108.

`scripts/ci-prior-pr-verdict.py --merge-group` decides whether a PR run vouches for the group. Every
rule must hold, and any unreadable history refuses, so a lookup error never becomes a pass:

- The PR number comes from `merge_group.head_ref` and must name the group's base. The PR head comes
  from the pulls API. The PR head repository and the run's head repository must both be this
  repository. Only `pull_request` runs of the same workflow file count, never `pull_request_target`
  or `workflow_run`.
- The newest completed run for that head is the only candidate, at its latest attempt. Any unfinished
  run for the head refuses. The run must have succeeded, with `Scope` and the workflow verdict passing
  in that attempt. The run listing is read again after the jobs to catch a retry or newer run.
- Tree identity decides. The commit the run's `Scope` checked out, read from its checkout step log,
  must have the group head's `^{tree}`. The Git commits API supplies the tree when the commit is not
  in the checkout. Matching merge parents do not qualify a run with another tree.
- The run's pull request base must be `merge_group.base_sha` or an ancestor of it, and every file that the group changes
  against its own base must be among the files that the pull request changed against its base. This holds for the base
  that GitHub reports and for the first parent of the tested merge commit, because GitHub reports the base that the
  pull request has today. The scopes, the routes,
  the test parts and the comparison of the scene paths all follow from the changed files, so the run then selected at
  least what the group selects. A stacked pull request meets this rule when its run started before the landing below it. A
  file that the pull request takes back to the state of the old base breaks it, and the group runs in full. The numbers
  of the test parts alone prove nothing, because part 1 of two selections can hold different projects.
- A full group scope must come from a content rule, a path that changes shared files, matches no rule,
  or changes the rules or the workflow. A fallback full scope, such as an unreadable base, refuses
  reuse, because the PR run that saw the same diff may have stayed partial.
- Every route the group selects (GPU, terrain, tooling or nav) must have run its required calls in that
  attempt, with a passing job and no failed one. GPU requires both `GPU` and `GPU Metal`. Terrain also
  requires `Terrain format macOS` when the GPU route is absent. Tooling also requires
  `Tooling validation macOS` when the group selects the renderer suite. A hold label skips the wrapper, so a held PR run
  cannot vouch for a route its hold skipped. Product CI requires `Linux x64 product` and every
  `Test: product (N)` part selected by the group to pass in that attempt. `Build: product test output` must
  have passed or been skipped, because the PR run and the group can differ in whether they build the library.
  A selected Windows part also needs its successful `Test: product Windows (N)` job and
  `Build: Windows product test output` in that attempt.
  A failed `Build: Metal test output` also rules out reuse. Older workflows can vouch even if that job was
  skipped or absent.
  A label-removal run reruns only the lanes it releases and carries the rest from another tree.

Product CI's Scope looks the run up before planning. When one vouches and the route lists agree,
`scripts/ci_product_pr_routes.py group-reuse` reduces the plan to the extras. The Linux product build and test parts,
tooling, both water jobs, native build, managed native tests and physics, lint, package, smoke, GPU test
output, native GPU jobs and terrain calls are reused.
A selected GPU route runs only `GPU Metal`, which calls `cross-platform-gpu.yml` with
`legs: metal-native` and runs the three Metal shards of a landing on the retained `osx-arm64` stage that
Scope resolves for the tree. Each shard downloads its managed archive from `group-reuse-run` and uses it
only when its tree record matches the landing checkout. An unavailable archive or tree record sends that
shard through its local build. Every tooling suite is reused, the device tests of the renderer suite on a Mac
included. A native stage miss runs the group in full. In reuse mode `CI passed` requires Scope and the
jobs Scope names in `group-reuse-required`, and accepts a skip of every other job it needs, because
the vouching PR run already validated those jobs on the same tree. It reads that list from its own
`needs`, so a job added to Product CI later is covered. A hand-kept list would fail a reused group in
the queue, and only there, whenever a new job was missing from it. `group-reuse-required` holds
`Test: secrets`, since the group's history differs from the PR run's, `Test: against the base` and the
selected extras. A new per-landing job is the exception and joins the extras in `group_reuse`. Removing a label other than
`ci/product-only` or `ci/gpu-by-dispatch` carries the earlier verdict for every needed job in the
same way. Removing either of those two runs Scope and the lanes it releases, under the scoped skip
rules. `CI passed` fails when an extra fails and gives a scoped verdict with no full-pass marker. Its
summary and the Scope summary name the reused run URL, attempt and tree. Foliage conformance and Windows console
apply the same lookup to their own workflow and verdict. Their PR runs ran every row, so a reused
group skips selection and tests and names the run and tree in its Scope and verdict summaries.

#### Checks against the base

An equal tree says nothing about a check that compares the tree with its base. A stacked pull request that forgot its own
ABI number passes against the old main, where the landing below it raised the number, and has to fail against the new one.
The job `Test: against the base` holds these checks. It runs in every pull request, Linux check and merge group, a reused
group included. A new check that reads a base belongs there.

| What reads a base | In a reused group |
|---|---|
| `check-native-abi-bump.py`, a changed ABI surface needs a higher number | `Test: against the base` runs it again |
| `Test: secrets`, the history up to the tested commit | Runs in every group |
| `tests-without-a-run.py landing`, the results of the group and of the reused run | `CI passed` runs it in every group |
| Scope: segments, routes, test parts, the native and scene paths, the Windows window tests | Chooses jobs and judges nothing. The rule on the changed files covers it |
| Foliage conformance and Windows console | Their base chooses whether they run, and their runs cover every row |
| `run-script-tests.py`, the script tests that name a changed file | Product CI calls it with `--all`, which reads no base |

Nothing else in these workflows reads a base. The version, changelog, dash, prose, file size and test health guards compare
files of one tree. The guards for a release and for the shared package feed read tags and `origin/main`, and no job here
runs them.

The push after a reused landing reuses the group the same way as after any landing, because the
passing merge-group run is at the pushed SHA. Pull requests, pushes, schedules and dispatches never
use this lookup.

Every automatic run tests the stock provider, the one `Register()` seats, which is C++ on Vulkan and Metal.
The job sets no provider variable, as in a game. It takes a verified Product CI library, because a library
built on the test runner has no GPU domain, and fails without one.

Manual Metal runs on `macos-26` can select `control`, `candidate` or `both` with
`metalImplementation`. The candidate receipt requires a verified Product CI `osx-arm64` asset.
See [Metal provider comparison](../CROSS-PLATFORM.md#metal-provider-comparison).

Manual Vulkan runs can also select `control`, `candidate` or `both` with `vulkanImplementation`.
A dispatch with `planFor` set to `pull_request` or `merge_group` plans the jobs of that trigger, to try the
landing shape on a branch. It refuses every other changed input that the trigger does not have, and writes no
qualification record.
The provider tag partitions the strict shards, sync subset and artifacts. Candidate rows stage
a native library from a verified same-repository Product CI stage whose recipe and native
inputs match the checkout. Before no-build discovery and testing, the probe clears the MSBuild
copy source so the probe and suite use the explicit RID copies. The resolver checks the completed
run attempt and the producing jobs' logged artifact IDs and archive digests for every dispatch
stage. The shard summary requires a passing receipt, which reconciles discovery, execution and
GPU host proofs. The receipt
joins each suite validation pump to its native instance, messenger and devices, checking the
layer, sync feature, messenger mode, error and validation subscription and teardown. Deliberate
support probes, pre-device creation refusals and validation fixtures have distinct audit purposes.
The discovery inventory preserves full xUnit names and case IDs before the adapter clips names for
display. Serializable theory arguments expose each expected row before execution. Skip approvals
match the exact assembly, method and reason. Consumer-shaped WorldMap GUI tests
run on stock registration in both arms. The receipt names the provider that their witness test saw. It reports
known stock validation findings with the filed issue, test and exact VUID. The cap and callback
counts keep other validation errors failing the check. The candidate receipt records the first
typed refusal, its wrapper chain and the parity family and owner from the roster. Failed tests
without a matching refusal remain visible. Comparison inventories exclude tests
requiring a separate Vulkan fixture. Full candidate dispatches produce a separate census for the fixture-free native
contracts. The short Product CI textured gate and change-based selection continue independently.

## Decision 7: a tag run reuses the hosted pre-tag gate

Added 2026-10-17. The release ritual dispatches `ci` on `main` at the release commit as the hosted
pre-tag gate, then tags that commit. The tag run used to repeat the whole gate (restore, build, full
test, determinism double-pass, the three SQL Server jobs) before pack and publish, at the same commit,
minutes later, with nothing new to learn.

A `prior-gate` job now runs first on tags and dispatches. It calls `scripts/ci-prior-gate.sh
<github.sha>`, which asks the Actions API for `workflow_dispatch` runs of `.github/workflows/ci.yml` at
that exact commit. A run qualifies only when its `head_sha` equals the tag's commit, its event is
`workflow_dispatch`, its status is `completed` with conclusion `success` for the whole run, its `path` is
`.github/workflows/ci.yml` and both `repository` and `head_repository` are this repository. The newest
qualifying run wins. Two green dispatches at one commit ran the same workflow file over the same tree.

On reuse the tag's `build-test-pack` restores, builds, packs and publishes, and skips the full test and
the determinism pass. The three SQL Server jobs skip too. The reused dispatch always runs them, and a
whole-run `success` means each one executed every selected fact, since each fails when any fact
skips. They never gated publish, so on a tag they were evidence only, and that evidence already sits on
the reused run. The only thing a repeat could add is drift in the `2022-latest` service image between
the dispatch and the tag, which tests the environment, not the engine. The `prior-gate` job logs the
reused run's URL, adds a notice annotation and a step summary line, and each skipping job logs the same
URL, so the release report cites it.

The lookup fails closed. A gh or API error, a response that is not a run list, a `total_count` above the
runs returned (a pagination gap), or any returned run outside the query filters means no reuse, and the
tag runs the full sequence as before. The downstream jobs run under `!cancelled()`, so a failed or
skipped `prior-gate` also leaves them on the full path. Several successful dispatches at one commit are
not treated as ambiguous, because they are equivalent proofs. The job holds `contents: read` for its
checkout and `actions: read` for the query, and nothing else, so the read grant is never next to the
publish token.

Reuse cannot chain. Only `workflow_dispatch` runs qualify, and a dispatch never reuses: on a dispatch the
lookup runs with `--report-only`, which always outputs `reuse=false`. That keeps the real query exercised
on every gate run without changing what the gate runs. A wiring bug that makes the script exit 2 fails
`prior-gate` on the dispatch, which blocks the release before any tag exists.

The reuse rule rests on one invariant inside this file: a `workflow_dispatch` of `ci` runs the full
sequence. Matching on `head_sha` means the reused run executed this same `ci.yml`, so the invariant is
checked by reading the file at the tag's commit. An edit that makes dispatches skip work must revisit
this decision. The cost is one short serial job before `build-test-pack` on tags and dispatches. Covered by `scripts/tests/ci-prior-gate.test.sh`
with a stubbed `gh` (match, no match, failed, cancelled and in-progress runs, other event, commit,
workflow or repository, API error, pagination gap, malformed responses, report-only and usage errors).

### A tag needs a green complete Metal suite

A landing can leave the tests that passed on Linux off the Mac, so a green landing does not show that a release works
there. The job `metal-gate` of `ci.yml` therefore asks for the complete Metal suite at the exact commit, through
`scripts/release-metal-gate.py`. `build-test-pack` starts on a `v*` tag only after it passed, so a refusal costs seconds and
publishes nothing. A dispatch of `ci` on the tag publishes too and is held to the same rule. Away from a `v*` tag the job
reports the state and passes.

- It reads the job `macos-26 / metal-native / full suite` and not the run, because a red Vulkan leg says nothing about
  the Mac. That job needs `Confirm the library source`, so it is not green while the library of the run is unconfirmed.
- Dispatches of `cross-platform-gpu` and nightly Mac runs count. Only a run with the part `rest` holds the complete set. A
  dispatch that plans the jobs of a merge group can lack it and then does not count, nor does a bake or a filtered run,
  which has no `full suite` job.
- The newest result decides, so a red run after a green one refuses and a rerun of the failed jobs can turn it green. A
  rerun that has no result yet refuses, because it took back the result of its run. A first attempt that still works
  changes nothing when another run has a result.
- A run that was cancelled before its first job is a red result too. A later green suite replaces it.
- An API error, a list that is cut off or a run of another repository refuses.

The refusal names the command that starts a suite on the tag. It has no switch to publish without one. A dispatch with
`tier` set to `capture` runs the same tests without the debug layer and counts as well, because GitHub does not say with
which inputs a run started. Covered by `scripts/tests/release-metal-gate.test.py` with a stand-in for `gh`.

## Held pull requests

Held task and integration PRs carry `ci/product-only` until their landing gate. Their PR runs
skip Product CI's GPU, terrain, navigation and other tooling calls. The standalone foliage and
Windows console workflows skip Scope and tests. All three workflows still publish their verdict
jobs, `CI passed`, `Foliage conformance passed` and `Windows console regression passed`.
The ordinary Product CI jobs run normally.

M0 landing drafts may carry `ci/gpu-by-dispatch` when their gate dispatches `cross-platform-gpu`
separately. This label skips only Product CI's GPU calls. Merge groups, dispatches and scheduled runs
use their usual coverage. A held PR run cannot vouch for a route its hold skipped, so a group that selects that route runs in full. Landing and milestone gates carry neither label and run every selected lane.
The Metal leg covers the terrain golden whenever both lanes are selected. A merge group's Metal shards
also cover the macOS foliage fixtures. When Product CI calls it, the Metal leg keeps the
contract of the macOS rows it replaces. Its TRX must show exactly one passing terrain golden row and,
on a sharded or full suite, at least one row of each foliage fixture class, with none skipped. Sharded runs add
the rows up in the summary job. See the
[native correctness workflows](../CROSS-PLATFORM.md#other-native-correctness-workflows).

GitHub attaches labels given at PR creation after the `opened` event, so that first run still starts
every workflow. Label a new held PR before pushing the commit that should skip, or reopen it once
labelled.

Adding a label starts no run. Each label removal starts all three verdict paths in separate
concurrency groups. Product CI runs the calls released by a removed skip label against the current
PR diff, subject to scope and any remaining hold. Its verdict combines those results with the
latest successful Product CI verdict for the same PR and head SHA. An unrelated removal carries
that prior Product CI verdict without releasing any calls. Product CI matches by head SHA when
GitHub omits the PR association for a fork.

Removing `ci/product-only` lets foliage and Windows console evaluate Scope and run any selected
tests. While the label remains, both publish held verdicts. After any other label removal on an
unheld PR, each may carry its newest successful verdict only if the source attempt ran Scope and
checked out the exact synthetic merge for the same PR number, head and base. Missing evidence
or a changed base makes the workflow evaluate Scope and any selected tests again. Both lookups
refresh the run history before using a prior verdict and reject incomplete or changed evidence.

## Dispatch-only GPU qualification

Product CI calls the ordinary GPU matrix for pull requests. The dedicated hosted qualification
routes, the headless Vulkan and packed Metal routes and `desktop-packed`, run only through their own
`cross-platform-gpu.yml` dispatch selections. The `desktop-packed` headless, isolated refusal, window,
Windows Vulkan golden, Showcase and size jobs share one authenticated feed. The size job requires both
publish inventories from every headless RID. The [Gate 3 collector](../CROSS-PLATFORM.md#gate-3-receipt)
runs locally to keep physical evidence private. Its fixtures run in the full Product CI tooling step.
The full PR verdict allows the skipped setup and dispatch-only caller jobs by display name through
`FULL_PR_NON_TEST_SKIPS`. Route inputs and receipts are documented in the cross-platform guide for
the [headless routes](../CROSS-PLATFORM.md#dedicated-hosted-headless-qualification) and the
[packed desktop cells](../CROSS-PLATFORM.md#packed-desktop-gpu-cells).

## As implemented

`KhaozEngine.TestSupport` ended dependency-free: zero `ProjectReference`s, not even the `Primitives`
ceiling planned in Decision 1. `GpuFactAttribute` was the reason a ceiling was planned at all, and it
needs `KhaozEngine.Gpu` (`GpuDeviceContext.CreateHeadless`), so it moved to a third helper project,
`KhaozEngine.TestSupport.Gpu`, discovered mid-implementation rather than planned. That project also
needs `<IsTestProject>false</IsTestProject>`: without it, solution-level `dotnet test` discovers the
xunit-referencing assembly as a test project, spins a testhost against a DLL with no test adapter, and
that testhost crashes, an artifact confirmed unrelated to the split and unchanged by it. No other
helper qualified for `TestSupport` either (the `AllocSensitive` collection markers are empty
`[CollectionDefinition]` classes with no shared state, so each landing assembly just carries its own
trivial copy rather than referencing one), so `TestSupport` itself holds only an anchor class.

Three sanctioned byte-identical duplications, chosen over a cross-test-project reference because each
fixture is small, self-contained, and shared by only 2 clusters, so a reference would cost more
selection precision than the duplication costs in upkeep: `DictionaryCatalog` (`IStringCatalog` test
double, `Foundation.Tests` + `Gui.Tests`), `FakeAppDataEnvironment` (`IAppDataEnvironment` test double,
`Foundation.Tests` + `MapEditor.Tests`), and `GltfTriangleFixtures` (headless SharpGLTF triangle-glb
writers, `Render.Tests` + `MapEditor.Tests`). Each copy carries an in-file comment naming its sibling.

Two known selection imprecisions surfaced after the split, both verified, both now fixed:

- **#211, over-selection (fixed).** `KhaozEngine.Render.Tests` referenced `KhaozEngine.Showcase`, and
  `Showcase` references `KhaozEngine.Audio` for its demo, so an Audio-only change dragged the heaviest
  test project (2,124 tests) into the affected set. The premise that the reference was solely for the
  `DungeonKitAssetTests.cs` kit-asset test was wrong: `Showcase/ShowcaseStringsTests.cs` (internal
  `ShowcaseStrings` via the IVT grant, plus public `ShowcaseApp`) and `Showcase/ShowcaseMenuTests.cs`
  (public `ShowcaseMenu`) also compiled against Showcase. Fix: the two `Showcase/` code tests moved to a
  new tiny `KhaozEngine.Showcase.Tests` project (the only test project that references Showcase now, with
  the IVT grant retargeted to it), and `DungeonKitAssetTests.cs` stayed in Render.Tests but now copies
  the `assets/dungeon/**` kit straight into its own output instead of getting it transitively from the
  Showcase reference. Render.Tests no longer references Showcase, so an Audio change now flags
  {Audio.Tests, Showcase.Tests}, not the heavy Render.Tests.
- **#212, under-selection (fixed).** The architecture tests inspect project definitions independently
  of their project-reference graph. Product CI handles this by selecting full coverage on project-file
  changes.

Release and local test setup use `scripts/build-release-tests.sh`. The explicit outside-solution
`tools/Renderer.Perf.Tooling.Tests/Renderer.Perf.Tooling.Tests.csproj` target owns its offline verifier
process prerequisite. Other solution files acquire that prerequisite only when their resolved roots
include this checkout's actual tooling project. Product CI includes the verifier as a compile-only
root without calling that setup script. `tooling-validation.yml` owns hosted test execution for the renderer
tooling suite. Its five-minute `select` job accepts the suites selected by Product CI for pull
requests, merge groups and untested pushes. The selector watches changed paths, including sources
linked by `RendererPerfShared.props`. A base commit that is missing from the checkout selects every
tooling suite. On a Mac, pull requests and merge groups run only the device tests of the renderer suite, because the
tests of its headless step are the same ones that pass on Linux and Windows. The headless step runs there at night, on a
dispatch and in the benchmark prerequisite call. General
scripts and hooks select Product CI's tooling
stage. Changes to the tooling workflow itself select every tooling suite. Manual dispatch and the
reusable prerequisite validate the requested suite. A new commit on a pull request supersedes older
runs in its PR group. Main pushes, manual dispatches, reusable calls, label removals and reruns use
run-specific groups to protect the renderer prerequisite for paid runs and isolate label changes.
A rerun keeps its old commit and would cancel the current run if it joined the PR group.

The `physics-trace` route runs `tools/PhysicsTrace.Tests` on hosted Ubuntu. The suite checks
named scalar comparisons and stored trace digests with managed inputs. Checkpoint replay
runs with the Jolt adapter's native tests.

The same selector routes Items benchmark inputs to the explicit outside-solution
`tools/Items.Benchmark.Tests/Items.Benchmark.Tests.csproj` suite on hosted Ubuntu. Dispatch selects
`items` independently of renderer. The nine retained Items structural and resident-memory instrument
methods stay in Server.Tests. Ordinary engine builds need no Items acceptance or verifier prerequisite.

Navigation capture research has the same outside-solution boundary in
`tools/NavCapture.Research.Tests/NavCapture.Research.Tests.csproj`. The selector's independent `nav`
route runs its three synthetic fixtures on hosted `ubuntu-26.04` when that project, Movement's
AssemblyInfo, any `KhaozEngine.Movement/PhysicsNav*.cs` source, shared build/package/baseline inputs
or the tooling workflow change. The PhysicsNav sources are watched because the snapshot restore
reflects over `PhysicsNavBake`'s private constructor and reads the capture types. Manual dispatch
also accepts `nav`. All three named Release facts must pass with zero skips before a separately
approved capture or restoration campaign. Reusable validation tests both requested revisions. The
workflow loads staging tooling from its own revision and verifies the native tree of each checkout
that supports staging. Earlier revisions run their navigation facts without staging. The seven
SupportQueryCapture methods and both enabled
and disabled theory rows stay in Movement.Tests and default engine CI. Other production Movement
edits retain their ordinary engine tests without automatically selecting the research suite.

The `coverage` route builds `Coverage.Verify.Tests` once on hosted Ubuntu. The project reference
builds `Coverage.Verify` and makes its executable assembly available to the synthetic CLI process
tests. The workflow checks the inventory and verifies the TRX contains passing process tests and
zero skips.
