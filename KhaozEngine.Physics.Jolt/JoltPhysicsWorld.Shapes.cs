using System;
using System.Collections.Generic;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

internal sealed partial class JoltPhysicsWorld
{
    private readonly Dictionary<int, ulong> _statics = [];
    private int _nextBodyId = 1;

    public StaticHandle AddStatic(PhysicsShape shape, Pose pose, PhysicsMaterial? material = null)
    {
        using var write = _gate.EnterWrite();
        RequireLive();
        if (shape is not BoxShape box)
            throw new NotSupportedException("The native spike currently installs static boxes.");

        int id = _nextBodyId;
        int next = checked(id + 1);
        long generation = checked(_geometryGeneration + 1);
        long revision = checked(_staticGeneration + 1);
        _statics.EnsureCapacity(_statics.Count + 1);
        PhysicsMaterial surface = material ?? PhysicsMaterial.Default;
        var payload = new khaoz_static_box
        {
            logical_id = (ulong)id,
            half_extents = PhysicsBatch.Vector(box.HalfExtents),
            pose = PhysicsBatch.Pose(pose),
            friction = surface.Friction,
            restitution = surface.Restitution,
        };

        ulong token = Apply(khaoz_operation_tag.KHAOZ_OP_ADD_STATIC_BOX, payload).token;
        try
        {
            _statics.Add(id, token);
            _nextBodyId = next;
            _geometryGeneration = generation;
            _staticGeneration = revision;
        }
        catch
        {
            _faulted = true;
            throw;
        }
        return new StaticHandle(id);
    }

    public void RemoveStatic(StaticHandle handle)
    {
        using var write = _gate.EnterWrite();
        RequireLive();
        if (!_statics.TryGetValue(handle.Value, out ulong token))
            return;

        long generation = checked(_geometryGeneration + 1);
        long revision = checked(_staticGeneration + 1);
        Apply(khaoz_operation_tag.KHAOZ_OP_REMOVE_STATIC, new khaoz_remove_static
        {
            logical_id = (ulong)handle.Value,
            body = new khaoz_reference { token = token },
        });
        _statics.Remove(handle.Value);
        _geometryGeneration = generation;
        _staticGeneration = revision;
    }

    private khaoz_operation_result Apply<T>(khaoz_operation_tag tag, T payload) where T : unmanaged
    {
        try
        {
            return PhysicsBatch.Apply(_native, tag, payload);
        }
        catch (PhysicsWorldException)
        {
            RefreshFaultState();
            throw;
        }
    }
}
