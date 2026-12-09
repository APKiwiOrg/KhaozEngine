using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics;

/// <summary>PB-1 gate rules. Every scenario is event coordinated, bounded and joins its threads.</summary>
public sealed class ConcurrentReadGateTests
{
    static readonly BoxShape Box = new(new Vector3(0.5f));
    static readonly CapsuleShape Capsule = new(0.3f, 0.9f);

    public static IEnumerable<object[]> ReadReceivers() => [[false], [true]];

    [Theory, MemberData(nameof(ReadReceivers)), Trait("Category", "NativePhysics")]
    public void TwoThreadsHoldReadLeasesOnOneWorldAtOnceAndBothQuery(bool selected)
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        StaticHandle solid = world.AddStatic(Box, Pose.At(new Vector3(2f, 0f, 0f)));
        using var view = selected ? world.CreateQueryViewExcludingStatics([]) : null;
        IPhysicsWorld receiver = view ?? world;
        var source = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(receiver);
        using var barrier = new Barrier(2);
        var hits = new RayHit[2];
        BoundedThread[] readers = new BoundedThread[2];
        for (int i = 0; i < readers.Length; i++)
        {
            int slot = i;
            readers[slot] = BoundedThread.Start(() =>
            {
                using IPhysicsQueryLease lease = source.AcquireQueryReadLease();
                // Both leases are live before either thread queries or releases.
                BoundedThread.Arrive(barrier);
                Assert.True(receiver.Raycast(Vector3.Zero, Vector3.UnitX, 8f, out hits[slot]));
                Assert.True(receiver.SweepCapsule(Capsule, Pose.Identity, Vector3.UnitX, 8f, out _));
                Assert.Same(world, lease.SourceWorld);
                lease.AssertCurrent();
                BoundedThread.Arrive(barrier);
            });
        }
        foreach (BoundedThread reader in readers) reader.Join();
        Assert.All(hits, hit => Assert.Equal(solid, hit.Body));
        Assert.Equal(hits[0], hits[1]);
    }

    [Fact]
    [Trait("Category", "NativePhysics")]
    public void ANestedSecondLeaseStillThrowsWhileAnotherThreadHoldsItsOwn()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        var source = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(world);
        world.AddStatic(Box, Pose.At(new Vector3(2f, 0f, 0f)));
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        BoundedThread other = BoundedThread.Start(() =>
        {
            using IPhysicsQueryLease lease = source.AcquireQueryReadLease();
            held.Set();
            BoundedThread.Await(release);
            lease.AssertCurrent();
        });
        try
        {
            BoundedThread.Await(held);
            using IPhysicsQueryLease lease = source.AcquireQueryReadLease();
            Assert.Throws<InvalidOperationException>(() => source.AcquireQueryReadLease());
            Assert.Throws<InvalidOperationException>(() => world.AddStatic(Box, Pose.Identity));
            lease.AssertCurrent();
            Assert.True(world.Raycast(Vector3.Zero, Vector3.UnitX, 8f, out _));
        }
        finally { release.Set(); }
        other.Join();
    }

    [Fact]
    public void AMutationFromADiagnosticCallbackThrowsBeforeTheGenerationChanges()
    {
        using var world = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        world.AddStatic(new BoxShape(new Vector3(2f, 1f, 2f)), Pose.At(new Vector3(0f, -1f, 0f)));
        using IPhysicsWorldQueryView view = world.CreateQueryViewExcludingStatics([]);
        long staticGeneration = world.StaticGeometryGeneration;
        Exception? mutation = null, disposal = null;
        bool fired = false;
        using IPhysicsQueryLease lease = world.AcquireQueryReadLease();
        long generation = lease.GeometryGeneration;
        ContactAllocationDiagnostics.SetObserver((phase, entering) =>
        {
            if (fired || !entering || phase != ContactAllocationPhase.SupportColumnSetup) return;
            fired = true;
            mutation = Record.Exception(() => world.AddStatic(Box, Pose.At(new Vector3(0f, 0.25f, 0f))));
            disposal = Record.Exception(view.Dispose);
        });
        SupportFootprintResult result;
        try
        {
            result = ((IPhysicsSupportFootprint)world).QuerySupportFootprint(lease, SupportFootprintTests.Request(),
                new SupportFootprintMember[256], new ulong[1024]);
        }
        finally { ContactAllocationDiagnostics.SetObserver(null); }
        Assert.True(fired);
        Assert.IsType<InvalidOperationException>(mutation);
        Assert.IsType<InvalidOperationException>(disposal);
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        lease.AssertCurrent();
        Assert.Equal(generation, lease.GeometryGeneration);
        Assert.Equal(staticGeneration, world.StaticGeometryGeneration);
        Assert.True(view.Raycast(new Vector3(0f, 3f, 0f), -Vector3.UnitY, 8f, out RayHit hit));
        Assert.Equal(0f, hit.Point.Y);
    }

    [Fact]
    public void ARefusedAcquisitionReleasesEverythingItTook()
    {
        using var world = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        IPhysicsWorldQueryView view = world.CreateQueryViewExcludingStatics([]);
        view.Dispose();
        Assert.Throws<ObjectDisposedException>(() => ((IPhysicsQueryLeaseSource)view).AcquireQueryReadLease());
        // No read interval survives the refusal: this thread may mutate, and another thread's writer runs.
        StaticHandle removed = world.AddStatic(Box, Pose.At(new Vector3(2f, 0f, 0f)));
        StaticHandle remaining = default;
        BoundedThread writer = BoundedThread.Start(() => remaining = world.AddStatic(Box, Pose.At(new Vector3(4f, 0f, 0f))));
        writer.Join();

        using (IPhysicsQueryLease first = world.AcquireQueryReadLease())
        {
            Assert.Throws<InvalidOperationException>(() => world.AcquireQueryReadLease());
            first.AssertCurrent();
        }
        world.AddStatic(Box, Pose.At(new Vector3(6f, 0f, 0f)));
        BoundedThread.Start(() => world.RemoveStatic(removed)).Join();
        Assert.True(world.Raycast(Vector3.Zero, Vector3.UnitX, 8f, out RayHit hit));
        Assert.Equal(remaining, hit.Body);
    }

    [Fact]
    public void RefusalAfterAQueuedViewDisposalLeavesNoReader()
    {
        using var world = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        world.AddStatic(Box, Pose.At(new Vector3(2f, 0f, 0f)));
        using var view = world.CreateQueryViewExcludingStatics([]);
        var source = (IPhysicsQueryLeaseSource)view;
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var readerQueued = new ManualResetEventSlim();
        world.ObserveQueuedReaderForTests(readerQueued.Set);
        BoundedThread holder = BoundedThread.Start(() =>
        {
            using var lease = world.AcquireQueryReadLease();
            Assert.True(world.SweepCapsule(Capsule, Pose.Identity, Vector3.UnitX, 8f, out _));
            held.Set();
            BoundedThread.Await(release);
        });
        BoundedThread? disposer = null, racer = null;
        Exception? coordinatorFailure = null;
        try
        {
            BoundedThread.Await(held);
            disposer = BoundedThread.Start(view.Dispose);
            Assert.True(world.WaitForQueuedWriter(BoundedThread.Timeout));
            racer = BoundedThread.Start(() => Assert.Throws<ObjectDisposedException>(source.AcquireQueryReadLease));
            BoundedThread.Await(readerQueued);
        }
        catch (Exception error)
        {
            coordinatorFailure = error;
        }
        finally
        {
            release.Set();
            try { BoundedThread.JoinAll(coordinatorFailure, holder, disposer, racer); }
            finally { world.ObserveQueuedReaderForTests(null); }
        }

        BoundedThread.Start(world.Dispose).Join();
        Assert.Throws<ObjectDisposedException>(world.AcquireQueryReadLease);
        BoundedThread.Start(world.Dispose).Join();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnInterruptedWaitingWriterGivesUpItsTicketWithoutStrandingLaterIntervals(bool serving)
    {
        using var readerQueued = new ManualResetEventSlim();
        var gate = new JoltWorldGate { QueuedReaderObserverForTests = readerQueued.Set };
        BoundedThread? predecessor = null, interrupted = null, successor = null, queuedReader = null;
        Exception? coordinatorFailure = null;
        try
        {
            using var holder = gate.EnterRead();
            if (!serving)
            {
                predecessor = BoundedThread.Start(() => gate.EnterWrite().Dispose());
                Assert.True(gate.WaitForQueuedWriter(BoundedThread.Timeout));
            }

            interrupted = BoundedThread.Start(() =>
            {
                try { gate.EnterWrite().Dispose(); }
                catch (ThreadInterruptedException) { return; }
                Assert.Fail("The held read must keep this writer waiting until it is interrupted.");
            });
            interrupted.WaitUntilBlocked();
            Assert.True(gate.WaitForQueuedWriter(TimeSpan.Zero));

            successor = BoundedThread.Start(() => gate.EnterWrite().Dispose());
            successor.WaitUntilBlocked();
            queuedReader = BoundedThread.Start(() => gate.EnterRead().Dispose());
            BoundedThread.Await(readerQueued);

            interrupted.Interrupt();
            interrupted.Join();
            Assert.True(successor.IsAlive);
        }
        catch (Exception error)
        {
            coordinatorFailure = error;
        }
        finally
        {
            BoundedThread.JoinAll(coordinatorFailure, predecessor, interrupted, successor, queuedReader);
        }

        Assert.False(gate.WaitForQueuedWriter(TimeSpan.Zero));
        BoundedThread.Start(() => gate.EnterRead().Dispose()).Join();
        BoundedThread.Start(() => gate.EnterWrite().Dispose()).Join();
    }

    [Fact]
    public void AMutationFromAGroundCallbackThrowsBeforeTheGenerationChanges()
    {
        using var world = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        MoveTuning tuning = MoveTuning.Default with { Controller = MovementControllerKind.Contact };
        long staticGeneration = world.StaticGeometryGeneration, generation;
        using (IPhysicsQueryLease before = world.AcquireQueryReadLease()) generation = before.GeometryGeneration;
        Exception? mutation = null;
        bool fired = false;
        // The contact step evaluates ground inside its read lease.
        float Ground(float x, float z)
        {
            if (!fired)
            {
                fired = true;
                mutation = Record.Exception(() => world.AddStatic(Box, Pose.At(new Vector3(0f, 4f, 0f))));
            }
            return 0f;
        }
        var state = new MoveState { Position = new Vector3(0f, tuning.CapsuleHalfHeight, 0f), Grounded = true };
        CharacterMovement.Step(state, new MoveCommand(Vector2.UnitY, run: false, cameraYaw: 0f, jump: false), 1f / 30f,
            Ground, tuning, world: world);
        Assert.True(fired);
        Assert.IsType<InvalidOperationException>(mutation);
        Assert.Equal(staticGeneration, world.StaticGeometryGeneration);
        using IPhysicsQueryLease after = world.AcquireQueryReadLease();
        Assert.Equal(generation, after.GeometryGeneration);
    }

    [Fact]
    public void AQueuedWriterAndANestedQueryInsideAnActiveReaderBothComplete()
    {
        using var world = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        world.AddStatic(Box, Pose.At(new Vector3(2f, 0f, 0f)));
        using IPhysicsWorldQueryView view = world.CreateQueryViewExcludingStatics([]);
        using var readerQueued = new ManualResetEventSlim();
        world.ObserveQueuedReaderForTests(readerQueued.Set);
        using var held = new ManualResetEventSlim();
        using var queued = new ManualResetEventSlim();
        using var nested = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        IPhysicsQueryLease? shared = null;
        StaticHandle written = default;
        RayHit late = default;
        BoundedThread? writer = null, newcomer = null;
        Exception? coordinatorFailure = null;
        BoundedThread reader = BoundedThread.Start(() =>
        {
            using IPhysicsQueryLease lease = world.AcquireQueryReadLease();
            shared = lease;
            held.Set();
            BoundedThread.Await(queued);
            // Nested reads reuse the admitted interval even though a writer and a new reader now wait.
            Assert.True(world.Raycast(Vector3.Zero, Vector3.UnitX, 8f, out RayHit hit));
            Assert.Equal(2f - 0.5f, hit.Distance);
            Assert.True(view.SweepCapsule(Capsule, Pose.Identity, Vector3.UnitX, 8f, out _));
            Assert.False(world.ComputePenetration(Capsule, Pose.At(new Vector3(-4f, 0f, 0f)), out _));
            lease.AssertCurrent();
            nested.Set();
            BoundedThread.Await(release);
        });
        try
        {
            BoundedThread.Await(held);
            writer = BoundedThread.Start(() => written = world.AddStatic(Box, Pose.At(new Vector3(1f, 0f, 0f))));
            Assert.True(world.WaitForQueuedWriter(BoundedThread.Timeout));
            newcomer = BoundedThread.Start(() => Assert.True(world.Raycast(Vector3.Zero, Vector3.UnitX, 8f, out late)));
            BoundedThread.Await(readerQueued);
            queued.Set();
            BoundedThread.Await(nested);
            Assert.True(writer.IsAlive);
            Assert.True(newcomer.IsAlive);
            // Wrong-thread use and disposal fail at once instead of queueing behind the writer.
            Assert.Throws<InvalidOperationException>(shared!.AssertCurrent);
            Assert.Throws<InvalidOperationException>(shared.Dispose);
        }
        catch (Exception error)
        {
            coordinatorFailure = error;
        }
        finally
        {
            queued.Set();
            release.Set();
            try { BoundedThread.JoinAll(coordinatorFailure, reader, writer, newcomer); }
            finally { world.ObserveQueuedReaderForTests(null); }
        }
        // The new reader queued behind the writer, so it sees the writer's static.
        Assert.Equal(written, late.Body);
    }

    [Fact]
    [Trait("Category", "NativePhysics")]
    public void WorldAndViewDeclareConcurrentReads()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        using IPhysicsWorldQueryView view = world.CreateQueryViewExcludingStatics([]);
        Assert.IsAssignableFrom<IPhysicsConcurrentReadSource>(world);
        Assert.IsAssignableFrom<IPhysicsConcurrentReadSource>(view);
    }

    [Fact]
    public void AnUnchangedLeaseSourceStillCompilesAndWorksSerially()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        world.AddStatic(Box, Pose.At(new Vector3(2f, 0f, 0f)));
        IPhysicsQueryLeaseSource source = new ForwardingLeaseSource((IPhysicsQueryLeaseSource)world);
        Assert.False(source is IPhysicsConcurrentReadSource);
        using (IPhysicsQueryLease lease = source.AcquireQueryReadLease())
        {
            Assert.Same(world, lease.SourceWorld);
            Assert.Throws<InvalidOperationException>(() => source.AcquireQueryReadLease());
            Assert.True(world.Raycast(Vector3.Zero, Vector3.UnitX, 8f, out _));
            lease.AssertCurrent();
        }
        world.AddStatic(Box, Pose.At(new Vector3(5f, 0f, 0f)));
    }

    sealed class ForwardingLeaseSource(IPhysicsQueryLeaseSource inner) : IPhysicsQueryLeaseSource
    {
        public IPhysicsQueryLease AcquireQueryReadLease() => inner.AcquireQueryReadLease();
    }

}
