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

    [Theory]
    [Trait("Category", "PhysicsParity")]
    [MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    public void NarrowApertureRejectsAnImpossibleCornerTouch(bool candidate)
    {
        using var world = PhysicsBackendWorlds.Create(candidate, Vector3.Zero);
        Vector3[] vertices =
        [
            new(-1, 0, -1), new(-0.75f, 1, -1), new(-1, 0, -0.75f),
            new(0, 0, 0), new(0.125f, 0.5f, 0), new(0, 1, 0.125f),
        ];
        world.AddStatic(new TriangleMeshShape(vertices, [0, 1, 2, 3, 4, 5]), Pose.Identity);
        using var lease = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
        var capture = (IPhysicsStaticEvidence)world;
        PhysicsEvidencePoint corner = default;
        float drift = 0;
        var features = new List<int>();
        Assert.Equal(PhysicsEvidenceStatus.Complete,
            capture.CaptureStaticEvidence(lease, new(-2), new(2), 4, Visit));
        Assert.Equal(new[] { 0, 1 }, features);
        if (candidate) Assert.True(drift > 0);
        double inset = candidate ? 0.75 * drift : Gap;
        var upper = new Vector3((float)(corner.X - inset), 2, (float)(corner.Z - inset));
        double xGap = corner.X - upper.X;
        double zGap = corner.Z - upper.Z;
        if (candidate)
        {
            Assert.InRange(xGap, double.Epsilon, drift);
            Assert.InRange(zGap, double.Epsilon, drift);
        }
        Assert.True(xGap * xGap + zGap * zGap > (double)drift * drift);
        features.Clear();
        Assert.Equal(PhysicsEvidenceStatus.Complete,
            capture.CaptureStaticEvidence(lease, new(-2), upper, 4, Visit));
        Assert.Equal(0, Assert.Single(features));

        bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> points)
        {
            features.Add(face.Feature);
            if (face.Feature != 1) return true;
            double x = double.PositiveInfinity, z = double.PositiveInfinity;
            foreach (var point in points)
            {
                x = Math.Min(point.X, x);
                z = Math.Min(point.Z, z);
            }
            corner = new(x, 0, z);
            drift = face.AuthoredDriftMetres;
            return true;
        }
    }
}
