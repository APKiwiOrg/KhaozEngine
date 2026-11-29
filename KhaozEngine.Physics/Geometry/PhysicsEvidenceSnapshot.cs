using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal sealed class PhysicsEvidenceSnapshot
{
    readonly InstalledColliderLeaf[] _leaves;

    PhysicsEvidenceSnapshot(long generation, InstalledColliderLeaf[] leaves)
    {
        Generation = generation;
        _leaves = leaves;
        Index = new(this);
    }

    internal long Generation { get; }
    internal PhysicsCandidateIndex Index { get; }
    internal ReadOnlySpan<InstalledColliderLeaf> Leaves => _leaves;

    internal static bool TryCreate(long generation, ReadOnlySpan<InstalledColliderLeaf> leaves,
        ReadOnlySpan<ColliderLeafKey> installManifest, [NotNullWhen(true)] out PhysicsEvidenceSnapshot? snapshot)
    {
        snapshot = null;
        if (generation < 0 || leaves.Length != installManifest.Length) return false;
        var revisions = new Dictionary<(int Body, bool Dynamic), long>();
        var expected = new HashSet<ColliderLeafKey>();
        foreach (ColliderLeafKey key in installManifest)
        {
            if (key.LogicalBodyId < 0 || key.LeafId < 0 || key.ShapeRevision < 0 || !expected.Add(key)) return false;
            var body = (key.LogicalBodyId, key.Dynamic);
            if (!revisions.TryAdd(body, key.ShapeRevision) && revisions[body] != key.ShapeRevision) return false;
        }
        var installed = new InstalledColliderLeaf[leaves.Length];
        for (int i = 0; i < leaves.Length; i++)
        {
            InstalledColliderLeaf leaf = leaves[i];
            if (!expected.Remove(leaf.Key) || !leaf.Bounds.IsValid || !float.IsFinite(leaf.ErrorMetres) ||
                leaf.ErrorMetres < 0 || !PhysicsRepresentedBounds.Encloses(leaf)) return false;
            if (!TryCopyFaces(leaf, out int[][]? faces) || !ValidateFeatureIds(leaf, faces)) return false;
            installed[i] = leaf with
            {
                HullFaces = faces,
                AuthoredFeatureIds = leaf.AuthoredFeatureIds.ToArray(),
                Represented = leaf.Represented switch
                {
                    ConvexHullShape hull => new ConvexHullShape((Vector3[])hull.Points.Clone()),
                    TriangleMeshShape mesh => new TriangleMeshShape((Vector3[])mesh.Vertices.Clone(),
                        (int[])mesh.Indices.Clone()),
                    _ => leaf.Represented
                }
            };
        }
        snapshot = new(generation, installed);
        return true;
    }

    static bool ValidateFeatureIds(in InstalledColliderLeaf leaf, int[][]? faces)
    {
        int stride = leaf.Represented is TriangleMeshShape ? CapsuleFeatureMesh.MaximumTriangles : SupportPolygons.FaceStride;
        if (leaf.LeafId > (int.MaxValue - stride + 1) / stride) return false;
        if (leaf.AuthoredFeatureIds.IsEmpty) return true;
        int count = leaf.Represented switch
        {
            BoxShape => CapsuleFeatureTopology.BoxFaces.Length,
            ConvexHullShape => faces?.Length ?? 0,
            TriangleMeshShape mesh => mesh.Indices.Length / 3,
            SphereShape or CapsuleShape => 1,
            CylinderShape => 3,
            _ => 0
        };
        if (leaf.AuthoredFeatureIds.Length != count) return false;
        var unique = new HashSet<int>();
        foreach (int id in leaf.AuthoredFeatureIds.Span)
            if ((uint)id >= (uint)stride || !unique.Add(id)) return false;
        return true;
    }

    static bool TryCopyFaces(in InstalledColliderLeaf leaf, out int[][]? faces)
    {
        faces = null;
        if (leaf.HullFaces is not { } source) return true;
        if (leaf.Represented is not ConvexHullShape hull || source.Length is < 4 or > CapsuleFeatureTopology.MaximumFaces)
            return false;
        faces = new int[source.Length][];
        int entries = 0;
        for (int i = 0; i < source.Length; i++)
        {
            if (source[i] is not { Length: >= 3 } face || face.Length > CapsuleFeatureTopology.MaximumFaceEntries - entries)
                return false;
            entries += face.Length;
            foreach (int index in face)
                if ((uint)index >= (uint)hull.Points.Length) return false;
            faces[i] = (int[])face.Clone();
        }
        return true;
    }
}
