using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;

namespace KhaozEngine.Tests.Physics;

internal static class PhysicsBackendWorlds
{
    internal static IPhysicsWorld CreateDefault(Vector3? gravity = null) =>
        JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = gravity ?? JoltWorldOptions.Default.Gravity });
}
