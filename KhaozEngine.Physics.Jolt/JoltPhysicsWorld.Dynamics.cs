using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

internal sealed partial class JoltPhysicsWorld
{
    private readonly Dictionary<int, (khaoz_installed_shape Shape, uint Mobility)> _dynamics = [];
    internal IReadOnlyDictionary<int, (khaoz_installed_shape Shape, uint Mobility)> InstalledDynamics => _dynamics;

    public unsafe DynamicBodyHandle AddDynamic(PhysicsShape shape, Pose pose, DynamicBodyDescription body,
        PhysicsMaterial? material = null)
    {
        using var write = _gate.EnterWrite();
        RequireLive();
        ArgumentNullException.ThrowIfNull(shape);
        if (!float.IsFinite(body.Mass))
            throw new ArgumentOutOfRangeException(nameof(body), "Body mass must be finite.");

        int id = _nextBodyId;
        int next = checked(id + 1);
        long generation = checked(_geometryGeneration + 1);
        _dynamics.EnsureCapacity(_dynamics.Count + 1);
        PhysicsMaterial surface = material ?? PhysicsMaterial.Default;
        var install = new khaoz_body_install
        {
            logical_id = (ulong)id,
            pose = PhysicsBatch.Pose(pose),
            mobility = body.Mass > 0
                ? (uint)khaoz_mobility.KHAOZ_MOBILITY_DYNAMIC
                : (uint)khaoz_mobility.KHAOZ_MOBILITY_KINEMATIC,
            layer_mask = DefaultQueryLayer,
            friction = surface.Friction,
            restitution = surface.Restitution,
            mass = Math.Max(0, body.Mass),
        };
        var motion = new khaoz_rigid_motion
        {
            linear_velocity = PhysicsBatch.Vector(body.LinearVelocity),
            angular_velocity = PhysicsBatch.Vector(body.AngularVelocity),
            sleep_threshold = body.SleepThreshold,
        };

        khaoz_installed_shape installed = InstallShape(shape, install, &motion);
        _dynamics.Add(id, (installed, install.mobility));
        _nextBodyId = next;
        _geometryGeneration = generation;
        return new DynamicBodyHandle(id);
    }

    public void RemoveDynamic(DynamicBodyHandle handle)
    {
        using var write = _gate.EnterWrite();
        RequireLive();
        if (!_dynamics.TryGetValue(handle.Value, out var installed))
            return;

        ApplyDynamics(khaoz_dynamics_operation_tag.KHAOZ_OP_REMOVE_DYNAMIC, new khaoz_remove_static
        {
            body = new khaoz_reference { token = installed.Shape.body },
            logical_id = (ulong)handle.Value,
        });
        _dynamics.Remove(handle.Value);
        _proofEvidence.Retire(installed.Shape.shape);
        foreach (var entry in _constraints)
        {
            if (entry.Value.A == handle || entry.Value.B == handle)
                _constraints.Remove(entry.Key);
        }
    }

    public Pose GetDynamicPose(DynamicBodyHandle handle)
    {
        khaoz_pose pose = ReadDynamic(handle).pose;
        return new Pose(Vector(pose.position),
            new Quaternion(pose.orientation.x, pose.orientation.y, pose.orientation.z, pose.orientation.w));
    }

    public void GetDynamicVelocity(DynamicBodyHandle handle, out Vector3 linear, out Vector3 angular)
    {
        khaoz_body_record row = ReadDynamic(handle);
        linear = Vector(row.linear_velocity);
        angular = Vector(row.angular_velocity);
    }

    public void SetDynamicVelocity(DynamicBodyHandle handle, Vector3 linear, Vector3 angular)
    {
        using var write = _gate.EnterWrite();
        RequireLive();
        ApplyDynamics(khaoz_dynamics_operation_tag.KHAOZ_OP_SET_DYNAMIC_VELOCITY, new khaoz_set_dynamic_velocity
        {
            body = RequireDynamic(handle),
            linear = PhysicsBatch.Vector(linear),
            angular = PhysicsBatch.Vector(angular),
        });
    }

    public bool IsAwake(DynamicBodyHandle handle) => ReadDynamic(handle).sleeping == 0;

    internal void SetBodyMaterial(DynamicBodyHandle handle, PhysicsMaterial material)
    {
        using var write = _gate.EnterWrite();
        RequireLive();
        SetBodyMaterial(RequireDynamic(handle), material);
    }

    internal void SetBodyMaterial(StaticHandle handle, PhysicsMaterial material)
    {
        using var write = _gate.EnterWrite();
        RequireLive();
        if (!_statics.TryGetValue(handle.Value, out khaoz_installed_shape installed))
            throw new ArgumentException("The static body handle must be live.", nameof(handle));
        SetBodyMaterial(installed.body, material);
    }

    private void SetBodyMaterial(ulong token, PhysicsMaterial material)
        => ApplyDynamics(khaoz_dynamics_operation_tag.KHAOZ_OP_SET_BODY_MATERIAL, new khaoz_set_body_material
        {
            body = new khaoz_reference { token = token },
            friction = material.Friction,
            restitution = material.Restitution,
        });

    private ulong RequireDynamic(DynamicBodyHandle handle)
        => _dynamics.TryGetValue(handle.Value, out var installed)
            ? installed.Shape.body
            : throw new ArgumentException("The dynamic body handle must be live.", nameof(handle));

    private unsafe khaoz_body_record ReadDynamic(DynamicBodyHandle handle)
    {
        using var read = _gate.EnterRead();
        RequireLive();
        khaoz_body_record result = default;
        int status = KhaozNative.khaoz_physics_read_dynamic(_native.Token, RequireDynamic(handle), &result);
        GC.KeepAlive(_native);
        PhysicsBatch.Check(status);
        return result;
    }

    private khaoz_operation_result ApplyDynamics<T>(khaoz_dynamics_operation_tag tag, T payload) where T : unmanaged
    {
        long generation = checked(_geometryGeneration + 1);
        khaoz_operation_result result = Apply((khaoz_operation_tag)tag, payload);
        _geometryGeneration = generation;
        return result;
    }
}
