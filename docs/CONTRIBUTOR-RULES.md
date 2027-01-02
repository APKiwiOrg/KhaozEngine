# KhaozEngine contributor rules

This living reference holds the detailed repository rules linked from root `AGENTS.md`. The root keeps
the short instructions that must load in every session. Read the relevant section here before work in
that area.

## Worktrees and concurrent development

Engine development is heavily parallel. Use an isolated worktree for code, tests, release work and
substantial documentation. Before starting, inspect `git worktree list`, branches, fetch state and the
target branch. Join an existing matching worktree or create a new one from current `origin/main` after
fetching. If local `main` contains a required unpushed commit, branch from that exact commit.

Use `feature/<short-name>` for features, `fix/<short-name>` for fixes and `<batchN>-promote` for game
promotion batches. Keep the directory and branch names aligned. A self-contained documentation typo,
comment, governance edit or one-line non-API fix may use a clean `main` only when the concurrency check
shows no conflicting work.

In a shared worktree, stage explicit paths and commit with an explicit pathspec. A bare `git commit`
can absorb another contributor's staged files. Never use the shared stash for worktree coordination.

## Engine code and test contracts

- `AppWindow` in `KhaozEngine.Windowing` is the only class that touches a window host's raw
  input. All other code reads the immutable `InputState` snapshot through `InputManager` and
  `Pointer`. Hit testing uses their bounds helpers.
- Render resource creation failures propagate when the frame needs the resource to draw. An optional tier
  or reconfiguration with a correct working image tries its own creation at one boundary, releases the
  candidate on failure and keeps the working path. Latch the refusal until the request changes, expose it
  to consumers and log it once, as described in [Render resource creation failures](RENDER-PIPELINE.md#render-resource-creation-failures).
- A refusal a caller may need to tell apart carries structured members on its exception: a public reason
  enum and the identifiers its docs promise (an entry id, the offending index, a path), filled at every throw
  site. The type belongs to the refusal family that owns the check, a validator or policy, and derives from
  the type thrown before, as `WaterOpticsSurfaceException` derives from `ArgumentException`, so existing
  catches keep working. A refusal for malformed input data whose BCL type would be the sealed
  `InvalidDataException` derives from `MalformedDataException`, and code that handles malformed data catches
  the base. A new refusal in a family adds a reason member at the end of its enum. Public refusal enums are
  append-only from 23.5.0, so existing numeric values never move, because mods and tools built against one engine
  version must keep working. Each family has its own enum with no shared interface. `MapDocumentException` is one
  family with one `MapDocumentRefusal`, one member per rule and the subject in typed identifiers. The message stays developer prose
  and is never a contract. A plain parameter check whose `ParamName` and `ActualValue` already name the
  problem stays a BCL exception. An adapter's status projection remains distinct from the lower refusal
  reason. Classifiers use typed reasons and producer context, never keywords inside user identifiers or
  exception prose. A rule that every implementation of a shared contract enforces, such as an
  `IGpu*` command or resource rule, is one family in the contract's package, and every backend throws the
  same reason for the same input. A collection identifier is a read-only snapshot the exception copies when
  it is set, so neither the caller's source nor a cast of the exposed list can change it. Use `ImmutableArray<T>`
  behind the existing `IReadOnlyList<T>` property. Materialize a fresh array before creating each snapshot,
  because `ImmutableArray.CreateRange` can reuse an immutable input's storage and change record equality
  after collection reassignment. A `ReadOnlyCollection<T>` over an array or list is not a snapshot,
  because its `ICollection.SyncRoot` exposes that storage. A change to a throw
  site's type converts every test that asserts the old exact type in the same change, GPU facts included,
  because they skip in a local run and fail only on the GPU legs. So do test projects outside the solution, such
  as those under `tools/`, because ordinary solution runs omit them. A wrapper that adds context, such as a
  source name, rethrows the inner refusal in its own family with its reason and identifiers and keeps the
  original as the inner exception. It never flattens a known reason into a generic one. When the wrapper and
  the refusal it wraps share one type, one copy method on that type carries the reason and every identifier,
  as `TileWorldException.WithSourceName` does, and a test that sets every public identifier fails by name
  when a new one is not copied. A compound guard selects its reason from the branch that failed, in the
  predicate's own order, and leaves the predicate and message alone. A throw on behalf of a string validator
  takes its reason from the validator's first typed finding, so it converts only once every finding the
  validator can return is typed, and it never stamps a generic reason. A reason names the rule the guard enforces,
  even when an inventory or plan labels it differently, and its name is true on every path that throws it, so a guard
  that runs before a response is classified never reuses a member that claims success. One member keeps one set of
  identifiers at every site, so an integer check and a floating check of the same idea are two members, and a path
  identifier uses one form everywhere, such as a rooted `$.` path. A name identifier is the name the guard reports,
  so a public member that delegates to a guarded member reports and documents the delegate's name. A carrier gets an
  inner-exception constructor only when some site has an inner to pass. A reason that maps to one fixed catalog
  finding code names that code in its docs rather than carrying it as an identifier. An identifier never carries a
  token, a secret, a connection string, key material or a raw response body, and the test that checks a secret is
  absent reads the identifiers and the decoded form of the secret as well as the message. A reason only test code can throw stays off the public
  enum, in a test-only family beside that code. A guard over a producer's or interface's property reads each value
  once, and its predicate, reason and identifiers use that value, because a faulty producer is the case the refusal
  has to describe. A limit identifier is the inclusive limit of the field it names, so a retry at that limit succeeds.
  A catch or status that reads a message is replaced by a reason check only once every thrower behind it is typed,
  keeping every status value and detail text. Code using `MapDocumentFinding.FromException` handles null, because
  consumer code can still throw a refusal with no reason. A custom carrier keeps every public legacy
  constructor for consumers, while a whole-assembly `RefusalConstructorFence` rejects engine calls to those
  constructors, including constructor chaining and provider base forwarding. Each fence has a deliberate
  forbidden-constructor positive control. Legacy chaining uses a nonpublic initialization constructor that
  accepts a nullable reason, never a public unspecified member. Copy completeness tests cover every public
  identifier and owned collection and name any property lost by the copy. An invariant claim must hold for every
  admitted input, including host triggers in the same transaction, host DDL after open and collection interface
  casts. An existing structured refusal keeps its carrier and failure dimensions even at a defensive guard
  believed unreachable. Do not downgrade it to a plain BCL exception. A reader of result streams that host triggers
  can write into checks each result set's shape before reading its columns and proves the stream complete before
  accepting a success outcome. Refusal outcomes keep their historical path. A generated identity comes back through
  an output parameter, never a result set read after DML, because a trigger's result set arrives first.
- A test that reaches a numerical guard, such as a singular matrix, a collapsed cosine or a zero length, never
  depends on floating-point cancellation landing on a threshold or on subnormal inputs. CI runs on x64 and
  arm64, whose fused multiply-add, SIMD and denormal modes differ, so the same input can pass one check on one
  leg and an earlier one on another. Use exact normal float32 values with the arithmetic written out in a
  comment, or a narrow value-taking fault seam beside the guard.
- A test that changes the thread's rounding or flush controls runs in a floating point test assembly, one whose assembly
  name ends in `.FloatingPoint.Tests`, never beside tests that assume the default environment, because two effects
  outlive the test that set the control and no restore inside a test can undo them. Machine code the JIT optimizes on a
  thread with a changed control keeps the changed value for every thread until the method is recompiled, and that
  includes the code under test. A flush control turns subnormal float constants, and `double` folds with a subnormal
  operand or result, into zero. A directed rounding mode changes folded `float` and `double` arithmetic. Probes showed
  both for on-stack replacement and `AggressiveOptimization` on macOS arm64, Linux arm64 and Linux x64 under Rosetta,
  and for tiered compilation off wherever the constant reaches the optimized compile. Native x64 is inferred. Tier-0
  compiles changed nothing. Tier-1 promotions changed nothing either, presumably because the background compiler thread
  had the default controls in those runs. A thread created under a changed control can start with it, as on Linux arm64,
  so a background compiler thread created from one would compile under it (inferred). There are two such assemblies.
  `KhaozEngine.TileWorld.Physics.FloatingPoint.Tests` holds the water kernel's changed-control tests. It is a corpus
  assembly that the water kernel differential job checks class by class, so it takes no other test.
  `KhaozEngine.FloatingPoint.Tests` holds every other one: the determinism scope's tests that start from a changed
  rounding mode, the fan-out determinism tests, support proposal admission, water bed certification, exact fractions
  and descent cell clipping under changed controls. Only the floating point test assemblies compile the mode half
  of `WaterFloatingPointEnvironment` and the `FpPoke` rounding poke, so a default assembly such as
  `KhaozEngine.TileWorld.Physics.Tests` has no API to set a control.
  `scripts/check-fp-control-tests.sh` keeps it that way. It fails a native control setter declared outside its
  allow-list, another half of that class outside the floating point test projects, a project other than a floating point
  test project whose directory holds a control-setting source, any other tracked file whose `Compile` item names one
  (props, targets and projitems included, in either quote style), and a floating point test project that does not
  compile the default-environment guard and its registration test. It reads a declaration split across lines. A
  `Compile` path built on a property it cannot resolve has the part after the property matched from a path boundary when
  a separator follows the property, and from anywhere when the property ends inside a path segment. What remains outside
  it: item lists, metadata and a raw `>` inside an attribute before `Include` are not seen, so a link written that way
  can pass, a project's own `Compile Remove` is not honoured, Markdown files are not read, and machine code a test
  writes and runs itself is not recognised. Product CI runs this source guard with its validation work.
  A validated same-tree reuse skips that work, including this guard. The pre-commit hook runs the guard when a C#,
  `.csproj`, `.props`, `.targets` or `.projitems` file is staged. A class with both kinds of test keeps its name in both
  assemblies, its default tests in one and its changed-control tests in the other, and a body or helper both need is one
  file linked into both. While a control is changed, a test runs only the code under test, its reference evaluator and
  its assertions, writes no test output and starts no thread or task of its own, then restores the control on the same
  thread. The scheduler fan-out test is the exception by design: it checks that the job scheduler enters the canonical
  scope on its workers, so it hands work to pool threads while the calling thread's rounding is changed. The scheduler
  also makes its calling thread canonical for the fan-out, so a pool thread created for it starts canonical. Without
  that scope, on Linux arm64, a fan-out that was a process's first thread pool use left every pool thread with the
  caller's rounding. A test host's pool has always run work, so `ThreadPoolJobSchedulerPoolThreadTests` runs that case
  in a child process of the test assembly, which has an entry point for that. `KhaozEngine.TileWorld.Physics.Tests` and
  both floating point test assemblies fail any test that starts or ends with a changed control, and the guard states
  what it cannot see. The probes behind this are in the consumer guide's deterministic floating point section.
- Engine code steps a `float` by one ULP with `FloatUlp.Down` and `FloatUlp.Up`, never `MathF` or `float`
  `BitDecrement` and `BitIncrement`, and holds no subnormal `float` constant. The BCL steps return `float.Epsilon`
  from their zero branch, and the JIT folds a subnormal constant through the flush mode of the thread that first
  optimizes the method, so one call from a thread an audio or graphics library left in flush to zero changed
  collider bounds and tile ground extents for every thread (#1832). `FloatUlp` steps in the integer domain and
  reads the two zero-argument results from mutable statics, with bits identical to the BCL steps. It is an internal
  copy per assembly: a project sets `<KhaozFloatUlp>true</KhaozFloatUlp>` and `build/FloatUlp.targets` compiles
  `build/FloatUlp.cs` in under its own namespace, so no project gains a dependency edge or public API.
  `KhaozSubnormalFloatRule` in `Directory.Build.props` turns KEFP001 on as an error for every engine compilation
  that does not reference xunit. Default test projects compare against the BCL steps and stay outside it. Both
  floating point test assemblies set it to `all`, because their tests run engine code, frozen copies and helpers
  under changed controls, so no code they compile may inline a BCL step. Their frozen water reference steps with
  `FrozenTileWaterUlp`, a hash-pinned test-side copy that never follows the production helper. See the
  [analyzer README](../KhaozEngine.CodeHealth.Analyzers/README.md#subnormal-float-constants) for what the rule
  flags and cannot see.
- A GPU test and a golden bake draw with the default renderer, which is what games get. The choice stays internal,
  because the managed renderer goes: no public member selects or reports it. A test names `RendererKind.Managed` or
  sets `KE_RENDERER=managed` only when it reads managed objects, is one arm of a paired row or tests the choice, and
  `scripts/managed-renderer-tests.txt` lists it with its group, number and reason. A row that is red on the native
  renderer is a renderer defect, never a reason to pin it. `scripts/check-managed-renderer-tests.py` fails CI on a
  mention that is not listed, a stale file or a count above the number found. Adding a file or increasing its count
  requires the reviewer to accept the updated list. A test that wraps a GPU device can draw with the managed renderer
  without naming it, which the check cannot see.
- A test that can skip on the hosted Vulkan legs needs a row with its skip reason in `scripts/vulkan-suite-roster.json`,
  or the receipt of the leg fails after an hour. `scripts/check-vulkan-skips.py` finds a missing row in seconds. It
  counts every fact attribute as one that can skip, unless its `RUNS` set names it, and every data attribute that is
  not in `DATA`. A renamed test takes its row along. An attribute that skips under one provider or one compiler is
  listed in `PROVIDER_SKIPS` or `COMPILER_SKIPS`, and its row must carry that condition and the text of its constant `Reason`.
  The check finds test attributes by name, so it refuses an alias for one and a class whose name lacks the ending
  `Fact`, `Theory` or `Data` of its base.
- `scripts/check-required-test-names.py` checks listed managed cases against the C# test sources. Update the
  listed name when a test method or a theory parameter changes. The check covers the native required tests, all
  three TileWorld companion declarations, the Metal and Vulkan rosters, and the native gate's MoltenVK list.
  It runs without a build in CI and in both working and final native gates when its inputs change.
  A changed theory row value requires a test run to detect. A listed test must not stand behind `#if`. The same script refuses a test of a native category
  whose attribute skips by operating system alone, because the native suites refuse a skipped case on that system.
  Use `[WindowsNativeFact]` or a discoverer that collects the test only where it runs.
- The rows of a theory are known before the run. Leave `DisableDiscoveryEnumeration` out and use data that xUnit can
  serialize. Otherwise the test list has one entry and the run many results, and the full GPU suites refuse that,
  because a missing row would go unnoticed. `scripts/ci-product-trx.py` finds such a test in the pull request.
- A test that needs private state uses an internal `<Thing>ForTests` seam beside the type, never reflection.
  A seam returns the narrowest thing the test reads: a value, a count, an identity predicate or token, a
  snapshot copy or a genuine read-only view. It never returns a live mutable collection behind an
  `IReadOnly*` type, because a cast would let a test change engine state, and it returns a whole owner only
  when the test needs that exact object, documented as borrowed (never dispose, never mutate). A test that
  injects a fault calls a narrow internal method named for that fault and taking values. Seams never change
  behaviour.
- New behavior gets a headless test in the matching `KhaozEngine.<Area>.Tests` project. Use the rump
  `KhaozEngine.Tests` project only for genuinely cross-cutting contracts. Declared namespaces remain
  `KhaozEngine.Tests.*` and new test projects set `<IsPackable>false</IsPackable>`.
- A test project references only the engine projects it uses. Push CI selects affected tests from the
  reference graph, so a broad reference silently turns targeted validation into a larger and less
  useful slice.
- A test that writes process-global state joins a collection whose definition sets
  `DisableParallelization = true`. The collection name alone only serializes members of that named
  collection against one another. Existing patterns include `gui-theme-global`, `ClipboardSerial`,
  `LoggingSerial`, `AmbientLocalization`, `AllocSensitive` and `NativeDeviceLifecycle`.
- A new allocation assertion measures through `AllocationRegion` or `AllocationMeasurement` from
  `test-shared`. Its project imports `test-shared/AllocationMeasurement.props`, which also runs the
  assembly under `SerializedReportingTestFramework`, and the test joins a collection whose definition
  sets `DisableParallelization = true`. The region refuses to start in a collection that runs beside
  others. See [`test-shared/README.md`](../test-shared/README.md).
- ULP-sensitive locomotion tests sweep start offsets across a tread or contact boundary. A single
  start phase can hide penetration or stalls. Skip lists derived on arm64 are not portable to x64,
  where SIMD width can change the last bits of a sweep result. Derive expectations from the body
  model and check them across the start phases.
- Geometric stop bounds retain at least half the contact skin before the analytic contact. Requiring
  contact minus the full skin pins backend sweep precision. Any escape from a progress assertion for
  a `Held` start or stall must assert its specific cause, such as the support query's refusal status.
  A zero-progress tick alone does not justify the escape.
- Each concurrently running movement test class owns its `GroundMoveContext`, including flat-world
  fixtures. The context is single threaded and retains mutable step state and cached bindings, so
  separate test classes must not share a static context.
- `KHAOZ_GROUND_PIECES=<file>` cuts every map of a movement test run into pieces and appends the counts there. Filter
  with `WholeMapOnly!=NativeMap&WholeMapOnly!=Refused&WholeMapOnly!=NoTimeLimit`, because those tests need a whole map.
- A GPU test class that captures more than a few images shares one lazily created `Scene3D` through a
  class fixture. It also carries a parity test that ages the shared scene through several
  configurations and compares it with a fresh snapshot scene. `OceanFocusScene` is the reference.
- The test-health ratchet enforces per-file KETEST001 exception-message assertions and KETEST002
  non-public reflection counts in `.testhealth-baseline`. The baseline holds exemptions only, so any new hit
  fails the build. Growth requires owner approval. A legitimate
  wording or structural-reflection contract uses an owner-approved `exempt <rule> <path>` entry with a
  `#` reason above it, never a suppression. Ratchet down with
  `build-slot --kind test --heavy --label testhealth-update -- sh scripts/check-test-health.sh --update`.
  KETEST003 is a report-only review aid, outside the baseline. A review of all 474 findings found about
  a third real, because loops over local tables and test-owned case helpers look possibly
  empty to a syntactic check. It needs a precision of at least 18 of 20 before it can be enforced. See the [analyzer README](../KhaozEngine.CodeHealth.Analyzers/README.md#test-health-ratchet)
  for rule boundaries, baseline grammar, script modes and consumer adoption. Analyzer tests use
  `KhaozEngine.Tests.CodeHealth`.
- `[Trait("Category", "Diagnostic")]` marks on-demand probes. Default CI excludes their timing and
  cost workloads, including renderer methods with method-level traits. Run them through the
  `cross-platform-gpu` dispatch input `renderTestFilter` set to `Category=Diagnostic`, or narrow it
  with `Category=Diagnostic&FullyQualifiedName~TemporalResolveCostPerfGpuTests`. Existing GPU
  capability gates and software-adapter refusals still apply. Software runs prove correctness, not
  hardware performance. Paid runs retain their separate authorization contract.
- Four renderer checks remain in default CI without Diagnostic traits:
  `ShadowRerecordBenchGpuTests.Compacted_refit_preserves_the_atlas_from_drawing_every_caster`,
  `ShadowRerecordBenchGpuTests.The_hold_releases_on_a_cadence_the_threshold_predicts`,
  `ShadowCascadeCullPerfGpuTests.A_small_caster_fixture_draws_fewer_instances_with_culling` and
  `OceanFftPingPongPerfGpuTests.The_fft_ocean_costs_no_steady_state_gpu_drain`. Atlas equality stays
  byte-exact and the hold cadence retains its 400-frame observation horizon. Cascade draw counts
  and managed FFT stall counters use small fixed frame bounds, described in
  [`RENDERER-PERFORMANCE.md`](RENDERER-PERFORMANCE.md#default-correctness-and-on-demand-probes).
- CI runs Release. Local `dotnet test` defaults to Debug. Tests around `Debug.Assert`,
  `[Conditional("DEBUG")]` or `#if DEBUG` need a Release run and a configuration-independent
  observable.
- Player-facing text resolves through `StringId` and the localization catalog. Prefer `LocalizedText`
  at GUI sinks. Developer-only output and non-localizable tokens use the explicit raw escape hatch.
- Every engine table records when each row was created, and every table whose rows change after insert
  also records when each row last changed. The store sets both in the statement that writes the row,
  from the clock it stamps its other times with, never through a column default. A column that already
  holds the insert time is the creation time. A migration gives a legacy row an exact time it can prove
  or NULL, never a guess. `journal_snapshot`, replaced whole by compaction, is the one exception. See
  [`design/ROW-TIMESTAMPS-DESIGN-2026-09-28.md`](design/ROW-TIMESTAMPS-DESIGN-2026-09-28.md).

### File-size ratchet

KESIZE001 and KESIZE002 are a design pressure, not a formatting target. Put new behavior in its own
type. Do not split a cohesive file at an arbitrary line. A baseline increase or exemption is the
owner's decision and requires approval. Ratcheting down is free through
`scripts/check-file-size.sh --update`.

An `exempt <path>` entry is for a file whose size grows only when fixed-form data grows. It is not for
a screen, frame loop or test fixture that gains lines with each feature. Inspect history when the
classification is unclear. The detailed rationale lives in
[`design/FILESIZE-ANALYZER-DESIGN-2026-07-20.md`](design/FILESIZE-ANALYZER-DESIGN-2026-07-20.md).

## Writing tests

Every test guards something distinct: a contract, a rule, an owner ruling or a past regression. These seventeen
rules bind this repository and every game repo. The reasons and worked lessons behind them are the owner's
private standard and are not published here. Agents receive them when they work on tests. The headlines are
listed so a rule can be cited by number.

1. **Decide the test is needed, then find the existing one.**
2. **Test the rule, not the value.**
3. **One guard per owner ruling.**
4. **Assert the contract, not incidental detail.**
5. **Validate every shipped item through one validator.**
6. **Use the shared fixtures.**
7. **Name the regression.**
8. **Exact values where they are the contract.**
9. **Absence checks and documented diagnostic values stay.**
10. **A test must be able to fail.**
11. **Never delete or weaken a test without evidence.**
12. **Timing never gates default CI.**
13. **No sleeps, retries or bigger budgets for flakes.**
14. **Tooling tests live with their tooling.**
15. **A refusal test breaks one rule.**
16. **Cross each real boundary once.**
17. **A test owns what it touches.**

In this repository:

- KETEST001 and KETEST002 enforce rules 4 and 9 as build errors against `.testhealth-baseline`, and
  KETEST003 lists rule 10's possibly empty loops in report mode only (see the "Test-health ratchet" bullet
  above and `KhaozEngine.CodeHealth.Analyzers/README.md`). KETEST001 cannot tell a documented diagnostic
  value from prose, so a rule 9 value moves onto a structured member of the thrown exception (the refusal
  bullet under "Engine code and test contracts") and the test asserts that member. It is never a deleted
  assertion and never an exemption.
- Rule 10 for CTest cases that guard C++ and for C# tests that guard C# is shown with
  `python3 -B scripts/native-break.py LIST.toml` on macOS or Linux, not by editing a source, building it and restoring
  it by hand. Give each fault a name, a file, the old and new text and a list of tests. The runner tries them in
  order. One of the named tests must fail. The top of the script describes its keys. It exits with 0 only when every
  fault was caught, with 1 when one was not, and with 2 for a list or build it refuses.
  - A [catch](../native/README.md#deliberate-faults) requires the same entry to pass twice without the fault
    and fail twice with it, alternating clean and faulty runs. Unexpected hangs, crashes, missing results and
    failures before reaching the fault are inconclusive. Set `expect = "hang"` or `expect = "crash"` to require
    that specific outcome. Disabled CTest cases and unsupported setup or result rules are refused.
  - C++ faults read the finished [development build](../native/README.md#local-development-build), or another Clang
    build given with `--build`. C# faults read the Release output of their test project. The tool refuses either one
    when a build of the tree would still change it, so build it first, and again after a commit.
  - A fault inside an ordinary function is compiled once with the others, behind a guard. Everything else gets a build
    of its own, `constexpr` functions included. Set `own-build = true` for a fault about floating point contraction,
    inlining or data layout, because a guard can hide it. Each such fault compiles every object that reads its file and
    that a named test links, so a fault in a widely read header costs minutes. The first line of a run says how many.
  - C# constants, default arguments and signatures are compiled into the projects that use them. When a fault changes
    one, the tool compiles those projects again too. It uses xUnit v2 from the test output and applies the managed
    codec settings unless native tests are enabled.
  - `--list` names the faults and their build types. `--jobs` controls compiler concurrency only.
  - A run is never evidence for a gate. The tests still have to pass in a shipping build, which Product CI makes.
  - Run `scripts/tests/native-break.test.py` for validation and cleanup, `scripts/tests/native-break-verdicts.test.py`
    for C++ verdicts, `scripts/tests/native-break-clean.test.py` for the clean side of a fault and
    `scripts/tests/native-break-workspace.test.py` for what one fault leaves to the next. They need
    Clang, CMake and Ninja. The C# checks in `scripts/tests/native-break-csharp*.test.py` need NuGet and the .NET 11 SDK
    beside .NET 10.
- Rule 12's category is excluded by every default filter (`product-ci.yml`, `ci.yml`,
  `cross-platform-gpu.yml`). Run it on demand with the cross-platform-gpu `renderTestFilter` input set to
  `Category=Diagnostic`. Issue #491 is the precedent: a wall-clock bound that flaked on a loaded shared runner.
- Rule 13 also covers a bounded wait for work beside the test. Start such work, and whatever releases it, with
  `DedicatedThread.Run` from `test-shared`, never with `Task.Run`. On a busy runner the thread pool has no free
  thread, so the work starts too late and a correct product turns the test red. See
  [Work beside a test](../test-shared/README.md#work-beside-a-test).
- Rule 14's reference is `tools/Renderer.Perf.Tooling.Tests`, outside `KhaozEngine.slnx`. It runs on the free
  `tooling-validation.yml` workflow when its own inputs change, never in the engine full suite. `tools/Items.Benchmark.Tests`,
  `tools/NavCapture.Research.Tests` and `tools/PhysicsTrace.Tests` follow the same pattern. Which project a tooling family lives in is the owner's
  decision, family by family, and moving one means out of the engine's default CI run, never deletion.
- Rule 6's shared helpers include `test-shared` (allocation measurement, serialized reporting, work on a thread of
  its own) and each area test project's fixtures. Process-global state still needs a `DisableParallelization`
  collection (see above).
- A test that no job of a landing runs turns `CI passed` red. A full pull request run also checks for gaps
  against the last full landing. Let a job run the test, or put it into `scripts/tests-without-a-run.json`
  with the reason and where it runs instead. A job that runs tests uploads its result files in a step named
  `Keep test results: ARCHIVE`. See
  [the check](design/CI-SELECTIVE-TESTS.md#a-landing-names-every-test-that-no-job-runs).
- A landing runs an ordinary test on a Mac only when it draws or has the trait `MacLanding`. Shipped code for macOS needs
  `[Trait("MacLanding", "KhaozEngine.Project")]` on the test class that covers it, or a convention check is red. Keep the
  marked tests short, since the whole set has two minutes. A new attribute for tests that draw gives the trait
  `GpuDevice=Required`, as `GpuFact` does. See
  [the set](design/CI-SELECTIVE-TESTS.md#the-tests-of-a-landing-that-need-a-mac).

Mark headless physics conformance cases that must run on every shipping native RID with
`[Trait("Category", "NativePhysics")]`, and build their worlds through `test-shared/PhysicsBackendWorlds.cs`,
which always creates Jolt. A missing native library fails with the loader's typed refusal, never a skip.
[Native managed-test staging](../native/README.md#native-backed-managed-tests)

## Dependencies and package structure

The authoritative package and umbrella catalog is [`PACKAGES.md`](PACKAGES.md), one row per package
linking that package's own README. Its `Depends on` column is curated, so the exact edges are each
csproj's `ProjectReference` set and each umbrella csproj. A new package adds its row there, in the area
it belongs to. Do not maintain another package list here or in the root README.

The render stack starts at `Primitives`, then `Gpu`, `Windowing`, `Render2D` or `Render3D`, then `Gui`
and game packages. GPU-free Foundation packages sit beside it. The server stack starts at
`Simulation`, then `Netcode`, `Replication`, `Sharding` and `WorldStore`, then `NetWorld`. `Ecs`
depends on `Simulation`. Optional physics and persistence backends stay explicit references. The
umbrella packages are code-free dependency groups.

Wrap third-party libraries behind dependency-free engine seams with opt-in backends. Read
[`DEPENDENCY-SEAMS.md`](DEPENDENCY-SEAMS.md) before adding or changing a dependency edge. The package
id is `KhaozEngine.Sharding`, not `KhaozEngine.World`, because a World package shadows the ECS type.

## Build and CI

Changes to main land through the GitHub merge queue. Require the GitHub Actions checks
`CI passed`, `Foliage conformance passed` and `Windows console regression passed`.
After review, use T3's auto-merge option or run `gh pr merge N --merge --auto`, where `N` is
the PR number. Auto-merge adds the PR to the queue once its checks pass. For an already green PR,
the [`enqueuePullRequest` mutation](https://docs.github.com/en/graphql/reference/pulls#enqueuepullrequestinput)
is the fallback and takes the expected head SHA. The queue runs PR code with the repository token,
so only maintainers may enqueue PRs.

The queue tests the combined changes at the current target branch tip. Lanes can enqueue without
merging main into their branches to retest. If the queue ejects a PR, read the failed or timed-out
merge group check in the PR timeline. Fix the failure or resolve the timeout, wait for any new PR
checks, then enqueue again.

A merge group whose tree and base match a same-repository PR run that passed every route the group
selects reuses that run. `Test: secrets` scans history on every Product CI run, including a reused tree, except a label removal that carries the prior verdict for the same head.
The Metal shards of a landing run when the GPU route is selected. Foliage
and Windows console skip their test jobs on reuse. A fork PR, a held route the group selects, a
fallback full scope, a newer failed attempt, a retained-stage miss or any lookup failure runs the group
in full. The rules are in
[Merge groups reuse an exact-tree PR run](design/CI-SELECTIVE-TESTS.md#merge-groups-reuse-an-exact-tree-pr-run).

`Nightly Mac` runs the complete Metal and headless renderer tooling suites at 21:10 UTC, and then the strict header
check. `Nightly Windows` runs the complete Windows Vulkan suite at 21:25 UTC. Each runs its tests when main has changed
since its last green result.
Red, cancelled or missing nights are recorded in that platform's issue. See [Nightly results](CROSS-PLATFORM.md#nightly-results).

Product CI runs the managed native tests in `Test: native-managed-<rid>` against the shipping stage
and fixture archive uploaded by `Build: native-<rid>`. Each RID has its own build and managed test job
so stage consumers can proceed when the matching build passes. For macOS, a Linux job compiles the
registered managed tests after Scope and archives their portable Release output. The Mac job checks
the archive's tree, stages the Mac library and fixtures, and runs the assemblies with VSTest.
`Test: native-worlddata-<rid>` runs the native world data tests of Linux and Windows beside the build. The package waits for all four
builds. A failed or cancelled required build fails `CI passed` and its selected consumers cannot pass
by skipping. Retained-stage consumers require a successful producer run.

`Build: native-win-x64` uploads the Vulkan wait, window and stale ABI test DLLs separately from the shipping stage.
The Windows native branch check builds them and looks for three entry points of the wait DLL in its PE export table.
Only the Windows Vulkan `rest` shard downloads these fixtures. It uses the Product CI build that made its
verified stage and keeps discovery and execution evidence for the managed cases. See the
[Windows Vulkan leg](CROSS-PLATFORM.md#windows-vulkan-leg).

Native builds of pull requests and merge groups can reuse compiled objects. The Native library workflow saves the
objects of Linux and Windows from the library run and those of the Mac from the tested landing, and keeps one copy of each
on `main`. The comparison of each platform controls its reuse, and an open issue labelled `native-object-cache-off` can disable it. See
[Object cache of Product CI](../native/README.md#object-cache-of-product-ci) before you close one.

Held task and integration PRs carry `ci/product-only` until their landing gate. Product CI runs
normally while the [held validation lanes](design/CI-SELECTIVE-TESTS.md#held-pull-requests) skip
their PR jobs. M0 landing drafts may carry `ci/gpu-by-dispatch` when their gate dispatches GPU
validation separately. Landing and milestone gates carry neither label and run every leg.

Run from the repository root:

```sh
mkdir -p local-feed
sh scripts/build-release-tests.sh KhaozEngine.slnx
dotnet test KhaozEngine.slnx -c Release --no-build --filter "Category!=LiveSocket&Category!=Diagnostic"
```

The Release wrapper stages a verified host `khaoz_native` library before building. Physics tests
require the `physics` domain. Test projects that reach Terrain, TileWorld or MapDoc through project
references also require `worlddata`. Test projects that reach Render3D require `render` for CPU operations
such as preparing rigid meshes. The `render` domain depends on `gpu`. Use the wrapper or set
`KhaozNativeLibPath` to a verified host library directory for a direct build. See
[local stages](../native/README.md#native-backed-managed-tests) for how the wrapper finds or builds the library.
The wrapper fails when it cannot stage a required library. Library-only staging keeps the managed
image comparator for ordinary source tests.

The [shared Metal test build](CROSS-PLATFORM.md#ci-matrix-githubworkflowscross-platform-gpuyml) sets
`KhaozNativeStageLater=true` to compile the reduced Release solution while the native build runs.
It compiles under the hosted Mac checkout path to preserve `CallerFilePath` fixture lookup. Each shard
of a reused landing fetches the archive from the vouching PR run, checks its tree record and compiles
locally if the archive is unavailable or its tree cannot be verified. Each Mac restores its shard
solution and selects and stages the verified `osx-arm64` library under the
[native stage rules for test builds](../native/README.md#verified-staging-and-packaging).
`dotnet test --no-build` still checks the output library and required domains before starting VSTest.

`Build: product test output` of Product CI uses the same property for the Linux test parts and `Linux x64 product`, and
packs their output with `scripts/ci-product-output.py`. A new step of `Linux x64 product` that tests another project
needs it in `product_outputs` of `scripts/ci-product-build.py`. A job stages its unpacked output with
`dotnet msbuild SOLUTION -t:StageNativeTestOutput -p:Configuration=Release -p:VSTestNoBuild=true`. Change the number of
parts only through the weights in `.github/ci-projects.json` or `MAX_TEST_PARTS` in `scripts/ci-product-build.py`. The rules
are in [Decision 5](design/CI-SELECTIVE-TESTS.md#decision-5-product-and-release-validation).

### Linux check

Run `python3 -B scripts/linux-check.py` from a clean, committed branch other than main. It pushes the branch
to origin if needed, starts the check and prints the run URL. A new Linux check cancels the older run of
the same mode on that branch. While 40 or more hosted jobs run it waits about 20 minutes, so start it in the
background. The limit is 60 jobs at once, and the merge queue needs room.

The check runs the Product CI Linux jobs selected by the branch diff against main, including the Linux native
and Vulkan jobs when selected. When library sources changed it also builds the library with the runner's own GCC, as
`foliage-conformance` does. It omits macOS, Windows, the native package and its smoke tests, and the
separate GPU, terrain and tooling workflows. The branch check gives early feedback. Merge evidence comes
from the required Product CI run.

With `--tooling` it starts only `Test: tooling`, which runs the whole script manifest and gives no Product CI
verdict. See the [Linux check design](design/CI-SELECTIVE-TESTS.md#linux-check).

Use `python3 -B scripts/linux-check.py --windows native` for an MSVC compile or native CTest failure.
Use `python3 -B scripts/linux-check.py --windows managed` for a managed Windows failure. The latter
builds and runs the Windows product parts selected by the branch diff. Both use hosted Windows
runners, with an Ubuntu scope job for the managed check.

The hosted full managed checks took about 12 to 14 minutes with a retained native stage. The
native check took about 28 minutes with its two CTest jobs running in parallel.
[Managed check timing](https://github.com/APKiwiOrg/KhaozEngine/actions/runs/52880785964)
and [native check timing](https://github.com/APKiwiOrg/KhaozEngine/actions/runs/52876294049).

### Hosted timing

Time code with the `Hosted timing` workflow, because a number from a shared desktop is noise. Start it by hand:

```sh
gh workflow run hosted-timing.yml -f ref=<branch or SHA> -f project=<path of a console .csproj> -f arguments="<words>"
```

It builds the engine, the shipping native library and the program of that ref in Release, then runs the program in one
to five jobs (`repeats`) on standard Linux or Windows machines (`systems`). Each job may take 45 minutes. Output,
processor name and load stand in the run summary and in the artifact `timing` for seven days. `native-target` also
builds one CMake program. The program finds it in the folder `TIMING_NATIVE` and leaves files in `TIMING_OUTPUT`.

A number depends on what the process ran before it. Warm up before comparing code, also time each case as the first one
of a new process, and say which of the two a number is.

It measures and never judges. A job fails when the program does, so a program never fails because of a time, and no
gate reads a run. The timing program stays on its branch and never lands. Compare both sides inside one job, because
each job can get another processor. Load and stress runs stay with `stress-test.yml` and the owner's permission. When
the build of one system fails, the other is still timed, the run is red and its report names the system without a
result. A pull request that changes `hosted-timing.yml` runs it once by itself, on both systems.

### Native gate

`python3 -B scripts/native-gate.py` checks a branch of native work on macOS or Linux. It compares the working tree,
new files included, with the commit the branch left `--base` at, `origin/main` unless you name another. It looks that
commit up once, prints it at the start and in the verdict, and keeps it to the end when a merge moves `--base` meanwhile.

| Run | Preset | Steps | Use |
|---|---|---|---|
| `native-gate.py` | `macos-arm64-dev` where the host has a dev preset | The conventions, and those the change seems to reach by folders, the project graph and file names. It can miss a test | While working. Never evidence |
| `native-gate.py --final` | The same. In CI every run takes the ordinary preset | The conventions, and what Product CI cannot show | Before a merge. Evidence about a commit, so it refuses uncommitted and untracked files |

`--final` takes the native build, tests and checks, every Metal and Vulkan suite of the host, and lint of the sources
the branch changed and of all that only a Mac compiles. Those are Objective-C sources, and sources with `metal` or
`cocoa` in their path or `__APPLE__` or `metal_stdlib` in their text. A changed header is linted through one source that
reads it, and one with such text through a source for each set of macros that its readers are compiled with. This lint
takes no precompiled header, unlike that of a working run, so nothing that only a Mac compiles can hide behind one. The
native lint job of Product CI fails when a build file names a source for a Mac alone that this rule misses. The gate
leaves out whole areas only. After a change of nothing but prose it runs the conventions and the whitespace check of Git
alone. Without a change under `native/`, `build/`, the tool lists or the gate it leaves out the native tests, the native
checks and lint.

**Include check.** The precompiled headers of the dev preset make the build faster and leave every calculation the same,
which the nightly Mac run [checks](../native/README.md#strict-header-check). One check is lost: a source compiles although
it misses an include, because the header brings it along. A final run with that preset therefore asks GitHub once, at its
end, for `Build: native-osx-arm64` of Product CI, which compiles without the headers. It reads the runs of exactly the
commit it checked, the newest first, and the newest attempt of each. A job that was left out, was cancelled or took the
library over from another run says nothing about the code, so the next older run answers. A red step fails the run
whatever the answer is.

| Include check | When | Exit code |
|---|---|---|
| green | The job passed | 0 |
| red | The job failed, for whatever reason | 1 |
| open | The job is not finished, no run of the commit has one that says anything, or GitHub could not be read | 4, no evidence |

The verdict and `summary.json` name the job with its address. A pull request compiles GitHub's merge of the commit into
main, so the verdict names that merge and says whether its `native/` is the same. The gate never waits for the job. After
an open answer run the same `--final` again on that commit once the job is done. It takes every step from its receipt and
asks again. A change without a file under `native/` needs no answer, and Linux and CI build without the headers.
[`check-native-dev-sources.py`](../native/README.md#local-development-build) finds a missing include in the changed
files before Product CI does.

Both runs take every check of `scripts/check_conventions.py` on every change, each as a step with its own log and
receipt, so a finding there does not wait for `Test: conventions` of Product CI. The gate shows them new files that Git
does not hold yet.

Both runs also take the Python tests that `Test: native-lint` starts from `native/scripts`, each when a file it reads
changed, such as a list of required tests. The gate reads their names from `product-ci.yml`. The verdict leaves those
that take minutes to that job.

After the native build the checks, guards and lint run first, all of them to their end, so one run shows every finding.
The native tests, the managed build, the managed tests and the GPU suites start only when all of those are green. A
finding there means a changed file, and what ran after it would have to run again. `--go-on REASON` starts them all the
same, for example when the finding is in a file that the library and the tests do not read. The verdict and the run's
`summary.json` keep the reason, and a red step stays red.

Nearly every native change reaches all managed test projects that load the library, over three hours of tests. A
working run takes the tests of the projects that changed themselves and then the shortest ones, 15 minutes by their
measured times. The verdict names the projects it leaves to Product CI. When the change is about one of those, run the
classes that matter yourself.

Measured times come from the last five runs on this machine, in all worktrees. The gate takes the middle one, so that
one run on a full Mac does not cut the suites into more parts for good. A step of a minute or more says in the verdict
which load it had and how many parts of the same run went on beside it, at its start and at its end.

On macOS, the local working and final gates can reuse SDL's compiler and SDK probe answers from another
worktree. Each preset has its own answers. The store holds boolean results from successful clean configures
under `$XDG_CACHE_HOME/khaozengine/native-gate/configure-probes`, with `~/.cache` as the default cache home.
The lookup runs only when the gate has to configure. For a configured working build, Ninja handles listing
edits. An edit of a source or a header runs no configure. A final build uses the same folder and configures from
scratch when its configure inputs changed, its CMake cache was edited or CMake ran there since for anything else, such
as a working run. A working run accepts the configure of a final run.
The gate removes the cache and CMake's own files itself, because `cmake --fresh` deletes the objects of the top folder
with them. Ninja then compiles only what changed.

The gate looks up and captures answers inside SDL's project directory. The key includes the variables and cache
SDL sees there, its vendor inputs, the selected tools, the SDK, the build of macOS and `SOURCE_DATE_EPOCH`. A variable whose name is
all lowercase counts only when SDL's own files mention it, so a new list in one of our listings keeps the answers.
The configure runs in a language of its own, because agents start with different ones. A tool counts by its path, file
number, size and times but not by its volume, which macOS numbers anew at each start. The gate runs the checks
directly for a custom toolchain, user preset, probe search path, visible probe library target, or project-supplied
SDL hook. Sharing requires `SDL_HIDAPI_LIBUSB=OFF`. The store trusts that no listing replaces CMake's own check
commands, the gate refuses first-party functions and macros outside the `khaoz_` namespace and the two existing GPU
test helpers, and Product CI probes for itself. Qualified builds and direct configures in empty build folders also
run their own probes. To clear a configured folder's answers, run its CMake configure with `--fresh` directly or delete the
build folder. The gate starts a fresh unseeded configure if the same folder later runs in CI.

Under the same conditions the gate keeps what CMake found out about the four compilers and about threads, in
`compiler-answers` beside them. The key is the compiler, the SDK, the version of CMake, the presets and the domains. It
keeps a detection only when every answer was yes, so a no is always found out anew. When a tool that CMake missed is there
by now, it detects again as well. CMake's cache is the same either way. A detection also leaves variables of its own that
no cache holds, so each toolchain has two keys of SDL answers, and each of them fills once.

The native build takes objects that another worktree compiled from the same input. The
[object store](../native/README.md#object-store) says what makes an object equal, where the objects lie and how to empty
the store. The verdict says how many compiles it answered, or why the build was a plain one. `--final` uses it as well,
because Product CI builds the same commit without it. `--no-object-store` compiles everything here.

The gate uses the host's measured class times to divide long managed suites. It aims for about 110 seconds per
part, including test-host startup, and gives any longer class its own part. The last part runs every class the
other parts leave out. Worktrees share the split. The gate renews it when it misses a measured class or a part of
several classes takes more than 150 seconds, so a busy machine does not change the filters and drop their receipts.
A complete test result supplies class times even when a test failed.

On macOS every step that draws uses a Metal shader cache folder that no other running step has, of any worktree. Metal
can truncate a file that another process has mapped, and that process then can die in `MTLCompilerFSCache`. The folders
are `khaozengine-gate-<number>` below `getconf DARWIN_USER_CACHE_DIR`. A step takes the lowest free one, so they stay
filled, since an empty one can double the time of a step. One that a stopped run left is free again after a day.

The native tests are three steps, so each has a shader cache of its own. `native tests on Vulkan` takes the cases with
the label `gpu-driver`, which open no window. `native tests of worlddata` takes the domain that needs most of the time,
and `native tests` takes all others. Every roster asks for two ABI cases, so both of these steps run them. The steps can
run side by side, and one that fails does not stop the others. In each CTest runs four cases side by side. Those that
open a window or a Metal device, also through MoltenVK, hold one lock, so one of them runs at a time in a step (see
[`native/README.md`](../native/README.md)).

The renderer faults start with the filters of Product CI from
[`native_gpu_fault_parts.py`](../native/scripts/native_gpu_fault_parts.py). The gate can split each filter further
and checks all results against the whole fault roster. Only a dev preset reads `native/cmake/precompiled`, and no job
of Product CI has one. The verdict names a changed header there as built by this run alone on a Mac, and as built by
nobody on another host or in CI.

Product CI has to pass before a merge as well, so a final run leaves it the ordinary managed tests, the compile of
the other projects, the remaining script tests and the lint of the other sources. The verdict names each with its job,
which runs it where the change reaches it. Builds for other hosts, sanitizers, packing and windowed tests run in
hosted CI alone, so no run of the gate takes the focus of the desktop.

For a stack of pull requests one final run on the top is enough, when the top holds the lower heads and is compared with
the same main.

Working and final runs select managed script tests from the tooling validation projects outside the solution.
For a changed file under `scripts/`, the gate starts with C# files that name it and follows the types they declare
to the files that use them, including uses inside interpolated strings. A change in an eligible test project starts with
all of that project's C# files that name a file under `scripts/`. The plan lists the concrete test classes it reaches,
including classes that inherit their tests. It divides them by measured class times and gives each unmeasured class its
own part.

Each selected class must have a result with its exact owner in the TRX test definitions. The verdict names any class
whose tests all skip and leaves it to Product CI. Test receipts include the project's dependency closure, every
repository file named by its C# sources, and the dependency closures of any projects those sources name.

`Test: tooling` runs every line of [`tooling-tests.txt`](../scripts/tests/tooling-tests.txt), four at a time.
After a change of a script, run the relevant script and hook fixtures with

```sh
python3 -B scripts/run-script-tests.py
```

It runs the tests that name a file you changed since the branch left `origin/main`, itself or through a helper beside
the test. Pass test names or paths to run only those tests. The runner queues each test in its own build slot when
`build-slot` is available. Run the runner directly so it can release the slot between tests. It reports changed files
that no test names and leaves tests marked `# slow` and tests missing a CI checkout to Product CI. A script is marked
slow when its smallest time on a developer Mac is over 60 s. Naming a slow test runs it locally, and
`python3 -B scripts/linux-check.py --tooling` runs the whole list hosted. A named test that lacks its checkout exits 2.
The change selection is a quick look, since a test can reach a script through another script. `--all` is reserved for
Product CI.

A process start is costly on a Mac, so a script test with many cases that share no state runs them up to four at a
time through [`case-groups.sh`](../scripts/tests/case-groups.sh), which prints them in the order they started. A group
sets up everything it reads, since it sees nothing that another group made. A test that uses it ends with
`groups_summary`, and a group that makes no check fails unless it calls `skip`.

Product CI runs only a golden subset of the GPU suites on Vulkan. After a change of the native GPU or render sources, the
shaders or the C# renderer the verdict of a final run therefore ends with the commands of the full hosted GPU run. The
window tests of the Metal leg run in the merge queue and not in a pull request. After a change of the windows, their
presentation on Metal or the close of a device the verdict names a Metal run with the ordinary renderer for them as
well, because `renderer=native` skips them. After any other native change it names no run, since the landing runs the full
Metal suite, windows included. A new run on a branch cancels the last one, so a second run at the same time needs a
second branch at the same commit.

Start a GPU run by hand as soon as `Build: native-<rid>` is green in the Product CI run of the commit, for each platform
that it tests. It takes the library from there, and without one most of its jobs fail at once. Its job
`Confirm the library source` then waits for the native tests of that platform, up to 90 minutes after the GPU jobs, and
only green ones count. See [Library of a GPU run started by hand](CROSS-PLATFORM.md#library-of-a-gpu-run-started-by-hand).

The jobs of `windows-vulkan-native` take 16 to 48 minutes. Start that run together with the final gate and not after
it. A change of code that draws enters the merge queue once the run is finished and green.

| Exit code | Meaning |
|---|---|
| 0 | Every chosen step passed, now or before on the same inputs, and the include check is green or not needed |
| 1 | A step failed or did not run, the include check is red, or the tree, `HEAD` or the native build folder changed during the run |
| 2 | The gate could not run, or the base already holds this tree |
| 3 | `passed in part`. The host or `--skip` left out steps that the change needs, and the verdict names them. No evidence |
| 4 | Every step passed, and only the include check is open. No evidence yet |

**Prerequisites**

- CMake, Ninja, a C++ compiler, the .NET SDK of `global.json`, Python 3 and Git.
- `gh`, signed in, for the include check of a final run on a Mac.
- LLVM of the major version of `tidy_package` in `native/ci/build-recipe.json`, from Homebrew or the system, or
  `CLANG_TIDY` with the path of the program. `uv` fetches the pinned `clang-format`. Without it, `CLANG_FORMAT` or the
  same LLVM stands in.
- Vulkan suites need a loader, a driver and the validation layer. On a Mac those are Homebrew's `vulkan-loader`,
  `molten-vk` and `vulkan-validationlayers`. Elsewhere `KHAOZ_NATIVE_VULKAN_LOADER` names the loader. Metal suites need
  a Mac. Without either the verdict is in part when the change reaches the renderer.

**MoltenVK.** [`scripts/native-gate-moltenvk.json`](../scripts/native-gate-moltenvk.json) holds what the Vulkan suites
cannot do on a Mac, in groups with a reason each. `absent` names tests that a suite leaves out and Product CI runs.
`failures` names tests that may fail with the given text and no other. A name that no test has fails the run. A known
failure that passes is named in the verdict, so take it off the list.

**Receipts.** A step that passed leaves a receipt and is reported as unchanged while its inputs stay the same. The key of
a final run holds every file of the native area for a native step and every file but prose for any other, and a final run
takes only receipts of earlier final runs that are no older than the branch base. A working run holds what it knows a
step to read, and a changed comment in native code keeps its test receipts. Tool versions, the environment and the gate's
own scripts count in both. A final run takes nothing from a working run but the objects in the native build folder, and
Ninja decides which of those still stand. Ninja goes by time, so before a build the gate gives a new time to every
source that something moved, renamed or put back since its last build. A CI environment uses no receipts.

**When something looks wrong**

- Logs are in `native/out/gate/runs/<run>/<part>/`, one for each step, with test results beside them. The verdict names
  the log of each failed step, `summary.json` holds the whole result, and the last ten runs are kept.
  A red part also prints each failed step and up to 50 failed tests with the first line of their message. With `build-slot`
  that stands in the part's log under `~/.local/state/build-slot/logs/`, which outlives the worktree by some days.
- `--list` prints the steps a run would take, why and for about how long, and runs nothing. `--no-receipts` runs every
  chosen step.
- Delete `native/out/gate/` when a receipt or the gate's own Git index looks wrong. It also holds the record of the
  sources that were built, so the next run compiles everything again.
- A second run in the same worktree is refused until every process of the first one has ended.

`--skip gpu,lint` leaves out groups of steps. With `build-slot` on `PATH` the parts run side by side as one job, and a
run with test suites waits for any other full suite on the machine.

A native build gives its slot back after 150 seconds. It is cold when Ninja then has 400 or more steps left, which took
ten more minutes or longer in the recorded builds. A cold build goes on to its end in a heavy place as
`native-build cold`, so it does not queue again for every slice. Every other build is warm. It goes on in ordinary
slices and never takes a heavy place, unless four of them were not enough. A slice that CMake's configure used up does
not make a build cold.

While Ninja runs, an edit of a file below `native/` or a new commit ends the build within half a minute, since the run
could not pass any more. The next run keeps the objects that are done. The build of a local host library goes on after
a new commit, because it belongs to its files alone.

The non-packable `KhaozEngine.Physics.AotProbe` and `KhaozEngine.Server.AotProbe`
projects and the native package smoke share a
[`Microsoft.DotNet.ILCompiler` floor](../KhaozEngine.Physics.AotProbe/PatchedILCompiler.targets) of
10.0.14 for net10.0. This fixes [GHSA-p3jp-9v83-76w9](https://github.com/advisories/GHSA-p3jp-9v83-76w9)
when an older SDK such as 10.0.301 supplies a vulnerable compiler. The rule compares the SDK's
`KnownILCompilerPack` version before `ProcessFrameworkReferences` and only raises versions below the
floor. An SDK that supplies a patched compiler keeps its own version.
A repository-wide SDK pin can follow when the [renderer evidence identity](CROSS-PLATFORM.md) next
moves to a patched runtime. Its exact SDK 10.0.402 and runtime 10.0.13 gate remains unchanged.

The shared Release setup builds the selected engine target without renderer tooling prerequisites.
Renderer measurement implementation and tests live in the outside-solution
[`Renderer.Perf.Tooling.Tests`](../tools/Renderer.Perf.Tooling.Tests/README.md) project. No engine project
references it. Build it explicitly with
`sh scripts/build-release-tests.sh tools/Renderer.Perf.Tooling.Tests/Renderer.Perf.Tooling.Tests.csproj`
before its `dotnet test -c Release --no-build` run. This target, and foreign or reduced solutions whose
resolved roots include this exact project, also build the offline verifier required by process tests.
Canonical project selection uses actual file identity, never a basename match. Ordinary engine CI and
native engine shards never run or discover the tooling suite. `tooling-validation.yml` owns its free
three-OS validation and the prerequisite gate for separately authorized renderer campaigns.
For pull requests, merge groups and untested main pushes, Product CI Scope passes the selected suites
to its five-minute `select` job. The result gate requires each caller-selected suite to succeed.
A new commit on a pull request
cancels older runs in its PR group.
Merge groups use their own head SHA. Main pushes, manual dispatches, reusable calls, label removals and reruns each have their own run
group, so no later event can interrupt a renderer prerequisite and a retried older run cannot cancel
the current commit's run. Before publishing a Product CI label-removal verdict, `CI passed` checks
the newest completed run for the same pull request and head. That run and its latest attempt's
`CI passed` job must both succeed. Any other matching unfinished run blocks the verdict. For fork
runs without a pull request association, the lookup matches the head SHA.
Product CI runs its registered tooling fixtures on a full or tooling selection.

Every workflow job has a time limit, so a hung step stops long before the six hour default. The
jobs on the release path, in `ci.yml`, `cross-platform-gpu.yml` and `gpu-hosted-bench.yml`, take
theirs from measured runs: twice the slowest completed job among the newest hundred runs, with a
five minute floor for a job that takes seconds. The margin exists because a limit set too tight
stops a real release gate. Raise a limit in the change that makes its job slower.

Product CI includes solution projects and the tracked projects outside the solution in one Linux
Release build. The outside inventory comes from `scripts/outside-solution-projects.py`, which also
serves release CI. The compile-only segments ensure an engine dependency or linked source can
break the product check even when no solution test project reaches the affected tool. A full run
builds every outside project. A selective run builds the ones its scope reaches. The tooling suites
still run in their own workflows. Changes to project definitions run full so architecture tests see
the updated graph.

The outside-solution [`Items.Benchmark.Tests`](../tools/Items.Benchmark.Tests/README.md) project owns
the process-memory-sensitive Items quick acceptance fact. Its only direct reference is Benchmarks.
Five Items structural methods and four resident-memory instrument methods remain in Server.Tests. The four read
`KhaozEngine.Benchmarks --resident-memory-check`, which measures in a process of its own.
The free tooling workflow selects suite `items` on hosted Ubuntu and requires the named Release fact
to pass with zero skips in its own process. Require a passing run at the exact benchmark code commit
before publishing new Items evidence, recording its run URL and code SHA beside that evidence.
This validation does not launch or authorize a full benchmark campaign.

The outside-solution [`NavCapture.Research.Tests`](../tools/NavCapture.Research.Tests/README.md)
project owns three synthetic navigation capture and snapshot restoration fixtures. The free tooling
workflow selects suite `nav` on hosted Ubuntu and requires all three named Release facts to pass
with zero skips before a separately approved research campaign. The seven SupportQueryCapture methods
remain in Movement.Tests and default engine CI. Fixture validation authorizes no capture campaign.

The outside-solution `Coverage.Verify` executable and `Coverage.Verify.Tests` project own synthetic
recession-table construction, replay, depth and CLI process verification. The free tooling workflow selects
suite `coverage` on hosted Ubuntu and builds the test project once. Its project reference builds the
verifier that the CLI process tests launch. The suite requires a nonempty inventory, executed process tests
and zero skips. Coverage formats, carry code, the FloatUlp template and targets that
Coverage.Verify compiles with, and the tooling itself trigger this suite. `KE_GPU_TESTS=0` stays explicit. Native correctness and the Diagnostic body-size cost fact remain
separately approved units, outside this headless validation.
The cost fact also requires `KE_COVERAGE_COST_UNIT` equal to its exact method name. The hosted bench
forwards the optional `coverage-cost-unit` dispatch input to that variable. A local approved invocation
sets it inline. Missing or different values skip before a hardware probe, and default shard filters
exclude this cost method even when Diagnostic filtering is absent.

The ratchet report build is a separate maintenance inventory. `check-test-health.sh` sequentially
builds the engine solution, then every tracked project with an xunit package reference that the solution
does not list, before lowering any allowance. It finds those projects itself because the analyzer reaches
every project under `Directory.Build.props`. A hand-kept list once missed
`KhaozEngine.MapDoc.OracleHarness.Tests`, which then failed its own build with no allowance. Linked files
retain their canonical physical repository path and findings use the maximum per-source count across
assemblies. This build inventory adds no tooling test execution to engine CI.

Renderer workflow contract tests parse checkout text through `RendererPerfWorkflowText`, which accepts
LF and CRLF before extracting jobs or embedded commands. Exact-byte inputs keep their LF rules in
`.gitattributes`, including renderer control shaders and authorized manifests. A verbatim or raw C#
literal takes its file's checkout line endings, so a test file whose multiline literals are compared
byte for byte with an LF-pinned source is pinned too and joins the `RendererPerfIdentityCheckoutTests`
inventory described in [`RENDERER-PERFORMANCE.md`](RENDERER-PERFORMANCE.md). Fixture directories use
`RendererPerfFixtureDirectory` to clear read-only regular files such as Git objects and remove directory
links nonrecursively. Cleanup never follows reparse points or changes their targets' attributes.
Windows selector fixtures resolve the console Bash from the same Git installation's `--exec-path`,
avoiding the System32 WSL launcher. Entrypoint fixtures store canonical host paths before changing the
working directory, so exact identity assertions retain their meaning with Git-style separators.

Warnings are errors in every configuration. Fix warnings at the source. Do not add a blanket
suppression or disable `TreatWarningsAsErrors`. The standing XML documentation suppression is the
narrow exception.

The default CI filter is `Category!=LiveSocket&Category!=Diagnostic`. LiveSocket tests need a live
network peer, and Diagnostic tests report on demand rather than gate. A `.testhealth-baseline` change
forces a FULL selective CI run.

`Product CI` handles main pushes, pull requests into main, merge groups, the nightly schedule and manual
validation. Its dependency map selects Release build roots and the corresponding headless, live SQL
Server and water tests. The Linux job runs convention and doc-version guards even on a prose-only
change. It shares its build with the selected tests. The Linux x64 and Linux ARM64 water jobs run on
full runs and changes that reach the water inputs. A change to ignored prose omits both. The
ARM64 job uses the linux-arm64 native stage. It also runs the selected ones of the floating point projects
MapDoc.Physics, Movement, TileWorld.Physics and WorldData. Linux and ARM64 tests that need native physics
or world data use same-run artifacts or parts verified by Scope, which schedules a native build when retained parts
are unavailable. The script and hook fixtures have a job of their own, `Test: tooling`, on full runs and
changes that reach their inputs. `CI passed` reports the verdict. A full-scope merge group or
full-scope PR without hold labels validates all of its lanes and records the tested tree after the full audit passes.
A merge group that reuses a PR run gives a scoped verdict and records no tree.
A main push can reuse a passing landing verdict, and a nightly can reuse a compatible full pass on the exact tree.
A manual Product CI run forces
full validation.

The hosted [native correctness workflows](CROSS-PLATFORM.md#other-native-correctness-workflows)
use the same dependency scope on pull requests, merge groups and main pushes. Scope explains a skip before
the test jobs get runners. Staggered Sunday runs check all native cases. Product CI includes the
selected GPU, terrain and tooling jobs for PRs, merge groups and untested pushes in its `CI passed` verdict.

The release workflow `ci` retains its manual and tag paths. A manual run restores, builds, tests
and packs, executes the three SQL Server jobs and never publishes. A tag push reuses the hosted
pre-tag gate when `scripts/ci-prior-gate.sh` finds a successful manual run of `ci` at the tag's exact
commit. It restores, builds, packs and publishes, skips the full test, determinism and SQL Server
jobs, and cites the reused run's URL. Without such a run, or on lookup doubt, the tag runs the whole
manual path. In both cases it publishes only with a green complete Metal suite at the tag's commit. See
[CI selection and release design](design/CI-SELECTIVE-TESTS.md).

`python3 -B scripts/check_conventions.py` runs every convention check of the repository side by side, in one to two
minutes on a busy Mac. It waits for all of them and shows each red one with its output. `CHECKS` in that file is the one list.
`Test: conventions` of Product CI and the `ci` workflow run the script, and the native gate makes a step of each entry, so
a new check is one new entry. The script runs the whole-tree guards with `--tree`, the lists of managed renderer tests,
Vulkan skips and required test names, the Mac tests of a landing, and the document versions. It also fails when the
baseline of the prose or the file size check is gone, because those two pass without one. Through build-slot it is one
job of kind `lint`.

Install Node.js 22 or newer for the root instruction check and its fixtures. The check reads the staged
index in pre-commit and the working tree with `--tree` in CI. It checks the 16 KiB root budget, the
`CLAUDE.md` import and the tracked targets in the root instructions. Keep every Markdown file directly
under `docs/` reachable within two links from the root instructions. Add living references to
[the docs index](INDEX.md).

Run by hand, the checks of the managed renderer tests, of the required test names and of the Mac tests see tracked files
only, so add a new file with `git add -N` first. The native gate needs no such step. The dash, prose, file size, scratch,
home-path and floating point control checks judge a tracked file by its content in the index, or by its working copy when
it differs, because opening every file or folder takes minutes on a machine that scans each open. They skip an untracked
file until it is added.
`scripts/check-doc-versions.sh` reads projects from disk, so an untracked project already needs its documentation. A
file marked `assume-unchanged` or `skip-worktree` is judged by the index alone, except in the floating point control
check, and a file behind a clean filter such as Git LFS by the pointer the index holds.
Run their tests with `sh scripts/tests/tree-guards.test.sh` and `sh scripts/tests/check-doc-versions.test.sh`. The
pre-commit hook runs the staged checks and scans the index with gitleaks so a credential can be caught before it
enters Git history. Install gitleaks on macOS with `brew install gitleaks`. The hook refuses commits
on macOS without it. On other platforms it warns and leaves the scan to Product CI.
See [Repository secret scanning](SECURITY-BASELINE.md#repository-secret-scanning) for handling findings.
The home-path guard checks added staged lines by default and all tracked text with `--tree`, including
escaped Windows paths and memory project identifiers. Use repo-relative paths, or `~/` for paths
outside the repo. Generic `runner`, `Shared` and angle-bracket placeholder names pass. Exceptional
synthetic fixtures are listed by pathspec in `.home-paths-ignore`, one per line with blank lines and
`#` comments ignored. Keep exceptions narrow. Staged checks read the exception list from the index
so an unstaged exception cannot hide a path that the commit would ship. Run the guard's tests with
`sh scripts/tests/check-home-paths.test.sh`.

Never repeat tests in a loop or add CPU load on the dev Mac, which also hosts the org's self-hosted runners.
Flake hunts and stress proofs run through `.github/workflows/stress-test.yml`, a caller of the org's shared
workflow in `APKiwiOrg/ci-workflows`, on a GitHub-hosted runner, and only with the owner's explicit
permission first. See that repository's README for its inputs.

The non-gating hosted CPU rebase diagnostic is scheduled against main and dispatched against any ref. Its
measurement, fixed 3x verdict and deterministic suite split are documented in
[`RENDERER-PERFORMANCE.md`](RENDERER-PERFORMANCE.md#hosted-physics-rebase-diagnostic).

The engine's GPU matrix uses hosted `metal-native`, `vulkan-native`, `windows-vulkan-native` and
`managed-vulkan-native` legs. The first three run on pull requests, merge groups and selected pushes. The managed
3D renderer's row runs weekly and by dispatch.
No pull request runs the managed 3D renderer's full suite. **A change to code or shaders that the managed 3D renderer
draws with needs one green run of that row on the branch before it lands:**
`gh workflow run cross-platform-gpu.yml --ref <branch> -f legs=managed-vulkan-native`.
The Vulkan and Metal legs test the provider that `Register()` seats, on the verified library of a Product CI
run, and fail without that library. Bakes use the same provider.
Goldens are backend-family artifacts. A new or changed golden must be baked by the relevant CI leg.
Plain `dotnet test` skips GPU facts. A local GPU proof sets `KE_GPU_TESTS=1` and confirms zero skipped
render tests. [`CROSS-PLATFORM.md`](CROSS-PLATFORM.md) owns the full matrix contract.

`terrain-format.yml` is a headless portability gate on hosted `ubuntu-26.04`, `macos-26` and
`windows-2025`. It loads the committed Mac-baked KENB 4 fixture, reconstructs every accepted terrain
certificate and requires a byte-identical rewrite. Product CI runs the gate when its scope selects
terrain physics and omits the macOS row when the same run's Metal leg covers the golden. The weekly
schedule and manual dispatch run all three OS rows.

## Version, package and release rules

`Directory.Build.props` contains the one `<KhaozEngineVersion>` for every package. SemVer is additive
minor, fix patch and breaking major. Tooling, documentation and repository governance do not bump the
engine version.
Repository artwork under `art-assets/` also rides a released version when both commits prove it has
no package consumer. The push guard checks committed project, props and targets files, allowing only
references from projects proved non-packable. A reference from any props or targets file, or a
packable or unknown project, makes artwork package-bearing again.
An `InternalsVisibleTo` grant in a packable project is package content, so it is package-bearing work and plans a
version ride.

For a package-bearing change:

1. Fetch and inspect current `main`, the version and tags. A concurrent change may have taken the
   planned number.
2. Ride an existing unreleased version when one is staged. Otherwise choose the next free version.
3. Add or extend the newest `CHANGELOG.md` entry in the same commit as the version change.
4. Update every version declaration guarded by `scripts/check-doc-versions.sh`.
5. Run the full documentation sweep described below.
6. Build and test in Release. Use an explicit private `KHAOZENGINE_FEED` for any pre-merge pack proof.
7. Commit, reconcile with current `main`, verify again, merge and push `main` through the owning
   orchestrator.
8. Run `scripts/pack-local-feed.sh` from `main` after `origin/main` contains that commit. Never write
   released bytes with a bare pack command.

One related batch gets one version bump. Item commits can remain separate, followed by one release
commit. Commit subjects use `area(scope): summary`. A release commit uses the new version as scope.

Packing is cumulative and occurs on every package-bearing finish. The local-feed wrapper and release
call `scripts/pack-packages.sh`, which packs the solution, `tools/Coverage.Verify` and
`KhaozEngine.Native`. Build those two outside-solution projects in Release before using `--no-build`. The solution
pack keeps every project reference in Release with `ShouldUnsetParentConfigurationAndPlatform=false`, as
`scripts/build-release-tests.sh` does, because MSBuild otherwise resolves the tool packages' reference to
`KhaozEngine.Native` to its Debug output.
The distribution pack verifies `KHAOZ_NATIVE_STAGE` against the current committed `native/` tree
and exports the verified absolute path before running any `dotnet pack` command. A complete stage
covers all four shipping RIDs. Pass `-o` or `--output` to the distribution pack. It checks the resulting
NuGet archives for ShaderBuild and shader compiler payloads before the caller publishes them.
`build/ToolPackages.targets` applies one native RID list to every framework-dependent .NET tool
package. It keeps native payloads under `runtimes/<rid>/native`, keeps managed platform-specific
dependencies, and omits XML documentation from the tool payload. During the distribution pack it
stages the verified `KhaozEngine.Native` libraries and notices for tools that carry the managed
interop assembly. Tools using Silk.NET probe the reported Linux RID and the portable glibc RID for
the process architecture. Source-built .NET distributions can report a distro-specific RID. The tools
admit the bundled glibc files only on glibc hosts.

The local-feed wrapper validates an explicit `KHAOZ_NATIVE_STAGE`. When unset, it looks in
`${XDG_CACHE_HOME:-$HOME/.cache}/khaozengine/native-stage/<native-inputs-id>/`, keyed by the Git
tree ID of `native/`. On a cache miss it uses `gh` to download and validate artifacts from the
newest successful Product CI run with matching inventory, then caches the verified stage.
The lookup reads the package and four build job logs and verifies each download against the artifact ID
and digest logged by its producer. The producers have to be green in the run's latest attempt. A rerun
of only the failed jobs keeps them, a full rerun that skipped them offers no stage. If `gh` uses a
fine-grained token, give it Actions read access to the repository. Explicit stages and cache hits need no GitHub
access. A pull request run must come from this repository, and its head must be reachable from the
packing commit or a fetched ref from the canonical origin.
`--dry-run` resolves and reports the stage and feed. The feed and a release require all four stages to compile
from scratch. A push to `main` that changes `native/` starts a [library run](../native/README.md#object-cache-of-product-ci)
that can carry a tested stage for CI. When the clean stage is unavailable, dispatch a clean library run and wait for it to pass.

```sh
gh workflow run product-ci.yml --ref main -f native-library=true
```

The refusal prints this command with the ref you are on, or with the branch of the pull request on a merge ref.
A library run on another branch builds and compares, and saves no objects.

A library run that is red on a byte difference offers no stage. Dispatch `product-ci.yml` without the input
then, which compiles everything and compares nothing. Product CI retains the artifacts for seven days. The
release workflow resolves the same stage before packing.

`scripts/pack-local-feed.sh` refuses to overwrite a released version unless the tree is exactly that
clean tagged commit. It also refuses to write the shared feed until HEAD is an ancestor of current
`origin/main` and the tree is clean. A
`KHAOZENGINE_FEED` that resolves outside the shared feed is the private path for a deliberate branch
build. Once those guards pass, the wrapper packs through a fresh sibling directory and promotes only the
guarded current version's generated `nupkg` and `snupkg` files, then removes same-version files the fresh
pack no longer generates. A repeated pack refreshes stale outputs while leaving every other version
untouched. The pack standard lives in
`scripts/pack-standard.sh` and is covered by
`scripts/tests/pack-local-feed.test.sh`. Run `scripts/check-local-feed.sh --version X.Y.Z` for the
version a consumer is about to vendor. A release checks its own version with `--current`. With no
scope the report walks every version in the feed.

The pack builds the current tree, worktree or not, and writes to the main checkout's `local-feed`,
which is the feed consumers read. `scripts/check-local-feed.sh` reads the same feed and flags staged
package commits that are not on current `origin/main`. Setting `KHAOZENGINE_FEED` moves both to another
directory. A relative value resolves against the root of the tree the script runs in. A linked
worktree still keeps its own empty `local-feed`, because `nuget.config` names it as a restore source.

A release tag is separate and user-started. Create it with `scripts/tag-release.sh`, which reads the
version and creates the canonical annotated message. Do not hand-create a tag. The only automatic tag
exception is when a consumer is explicitly pinned and waiting on this engine change. In that case the
dependency is already blocked, so the engine release completes without another prompt.

`local-feed` is a gitignored development convenience. Prune it only above the lowest version still pinned by a consumer.

Tagged releases publish to GitHub Packages. Daily retention keeps the newest 10 versions of each private package and all
versions from the last 14 days, since private storage is billed and games restore from their vendored feeds.
It reads package names from `docs/PACKAGES.md`, because GITHUB_TOKEN sees an empty organization package list.
Use the package name and version ID in the retention log to [restore a version within 30 days](https://docs.github.com/en/rest/packages/packages#restore-package-version-for-an-organization),
or rebuild it from its `v*` tag.

A release holds the release lock from the moment it fixes its anchor until the tag is pushed or the
release stops. Run `scripts/release-lock.sh acquire vX.Y.Z` with `KE_RELEASE_LOCK_OWNER` set, and
`scripts/release-lock.sh release` at the end. Every other session checks
`scripts/release-lock.sh status` before merging into or pushing `main`, and waits while a lock is held.
The engine hooks refuse moving or pushing `main` for anyone but the holder. A lock older than six hours
is stale. The lock lives in the git common directory, so one lock covers every worktree on the machine.
The hooks resolve per worktree because `core.hooksPath` is the relative `.githooks`. A worktree
branched before the lock landed lacks the guard until it merges `main`, which is why the rule binds
every session in writing as well.

The pre-tag gate is hosted. Dispatch `ci` and `cross-platform-gpu` on `main` at the release commit and
wait for both. The `ci` dispatch runs the full restore, build, test, determinism pass, pack and SQL
Server jobs without publishing. Before the `ci` dispatch, check that Product CI has a retained
successful stage for the release commit's `native/` tree. The `cross-platform-gpu` dispatch with
default inputs runs the full suite on every backend. Tag that same commit. The tag run finds the successful `ci` dispatch through
`scripts/ci-prior-gate.sh`, skips the tests it already passed, then packs and publishes. The tag run's
`prior-gate` job logs the reused run's URL, which the release report cites as the test evidence beside
the tag run itself. A tag run that logs no reuse ran the full suite again, which is correct but means
the gate dispatch was missing, red or at another commit.

The tag run publishes nothing unless the complete Metal suite is green at exactly the tagged commit. Its `metal-gate`
job reads the job `macos-26 / metal-native / full suite` of the `cross-platform-gpu` dispatches and the
[nightly Mac runs](CROSS-PLATFORM.md#nightly-mac-run) at that commit. The newest result decides, and no answer from
GitHub means no release. That job is red when `Confirm the library source` is not green, so its name alone is enough.
The `ci` dispatch before the tag reports the same state and never fails for it. After a refusal
start the suite on the tag, wait until it is green and rerun the failed job of the tag run:

```sh
gh workflow run cross-platform-gpu.yml --ref vX.Y.Z -f legs=metal-native
gh run rerun <tag run> --failed
```

Locally run only the whole-tree guards and `scripts/pack-local-feed.sh`. Do not repeat the full suite
on the dev Mac. A push to `main` cancels an in-flight `ci` dispatch because both share the `ci`
concurrency group for `main`, and the release lock prevents that push. The `cross-platform-gpu`
concurrency group includes the event name, so only another dispatch on `main` cancels its dispatch.

A tracked flake does not block a release when all of these hold. Every failing test is named on an
open issue that tracks it as intermittent. Those tests and the code they exercise are unchanged since
the previous release tag. Every other test and leg of the gate passes. The release report records the
issue, the failing run and that comparison. Any other failure blocks the release, and a waiver never
covers a test that is new or whose code changed in the release.

In the Metal suite the tag run also needs a green result after such a flake. Rerun the failed jobs of that run with
`gh run rerun <run> --failed`, and the newest attempt counts. The native stage of a run is kept for one day. After that
start a new run. A flake that fails in every attempt blocks the release until it is fixed.

## Documentation governance

Each fact has one canonical source:

- Package inventory, umbrella membership and one-line package summaries: `docs/PACKAGES.md`.
- What the engine is, for a newcomer: root `README.md`, which links out rather than restating package detail.
- Consumer use and public API examples: `docs/USING-KHAOZENGINE.md`.
- Dependency edges and backend seams: `docs/DEPENDENCY-SEAMS.md`.
- Per-package quick reference: that package's own `README.md`, shipped inside its nupkg.
- Release history: root `CHANGELOG.md`.
- Design rationale: `docs/design/` with a row in `docs/INDEX.md`.
- Open work: GitHub Issues.

Every feature, bug fix and API change gets a full doc sweep. Search the added or removed type,
package, flag and behavior across every Markdown file, package README and `AGENTS.md`. Correct stale
descriptions, not only version declarations. On macOS `git grep -E` does not honour `\b`, so a sweep
pattern using it matches nothing and reports clean. Use `git grep -w` or `git grep -P` there. `scripts/check-doc-versions.sh` verifies package catalog
coverage, package readmes, example versions and the newest changelog heading. It cannot verify prose
accuracy.

A completed design document keeps the rationale still in force. Rewrite superseded reasoning in
place and keep shipped API and use instructions in the living references. Any deferral left when a
program completes becomes an issue. Root `docs/` contains living references only. Long-running work
lives in the owner's program store, see [Programs](programs/README.md). Specs, plans and execution
ledgers stay in ignored local scratch.

## Issues and handoffs

The backlog and roadmap are GitHub Issues. `docs/TODO.md` and `docs/ROADMAP.md` are retired. Search
prior art first with `scripts/ledger.sh search <identifier>`, including closed issues. File a
`kind/backlog` issue for actionable work and `kind/roadmap` when the work needs its own design spec.

Every issue carries one confidence label:

- `confidence/verified`: checked against code or a reproduction.
- `confidence/authored`: a deliberate product or architecture choice.
- `confidence/lead`: surfaced but not yet verified.
- `confidence/refuted`: declined with the reason recorded before closure.

Cross-repository handoffs use `needs/upstream` and a full GitHub URL. Consumer fit failures are a
primary API-gap signal. File linked issues in both repositories, label the engine issue `parity`, add
it to the organization board and include code-cited fit evidence. Board membership is manual.

The session ledger is informational. Keep authenticated `gh` access available so rate limits cannot
turn an incomplete mirror into a false zero.
