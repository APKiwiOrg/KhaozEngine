using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;

namespace KhaozEngine.TileWorld.Physics;

internal sealed class PackedTileGroundMesh
{
    readonly Vector3[] _palette;
    readonly ushort[] _vertices;
    readonly ushort[] _indices;

    PackedTileGroundMesh(Vector3[] source, int[] indices)
    {
        var positions = new Dictionary<(int X, int Y, int Z), ushort>();
        var palette = new List<Vector3>();
        _vertices = new ushort[source.Length];
        for (int i = 0; i < source.Length; i++)
        {
            var point = source[i];
            var bits = (BitConverter.SingleToInt32Bits(point.X), BitConverter.SingleToInt32Bits(point.Y),
                BitConverter.SingleToInt32Bits(point.Z));
            if (!positions.TryGetValue(bits, out ushort index))
            {
                index = checked((ushort)palette.Count);
                positions.Add(bits, index);
                palette.Add(point);
            }
            _vertices[i] = index;
        }
        _palette = palette.ToArray();
        _indices = new ushort[indices.Length];
        for (int i = 0; i < indices.Length; i++)
            _indices[i] = checked((ushort)indices[i]);
    }

    internal static TriangleMeshShape Create(Vector3[] vertices, int[] indices)
    {
        var packed = new PackedTileGroundMesh(vertices, indices);
        return new TriangleMeshShape(packed.Vertices, packed.Indices);
    }

    Vector3[] Vertices()
    {
        var vertices = new Vector3[_vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
            vertices[i] = _palette[_vertices[i]];
        return vertices;
    }

    int[] Indices()
    {
        var indices = new int[_indices.Length];
        for (int i = 0; i < indices.Length; i++)
            indices[i] = _indices[i];
        return indices;
    }
}
