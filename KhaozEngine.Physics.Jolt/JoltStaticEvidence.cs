using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

internal static class JoltStaticEvidence
{
    private readonly record struct Feature(PhysicsEvidenceFace Face, PhysicsEvidencePoint[] Points);

    internal static PhysicsEvidenceStatus Capture(PhysicsEvidenceSnapshot snapshot, ReadOnlySpan<int> candidates,
        in PhysicsAabb bounds, int limit, PhysicsEvidenceVisitor visitor)
    {
        var pending = new List<Feature>();
        int work = 0;
        foreach (int candidate in candidates)
        {
            ref readonly var leaf = ref snapshot.Leaves[candidate];
            var status = Collect(leaf, bounds, limit, pending, ref work);
            if (status != PhysicsEvidenceStatus.Complete) return status;
        }
        foreach (var feature in pending)
            if (!visitor(feature.Face, feature.Points)) return PhysicsEvidenceStatus.CapacityExceeded;
        return PhysicsEvidenceStatus.Complete;
    }

    private static PhysicsEvidenceStatus Collect(in AdmittedColliderLeaf leaf, in PhysicsAabb bounds, int limit,
        List<Feature> pending, ref int work)
    {
        if (!PhysicsLeafGeometry.TryMap(leaf, out var map)) return PhysicsEvidenceStatus.Unsupported;
        var owner = new StaticHandle(leaf.LogicalBodyId);
        if (PhysicsLeafGeometry.TryCurved(leaf.Represented, out var curved, out float radius, out float half))
        {
            if (pending.Count == limit) return PhysicsEvidenceStatus.CapacityExceeded;
            var kind = curved switch
            {
                SupportCurvedShape.Sphere => PhysicsEvidenceKind.Sphere,
                SupportCurvedShape.Capsule => PhysicsEvidenceKind.Capsule,
                _ => PhysicsEvidenceKind.Cylinder,
            };
            pending.Add(new(new(owner, leaf.LeafId, 0, kind, leaf.Pose, radius, half), []));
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
                if (!PhysicsEvidenceGeometry.Touches(points, bounds.Lower, bounds.Upper)) continue;
                if (pending.Count == limit) return PhysicsEvidenceStatus.CapacityExceeded;
                int id = leaf.AuthoredFeatureIds.IsEmpty ? face : leaf.AuthoredFeatureIds[face];
                pending.Add(new(new(owner, leaf.LeafId, id, PhysicsEvidenceKind.Triangle, default, 0, 0), points.ToArray()));
            }
            return PhysicsEvidenceStatus.Complete;
        }

        var captured = PhysicsLeafGeometry.Polyhedron(leaf, map, null, out var solid);
        if (captured != CapsuleFeatureStatus.Complete) return captured switch
        {
            CapsuleFeatureStatus.Unsupported => PhysicsEvidenceStatus.Unsupported,
            CapsuleFeatureStatus.CapacityExceeded => PhysicsEvidenceStatus.CapacityExceeded,
            _ => PhysicsEvidenceStatus.Unresolved,
        };
        for (int face = 0; face < solid!.Faces.Length; face++)
        {
            if (++work > PhysicsCandidateIndex.MaximumWork) return PhysicsEvidenceStatus.Unresolved;
            if (pending.Count == limit) return PhysicsEvidenceStatus.CapacityExceeded;
            int[] loop = solid.Faces[face];
            var points = new PhysicsEvidencePoint[loop.Length];
            for (int i = 0; i < loop.Length; i++)
                if (!PhysicsEvidenceGeometry.TryPoint(map, solid.LocalVertices[loop[i]], out points[i]))
                    return PhysicsEvidenceStatus.Unresolved;
            int id = leaf.AuthoredFeatureIds.IsEmpty ? face : leaf.AuthoredFeatureIds[face];
            pending.Add(new(new(owner, leaf.LeafId, leaf.LeafId * SupportPolygons.FaceStride + id,
                PhysicsEvidenceKind.SolidPolygon, default, 0, 0), points));
        }
        return PhysicsEvidenceStatus.Complete;
    }
}
