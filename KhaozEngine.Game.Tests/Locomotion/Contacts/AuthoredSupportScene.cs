using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;

namespace KhaozEngine.Tests.Locomotion.Contacts;

internal sealed class AuthoredSupportScene(PhysicsShape shape, Pose pose)
{
    internal IReadOnlyList<OracleFace> Faces { get; } = BuildFaces(shape, pose);
    internal IReadOnlyList<OracleTangent> Tangents { get; } = BuildTangents(shape, pose);

    static OracleFace[] BuildFaces(PhysicsShape shape, Pose pose)
    {
        (Vector3[] Points, int[][] Faces) topology = shape switch
        {
            BoxShape box => Box(box.HalfExtents),
            ConvexHullShape hull => (hull.Points, Hull(hull.Points)),
            TriangleMeshShape mesh => (mesh.Vertices, Enumerable.Range(0, mesh.Indices.Length / 3)
                .Select(i => new[] { mesh.Indices[i * 3], mesh.Indices[i * 3 + 2], mesh.Indices[i * 3 + 1] }).ToArray()),
            _ => ([], []),
        };
        M rotation = Real(pose.Orientation);
        V origin = V.From(pose.Position);
        V[] world = topology.Points.Select(point => rotation.Apply(V.From(point)) + origin).ToArray();
        return topology.Faces.Select((loop, id) =>
        {
            var exact = loop.Select(i => world[i]).ToArray();
            return new OracleFace(new StaticHandle(0), id, exact.Select(Double).ToArray()) { ExactVertices = exact, CornerSlots = loop };
        }).ToArray();
    }

    static (Vector3[], int[][]) Box(Vector3 half)
    {
        Vector3[] points = Enumerable.Range(0, 8).Select(i => new Vector3(
            (i & 1) == 0 ? -half.X : half.X, (i & 2) == 0 ? -half.Y : half.Y,
            (i & 4) == 0 ? -half.Z : half.Z)).ToArray();
        return (points, [[0, 4, 6, 2], [1, 3, 7, 5], [0, 1, 5, 4], [2, 6, 7, 3], [0, 2, 3, 1], [4, 5, 7, 6]]);
    }

    static int[][] Hull(Vector3[] source)
    {
        V[] points = source.Select(V.From).ToArray();
        var planes = new HashSet<string>();
        var faces = new List<(int[] Key, int[] Winding)>();
        for (int a = 0; a < points.Length; a++)
            for (int b = a + 1; b < points.Length; b++)
                for (int c = b + 1; c < points.Length; c++)
                {
                    V normal = V.Cross(points[b] - points[a], points[c] - points[a]);
                    if (normal == V.Zero) continue;
                    R[] side = points.Select(point => V.Dot(normal, point - points[a])).ToArray();
                    bool above = side.Any(value => value > R.Zero), below = side.Any(value => value < R.Zero);
                    if (above == below) continue;
                    int[] plane = Enumerable.Range(0, points.Length).Where(i => side[i] == R.Zero).ToArray();
                    if (!planes.Add(string.Join(",", plane))) continue;
                    int[] winding = Outline(points, plane, above ? -normal : normal);
                    faces.Add((winding.Order().ToArray(), winding));
                }
        faces.Sort(static (a, b) => a.Key.AsSpan().SequenceCompareTo(b.Key));
        return faces.Select(row => row.Winding).ToArray();
    }

    static int[] Outline(V[] points, int[] plane, V outward)
    {
        (R X, R Y) Project(V point) => outward.X != R.Zero ? (point.Y, point.Z)
            : outward.Y != R.Zero ? (point.Z, point.X) : (point.X, point.Y);
        var sorted = plane.Select(i => (Id: i, Point: Project(points[i]))).ToArray();
        Array.Sort(sorted, static (a, b) => a.Point.X == b.Point.X ? Compare(a.Point.Y, b.Point.Y) : Compare(a.Point.X, b.Point.X));
        var boundary = new List<int>();
        void Extend(IEnumerable<int> ids)
        {
            int first = boundary.Count;
            foreach (int i in ids)
            {
                while (boundary.Count > first + 1)
                {
                    var a = Project(points[boundary[^2]]);
                    var b = Project(points[boundary[^1]]);
                    var c = Project(points[i]);
                    if ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X) > R.Zero) break;
                    boundary.RemoveAt(boundary.Count - 1);
                }
                boundary.Add(i);
            }
            boundary.RemoveAt(boundary.Count - 1);
        }
        Extend(sorted.Select(row => row.Id));
        Extend(sorted.Reverse().Select(row => row.Id));
        V normal = V.Cross(points[boundary[1]] - points[boundary[0]], points[boundary[2]] - points[boundary[0]]);
        if (V.Dot(normal, outward) < R.Zero) boundary.Reverse();
        return boundary.ToArray();
    }

    static int Compare(R a, R b) => a < b ? -1 : a > b ? 1 : 0;

    static OracleTangent[] BuildTangents(PhysicsShape shape, Pose pose)
    {
        var output = new List<OracleTangent>();
        int leaf = 0;
        Add(shape, Real(pose.Orientation), V.From(pose.Position));
        return output.ToArray();

        void Add(PhysicsShape input, M basis, V origin)
        {
            if (input is CompoundShape compound)
            {
                foreach (var child in compound.Children)
                {
                    M local = Real(child.Local.Orientation);
                    Add(child.Shape, new(basis.Apply(local.X), basis.Apply(local.Y), basis.Apply(local.Z)),
                        origin + basis.Apply(V.From(child.Local.Position)));
                }
                return;
            }
            int id = leaf++ * 256;
            OracleVector axis = Double(basis.Y).Unit;
            OracleVector centre = Double(origin);
            StaticHandle owner = new(0);
            switch (input)
            {
                case SphereShape sphere:
                    output.Add(new(owner, id, OracleSurface.Round, centre, axis, sphere.Radius, 0));
                    break;
                case CapsuleShape capsule:
                    output.Add(new(owner, id, OracleSurface.Round, centre, axis, capsule.Radius, capsule.Length * 0.5));
                    break;
                case CylinderShape cylinder:
                    double half = cylinder.Length * 0.5;
                    centre += axis * half;
                    output.Add(new(owner, id, OracleSurface.CylinderSide, centre, axis, cylinder.Radius, half));
                    output.Add(new(owner, id + 1, OracleSurface.CylinderTop, centre, axis, cylinder.Radius, half));
                    output.Add(new(owner, id + 2, OracleSurface.CylinderBottom, centre, axis, cylinder.Radius, half));
                    break;
            }
        }
    }

    static OracleVector Double(V point) => new(SupportFootprintExactOracle.AsDouble(point.X),
        SupportFootprintExactOracle.AsDouble(point.Y), SupportFootprintExactOracle.AsDouble(point.Z));
}
