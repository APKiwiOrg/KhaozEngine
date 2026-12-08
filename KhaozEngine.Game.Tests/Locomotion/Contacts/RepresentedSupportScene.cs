using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;
using static KhaozEngine.Tests.Physics.InstalledPoseOracle;

namespace KhaozEngine.Tests.Locomotion.Contacts;

internal sealed partial class RepresentedSupportScene
{
    internal IReadOnlyList<OracleFace> Faces { get; }
    internal IReadOnlyList<OracleTangent> Tangents { get; }
    internal AuthoredSupportAddresses Addresses { get; }
    internal bool SortedEdges { get; }
    internal bool IsMesh { get; }

    /// <summary>Why this capture cannot stand for the authored shape, or null when geometry authenticates it.</summary>
    internal string? Fault { get; }

    RepresentedSupportScene(PhysicsShape authored, Pose pose, IReadOnlyList<OracleFace> faces,
        IReadOnlyList<OracleTangent> tangents, bool sortedEdges = false, string? fault = null)
    {
        Faces = faces;
        Tangents = tangents;
        SortedEdges = sortedEdges;
        IsMesh = authored is TriangleMeshShape;
        Addresses = new(authored, pose, this);
        if (authored is BoxShape or ConvexHullShape && !Closed(faces)) fault ??= "represented faces do not close a solid";
        Fault = fault ?? Addresses.Fault;
    }

    /// <summary>A scene over supplied geometry, so a control can relabel slots without touching positions.</summary>
    internal static RepresentedSupportScene FromGeometry(PhysicsShape authored, Pose pose,
        IReadOnlyList<OracleFace> faces, IReadOnlyList<OracleTangent> tangents) => new(authored, pose, faces, tangents);

    /// <summary>Replaces exported hull corner IDs with the authored points their positions reach and faults any disagreement.</summary>
    internal static RepresentedSupportScene FromJoltHull(ConvexHullShape authored, Pose pose,
        IReadOnlyList<OracleFace> exported)
    {
        V[] source = AuthoredGeometryMatch.WorldPoints(authored, pose);
        int[][] corners = exported.Select(face => SupportFootprintExactOracle.Vertices(face)
            .Select(point => AuthoredGeometryMatch.Nearest(point, source)).ToArray()).ToArray();
        string? fault = null;
        for (int i = 0; i < exported.Count; i++)
            if (!corners[i].SequenceEqual(exported[i].CornerSlots!))
                fault ??= $"exported corner IDs of face {exported[i].ElementId} differ from the authored points at their positions";
        int[] ranked = Enumerable.Range(0, exported.Count).ToArray();
        int[][] keys = corners.Select(loop => loop.Order().ToArray()).ToArray();
        Array.Sort(ranked, (a, b) => keys[a].AsSpan().SequenceCompareTo(keys[b]));
        for (int rank = 0; rank < ranked.Length; rank++)
            if (exported[ranked[rank]].ElementId != rank)
                fault ??= $"face slot {exported[ranked[rank]].ElementId} does not rank its authored corners";
        return new(authored, pose, exported.Select((face, i) => face with { CornerSlots = corners[i] }).ToArray(), [],
            sortedEdges: true, fault);
    }

    static bool Closed(IReadOnlyList<OracleFace> faces)
    {
        var directed = new HashSet<(V, V)>();
        foreach (var face in faces)
        {
            V[] loop = SupportFootprintExactOracle.Vertices(face);
            for (int i = 0; i < loop.Length; i++)
                if (!directed.Add((loop[i], loop[(i + 1) % loop.Length]))) return false;
        }
        return directed.Count > 0 && directed.All(edge => directed.Contains((edge.Item2, edge.Item1)));
    }

    internal double Displacement(AuthoredSupportScene source)
    {
        if (Faces.Count > 0)
        {
            var a = source.Faces.SelectMany(face => face.Vertices).Distinct().ToArray();
            var b = Faces.SelectMany(face => face.Vertices).Distinct().ToArray();
            return Math.Max(Directed(a, b), Directed(b, a));
        }
        double maximum = 0;
        foreach (var represented in Tangents)
            maximum = Math.Max(maximum, source.Tangents.Where(tangent => tangent.Surface == represented.Surface)
                .Select(original => Apart(original, represented)).DefaultIfEmpty(double.PositiveInfinity).Min());
        return maximum;

        static double Directed(OracleVector[] from, OracleVector[] to) =>
            from.Max(point => to.Min(other => (point - other).Length));

        static double Apart(OracleTangent original, OracleTangent represented)
        {
            double apart = 0;
            for (int end = -1; end <= 1; end++)
            {
                var a = original.Centre + original.Axis * (end * original.HalfLength);
                var b = represented.Centre + represented.Axis * (end * represented.HalfLength);
                apart = Math.Max(apart, (a - b).Length + Math.Abs(original.Radius - represented.Radius));
            }
            return apart;
        }
    }
}
