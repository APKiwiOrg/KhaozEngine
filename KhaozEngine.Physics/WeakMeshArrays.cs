using System;
using System.Numerics;

namespace KhaozEngine.Physics;

internal sealed class WeakMeshArrays(Vector3[] vertices, int[] indices,
    Func<(Vector3[] Vertices, int[] Indices)> rebuild)
{
    readonly WeakReference<Vector3[]> _vertices = new(vertices);
    readonly WeakReference<int[]> _indices = new(indices);

    internal Vector3[] Vertices => _vertices.TryGetTarget(out var vertices) ? vertices : Refresh().Vertices;
    internal int[] Indices => _indices.TryGetTarget(out var indices) ? indices : Refresh().Indices;

    (Vector3[] Vertices, int[] Indices) Refresh()
    {
        lock (_vertices)
        {
            _vertices.TryGetTarget(out var vertices);
            _indices.TryGetTarget(out var indices);
            if (vertices is not null && indices is not null) return (vertices, indices);

            var mesh = rebuild();
            vertices ??= mesh.Vertices;
            indices ??= mesh.Indices;
            _vertices.SetTarget(vertices);
            _indices.SetTarget(indices);
            return (vertices, indices);
        }
    }
}
