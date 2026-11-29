using System;
using System.Numerics;
using System.Threading.Tasks;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class PhysicsLeaseTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task DisposalWaitsForAdmittedReaderAndReaderCannotWrite()
    {
        JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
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
            Assert.Empty(world.ReadCompletedBodies().ToArray());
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
    }
}
