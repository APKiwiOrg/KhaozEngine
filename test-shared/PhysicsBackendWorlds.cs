using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Bepu;
using KhaozEngine.Physics.Jolt;

namespace KhaozEngine.Tests.Physics;

internal enum PhysicsBackend
{
    Bepu,
    Jolt,
}

internal static class PhysicsBackendWorlds
{
    internal const PhysicsBackend Default = PhysicsBackend.Bepu;
    internal const bool DefaultIsCandidate = Default == PhysicsBackend.Jolt;

    internal static bool CandidateEnabled => Environment.GetEnvironmentVariable("KE_NATIVE_PHYSICS") == "1";

    public static IEnumerable<object[]> Backends()
    {
        yield return new object[] { false };
        if (CandidateEnabled)
            yield return new object[] { true };
    }

    internal static IEnumerable<object[]> WithBackends(IEnumerable<object[]> cases, bool includeTerrainOnly = false)
    {
        foreach (object[] row in cases)
        {
            if (includeTerrainOnly) yield return row.Append(null!).ToArray();
            foreach (object[] backend in Backends())
                yield return row.Concat(backend).ToArray();
        }
    }

    internal static IPhysicsWorld CreateDefault(Vector3? gravity = null) => Create(Default, gravity);

    internal static IPhysicsWorld Create(bool candidate, Vector3? gravity = null)
        => Create(candidate ? PhysicsBackend.Jolt : PhysicsBackend.Bepu, gravity);

    internal static IPhysicsWorld Create(PhysicsBackend backend, Vector3? gravity = null) => backend switch
    {
        PhysicsBackend.Bepu => new BepuPhysicsWorld(gravity ?? BepuPhysicsWorld.DefaultGravity),
        PhysicsBackend.Jolt when CandidateEnabled => JoltPhysicsWorld.Create(
            JoltWorldOptions.Default with { Gravity = gravity ?? JoltWorldOptions.Default.Gravity }),
        PhysicsBackend.Jolt => throw new InvalidOperationException("Set KE_NATIVE_PHYSICS=1 to run candidate physics fixtures."),
        _ => throw new ArgumentOutOfRangeException(nameof(backend), backend, "Unknown physics backend."),
    };
}
