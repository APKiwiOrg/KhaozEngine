using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public class StaticEvidenceEquivalenceTests
{
    [Fact]
    public void CallbackLocalPrimitiveVerticesCannotAlterTheNextCapture()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        world.AddStatic(new BoxShape(Vector3.One), Pose.Identity);
        using var lease = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
        var evidence = Assert.IsAssignableFrom<IPhysicsStaticEvidence>(world);
        var expected = Capture(evidence, lease);
        Assert.NotEmpty(expected);
        Assert.Equal(PhysicsEvidenceStatus.Complete, evidence.CaptureStaticEvidence(lease, new(-2), new(2), 32, Change));
        Assert.Equal(expected, Capture(evidence, lease));
        static bool Change(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> points)
        {
            if (!points.IsEmpty) MemoryMarshal.GetReference(points) = new(123, 456, 789);
            return true;
        }
    }

    [Fact]
    [Trait("Category", "PhysicsParity")]
    public void NestedCaptureCannotOverwriteTheOuterCandidateOrTriangleScratch()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        TriangleMeshShape shape = EndpointMesh();
        StaticHandle owner = world.AddStatic(shape, Pose.Identity);
        using var lease = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
        var evidence = Assert.IsAssignableFrom<IPhysicsStaticEvidence>(world);
        int faces = 0;
        var actual = evidence.CaptureStaticEvidence(lease, new(-1), new(100), 100, Visit);
        Assert.Equal(PhysicsEvidenceStatus.Complete, actual);
        Assert.Equal(32, faces);
        bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> points)
        {
            Assert.Equal(faces++, face.Feature);
            int nestedFaces = 0;
            var nested = evidence.CaptureStaticEvidence(lease, new(-1), new(100), 100, VerifyNested);
            Assert.Equal(PhysicsEvidenceStatus.Complete, nested);
            Assert.Equal(shape.Indices.Length / 3, nestedFaces);
            AssertTriangle(face, points);
            return true;

            bool VerifyNested(in PhysicsEvidenceFace child, ReadOnlySpan<PhysicsEvidencePoint> vertices)
            {
                Assert.Equal(nestedFaces++, child.Feature);
                AssertTriangle(child, vertices);
                return true;
            }
        }

        void AssertTriangle(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> points)
        {
            Assert.Equal(owner, face.Static);
            Assert.Equal(PhysicsEvidenceKind.Triangle, face.Kind);
            Assert.Equal(3, points.Length);
            int index = face.Feature * 3;
            var a = Point(index);
            var b = Point(index + 1);
            var c = Point(index + 2);
            var actual = (points[0], points[1], points[2]);
            Assert.True(actual == (a, b, c) || actual == (b, c, a) || actual == (c, a, b));
        }

        PhysicsEvidencePoint Point(int index)
        {
            var vertex = shape.Vertices[shape.Indices[index]];
            return new(vertex.X, vertex.Y, vertex.Z);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(64)]
    public void SelectedCaptureStopsAtTheExactAuthoredPrefixAfterRebase(int shift)
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        Vector3[] vertices = [new(1, 1, 1), new(2, 1, 1), new(1, 1, 2)];
        var mesh = new TriangleMeshShape(vertices, [0, 1, 2]);
        StaticHandle hidden = world.AddStatic(mesh, Pose.Identity);
        Vector3 firstOffset = new(4, 0, 0), secondOffset = new(8, 0, 0);
        StaticHandle first = world.AddStatic(mesh, Pose.At(firstOffset));
        StaticHandle second = world.AddStatic(mesh, Pose.At(secondOffset));
        using var view = world.CreateQueryViewExcludingStatics([hidden]);
        var origin = new Vector3(shift, shift, -shift);
        if (shift != 0) world.Rebase(origin);
        using var lease = ((IPhysicsQueryLeaseSource)view).AcquireQueryReadLease();
        var evidence = Assert.IsAssignableFrom<IPhysicsStaticEvidence>(view);
        var expected = new[] { (first, firstOffset), (second, secondOffset) };
        int visited = 0;
        bool stop = true;

        Assert.Equal(origin, lease.Origin);
        Assert.Equal(PhysicsEvidenceStatus.CapacityExceeded,
            evidence.CaptureStaticEvidence(lease, -origin, new Vector3(12) - origin, 8, Visit));
        Assert.Equal(1, visited);

        visited = 0;
        stop = false;
        Assert.Equal(PhysicsEvidenceStatus.Complete,
            evidence.CaptureStaticEvidence(lease, -origin, new Vector3(12) - origin, 8, Visit));
        Assert.Equal(expected.Length, visited);

        bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> points)
        {
            Assert.InRange(visited, 0, expected.Length - 1);
            var (owner, offset) = expected[visited++];
            Assert.Equal(new PhysicsEvidenceFace(owner, 0, 0, PhysicsEvidenceKind.Triangle, default, 0, 0), face);
            var a = Point(vertices[0] + offset - origin);
            var b = Point(vertices[1] + offset - origin);
            var c = Point(vertices[2] + offset - origin);
            Assert.Equal(3, points.Length);
            var actual = (points[0], points[1], points[2]);
            Assert.True(actual == (a, b, c) || actual == (b, c, a) || actual == (c, a, b));
            return !stop;
        }

        static PhysicsEvidencePoint Point(Vector3 v) => new(v.X, v.Y, v.Z);
    }

    // Box corners are compression-grid endpoints, so every authored coordinate is exact on Jolt. Distinct corner
    // triples keep all 32 faces, because Jolt omits exact duplicates.
    static TriangleMeshShape EndpointMesh()
    {
        var corners = new Vector3[8];
        for (int corner = 0; corner < corners.Length; corner++)
            corners[corner] = new((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? 0 : 1, (corner & 4) == 0 ? -1 : 1);
        var vertices = new Vector3[32 * 3];
        var indices = new int[vertices.Length];
        int i = 0;
        for (int a = 0; a < corners.Length && i < vertices.Length; a++)
            for (int b = a + 1; b < corners.Length && i < vertices.Length; b++)
                for (int c = b + 1; c < corners.Length && i < vertices.Length; c++, i += 3)
                {
                    (vertices[i], vertices[i + 1], vertices[i + 2]) = (corners[a], corners[b], corners[c]);
                    (indices[i], indices[i + 1], indices[i + 2]) = (i, i + 1, i + 2);
                }
        return new(vertices, indices);
    }

    static long[] Capture(IPhysicsStaticEvidence evidence, IPhysicsQueryLease lease)
    {
        var bits = new List<long>();
        Assert.Equal(PhysicsEvidenceStatus.Complete, evidence.CaptureStaticEvidence(lease, new(-2), new(2), 32, Visit));
        return bits.ToArray();

        bool Visit(in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> points)
        {
            AppendFace(bits, face, points);
            return true;
        }
    }

    static void AppendFace(List<long> bits, in PhysicsEvidenceFace face, ReadOnlySpan<PhysicsEvidencePoint> points)
    {
        bits.AddRange([face.Static.Value, face.Leaf, face.Feature, (long)face.Kind, points.Length]);
        Add(face.Pose.Position.X); Add(face.Pose.Position.Y); Add(face.Pose.Position.Z);
        Add(face.Pose.Orientation.X); Add(face.Pose.Orientation.Y); Add(face.Pose.Orientation.Z); Add(face.Pose.Orientation.W);
        Add(face.Radius); Add(face.HalfLength);
        foreach (var point in points)
        {
            bits.Add(BitConverter.DoubleToInt64Bits(point.X));
            bits.Add(BitConverter.DoubleToInt64Bits(point.Y));
            bits.Add(BitConverter.DoubleToInt64Bits(point.Z));
        }
        void Add(float value) => bits.Add(BitConverter.SingleToInt32Bits(value));
    }
}
