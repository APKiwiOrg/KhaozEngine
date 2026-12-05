using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics.Geometry;
using FloatUlp = KhaozEngine.Physics.FloatSteps.FloatUlp;

namespace KhaozEngine.Physics.Jolt;

internal sealed class JoltStaticEvidence
{
    private readonly record struct Feature(PhysicsEvidenceFace Face, PhysicsEvidencePoint[] Points);

    private readonly List<Feature> _pending = [];
    private readonly ExactLengthArrays<PhysicsEvidencePoint> _points = new();
    private readonly CapsuleFeatureCaptureScratch _geometry = new();

    internal void Clear()
    {
        _pending.Clear();
        _points.Reset();
    }

    internal PhysicsEvidenceStatus Capture(ReadOnlySpan<AdmittedColliderLeaf> leaves, ReadOnlySpan<int> candidates,
        in PhysicsAabb bounds, int limit, PhysicsEvidenceVisitor visitor)
    {
        int work = 0;
        foreach (int candidate in candidates)
        {
            ref readonly var leaf = ref leaves[candidate];
            var status = Collect(leaf, bounds, limit, ref work);
            if (status != PhysicsEvidenceStatus.Complete) return status;
        }
        foreach (var feature in _pending)
            if (!visitor(feature.Face, feature.Points)) return PhysicsEvidenceStatus.CapacityExceeded;
        return PhysicsEvidenceStatus.Complete;
    }

    private PhysicsEvidenceStatus Collect(in AdmittedColliderLeaf leaf, in PhysicsAabb bounds, int limit, ref int work)
    {
        if (!Touches(bounds, Point(leaf.Bounds.Lower), Point(leaf.Bounds.Upper), leaf.AuthoredDriftMetres))
            return PhysicsEvidenceStatus.Complete;
        if (!PhysicsLeafGeometry.TryMap(leaf, out var map)) return PhysicsEvidenceStatus.Unsupported;
        var owner = new StaticHandle(leaf.LogicalBodyId);
        if (PhysicsLeafGeometry.TryCurved(leaf.Represented, out var curved, out float radius, out float half))
        {
            if (_pending.Count == limit) return PhysicsEvidenceStatus.CapacityExceeded;
            var kind = curved switch
            {
                SupportCurvedShape.Sphere => PhysicsEvidenceKind.Sphere,
                SupportCurvedShape.Capsule => PhysicsEvidenceKind.Capsule,
                _ => PhysicsEvidenceKind.Cylinder,
            };
            _pending.Add(new(new(owner, leaf.LeafId, 0, kind, leaf.Pose, radius, half)
                { AuthoredDriftMetres = leaf.AuthoredDriftMetres }, []));
            return PhysicsEvidenceStatus.Complete;
        }

        if (leaf.Represented is SnapshotMeshShape mesh)
        {
            Span<PhysicsEvidencePoint> points = stackalloc PhysicsEvidencePoint[3];
            for (int face = 0; face < mesh.Indices.Length / 3; face++)
            {
                if (++work > PhysicsCandidateIndex.MaximumWork) return PhysicsEvidenceStatus.Unresolved;
                for (int i = 0; i < 3; i++)
                    if (!PhysicsEvidenceGeometry.TryPoint(map, mesh.Vertices[mesh.Indices[face * 3 + i]], out points[i]))
                        return PhysicsEvidenceStatus.Unresolved;
                if (!Touches(bounds, points, leaf.AuthoredDriftMetres)) continue;
                if (_pending.Count == limit) return PhysicsEvidenceStatus.CapacityExceeded;
                int id = leaf.AuthoredFeatureIds.IsEmpty ? face : leaf.AuthoredFeatureIds[face];
                _pending.Add(new(new(owner, leaf.LeafId, id, PhysicsEvidenceKind.Triangle, default, 0, 0)
                    { AuthoredDriftMetres = leaf.AuthoredDriftMetres }, _points.Copy(points)));
            }
            return PhysicsEvidenceStatus.Complete;
        }

        _geometry.Reset();
        var captured = PhysicsLeafGeometry.Polyhedron(leaf, map, _geometry, out var solid);
        if (captured != CapsuleFeatureStatus.Complete) return captured switch
        {
            CapsuleFeatureStatus.Unsupported => PhysicsEvidenceStatus.Unsupported,
            CapsuleFeatureStatus.CapacityExceeded => PhysicsEvidenceStatus.CapacityExceeded,
            _ => PhysicsEvidenceStatus.Unresolved,
        };
        for (int face = 0; face < solid!.Faces.Length; face++)
        {
            if (++work > PhysicsCandidateIndex.MaximumWork) return PhysicsEvidenceStatus.Unresolved;
            if (_pending.Count == limit) return PhysicsEvidenceStatus.CapacityExceeded;
            int[] loop = solid.Faces[face];
            var points = _points.Rent(loop.Length);
            for (int i = 0; i < loop.Length; i++)
                if (!PhysicsEvidenceGeometry.TryPoint(map, solid.LocalVertices[loop[i]], out points[i]))
                    return PhysicsEvidenceStatus.Unresolved;
            int id = leaf.AuthoredFeatureIds.IsEmpty ? face : leaf.AuthoredFeatureIds[face];
            _pending.Add(new(new(owner, leaf.LeafId, SupportPolygons.ElementId(leaf.LeafId, id),
                PhysicsEvidenceKind.SolidPolygon, default, 0, 0) { AuthoredDriftMetres = leaf.AuthoredDriftMetres }, points));
        }
        return PhysicsEvidenceStatus.Complete;
    }

    private static PhysicsEvidencePoint Point(Vector3 point) => new(point.X, point.Y, point.Z);

    private static bool Touches(in PhysicsAabb bounds, ReadOnlySpan<PhysicsEvidencePoint> points, float drift)
    {
        var minimum = points[0];
        var maximum = points[0];
        foreach (var point in points[1..])
        {
            minimum = new(Math.Min(minimum.X, point.X), Math.Min(minimum.Y, point.Y), Math.Min(minimum.Z, point.Z));
            maximum = new(Math.Max(maximum.X, point.X), Math.Max(maximum.Y, point.Y), Math.Max(maximum.Z, point.Z));
        }
        return Touches(bounds, minimum, maximum, drift);
    }

    private static bool Touches(in PhysicsAabb bounds, PhysicsEvidencePoint minimum, PhysicsEvidencePoint maximum, float drift)
    {
        var x = Nearest(minimum.X, maximum.X, bounds.Lower.X, bounds.Upper.X);
        var y = Nearest(minimum.Y, maximum.Y, bounds.Lower.Y, bounds.Upper.Y);
        var z = Nearest(minimum.Z, maximum.Z, bounds.Lower.Z, bounds.Upper.Z);
        if (x == default && y == default && z == default) return true;
        return drift > 0 && BoundedGeometryArithmetic.CompareSquaredDistances(
            [x.A, y.A, z.A], [x.B, y.B, z.B], [drift], [0d]) is not GeometrySign.Positive;
    }

    private static (double A, double B) Nearest(double minA, double maxA, double minB, double maxB) =>
        maxA < minB ? (maxA, minB) : maxB < minA ? (minA, maxB) : default;

    internal static PhysicsAabb Expand(in PhysicsAabb bounds, float drift) => new(
        new(RoundDown((double)bounds.Lower.X - drift), RoundDown((double)bounds.Lower.Y - drift),
            RoundDown((double)bounds.Lower.Z - drift)),
        new(RoundUp((double)bounds.Upper.X + drift), RoundUp((double)bounds.Upper.Y + drift),
            RoundUp((double)bounds.Upper.Z + drift)));

    private static float RoundDown(double value)
    {
        if (value <= -float.MaxValue) return -float.MaxValue;
        float rounded = (float)value;
        return rounded > value ? FloatUlp.Down(rounded) : rounded;
    }

    private static float RoundUp(double value)
    {
        if (value >= float.MaxValue) return float.MaxValue;
        float rounded = (float)value;
        return rounded < value ? FloatUlp.Up(rounded) : rounded;
    }
}
