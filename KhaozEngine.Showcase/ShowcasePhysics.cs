using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;

namespace KhaozEngine.Showcase;

internal static class ShowcasePhysics
{
    internal static IPhysicsWorld CreateWorld() => JoltPhysicsWorld.Create(JoltWorldOptions.Default);
}
