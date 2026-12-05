using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;
using KhaozEngine.Tests.Physics;
using Xunit;

namespace KhaozEngine.Tests.Movement;

public class RebasedProofRegistrationTests
{
    [Theory]
    [Trait("Category", "PhysicsParity")]
    [MemberData(nameof(PhysicsBackendWorlds.Backends), MemberType = typeof(PhysicsBackendWorlds))]
    public void TranslatedProofKeepsItsRegisteredOwner(bool candidate)
    {
        using var world = PhysicsBackendWorlds.Create(candidate, Vector3.Zero);
        var floor = world.AddStatic(new BoxShape(Vector3.One), Pose.Identity);
        var body = world.AddDynamic(new SphereShape(0.5f), Pose.At(new(0, 5, 0)), new(1));
        world.AddConstraint(ConstraintDescription.BallSocketJoint(ConstraintAttachment.OnBody(body),
            ConstraintAttachment.AtWorld(Pose.At(new(0, 5, 0))), Vector3.Zero, Vector3.Zero));
        var source = (IPhysicsStaticGeometrySource)world;
        var leases = (IPhysicsQueryLeaseSource)world;
        var features = (IPhysicsCapsuleFeatures)world;
        var key = new MovementSupportKey("world", "floor");
        var builder = OrdinaryMovementRegistration.CreateBuilder("world", world,
            new(new(-20), new(20), 0, 0)).Add(floor, 0, int.MaxValue, key, new(-1), new(1));
        var capsule = new CapsuleShape(0.25f, 0.5f);
        var probe = new Vector3(0, 1.5f, 0);
        var faces = new CapsuleIncidentFace[16];
        long staticGeneration = source.StaticGeometryGeneration;
        OrdinaryMovementRegistration registration;
        CapsuleFeatureResult original;
        world.Step(1f / 30f);
        using (var before = leases.AcquireQueryReadLease())
        {
            registration = builder.Build(before);
            original = features.QueryCapsuleFeature(before, floor, capsule, Pose.At(probe), 0.01f, faces);
            Assert.Equal(CapsuleFeatureStatus.Complete, original.Status);
            Assert.Equal(MovementAvailability.Known, registration.TryBind(before, floor, faces[0].FaceId, out var owner));
            Assert.Equal(key, owner);
        }

        Vector3 origin = new(8, 10, -16);
        world.Rebase(origin);
        using var after = leases.AcquireQueryReadLease();
        Assert.Equal(staticGeneration, source.StaticGeometryGeneration);
        var translated = features.QueryCapsuleFeature(after, floor, capsule, Pose.At(probe - origin), 0.01f, faces);
        Assert.Equal(CapsuleFeatureStatus.Complete, translated.Status);
        Assert.True(translated.GeometryGeneration > original.GeometryGeneration);
        Assert.Equal(origin, translated.Origin);
        Assert.Equal(original.GeometryPoint - origin, translated.GeometryPoint);
        Assert.Equal(MovementAvailability.Known, registration.TryBind(after, floor, faces[0].FaceId, out var rebound));
        Assert.Equal(key, rebound);
    }
}
