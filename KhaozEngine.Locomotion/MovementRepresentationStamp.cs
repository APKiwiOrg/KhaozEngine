using System;
using System.Numerics;
using KhaozEngine.Physics;

namespace KhaozEngine.Locomotion;

/// <summary>The world, mutation generation and origin one read of installed geometry described.</summary>
internal readonly record struct MovementRepresentationStamp(IPhysicsWorld World, long GeometryGeneration, Vector3 Origin)
{
    internal MovementRepresentationStamp(IPhysicsQueryLease lease) : this(lease.SourceWorld, lease.GeometryGeneration, lease.Origin) { }
    public bool Equals(MovementRepresentationStamp other) => ReferenceEquals(World, other.World) &&
        GeometryGeneration == other.GeometryGeneration && Origin == other.Origin;
    public override int GetHashCode() => HashCode.Combine(GeometryGeneration, Origin);
}

public sealed partial class MovementQueryLease
{
    internal MovementRepresentationStamp RepresentationStamp => new(_physics);

    internal bool RepresentationMayDrift => _physics.SourceWorld is IPhysicsStaticEvidence { MayDriftFromAuthored: true };
}
