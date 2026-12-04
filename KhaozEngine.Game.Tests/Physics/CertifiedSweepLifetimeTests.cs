using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using Xunit;
using static KhaozEngine.Tests.Physics.CertifiedGeneralSweepFixture;

namespace KhaozEngine.Tests.Physics;

[Collection("AllocSensitive")]
public sealed class CertifiedSweepLifetimeTests
{
    static readonly Quaternion Cyclic = new(0.5f, 0.5f, 0.5f, 0.5f);
    static readonly BoxShape Box = new(new(0.5f, 0.25f, 0.125f));
    static readonly Vector3 Start = new(-2, 0, 0), Delta = new(4, 0, 0);
    static readonly CapsuleShape Capsule = new(0.25f, 1);

    [Theory, MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    [Trait("Category", "PhysicsParity")]
    public void RotatedBoxMutationAndFrameEvidenceStayCurrent(bool candidate)
    {
        using var world = PhysicsBackendWorlds.Create(candidate, Vector3.Zero);
        StaticHandle original = world.AddStatic(Box, new Pose(Vector3.Zero, Cyclic));
        using var excluded = world.CreateQueryViewExcludingStatics([original]);
        using var included = world.CreateQueryViewExcludingStatics([]);
        using (IPhysicsQueryLease lease = ((IPhysicsQueryLeaseSource)excluded).AcquireQueryReadLease())
        {
            Assert.Same(world, lease.SourceWorld);
            Clear(Query(excluded), 4);
            HitContains(Query(included), 1.625, 1.625);
            lease.AssertCurrent();
        }
        IPhysicsQueryLease disposed = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
        disposed.Dispose();
        Assert.Throws<ObjectDisposedException>(() => disposed.AssertCurrent());
        HitContains(Read(world, Start, Delta), 1.625, 1.625);
        world.RemoveStatic(original);
        Clear(Read(world, Start, Delta), 4);
        StaticHandle replacement = world.AddStatic(Box, new Pose(Vector3.Zero, Cyclic));
        Assert.NotEqual(original, replacement);
        using (IPhysicsQueryLease lease = ((IPhysicsQueryLeaseSource)excluded).AcquireQueryReadLease())
            HitContains(Query(excluded), 1.625, 1.625);
        world.Rebase(new(16, 8, -16));
        CapsuleSweepResult translated = Read(world, Start - world.Origin, Delta);
        HitContains(translated, 1.625, 1.625);
        world.Rebase(world.Origin);
        Assert.Equal(translated, Read(world, Start - world.Origin, Delta));

        DynamicBodyHandle body = world.AddDynamic(Box, new Pose(new(40, 0, 0), Cyclic), new DynamicBodyDescription(1));
        if (world is BepuPhysicsWorld bepu)
        {
            var dynamics = bepu.DynamicHandlesForTests;
            Mutate(bepu, simulation =>
            {
                var reference = simulation.Bodies[dynamics[body.Value].Handle];
                reference.Awake = false;
            });
            Assert.False(world.IsAwake(body));
        }
        else StepUntilSleeping(world, body);
        Pose sleeping = world.GetDynamicPose(body);
        HitContains(Read(world, new(38, 0, 0), Delta, filter: QueryFilter.DynamicsOnly), 1.625, 1.625);
        world.SetDynamicVelocity(body, Vector3.UnitX, Vector3.Zero);
        Assert.True(world.IsAwake(body));
        world.Step(1f / 30);
        Pose current = world.GetDynamicPose(body);
        Assert.True(current.Position.X > sleeping.Position.X);
        Vector3 start = current.Position - new Vector3(2, 0, 0);
        HitContains(Read(world, start, Delta, filter: QueryFilter.DynamicsOnly), 1.625, 1.625);
        ConstraintDescription description = ConstraintDescription.HingeJoint(ConstraintAttachment.OnBody(body),
            ConstraintAttachment.AtWorld(current.Position), Vector3.Zero, Vector3.Zero, Vector3.UnitY, Vector3.UnitY)
            with
        { Motor = ConstraintMotor.HingeVelocity, MotorTarget = 0 };
        ConstraintHandle joint = world.AddConstraint(description);
        HitContains(Read(world, Start - world.Origin, Delta, filter: QueryFilter.StaticsOnly), 1.625, 1.625);
        world.SetConstraintTarget(joint, 0.5f);
        HitContains(Read(world, Start - world.Origin, Delta, filter: QueryFilter.StaticsOnly), 1.625, 1.625);
        world.RemoveConstraint(joint);
        world.RemoveDynamic(body);
        HitContains(Read(world, Start - world.Origin, Delta), 1.625, 1.625);
    }

    [Fact]
    public void RotatedBoxStaleInstallationAndMissedMutationRefuse()
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        StaticHandle original = world.AddStatic(Box, new Pose(Vector3.Zero, Cyclic));
        var captures = world.InstalledSweepStaticsForTests;
        InstalledSweepGeometry old = captures[original.Value]!;
        world.RemoveStatic(original);
        StaticHandle replacement = world.AddStatic(Box, new Pose(new(1, 0, 0), Cyclic));
        HitContains(Read(world, Start, Delta), 2.625, 2.625);
        InstalledSweepGeometry current = captures[replacement.Value]!;
        world.ReplaceStaticSweepCaptureForTests(replacement, old);
        Refused(Read(world, Start, Delta));
        world.ReplaceStaticSweepCaptureForTests(replacement, current);
        HitContains(Read(world, Start, Delta), 2.625, 2.625);
        world.AdvanceUnhandledGenerationForTests();
        Refused(Read(world, Start, Delta));
        world.AddStatic(Box, new Pose(new(20, 0, 0), Cyclic));
        Refused(Read(world, Start, Delta));
    }

    [Fact]
    public void RotatedBoxFailedMutationCannotBeHealedByAnUnrelatedAdd()
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        world.AddStatic(Box, new Pose(Vector3.Zero, Cyclic));
        HitContains(Read(world, Start, Delta), 1.625, 1.625);
        ConstraintDescription broken = ConstraintDescription.BallSocketJoint(ConstraintAttachment.AtWorld(Vector3.Zero),
            ConstraintAttachment.OnBody(new DynamicBodyHandle(99999)), Vector3.Zero, Vector3.Zero);
        Assert.Throws<ArgumentException>(() => world.AddConstraint(broken));
        Refused(Read(world, Start, Delta));
        world.AddStatic(Box, new Pose(new(20, 0, 0), Cyclic));
        Refused(Read(world, Start, Delta));
    }

    [Fact]
    public void RotatedBoxDimensionAndWarmQueryParity()
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        world.AddStatic(Box, new Pose(Vector3.Zero, Cyclic));
        using (IPhysicsQueryLease lease = world.AcquireQueryReadLease())
        {
            foreach ((float radius, float length) in new[] { (0.4f, 0.59999996f), (0.40000007f, 0.6000001f), (0.25f, 1f) })
            {
                var shape = new CapsuleShape(radius, length);
                var dimensions = new CapsuleQueryDimensions(radius, length);
                Pose tangent = Pose.At(new(-0.125f - radius, 0, 0));
                CapsuleSweepResult shapeResult = world.SweepCapsuleCertified(shape, Pose.At(Start), Delta);
                HitContains(shapeResult, 2d - 0.125 - radius, 2d - 0.125 - radius);
                SameBits(shapeResult, world.SweepCapsuleCertified(dimensions, Pose.At(Start), Delta));
                CapsuleSweepResult boundary = world.SweepCapsuleCertified(dimensions, tangent, Vector3.Zero);
                Assert.True(boundary.IsComplete);
                CapsuleSweepResult refused = world.SweepCapsuleCertified(dimensions, Pose.At(Start), Delta, new(QueryMobility.All, 1));
                Refused(refused);
                QueryScratch retained = ConcurrentReadGateTests.Gate(world).ScratchPool.Constructed()[0];
                CapsuleSweepScratch retainedGeneral = retained.GeneralSweeps.Idle!;
                CapsuleSweepResult nested = NestedQuery(world, retained, dimensions, out CapsuleSweepScratch? retainedNested);
                SameBits(shapeResult, nested);
                Assert.NotNull(retainedNested);
                Assert.NotSame(retainedGeneral, retainedNested);
                CapsuleSweepResult measuredShape = default, measuredValue = default, measuredBoundary = default, measuredRefusal = default, measuredNested = default;
                CapsuleSweepScratch? measuredNestedScratch = null;
                int capacity = retained.SweepCandidates.Idle!.Capacity;
                long bytes = AllocationMeasurement.Measure(nameof(RotatedBoxDimensionAndWarmQueryParity), () =>
                {
                    measuredShape = world.SweepCapsuleCertified(shape, Pose.At(Start), Delta);
                    measuredValue = world.SweepCapsuleCertified(dimensions, Pose.At(Start), Delta);
                    measuredBoundary = world.SweepCapsuleCertified(dimensions, tangent, Vector3.Zero);
                    measuredRefusal = world.SweepCapsuleCertified(dimensions, Pose.At(Start), Delta, new(QueryMobility.All, 1));
                    measuredNested = NestedQuery(world, retained, dimensions, out measuredNestedScratch);
                });
                Assert.Equal(0, bytes);
                SameBits(shapeResult, measuredShape);
                SameBits(shapeResult, measuredValue);
                SameBits(boundary, measuredBoundary);
                Refused(measuredRefusal);
                SameBits(shapeResult, measuredNested);
                Assert.Same(retainedNested, measuredNestedScratch);
                Assert.Same(retainedGeneral, retained.GeneralSweeps.Idle);
                Assert.Equal(capacity, retained.SweepCandidates.Idle!.Capacity);
            }
        }
        using var barrier = new Barrier(2);
        CapsuleSweepResult[] results = new CapsuleSweepResult[2];
        BoundedThread StartReader(int index) => BoundedThread.Start(() =>
        {
            using IPhysicsQueryLease lease = world.AcquireQueryReadLease();
            BoundedThread.Arrive(barrier);
            results[index] = Query(world);
            BoundedThread.Arrive(barrier);
            lease.AssertCurrent();
        });
        BoundedThread a = StartReader(0), b = StartReader(1);
        a.Join(); b.Join();
        HitContains(results[0], 1.625, 1.625);
        SameBits(results[0], results[1]);
        QueryScratch[] readers = ConcurrentReadGateTests.Gate(world).ScratchPool.Constructed();
        Assert.True(readers.Length >= 2);
        Assert.NotSame(readers[0].GeneralSweeps.Idle, readers[1].GeneralSweeps.Idle);
    }

    [Fact]
    public void RotatedBoxNestedScratchBoundRefusesWithoutSharingOrGrowing()
    {
        using var world = new BepuPhysicsWorld(Vector3.Zero);
        world.AddStatic(Box, new Pose(Vector3.Zero, Cyclic));
        using IPhysicsQueryLease lease = world.AcquireQueryReadLease();
        HitContains(Query(world), 1.625, 1.625);
        QueryScratch scratch = ConcurrentReadGateTests.Gate(world).ScratchPool.Constructed()[0];
        var loans = new CapsuleSweepScratch[4];
        var results = new CapsuleSweepResult[5];
        void ReadNested(int depth)
        {
            results[depth] = Query(world);
            if (depth == loans.Length) return;
            CapsuleSweepScratch loan = scratch.GeneralSweeps.Take()!;
            loans[depth] = loan;
            try { ReadNested(depth + 1); }
            finally { scratch.GeneralSweeps.Restore(loan); }
        }
        ReadNested(0);
        for (int depth = 0; depth < loans.Length; depth++) HitContains(results[depth], 1.625, 1.625);
        Refused(results[4]);
        var retained = (CapsuleSweepScratch[])loans.Clone();
        long bytes = AllocationMeasurement.Measure(nameof(RotatedBoxNestedScratchBoundRefusesWithoutSharingOrGrowing), () => ReadNested(0));
        Assert.Equal(0, bytes);
        for (int depth = 0; depth < loans.Length; depth++)
        {
            HitContains(results[depth], 1.625, 1.625);
            Assert.Same(retained[depth], loans[depth]);
            for (int outer = 0; outer < depth; outer++) Assert.NotSame(loans[outer], loans[depth]);
        }
        Refused(results[4]);
        Assert.Same(retained[0], scratch.GeneralSweeps.Idle);
        HitContains(Query(world), 1.625, 1.625);
        lease.AssertCurrent();
    }

    static CapsuleSweepResult NestedQuery(BepuPhysicsWorld world, QueryScratch scratch,
        CapsuleQueryDimensions dimensions, out CapsuleSweepScratch? nested)
    {
        CapsuleSweepScratch outer = scratch.GeneralSweeps.Take()!;
        try
        {
            CapsuleSweepResult result = world.SweepCapsuleCertified(dimensions, Pose.At(Start), Delta);
            nested = scratch.GeneralSweeps.Idle;
            return result;
        }
        finally { scratch.GeneralSweeps.Restore(outer); }
    }

    static CapsuleSweepResult Query(object receiver) => ((IPhysicsCapsuleSweep)receiver).SweepCapsuleCertified(Capsule, Pose.At(Start), Delta);
}
