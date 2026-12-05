using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Physics;

public sealed class ContactTerrainAperturePrecisionTests
{
    const float Edge = 1024f;
    const float Gap = 1f / 8192;

    [Theory]
    [Trait("Category", "PhysicsParity")]
    [MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    public void NarrowApertureKeepsTheTouchAndExcludesTheGapBeyondTheAudit(bool candidate)
    {
        using var world = PhysicsBackendWorlds.Create(candidate, Vector3.Zero);
        Vector3[] vertices =
        [
            new(0, 0, -1), new(Gap / 2, 0, -0.25f), new(Gap, 0, 1),
            new(Gap, 0, -1), new(Gap, 1, 0), new(Gap, 0, 1),
        ];
        world.AddStatic(new TriangleMeshShape(vertices, [0, 1, 2, 3, 4, 5]), Pose.At(new(Edge, 0, 0)));
        using var lease = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
        var capture = (IPhysicsStaticEvidence)world;
        var broad = Read(Edge + 4 * Gap);
        Assert.Equal(new[] { 0, 1 }, broad.Keys);
        var outside = broad[1];
        if (candidate) Assert.True(outside.Drift > 0);
        Assert.True(outside.MinX - Edge > outside.Drift);
        Assert.Equal(0, Assert.Single(Read(Edge)).Key);

        SortedDictionary<int, (double MinX, float Drift)> Read(float maxX)
        {
            var result = new SortedDictionary<int, (double MinX, float Drift)>();
            Assert.Equal(PhysicsEvidenceStatus.Complete, capture.CaptureStaticEvidence(lease,
                new(Edge - 1, -2, -2), new(maxX, 2, 2), 4, Visit));
            return result;

            bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> points)
            {
                Assert.Equal(PhysicsEvidenceKind.Triangle, face.Kind);
                double minX = double.PositiveInfinity;
                foreach (var point in points) minX = Math.Min(minX, point.X);
                result.Add(face.Feature, (minX, face.AuthoredDriftMetres));
                return true;
            }
        }
    }
}
