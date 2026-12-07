using System;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal readonly record struct ColliderLeafKey(int LogicalBodyId, int LeafId, long ShapeRevision, bool Dynamic = false);

internal readonly record struct InstalledColliderLeaf(int LogicalBodyId, int LeafId, long ShapeRevision, Pose Pose,
    PhysicsShape Represented, ReadOnlyMemory<int> AuthoredFeatureIds, Vector3 Lower, Vector3 Upper,
    float ErrorMetres, bool Certified)
{
    internal bool Dynamic { get; init; }
    internal float AuthoredDriftMetres { get; init; }
    internal RepresentedBasis? Basis { get; init; }
    internal InstalledPoseOperator? ExactMap { get; init; }
    internal int[][]? HullFaces { get; init; }
    internal AuthoredHullAddresses? HullAddresses { get; init; }
    internal AuthoredMeshInventory? MeshInventory { get; init; }
    internal SweepSourceSample? SweepSample { get; init; }
    internal SweepSourceError? SweepError { get; init; }
    internal ColliderLeafKey Key => new(LogicalBodyId, LeafId, ShapeRevision, Dynamic);
    internal PhysicsAabb Bounds => new(Lower, Upper);
}
