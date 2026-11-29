using System;
using System.Numerics;

namespace KhaozEngine.Physics.Jolt;

internal sealed partial class JoltPhysicsWorld
{
    public DynamicBodyHandle AddDynamic(PhysicsShape shape, Pose pose, DynamicBodyDescription body, PhysicsMaterial? material = null)
        => throw DynamicsUnavailable(write: true);

    public void RemoveDynamic(DynamicBodyHandle handle)
    {
        using var write = _gate.EnterWrite();
        RequireLive();
    }

    public Pose GetDynamicPose(DynamicBodyHandle handle) => throw DynamicsUnavailable(write: false);

    public void GetDynamicVelocity(DynamicBodyHandle handle, out Vector3 linear, out Vector3 angular)
        => throw DynamicsUnavailable(write: false);

    public void SetDynamicVelocity(DynamicBodyHandle handle, Vector3 linear, Vector3 angular)
        => throw DynamicsUnavailable(write: true);

    public bool IsAwake(DynamicBodyHandle handle) => throw DynamicsUnavailable(write: false);

    public ConstraintHandle AddConstraint(in ConstraintDescription description) => throw DynamicsUnavailable(write: true);

    public void RemoveConstraint(ConstraintHandle handle)
    {
        using var write = _gate.EnterWrite();
        RequireLive();
    }

    public void SetConstraintTarget(ConstraintHandle handle, float target) => throw DynamicsUnavailable(write: true);

    private NotSupportedException DynamicsUnavailable(bool write)
    {
        using var interval = write ? _gate.EnterWrite() : _gate.EnterRead();
        RequireLive();
        return new NotSupportedException("The native spike has no managed dynamics or constraints yet.");
    }
}
