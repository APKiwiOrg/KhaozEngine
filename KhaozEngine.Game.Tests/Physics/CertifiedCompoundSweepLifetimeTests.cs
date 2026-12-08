using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;
using static KhaozEngine.Tests.Physics.CertifiedGeneralSweepFixture;
using static KhaozEngine.Tests.Physics.CertifiedCompoundSweepTests;

namespace KhaozEngine.Tests.Physics;

[Collection("AllocSensitive")]
public sealed class CertifiedCompoundSweepLifetimeTests
{
    static readonly Vector3 Start = new(-2, 0, 0), Delta = new(8, 0, 0);

    [Fact]
    public void CompoundMutationAndConcurrentScratchKeepInstallationLifetime()
    {
        var fault = new JoltSweepPlacementFault();
        using var world = fault.CreateWorld();
        var shape = new CompoundShape(Pair());
        var handle = world.AddStatic(shape, Pose.Identity);
        HitContains(Read(world, Start, Delta), 1.625, 1.625);
        StaticHandle original = handle;
        var originalPlacement = Leaf(original.Value);
        world.Rebase(new(16, 8, -16));
        world.Rebase(world.Origin);
        HitContains(Read(world, Start - world.Origin, Delta), 1.625, 1.625);
        world.RemoveStatic(handle);
        handle = world.AddStatic(shape, Pose.At(-world.Origin));
        Assert.NotEqual(original, handle);
        var replacement = Leaf(handle.Value);
        Assert.NotEqual(originalPlacement.shape, replacement.shape);
        Func<CapsuleSweepResult> readStatic = () => Read(world, Start - world.Origin, Delta);
        HitContains(readStatic(), 1.625, 1.625);
        fault.StalePlacement = (originalPlacement.logical_id, originalPlacement.shape, originalPlacement.generation);
        fault.RequireRefusal(world, (ulong)handle.Value, 0, readStatic);
        HitContains(readStatic(), 1.625, 1.625);
        fault.StalePlacement = ((ulong)original.Value, replacement.shape, replacement.generation);
        fault.RequireRefusal(world, (ulong)handle.Value, 0, readStatic);
        HitContains(readStatic(), 1.625, 1.625);
        fault.StalePlacement = (replacement.logical_id, replacement.shape, originalPlacement.generation);
        fault.RequireRefusal(world, (ulong)handle.Value, 0, readStatic);
        HitContains(readStatic(), 1.625, 1.625);

        var body = world.AddDynamic(shape, Pose.At(new(40, 0, 0)), new DynamicBodyDescription(1));
        StepUntilSleeping(world, body);
        HitContains(Read(world, new(38, 0, 0), Delta, filter: QueryFilter.DynamicsOnly), 1.625, 1.625);
        world.SetDynamicVelocity(body, Vector3.UnitX, Vector3.Zero);
        Assert.True(world.IsAwake(body));
        world.Step(1f / 30);
        Pose pose = world.GetDynamicPose(body);
        HitContains(Read(world, pose.Position + Start, Delta, filter: QueryFilter.DynamicsOnly), 1.625, 1.625);
        var joint = world.AddConstraint(ConstraintDescription.HingeJoint(ConstraintAttachment.OnBody(body),
            ConstraintAttachment.AtWorld(pose.Position), Vector3.Zero, Vector3.Zero, Vector3.UnitY, Vector3.UnitY)
            with
        { Motor = ConstraintMotor.HingeVelocity, MotorTarget = 0 });
        world.SetConstraintTarget(joint, 0.5f);
        HitContains(Read(world, Start - world.Origin, Delta, filter: QueryFilter.StaticsOnly), 1.625, 1.625);
        world.RemoveConstraint(joint);
        DynamicBodyHandle oldBody = body;
        var oldDynamic = Leaf(oldBody.Value);
        Pose replacementPose = world.GetDynamicPose(body);
        world.RemoveDynamic(body);
        body = world.AddDynamic(shape, replacementPose, new DynamicBodyDescription(1));
        Assert.NotEqual(oldBody, body);
        Assert.NotEqual(oldDynamic.shape, Leaf(body.Value).shape);
        Func<CapsuleSweepResult> readDynamic =
            () => Read(world, replacementPose.Position + Start, Delta, filter: QueryFilter.DynamicsOnly);
        HitContains(readDynamic(), 1.625, 1.625);
        fault.StalePlacement = (oldDynamic.logical_id, oldDynamic.shape, oldDynamic.generation);
        fault.RequireRefusal(world, (ulong)body.Value, 0, readDynamic);
        HitContains(readDynamic(), 1.625, 1.625);
        world.RemoveDynamic(body);

        using (var excluded = world.CreateQueryViewExcludingStatics([handle]))
        using (var included = world.CreateQueryViewExcludingStatics([]))
        {
            IPhysicsQueryLease lease = ((IPhysicsQueryLeaseSource)excluded).AcquireQueryReadLease();
            var dimensions = new CapsuleQueryDimensions(0.25f, 1);
            Pose query = Pose.At(Start - world.Origin);
            Clear(((IPhysicsCapsuleGeometryQueries)excluded).SweepCapsuleCertified(dimensions, query, Delta), 8);
            HitContains(((IPhysicsCapsuleGeometryQueries)included).SweepCapsuleCertified(dimensions, query, Delta), 1.625, 1.625);
            using var foreign = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
            Assert.Same(world, lease.SourceWorld);
            Assert.NotSame(foreign, lease.SourceWorld);
            var wrongThread = BoundedThread.Start(() => Assert.Throws<InvalidOperationException>(() => lease.AssertCurrent()));
            wrongThread.Join();
            lease.Dispose();
            Assert.Throws<ObjectDisposedException>(() => lease.AssertCurrent());
            HitContains(((IPhysicsCapsuleGeometryQueries)included).SweepCapsuleCertified(dimensions, query, Delta), 1.625, 1.625);
        }
        var disposedView = world.CreateQueryViewExcludingStatics([]);
        disposedView.Dispose();
        Assert.Throws<ObjectDisposedException>(() => ((IPhysicsCapsuleGeometryQueries)disposedView)
            .SweepCapsuleCertified(new(0.25f, 1), Pose.At(Start - world.Origin), Delta));
        CertifiedSweepLifetimeTests.AssertConcurrentSweepLoans(world,
            owner => owner.SweepCapsuleCertified(new CapsuleQueryDimensions(0.25f, 1), Pose.At(Start - world.Origin), Delta), 1.625);
        world.RemoveStatic(handle);
        Clear(Read(world, Start - world.Origin, Delta), 8);

        khaoz_leaf_bounds Leaf(int id) => Assert.Single(world.CopyLiveLeafBounds(), row => row.logical_id == (ulong)id && row.leaf_id == 0);
    }

    [Fact]
    public void CompoundWarmDimensionAndRefusalQueriesAllocateNothing()
    {
        var fault = new JoltSweepPlacementFault();
        using var world = fault.CreateWorld();
        var handle = world.AddStatic(new CompoundShape(Pair()), Pose.Identity);
        foreach ((float radius, float length) in new[] { (0.4f, 0.59999996f), (0.40000007f, 0.6000001f), (0.25f, 1f) })
        {
            var shape = new CapsuleShape(radius, length);
            Pose pose = Pose.At(Start);
            var expected = world.SweepCapsuleCertified(shape, pose, Delta);
            HitContains(expected, 2d - 0.125 - radius, 2d - 0.125 - radius);
            CertifiedSweepAllocationTests.AssertWarmSweepOverloads(world, shape, pose, Delta, expected);
        }

        Pose overlap = Pose.Identity;
        var probe = new CapsuleShape(0.25f, 1);
        HitContains(world.SweepCapsuleCertified(probe, overlap, Vector3.UnitX), 0, 0);
        fault.LogicalId = (ulong)handle.Value;
        fault.Leaf = 1;
        try
        {
            world.InvalidateProofCaptureForTests();
            Refused(world.SweepCapsuleCertified(probe, overlap, Vector3.UnitX));
            Assert.True(fault.Observed);
            CertifiedSweepAllocationTests.AssertWarmSweepOverloads(world, probe, overlap, Vector3.UnitX, default);
        }
        finally
        {
            fault.LogicalId = null;
            world.InvalidateProofCaptureForTests();
        }
        HitContains(world.SweepCapsuleCertified(probe, overlap, Vector3.UnitX), 0, 0);
    }
}
