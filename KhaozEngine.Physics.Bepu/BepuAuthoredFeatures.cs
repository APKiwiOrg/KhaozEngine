using System;
using System.Collections.Generic;
using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using KhaozEngine.Physics.FloatSteps;

namespace KhaozEngine.Physics.Bepu;

internal sealed class BepuAuthoredFeatures
{
    readonly Dictionary<TypedIndex, AuthoredHullAddresses?> _hulls = [];
    internal static BepuAuthoredFeatures SourceOrderedMesh { get; } = new() { MeshUsesSourceTriangles = true };
    internal bool MeshUsesSourceTriangles { get; private init; }
    internal bool IsEmpty => _hulls.Count == 0 && !MeshUsesSourceTriangles;

    internal void Register(TypedIndex index, in ConvexHull hull, Vector3[] source, Vector3 centre)
    {
        _hulls.Add(index, null);
        if (hull.FaceToVertexIndicesStart.Length > CapsuleFeatureTopology.MaximumFaces ||
            AuthoredHullInventory.Create(source) is not { } inventory) return;
        var faces = new int[hull.FaceToVertexIndicesStart.Length][];
        var vertices = new List<int>();
        var represented = new List<Vector3>();
        var slots = new Dictionary<(int, int), int>();
        for (int face = 0; face < faces.Length; face++)
        {
            hull.GetVertexIndicesForFace(face, out var loop);
            faces[face] = new int[loop.Length];
            for (int i = 0; i < loop.Length; i++)
            {
                var vertex = loop[i];
                var key = ((int)vertex.BundleIndex, (int)vertex.InnerIndex);
                if (!slots.TryGetValue(key, out int slot))
                {
                    hull.GetPoint(vertex, out Vector3 point);
                    int authored = Find(source, point, centre);
                    slot = vertices.Count;
                    slots.Add(key, slot);
                    vertices.Add(authored);
                    represented.Add(point);
                }
                faces[face][i] = slot;
            }
        }
        _hulls[index] = new(inventory, faces, vertices.ToArray(), represented: represented.ToArray());
    }

    internal void Attach(Simulation simulation, TypedIndex root, CapsuleFeaturePolyhedron leaf)
    {
        TypedIndex shape = root.Type == default(Compound).TypeId
            ? simulation.Shapes.GetShape<Compound>(root.Index).Children[leaf.LeafId].ShapeIndex : root;
        if (!_hulls.TryGetValue(shape, out var topology)) return;
        leaf.AuthoredTopology = topology;
        leaf.AuthoredHullUnresolved = topology is null;
    }

    internal int Face(Simulation simulation, TypedIndex root, int element)
    {
        int leaf = element / SupportPolygons.FaceStride;
        TypedIndex shape = root.Type == default(Compound).TypeId
            ? simulation.Shapes.GetShape<Compound>(root.Index).Children[leaf].ShapeIndex : root;
        if (!_hulls.TryGetValue(shape, out var topology)) return element;
        return SupportPolygons.ElementId(leaf, topology?.Feature(element % SupportPolygons.FaceStride) ?? -1);
    }

    internal IEnumerable<int> HullCompatibility(Simulation simulation, TypedIndex root)
    {
        var shape = root.Type == default(Compound).TypeId
            ? simulation.Shapes.GetShape<Compound>(root.Index).Children[0].ShapeIndex : root;
        return _hulls.TryGetValue(shape, out var addresses) && addresses is not null ? addresses.Features : [];
    }

    static int Find(Vector3[] source, Vector3 centred, Vector3 offset)
    {
        int result = -1;
        for (int i = 0; i < source.Length; i++)
        {
            Vector3 point = source[i];
            if (!Owns(point.X, centred.X, offset.X) ||
                !Owns(point.Y, centred.Y, offset.Y) || !Owns(point.Z, centred.Z, offset.Z)) continue;
            if (result >= 0 && point != source[result]) return -1;
            if (result < 0) result = i;
        }
        return result;
    }

    static bool Owns(float source, float centred, float offset)
    {
        double value = (double)source - offset;
        return value >= ((double)FloatUlp.Down(centred) + centred) * 0.5 &&
            value <= ((double)FloatUlp.Up(centred) + centred) * 0.5;
    }
}
