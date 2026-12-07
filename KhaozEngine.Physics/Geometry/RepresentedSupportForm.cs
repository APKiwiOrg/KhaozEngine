using System;
using System.Collections.Generic;
using System.Threading;

namespace KhaozEngine.Physics.Geometry;

internal sealed class RepresentedSupportForm
{
    private static long s_nextIdentity;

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

    internal long Identity { get; } = Interlocked.Increment(ref s_nextIdentity);
    internal CapsuleFeaturePolyhedron? Solid { get; }
    internal int MaximumSources => UsesIndexedMesh ? _triangleCount : _faces.Length + _curves.Length;
    internal bool UsesIndexedMesh => _triangleCount > SupportFootprintResult.MaximumElements;
    internal ReadOnlySpan<SupportCurvedLeaf> Curves => _curves;

    internal CapsuleFeatureStatus Charge(ref int work)
    {
        if (_triangleCount == 0) return _status;
        int cost = _faces.Length + (_faces.Length < _triangleCount ? 1 : 0);
        if (cost > PhysicsCandidateIndex.MaximumWork - work)
        {
            work = PhysicsCandidateIndex.MaximumWork + 1;
            return CapsuleFeatureStatus.Unresolved;
        }
        work += cost;
        return _status;
    }

    internal FaceSelection FacesIn(ReadOnlySpan<double> low, ReadOnlySpan<double> high) =>
        new(_faces, _triangleCount != 0, low, high);

    internal ref struct FaceSelection(ReadOnlySpan<InstalledSupportWorldFace?> faces, bool mesh,
        ReadOnlySpan<double> low, ReadOnlySpan<double> high)
    {
        private readonly ReadOnlySpan<InstalledSupportWorldFace?> _faces = faces;
        private readonly ReadOnlySpan<double> _low = low, _high = high;
        private int _next;
        public InstalledSupportWorldFace Current { get; private set; } = null!;
        public FaceSelection GetEnumerator() => this;

        public bool MoveNext()
        {
            while (_next < _faces.Length)
            {
                var face = _faces[_next++];
                if (face is null || mesh && SupportGeometry.BoxGap(_low, _high, face.Low, face.High) > 0) continue;
                Current = face;
                return true;
            }
            return false;
        }
    }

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
        if (total > SupportFootprintResult.MaximumElements)
            return new(CapsuleFeatureStatus.Complete, [], [], triangleCount: total);
        var faces = new InstalledSupportWorldFace?[total];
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
        var status = Charge(ref work);
        if (status != CapsuleFeatureStatus.Complete) return status;
        foreach (var face in FacesIn(low, high))
        {
            var polygon = pool.Rent();
            polygon.BindRepresented(owner, face);
            polygons.Add(polygon);
        }
        foreach (var curve in _curves)
            curves.Add(curve);
        return CapsuleFeatureStatus.Complete;
    }
}
