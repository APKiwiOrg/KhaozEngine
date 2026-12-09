using System;

namespace KhaozEngine.Physics.Geometry;

internal readonly struct AdmittedColliderLeaf(in InstalledColliderLeaf source, PhysicsShape represented,
    int[]? ownedFeatureIds = null)
{
    readonly int[] _authoredFeatureIds = ownedFeatureIds ?? source.AuthoredFeatureIds.ToArray();

    internal ColliderLeafKey Key { get; } = source.Key;
    internal Pose Pose { get; } = source.Pose;
    internal PhysicsAabb Bounds { get; } = source.Bounds;
    internal float ErrorMetres { get; } = source.ErrorMetres;
    internal float AuthoredDriftMetres { get; init; } = source.AuthoredDriftMetres;
    internal bool Certified { get; } = source.Certified;
    internal RepresentedBasis? Basis { get; } = source.Basis;
    internal InstalledPoseOperator? ExactMap { get; } = source.ExactMap;
    internal SweepSourceSample? SweepSample { get; } = source.SweepSample;
    internal SweepSourceError? SweepError { get; } = source.SweepError;
    internal PhysicsShape Represented { get; } = represented;
    internal AuthoredHullAddresses? HullAddresses { get; } = source.HullAddresses;
    internal AuthoredMeshInventory? MeshInventory { get; } = source.MeshInventory;
    internal ReadOnlySpan<int> AuthoredFeatureIds => _authoredFeatureIds;
    internal int[] OwnedFeatureIds => _authoredFeatureIds;
    internal RepresentedSupportFormCache? SupportFormCache { get; init; }
    internal RepresentedContactMesh? ContactMesh { get; init; }
    internal ulong PlacementVersion { get; init; }
    internal RepresentedSupportForm? SupportForm => SupportFormCache?.Get(this);
    internal CapsuleFeaturePolyhedron? CachedSolid => SupportFormCache?.ReadSolid(PlacementVersion);
    internal int LogicalBodyId => Key.LogicalBodyId;
    internal int LeafId => Key.LeafId;
    internal bool Dynamic => Key.Dynamic;
}
