using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;

namespace KhaozEngine.Tests.Locomotion.Contacts;

internal sealed class RepresentedFeatureSlots
{
    readonly List<V> _vertices;
    readonly List<(int A, int B)> _edges = [];
    readonly Dictionary<(int, int), List<int>> _incident = [];
    readonly V[][] _faces;
    readonly bool _mesh;

    internal RepresentedFeatureSlots(IReadOnlyList<OracleFace> source, bool mesh, bool sortedEdges)
    {
        _mesh = mesh;
        _faces = source.Select(SupportFootprintExactOracle.Vertices).ToArray();
        var loops = mesh ? _faces.Select(face => new[] { face[0], face[2], face[1] }).ToArray() : _faces;
        _vertices = source.All(face => face.CornerSlots is not null)
            ? source.SelectMany((face, i) => _faces[i].Zip(face.CornerSlots!)).OrderBy(row => row.Second)
                .Select(row => row.First).Distinct().ToList()
            : loops.SelectMany(loop => loop).Distinct().ToList();
        for (int i = 0; i < loops.Length; i++)
        {
            var loop = loops[i];
            for (int j = 0; j < loop.Length; j++)
            {
                int a = _vertices.IndexOf(loop[j]), b = _vertices.IndexOf(loop[(j + 1) % loop.Length]);
                var edge = (Math.Min(a, b), Math.Max(a, b));
                if (!_incident.TryGetValue(edge, out var faces))
                {
                    _edges.Add(edge);
                    _incident.Add(edge, faces = []);
                }
                faces.Add(i);
            }
        }
        if (sortedEdges) _edges.Sort();
    }

    internal (int Slot, CapsuleFeatureKind Kind) Identify(V witness, int face)
    {
        int vertex = _vertices.IndexOf(witness);
        if (vertex >= 0)
            return (_faces.Length + _edges.Count + vertex, VertexKind(vertex));
        for (int i = 0; i < _edges.Count; i++)
        {
            var edge = _edges[i];
            V a = _vertices[edge.A], b = _vertices[edge.B];
            if (V.Cross(b - a, witness - a).LengthSquared == R.Zero && V.Dot(witness - a, witness - b) < R.Zero)
                return (_faces.Length + i, EdgeKind(edge));
        }
        return (face, CapsuleFeatureKind.FaceInterior);
    }

    CapsuleFeatureKind VertexKind(int vertex)
    {
        if (!_mesh) return CapsuleFeatureKind.Vertex;
        var edges = _edges.Where(edge => edge.A == vertex || edge.B == vertex).ToArray();
        var boundary = edges.Where(edge => _incident[edge].Count == 1).ToArray();
        if (edges.All(edge => EdgeKind(edge) == CapsuleFeatureKind.FaceInterior)) return CapsuleFeatureKind.FaceInterior;
        if (boundary.Length == 2 && edges.Length == 3 && edges.Any(edge => EdgeKind(edge) == CapsuleFeatureKind.FaceInterior))
        {
            V Direction((int A, int B) edge) => _vertices[edge.A == vertex ? edge.B : edge.A] - _vertices[vertex];
            V a = Direction(boundary[0]), b = Direction(boundary[1]);
            if (V.Cross(a, b).LengthSquared == R.Zero && V.Dot(a, b) < R.Zero) return CapsuleFeatureKind.OpenBoundary;
        }
        return CapsuleFeatureKind.Vertex;
    }

    CapsuleFeatureKind EdgeKind((int A, int B) edge)
    {
        if (!_mesh) return CapsuleFeatureKind.ConvexCrease;
        var faces = _incident[edge];
        if (faces.Count == 1) return CapsuleFeatureKind.OpenBoundary;
        var first = _faces[faces[0]];
        V other = _faces[faces[1]].Single(point => point != _vertices[edge.A] && point != _vertices[edge.B]);
        R side = V.Dot(SupportFootprintExactOracle.Normal(first), other - first[0]);
        return side == R.Zero ? CapsuleFeatureKind.FaceInterior :
            side < R.Zero ? CapsuleFeatureKind.ConvexCrease : CapsuleFeatureKind.ConcaveCrease;
    }
}
