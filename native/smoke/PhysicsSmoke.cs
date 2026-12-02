using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;

namespace KhaozEngine.NativeSmoke;

internal static class PhysicsSmoke
{
    internal static bool JoltQueriesSucceed()
    {
        if (Environment.GetEnvironmentVariable("KE_NATIVE_PHYSICS") != "1")
            return true;

        using var jolt = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        bool passed = StepAndQuery(jolt);
        Console.WriteLine(passed ? "Jolt world query passed." : "Jolt world query failed.");
        return passed;
    }

    internal static bool StepAndQuery(IPhysicsWorld world)
    {
        world.AddStatic(new BoxShape(Vector3.One), Pose.At(new Vector3(0f, 0f, 5f)));
        world.Step(1f / 60f);
        return world.Raycast(Vector3.Zero, Vector3.UnitZ, 100f, out RayHit hit)
            && MathF.Abs(hit.Distance - 4f) <= 0.001f;
    }
}
