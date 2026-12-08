using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace KhaozEngine.Physics.Geometry;

internal sealed class PhysicsEvidenceSnapshot
{
    AdmittedColliderLeaf[] _leaves;
    int _count;
    PhysicsSweepEligibility? _sweepEligibility;

    PhysicsEvidenceSnapshot(long generation, AdmittedColliderLeaf[] leaves, IPhysicsWorld? sourceWorld = null,
        bool indexAuthoredBounds = false)
    {
        SourceWorld = sourceWorld;
        Generation = generation;
        _leaves = leaves;
        _count = leaves.Length;
        Index = new(this, indexAuthoredBounds);
    }

    internal IPhysicsWorld? SourceWorld { get; }
    internal long Generation { get; private set; }
    internal PhysicsCandidateIndex Index { get; }
    internal PhysicsSweepEligibility? SweepEligibility => _sweepEligibility;
    internal ReadOnlySpan<AdmittedColliderLeaf> Leaves => _leaves.AsSpan(0, _count);

    internal static PhysicsEvidenceSnapshot CreateStaging(IPhysicsWorld sourceWorld) => new(0, [], sourceWorld, indexAuthoredBounds: true);

    internal void Reserve(int count)
    {
        Index.Reserve(count);
        (_sweepEligibility ??= new()).Reserve(count);
        if (_leaves.Length < count)
            Array.Resize(ref _leaves, count);
    }

    internal Span<AdmittedColliderLeaf> Stage(long generation, int count)
    {
        Reserve(count);
        _sweepEligibility?.Invalidate();
        if (count < _count)
            _leaves.AsSpan(count, _count - count).Clear();
        Generation = generation;
        _count = count;
        return _leaves.AsSpan(0, count);
    }

    internal void Release()
    {
        Index.Release();
        _sweepEligibility = null;
        _leaves = [];
        _count = 0;
        Generation = 0;
    }

    internal void Prepare(PhysicsEvidenceSnapshot prior)
    {
        Index.Prepare(prior.Index);
        PrepareSweepEligibility();
    }

    private void PrepareSweepEligibility() => (_sweepEligibility ??= new()).Prepare(Leaves);

    internal void SortStagedLeaves() => _leaves.AsSpan(0, _count).Sort(ByInstalledKey);

    static readonly Comparison<AdmittedColliderLeaf> ByInstalledKey = static (a, b) =>
        a.LogicalBodyId == b.LogicalBodyId
            ? a.LeafId.CompareTo(b.LeafId) : a.LogicalBodyId.CompareTo(b.LogicalBodyId);

    internal static bool TryAdmitPlacement(in InstalledColliderLeaf leaf, in AdmittedColliderLeaf prior,
        out AdmittedColliderLeaf admitted)
    {
        admitted = default;
        if (!leaf.Bounds.IsValid || !float.IsFinite(leaf.ErrorMetres) || leaf.ErrorMetres < 0) return false;
        if (prior.Represented is { } owned)
            admitted = new(leaf, owned, prior.OwnedFeatureIds);
        else
        {
            if (!TryOwnShape(leaf, out var shape)) return false;
            admitted = new(leaf, shape);
            if (!ValidateFeatureIds(admitted)) return false;
        }
        return ValidateCurvedSource(admitted) && PhysicsRepresentedBounds.Encloses(admitted);
    }

    internal static bool TryCreate(long generation, ReadOnlySpan<InstalledColliderLeaf> leaves,
        ReadOnlySpan<ColliderLeafKey> installManifest, [NotNullWhen(true)] out PhysicsEvidenceSnapshot? snapshot,
        IPhysicsWorld? sourceWorld = null)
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
        var installed = new AdmittedColliderLeaf[leaves.Length];
        var staticMeshFamilies = new Dictionary<int, bool>();
        for (int i = 0; i < leaves.Length; i++)
        {
            InstalledColliderLeaf leaf = leaves[i];
            if (!expected.Remove(leaf.Key) || !leaf.Bounds.IsValid || !float.IsFinite(leaf.ErrorMetres) ||
                leaf.ErrorMetres < 0 || !TryOwnShape(leaf, out var shape)) return false;

            bool mesh = shape is SnapshotMeshShape;
            // Mesh and convex support use different element strides and must not share a static identity.
            if (!leaf.Dynamic && !staticMeshFamilies.TryAdd(leaf.LogicalBodyId, mesh) &&
                staticMeshFamilies[leaf.LogicalBodyId] != mesh) return false;

            var admitted = new AdmittedColliderLeaf(leaf, shape);
            if (!ValidateFeatureIds(admitted) || !ValidateCurvedSource(admitted) ||
                !PhysicsRepresentedBounds.Encloses(admitted)) return false;
            installed[i] = admitted;
        }
        snapshot = new(generation, installed, sourceWorld);
        snapshot.PrepareSweepEligibility();
        return true;
    }

    static bool ValidateCurvedSource(in AdmittedColliderLeaf leaf)
    {
        if (!leaf.Certified || leaf.Represented is not (SphereShape or CapsuleShape or CylinderShape)) return true;
        if (!PhysicsLeafGeometry.TryMap(leaf, out var map) ||
            !SupportCurvedGeometry.RepresentedColumn(map.Y, map.RepresentedY, out _)) return false;

        return leaf.Represented is not CylinderShape || leaf.SweepError is not null ||
            (map.X.SameExact(map.RepresentedX) && map.Y.SameExact(map.RepresentedY) &&
                map.Z.SameExact(map.RepresentedZ));
    }

    static bool TryOwnShape(in InstalledColliderLeaf leaf, [NotNullWhen(true)] out PhysicsShape? shape)
    {
        shape = null;
        if (!TryCopyFaces(leaf, out var faces)) return false;
        shape = leaf.Represented switch
        {
            ConvexHullShape hull => new SnapshotHullShape(hull.Points, faces),
            TriangleMeshShape mesh => new SnapshotMeshShape(mesh.Vertices, mesh.Indices),
            BoxShape or SphereShape or CapsuleShape or CylinderShape => leaf.Represented,
            _ => null
        };
        return shape is not null;
    }

    static bool ValidateFeatureIds(in AdmittedColliderLeaf leaf)
    {
        int stride = leaf.Represented is SnapshotMeshShape ? CapsuleFeatureMesh.MaximumTriangles : SupportPolygons.FaceStride;
        if (leaf.LeafId > (int.MaxValue - stride + 1) / stride) return false;
        if (leaf.AuthoredFeatureIds.IsEmpty) return true;
        int count = leaf.Represented switch
        {
            BoxShape => CapsuleFeatureTopology.BoxFaces.Length,
            SnapshotHullShape hull => hull.FaceCount,
            SnapshotMeshShape mesh => mesh.Indices.Length / 3,
            SphereShape or CapsuleShape => 1,
            CylinderShape => 3,
            _ => 0
        };
        if (leaf.AuthoredFeatureIds.Length != count) return false;
        var unique = new HashSet<int>();
        foreach (int id in leaf.AuthoredFeatureIds)
            if ((uint)id >= (uint)stride || !unique.Add(id)) return false;
        return true;
    }

    static bool TryCopyFaces(in InstalledColliderLeaf leaf, out int[][]? faces)
    {
        faces = null;
        if (leaf.HullFaces is not { } source) return true;
        if (leaf.Represented is not ConvexHullShape { Points: { } points } || source.Length is < 4 or > CapsuleFeatureTopology.MaximumFaces)
            return false;
        faces = new int[source.Length][];
        int entries = 0;
        for (int i = 0; i < source.Length; i++)
        {
            if (source[i] is not { Length: >= 3 } face || face.Length > CapsuleFeatureTopology.MaximumFaceEntries - entries)
                return false;
            entries += face.Length;
            int[] owned = (int[])face.Clone();
            foreach (int index in owned)
                if ((uint)index >= (uint)points.Length) return false;
            faces[i] = owned;
        }
        return true;
    }
}
