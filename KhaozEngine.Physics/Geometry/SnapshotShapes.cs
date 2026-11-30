using System;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal sealed class SnapshotHullShape(ReadOnlySpan<Vector3> points, int[][]? ownedFaces) : PhysicsShape
{
    readonly Vector3[] _points = points.ToArray();
    readonly int[][]? _faces = ownedFaces;

    internal ReadOnlySpan<Vector3> Points => _points;
    internal int FaceCount => _faces?.Length ?? 0;
    internal ReadOnlySpan<int> Face(int index) => _faces![index];
}

internal sealed class SnapshotMeshShape(ReadOnlySpan<Vector3> vertices, ReadOnlySpan<int> indices) : PhysicsShape
{
    readonly Vector3[] _vertices = vertices.ToArray();
    readonly int[] _indices = indices.ToArray();

    internal ReadOnlySpan<Vector3> Vertices => _vertices;
    internal ReadOnlySpan<int> Indices => _indices;
}
