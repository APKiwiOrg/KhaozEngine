using System.Numerics;
using KhaozEngine.MapDoc.Physics;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.Physics;
using KhaozEngine.Tests.MapDoc.Prefabs;
using KhaozEngine.Tests.Physics;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Physics;

public class PrefabFloorFeatureParityTests
{
    [Theory]
    [Trait("Category", "PhysicsParity")]
    [MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    public void RaySelectedPrefabFloorPublishesAnAuthenticatedIncidentFace(bool candidate)
    {
        var map = PrefabPhysicsFixtures.Build(PrefabFixtures.Create("support-resource"));
        using var physics = PhysicsBackendWorlds.Create(candidate);
        using var registration = MapPhysicsRegistration.Register(map, physics);
        Assert.True(physics.Raycast(new(2, 2, -2), -Vector3.UnitY, 4, out var hit));
        Assert.NotNull(hit.Body);
        using var view = physics.CreateQueryViewExcludingStatics([]);
        using var lease = ((IPhysicsQueryLeaseSource)view).AcquireQueryReadLease();
        var faces = new CapsuleIncidentFace[256];
        var features = (IPhysicsCapsuleFeatures)view;
        var result = features.QueryCapsuleFeature(lease, hit.Body.Value, new(0.2f, 0.4f),
            Pose.At(new(2, 0.405f, -2)), 0.01f, faces);
        Assert.Equal(CapsuleFeatureStatus.Complete, result.Status);
        features.AssertFeatureCurrent(result, lease);
        Assert.NotEqual(0, result.Written);
        Assert.True(registration.TryFaceOwner(hit.Body.Value, faces[0].FaceId, out var face));
        Assert.Equal("prefab/a/Surface/deck%2Fdeck-support%2Ffloor", face.OwnerId);
        var occupied = PrefabFixtures.Point(map.Document.EffectiveResources!, 2, 0.01f, -2);
        Assert.Equal("a/room", new MapSpaceMembership(map.Surfaces).Query(occupied).SpaceId);
    }
}
