using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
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

    [Fact]
    [Trait("Category", "NativePhysics")]
    public void RotatedBoxMutationAndFrameEvidenceStayCurrent()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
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
        StepUntilSleeping(world, body);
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
    public void RotatedBoxDimensionAndWarmQueryParity()
    {
        using var world = (JoltPhysicsWorld)PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        world.AddStatic(Box, new Pose(Vector3.Zero, Cyclic));
        using (var lease = world.AcquireQueryReadLease())
        {
            foreach ((float radius, float length) in new[] { (0.4f, 0.59999996f), (0.40000007f, 0.6000001f), (0.25f, 1f) })
            {
                var shape = new CapsuleShape(radius, length);
                var dimensions = new CapsuleQueryDimensions(radius, length);
                Pose pose = Pose.At(Start), tangent = Pose.At(new(-0.125f - radius, 0, 0));
                QueryFilter unsupported = new(QueryMobility.All, 1);
                CapsuleSweepResult expected = world.SweepCapsuleCertified(shape, pose, Delta);
                HitContains(expected, 2d - 0.125 - radius, 2d - 0.125 - radius);
                SameBits(expected, world.SweepCapsuleCertified(dimensions, pose, Delta));
                CapsuleSweepResult boundary = world.SweepCapsuleCertified(dimensions, tangent, Vector3.Zero);
                Assert.True(boundary.IsComplete);
                Refused(world.SweepCapsuleCertified(dimensions, pose, Delta, unsupported));

                object? outer = null, inner = null;
                bool insideOuter = false;
                CapsuleSweepResult nested = default, reentrant = default;
                Action<object, bool> observe = Observe;
                ReadNested();
                Assert.NotNull(outer);
                Assert.NotNull(inner);
                Assert.NotSame(outer, inner);
                SameBits(expected, nested);
                SameBits(expected, reentrant);
                (object retainedOuter, object retainedInner) = (outer, inner);
                CapsuleSweepResult measuredShape = default, measuredValue = default, measuredBoundary = default, measuredRefusal = default;
                long bytes = AllocationMeasurement.Measure(nameof(RotatedBoxDimensionAndWarmQueryParity), () =>
                {
                    measuredShape = world.SweepCapsuleCertified(shape, pose, Delta);
                    measuredValue = world.SweepCapsuleCertified(dimensions, pose, Delta);
                    measuredBoundary = world.SweepCapsuleCertified(dimensions, tangent, Vector3.Zero);
                    measuredRefusal = world.SweepCapsuleCertified(dimensions, pose, Delta, unsupported);
                    ReadNested();
                });
                Assert.Equal(0, bytes);
                SameBits(expected, measuredShape);
                SameBits(expected, measuredValue);
                SameBits(boundary, measuredBoundary);
                Refused(measuredRefusal);
                SameBits(expected, nested);
                SameBits(expected, reentrant);
                Assert.Same(retainedOuter, outer);
                Assert.Same(retainedInner, inner);

                void ReadNested()
                {
                    world.ObserveSweepScratchForTests = observe;
                    try { reentrant = world.SweepCapsuleCertified(dimensions, pose, Delta); }
                    finally { world.ObserveSweepScratchForTests = null; }
                }

                void Observe(object loan, bool entering)
                {
                    if (!entering) return;
                    if (insideOuter)
                    {
                        inner = loan;
                        return;
                    }
                    outer = loan;
                    insideOuter = true;
                    try { nested = world.SweepCapsuleCertified(dimensions, pose, Delta); }
                    finally { insideOuter = false; }
                }
            }
            lease.AssertCurrent();
        }

        AssertConcurrentSweepLoans(world, world => Query(world), 1.625);
    }

    internal static void AssertConcurrentSweepLoans(JoltPhysicsWorld world, Func<JoltPhysicsWorld, CapsuleSweepResult> query, double entry)
    {
        using var barrier = new Barrier(2);
        using var slot = new ThreadLocal<int>();
        var loans = new object?[2];
        var results = new CapsuleSweepResult[2];
        world.ObserveSweepScratchForTests = (loan, entering) =>
        {
            if (!entering) return;
            loans[slot.Value] = loan;
            BoundedThread.Arrive(barrier);
        };
        try
        {
            BoundedThread a = Reader(0), b = Reader(1);
            BoundedThread.JoinAll(null, a, b);
        }
        finally
        {
            world.ObserveSweepScratchForTests = null;
        }
        HitContains(results[0], entry, entry);
        SameBits(results[0], results[1]);
        Assert.NotNull(loans[0]);
        Assert.NotNull(loans[1]);
        Assert.NotSame(loans[0], loans[1]);

        BoundedThread Reader(int index) => BoundedThread.Start(() =>
        {
            slot.Value = index;
            using var lease = world.AcquireQueryReadLease();
            results[index] = query(world);
            lease.AssertCurrent();
        });
    }

    static CapsuleSweepResult Query(object receiver) => ((IPhysicsCapsuleSweep)receiver).SweepCapsuleCertified(Capsule, Pose.At(Start), Delta);

    internal static Pose InstalledPose(khaoz_pose pose) => new(
        new(pose.position.x, pose.position.y, pose.position.z),
        new(pose.orientation.x, pose.orientation.y, pose.orientation.z, pose.orientation.w));

    internal static RepresentedBasis IndependentBasis(Quaternion orientation)
    {
        var basis = InstalledPoseOracle.JoltRepresented(orientation);
        return new(basis.X.AsSingle(), basis.Y.AsSingle(), basis.Z.AsSingle());
    }
}

internal sealed class JoltSweepPlacementFault
{
    internal ulong? LogicalId { get; set; }
    internal uint Leaf { get; set; }
    internal (ulong LogicalId, ulong Shape, ulong Generation)? StalePlacement { get; set; }
    internal bool Observed { get; private set; }

    internal unsafe JoltPhysicsWorld CreateWorld() =>
        JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero }, Intercept);

    internal void RequireRefusal(JoltPhysicsWorld world, ulong target, uint leaf, Func<CapsuleSweepResult> query)
    {
        Observed = false;
        LogicalId = target;
        Leaf = leaf;
        try
        {
            world.InvalidateProofCaptureForTests();
            CertifiedGeneralSweepFixture.Refused(query());
            Assert.True(Observed);
        }
        finally
        {
            LogicalId = null;
            StalePlacement = null;
            world.InvalidateProofCaptureForTests();
        }
    }

    private unsafe int Intercept(bool shape, uint kind, void* payload, int status, ref khaoz_counts counts)
    {
        if (LogicalId is not { } id || shape || kind != (uint)khaoz_leaf_record_kind.KHAOZ_RECORD_LIVE_LEAF_EVIDENCE ||
            payload == null || status != 0) return status;
        var rows = new Span<khaoz_leaf_evidence>(payload, checked((int)counts.written));
        foreach (ref var evidence in rows)
        {
            ref var row = ref evidence.bounds;
            if (row.logical_id != id || row.leaf_id != Leaf) continue;
            if (StalePlacement is { } stale)
            {
                row.logical_id = stale.LogicalId;
                row.shape = stale.Shape;
                row.generation = stale.Generation;
            }
            else
            {
                row.minimum.x = row.maximum.x;
            }
            Observed = true;
        }
        return status;
    }
}
