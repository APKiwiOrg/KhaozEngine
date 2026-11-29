using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using BepuMesh = BepuPhysics.Collidables.Mesh;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;
using Compound = BepuPhysics.Collidables.Compound;
using ConvexHull = BepuPhysics.Collidables.ConvexHull;

namespace KhaozEngine.Tests.Locomotion.Contacts;

internal sealed class SupportFeatureCorrespondence
{
    readonly Dictionary<int, int> _compatibility = [];
    bool _mapped;

    internal static SupportFeatureCorrespondence Capture(SupportEquivalenceQueryAnchors.Scene scene)
    {
        var result = new SupportFeatureCorrespondence();
        var (control, candidate) = scene.AuthoredShape switch
        {
            ConvexHullShape hull => (ControlAddresses(scene, hull.Points), CandidateAddresses(scene)),
            TriangleMeshShape => MeshAddresses(scene),
            _ => (Array.Empty<string>(), Array.Empty<string>()),
        };
        result._mapped = candidate.Length != 0;
        var legacy = control.Select((address, slot) => (address, slot)).ToDictionary(row => row.address, row => row.slot);
        for (int feature = 0; feature < candidate.Length; feature++)
            if (legacy.TryGetValue(candidate[feature], out int slot))
                result._compatibility.Add(feature, slot);
        return result;
    }

    internal int CompatibilityId(int authoredFeature) => _mapped
        ? _compatibility.GetValueOrDefault(authoredFeature, ~authoredFeature) : authoredFeature;

    static string[] ControlAddresses(SupportEquivalenceQueryAnchors.Scene scene, Vector3[] authored)
    {
        var simulation = scene.Control.SimulationForTests;
        var index = simulation.Statics[0].Shape;
        ref Compound compound = ref simulation.Shapes.GetShape<Compound>(index.Index);
        var leaf = compound.Children[0];
        ref ConvexHull hull = ref simulation.Shapes.GetShape<ConvexHull>(leaf.ShapeIndex.Index);
        var faces = new int[hull.FaceToVertexIndicesStart.Length][];
        var ids = new Dictionary<(int, int), int>();
        var vertices = new List<int>();
        for (int face = 0; face < faces.Length; face++)
        {
            hull.GetVertexIndicesForFace(face, out var indices);
            faces[face] = new int[indices.Length];
            for (int i = 0; i < indices.Length; i++)
            {
                var vertex = indices[i];
                var key = ((int)vertex.BundleIndex, (int)vertex.InnerIndex);
                if (!ids.TryGetValue(key, out int address))
                {
                    hull.GetPoint(vertex, out Vector3 local);
                    Vector3 offset = leaf.LocalPose.Position;
                    address = FindAuthoredPoint(authored, local, offset);
                    Assert.DoesNotContain(address, vertices);
                    ids.Add(key, address);
                    vertices.Add(address);
                }
                faces[face][i] = address;
            }
        }
        return Addresses(faces, vertices, canonicalEdges: false);
    }

    static string[] CandidateAddresses(SupportEquivalenceQueryAnchors.Scene scene)
    {
        var world = (JoltPhysicsWorld)scene.Receiver;
        ulong shape = world.InstalledStatics[scene.CandidateHandle!.Value.Value].shape;
        var faces = world.CopyShapeFaces(shape);
        var vertices = world.CopyShapeVertices(shape);
        var loops = new int[faces.Length][];
        foreach (var face in faces)
        {
            int first = checked((int)face.first_vertex), count = checked((int)face.vertex_count);
            var loop = loops[face.feature_id] = new int[count];
            for (int i = 0; i < count; i++)
                loop[i] = checked((int)vertices[first + i].feature_id);
        }
        return Addresses(loops, loops.SelectMany(loop => loop).Distinct().Order(), canonicalEdges: true);
    }

    static (string[] Control, string[] Candidate) MeshAddresses(SupportEquivalenceQueryAnchors.Scene scene)
    {
        var sim = scene.Control.SimulationForTests;
        ref var control = ref sim.Shapes.GetShape<BepuMesh>(sim.Statics[0].Shape.Index);
        var controlCorners = new Vector3[control.Triangles.Length][];
        for (int i = 0; i < controlCorners.Length; i++)
        {
            var t = control.Triangles[i];
            controlCorners[i] = [t.A, t.B, t.C];
        }
        var world = (JoltPhysicsWorld)scene.Receiver;
        ulong shape = world.InstalledStatics[scene.CandidateHandle!.Value.Value].shape;
        var triangles = world.CopyShapeTriangles(shape);
        Assert.Equal(controlCorners.Length, triangles.Length);
        var candidateCorners = new Vector3[triangles.Length][];
        foreach (var triangle in triangles)
            candidateCorners[triangle.feature_id] =
                [new(triangle.a.x, triangle.a.y, triangle.a.z), new(triangle.b.x, triangle.b.y, triangle.b.z),
                 new(triangle.c.x, triangle.c.y, triangle.c.z)];
        return (MeshFeatureAddresses(controlCorners), MeshFeatureAddresses(candidateCorners));
    }

    static string[] MeshFeatureAddresses(Vector3[][] corners)
    {
        var represented = new Dictionary<Vector3, int>();
        var incidence = new List<List<int>>();
        var faces = new int[corners.Length][];
        for (int face = 0; face < corners.Length; face++)
        {
            faces[face] = new int[3];
            for (int corner = 0; corner < 3; corner++)
            {
                var point = corners[face][corner];
                if (!represented.TryGetValue(point, out int vertex))
                {
                    vertex = incidence.Count;
                    represented.Add(point, vertex);
                    incidence.Add([]);
                }
                faces[face][corner] = vertex;
                incidence[vertex].Add(face * 3 + corner);
            }
        }

        var vertices = incidence.Select(addresses => string.Join(",", addresses)).ToArray();
        var edges = new List<string>();
        var seen = new HashSet<string>();
        foreach (int[] face in faces)
            for (int corner = 0; corner < 3; corner++)
            {
                int a = face[corner], b = face[(corner + 1) % 3];
                string[] ends = [vertices[a], vertices[b]];
                Array.Sort(ends, StringComparer.Ordinal);
                string edge = "edge/" + string.Join("/", ends);
                if (seen.Add(edge)) edges.Add(edge);
            }

        return [.. Enumerable.Range(0, faces.Length).Select(face => $"face/{face}"), .. edges,
            .. vertices.Select(vertex => "vertex/" + vertex)];
    }

    static string[] Addresses(int[][] faces, IEnumerable<int> vertices, bool canonicalEdges)
    {
        var edges = new List<(int A, int B)>();
        var seen = new HashSet<(int, int)>();
        foreach (int[] face in faces)
            for (int i = 0; i < face.Length; i++)
            {
                int a = face[i], b = face[(i + 1) % face.Length];
                var edge = (Math.Min(a, b), Math.Max(a, b));
                if (seen.Add(edge)) edges.Add(edge);
            }
        if (canonicalEdges) edges.Sort();
        return [.. faces.Select(face => "face/" + string.Join("/", face.Order())),
            .. edges.Select(edge => $"edge/{edge.A}/{edge.B}"), .. vertices.Select(vertex => $"vertex/{vertex}")];
    }

    static int FindAuthoredPoint(Vector3[] authored, Vector3 centred, Vector3 offset)
    {
        var matches = Enumerable.Range(0, authored.Length).Where(i =>
            Component(authored[i].X, centred.X, offset.X) &&
            Component(authored[i].Y, centred.Y, offset.Y) &&
            Component(authored[i].Z, centred.Z, offset.Z));
        return Assert.Single(matches);

        static bool Component(float authored, float centred, float offset)
        {
            double value = (double)authored - offset;
            double lower = ((double)MathF.BitDecrement(centred) + centred) * 0.5;
            double upper = ((double)MathF.BitIncrement(centred) + centred) * 0.5;
            return value >= lower && value <= upper;
        }
    }
}
