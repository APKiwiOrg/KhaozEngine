using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics.Geometry;
using FloatUlp = KhaozEngine.Physics.FloatSteps.FloatUlp;

namespace KhaozEngine.Physics.Jolt;

internal sealed class JoltStaticEvidence
{
    internal const int MaximumWork = 262_144;
    private const int MaximumIndexedTriangles = 1_048_576;

    private readonly record struct Feature(PhysicsEvidenceFace Face, PhysicsEvidencePoint[] Points);

    private readonly List<Feature> _pending = [];
    private readonly ExactLengthArrays<PhysicsEvidencePoint> _points = new();
    private readonly CapsuleFeatureCaptureScratch _geometry = new();
    private int[] _leafCandidates = [];
    private int[] _triangleCandidates = [];

    internal void Clear()
    {
        _pending.Clear();
        _points.Reset();
    }

    internal PhysicsEvidenceStatus Capture(scoped in PhysicsProofInput input,
        in PhysicsAabb bounds, float maximumAuthoredDrift, int limit, PhysicsEvidenceVisitor visitor)
    {
        if (!float.IsFinite(maximumAuthoredDrift)) return PhysicsEvidenceStatus.Unresolved;
        int remaining = MaximumWork, indexRemaining = MaximumIndexedTriangles;
        Span<int> candidates = Buffer(ref _leafCandidates, Math.Min(input.Leaves.Length, remaining));
        var broadBounds = Expand(bounds, MathF.Max(PhysicsCandidateIndex.MaximumError, maximumAuthoredDrift));
        var status = input.CollectStaticEvidence(broadBounds, candidates, ref remaining, out int count);
        if (status != PhysicsEvidenceStatus.Complete) return status;
        foreach (int candidate in candidates[..count])
        {
            ref readonly var leaf = ref input.Leaves[candidate];
            status = Collect(leaf, bounds, limit, ref remaining, ref indexRemaining);
            if (status != PhysicsEvidenceStatus.Complete) return status;
        }
        foreach (var feature in _pending)
            if (!visitor(feature.Face, feature.Points)) return PhysicsEvidenceStatus.CapacityExceeded;
        return PhysicsEvidenceStatus.Complete;
    }

    private PhysicsEvidenceStatus Collect(in AdmittedColliderLeaf leaf, in PhysicsAabb bounds, int limit,
        ref int remaining, ref int indexRemaining)
    {
        if (!Touches(bounds, Point(leaf.Bounds.Lower), Point(leaf.Bounds.Upper), leaf.AuthoredDriftMetres))
            return PhysicsEvidenceStatus.Complete;
        if (!PhysicsLeafGeometry.TryMap(leaf, out var map)) return PhysicsEvidenceStatus.Unsupported;
        var owner = new StaticHandle(leaf.LogicalBodyId);
        if (PhysicsLeafGeometry.TryCurved(leaf.Represented, out var curved, out float radius, out float half))
        {
            if (!Spend(ref remaining, 1)) return PhysicsEvidenceStatus.Unresolved;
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
            return CollectMesh(leaf, mesh, map, bounds, limit, ref remaining, ref indexRemaining);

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
            int[] loop = solid.Faces[face];
            if (!Spend(ref remaining, 1 + loop.Length)) return PhysicsEvidenceStatus.Unresolved;
            if (_pending.Count == limit) return PhysicsEvidenceStatus.CapacityExceeded;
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

    private PhysicsEvidenceStatus CollectMesh(in AdmittedColliderLeaf leaf, SnapshotMeshShape mesh,
        in InstalledPoseOperator map, in PhysicsAabb bounds, int limit, ref int remaining, ref int indexRemaining)
    {
        int triangles = mesh.Indices.Length / 3;
        Span<int> candidates = Buffer(ref _triangleCandidates, Math.Min(triangles, remaining));
        int count;
        if (triangles == 1)
        {
            if (candidates.IsEmpty) return PhysicsEvidenceStatus.Unresolved;
            candidates[0] = 0;
            count = 1;
        }
        else
        {
            // Charge the same index size on cold and warm captures so cache residency never changes admission.
            if (!Spend(ref indexRemaining, triangles)) return PhysicsEvidenceStatus.Unresolved;
            var aperture = Expand(bounds, leaf.AuthoredDriftMetres);
            var placement = map;
            if (leaf.Basis is null && leaf.ExactMap is null &&
                RepresentedMeshBoundsIndex.TryTranslateBoundsToLocal(aperture.Lower, aperture.Upper,
                    leaf.Pose.Position, out var local))
            {
                aperture = local;
                placement = default;
            }
            if (!RepresentedMeshBoundsIndex.For(mesh).TryCollectEvidence(aperture, placement, candidates,
                ref remaining, out count)) return PhysicsEvidenceStatus.Unresolved;
        }

        Span<PhysicsEvidencePoint> points = stackalloc PhysicsEvidencePoint[3];
        var owner = new StaticHandle(leaf.LogicalBodyId);
        foreach (int face in candidates[..count])
        {
            if (!Spend(ref remaining, 1)) return PhysicsEvidenceStatus.Unresolved;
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

    private static Span<int> Buffer(ref int[] buffer, int length)
    {
        if (buffer.Length < length)
            Array.Resize(ref buffer, Math.Max(length, Math.Min(MaximumWork, buffer.Length * 2)));
        return buffer.AsSpan(0, length);
    }

    private static bool Spend(ref int remaining, int cost)
    {
        if (cost > remaining) return false;
        remaining -= cost;
        return true;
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

    private static PhysicsAabb Expand(in PhysicsAabb bounds, float drift) => new(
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
