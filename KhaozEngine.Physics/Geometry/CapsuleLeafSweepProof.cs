using System;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal static class CapsuleLeafSweepProof
{
    internal static CapsuleSweepResult SweepLeaf(in InstalledSweepLeaf leaf, in CapsuleQueryDimensions capsule,
        Vector3 centre, Vector3 displacement, ref CapsuleSweepWork work, CapsuleSweepProofScratch scratch)
    {
        if (leaf.Geometry.IsRound) return CapsuleRoundSweep.Sweep(leaf, centre, capsule, displacement, ref work, scratch);
        if (leaf.Geometry.Curved == SupportCurvedShape.Cylinder)
            return CapsuleCylinderSweep.Sweep(leaf, centre, capsule, displacement, ref work, scratch);
        return CapsuleConvexSweep.Sweep(leaf, centre, capsule.Radius, capsule.Length * 0.5f, displacement,
            CapsuleGeneralSweepPolicy.MaximumErrorMetres, ref work, scratch);
    }

    internal static CapsuleSweepResult SweepStationaryMesh(in AdmittedColliderLeaf leaf, SnapshotMeshShape mesh,
        in CapsuleQueryDimensions capsule, Vector3 centre, QueryFilter filter, ref CapsuleSweepWork work,
        CapsuleSweepProofScratch scratch, out int evaluatedTriangles, bool excludeBackFaces = false)
    {
        evaluatedTriangles = 0;
        if (!PhysicsLeafGeometry.TryMap(leaf, out var map)) return default;
        var result = new CapsuleSweepProofResult(0);
        var topology = scratch.Triangle;
        ReadOnlySpan<int> indices = mesh.Indices;
        ReadOnlySpan<Vector3> vertices = mesh.Vertices;
        int triangles = indices.Length / 3;
        Span<int> nearby = stackalloc int[Math.Min(triangles, CapsuleGeneralSweepPolicy.MaximumDescendants)];
        bool indexed = TryCollectStationary(leaf, mesh, capsule, centre, filter, nearby, out int count);
        int nextTriangle = 0;
        int evaluations = indexed ? count : triangles;
        for (int row = 0; row < evaluations; row++)
        {
            int triangleIndex = indexed ? nearby[row] : row;
            if (!ChargeSkipped(triangleIndex - nextTriangle, ref work)) return default;
            nextTriangle = triangleIndex + 1;
            int i = triangleIndex * 3;
            topology.SetTriangle(vertices[indices[i]], vertices[indices[i + 1]], vertices[indices[i + 2]]);
            var triangle = new InstalledSweepLeaf(topology, leaf.Pose, map);
            evaluatedTriangles++;
            if (!result.Add(CapsuleTriangleProof.Sweep(triangle, null, 0, centre, capsule.Radius,
                    capsule.Length * 0.5f, Vector3.Zero, filter, CapsuleGeneralSweepPolicy.MaximumErrorMetres,
                    ref work, scratch, excludeStationaryBackFace: excludeBackFaces)))
                return default;
        }
        return ChargeSkipped(triangles - nextTriangle, ref work) ? result.Publish() : default;
    }

    private static bool TryCollectStationary(in AdmittedColliderLeaf leaf, SnapshotMeshShape mesh,
        in CapsuleQueryDimensions capsule, Vector3 centre, QueryFilter filter, Span<int> triangles, out int count)
    {
        count = 0;
        float half = capsule.Length * 0.5f;
        if (SupportReferenceEvaluation.Active || mesh.Indices.Length / 3 > triangles.Length ||
            leaf.Pose.Orientation != Quaternion.Identity || leaf.Basis is not null || leaf.ExactMap is not null ||
            leaf.ErrorMetres != 0 || filter.Layers != 0 ||
            !CapsuleGeneralSweepPolicy.ContainsQuery(centre, capsule.Radius, half, Vector3.Zero) ||
            !CapsuleSweepAperture.TryCreate(centre, capsule.Radius, half, Vector3.Zero, out var min, out var max) ||
            !RepresentedMeshBoundsIndex.TryTranslateBoundsToLocal(min, max, leaf.Pose.Position, out var aperture))
            return false;

        var index = RepresentedMeshBoundsIndex.For(mesh);
        return index.CertifiesStationaryTriangleAdmission && index.TryCollect(aperture, triangles, out count, out _);
    }

    private static bool ChargeSkipped(int count, ref CapsuleSweepWork work)
    {
        // A disjoint triangle has no effect on the stationary result, but still spends the
        // logical descendant budget at its original place in source order.
        for (int i = 0; i < count; i++)
            if (!work.Primitive()) return false;
        return true;
    }
}
