using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

/// <summary>Addresses source triangle corners before either backend decodes or welds the mesh.</summary>
internal sealed class AuthoredMeshInventory
{
    readonly int[] _vertices, _edges;

    internal int Faces => _vertices.Length / 3;

    internal static AuthoredMeshInventory? TryCreate(TriangleMeshShape mesh)
    {
        if (mesh.Indices.Length % 3 != 0 || mesh.Indices.Length / 3 > CapsuleFeatureMesh.MaximumTriangles)
            return null;
        foreach (int index in mesh.Indices)
            if ((uint)index >= (uint)mesh.Vertices.Length) return null;
        return new(mesh);
    }

    internal AuthoredMeshInventory(TriangleMeshShape mesh)
    {
        var indices = mesh.Indices;
        _vertices = new int[indices.Length];
        _edges = new int[indices.Length];
        var vertices = new Dictionary<Vector3, int>();
        var edges = new Dictionary<(int, int), int>();
        for (int i = 0; i < indices.Length; i++)
        {
            Vector3 point = mesh.Vertices[indices[i]];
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
    internal IEnumerable<int> CompatibilityAddresses() => Enumerable.Range(0, Faces)
        .Concat(_edges.Distinct().Order().Select(EdgeAddress)).Concat(_vertices.Distinct().Order().Select(VertexAddress));
    static int EdgeAddress(int corner) => CapsuleFeatureMesh.MaximumTriangles + corner;
    static int VertexAddress(int corner) => 4 * CapsuleFeatureMesh.MaximumTriangles + corner;
}
