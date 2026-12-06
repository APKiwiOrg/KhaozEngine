using System;
using System.Numerics;
using KhaozEngine.Physics;

namespace KhaozEngine.Locomotion;

/// <summary>The world, mutation generation, origin and registration one read of installed geometry described.</summary>
internal readonly record struct MovementRepresentationStamp(IPhysicsWorld World, long GeometryGeneration, Vector3 Origin,
    OrdinaryMovementRegistration? Registration)
{
    internal MovementRepresentationStamp(IPhysicsQueryLease lease, OrdinaryMovementRegistration? registration)
        : this(lease.SourceWorld, lease.GeometryGeneration, lease.Origin, registration) { }
    public bool Equals(MovementRepresentationStamp other) => ReferenceEquals(World, other.World) &&
        GeometryGeneration == other.GeometryGeneration && Origin == other.Origin && ReferenceEquals(Registration, other.Registration);
    public override int GetHashCode() => HashCode.Combine(GeometryGeneration, Origin, Registration);
}

public sealed partial class MovementQueryLease
{
    internal MovementRepresentationStamp RepresentationStamp => new(_physics, (_pin as OrdinaryMovementEnvironmentPin)?.Registration);

    internal bool RepresentationMayDrift => _physics.SourceWorld is IPhysicsStaticEvidence { MayDriftFromAuthored: true };
}
