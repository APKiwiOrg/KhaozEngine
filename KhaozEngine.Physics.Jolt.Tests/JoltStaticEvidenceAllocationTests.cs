using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

[Collection("AllocSensitive")]
[Trait("Issue", "2086")]
public sealed class JoltStaticEvidenceAllocationTests
{
    [Theory, Trait("Category", "Native")]
    [InlineData("empty", 0)]
    [InlineData("mesh", 2)]
    [InlineData("box", 6)]
    public void WarmCaptureStagesTheCompleteVisitorPayload(string scene, int expected)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        if (scene == "mesh")
            world.AddStatic(new TriangleMeshShape([Vector3.Zero, Vector3.UnitX, Vector3.UnitZ, Vector3.UnitX + Vector3.UnitZ],
                [0, 1, 2, 1, 3, 2]), Pose.Identity);
        if (scene == "box")
            world.AddStatic(new BoxShape(Vector3.One), Pose.Identity);
        using var view = (IPhysicsWorldQueryView)world.CreateQueryViewExcludingStatics([]);
        using var lease = ((IPhysicsQueryLeaseSource)view).AcquireQueryReadLease();
        var evidence = (IPhysicsStaticEvidence)view;
        var lower = new Vector3(-2);
        var upper = new Vector3(2);
        int visited = 0, vertices = 0;
        PhysicsEvidenceVisitor visitor = Visit;
        PhysicsEvidenceStatus status = default;
        Read();
        Assert.Equal(PhysicsEvidenceStatus.Complete, status);
        Assert.Equal(expected, visited);
        int prime = vertices;
        visited = vertices = 0;
        if (expected > 1)
        {
            Assert.Equal(PhysicsEvidenceStatus.CapacityExceeded, evidence.CaptureStaticEvidence(lease, lower, upper, 1, visitor));
            Assert.Equal(0, visited);
        }

        AllocationMeasurement.NoPerCallAllocation($"Static evidence {scene}", Read);

        Assert.Equal(PhysicsEvidenceStatus.Complete, status);
        Assert.Equal(expected, visited);
        Assert.Equal(prime, vertices);

        void Read() => status = evidence.CaptureStaticEvidence(lease, lower, upper, 16, visitor);

        bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> points)
        {
            visited++;
            vertices += points.Length;
            return true;
        }
    }

    [Theory, Trait("Category", "Native")]
    [InlineData(false)]
    [InlineData(true)]
    public void SmallerCaptureMatchesColdPayloadAfterAThrow(bool reentrant)
    {
        using var warm = World();
        using var coldLarge = World();
        using var coldSmall = World();
        using var lease = warm.AcquireQueryReadLease();
        using var largeRead = coldLarge.AcquireQueryReadLease();
        using var smallRead = coldSmall.AcquireQueryReadLease();
        Vector3 largeLower = new(-4, -2, -2), largeUpper = new(4, 2, 2);
        Vector3 smallLower = new(2, -2, -2), smallUpper = new(4, 2, 2);
        List<(PhysicsEvidenceFace Face, PhysicsEvidencePoint[] Points)>? nested = null;

        var large = Capture(warm, lease, largeLower, largeUpper, reentrant ? ReadNested : null);
        var coldLargePayload = Capture(coldLarge, largeRead, largeLower, largeUpper);
        var coldSmallPayload = Capture(coldSmall, smallRead, smallLower, smallUpper);
        Assert.Equal(12, large.Count);
        Compare(coldLargePayload, large);
        if (reentrant)
        {
            Assert.NotNull(nested);
            Compare(coldSmallPayload, nested);
        }

        Assert.Throws<VisitorAborted>(() => warm.CaptureStaticEvidence(lease, largeLower, largeUpper, 16,
            static (in PhysicsEvidenceFace _, ReadOnlySpan<PhysicsEvidencePoint> _) => throw new VisitorAborted()));
        var small = Capture(warm, lease, smallLower, smallUpper);
        Assert.Equal(6, small.Count);
        Assert.All(small, row => Assert.Equal(1, row.Face.Leaf));
        Compare(coldSmallPayload, small);

        void ReadNested() => nested = Capture(warm, lease, smallLower, smallUpper);

        static JoltPhysicsWorld World()
        {
            var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
            world.AddStatic(new CompoundShape([
                new(new BoxShape(new(.5f)), Pose.At(new(-3, 0, 0))),
                new(new BoxShape(new(.5f, .75f, .25f)), Pose.At(new(3, 0, 0))),
            ]), Pose.Identity);
            return world;
        }

        static List<(PhysicsEvidenceFace Face, PhysicsEvidencePoint[] Points)> Capture(JoltPhysicsWorld world,
            IPhysicsQueryLease lease, Vector3 minimum, Vector3 maximum, Action? onFirst = null)
        {
            var rows = new List<(PhysicsEvidenceFace, PhysicsEvidencePoint[])>();
            Assert.Equal(PhysicsEvidenceStatus.Complete,
                world.CaptureStaticEvidence(lease, minimum, maximum, 32, Visit));
            return rows;

            bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> points)
            {
                if (rows.Count == 0) onFirst?.Invoke();
                rows.Add((face, points.ToArray()));
                return true;
            }
        }

        static void Compare(List<(PhysicsEvidenceFace Face, PhysicsEvidencePoint[] Points)> expected,
            List<(PhysicsEvidenceFace Face, PhysicsEvidencePoint[] Points)> actual)
        {
            Assert.Equal(expected.Count, actual.Count);
            for (int i = 0; i < expected.Count; i++)
            {
                Assert.Equal(expected[i].Face, actual[i].Face);
                Assert.Equal(expected[i].Points, actual[i].Points);
            }
        }
    }

    private sealed class VisitorAborted : Exception;
}
