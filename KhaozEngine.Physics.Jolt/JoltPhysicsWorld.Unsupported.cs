using System;
using System.Numerics;

namespace KhaozEngine.Physics.Jolt;

public sealed partial class JoltPhysicsWorld
{
    DynamicBodyHandle IPhysicsWorld.AddDynamic(PhysicsShape shape, Pose pose, DynamicBodyDescription body,
        PhysicsMaterial? material) => throw Unsupported();

    void IPhysicsWorld.RemoveDynamic(DynamicBodyHandle handle) => throw Unsupported();
    Pose IPhysicsWorld.GetDynamicPose(DynamicBodyHandle handle) => throw Unsupported();
    void IPhysicsWorld.GetDynamicVelocity(DynamicBodyHandle handle, out Vector3 linear, out Vector3 angular)
        => throw Unsupported();

    void IPhysicsWorld.SetDynamicVelocity(DynamicBodyHandle handle, Vector3 linear, Vector3 angular)
        => throw Unsupported();

    bool IPhysicsWorld.IsAwake(DynamicBodyHandle handle) => throw Unsupported();
    ConstraintHandle IPhysicsWorld.AddConstraint(in ConstraintDescription description) => throw Unsupported();
    void IPhysicsWorld.RemoveConstraint(ConstraintHandle handle) => throw Unsupported();
    void IPhysicsWorld.SetConstraintTarget(ConstraintHandle handle, float target) => throw Unsupported();

    bool IPhysicsWorld.Raycast(Vector3 origin, Vector3 direction, float maxDistance, out RayHit hit, QueryFilter filter)
        => throw Unsupported();

    bool IPhysicsWorld.SweepCapsule(CapsuleShape capsule, Pose pose, Vector3 direction, float maxDistance,
        out SweepHit hit, QueryFilter filter) => throw Unsupported();

    bool IPhysicsWorld.ComputePenetration(CapsuleShape capsule, Pose pose, out Vector3 mtv) => throw Unsupported();

    private NotSupportedException Unsupported()
    {
        using var read = _gate.EnterRead();
        RequireLive();
        return new NotSupportedException("The native physics world does not implement this operation.");
    }
}
