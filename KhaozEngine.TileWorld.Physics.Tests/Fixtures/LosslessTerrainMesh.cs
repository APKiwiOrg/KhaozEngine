using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Physics.Fixtures;

internal static class LosslessTerrainMesh
{
    internal const float Step = 1f / (1 << 18);
    const float Span = ((1 << 21) - 1) * Step;

    internal static StaticHandle Install(IPhysicsWorld world, Vector3[] points)
    {
        Vector3 minimum = points.Aggregate(Vector3.Min);
        Vector3 maximum = points.Aggregate(Vector3.Max);
        var upper = minimum + new Vector3(Span);
        Assert.True(upper.Y - 1 > maximum.Y && upper.Z - 1 > maximum.Z);
        Assert.True(upper.X > maximum.X);
        foreach (Vector3 point in points)
        {
            Vector3 offset = (point - minimum) / Step;
            Assert.Equal(offset, new Vector3(MathF.Round(offset.X), MathF.Round(offset.Y), MathF.Round(offset.Z)));
        }

        // A distant face sets the 21-bit decoder span without entering the fixture's aperture.
        Vector3[] vertices = [.. points, upper, upper - Vector3.UnitX, upper - Vector3.UnitZ];
        int[] indices = Enumerable.Range(0, vertices.Length).ToArray();
        StaticHandle handle = world.AddStatic(new TriangleMeshShape(vertices, indices), Pose.Identity);
        using var lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(world).AcquireQueryReadLease();
        var seen = new HashSet<int>();
        var evidence = Assert.IsAssignableFrom<IPhysicsStaticEvidence>(world);
        int count = points.Length / 3;
        Assert.Equal(PhysicsEvidenceStatus.Complete,
            evidence.CaptureStaticEvidence(lease, minimum, maximum, count + 1, Visit));
        Assert.Equal(count, seen.Count);
        return handle;

        bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> installed)
        {
            if (face.Static != handle) return true;
            Assert.Equal(PhysicsEvidenceKind.Triangle, face.Kind);
            Assert.InRange(face.Feature, 0, count - 1);
            Assert.True(seen.Add(face.Feature));
            Assert.Equal(3, installed.Length);
            int offset = face.Feature * 3;
            var a = Point(points[offset]);
            var b = Point(points[offset + 1]);
            var c = Point(points[offset + 2]);
            var triangle = (installed[0], installed[1], installed[2]);
            Assert.True(triangle == (a, b, c) || triangle == (b, c, a) || triangle == (c, a, b),
                $"Triangle {face.Feature} expected {(a, b, c)}, got {triangle}.");
            return true;
        }

        static PhysicsEvidencePoint Point(Vector3 value) => new(value.X, value.Y, value.Z);
    }
}
