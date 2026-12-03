using System.Collections.Generic;
using System.IO;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Physics;

/// <summary>Checks identical queries for client-baked and headless-loaded collision shapes.</summary>
public class HeadlessCollisionDeterminismTests
{
    static (bool rayHit, float rayDist, bool sweepHit, float sweepDist, bool overlap, Vector3 mtv) Query(PhysicsShape shape, Vector3 rayStart, bool candidate)
    {
        using IPhysicsWorld world = PhysicsBackendWorlds.Create(candidate);
        world.AddStatic(shape, Pose.At(new Vector3(0f, 0f, 5f)));
        world.Step(1f / 60f);
        bool rayHit = world.Raycast(rayStart, Vector3.UnitZ, 100f, out RayHit rh);
        var cap = new CapsuleShape(0.3f, 0.6f);
        bool sweepHit = world.SweepCapsule(cap, Pose.At(Vector3.Zero), Vector3.UnitZ, 100f, out SweepHit sh);
        bool overlap = world.ComputePenetration(cap, Pose.At(new Vector3(0f, 0f, 5f)), out Vector3 mtv);
        return (rayHit, rh.Distance, sweepHit, sh.Distance, overlap, mtv);
    }

    static PhysicsShape RoundTripHeadless(PhysicsShape baked)
    {
        using var ms = new MemoryStream();
        PropCollisionFormat.Write(baked, ms);
        ms.Position = 0;
        return PropCollisionFormat.Read(ms);
    }

    public static IEnumerable<object[]> Cases() => PhysicsBackendWorlds.WithBackends([["rock"], ["building"]]);

    [Theory]
    [MemberData(nameof(Cases))]
    [Trait("Category", "PhysicsParity")]
    public void ClientBakedShape_AndHeadlessLoadedShape_QueryIdentically(string kind, bool candidate)
    {
        GltfMesh mesh = kind == "rock" ? TestMeshes.UnitIcosphere() : TestMeshes.BoxRoomWithDoorway();
        PhysicsShape baked = PropCollisionBake.Bake(mesh);
        PhysicsShape loaded = RoundTripHeadless(baked);
        Assert.Equal(baked.GetType(), loaded.GetType());

        Vector3 rayStart = kind == "rock" ? Vector3.Zero : new Vector3(1, 1, -1);
        var a = Query(baked, rayStart, candidate);
        var b = Query(loaded, rayStart, candidate);
        Assert.True(a.rayHit);
        Assert.Equal(a.rayHit, b.rayHit);
        Assert.Equal(a.rayDist, b.rayDist);
        Assert.Equal(a.sweepHit, b.sweepHit);
        Assert.Equal(a.sweepDist, b.sweepDist);
        Assert.Equal(a.overlap, b.overlap);
        Assert.Equal(a.mtv, b.mtv);
    }
}
