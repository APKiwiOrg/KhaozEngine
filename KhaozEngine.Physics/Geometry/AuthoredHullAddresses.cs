using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.Physics.Geometry;

/// <summary>Authored face, edge and vertex ranks indexed by one backend's local traversal slots.</summary>
internal sealed class AuthoredHullAddresses(int[][] faces, int[] vertices)
{
    readonly int[] _features = Build(faces, vertices);
    internal int Feature(int index) => _features[index];

    static int[] Build(int[][] faces, int[] vertices)
    {
        var orderedFaces = faces.Select((face, slot) => (Vertices: face.Select(i => vertices[i]).Order().ToArray(), Slot: slot))
            .ToArray();
        Array.Sort(orderedFaces, static (a, b) => a.Vertices.AsSpan().SequenceCompareTo(b.Vertices));
        var edges = new List<(int A, int B)>();
        var seen = new HashSet<(int, int)>();
        foreach (var face in faces)
            for (int i = 0; i < face.Length; i++)
            {
                int a = vertices[face[i]], b = vertices[face[(i + 1) % face.Length]];
                var edge = (Math.Min(a, b), Math.Max(a, b));
                if (seen.Add(edge)) edges.Add(edge);
            }
        var orderedEdges = edges.Select((edge, slot) => (Edge: edge, Slot: slot)).OrderBy(row => row.Edge).ToArray();
        var orderedVertices = vertices.Select((vertex, slot) => (Vertex: vertex, Slot: slot)).OrderBy(row => row.Vertex).ToArray();
        var result = new int[faces.Length + edges.Count + vertices.Length];
        for (int i = 0; i < orderedFaces.Length; i++) result[orderedFaces[i].Slot] = i;
        for (int i = 0; i < orderedEdges.Length; i++) result[faces.Length + orderedEdges[i].Slot] = faces.Length + i;
        int firstVertex = faces.Length + edges.Count;
        for (int i = 0; i < orderedVertices.Length; i++) result[firstVertex + orderedVertices[i].Slot] = firstVertex + i;
        return result;
    }
}
