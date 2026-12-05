using System.Numerics;
using KhaozEngine.Physics;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public class MeshFeatureBackendPolicyTests
{
    [Theory, Trait("Category", "PhysicsParity")]
    [MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    public void CompetingDistantWitnessesFollowTheBackendsFeatureReductionPolicy(bool candidate)
    {
        using var world = PhysicsBackendWorlds.Create(candidate, Vector3.Zero);
        const float upper = 1f / 32, far = -1f / 256;
        Vector3[] points =
        [
            new(-1, far, upper), new(2, far, upper), new(-1, far, 1),
            new(2, far, -upper), new(-1, far, -upper), new(-1, far, -1),
            new(-2, 0, -2), new(2, 0, -2), new(0, 0, 4),
        ];
        var floor = world.AddStatic(new TriangleMeshShape(points, [0, 1, 2, 3, 4, 5, 6, 7, 8]), Pose.Identity);
        using var read = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
        var faces = new CapsuleIncidentFace[8];
        var result = ((IPhysicsCapsuleFeatures)world).QueryCapsuleFeature(read, floor, new(9f / 16, 0),
            Pose.At(new(0, 9f / 16, 0)), 0.01f, faces);

        Assert.Equal(candidate ? CapsuleFeatureStatus.Complete : CapsuleFeatureStatus.Unresolved, result.Status);
        if (candidate)
        {
            Assert.Equal(Vector3.Zero, result.GeometryPoint);
            Assert.Equal(2, Assert.Single(faces[..result.Written]).FaceId);
        }
    }
}
