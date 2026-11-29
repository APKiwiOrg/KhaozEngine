using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

internal sealed partial class JoltPhysicsWorld
{
    private readonly record struct ConstraintOwner(ulong Token, DynamicBodyHandle? A, DynamicBodyHandle? B, bool Driven);

    private readonly Dictionary<int, ConstraintOwner> _constraints = [];
    private int _nextConstraintId = 1;

    public ConstraintHandle AddConstraint(in ConstraintDescription description)
    {
        using var write = _gate.EnterWrite();
        RequireLive();
        if (description.A.IsWorldAnchor && description.B.IsWorldAnchor)
            throw new ArgumentException("A constraint requires a body attachment.", nameof(description));

        var kind = description.Kind switch
        {
            ConstraintKind.BallSocket => khaoz_constraint_kind.KHAOZ_CONSTRAINT_BALL_SOCKET,
            ConstraintKind.Hinge => khaoz_constraint_kind.KHAOZ_CONSTRAINT_HINGE,
            ConstraintKind.Slider => khaoz_constraint_kind.KHAOZ_CONSTRAINT_SLIDER,
            ConstraintKind.Distance => khaoz_constraint_kind.KHAOZ_CONSTRAINT_DISTANCE,
            ConstraintKind.Weld => khaoz_constraint_kind.KHAOZ_CONSTRAINT_WELD,
            _ => throw new NotSupportedException("This constraint kind is unsupported."),
        };
        var drive = description.Motor switch
        {
            ConstraintMotor.None => khaoz_constraint_drive.KHAOZ_DRIVE_NONE,
            ConstraintMotor.HingeVelocity when description.Kind == ConstraintKind.Hinge
                => khaoz_constraint_drive.KHAOZ_DRIVE_HINGE_VELOCITY,
            ConstraintMotor.HingeAngle when description.Kind == ConstraintKind.Hinge
                => khaoz_constraint_drive.KHAOZ_DRIVE_HINGE_ANGLE,
            ConstraintMotor.SliderVelocity when description.Kind == ConstraintKind.Slider
                => khaoz_constraint_drive.KHAOZ_DRIVE_SLIDER_VELOCITY,
            ConstraintMotor.SliderPosition when description.Kind == ConstraintKind.Slider
                => khaoz_constraint_drive.KHAOZ_DRIVE_SLIDER_POSITION,
            ConstraintMotor.DistanceLength when description.Kind == ConstraintKind.Distance
                => khaoz_constraint_drive.KHAOZ_DRIVE_DISTANCE_LENGTH,
            _ => throw new ArgumentException("The drive must match the constraint kind.", nameof(description)),
        };
        var limits = description.Kind switch
        {
            ConstraintKind.Hinge => (description.MinAngle, description.MaxAngle),
            ConstraintKind.Slider => (description.MinOffset, description.MaxOffset),
            ConstraintKind.Distance => (description.MinDistance, description.MaxDistance),
            _ => (0f, 0f),
        };

        int id = _nextConstraintId;
        int next = checked(id + 1);
        _constraints.EnsureCapacity(_constraints.Count + 1);
        var payload = new khaoz_constraint_desc
        {
            logical_id = (ulong)id,
            a = ConstraintEnd(description.A, description.AnchorA, description.AxisA),
            b = ConstraintEnd(description.B, description.AnchorB, description.AxisB),
            kind = (uint)kind,
            has_angular_limit = description.HasAngularLimit ? 1u : 0u,
            minimum = limits.Item1,
            maximum = limits.Item2,
            stiffness = description.Stiffness,
            damping_ratio = description.DampingRatio,
            drive = (uint)drive,
            target = description.MotorTarget,
            max_speed = description.MotorMaxSpeed,
            max_force = description.MotorMaxForce,
        };

        ulong token = ApplyDynamics(khaoz_dynamics_operation_tag.KHAOZ_OP_ADD_CONSTRAINT, payload).token;
        _constraints.Add(id, new ConstraintOwner(token, description.A.Body, description.B.Body,
            drive != khaoz_constraint_drive.KHAOZ_DRIVE_NONE));
        _nextConstraintId = next;
        return new ConstraintHandle(id);
    }

    public void RemoveConstraint(ConstraintHandle handle)
    {
        using var write = _gate.EnterWrite();
        RequireLive();
        if (!_constraints.TryGetValue(handle.Value, out ConstraintOwner entry))
            return;

        ApplyDynamics(khaoz_dynamics_operation_tag.KHAOZ_OP_REMOVE_CONSTRAINT,
            new khaoz_reference { token = entry.Token });
        _constraints.Remove(handle.Value);
    }

    public void SetConstraintTarget(ConstraintHandle handle, float target)
    {
        using var write = _gate.EnterWrite();
        RequireLive();
        if (!_constraints.TryGetValue(handle.Value, out ConstraintOwner entry) || !entry.Driven)
            throw new ArgumentException("The constraint handle must identify a live driven joint.", nameof(handle));

        ApplyDynamics(khaoz_dynamics_operation_tag.KHAOZ_OP_SET_CONSTRAINT_TARGET, new khaoz_constraint_target
        {
            constraint = new khaoz_reference { token = entry.Token },
            target = target,
        });
    }

    private khaoz_constraint_end ConstraintEnd(ConstraintAttachment attachment, Vector3 anchor,
        Vector3 axis) => new()
    {
        body = attachment.Body is DynamicBodyHandle handle ? RequireDynamic(handle) : 0,
        world_pose = PhysicsBatch.Pose(attachment.WorldAnchor),
        anchor = PhysicsBatch.Vector(anchor),
        axis = PhysicsBatch.Vector(axis),
    };
}
