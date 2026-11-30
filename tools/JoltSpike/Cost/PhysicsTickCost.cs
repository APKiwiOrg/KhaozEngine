using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using KhaozEngine.Physics.Jolt;

namespace JoltSpike.Cost;

internal sealed record WorkObservation(string Case, string Backend, string Digest, int Commands, int Steps,
    int Queries, int CopiedResults, int OrderedResults)
{
    internal bool Complete => Commands > 0 && Steps > 0 && Queries > 0 && CopiedResults > 0 && OrderedResults > 0;
}

internal sealed record PhysicsCostSummary(WorkObservation[] Observations, PhysicsTickSample[] AttributionSamples,
    PhysicsColdCook[]? ColdWork = null, PhysicsFirstUse[]? FirstUse = null,
    PhysicsNativeWork[]? NativeWork = null, PhysicsScoreSample[]? ScoringSamples = null,
    PhysicsCountSample[]? CountSamples = null)
{
    internal bool Matched => Observations.Length != 0 && Observations.GroupBy(row => row.Case).All(pair =>
    {
        var rows = pair.ToArray();
        return rows is [{ Backend: "Bepu" } control, { Backend: "Jolt" } candidate] &&
            control.Complete && candidate == control with { Backend = "Jolt" };
    });
}

internal enum PhysicsCostPass { Smoke, Scoring, Attribution }
internal sealed record PhysicsFirstUse(string Backend, CostWindow Cost);
internal sealed record UnmanagedAttribution(string Kind, string Reason);
internal sealed record PhysicsColdCook(string Case, string Backend, CostWindow? Cost, JoltCostObservation? Native,
    UnmanagedAttribution Unmanaged);
internal sealed record PhysicsNativeWork(string Case, JoltCostObservation Counters);
internal readonly record struct PhysicsScoreSample(string Case, string Backend, int Tick, long WallTicks);
internal readonly record struct PhysicsTickSample(string Case, string Backend, int Tick, CostWindow Cost,
    long CommandsTicks, long StepAndBackendCopyTicks, long ControllerAndQueryTicks, long ResultCopyTicks, long OrderingTicks,
    JoltCostObservation? Native, UnmanagedAttribution Unmanaged);
internal readonly record struct PhysicsCountSample(string Case, string Backend, int Tick, PhysicsTickPhases ManagedBytes,
    PhysicsSupportWork SupportWork);

internal static class PhysicsTickCost
{
    private static readonly UnmanagedAttribution BepuUnmanaged = new("not-applicable",
        "The Bepu adapter uses a managed-owned BufferPool and exposes no native bridge allocation counter.");
    private static readonly UnmanagedAttribution JoltUnmanaged = new("observed",
        "Native solver and bridge heap bytes are recorded separately from arena requests.");

    internal static PhysicsCostSummary Run(in PhysicsCostRecipe recipe, PhysicsCostPass pass, int count = 0)
    {
        bool smoke = pass == PhysicsCostPass.Smoke;
        bool scoring = pass == PhysicsCostPass.Scoring;
        if (smoke ? count != 0 : count is < 1 or > 600)
            throw new ArgumentOutOfRangeException(nameof(count));

        int width = recipe.Cases.Length * 2;
        using Process? process = pass == PhysicsCostPass.Attribution ? Process.GetCurrentProcess() : null;
        var observations = new List<WorkObservation>(width);
        var cook = new List<PhysicsColdCook>(width);
        var countSamples = new List<PhysicsCountSample>(smoke ? width : 0);
        var nativeWork = new List<PhysicsNativeWork>(recipe.Cases.Length);
        var scoringSamples = new List<PhysicsScoreSample>(scoring ? width * count : 0);
        var attributionSamples = new List<PhysicsTickSample>(process is not null ? width * count : 0);
        PhysicsFirstUse[] firstUse = process is null ? [] :
            [PrimeRuntime("Bepu", process), PrimeRuntime("Jolt", process)];
        foreach (string scenario in recipe.Cases)
        {
            bool tile = scenario == "tile";
            int warm = smoke ? 1 : recipe.WarmTicks;
            int ticks = warm + (smoke ? 1 : count);
            using var bepu = Setup(recipe, tile, "Bepu", scenario, ticks, pass, process, cook);
            using var jolt = Setup(recipe, tile, "Jolt", scenario, ticks, pass, process, cook);
            for (int tick = 0; tick < warm; tick++)
            {
                bepu.WarmTick(tick);
                jolt.WarmTick(tick);
            }
            if (smoke)
            {
                countSamples.Add(bepu.CountTick(warm));
                using var native = new JoltCostScope(true, false);
                countSamples.Add(jolt.CountTick(warm));
                nativeWork.Add(new(scenario, native.Finish()!.Value));
            }
            else
            {
                for (int tick = warm; tick < ticks; tick++)
                {
                    var first = (tick - warm) % 2 == 0 ? bepu : jolt;
                    var second = first == bepu ? jolt : bepu;
                    if (scoring)
                    {
                        scoringSamples.Add(first.ScoreTick(tick));
                        scoringSamples.Add(second.ScoreTick(tick));
                    }
                    else
                    {
                        attributionSamples.Add(first.AttributionTick(tick, process));
                        attributionSamples.Add(second.AttributionTick(tick, process));
                    }
                }
            }
            observations.Add(bepu.Observe());
            observations.Add(jolt.Observe());
        }
        var summary = new PhysicsCostSummary(observations.ToArray(), attributionSamples.ToArray(), cook.ToArray(),
            firstUse, nativeWork.ToArray(), scoringSamples.ToArray(), countSamples.ToArray());
        if (!summary.Matched)
            throw new InvalidOperationException("Physics backends did not complete the matched workload.");
        return summary;
    }

    private static IPhysicsWorld CreateWorld(string backend) => backend == "Bepu"
        ? new BepuPhysicsWorld(JoltWorldOptions.Default.Gravity)
        : JoltPhysicsWorld.Create(JoltWorldOptions.Default with { WorkerMode = JoltWorkerMode.Pool });

    private static PhysicsFirstUse PrimeRuntime(string backend, Process process)
    {
        var clock = CostClock.Start(process);
        using var world = CreateWorld(backend);
        world.AddStatic(new BoxShape(new(2, .5f, 2)), Pose.At(new(0, -.5f, 0)));
        world.AddDynamic(new BoxShape(new(.35f)), Pose.At(Vector3.UnitY), new DynamicBodyDescription(2));
        world.Step(1f / 60);
        return new(backend, clock.Finish(process));
    }

    private static PhysicsCase Setup(in PhysicsCostRecipe recipe, bool tile, string backend, string scenario,
        int ticks, PhysicsCostPass pass, Process? process, List<PhysicsColdCook> cook)
    {
        var workload = new PhysicsCase(recipe, tile, backend, scenario, ticks);
        try
        {
            bool attribute = pass != PhysicsCostPass.Scoring;
            using var native = new JoltCostScope(backend == "Jolt" && attribute, process is not null);
            CostClock start = process is null ? default : CostClock.Start(process);
            workload.Install();
            if (attribute)
                cook.Add(new(scenario, backend, process is null ? null : start.Finish(process), native.Finish(),
                    backend == "Jolt" ? JoltUnmanaged : BepuUnmanaged));
            workload.SealInputs(recipe);
            return workload;
        }
        catch
        {
            workload.Dispose();
            throw;
        }
    }

    private sealed class PhysicsCase : IDisposable
    {
        private readonly IPhysicsWorld _world;
        private readonly PhysicsCostScene _scene;
        private readonly PhysicsInputLedger _inputs = new();
        private readonly PhysicsCostTickInput[] _schedule;
        private readonly string _scenario;
        private readonly string _backend;
        private PhysicsReplayTick _last;

        internal PhysicsCase(in PhysicsCostRecipe recipe, bool tile, string backend, string scenario, int ticks)
        {
            _backend = backend;
            _scenario = scenario;
            _scene = new(recipe, tile);
            _world = CreateWorld(backend);
            _schedule = new PhysicsCostTickInput[ticks];
            for (int tick = 0; tick < ticks; tick++)
                _schedule[tick] = PhysicsCostTickInput.At(tick);
        }

        internal void Install() => _scene.Install(_world);

        internal void SealInputs(in PhysicsCostRecipe recipe)
        {
            _inputs.Record("world", new { recipe.Schema, _scenario, StepSeconds = _scene.TickSeconds, JoltWorldOptions.Default.Gravity });
            _inputs.Record("statics", _scene.Statics.Select(row => new { row.Shape.HalfExtents, row.Pose, row.Material }).ToArray());
            _inputs.Record("dynamics", _scene.Dynamics.Select(row =>
                new { row.Shape.HalfExtents, row.Pose, row.Description, row.Material }).ToArray());
            _inputs.Record("controller", new { PhysicsCostScene.Tuning, Starts = _scene.Agents, Probe = Vector3.UnitY,
                Range = PhysicsCostScene.ProbeRange, Filter = QueryFilter.StaticsOnly });
            _inputs.Record("commands", new { Stride = PhysicsCostScene.CommandStride, Commands = _schedule });
        }

        internal void WarmTick(int tick)
        {
            Execute(tick);
            Validate(tick);
        }

        internal PhysicsScoreSample ScoreTick(int tick)
        {
            long start = Stopwatch.GetTimestamp();
            Execute(tick);
            long elapsed = Stopwatch.GetTimestamp() - start;
            Validate(tick);
            return new(_scenario, _backend, tick, elapsed);
        }

        internal PhysicsTickSample AttributionTick(int tick, Process? process)
        {
            bool timed = process is not null;
            bool nativeBackend = _world is JoltPhysicsWorld;
            using var native = new JoltCostScope(nativeBackend, timed);
            var clock = timed ? CostClock.Start(process!) : default;
            var phases = Execute(tick, timed ? PhysicsTickMeasure.Time : PhysicsTickMeasure.None);
            CostWindow window = timed ? clock.Finish(process!) : default;
            var counters = native.Finish();
            if (counters is { } cost)
                window = window with { WorkerCpuNanoseconds = (long?)cost.WorkerCpuNanoseconds,
                    NativeAllocatedBytes = checked((long)(cost.JoltBytes + cost.BridgeBytes)) };
            Validate(tick);
            return new(_scenario, _backend, tick, window, phases.Commands, phases.Step, phases.Queries, phases.Copy,
                phases.Ordering, counters, nativeBackend ? JoltUnmanaged : BepuUnmanaged);
        }

        internal PhysicsCountSample CountTick(int tick)
        {
            using var work = new JoltSupportWorkScope();
            var bytes = Execute(tick, PhysicsTickMeasure.Bytes);
            Validate(tick);
            return new(_scenario, _backend, tick, bytes, work.Work);
        }

        private PhysicsTickPhases Execute(int tick, PhysicsTickMeasure measure = PhysicsTickMeasure.None)
        {
            _last = _scene.Replay(_world, _schedule[tick], measure);
            return _last.Phases;
        }

        private void Validate(int tick)
        {
            _scene.Validate(_last, tick);
            if (_world is JoltPhysicsWorld jolt && jolt.CompletedTick != (ulong)tick + 1)
                throw new InvalidOperationException("A scripted physics tick did not publish the expected step.");
        }

        internal WorkObservation Observe() => new(_scenario, _backend, _inputs.Finish(),
            _last.Commands, 1, _last.Queries, _last.Copies, _last.Ordered);

        public void Dispose()
        {
            _inputs.Dispose();
            _world.Dispose();
        }

    }
}
