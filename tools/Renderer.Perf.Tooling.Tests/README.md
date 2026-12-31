# Renderer performance tooling tests

This non-packable project owns the renderer measurement implementation, offline analysis and their
contract tests. It stays outside `KhaozEngine.slnx` and no engine project references it. Declared
`KhaozEngine.Tests.*` namespaces are preserved. The build embeds the compiled Slang control and
construction fixtures from `Gpu/RendererPerf/Shaders/programs.json`. The separately
authorized one-fact project remains `tools/Renderer.Perf.Tests`.

Run the complete headless suite from the repository root with `KE_GPU_TESTS` and
`KE_RENDERER_PERF_UNIT` unset. Create `local-feed` before restoring.

```sh
mkdir -p local-feed
sh scripts/build-release-tests.sh tools/Renderer.Perf.Tooling.Tests/Renderer.Perf.Tooling.Tests.csproj
dotnet test tools/Renderer.Perf.Tooling.Tests/Renderer.Perf.Tooling.Tests.csproj -c Release --no-build
```

The setup also builds Renderer.Perf.Verify for verifier success and refusal process tests. Engine
solution builds and Render.Tests shards have no such prerequisite. AllocationMeasurement.props
imports its allocation-isolation contract tests in addition to the moved renderer tests.

Refused comparisons retain each original protocol exception with its published reason, keyed by side.
Raw comparison accepts an analysis delegate so tests can observe the actual codec refusal before it is
returned. Failure publication retains `OriginalFailureException` as runtime evidence, including the
outer aggregate. This member is excluded from JSON. Published failure text and its UTF-8 byte accounting
remain independently checkable, including when an aggregate wraps another failure.

## References and shared sources

Direct engine references are Diagnostics, Gpu, Gpu.Metal, Gpu.Vulkan, Primitives, Render2D,
Render3D, Windowing and TestSupport.Gpu. The six internal-access grants are Gpu, Gpu.Metal,
Gpu.Vulkan, Render2D, Render3D and Windowing. Windowing is required because
RendererPerfNativeSession uses Frame's internal setters, BeginSubmission, DisposeSubmission,
HasSubmission and FramePhases.Run. These remain internal and keep the production host phase path.
The tooling assembly grants its internal implementation access only to Renderer.Perf.Verify and
Renderer.Perf.Tests.

[Frozen recipe settings](../../docs/RENDERER-PERFORMANCE.md#evidence-and-authorization) pin historical shadow and material
sampling behavior so engine defaults cannot silently change the workload. The recipe-local resolver omits
the historical values from the frozen encoding.

[RendererPerfShared.props](../../test-shared/RendererPerfShared.props) is the explicit helper
source-link inventory. Sources retain canonical physical paths and existing ratchet allowances.
Helpers remain owned by their source test project or `test-shared`. UI recipes also copy the unchanged
`KhaozEngine.Render.Tests/Assets/Roboto-Regular.ttf` into the tooling output, retaining the authored font
identity. The free workflow watches that asset explicitly. Source links import no native provider
module initializers. The offline verifier therefore loads no providers, while the authorized
entrypoint registers its chosen backend only after admission. NativeDeviceLifecycle,
GpuBackendProvidersSerial and AllocSensitive have assembly-local nonparallel definitions.

A class runs beside the others unless it changes state that belongs to the whole process. `NativeDeviceLifecycle` holds
the classes that swap the backend provider or the shader request observer, open a GPU device, or change the environment
and the current folder. One observer sees the shader requests of every thread, so a class that counts them needs the
collection even if it opens no device. The workflow classes stay outside. They only start `git`, `pwsh`, `bash` and the
verifier, in a folder, an environment and a PowerShell cache of their own. PowerShell cannot move that cache on Windows,
so there the child processes of all fixtures run one at a time. A refusal counts only when the output names a line of the
script, because a `pwsh` that crashes also fails. `RendererPerfWorkflowRepository` makes the commits of that folder once,
without the user's Git settings, and each fixture writes them out without starting `git`.
`RendererPerfCompilerPublicationFixture` adopts its inert device directly, so its callers need no provider registration.
The artifact verifier unlocks each file before it closes it, because a process that another class starts at that moment
still holds a copy of the descriptor.

## Free validation and paid admission

`tooling-validation.yml` watches this project, both executable consumers, renderer scripts, exact
shared helper paths, allocation support, build inputs and the living contract docs. Product CI uses
a diff selector for push, merge group and PR runs. Manual and benchmark calls select this suite explicitly. The free
Ubuntu lavapipe and macOS Metal rows require
`RendererPerfWaterOpticsRecipeTests.Fft_surface_stays_within_its_bound` to pass with zero skips.
The Windows row is headless, since a hosted Windows runner has no software driver for a native backend.
Every row also runs the headless suite except the macOS row of a pull request or a merge group, which keeps its
device gates. The same tests pass on Linux and Windows there, and on a Mac they run at night, by dispatch and before a
benchmark.
The control gate requires nine untimed device cases to pass with zero skips on direct and trusted
workflow refs. A separate requested authorization ref runs the gate when its checkout carries the
control tests. No authorized measurement fact runs in this workflow.

After the existing free admission job resolves authorization B, `gpu-hosted-bench.yml` calls this
validation with both B and the trusted workflow SHA. Equal refs are tested once. `renderer-bench`
requires successful admission and tooling validation, so failed, skipped or cancelled validation
prevents matrix allocation. The reusable workflow also refuses completion if its required renderer matrix was skipped, failed or
cancelled, rather than accepting a successful selector alone. The existing first-attempt and non-empty-unit conditions remain.
The generic bench mode retains its original dependency on admission alone.

Passing this suite validates measurement-system correctness and source identity. It proves no
hardware throughput, performance baseline or paid evidence, and grants no campaign permission.
Old receipts and manifest hashes remain immutable. A new campaign records the changed assembly
identity and follows the [authorization contract](../Renderer.Perf.Tests/authorized/README.md).
