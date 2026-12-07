using System;
using System.Linq;
using System.Numerics;
using System.Reflection;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuUtilities.Memory;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using Xunit;
using StaticHandle = KhaozEngine.Physics.StaticHandle;

namespace KhaozEngine.Tests.Physics;

public sealed partial class StaticMutationLeaseTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StaticEditsInvalidateInstalledSupportAndCertifiedSweepEvidence(bool leased)
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        StaticMutationLeaseChecks.StaticEditsInvalidateInstalledSupportAndCertifiedSweepEvidence(world, leased,
            () => SupportCaptures(world));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedStaticInstallationRetainsConservativeInvalidationAndReleasesItsInterval(bool leased)
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        Assert.Equal(CapsuleSweepStatus.Clear, StaticMutationLeaseChecks.Sweep(world).Status);
        long geometry = ReadGeneration(world), statics = world.StaticGeometryGeneration;

        Assert.Throws<NotSupportedException>(() =>
        {
            using IPhysicsStaticMutationLease? writer = leased ? Acquire(world) : null;
            world.AddStatic(new UnsupportedShape(), Pose.Identity);
        });

        Assert.Equal(geometry + 1, ReadGeneration(world));
        Assert.Equal(statics + 1, world.StaticGeometryGeneration);
        Assert.Equal(CapsuleSweepStatus.Unresolved, StaticMutationLeaseChecks.Sweep(world).Status);
        LeaseTestThread.Start(() => world.AddStatic(Box, Pose.At(new(2, 2, 0)))).Join();
        // A later successful edit must not heal failed installation evidence.
        Assert.Equal(CapsuleSweepStatus.Unresolved, StaticMutationLeaseChecks.Sweep(world).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RemovingOwnedShapesReleasesRootChildAndMeshStorage(bool mesh)
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        PhysicsShape shape = mesh
            ? new TriangleMeshShape([new(0, -1, -1), new(0, 1, -1), new(0, 0, 1)], [0, 1, 2])
            : new CompoundShape([new(Box, Pose.Identity)]);
        using IPhysicsStaticMutationLease writer = Acquire(world);
        StaticHandle first = world.AddStatic(shape, Pose.At(new(2, 0, 0)));
        TypedIndex root = InstalledShape(world, first);
        Simulation simulation = world.SimulationForTests;
        int? child = mesh ? null : simulation.Shapes.GetShape<Compound>(root.Index).Children[0].ShapeIndex.Index;
        int installedStorage = OutstandingStorage(world);
        Assert.True(world.Raycast(Vector3.Zero, Vector3.UnitX, 4, out _));

        world.RemoveStatic(first);
        Assert.False(world.Raycast(Vector3.Zero, Vector3.UnitX, 4, out _));
        Assert.True(OutstandingStorage(world) < installedStorage);
        StaticHandle second = world.AddStatic(shape, Pose.At(new(2, 0, 0)));
        TypedIndex replacement = InstalledShape(world, second);
        // Mesh.Dispose alone returns buffers but leaks the root shape slot.
        Assert.Equal(root, replacement);
        Assert.Equal(installedStorage, OutstandingStorage(world));
        // Backing buffers can retain capacity while a compound child shape slot leaks.
        if (child is int originalChild)
            Assert.Equal(originalChild, simulation.Shapes.GetShape<Compound>(replacement.Index).Children[0].ShapeIndex.Index);
        Assert.True(world.Raycast(Vector3.Zero, Vector3.UnitX, 4, out RayHit hit));
        Assert.Equal(second, hit.Body);
        world.RemoveStatic(second);
        writer.AssertCurrent();
    }

    static int SupportCaptures(BepuPhysicsWorld world) => world.InstalledSupportGeometryForTests.Constructions;

    static TypedIndex InstalledShape(BepuPhysicsWorld world, StaticHandle handle) =>
        world.StaticHandlesForTests[handle.Value].Shape;

    static int OutstandingStorage(BepuPhysicsWorld world)
    {
        // Retained block capacity is not a leak. Count slots still loaned by the backend allocator,
        // independently of which returned buffer a subsequent mesh construction happens to reuse.
        var pools = (Array)typeof(BufferPool).GetField("pools", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(world.PoolForTests)!;
        return pools.Cast<object>().Sum(pool =>
        {
            var slots = (ManagedIdPool)pool.GetType().GetField("Slots")!.GetValue(pool)!;
            return slots.HighestPossiblyClaimedId + 1 - slots.AvailableIdCount;
        });
    }

    sealed class UnsupportedShape : PhysicsShape;
}
