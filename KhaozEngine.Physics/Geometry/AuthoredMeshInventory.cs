using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

/// <summary>Addresses source triangle corners before either backend decodes or welds the mesh.</summary>
internal sealed class AuthoredMeshInventory
{
    readonly int[] _vertices, _edges;

    internal int Faces => _vertices.Length / 3;

    internal static AuthoredMeshInventory? TryCreate(TriangleMeshShape mesh)
    {
        int[] indices = mesh.Indices;
        if (indices.Length % 3 != 0 || indices.Length / 3 > CapsuleFeatureMesh.MaximumTriangles)
            return null;
        Vector3[] points = mesh.Vertices;
        foreach (int index in indices)
            if ((uint)index >= (uint)points.Length) return null;
        return new(points, indices);
    }

    internal AuthoredMeshInventory(TriangleMeshShape mesh) : this(mesh.Vertices, mesh.Indices) { }

    private AuthoredMeshInventory(ReadOnlySpan<Vector3> points, ReadOnlySpan<int> indices)
    {
        _vertices = new int[indices.Length];
        _edges = new int[indices.Length];
        var vertices = new Dictionary<Vector3, int>();
        var edges = new Dictionary<(int, int), int>();
        for (int i = 0; i < indices.Length; i++)
        {
            Vector3 point = points[indices[i]];
            if (!vertices.TryGetValue(point, out int first))
            {
                first = i;
                vertices.Add(point, first);
            }
            _vertices[i] = first;
        }
        for (int i = 0; i < indices.Length; i++)
        {
            int next = i % 3 == 2 ? i - 2 : i + 1;
            int a = _vertices[i], b = _vertices[next];
            var key = (Math.Min(a, b), Math.Max(a, b));
            if (!edges.TryGetValue(key, out int first))
            {
                first = i;
                edges.Add(key, first);
            }
            _edges[i] = first;
        }
    }

    internal int Vertex(int corner) => VertexAddress(_vertices[corner]);
    internal int Edge(int corner) => EdgeAddress(_edges[corner]);
    static int EdgeAddress(int corner) => CapsuleFeatureMesh.MaximumTriangles + corner;
    static int VertexAddress(int corner) => 4 * CapsuleFeatureMesh.MaximumTriangles + corner;
}
