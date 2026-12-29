# Shared test helpers

## Allocation measurements

Every test assembly that asserts on an allocation counter imports `AllocationMeasurement.props`.
The import links the region, the measurement helpers, the reporting framework and the contract tests,
and it registers `SerializedReportingTestFramework` as the assembly's xUnit framework.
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
the counters, so a window does not pay for the unload. A table that grows inside a window is still
charged to it. That takes many distinct casts or calls, and the warmed overload avoids it.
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
out a late native binding or replaced code. A first native call from an already compiled method can bind
while compiling nothing, and tiered compilation replaces code on a background thread, which only the
process-wide count includes. That count takes in unrelated work too, so only its zero says anything.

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

`AllocationRegion.BeforeWindow` is a completion wait that runs before the runtime is touched. Another thread
allocating while a region is being established can start a background collection that loses the region with no
collection counted in the window, which reports as `RegionEnded`. An assembly that owns process-wide background work
registers a wait for it. Projects that reference the D3D11 backend link `D3D11CompileQuiesce.cs`, which waits for
background shader compiles, since nothing joins the compile of a shader that is created and never used.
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
another constructor overload and an uncalled constructor stay clear. Scanning the D3D11 assembly
loads no interop off Windows. Existing Metal architecture and tooling fences retain their own
controls and use `IlCallGraph`.

## Items benchmark fixtures

`ItemsBenchmarkFields.cs` owns the positive-measurement field inventory shared by the Server.Tests
budget fence and the outside-solution Items acceptance fact. `ItemsBenchmarkFixtureDirectory.cs`
preserves bounded IOException cleanup retries after fixture handles are disposed. Both projects
source-link these helpers so field coverage and cleanup behavior have one source. The explicit
acceptance project also links Server.Tests' nonparallel AllocSensitive collection definition.
