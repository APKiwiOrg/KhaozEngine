using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

/// <summary>One sweep workspace with reusable primitive topology and exact predicate storage.</summary>
internal class CapsuleSweepProofScratch
{
    private RepresentedSweepTopology? _box;
    private RepresentedSweepTopology? _point;
    private RepresentedSweepTopology? _segment;
    private RepresentedSweepTopology? _hull;
    private RepresentedSweepTopology? _triangle;
    private SweepExactWorkspace? _exact;
    private SweepLinear[]? _eligibility;
    private CapsuleFeatureCaptureScratch? _hullGeometry;
    private ExactLengthArrays<(int, int)>? _hullEdges;

    internal RepresentedSweepTopology Triangle => _triangle ??= new(Vector3.Zero, Vector3.Zero, Vector3.Zero);
    internal SweepExactWorkspace Exact => _exact ??= new();
    internal SweepLinear[] Eligibility => _eligibility ??= new SweepLinear[CapsuleGeneralSweepPolicy.MaximumFaces];

    internal RepresentedSweepTopology PrepareBox(Vector3 half)
    {
        if (_box is null) return _box = new(half);
        _box.SetBox(half);
        return _box;
    }

    internal RepresentedSweepTopology PrepareCurved(SupportCurvedShape kind, float radius, float half)
    {
        ref var topology = ref (half == 0 ? ref _point : ref _segment);
        if (topology is null) return topology = new(kind, radius, half);
        topology.SetCurved(kind, radius, half);
        return topology;
    }

    internal bool TryPrepareHull(in AdmittedColliderLeaf leaf, in InstalledPoseOperator map,
        out RepresentedSweepTopology topology)
    {
        var geometry = _hullGeometry ??= new();
        geometry.Reset();
        if (PhysicsLeafGeometry.Polyhedron(leaf, map, geometry, out var solid, publishEdges: true)
            != CapsuleFeatureStatus.Complete)
        {
            topology = null!;
            return false;
        }

        var rows = _hullEdges ??= new();
        rows.Reset();
        var edges = rows.Rent(solid!.Edges.Length);
        for (int i = 0; i < edges.Length; i++) edges[i] = (solid.Edges[i].A, solid.Edges[i].B);
        topology = _hull ??= new(solid.LocalVertices, solid.Faces, edges, isHull: true);
        topology.SetHull(solid.LocalVertices, solid.Faces, edges);
        return true;
    }
}
