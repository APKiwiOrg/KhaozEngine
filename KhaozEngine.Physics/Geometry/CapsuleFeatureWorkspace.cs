using System;
using System.Collections.Generic;

namespace KhaozEngine.Physics.Geometry;

internal sealed class CapsuleFeatureWorkspace
{
    private readonly ExactLengthArrays<int> _incidenceRows = new();

    internal CapsuleFeatureWorkspace()
    {
        Polyhedra = new(retainIncidence: true, incidenceRows: _incidenceRows);
        Mesh = new(retainIncidence: true, incidenceRows: _incidenceRows);
    }

    internal CapsuleFeaturePolyhedron[] Leaves { get; } = new CapsuleFeaturePolyhedron[CapsuleFeatureTopology.MaximumLeaves];
    internal CapsuleFeatureCaptureScratch Geometry { get; } = new();
    internal CapsuleFeaturePolyhedraClosest Polyhedra { get; }
    internal CapsuleFeatureMeshClosest Mesh { get; }
    internal HashSet<int> MeshIncidence { get; } = [];
    internal CapsuleIncidentFace[] Faces { get; } = new CapsuleIncidentFace[CapsuleFeatureMesh.MaximumIncidentFaces];
    internal int[] Addresses { get; } = new int[CapsuleFeatureMesh.MaximumIncidentFaces];

    internal void Clear()
    {
        Array.Clear(Leaves);
        Polyhedra.Candidates.Clear();
        Mesh.Clear();
        _incidenceRows.Reset();
    }
}
