using System;
using System.Numerics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Physics.Jolt;

namespace JoltSpike.Cost;

internal sealed class HeadlessSurfaceDraw(int vertexCount, ClothTriangle[] faces)
{
    private readonly Vector3[] _normals = new Vector3[vertexCount];
    private readonly PreparedVertex[] _packed = new PreparedVertex[vertexCount];

    internal HeadlessSurfaceDraw(ClothSurface surface) : this(surface.Source.Length, surface.Faces) { }

    internal int Prepare(ReadOnlySpan<Vector3> vertices)
    {
        using (ClothPhaseTrace.Enter(ClothPhase.Surface))
        {
            _normals.AsSpan().Clear();
            foreach (var face in faces)
            {
                Vector3 n = Vector3.Cross(vertices[face.B] - vertices[face.A], vertices[face.C] - vertices[face.A]);
                _normals[face.A] += n;
                _normals[face.B] += n;
                _normals[face.C] += n;
            }
        }

        using var draw = ClothPhaseTrace.Enter(ClothPhase.Draw);
        for (int i = 0; i < _packed.Length; i++)
        {
            var n = _normals[i];
            var normal = n.LengthSquared() > 0 ? Vector3.Normalize(n) : Vector3.UnitZ;
            var vertex = new PreparedVertex(vertices[i], normal);
            if (!float.IsFinite(vertex.Position.LengthSquared() + vertex.Normal.LengthSquared()))
                throw new InvalidOperationException("The frozen draw preparation produced a nonfinite vertex.");
            _packed[i] = vertex;
        }
        return _packed.Length;
    }

    private readonly record struct PreparedVertex(Vector3 Position, Vector3 Normal);
}

internal sealed class HeadlessBodyDraw
{
    private readonly Vector3[] _positions = new Vector3[6];
    private readonly HeadlessSurfaceDraw _draw = new(6,
        [new(0, 1, 2), new(2, 1, 3), new(2, 3, 4), new(4, 3, 5)]);

    internal int Prepare(in Matrix4x4 model)
    {
        using (ClothPhaseTrace.Enter(ClothPhase.Surface))
            for (int i = 0; i < _positions.Length; i++)
                _positions[i] = Vector3.Transform(new Vector3(i / 2 * .5f, i % 2 * .5f, 0), model);
        return _draw.Prepare(_positions);
    }
}
