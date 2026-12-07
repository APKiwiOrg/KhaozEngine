using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;

namespace KhaozEngine.Movement;

/// <summary>The world state and registration a read authenticated, held without keeping either alive.</summary>
internal sealed class DescentRepresentationWitness(IPhysicsQueryLease lease, OrdinaryMovementRegistration registration)
{
    readonly WeakReference<OrdinaryMovementRegistration> _registration = new(registration);
    readonly long _generation = lease.GeometryGeneration;
    readonly Vector3 _origin = lease.Origin;

    internal bool Matches(in MovementRepresentationStamp stamp) =>
        stamp.GeometryGeneration == _generation && stamp.Origin == _origin &&
        _registration.TryGetTarget(out var bound) && ReferenceEquals(bound, stamp.Registration) &&
        ReferenceEquals(bound.SourceWorld, stamp.World);
}
