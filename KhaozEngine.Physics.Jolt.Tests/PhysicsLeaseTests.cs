using System;
using System.Numerics;
using KhaozEngine.Tests.Native;
using System.Threading.Tasks;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class PhysicsLeaseTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(30);

    [Fact, Trait("Category", "Native")]
    public void BorrowedFootprintValidationRejectsAnotherReceiver()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        using var other = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        world.AddStatic(new BoxShape(new(1, .5f, 1)), Pose.At(new(0, -.5f, 0)));
        using var token = ((IPhysicsTransientQueryLeaseSource)world).AcquireTransientQueryLease();
        var read = new PhysicsFootprintRead(null, token);
        var proposal = new SupportFootprintProposal(new CapsuleShape(.25f, .01f), Pose.At(new(0, .9f, 0)), 2);
        var request = new SupportFootprintRequest(Vector2.Zero, .25f, -1, 1, .8f, .0001f, proposal, proposal);
        var members = new SupportFootprintMember[SupportFootprintResult.MaximumElements];
        var joins = new ulong[members.Length * SupportFootprintResult.JoinWordsFor(members.Length)];
        var evidence = read.QueryFootprint(world, request, members, joins);
        Assert.Equal(CapsuleFeatureStatus.Complete, evidence.Result.Status);
        read.AssertFootprintCurrent(world, evidence);

        var refused = Assert.Throws<PhysicsEvidenceCurrentnessException>(() => read.AssertFootprintCurrent(other, evidence));
        Assert.Equal(PhysicsEvidenceCurrentnessFailure.WrongReceiver, refused.Reason);
    }

    [Fact, Trait("Category", "Native")]
    [Trait("Issue", "2051")]
    public void BorrowedFootprintCannotSurviveReacquisitionAtTheSameGeneration()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        world.AddStatic(new BoxShape(new(1, .5f, 1)), Pose.At(new(0, -.5f, 0)));
        var source = (IPhysicsTransientQueryLeaseSource)world;
        var first = source.AcquireTransientQueryLease();
        var probe = new CapsuleShape(.25f, .01f);
        var proposal = new SupportFootprintProposal(probe, Pose.At(new(0, .9f, 0)), 2);
        var request = new SupportFootprintRequest(Vector2.Zero, .25f, -1, 1, .8f, .0001f, proposal, proposal);
        var members = new SupportFootprintMember[SupportFootprintResult.MaximumElements];
        var joins = new ulong[members.Length * SupportFootprintResult.JoinWordsFor(members.Length)];
        var retained = first.QueryFootprint(world, request, members, joins, QueryFilter.StaticsOnly);
        first.AssertFootprintCurrent(world, retained);
        Assert.Null(retained.Result.Lease);
        long generation = first.GeometryGeneration;
        first.Dispose();

        using var second = source.AcquireTransientQueryLease();
        Assert.Equal(generation, second.GeometryGeneration);
        var stale = Record.Exception(first.AssertCurrent);
        var refusal = Record.Exception(() => second.AssertFootprintCurrent(world, retained));
        first.Dispose();
        second.AssertCurrent();
        Assert.IsType<ObjectDisposedException>(stale);
        Assert.Equal(PhysicsEvidenceCurrentnessFailure.WrongLease,
            Assert.IsType<PhysicsEvidenceCurrentnessException>(refusal).Reason);
        var current = second.QueryFootprint(world, request, members, joins, QueryFilter.StaticsOnly);
        second.AssertFootprintCurrent(world, current);
        Assert.Equal(retained.Result, current.Result);
        Assert.Equal(retained.Result.GetHashCode(), current.Result.GetHashCode());
    }

    [Fact, Trait("Category", "Native")]
    public async Task DisposalWaitsForReaderThenReleasesOnce()
    {
        JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        world.Step(1f / 60);
        ulong token = world.NativeTokenForTests;
        ulong tick = world.CompletedTick;
        var admitted = new TaskCompletionSource<IPhysicsQueryLease>(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposeQueued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var verified = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task reader = Task.Factory.StartNew(() =>
        {
            using IPhysicsQueryLease lease = world.AcquireQueryReadLease();
            Assert.Same(world, lease.SourceWorld);
            admitted.SetResult(lease);
            disposeQueued.Task.WaitAsync(TestTimeout).GetAwaiter().GetResult();
            Assert.Throws<InvalidOperationException>(() => { world.AcquireQueryReadLease(); });
            Assert.Throws<InvalidOperationException>(() => { world.AcquireStaticMutationLease(); });
            Assert.Throws<InvalidOperationException>(() =>
            {
                world.AddStatic(new BoxShape(Vector3.One), new Pose(Vector3.Zero, Quaternion.Identity));
            });
            Assert.Throws<InvalidOperationException>(world.Dispose);
            Assert.Equal((int)khaoz_status_code.KHAOZ_OK, ReadEmptyTick(token, tick));
            lease.AssertCurrent();
            verified.SetResult();
            release.Task.WaitAsync(TestTimeout).GetAwaiter().GetResult();
        }, TaskCreationOptions.LongRunning);

        Task? concurrent = null;
        Task? disposal = null;
        try
        {
            IPhysicsQueryLease lease = await admitted.Task.WaitAsync(TestTimeout);
            Assert.IsAssignableFrom<IPhysicsConcurrentReadSource>(world);
            concurrent = Task.Run(() =>
            {
                using IPhysicsQueryLease second = world.AcquireQueryReadLease();
                second.AssertCurrent();
                Assert.Equal(lease.GeometryGeneration, second.GeometryGeneration);
            });
            await concurrent.WaitAsync(TestTimeout);

            disposal = Task.Factory.StartNew(world.Dispose, TaskCreationOptions.LongRunning);
            Assert.True(world.WaitForQueuedWriter(TestTimeout));
            Assert.Throws<InvalidOperationException>(lease.Dispose);
            Assert.Throws<InvalidOperationException>(lease.AssertCurrent);
            disposeQueued.SetResult();
            await verified.Task.WaitAsync(TestTimeout);
            Assert.False(disposal.IsCompleted);
        }
        finally
        {
            disposeQueued.TrySetResult();
            release.TrySetResult();
            disposal ??= Task.Factory.StartNew(world.Dispose, TaskCreationOptions.LongRunning);
            await Task.WhenAll(reader, disposal, concurrent ?? Task.CompletedTask).WaitAsync(TestTimeout);
        }

        Assert.Throws<ObjectDisposedException>(() => { world.AcquireQueryReadLease(); });
        Assert.Equal((int)khaoz_status_code.KHAOZ_ERROR_STALE_HANDLE, ReadEmptyTick(token, tick));
        world.Dispose();
        Assert.Equal((int)khaoz_status_code.KHAOZ_ERROR_STALE_HANDLE, ReadEmptyTick(token, tick));
    }

    private static unsafe int ReadEmptyTick(ulong token, ulong tick)
    {
        khaoz_counts counts = default;
        return KhaozNative.khaoz_physics_read(token, tick, (uint)khaoz_record_kind.KHAOZ_RECORD_BODY, null, 0, &counts);
    }
}
