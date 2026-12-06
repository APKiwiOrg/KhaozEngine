using System;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal readonly ref struct UncachedFootprintFaces(AdmittedColliderLeaf leaf, InstalledPoseOperator map,
    CapsuleFeaturePolyhedron? solid, ReadOnlySpan<int> triangles)
{
    internal const int MaximumMeshWork = 65_536;

    private readonly AdmittedColliderLeaf _leaf = leaf;
    private readonly InstalledPoseOperator _map = map;
    private readonly ReadOnlySpan<int> _triangles = triangles;

    internal int Count => solid?.Faces.Length ?? _triangles.Length;

    internal static CapsuleFeatureStatus Prepare(scoped in AdmittedColliderLeaf leaf, SupportFootprintProof proof,
        CapsuleFeatureCaptureScratch geometry, scoped in PhysicsAabb bounds, scoped ref int meshRemaining,
        out UncachedFootprintFaces faces)
    {
        faces = default;
        if (leaf.ErrorMetres != 0 || !PhysicsLeafGeometry.TryMap(leaf, out var map))
            return CapsuleFeatureStatus.Unresolved;
        using var capture = ContactAllocationDiagnostics.Begin(ContactAllocationPhase.RepresentedSupportCapture);
        if (leaf.Represented is not SnapshotMeshShape mesh)
        {
            geometry.Reset();
            var status = PhysicsLeafGeometry.Polyhedron(leaf, map, geometry, out var solid);
            if (status == CapsuleFeatureStatus.Complete) faces = new(leaf, map, solid, []);
            return status;
        }

        // Retaining N candidates requires at least 2N - 1 tree visits and N triangle work units.
        var indices = proof.UncachedFaceIndices(Math.Min(mesh.Indices.Length / 3, (meshRemaining + 1) / 3));
        var aperture = bounds;
        var placement = map;
        if (map.X.SameExact(FeaturePoint.Exact(Vector3.UnitX)) &&
            map.Y.SameExact(FeaturePoint.Exact(Vector3.UnitY)) &&
            map.Z.SameExact(FeaturePoint.Exact(Vector3.UnitZ)) &&
            RepresentedMeshBoundsIndex.TryTranslateBoundsToLocal(bounds.Lower, bounds.Upper, leaf.Pose.Position,
                out var local))
        {
            aperture = local;
            placement = default;
        }
        if (!RepresentedMeshBoundsIndex.For(mesh).TryCollectEvidence(aperture, placement, indices,
                ref meshRemaining, out int nearby) || nearby > meshRemaining)
            return CapsuleFeatureStatus.Unresolved;
        meshRemaining -= nearby;
        int count = 0;
        var polygon = proof.PolygonPool.Probe;
        ReadOnlySpan<double> low = [bounds.Lower.X, bounds.Lower.Y, bounds.Lower.Z];
        ReadOnlySpan<double> high = [bounds.Upper.X, bounds.Upper.Y, bounds.Upper.Z];
        foreach (int face in indices[..nearby])
        {
            var status = CaptureTriangle(leaf, map, mesh, face, polygon, out bool admitted);
            if (status != CapsuleFeatureStatus.Complete) return status;
            if (admitted && !(SupportGeometry.BoxGap(low, high, polygon.Low, polygon.High) > 0))
                indices[count++] = face;
        }
        faces = new(leaf, map, null, indices[..count]);
        return CapsuleFeatureStatus.Complete;
    }

    /// <summary>Reconstructs a face whose represented source was already validated for this read.</summary>
    internal void Read(int index, SupportPolygon polygon)
    {
        if (solid is not null)
            SupportPolygons.WritePolygon(new(_leaf.LogicalBodyId), solid, index, polygon, footprint: true);
        else
            CaptureTriangle(_leaf, _map, (SnapshotMeshShape)_leaf.Represented, _triangles[index], polygon, out _);
    }

    private static CapsuleFeatureStatus CaptureTriangle(in AdmittedColliderLeaf leaf, in InstalledPoseOperator map,
        SnapshotMeshShape mesh, int face, SupportPolygon polygon, out bool admitted)
    {
        int feature = leaf.AuthoredFeatureIds.IsEmpty ? face : leaf.AuthoredFeatureIds[face];
        int id = leaf.LeafId * CapsuleFeatureMesh.MaximumTriangles + feature;
        int start = face * 3;
        return SupportMeshPolygon.CaptureInto(mesh.Vertices[mesh.Indices[start]], mesh.Vertices[mesh.Indices[start + 1]],
            mesh.Vertices[mesh.Indices[start + 2]], new(leaf.LogicalBodyId), id, map, polygon, exactZeroProducts: true, out admitted);
    }
}
