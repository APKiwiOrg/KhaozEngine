using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

/// <summary>One cook's slots mapped onto the independently owned source boundary.</summary>
internal sealed class AuthoredHullAddresses(AuthoredHullInventory inventory, int[][] faces, int[] vertices,
    bool sortedEdges = false, Vector3[]? represented = null)
{
    readonly int[] _features = Build(inventory, faces, vertices, sortedEdges, represented);
    internal int FaceCount { get; } = faces.Length;
    internal int Feature(int index) => _features[index];
    internal IEnumerable<int> Features => _features;

    static int[] Build(AuthoredHullInventory inventory, int[][] faces, int[] vertices, bool sortedEdges, Vector3[]? represented)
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
        var generated = new Dictionary<int, int[]>();
        if (represented is not null)
            for (int i = 0; i < vertices.Length; i++)
                if (!inventory.HasSource(vertices[i]))
                    generated.Add(i, inventory.Locate(represented[i], vertices, represented));

        int[] Patches(int slot) => generated.TryGetValue(slot, out var patches) ? patches : inventory.Patches(vertices[slot]);
        int Face(int[] loop)
        {
            if (!loop.Any(generated.ContainsKey)) return inventory.Face(loop.Select(slot => vertices[slot]).ToArray());
            var patches = Patches(loop[0]).AsEnumerable();
            foreach (int slot in loop.Skip(1)) patches = patches.Intersect(Patches(slot));
            int[] common = patches.Take(2).ToArray();
            return common.Length == 1 ? common[0] : -1;
        }
        int Edge(int a, int b) => generated.ContainsKey(a) || generated.ContainsKey(b)
            ? inventory.AddressOfIntersection(Patches(a).Intersect(Patches(b)).ToArray())
            : inventory.EdgeAddress(vertices[a], vertices[b]);
        return [.. faces.Select(Face), .. edges.Select(edge => Edge(edge.A, edge.B)),
            .. vertices.Select((source, slot) => generated.TryGetValue(slot, out var patches)
                ? inventory.AddressOfIntersection(patches) : inventory.VertexAddress(source))];
    }
}
