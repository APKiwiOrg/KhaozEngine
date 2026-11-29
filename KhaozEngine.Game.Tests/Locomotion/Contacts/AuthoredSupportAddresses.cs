using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;

namespace KhaozEngine.Tests.Locomotion.Contacts;

internal sealed class AuthoredSupportAddresses
{
    sealed record Patch(int Address, V[] Positions, int[] Corners, int[] Edges);

    readonly Dictionary<int, Patch> _patches = [];
    readonly Dictionary<(StaticHandle Owner, int Slot, SupportElementKind Kind), int> _members = [];

    internal AuthoredSupportAddresses(PhysicsShape shape, RepresentedSupportScene represented)
    {
        var source = new AuthoredSupportScene(shape, Pose.Identity);
        if (shape is TriangleMeshShape mesh) ReadMesh(mesh, represented.Faces);
        else if (source.Faces.Count > 0) ReadSolid(shape, source.Faces, represented.Faces);
        foreach (var face in represented.Faces)
            _members.Add((face.Static, face.ElementId, SupportElementKind.Polygon), _patches[face.ElementId].Address);
        foreach (var part in represented.Tangents)
        {
            var authored = source.Tangents.Single(t => t.ElementId == part.ElementId && t.Surface == part.Surface);
            _members.Add((part.Static, part.ElementId, SupportElementKind.Tangent), authored.ElementId);
        }
    }

    internal bool Matches(SupportElement member) =>
        _members.TryGetValue((member.Static, member.ElementId, member.Kind), out int expected) &&
        expected == member.AuthoredElementId;

    internal int Face(int slot) => _patches[slot].Address;

    internal int Witness(int face, V point)
    {
        var patch = _patches[face];
        for (int i = 0; i < patch.Positions.Length; i++)
        {
            V a = patch.Positions[i], b = patch.Positions[(i + 1) % patch.Positions.Length];
            if (a == point) return patch.Corners[i];
            if (V.Cross(point - a, b - a).LengthSquared == R.Zero && V.Dot(point - a, point - b) < R.Zero)
                return patch.Edges[i];
        }
        return patch.Address;
    }

    void ReadMesh(TriangleMeshShape mesh, IReadOnlyList<OracleFace> faces)
    {
        const int triangleLimit = 65536;
        var corners = new Dictionary<Vector3, int>();
        var edges = new Dictionary<(int, int), int>();
        for (int i = 0; i < mesh.Indices.Length; i++)
            corners.TryAdd(mesh.Vertices[mesh.Indices[i]], i);
        int Corner(int i) => corners[mesh.Vertices[mesh.Indices[i]]];
        (int, int) Edge(int a, int b) => (Math.Min(Corner(a), Corner(b)), Math.Max(Corner(a), Corner(b)));
        for (int i = 0; i < mesh.Indices.Length; i++)
            edges.TryAdd(Edge(i, i % 3 == 2 ? i - 2 : i + 1), i);
        foreach (var face in faces)
        {
            int first = face.ElementId * 3;
            int[] loop = [first, first + 2, first + 1];
            _patches.Add(face.ElementId, new(face.ElementId, SupportFootprintExactOracle.Vertices(face),
                loop.Select(i => 4 * triangleLimit + Corner(i)).ToArray(),
                loop.Select((i, j) => triangleLimit + edges[Edge(i, loop[(j + 1) % 3])]).ToArray()));
        }
    }

    void ReadSolid(PhysicsShape shape, IReadOnlyList<OracleFace> source, IReadOnlyList<OracleFace> represented)
    {
        var slots = new RepresentedFeatureSlots(source, mesh: false, sortedEdges: shape is ConvexHullShape);
        var boundaries = source.Select(SupportFootprintExactOracle.Vertices).ToArray();
        var sourceCorners = source.SelectMany(f => f.CornerSlots!.Zip(SupportFootprintExactOracle.Vertices(f)))
            .Distinct().ToDictionary(row => row.First, row => row.Second);
        foreach (var face in represented)
        {
            V?[] points = face.SourcePoints ?? face.CornerSlots!.Select(SourcePoint).ToArray();
            var corners = points.Select(p => Address([p])).ToArray();
            var edges = points.Select((p, i) => Address([p, points[(i + 1) % points.Length]])).ToArray();
            _patches.Add(face.ElementId, new(Address(points), SupportFootprintExactOracle.Vertices(face), corners, edges));
        }

        V? SourcePoint(int index)
        {
            if (sourceCorners.TryGetValue(index, out var point)) return point;
            return shape is ConvexHullShape hull && (uint)index < hull.Points.Length ? V.From(hull.Points[index]) : null;
        }

        int Address(V?[] corners)
        {
            if (corners.Any(p => !p.HasValue)) return -1;
            var points = corners.Select(p => p!.Value).ToArray();
            for (int i = 0; i < boundaries.Length; i++)
            {
                V[] loop = boundaries[i];
                V n = SupportFootprintExactOracle.Normal(loop);
                if (points.All(p => Contains(loop, n, p)))
                    return slots.Identify(points.Aggregate(V.Zero, (sum, p) => sum + p) / R.From(points.Length), i).Slot;
            }
            return -1;
        }
    }

    static bool Contains(V[] loop, V normal, V point)
    {
        if (V.Dot(normal, point - loop[0]) != R.Zero) return false;
        for (int i = 0; i < loop.Length; i++)
            if (V.Dot(normal, V.Cross(loop[(i + 1) % loop.Length] - loop[i], point - loop[i])) < R.Zero) return false;
        return true;
    }
}
