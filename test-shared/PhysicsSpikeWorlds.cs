using System;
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

    internal static IPhysicsWorld Create(PhysicsSpikeBackend backend) => backend switch
    {
        PhysicsSpikeBackend.Bepu => new BepuPhysicsWorld(),
        PhysicsSpikeBackend.Jolt when CandidateEnabled => JoltPhysicsWorld.Create(JoltWorldOptions.Default),
        PhysicsSpikeBackend.Jolt => throw new InvalidOperationException("Set KE_JOLT_SPIKE=1 to run candidate physics fixtures."),
        _ => throw new ArgumentOutOfRangeException(nameof(backend), backend, "Unknown spike physics backend."),
    };
}
