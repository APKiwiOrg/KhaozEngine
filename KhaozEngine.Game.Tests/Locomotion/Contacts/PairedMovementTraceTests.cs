using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Locomotion.Contacts;

public sealed class PairedMovementTraceTests(ITestOutputHelper output)
{
    private const float Dt = 1f / 30f;
    private static readonly MoveCommand Advance = new(Vector2.UnitY, false, 0);
    private static readonly MoveCommand Cross = new(Vector2.UnitX, false, 0);
    private static readonly MoveCommand[] StairCommands = Enumerable.Range(0, 18)
        .Select(tick => tick < 16 ? Advance : MoveCommand.Idle).ToArray();
    private static readonly MoveCommand[] PlatformCommands = Enumerable.Range(0, 84)
        .Select(tick => tick == 36 ? new MoveCommand(Cross.Move, false, 0, jump: true)
            : tick < 44 ? Cross : MoveCommand.Idle).ToArray();

    public static IEnumerable<object[]> Workloads()
    {
        foreach (object[] backend in PhysicsBackendWorlds.Backends())
        {
            yield return ["stairs", backend[0]];
            yield return ["platform-jump", backend[0]];
        }
    }

    [Theory, Trait("Category", "PhysicsParity")]
    [MemberData(nameof(Workloads))]
    public void PairedCapturedCommandsKeepMovementDecisions(string workload, bool candidate)
    {
        var control = Replay(workload, false);
        if (!candidate)
        {
            AssertWorkload(workload, control);
            return;
        }

        var observed = Replay(workload, true);
        Assert.Equal(control.Count, observed.Count);
        foreach (var row in control) output.WriteLine($"Bepu {row}");
        foreach (var row in observed) output.WriteLine($"Jolt {row}");
        for (int i = 0; i < control.Count; i++)
        {
            var a = control[i];
            var b = observed[i];
            string context = $"{workload}, tick {i}, command {a.Command}, support {a.Support} / {b.Support}";
            Assert.Equal(a.Command, b.Command);
            Assert.True(Vector3.Distance(a.Position, b.Position) <= 0.02f, $"{context}. Position {a.Position} / {b.Position}.");
            Assert.True(a.Support == b.Support, $"{context}. Stable support differs.");
            Assert.True(a.Outcome == b.Outcome, $"{context}. Outcome {a.Outcome} / {b.Outcome}.");
            Assert.True(a.Traversal == b.Traversal, $"{context}. Traversal {a.Traversal} / {b.Traversal}.");
        }

        AssertTransitionParity(control, observed);
        AssertWorkload(workload, observed);
    }

    [Fact]
    public void OrderedEventsMaySeparateAcrossAdjacentTicks()
    {
        var combined = new MovementTraceRow(10, default, default, null, default, null,
            Transition.Takeoff | Transition.StepUp);
        var observed = new[]
        {
            combined with { Transitions = Transition.Takeoff },
            combined with { Tick = 11, Transitions = Transition.StepUp },
        };
        AssertTransitionParity([combined], observed);
    }

    private static void AssertTransitionParity(IReadOnlyList<MovementTraceRow> control, IReadOnlyList<MovementTraceRow> observed)
    {
        var expectedEvents = OrderedEvents(control).ToArray();
        var actualEvents = OrderedEvents(observed).ToArray();
        Assert.Equal(expectedEvents.Select(row => row.Transitions), actualEvents.Select(row => row.Transitions));
        for (int i = 0; i < expectedEvents.Length; i++)
            Assert.InRange(actualEvents[i].Tick - expectedEvents[i].Tick, -1, 1);
    }

    private static IEnumerable<(int Tick, Transition Transitions)> OrderedEvents(IEnumerable<MovementTraceRow> rows)
    {
        Transition[] order = [Transition.Takeoff, Transition.Fall, Transition.Landing, Transition.StepUp, Transition.StepDown];
        foreach (var row in rows)
            foreach (Transition transition in order)
                if ((row.Transitions & transition) != 0)
                    yield return (row.Tick, transition);
    }

    [Theory, Trait("Category", "PhysicsParity")]
    [MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    public void StreamedSelectionPublishesInstallEvictAndRebaseTogether(bool candidate)
    {
        using var world = PhysicsBackendWorlds.Create(candidate);
        var mutations = (IPhysicsStaticMutationSource)world;
        var shape = new BoxShape(new(0.5f, 0.125f, 0.5f));
        StaticHandle evicted, kept;
        using (var write = mutations.AcquireStaticMutationLease())
        {
            evicted = world.AddStatic(shape, Pose.At(new(-1, -0.125f, 0)));
            kept = world.AddStatic(shape, Pose.At(new(1, -0.125f, 0)));
            write.AssertCurrent();
        }

        using var selected = world.CreateQueryViewExcludingStatics([evicted]);
        Assert.Same(world, selected.SourceWorld);
        ReadStream(world, Vector3.Zero, evicted, kept);
        ReadStream(selected, Vector3.Zero, kept);
        long before = mutations.StaticGeometryGeneration;
        using (var read = ((IPhysicsQueryLeaseSource)selected).AcquireQueryReadLease())
        {
            Assert.Throws<InvalidOperationException>(() => world.RemoveStatic(evicted));
            Assert.Throws<InvalidOperationException>(() => world.Rebase(new(16, 8, -16)));
            read.AssertCurrent();
        }
        Assert.Equal(before, mutations.StaticGeometryGeneration);

        StaticHandle installed;
        using (var write = mutations.AcquireStaticMutationLease())
        {
            world.RemoveStatic(evicted);
            installed = world.AddStatic(shape, Pose.At(new(-1, 0.125f, 0)));
            write.AssertCurrent();
        }
        ReadStream(world, Vector3.Zero, kept, installed);
        ReadStream(selected, Vector3.Zero, kept, installed);
        var origin = new Vector3(16, 8, -16);
        world.Rebase(origin);
        Assert.Equal(origin, selected.Origin);
        ReadStream(world, origin, kept, installed);
        ReadStream(selected, origin, kept, installed);
        Assert.True(selected.Raycast(new Vector3(-1, 1, 0) - origin, -Vector3.UnitY, 2, out var hit));
        Assert.Equal(installed, hit.Body);
        Assert.Equal(new Vector3(-1, 0.25f, 0), hit.Point + origin);
    }

    private static void ReadStream(IPhysicsWorld view, Vector3 origin, params StaticHandle[] expected)
    {
        using var read = ((IPhysicsQueryLeaseSource)view).AcquireQueryReadLease();
        var bodies = new HashSet<StaticHandle>();
        var status = ((IPhysicsStaticEvidence)view).CaptureStaticEvidence(read, new Vector3(-2) - origin,
            new Vector3(2) - origin, 16, (in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> points) =>
            {
                bodies.Add(face.Static);
                Assert.InRange(points[0].Y + origin.Y, -0.25, 0.25);
                return true;
            });
        Assert.Equal(PhysicsEvidenceStatus.Complete, status);
        Assert.Equal(expected.OrderBy(handle => handle.Value), bodies.OrderBy(handle => handle.Value));
        read.AssertCurrent();
    }

    private static List<MovementTraceRow> Replay(string workload, bool candidate) =>
        workload == "stairs" ? ReplayStairs(candidate) : ReplayPlatform(candidate);

    private static void AssertWorkload(string workload, List<MovementTraceRow> trace)
    {
        Assert.Contains(trace, row => row.Outcome == MovementStepOutcome.Advanced);
        if (workload == "stairs")
        {
            Assert.Contains(trace, row => row.Support == new MovementSupportKey("world", "stairs"));
            Assert.Equal(new MovementSupportKey("world", "landing-pad"), trace[^1].Support);
            Assert.Contains(trace, row => row.Traversal == ExplicitMotionProofStatus.Proven);
        }
        else
        {
            Assert.Contains(trace, row => row.Support == new MovementSupportKey("world", "platform"));
            Assert.Contains(trace, row => row.Support == new MovementSupportKey("world", "bank") && row.Position.X > 1);
            Assert.Contains(trace, row => row.Traversal == ExplicitMotionProofStatus.Proven);
            Assert.Contains(trace, row => row.Transitions.HasFlag(Transition.Takeoff));
            Assert.Contains(trace, row => row.Transitions.HasFlag(Transition.Landing));
        }
    }

    private static List<MovementTraceRow> ReplayStairs(bool candidate)
    {
        using var fixture = new CapturedStairSweepFixture(true, Quaternion.Identity, Vector3.Zero, candidate);
        fixture.Producer.OnBodySample = (in MovementBodyQuery _) =>
            new(MovementAvailability.Known, CapturedStairSweepFixture.Room, null, false, 1f, null);
        using var context = new GroundMoveContext((_, _) => 0, null, fixture.World, null, null, fixture.View);
        var water = new WaterTraversalPolicy(WaterTraversalMode.DryOnly);
        var profile = new ExplicitMovementProfile("captured-stairs", fixture.Tuning, water,
            new NavBakeSources().AddHashOf("captured-commands", [1]), stepSeconds: Dt);
        var state = fixture.StateAtFeet(new(0, 0, -1.25f));
        Vector3 target = fixture.StateAtFeet(new(0, 1, 1.25f)).State.Position;
        var result = new List<MovementTraceRow>();
        for (int tick = 0; tick < StairCommands.Length; tick++)
        {
            MoveCommand command = StairCommands[tick];
            var acquisition = fixture.Producer.Acquire();
            Assert.Equal(MovementAvailability.Known, acquisition.Status);
            using var lease = (MovementQueryLease)acquisition.Lease!;
            Vector2 direction = new(0, command.Move.Y);
            var step = fixture.StepWithLease(state, direction, Dt, lease);
            ExplicitMotionProofStatus? traversal = tick == 0
                ? context.ProbeExplicitMotion(state, target, false, profile, lease).Status : null;
            result.Add(new(tick, CommandBits.From(command), step.State.State.Position + step.State.Frame.PhysicsOrigin,
                step.State.Selection?.Support, step.Outcome, traversal, Events(state.State, step.State.State)));
            state = step.State;
        }
        return result;
    }

    private static List<MovementTraceRow> ReplayPlatform(bool candidate)
    {
        using var world = PhysicsBackendWorlds.Create(candidate);
        world.AddStatic(new BoxShape(new(8, 0.125f, 4)), Pose.At(new(0, -0.125f, 0)));
        var platform = world.AddDynamic(new BoxShape(new(0.75f, 0.0625f, 1)),
            Pose.At(new(-0.125f, 0, 0)), new DynamicBodyDescription(0) { LinearVelocity = new(0.125f, 0, 0) });
        var tuning = MoveTuning.Default with { WalkSpeed = 3, CapsuleRadius = 0.3f, CapsuleHalfHeight = 0.75f };
        using var context = new GroundMoveContext((_, _) => 0, physics: world);
        using var bake = PhysicsNavBake.Capture(context,
            new(-3, -1, 3, 1, 0.25f, 4, 5, tuning.MaxSlopeRadians, 256, 512), _ => 0);
        var navigation = bake.BuildProfile(tuning, default);
        bool approach = navigation.AllowsSegment(new(-2.125f, 0, 0.125f), new(-1.875f, 0, 0.125f));
        bool crossing = navigation.AllowsSegment(new(-1.125f, 0, 0.125f), new(1.125f, 0, 0.125f));
        var state = new MoveState { Position = new(-2.125f, tuning.CapsuleHalfHeight, 0), Grounded = true };
        var result = new List<MovementTraceRow>();
        for (int tick = 0; tick < PlatformCommands.Length; tick++)
        {
            MoveCommand command = PlatformCommands[tick];
            world.Step(Dt);
            Vector3 centre = world.GetDynamicPose(platform).Position;
            float Height(float x, float z) =>
                MathF.Abs(x - centre.X) <= 0.75f && MathF.Abs(z - centre.Z) <= 1 &&
                world.Raycast(new(x, 1, z), -Vector3.UnitY, 2, out var hit) && hit.Body is null
                    ? hit.Point.Y : 0f;
            MoveState next = CharacterMovement.Step(state, command, Dt, Height, tuning, world: world);
            Vector3 displacement = next.Position - state.Position;
            var transitions = Events(state, next);
            bool advanced = Vector2.Dot(next.CommandedVelocity, new(displacement.X, displacement.Z)) > 0 ||
                command.Jump && transitions.HasFlag(Transition.Takeoff);
            var outcome = advanced ? MovementStepOutcome.Advanced : MovementStepOutcome.Blocked;
            float floor = Height(next.Position.X, next.Position.Z);
            bool onPlatform = floor > 0 && MathF.Abs(next.Position.Y - tuning.CapsuleHalfHeight - floor) <= 0.001f;
            MovementSupportKey? support = next.Grounded ? new("world", onPlatform ? "platform" : "bank") : null;
            var traversal = (tick < 16 ? approach : crossing) ? ExplicitMotionProofStatus.Proven : ExplicitMotionProofStatus.Blocked;
            result.Add(new(tick, CommandBits.From(command), next.Position + world.Origin, support, outcome, traversal, transitions));
            state = next;
        }
        return result;
    }

    private static Transition Events(in MoveState before, in MoveState after)
    {
        Transition result = Transition.None;
        if (before.Grounded && !after.Grounded) result |= after.VerticalVelocity > 0 ? Transition.Takeoff : Transition.Fall;
        if (!before.Grounded && after.Grounded) result |= Transition.Landing;
        if (before.StepDeltaY == 0 && after.StepDeltaY > 0) result |= Transition.StepUp;
        if (before.StepDeltaY == 0 && after.StepDeltaY < 0) result |= Transition.StepDown;
        return result;
    }

    [Flags]
    private enum Transition { None = 0, Takeoff = 1, Fall = 2, Landing = 4, StepUp = 8, StepDown = 16 }

    private readonly record struct CommandBits(int X, int Y, int Yaw, bool Run, bool Jump, bool FaceCamera, bool Scale)
    {
        internal static CommandBits From(in MoveCommand command) => new(BitConverter.SingleToInt32Bits(command.Move.X),
            BitConverter.SingleToInt32Bits(command.Move.Y), BitConverter.SingleToInt32Bits(command.CameraYaw),
            command.Run, command.Jump, command.FaceCamera, command.ScaleSpeedByAxis);
    }

    private readonly record struct MovementTraceRow(int Tick, CommandBits Command, Vector3 Position,
        MovementSupportKey? Support, MovementStepOutcome Outcome, ExplicitMotionProofStatus? Traversal, Transition Transitions);
}
