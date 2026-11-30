using System;
using System.Collections.Generic;

namespace KhaozEngine.Physics.Geometry;

internal sealed class RepresentedSupportForm
{
    private readonly InstalledSupportWorldFace?[] _faces;
    private readonly SupportCurvedLeaf[] _curves;
    private readonly CapsuleFeatureStatus _status;
    private readonly int _triangleCount;

    private RepresentedSupportForm(CapsuleFeatureStatus status, InstalledSupportWorldFace?[] faces,
        SupportCurvedLeaf[] curves, CapsuleFeaturePolyhedron? solid = null, int triangleCount = 0)
    {
        _status = status;
        _faces = faces;
        _curves = curves;
        Solid = solid;
        _triangleCount = triangleCount;
    }

    internal CapsuleFeaturePolyhedron? Solid { get; }
    internal int MaximumSources => _faces.Length + _curves.Length;

    internal static RepresentedSupportForm Capture(in AdmittedColliderLeaf leaf)
    {
        using var capture = ContactAllocationDiagnostics.Begin(ContactAllocationPhase.RepresentedSupportCapture);
        using var optimized = SupportReferenceEvaluation.Suspend();
        if (leaf.ErrorMetres != 0 || !PhysicsLeafGeometry.TryMap(leaf, out var map))
            return new(CapsuleFeatureStatus.Unresolved, [], []);
        if (PhysicsLeafGeometry.TryCurved(leaf.Represented, out var kind, out float radius, out float half))
        {
            var curves = new List<SupportCurvedLeaf>();
            var result = radius <= 64f && half <= 64f
                ? SupportCurvedGeometry.Leaf(kind, radius, half, leaf.Pose.Position, leaf.LeafId, map, curves,
                    leaf.OwnedFeatureIds)
                : CapsuleFeatureStatus.Unsupported;
            return new(result, [], curves.ToArray());
        }

        var pool = new SupportPolygonPool();
        StaticHandle owner = new(leaf.LogicalBodyId);
        if (leaf.Represented is SnapshotMeshShape mesh)
            return CaptureMesh(leaf, mesh, map, pool, owner);

        var status = PhysicsLeafGeometry.Polyhedron(leaf, map, null, out var solid);
        if (status != CapsuleFeatureStatus.Complete) return new(status, [], []);
        var polygons = new List<SupportPolygon>(solid!.Faces.Length);
        SupportPolygons.Polygons(owner, solid, pool, polygons, footprint: true);
        var faces = new InstalledSupportWorldFace[polygons.Count];
        for (int i = 0; i < faces.Length; i++)
            faces[i] = new(polygons[i], []);
        return new(status, faces, [], solid);
    }

    private static RepresentedSupportForm CaptureMesh(in AdmittedColliderLeaf leaf, SnapshotMeshShape mesh,
        in InstalledPoseOperator map, SupportPolygonPool pool, StaticHandle owner)
    {
        int total = mesh.Indices.Length / 3;
        var faces = new InstalledSupportWorldFace?[Math.Min(total, PhysicsCandidateIndex.MaximumWork)];
        for (int face = 0; face < faces.Length; face++)
        {
            int id = leaf.AuthoredFeatureIds.IsEmpty ? face : leaf.AuthoredFeatureIds[face];
            int start = face * 3;
            var status = SupportMeshPolygon.Capture(mesh.Vertices[mesh.Indices[start]],
                mesh.Vertices[mesh.Indices[start + 1]], mesh.Vertices[mesh.Indices[start + 2]], owner,
                leaf.LeafId * CapsuleFeatureMesh.MaximumTriangles + id, map, pool, true, out var polygon);
            if (status != CapsuleFeatureStatus.Complete)
            {
                Array.Resize(ref faces, face);
                return new(status, faces, [], triangleCount: total);
            }
            if (polygon is null) continue;
            faces[face] = new(polygon, []);
            pool.ReturnLast();
        }
        return new(CapsuleFeatureStatus.Complete, faces, [], triangleCount: total);
    }

    internal CapsuleFeatureStatus Collect(StaticHandle owner, SupportPolygonPool pool, List<SupportPolygon> polygons,
        List<SupportCurvedLeaf> curves, ReadOnlySpan<double> low, ReadOnlySpan<double> high, ref int work)
    {
        bool mesh = _triangleCount != 0;
        foreach (var face in _faces)
        {
            if (mesh && ++work > PhysicsCandidateIndex.MaximumWork) return CapsuleFeatureStatus.Unresolved;
            if (face is null || mesh && SupportGeometry.BoxGap(low, high, face.Low, face.High) > 0) continue;
            var polygon = pool.Rent();
            polygon.BindRepresented(owner, face);
            polygons.Add(polygon);
        }
        if (mesh && _faces.Length < _triangleCount && ++work > PhysicsCandidateIndex.MaximumWork)
            return CapsuleFeatureStatus.Unresolved;
        foreach (var curve in _curves)
            curves.Add(curve);
        return _status;
    }
}
