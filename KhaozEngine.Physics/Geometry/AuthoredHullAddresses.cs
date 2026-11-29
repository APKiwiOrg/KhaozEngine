using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.Physics.Geometry;

/// <summary>One cook's slots mapped onto the independently owned source boundary.</summary>
internal sealed class AuthoredHullAddresses(AuthoredHullInventory inventory, int[][] faces, int[] vertices,
    bool sortedEdges = false)
{
    readonly int[] _features = Build(inventory, faces, vertices, sortedEdges);
    internal int FaceCount { get; } = faces.Length;
    internal int Feature(int index) => _features[index];
    internal IEnumerable<int> Features => _features;

    static int[] Build(AuthoredHullInventory inventory, int[][] faces, int[] vertices, bool sortedEdges)
    {
        var edges = new List<(int A, int B)>();
        var seen = new HashSet<(int, int)>();
        foreach (var face in faces)
            for (int i = 0; i < face.Length; i++)
            {
                int a = face[i], b = face[(i + 1) % face.Length];
                var edge = (Math.Min(a, b), Math.Max(a, b));
                if (seen.Add(edge)) edges.Add(edge);
            }
        if (sortedEdges) edges.Sort();
        return [.. faces.Select(face => inventory.Face(face.Select(slot => vertices[slot]).ToArray())),
            .. edges.Select(edge => inventory.EdgeAddress(vertices[edge.A], vertices[edge.B])),
            .. vertices.Select(inventory.VertexAddress)];
    }
}
