using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;

namespace KhaozEngine.Movement;

/// <summary>The world, generation and origin a capture read its represented geometry under, held without keeping the world alive.</summary>
internal sealed class DescentRepresentationWitness(IPhysicsQueryLease lease)
{
    readonly WeakReference<IPhysicsWorld> _world = new(lease.SourceWorld);
    readonly long _generation = lease.GeometryGeneration;
    readonly Vector3 _origin = lease.Origin;

    internal bool Matches(in MovementRepresentationStamp stamp) =>
        stamp.GeometryGeneration == _generation && stamp.Origin == _origin &&
        _world.TryGetTarget(out var world) && ReferenceEquals(world, stamp.World);
}
