using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using KhaozEngine.Physics.Jolt;

namespace KhaozEngine.Tests.Physics;

internal enum PhysicsSpikeBackend
{
    Bepu,
    Jolt,
}

internal static class PhysicsSpikeWorlds
{
    internal static bool CandidateEnabled => Environment.GetEnvironmentVariable("KE_JOLT_SPIKE") == "1";

    public static IEnumerable<object[]> Backends()
    {
        yield return new object[] { false };
        if (CandidateEnabled)
            yield return new object[] { true };
    }

    internal static IPhysicsWorld Create(bool candidate, Vector3? gravity = null)
        => Create(candidate ? PhysicsSpikeBackend.Jolt : PhysicsSpikeBackend.Bepu, gravity);

    internal static IPhysicsWorld Create(PhysicsSpikeBackend backend)
        => Create(backend, gravity: null);

    private static IPhysicsWorld Create(PhysicsSpikeBackend backend, Vector3? gravity) => backend switch
    {
        PhysicsSpikeBackend.Bepu => new BepuPhysicsWorld(gravity ?? BepuPhysicsWorld.DefaultGravity),
        PhysicsSpikeBackend.Jolt when CandidateEnabled => JoltPhysicsWorld.Create(
            JoltWorldOptions.Default with { Gravity = gravity ?? JoltWorldOptions.Default.Gravity }),
        PhysicsSpikeBackend.Jolt => throw new InvalidOperationException("Set KE_JOLT_SPIKE=1 to run candidate physics fixtures."),
        _ => throw new ArgumentOutOfRangeException(nameof(backend), backend, "Unknown spike physics backend."),
    };
}
