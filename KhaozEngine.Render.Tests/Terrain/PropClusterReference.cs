using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Native;
using KhaozEngine.Render3D;
using KhaozEngine.Terrain;

namespace KhaozEngine.Tests.Terrain;

/// <summary>The merge and thinning of <see cref="PropHlod"/> with every sum written out, so that none of them fuses.
/// The native producer has these bits on every system.</summary>
internal static class PropClusterReference
{
    internal static GltfMesh Build(IReadOnlyList<PropPlacement> placements,
        IReadOnlyDictionary<string, GltfMesh?> sources, float cell, out long dropped)
    {
        GltfMesh merged = Merge(placements, sources, out dropped);
        return cell > 0f ? Thin(merged, cell) : merged;
    }

    internal static GltfMesh Merge(IReadOnlyList<PropPlacement> placements,
        IReadOnlyDictionary<string, GltfMesh?> sources, out long dropped)
    {
        var vertices = new List<ModelVertex>();
        var indices = new List<uint>();
        dropped = 0;
        foreach (PropPlacement placement in placements)
        {
            if (!sources.TryGetValue(placement.Id, out GltfMesh? source) || source is null || source.Vertices.Length == 0)
                continue;
            float sin = PortableMath.Sin(placement.Yaw), cos = PortableMath.Cos(placement.Yaw);
            float scaledSin = placement.Scale * sin, scaledCos = placement.Scale * cos;
            uint start = (uint)vertices.Count;
            foreach (ModelVertex vertex in source.Vertices)
            {
                Vector3 p = vertex.Position, n = vertex.Normal;
                vertices.Add(vertex with
                {
                    Position = new Vector3(p.X * scaledCos + p.Z * scaledSin + placement.X,
                        p.Y * placement.Scale + placement.Y,
                        p.X * -scaledSin + p.Z * scaledCos + placement.Z),
                    Normal = Unit(new Vector3(n.X * cos + n.Z * sin, n.Y, n.X * -sin + n.Z * cos)),
                    Tangent = Vector4.Zero,
                });
            }
            foreach (uint corner in source.Indices32)
            {
                bool known = corner < source.Vertices.Length;
                if (!known) dropped++;
                indices.Add(start + (known ? corner : 0u));
            }
        }
        return new GltfMesh(vertices.ToArray(), indices.ToArray());
    }

    internal static GltfMesh Thin(GltfMesh merged, float cell)
    {
        var cellOf = new Dictionary<(int, int, int), int>();
        var remap = new int[merged.Vertices.Length];
        var sums = new List<(Vector3 Position, Vector3 Normal, Vector4 Color, int Count)>();
        for (int i = 0; i < remap.Length; i++)
        {
            ModelVertex vertex = merged.Vertices[i];
            var key = (Lane(vertex.Position.X, cell), Lane(vertex.Position.Y, cell), Lane(vertex.Position.Z, cell));
            if (!cellOf.TryGetValue(key, out int id))
            {
                cellOf.Add(key, id = sums.Count);
                sums.Add(default);
            }
            var sum = sums[id];
            sums[id] = (sum.Position + vertex.Position, sum.Normal + vertex.Normal, sum.Color + vertex.Color, sum.Count + 1);
            remap[i] = id;
        }

        var vertices = new ModelVertex[sums.Count];
        for (int i = 0; i < vertices.Length; i++)
        {
            float share = 1f / sums[i].Count;
            Vector3 normal = sums[i].Normal * share;
            vertices[i] = new ModelVertex(sums[i].Position * share,
                SquaredLength(normal) > 1e-8f ? Unit(normal) : Vector3.UnitY, sums[i].Color * share);
        }

        var indices = new List<uint>();
        for (int i = 0; i + 2 < merged.Indices32.Length; i += 3)
        {
            int a = remap[merged.Indices32[i]], b = remap[merged.Indices32[i + 1]], c = remap[merged.Indices32[i + 2]];
            if (a != b && b != c && a != c) indices.AddRange([(uint)a, (uint)b, (uint)c]);
        }
        return new GltfMesh(vertices, indices.ToArray());
    }

    internal static int Lane(float position, float cell) => (int)MathF.Floor(position / cell);

    static float SquaredLength(Vector3 v) => v.X * v.X + v.Y * v.Y + v.Z * v.Z;

    static Vector3 Unit(Vector3 v)
    {
        float length = MathF.Sqrt(SquaredLength(v));
        return new Vector3(v.X / length, v.Y / length, v.Z / length);
    }
}
