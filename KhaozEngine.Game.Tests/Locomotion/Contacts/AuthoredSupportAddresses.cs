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

    /// <summary>Why represented geometry has no one-to-one authored counterpart, or null.</summary>
    internal string? Fault { get; private set; }

    internal AuthoredSupportAddresses(PhysicsShape shape, Pose pose, RepresentedSupportScene represented)
    {
        var local = new AuthoredSupportScene(shape, Pose.Identity);
        var world = new AuthoredSupportScene(shape, pose);
        if (shape is TriangleMeshShape mesh) ReadMesh(mesh, world.Faces, represented.Faces);
        else if (local.Faces.Count > 0) ReadSolid(shape, pose, local.Faces, represented.Faces);
        foreach (var face in represented.Faces)
            if (_patches.TryGetValue(face.ElementId, out var patch))
                _members.Add((face.Static, face.ElementId, SupportElementKind.Polygon), patch.Address);
        var claimed = new HashSet<int>();
        foreach (var part in represented.Tangents)
        {
            var authored = AuthoredGeometryMatch.Tangents(part, world.Tangents);
            if (authored.Length == 1 && claimed.Add(authored[0].ElementId))
                _members.Add((part.Static, part.ElementId, SupportElementKind.Tangent), authored[0].ElementId);
            else Fault ??= $"tangent {part.ElementId} has no single authored surface";
        }
        if (represented.Tangents.Count != world.Tangents.Count) Fault ??= "represented and authored tangent counts differ";
    }

    internal bool Matches(SupportElement member, int authoredAddress) =>
        _members.TryGetValue((member.Static, member.ElementId, member.Kind), out int expected) &&
        expected == authoredAddress;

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

    void ReadMesh(TriangleMeshShape mesh, IReadOnlyList<OracleFace> authored, IReadOnlyList<OracleFace> faces)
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
        V[][] source = authored.Select(SupportFootprintExactOracle.Vertices).ToArray();
        var claimed = new HashSet<int>();
        foreach (var face in faces)
        {
            V[] positions = SupportFootprintExactOracle.Vertices(face);
            var matches = AuthoredGeometryMatch.Triangles(positions, source).ToArray();
            // Coincident authored triangles differ in nothing but their index, so the slot may choose among them.
            int chosen = Math.Max(Array.FindIndex(matches, match => match.Triangle == face.ElementId), 0);
            if (matches.Length == 0 || !claimed.Add(matches[chosen].Triangle))
            {
                Fault ??= $"triangle {face.ElementId} has no single authored triangle";
                continue;
            }
            int first = matches[chosen].Triangle * 3;
            int[] winding = [first, first + 2, first + 1];
            int[] loop = [.. Enumerable.Range(0, 3).Select(corner => winding[(corner + matches[chosen].Rotation) % 3])];
            _patches.Add(face.ElementId, new(matches[chosen].Triangle, positions,
                loop.Select(i => 4 * triangleLimit + Corner(i)).ToArray(),
                loop.Select((i, j) => triangleLimit + edges[Edge(i, loop[(j + 1) % 3])]).ToArray()));
        }
        if (faces.Count != source.Length) Fault ??= "represented and authored triangle counts differ";
    }

    void ReadSolid(PhysicsShape shape, Pose pose, IReadOnlyList<OracleFace> source, IReadOnlyList<OracleFace> represented)
    {
        var slots = new RepresentedFeatureSlots(source, mesh: false, sortedEdges: shape is ConvexHullShape);
        var boundaries = source.Select(SupportFootprintExactOracle.Vertices).ToArray();
        V[] local = AuthoredGeometryMatch.LocalPoints(shape), world = AuthoredGeometryMatch.WorldPoints(shape, pose);
        foreach (var face in represented)
        {
            V?[] points = face.SourcePoints ?? SupportFootprintExactOracle.Vertices(face).Select(Source).ToArray();
            var corners = points.Select(p => Address([p])).ToArray();
            var edges = points.Select((p, i) => Address([p, points[(i + 1) % points.Length]])).ToArray();
            _patches.Add(face.ElementId, new(Address(points), SupportFootprintExactOracle.Vertices(face), corners, edges));
        }

        V? Source(V corner) => AuthoredGeometryMatch.Nearest(corner, world) is int index and >= 0 ? local[index] : null;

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
