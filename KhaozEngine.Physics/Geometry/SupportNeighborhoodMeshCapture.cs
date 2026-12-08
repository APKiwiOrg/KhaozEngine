using System;

namespace KhaozEngine.Physics.Geometry;

internal static class SupportNeighborhoodMeshCapture
{
    internal const int MaximumTraversalNodes = 65_536;

    internal static CapsuleFeatureStatus Collect(in AdmittedColliderLeaf leaf, SnapshotMeshShape mesh,
        SupportNeighborhoodProof proof, ref int remainingNodes, ref int work)
    {
        if (leaf.ErrorMetres != 0 || !PhysicsLeafGeometry.TryMap(leaf, out var map))
            return CapsuleFeatureStatus.Unresolved;

        using var capture = ContactAllocationDiagnostics.Begin(ContactAllocationPhase.RepresentedSupportCapture);
        Span<int> triangles = stackalloc int[Math.Min(mesh.Indices.Length / 3, PhysicsCandidateIndex.MaximumWork - work)];
        if (!RepresentedMeshBoundsIndex.For(mesh).TryCollectNeighborhood(map, proof.Low, proof.High, proof.Reach.Upper,
                triangles, ref remainingNodes, out int count))
            return CapsuleFeatureStatus.Unresolved;

        work += count;
        foreach (int face in triangles[..count])
        {
            var status = SupportMeshPolygon.Capture(leaf, mesh, face, map, proof.PolygonPool,
                exactZeroProducts: false, out var polygon);
            if (status != CapsuleFeatureStatus.Complete) return status;
            if (polygon is not null) proof.Polygons.Add(polygon);
        }
        return CapsuleFeatureStatus.Complete;
    }
}
