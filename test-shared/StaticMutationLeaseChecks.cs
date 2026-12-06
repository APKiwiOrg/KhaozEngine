using System;
using System.Linq;
using System.Numerics;
using System.Threading;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Physics;

internal static class StaticMutationLeaseChecks
{
    static readonly BoxShape Box = new(new Vector3(0.5f));

    internal static void AcquisitionAlonePreservesBothGenerationsAndCapturesTheCompleteOwner(IPhysicsWorld world)
    {
        Vector3 origin = new(128, 32, -64);
        world.Rebase(origin);
        long geometry = ReadGeneration(world), statics = StaticRevision(world);

        using (IPhysicsStaticMutationLease lease = Acquire(world))
        {
            Assert.Same(world, lease.SourceWorld);
            Assert.Equal(origin, lease.Origin);
            Assert.Equal(statics, lease.StaticGeometryGeneration);
            lease.AssertCurrent();
        }

        Assert.Equal(geometry, ReadGeneration(world));
        Assert.Equal(statics, StaticRevision(world));
    }

    internal static void StaticEditsKeepTheirExactRevisionHooksInsideAndOutsideTheLease(IPhysicsWorld world, bool leased, bool missingRemovalAdvancesGeneration)
    {
        long geometry = ReadGeneration(world), statics = StaticRevision(world);
        using (IPhysicsStaticMutationLease? lease = leased ? Acquire(world) : null)
        {
            StaticHandle handle = world.AddStatic(Box, Pose.At(new(2, 0, 0)));
            Assert.Equal(statics + 1, StaticRevision(world));
            Assert.True(world.Raycast(Vector3.Zero, Vector3.UnitX, 4, out RayHit hit));
            Assert.Equal(handle, hit.Body);
            lease?.AssertCurrent();
            if (lease is not null) Assert.Equal(statics + 1, lease.StaticGeometryGeneration);

            world.RemoveStatic(handle);
            Assert.Equal(statics + 2, StaticRevision(world));
            Assert.False(world.Raycast(Vector3.Zero, Vector3.UnitX, 4, out _));
            world.RemoveStatic(handle);
            Assert.Equal(statics + 2, StaticRevision(world));
            lease?.AssertCurrent();
            if (lease is not null) Assert.Equal(statics + 2, lease.StaticGeometryGeneration);
        }

        Assert.Equal(geometry + (missingRemovalAdvancesGeneration ? 3 : 2), ReadGeneration(world));
    }

    internal static void AnActiveReadRefusesAcquisitionBeforeEitherGenerationChanges(IPhysicsWorld world, Func<IDisposable> acquireRead)
    {
        long geometry = ReadGeneration(world), statics = StaticRevision(world);
        using (IDisposable read = acquireRead())
        {
            Assert.Throws<InvalidOperationException>(() => Acquire(world));
            Assert.Equal(statics, StaticRevision(world));
            Assert.False(world.Raycast(Vector3.Zero, Vector3.UnitX, 4, out _));
        }

        Assert.Equal(geometry, ReadGeneration(world));
        using IPhysicsStaticMutationLease next = Acquire(world);
        next.AssertCurrent();
    }

    internal static void NestedMutationAndExplicitReadLeasesAreRefusedWithoutShorteningTheWriter(IPhysicsWorld world)
    {
        using IPhysicsWorldQueryView view = world.CreateQueryViewExcludingStatics([]);
        using IPhysicsStaticMutationLease lease = Acquire(world);
        long statics = lease.StaticGeometryGeneration;

        Assert.Throws<InvalidOperationException>(() => Acquire(world));
        Assert.Throws<InvalidOperationException>(() => Read(world));
        Assert.Throws<InvalidOperationException>(
            ((IPhysicsQueryLeaseSource)view).AcquireQueryReadLease);
        LeaseTestThread.AssertWaits(() => world.AddStatic(Box, Pose.Identity));
        Assert.Equal(statics, lease.StaticGeometryGeneration);
        world.AddStatic(Box, Pose.Identity);
        lease.AssertCurrent();
    }

    internal static void ReadLeaseHoldsOutAWriterUntilRelease(IPhysicsWorld world)
    {
        long statics = StaticRevision(world);
        using var attempting = new ManualResetEventSlim();
        using var published = new ManualResetEventSlim();
        LeaseTestThread? pending = null;
        using (IPhysicsQueryLease read = Read(world))
        {
            // The worker has no other wait. Interrupting admission proves it reached the gate,
            // rather than assuming an unscheduled worker is blocked because a signal is absent.
            LeaseTestThread.AssertWaits(() =>
            {
                using IPhysicsStaticMutationLease writer = Acquire(world);
                world.AddStatic(Box, Pose.Identity);
            });
            pending = LeaseTestThread.Start(() =>
            {
                attempting.Set();
                using (IPhysicsStaticMutationLease writer = Acquire(world))
                    world.AddStatic(Box, Pose.Identity);
                published.Set();
            });
            LeaseTestThread.Await(attempting);
            Assert.False(published.IsSet);
            Assert.Equal(statics, StaticRevision(world));
            read.AssertCurrent();
        }

        pending.Join();
        LeaseTestThread.Await(published);
        Assert.Equal(statics + 1, StaticRevision(world));
    }

    internal static void ACompletedStaticEditHoldsReadersOutUntilMetadataPublication(IPhysicsWorld world)
    {
        StaticHandle? published = null;
        using var attempting = new ManualResetEventSlim();
        using var completed = new ManualResetEventSlim();
        LeaseTestThread? pending = null;
        using (IPhysicsStaticMutationLease writer = Acquire(world))
        {
            StaticHandle installed = world.AddStatic(Box, Pose.At(new(2, 0, 0)));
            LeaseTestThread.AssertWaits(ReadPublished);
            pending = LeaseTestThread.Start(() =>
            {
                attempting.Set();
                ReadPublished();
                completed.Set();
            });
            LeaseTestThread.Await(attempting);
            Assert.False(completed.IsSet);
            published = installed;
            writer.AssertCurrent();
        }

        pending.Join();
        LeaseTestThread.Await(completed);

        void ReadPublished()
        {
            using IPhysicsQueryLease read = Read(world);
            Assert.NotNull(published);
            Assert.True(world.Raycast(Vector3.Zero, Vector3.UnitX, 4, out RayHit hit));
            Assert.Equal(published.Value, hit.Body);
            read.AssertCurrent();
        }
    }

    internal static void WrongThreadCannotInspectOrReleaseTheWriter(IPhysicsWorld world)
    {
        using IPhysicsStaticMutationLease lease = Acquire(world);
        LeaseTestThread.Start(() =>
        {
            Assert.Throws<InvalidOperationException>(lease.AssertCurrent);
            Assert.Throws<InvalidOperationException>(() => lease.StaticGeometryGeneration);
            Assert.Throws<InvalidOperationException>(lease.Dispose);
        }).Join();

        lease.AssertCurrent();
        LeaseTestThread.AssertWaits(() => world.AddStatic(Box, Pose.Identity));
        world.AddStatic(Box, Pose.Identity);
    }

    internal static void ExpiredLeaseCannotCertifyOrReleaseAReplacementLease(IPhysicsWorld world)
    {
        IPhysicsStaticMutationLease expired = Acquire(world);
        expired.Dispose();
        using (IPhysicsStaticMutationLease current = Acquire(world))
        {
            Assert.Throws<ObjectDisposedException>(expired.AssertCurrent);
            Assert.Throws<ObjectDisposedException>(() => expired.StaticGeometryGeneration);
            expired.Dispose();
            current.AssertCurrent();
            LeaseTestThread.AssertWaits(() => world.AddStatic(Box, Pose.Identity));
        }

        LeaseTestThread.Start(() => world.AddStatic(Box, Pose.Identity)).Join();
    }

    internal static void AComposingFailureReleasesTheWriterWithoutRollingBackItsEdits(IPhysicsWorld world)
    {
        var failure = new InvalidOperationException("Metadata publication failed.");
        Action compose = () =>
        {
            using IPhysicsStaticMutationLease writer = Acquire(world);
            world.AddStatic(Box, Pose.At(new(2, 0, 0)));
            throw failure;
        };
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(compose));

        LeaseTestThread.Start(() =>
        {
            using IPhysicsQueryLease read = Read(world);
            Assert.True(world.Raycast(Vector3.Zero, Vector3.UnitX, 4, out _));
            read.AssertCurrent();
        }).Join();
        LeaseTestThread.Start(() => world.AddStatic(Box, Pose.At(new(6, 0, 0)))).Join();
    }

    internal static void InvalidatedWriterRefusesUseButDisposalStillReleasesTheGate(IPhysicsWorld world, bool disposeOwner, bool releaseRejectsStaleWriter)
    {
        IPhysicsStaticMutationLease lease = Acquire(world);
        if (disposeOwner) world.Dispose();
        else world.Rebase(new(8, 16, -32));

        if (disposeOwner && !releaseRejectsStaleWriter)
        {
            Assert.Throws<ObjectDisposedException>(lease.AssertCurrent);
            Assert.Throws<ObjectDisposedException>(() => lease.StaticGeometryGeneration);
        }
        else
        {
            Assert.Throws<InvalidOperationException>(lease.AssertCurrent);
            Assert.Throws<InvalidOperationException>(() => lease.StaticGeometryGeneration);
        }
        if (releaseRejectsStaleWriter) Assert.Throws<InvalidOperationException>(lease.Dispose);
        lease.Dispose();
        Assert.Throws<ObjectDisposedException>(lease.AssertCurrent);
        LeaseTestThread.Start(world.Dispose).Join();
    }

    internal static void FailedAcquisitionOnADisposedOwnerDoesNotLeakTheWriter(IPhysicsWorld world)
    {
        world.Dispose();
        Assert.Throws<ObjectDisposedException>(() => Acquire(world));
        LeaseTestThread.Start(world.Dispose).Join();
    }

    internal static void BorrowedViewsRetainReadCapabilitiesWithoutExposingMutation(IPhysicsWorld world)
    {
        using IPhysicsWorldQueryView view = world.CreateQueryViewExcludingStatics([]);
        Assert.False(view is IPhysicsStaticMutationSource);
        using IPhysicsQueryLease read = ((IPhysicsQueryLeaseSource)view).AcquireQueryReadLease();
        Assert.Same(world, read.SourceWorld);
        Assert.Throws<InvalidOperationException>(() => Acquire(world));
        read.AssertCurrent();
    }

    internal static void StaticEditsInvalidateInstalledSupportAndCertifiedSweepEvidence(IPhysicsWorld world, bool leased, Func<int>? supportCaptures = null)
    {
        var footprint = Assert.IsAssignableFrom<IPhysicsSupportFootprint>(world);
        StaticHandle floor = world.AddStatic(new BoxShape(new(2, 1, 2)), Pose.At(new(0, -1, 0)));
        AssertSupport(floor, 0);
        int? captures = supportCaptures?.Invoke();
        AssertSupport(floor, 0);
        Assert.Equal(captures, supportCaptures?.Invoke());
        Assert.Equal(CapsuleSweepStatus.Clear, Sweep(world).Status);

        using (IPhysicsStaticMutationLease? writer = leased ? Acquire(world) : null)
        {
            world.RemoveStatic(floor);
            floor = world.AddStatic(new BoxShape(new(2, 1, 2)), Pose.At(new(0, -0.875f, 0)));
            world.AddStatic(Box, Pose.At(new(2, 2, 0)));
            writer?.AssertCurrent();
        }

        AssertSupport(floor, 0.125);
        if (supportCaptures is not null) Assert.True(supportCaptures() > captures);
        var hit = Sweep(world);
        Assert.Equal(CapsuleSweepStatus.Hit, hit.Status);
        Assert.True(hit.ClearThroughDistance <= 1.25 && hit.ImpactDistance >= 1.25);
        Assert.InRange(hit.CertifiedErrorMetres, 0, 0.001f);
        using (IPhysicsStaticMutationLease? writer = leased ? Acquire(world) : null)
            world.RemoveStatic(floor);
        using IPhysicsQueryLease read = Read(world);
        var members = new SupportFootprintMember[16];
        var joins = new ulong[16];
        SupportFootprintResult absent = footprint.QuerySupportFootprint(read, FootprintRequest(), members, joins);
        Assert.Equal(CapsuleFeatureStatus.Complete, absent.Status);
        Assert.Equal(0, absent.Members);

        void AssertSupport(StaticHandle expected, double height)
        {
            using IPhysicsQueryLease lease = Read(world);
            var members = new SupportFootprintMember[16];
            var joins = new ulong[16];
            SupportFootprintResult result = footprint.QuerySupportFootprint(lease, FootprintRequest(), members, joins);
            Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
            SupportFootprintMember member = Assert.Single(members.Take(result.Members));
            Assert.Equal(expected, member.Static);
            Assert.True(member.HasDiscMaximum);
            Assert.Equal(height, member.DiscHeightUpper);
            footprint.AssertFootprintCurrent(result, lease);
        }
    }

    internal static CapsuleSweepResult Sweep(IPhysicsWorld world)
    {
        using var lease = Read(world);
        return Assert.IsAssignableFrom<IPhysicsCapsuleSweep>(world).SweepCapsuleCertified(new CapsuleShape(0.25f, 0.5f),
            Pose.At(new(0, 2, 0)), new(4, 0, 0), QueryFilter.StaticsOnly);
    }

    static SupportFootprintRequest FootprintRequest() => new(Vector2.Zero, 0.2f, -0.4, 0.4,
        0.70710677f, 0.0001f,
        new(new CapsuleShape(0.01f, 0.01f), Pose.At(new(0, 0.416f, 0)), 0.802f),
        new(new CapsuleShape(0.2f, 0.01f), Pose.At(new(0, 0.606f, 0)), 0.802f));

    internal static IPhysicsStaticMutationLease Acquire(IPhysicsWorld world) =>
        Assert.IsAssignableFrom<IPhysicsStaticMutationSource>(world).AcquireStaticMutationLease();

    internal static IPhysicsQueryLease Read(IPhysicsWorld world) =>
        Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(world).AcquireQueryReadLease();

    internal static long ReadGeneration(IPhysicsWorld world)
    {
        using var lease = Read(world);
        return lease.GeometryGeneration;
    }

    internal static long StaticRevision(IPhysicsWorld world) =>
        Assert.IsAssignableFrom<IPhysicsStaticGeometrySource>(world).StaticGeometryGeneration;
}
