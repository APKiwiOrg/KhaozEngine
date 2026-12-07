using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;
using Xunit;

namespace KhaozEngine.Tests.Locomotion.Contacts;

public class SeparatingMeshSweepParityTests
{
    [Theory, Trait("Category", "PhysicsParity")]
    [MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    public void SeparatingCliffCastClearsWhileAnInitialPenetrationStillHits(bool candidate)
    {
        using var world = PhysicsBackendWorlds.Create(candidate, Vector3.Zero);
        var cliff = world.AddStatic(CliffMesh(), Pose.Identity);
        var capsule = new CapsuleShape(0.4f, 0.59999996f);
        Vector3 center = new(2.1027048f, -6.116751f, 2.2371125f);
        Vector3 direction = new(0.5189172f, -0.8137602f, 0.26176175f);
        const float distance = 0.03413509f;

        Assert.False(world.SweepCapsule(capsule, Pose.At(center), direction, distance, out _, QueryFilter.StaticsOnly));

        var lowerFloor = world.AddStatic(new BoxShape(new(1, 0.125f, 1)),
            Pose.At(center - (capsule.Length / 2 + capsule.Radius + 0.015f + 0.125f) * Vector3.UnitY));
        Assert.True(world.SweepCapsule(capsule, Pose.At(center), direction, distance, out var later,
            QueryFilter.StaticsOnly));
        Assert.Equal(lowerFloor, later.Body);
        Assert.True(later.Distance > 0);
        world.RemoveStatic(lowerFloor);

        Vector3 outward = Vector3.Normalize(new(-0.5f, 1f, 4.1f));
        Assert.True(world.SweepCapsule(capsule, Pose.At(center - 0.05f * outward), outward, distance,
            out var penetrating, QueryFilter.StaticsOnly));
        Assert.Equal(0, penetrating.Distance);
        Assert.Equal(cliff, penetrating.Body);
    }

    internal static TriangleMeshShape CliffMesh()
    {
        var points = new List<Vector3>();
        for (int x = -4; x < 4; x++)
            for (int z = -1; z < 7; z++)
                points.AddRange(FootSupportScene.Quad(Point(x, z), Point(x + 1, z), Point(x, z + 1), Point(x + 1, z + 1)));
        return new(points.ToArray(), Enumerable.Range(0, points.Count).ToArray());

        static Vector3 Point(int i, int j)
        {
            float x = i * FootSupportScenes.CreaseSpacing, z = j * FootSupportScenes.CreaseSpacing;
            return new(x, FootSupportScenes.CreasedCliffHeight(x, z), z);
        }
    }
}
