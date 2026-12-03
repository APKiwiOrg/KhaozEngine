using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;
using Xunit;
using static KhaozEngine.Tests.Movement.CornerFeatureOracle;

namespace KhaozEngine.Tests.Movement;

public sealed class CornerFixtureEvidenceTests
{
    [Theory, MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    [Trait("Category", "PhysicsParity")]
    public void TranslatedCornerTrianglesKeepTheirAuthoredCoordinatesAndFeatureIds(bool candidate)
    {
        var a = new Vector3(-1, 0, -1);
        var b = new Vector3(1, 0, -1);
        var c = new Vector3(-1, 0, 1);
        var d = new Vector3(-1, 1, -1);
        var translation = new Vector3(8, -2, 4);
        var mesh = new TriangleMeshShape([a, b, c, d], [0, 1, 2, 0, 3, 1]);
        Triangle[] expected =
        [
            new(a + translation, b + translation, c + translation),
            new(a + translation, d + translation, b + translation),
        ];

        using var world = PhysicsBackendWorlds.Create(candidate, Vector3.Zero);
        StaticHandle owner = world.AddStatic(mesh, Pose.At(translation));
        using IPhysicsQueryLease lease = Assert.IsAssignableFrom<IPhysicsQueryLeaseSource>(world).AcquireQueryReadLease();
        AssertInstalledMesh(world, lease, owner, expected, translation - new Vector3(2), translation + new Vector3(2));
    }
}
