using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

/// <summary>A source convex boundary whose address order is independent of its cooked leaves.</summary>
internal sealed class AuthoredHullInventory
{
    readonly Vector3[] _points;
    readonly Patch[] _faces;
    readonly (int A, int B)[] _edges;
    readonly Dictionary<int, int> _vertices;

    readonly record struct Triangle(int A, int B, int C);
    sealed record Patch(int[] Plane, int[] Boundary, int[] Key);

    AuthoredHullInventory(Vector3[] points, Patch[] faces)
    {
        _points = points;
        _faces = faces;
        var edges = new HashSet<(int, int)>();
        foreach (var face in faces)
            for (int i = 0; i < face.Boundary.Length; i++)
                edges.Add(Edge(face.Boundary[i], face.Boundary[(i + 1) % face.Boundary.Length]));
        _edges = edges.Order().ToArray();
        _vertices = faces.SelectMany(face => face.Boundary).Distinct().Order()
            .Select((source, rank) => (source, rank)).ToDictionary(entry => entry.source, entry => entry.rank);
    }

    internal static AuthoredHullInventory? Create(Vector3[] pointSource)
    {
        var points = (Vector3[])pointSource.Clone();
        if (points.Length < 4 || points.Any(point => !InstalledPoseOperator.Within(point, 64))) return null;
        var triangles = Seed(points);
        if (triangles is null) return null;

        for (int vertex = 0; vertex < points.Length; vertex++)
        {
            var rim = new HashSet<(int A, int B)>();
            for (int i = triangles.Count - 1; i >= 0; i--)
            {
                var face = triangles[i];
                var side = Side(points, face, vertex);
                if (side == GeometrySign.Unresolved) return null;
                if (side != GeometrySign.Positive) continue;
                Add(face.A, face.B);
                Add(face.B, face.C);
                Add(face.C, face.A);
                triangles.RemoveAt(i);
            }
            foreach (var edge in rim)
            {
                Vector3 a = points[edge.A], b = points[edge.B], c = points[vertex];
                if (Projection(a, b, c) >= 0) triangles.Add(new(edge.A, edge.B, vertex));
                else if (!Collinear(a, b, c)) return null;
            }

            void Add(int a, int b)
            {
                if (!rim.Remove((b, a))) rim.Add((a, b));
            }
        }

        var patches = new List<Patch>();
        var planes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var triangle in triangles)
        {
            var members = new List<int>();
            for (int vertex = 0; vertex < points.Length; vertex++)
            {
                var side = Side(points, triangle, vertex);
                if (side is GeometrySign.Positive or GeometrySign.Unresolved) return null;
                if (side == GeometrySign.Zero) members.Add(vertex);
            }
            int[] plane = members.ToArray();
            if (!planes.Add(string.Join(",", plane))) continue;
            int projection = Projection(points[triangle.A], points[triangle.B], points[triangle.C]);
            if (projection < 0) return null;
            int[] boundary = Outline(points, plane, projection);
            if (boundary.Length < 3) return null;
            patches.Add(new(plane, boundary, boundary.Order().ToArray()));
        }

        patches.Sort(static (a, b) => a.Key.AsSpan().SequenceCompareTo(b.Key));
        return patches.Count >= 4 ? new(points, patches.ToArray()) : null;
    }

    internal int Face(ReadOnlySpan<int> vertices)
    {
        int result = -1;
        for (int face = 0; face < _faces.Length; face++)
        {
            bool owns = true;
            foreach (int vertex in vertices)
                if (Array.BinarySearch(_faces[face].Plane, vertex) < 0) { owns = false; break; }
            if (!owns) continue;
            if (result >= 0) return -1;
            result = face;
        }
        return result;
    }

    internal int EdgeAddress(int a, int b)
    {
        if ((uint)a >= (uint)_points.Length || (uint)b >= (uint)_points.Length || a == b) return -1;
        int edge = Array.BinarySearch(_edges, Edge(a, b));
        if (edge >= 0) return _faces.Length + edge;
        for (int i = 0; i < _edges.Length; i++)
            if (OnEdge(a, _edges[i]) && OnEdge(b, _edges[i])) return _faces.Length + i;
        return Face([a, b]);
    }

    internal int VertexAddress(int source)
    {
        if ((uint)source >= (uint)_points.Length) return -1;
        if (_vertices.TryGetValue(source, out int vertex)) return _faces.Length + _edges.Length + vertex;
        for (int i = 0; i < _edges.Length; i++)
            if (OnEdge(source, _edges[i])) return _faces.Length + i;
        return Face([source]);
    }

    bool OnEdge(int source, (int A, int B) edge)
    {
        Vector3 a = _points[edge.A], b = _points[edge.B], p = _points[source];
        return Collinear(a, b, p) && Vector3.Min(a, b) == Vector3.Min(Vector3.Min(a, b), p) &&
            Vector3.Max(a, b) == Vector3.Max(Vector3.Max(a, b), p);
    }

    static List<Triangle>? Seed(Vector3[] points)
    {
        int b = Array.FindIndex(points, 1, point => point != points[0]);
        if (b < 0) return null;
        int c = Array.FindIndex(points, point => Projection(points[0], points[b], point) >= 0);
        if (c < 0) return null;
        int d = Array.FindIndex(points, point =>
            BoundedGeometryArithmetic.Orient3D(points[0], points[b], points[c], point) is GeometrySign.Positive or GeometrySign.Negative);
        if (d < 0) return null;
        return [Outward(0, b, c, d), Outward(0, d, b, c), Outward(0, c, d, b), Outward(b, d, c, 0)];

        Triangle Outward(int a, int second, int third, int inside)
        {
            var face = new Triangle(a, second, third);
            return Side(points, face, inside) == GeometrySign.Positive ? new(a, third, second) : face;
        }
    }

    static int[] Outline(Vector3[] points, int[] plane, int projection)
    {
        var sorted = plane.Select(i => (Id: i, Point: Project(points[i], projection))).ToArray();
        Array.Sort(sorted, static (a, b) =>
        {
            int compare = a.Point.CompareTo(b.Point);
            return compare != 0 ? compare : a.Id.CompareTo(b.Id);
        });
        var unique = sorted.DistinctBy(row => row.Point).Select(row => row.Id).ToArray();
        if (unique.Length < 3) return [];
        var outline = new List<int>();
        return Append(unique) && Append(unique.Reverse()) ? outline.ToArray() : [];

        bool Append(IEnumerable<int> indices)
        {
            int start = outline.Count;
            foreach (int index in indices)
            {
                while (outline.Count >= start + 2)
                {
                    var turn = Turn(points[outline[^2]], points[outline[^1]], points[index], projection);
                    if (turn == GeometrySign.Unresolved) return false;
                    if (turn == GeometrySign.Positive) break;
                    outline.RemoveAt(outline.Count - 1);
                }
                outline.Add(index);
            }
            outline.RemoveAt(outline.Count - 1);
            return true;
        }
    }

    static GeometrySign Side(Vector3[] points, Triangle face, int point) =>
        BoundedGeometryArithmetic.Orient3D(points[face.A], points[face.B], points[face.C], points[point]);

    static int Projection(Vector3 a, Vector3 b, Vector3 c)
    {
        for (int projection = 0; projection < 3; projection++)
            if (Turn(a, b, c, projection) is GeometrySign.Positive or GeometrySign.Negative) return projection;
        return -1;
    }

    static bool Collinear(Vector3 a, Vector3 b, Vector3 c) =>
        Turn(a, b, c, 0) == GeometrySign.Zero && Turn(a, b, c, 1) == GeometrySign.Zero &&
        Turn(a, b, c, 2) == GeometrySign.Zero;

    static GeometrySign Turn(Vector3 a, Vector3 b, Vector3 c, int projection)
    {
        var x = Project(a, projection);
        var y = Project(b, projection);
        var z = Project(c, projection);
        return BoundedGeometryArithmetic.Orient2D(x.A, x.B, y.A, y.B, z.A, z.B);
    }

    static (float A, float B) Project(Vector3 point, int projection) => projection switch
    {
        0 => (point.Y, point.Z),
        1 => (point.Z, point.X),
        _ => (point.X, point.Y),
    };

    static (int, int) Edge(int a, int b) => (Math.Min(a, b), Math.Max(a, b));
}
