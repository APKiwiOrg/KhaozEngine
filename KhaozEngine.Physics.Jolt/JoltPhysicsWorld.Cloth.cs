using System;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

internal sealed partial class JoltPhysicsWorld
{
    internal JoltWorldGate.Interval EnterClothMutation()
    {
        var write = _gate.EnterWrite();
        try
        {
            RequireLive();
            return write;
        }
        catch
        {
            write.Dispose();
            throw;
        }
    }

    internal JoltWorldGate.Interval EnterClothRelease() => _gate.EnterWrite();

    internal ulong ClothWorldToken => _native.Token;
    internal bool IsClothWorldDisposed => _disposed;
    internal void ClothMovedSupports() => _geometryGeneration = checked(_geometryGeneration + 1);

    internal unsafe ulong InstallClothSupport(PhysicsShape shape, Pose pose, ulong id, float friction)
    {
        using var write = EnterClothMutation();
        var options = new khaoz_body_install
        {
            logical_id = id,
            pose = PhysicsBatch.Pose(pose),
            mobility = (uint)khaoz_mobility.KHAOZ_MOBILITY_KINEMATIC,
            layer_mask = 1,
            friction = friction,
        };
        khaoz_installed_shape installed = default;
        khaoz_operation_error error = default;
        PhysicsBatch.Check(new JoltShapeInput(shape).Install(_native, &options, &installed, &error), error);
        _geometryGeneration = checked((long)installed.generation);
        return installed.body;
    }
}
