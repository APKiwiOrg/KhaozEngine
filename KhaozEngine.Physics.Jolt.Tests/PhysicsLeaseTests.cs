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

    [NativeFact]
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
