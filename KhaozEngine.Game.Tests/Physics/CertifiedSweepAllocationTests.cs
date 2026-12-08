using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Physics;

[Collection("AllocSensitive")]
public sealed class CertifiedSweepAllocationTests
{
    public static IEnumerable<object[]> GeneralLeaves() =>
        from string kind in new[] { "rotated-box", "hull", "mesh", "compound", "sphere", "capsule", "cylinder" }
        from bool view in new[] { false, true }
        select new object[] { kind, view };

    [Theory, MemberData(nameof(GeneralLeaves)), Trait("Category", "NativePhysics"), Trait("Issue", "2086")]
    public void WarmCertifiedGeneralSweepDoesNotAllocate(string kind, bool view)
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        Quaternion rotation = CertifiedCurvedSweepTests.Turn(1);
        var box = new BoxShape(new(0.25f));
        var shape = kind switch
        {
            "rotated-box" => (PhysicsShape)box,
            "hull" => new ConvexHullShape(Enumerable.Range(0, 8).Select(i => new Vector3(
                (i & 1) == 0 ? -0.25f : 0.25f, (i & 2) == 0 ? -0.25f : 0.25f, (i & 4) == 0 ? -0.25f : 0.25f)).ToArray()),
            "mesh" => CertifiedMeshSweepTests.Quad(),
            "compound" => new CompoundShape([new(box, new Pose(Vector3.Zero, rotation)), new(box, Pose.At(new(8, 0, 0)))]),
            _ => CertifiedCurvedSweepTests.Shape(kind, 0.25f),
        };
        Pose placement = kind switch
        {
            "rotated-box" => new(Vector3.Zero, rotation),
            "cylinder" => CertifiedCurvedSweepTests.Centred(kind, 1, Quaternion.Identity),
            _ => Pose.Identity,
        };
        world.AddStatic(shape, placement);
        using var selected = view ? world.CreateQueryViewExcludingStatics([]) : null;
        IPhysicsWorld receiver = selected ?? world;
        var sweep = Assert.IsAssignableFrom<IPhysicsCapsuleGeometryQueries>(receiver);
        var start = Pose.At(kind == "mesh" ? new(-0.5f, 2, -0.25f) : new(-2, 0, 0));
        var delta = kind == "mesh" ? new Vector3(0, -4, 0) : new Vector3(4, 0, 0);
        var dimensions = new CapsuleQueryDimensions(0.25f, 0);
        using var lease = ((IPhysicsQueryLeaseSource)receiver).AcquireQueryReadLease();
        var prime = Read();
        double entry = kind == "mesh" ? 1.75 : 1.5;
        CertifiedGeneralSweepFixture.HitContains(prime, entry, entry);

        CapsuleSweepResult warm = default;
        AllocationMeasurement.NoPerCallAllocation($"{kind}, view {view}", () => warm = Read());
        Assert.Equal(prime, warm);
        lease.AssertCurrent();

        CapsuleSweepResult Read() => sweep.SweepCapsuleCertified(dimensions, start, delta, QueryFilter.StaticsOnly);
    }

    internal static void AssertWarmSweepOverloads(IPhysicsWorld world, CapsuleShape shape, Pose pose, Vector3 displacement,
        CapsuleSweepResult expected, QueryFilter filter = default)
    {
        var shapeQueries = Assert.IsAssignableFrom<IPhysicsCapsuleSweep>(world);
        var valueQueries = Assert.IsAssignableFrom<IPhysicsCapsuleGeometryQueries>(world);
        using var read = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(world).AcquireQueryReadLease();
        var dimensions = new CapsuleQueryDimensions(shape.Radius, shape.Length);
        CertifiedGeneralSweepFixture.SameBits(expected, shapeQueries.SweepCapsuleCertified(shape, pose, displacement, filter));
        CertifiedGeneralSweepFixture.SameBits(expected, valueQueries.SweepCapsuleCertified(dimensions, pose, displacement, filter));

        CapsuleSweepResult byShape = default, byDimensions = default;
        AllocationMeasurement.NoPerCallAllocation(nameof(AssertWarmSweepOverloads), () =>
        {
            byShape = shapeQueries.SweepCapsuleCertified(shape, pose, displacement, filter);
            byDimensions = valueQueries.SweepCapsuleCertified(dimensions, pose, displacement, filter);
        });
        CertifiedGeneralSweepFixture.SameBits(expected, byShape);
        CertifiedGeneralSweepFixture.SameBits(expected, byDimensions);
        read.AssertCurrent();
    }
}
