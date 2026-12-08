using System;

namespace KhaozEngine.Physics.Geometry;

internal static class SupportNeighborhoodMeshCapture
{
    internal const int MaximumTraversalNodes = 65_536;

    [ThreadStatic] private static Action<int>? t_observeCandidates;

    internal static Action<int>? ExchangeCandidateObserver(Action<int>? observer)
    {
        Action<int>? prior = t_observeCandidates;
        t_observeCandidates = observer;
        return prior;
    }

    internal static bool FitsIndexBudget(ReadOnlySpan<AdmittedColliderLeaf> leaves, ReadOnlySpan<int> candidates)
    {
        int remaining = CapsuleFeatureMesh.MaximumTriangles;
        foreach (int candidate in candidates)
        {
            if (leaves[candidate].Represented is not SnapshotMeshShape mesh) continue;
            remaining -= mesh.Indices.Length / 3;
            if (remaining < 0) return false;
        }
        return true;
    }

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
        t_observeCandidates?.Invoke(count);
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
