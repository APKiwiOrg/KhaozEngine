using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using KhaozEngine.Physics.Jolt;

namespace JoltSpike.Cost;

internal sealed record PhysicsCostRecipe(string Schema, int RateHz, int WarmTicks, int ManagedAgents,
    float TileEdgeMetres, int TileCountPerAxis, int ActiveDynamics, string[] Cases)
{
    internal static PhysicsCostRecipe Read(string path) => Read(File.ReadAllBytes(path));

    internal static PhysicsCostRecipe Read(ReadOnlySpan<byte> source)
    {
        var recipe = CostFixtures.Read<PhysicsCostRecipe>(source);
        if (recipe.Schema != "khaozengine.jolt.physics-cost.v1" || recipe.RateHz != 60 ||
            recipe.WarmTicks is < 1 or > 1200 || recipe.ManagedAgents != 8 || recipe.TileEdgeMetres != 4 ||
            recipe.TileCountPerAxis != 8 || recipe.ActiveDynamics != 64 ||
            recipe.Cases is not ["tile", "active-dynamics"])
            throw new InvalidDataException("The physics workload differs from the frozen recipe.");
        return recipe;
    }
}

internal sealed record WorkObservation(string Case, string Backend, string Digest, int Commands, int Steps,
    int Queries, int CopiedResults, int OrderedResults)
{
    internal bool Complete => Commands > 0 && Steps > 0 && Queries > 0 && CopiedResults > 0 && OrderedResults > 0;
}

internal sealed record PhysicsCostSummary(WorkObservation[] Observations, PhysicsTickSample[] AttributionSamples,
    PhysicsColdCook[]? ColdWork = null, PhysicsFirstUse[]? FirstUse = null,
    PhysicsNativeWork[]? NativeWork = null, PhysicsScoreSample[]? ScoringSamples = null)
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
internal readonly record struct PhysicsPhases(long Commands, long Step, long Queries, long Copy, long Ordering);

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
                bepu.WarmTick(warm);
                var work = jolt.AttributionTick(warm, null).Native!.Value;
                nativeWork.Add(new(scenario, work));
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
            firstUse, nativeWork.ToArray(), scoringSamples.ToArray());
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
        private static readonly MoveTuning Tuning = MoveTuning.Default with { Controller = MovementControllerKind.Contact };
        private static readonly Comparison<BodyResult> ByLogicalIndex = (a, b) => a.Key.CompareTo(b.Key);
        private readonly IPhysicsWorld _world;
        private readonly DynamicBodyHandle[] _bodies;
        private readonly BodyResult[] _results;
        private readonly MoveState[] _agents;
        private readonly RayHit[] _groundHits;
        private readonly PhysicsInputLedger _inputs = new();
        private readonly TickInput[] _schedule;
        private readonly float _dt;
        private readonly string _scenario;
        private const int CommandStride = 4;
        private static readonly PhysicsMaterial SurfaceMaterial = PhysicsMaterial.Default;
        private readonly string _backend;
        private float _firstBodyHeight;
        private int _commands, _steps, _queries, _copied, _ordered;
        private readonly StaticInput[] _statics;
        private readonly DynamicInput[] _dynamics;

        internal PhysicsCase(in PhysicsCostRecipe recipe, bool tile, string backend, string scenario, int ticks)
        {
            _backend = backend;
            _scenario = scenario;
            _dt = 1f / recipe.RateHz;
            _agents = new MoveState[recipe.ManagedAgents];
            _groundHits = new RayHit[_agents.Length];
            _bodies = new DynamicBodyHandle[tile ? 4 : recipe.ActiveDynamics];
            _results = new BodyResult[_bodies.Length];
            _world = CreateWorld(backend);
            _schedule = new TickInput[ticks];
            for (int tick = 0; tick < ticks; tick++)
                _schedule[tick] = new(new(.32f * ((tick / 30 & 1) == 0 ? 1 : -1), -.8f, .18f), new(0, .6f, 0),
                    (tick / 45 & 1) == 0 ? Vector2.UnitX : -Vector2.UnitX);
            for (int i = 0; i < _agents.Length; i++)
                _agents[i] = new MoveState { Position = new(2, Tuning.CapsuleHalfHeight, 2 + i), Grounded = true };

            int width = recipe.TileCountPerAxis;
            _statics = new StaticInput[width * width + 1];
            float half = recipe.TileEdgeMetres / 2;
            var floor = new BoxShape(new(half, .5f, half));
            for (int z = 0; z < width; z++)
                for (int x = 0; x < width; x++)
                    _statics[z * width + x] = new(floor, Pose.At(new(x * recipe.TileEdgeMetres + half, -.5f,
                        z * recipe.TileEdgeMetres + half)), SurfaceMaterial);
            _statics[^1] = new(new BoxShape(new(.2f, .13f, 5)), Pose.At(new(4.5f, .13f, 6)), SurfaceMaterial);
            _dynamics = new DynamicInput[_bodies.Length];
            var prop = new BoxShape(new(.35f));
            for (int i = 0; i < _dynamics.Length; i++)
            {
                var pose = Pose.At(new(16 + i % 8 * .85f, .5f + i / 32 * .73f, 16 + i / 8 % 4 * .85f));
                var description = new DynamicBodyDescription(2) { SleepThreshold = 0, LinearVelocity = new(.1f, 0, 0) };
                _dynamics[i] = new(prop, pose, description, SurfaceMaterial);
            }
            _firstBodyHeight = _dynamics[0].Pose.Position.Y;
        }

        internal void Install()
        {
            foreach (var input in _statics)
                _world.AddStatic(input.Shape, input.Pose, input.Material);
            for (int i = 0; i < _dynamics.Length; i++)
            {
                var input = _dynamics[i];
                _bodies[i] = _world.AddDynamic(input.Shape, input.Pose, input.Description, input.Material);
            }
        }

        internal void SealInputs(in PhysicsCostRecipe recipe)
        {
            _inputs.Record("world", new { recipe.Schema, _scenario, StepSeconds = _dt, JoltWorldOptions.Default.Gravity });
            _inputs.Record("statics", _statics.Select(row => new { row.Shape.HalfExtents, row.Pose, row.Material }).ToArray());
            _inputs.Record("dynamics", _dynamics.Select(row =>
                new { row.Shape.HalfExtents, row.Pose, row.Description, row.Material }).ToArray());
            _inputs.Record("controller", new { Tuning, Starts = _agents, Probe = Vector3.UnitY, Range = 4f,
                Filter = QueryFilter.StaticsOnly });
            _inputs.Record("commands", new { Stride = CommandStride, Commands = _schedule });
        }

        internal void WarmTick(int tick)
        {
            Execute(tick, false);
            Validate(tick);
        }

        internal PhysicsScoreSample ScoreTick(int tick)
        {
            long start = Stopwatch.GetTimestamp();
            Execute(tick, false);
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
            PhysicsPhases phases = Execute(tick, timed);
            CostWindow window = timed ? clock.Finish(process!) : default;
            var counters = native.Finish();
            if (counters is { } cost)
                window = window with { WorkerCpuNanoseconds = (long?)cost.WorkerCpuNanoseconds,
                    NativeAllocatedBytes = checked((long)(cost.JoltBytes + cost.BridgeBytes)) };
            Validate(tick);
            return new(_scenario, _backend, tick, window, phases.Commands, phases.Step, phases.Queries, phases.Copy,
                phases.Ordering, counters, nativeBackend ? JoltUnmanaged : BepuUnmanaged);
        }

        private PhysicsPhases Execute(int tick, bool measure)
        {
            TickInput input = _schedule[tick];
            long phase = measure ? Stopwatch.GetTimestamp() : 0;
            _commands = 0;
            for (int index = 0; index < _bodies.Length; index += CommandStride)
            {
                _world.SetDynamicVelocity(_bodies[index], input.Linear, input.Angular);
                _commands++;
            }
            long commands = Mark(measure, ref phase);
            _world.Step(_dt);
            _steps = 1;
            long step = Mark(measure, ref phase);

            _queries = 0;
            for (int agent = 0; agent < _agents.Length; agent++)
            {
                _agents[agent] = CharacterMovement.StepTowards(_agents[agent], input.Heading, false, _dt, Flat,
                    Tuning, world: _world);
                if (_world.Raycast(_agents[agent].Position + Vector3.UnitY, -Vector3.UnitY, 4, out _groundHits[agent],
                        QueryFilter.StaticsOnly))
                    _queries++;
            }
            long queries = Mark(measure, ref phase);

            for (int index = _bodies.Length - 1; index >= 0; index--)
            {
                var handle = _bodies[index];
                Pose pose = _world.GetDynamicPose(handle);
                _world.GetDynamicVelocity(handle, out Vector3 linear, out Vector3 angular);
                _results[_bodies.Length - index - 1] = new(index, pose, linear, angular);
            }
            _copied = _results.Length + _queries;
            long copy = Mark(measure, ref phase);
            _results.AsSpan().Sort(ByLogicalIndex);
            _ordered = _results.Length;
            long ordering = Mark(measure, ref phase);

            return new(commands, step, queries, copy, ordering);
        }

        private void Validate(int tick)
        {
            if (_queries != _agents.Length || Array.Exists(_agents, agent => !float.IsFinite(agent.Position.LengthSquared())) ||
                (tick == 0 && _results[0].Pose.Position.Y >= _firstBodyHeight) ||
                (_world is JoltPhysicsWorld jolt && jolt.CompletedTick != (ulong)tick + 1))
                throw new InvalidOperationException("A scripted physics tick failed to advance bodies or find ground.");
            for (int i = 0; i < _results.Length; i++)
                if (_results[i].Key != i || !float.IsFinite(_results[i].Pose.Position.LengthSquared() +
                    _results[i].Linear.LengthSquared() + _results[i].Angular.LengthSquared()))
                    throw new InvalidOperationException("A scripted physics tick returned invalid ordered body results.");
        }

        internal WorkObservation Observe() => new(_scenario, _backend, _inputs.Finish(),
            _commands, _steps, _queries, _copied, _ordered);

        private static long Mark(bool measure, ref long phase)
        {
            if (!measure)
                return 0;
            long next = Stopwatch.GetTimestamp();
            long elapsed = next - phase;
            phase = next;
            return elapsed;
        }

        private static float Flat(float x, float z) => 0;

        public void Dispose()
        {
            _inputs.Dispose();
            _world.Dispose();
        }

        private readonly record struct TickInput(Vector3 Linear, Vector3 Angular, Vector2 Heading);
        private readonly record struct StaticInput(BoxShape Shape, Pose Pose, PhysicsMaterial Material);
        private readonly record struct DynamicInput(BoxShape Shape, Pose Pose, DynamicBodyDescription Description,
            PhysicsMaterial Material);
        private readonly record struct BodyResult(int Key, Pose Pose, Vector3 Linear, Vector3 Angular);
    }
}
