# Shared test helpers

## Allocation measurements

Every test assembly that asserts on an allocation counter imports `AllocationMeasurement.props`.
The import links the region, the measurement helpers, the reporting framework, the contract tests and the
`DedicatedThread` they use, and it registers `SerializedReportingTestFramework` as the assembly's xUnit framework.
Assemblies that keep an `AllocAssert` helper forward it to `AllocationMeasurement`.
Source linking shares the measurement contract without adding engine project references.

Allocation tests join an assembly-local xUnit collection with `DisableParallelization = true`.
The no-GC region is process-wide, so a measurement beside a parallel test is not valid.
A bare `GC.GetAllocatedBytesForCurrentThread` delta is not valid either, because a background collection
started by any thread can raise it by up to one allocation context (just under 8 KB) in a window that
allocates nothing, see https://github.com/dotnet/runtime/issues/134724.
`AllocationRegion.Start` refuses before touching the runtime unless the current collection runs alone
under `SerializedReportingTestFramework`. A collection runs alone when its definition disables
parallelization or the whole assembly runs serially. The flag is published through `AppContext`, so a
copy of the assembly loaded into a fresh load context to reset statics reads the same value.
The single-workload `AllocationMeasurement.Measure` overload and `NoPerCallAllocation` expect the
caller to warm the operation. When warm-up fills pools that a collection can trim, use the
`Measure` overload that takes a warm-up action and the measured steps in order. This overload
opens one checked region and warms inside it. It returns one thread-allocation count per step.
Warm-up and measured steps share the region budget, which defaults to 4 MB. For work that takes
stack spans a delegate cannot capture, use `AllocationRegion.Start` and dispose the region before
asserting on the counters.
The collection that opens a region can queue pool trimming on the finalizer thread, and it can finish
unloading collectible types. An unload drops the runtime's tables for casts and for generic virtual
calls, so the next cast or call on any thread allocates its table again. The largest cast table takes
98,352 bytes. `AllocationRegion.Start` waits for the finalizers and refills both tables before it reads
the counters, so a window does not pay for the unload. A finalizer or another thread can also collect in that time,
which ends the region before its window. Nothing is measured yet, so `AllocationRegion.Start` opens the region again
and refuses with `RegionEnded` after four lost openings. At the end it reads the counters first and then checks the
region, so a collection after the window does not count against it. A table that grows inside a window is still
charged to it. That takes many distinct casts or calls, and the warmed overload avoids it.
Before its first region, each loaded copy of the helpers links the functions of the native library and those of the
floating point scope through `NativeImports`, as far as their libraries are there. Each time the runtime links one, it
makes the library name as a new string, 48 bytes for `khaoz_native`. It links a function at the first call, and once more
when it replaces the caller by code that goes through a stub, which can fall into any frame of a steady workload. After a
prelink neither costs anything. A class with other imports that run inside a measured workload belongs there too. A
measurement that cannot use a region and calls native code runs `NativeImports.Link` first. The renderer performance
harness under `tools/` does not, because it measures cold starts.
A lost region invalidates the measurement and reports process allocation, thread allocation,
allocation by other threads, the test messages reported during the window, collection counts and the
runtime reason. Isolation, start and invalid-window refusals throw `AllocationMeasurementException`, which remains an
xUnit assertion failure. Its `Reason` names the refusal and `Description` identifies the measurement.
Window failures carry `Budget`, `ProcessBytes`, `ThreadBytes`, `OtherThreadBytes`, `ReportedMessages`,
`Collections` (gen0, gen1, gen2) and `RuntimeReason`. Start refusals carry the requested `Budget`, with
`RuntimeReason` and the original inner exception when the runtime throws. Counters are absent when no window
opened. All window fields are absent for an isolation refusal.

A row that measures whole frames splits each one with `FrameStepReadout` and puts its text in the failure
message. The assertion stays on the sum of the window. The text names the bytes of each step, the first
frame that allocated and how many methods the runtime compiled during it. A count of zero does not rule
out replaced code. Tiered compilation replaces code on a background thread, which only the process-wide
count includes. That count takes in unrelated work too, so only its zero says anything.

| Reason | Refused condition |
|---|---|
| `CollectionNotIsolated` | The collection can run beside another test |
| `BudgetExhausted` | Process allocation exhausted the reserved budget |
| `CollectionInterrupted` | A collection interrupted the window |
| `RegionEnded` | The no-GC region ended before the window completed |
| `RegionAlreadyActive` | Another no-GC region is active before the runtime start |
| `RuntimeStartFailed` | The runtime threw while starting the no-GC region |
| `BudgetReservationFailed` | The runtime refused the requested process-wide budget |

Nested starts are rejected before calling the runtime so they cannot invalidate an existing region.

The process-wide budget is checked explicitly even when the runtime grants additional space.
No measurement retries its workload, keeps the smallest of several readings or accepts an
interrupted counter.

### Why test reporting is synchronous

xUnit's default message bus hands every test message to one reporter thread. Behind it the
Visual Studio adapter and the test host serialize each result to JSON. Under CPU contention that
thread falls behind the parallel collections. It then drains its backlog after the parallel
collections finish, which is exactly when the serial `AllocSensitive` collection opens its first
window. On the hosted macOS runner that backlog spent more than 4 MB of the process-wide budget inside
one window while the measured thread allocated nothing (#1391, #1449).

`SerializedReportingTestFramework` keeps xUnit's discovery and scheduling and replaces only the bus.
Each message is delivered on the thread that reports it, one delivery at a time across threads, so a
collection leaves nothing queued when it finishes. The test host still flushes fewer than ten cached
results on its own timer, which stays far inside the budget.

## Work beside a test

`DedicatedThread.cs` starts work on a new thread and returns it as a task, with the result or the exception of the
work. Use it wherever a test starts work and waits a bounded time for it. A test that uses `Task.Run` there needs a
free pool thread within that time. Other tests of the same process can hold all of them, and the pool adds new ones
slowly, so the test fails although the product is right.

- Move both sides, the work that is held and the work that releases it.
- When the product holds its own pool thread for the test, wait for that moment with an event on a dedicated thread.
  A signal that goes through the pool can come too late, because the held thread may be the last one.
- An asynchronous delegate keeps its awaits on such threads too. Code that uses `ConfigureAwait(false)` and really
  waits, such as socket or SQL Server access, still goes on in the pool. When the test itself ends such a wait, end it
  in `DedicatedThread.Run` with a synchronous delegate. xUnit's synchronization context sends the continuation to the
  pool. That thread has none, so a continuation that is allowed to run inline runs there, up to its next wait.
- A timer needs the pool as well, so a delayed release sleeps on its own thread and does not use `Task.Delay`.
- `Task.WaitAsync` on the task of a `TaskCompletionSource` with `RunContinuationsAsynchronously` ends in the pool.
  Between two dedicated threads use a source without that option or a `ManualResetEventSlim`. For such a task of the
  product use `DedicatedThread.WaitAsync`.
- A test whose subject is the pool or a scheduler keeps the pool for that subject.
- A race without a time limit may use `Task.Run`. It gets slower on a busy runner and does not fail.

`AllocationMeasurement.props` links the file, because the contract tests use it. Other test projects link it
themselves. `BoundedThread` in Game.Tests, `TestOwnedThread` in WorldData.Tests and `LeaseTestThread` here join a
thread instead of awaiting a task. Do not add another helper of either kind.

## Renderer scene inputs

`RendererPerfSceneInputs.cs` holds the GPU-free geometry, pose and settings factories used by renderer
evidence tooling and engine scene fixtures. Render.Tests compiles it by source link. The existing fixture
methods forward to these inputs, preserving their caller APIs. A tooling project can compile the same
source without importing real-device fixtures or referencing the engine test assembly.

`RendererPerfShared.props` explicitly source-links helper-only engine test files into the outside-solution
renderer tooling assembly. It normalizes the source root before constructing paths, so KESIZE and
KETEST retain each helper's physical repository-relative identity. The helper files remain owned by
their source test project or `test-shared`, including GpuPerfTimestampRing and its fakes. No module
initializer or unrelated fact file is linked. The tooling project also imports AllocationMeasurement.props,
including its independent allocation-isolation contract tests and serialized reporting framework.

## IL architecture fences

`IlCallGraph.cs` is the shared IL reader in `KhaozEngine.Tests.Gpu`. `DeclaredMethods` enumerates a
type's declared methods and constructors, including non-public members. `Callees` reads and caches
their compiled call sites, and `Describe` renders a caller as `Type.Member`. Render.Tests source-links
the reader directly. Renderer.Perf.Tooling.Tests links the same file through `RendererPerfShared.props`.
Its non-public reflection is an owner-approved KETEST002 exemption for inspecting compiled calls.
The architecture helper links normalize their physical paths before inclusion so KETEST exemptions
match `test-shared/...` rather than a project-relative path containing `..`.

`RefusalConstructorFence.cs` reads assembly files through `PEReader` and `MetadataReader` to find
`newobj` and constructor-chaining `call` instructions whose declaring type and parameter type names
match forbidden exception constructors. Ordinary method calls remain allowed. Constructed generic
declaring types supply their arguments when decoding constructor parameters, so overload matching
uses the instantiated parameter types.
It reads metadata only so scanning a backend never loads its platform-specific interop dependencies.
Source-link this helper into an owning test project and pass engine assemblies and the custom
exception's message-only constructors to `EngineCallers`. Callers are returned as sorted, distinct
`<declaring type full name>.<method name>` descriptions. An empty result proves those assemblies
contain no matching constructor calls. Reason-taking constructors remain allowed, and consumer
assemblies are covered only if explicitly supplied. Invalid IL or metadata fails the scan.

`IlCallGraph` stops or skips unresolved IL rather than guessing, so its architecture rules need positive
controls. `RefusalConstructorFenceTests` proves private callers of `InvalidDataException(string)`,
same-assembly base and this constructor chains, and constructed generic exceptions are reported.
A generic construction after switch, two-byte opcodes and mixed operands remains visible, while
another constructor overload and an uncalled constructor stay clear. Existing Metal architecture and tooling fences retain their own
controls and use `IlCallGraph`.

## Portable math guard

`PortableMathGuard.cs` reads the member references of an assembly and fails on platform math whose bits
differ between systems, such as `MathF.Sin` or `Matrix4x4.CreateRotationY`. An allowance names one member
of one assembly, and an allowance that nothing uses fails too. Calls into other assemblies are not followed, so
platform math behind a method of an assembly that is not listed passes. MapDoc.Physics.Tests runs it over the map
and terrain assemblies, Render.Tests over the assemblies that place props, Game.Tests over the dungeon assembly.

## Items benchmark fixtures

`ItemsBenchmarkFields.cs` owns the positive-measurement field inventory shared by the Server.Tests
budget fence and the outside-solution Items acceptance fact. `ItemsBenchmarkFixtureDirectory.cs`
preserves bounded IOException cleanup retries after fixture handles are disposed. Both projects
source-link these helpers so field coverage and cleanup behavior have one source. The explicit
acceptance project also links Server.Tests' nonparallel AllocSensitive collection definition.
