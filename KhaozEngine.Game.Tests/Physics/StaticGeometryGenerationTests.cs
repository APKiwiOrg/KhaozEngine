using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics;

public class StaticGeometryGenerationTests
{
    public static IEnumerable<object[]> MissingStaticRows() =>
        PhysicsBackendWorlds.WithBackends([[false], [true]]);

    [Theory, MemberData(nameof(MissingStaticRows)), Trait("Category", "PhysicsParity")]
    public void MissingStaticRemovalPreservesStaticGeneration(bool previouslyRemoved, bool candidate)
    {
        using var world = PhysicsBackendWorlds.Create(candidate, Vector3.Zero);
        var handle = world.AddStatic(new BoxShape(Vector3.One), Pose.Identity);
        if (previouslyRemoved) world.RemoveStatic(handle);
        long installed = ((IPhysicsStaticGeometrySource)world).StaticGeometryGeneration;
        var proof = Assert.IsAssignableFrom<IPhysicsSupportFootprint>(world);
        var request = SupportFootprintTests.Request(x: 3);
        SupportFootprintResult old;
        using (var lease = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease())
        {
            old = proof.QuerySupportFootprint(lease, request, [], []);
            Assert.Equal(CapsuleFeatureStatus.Complete, old.Status);
            proof.AssertFootprintCurrent(old, lease);
        }

        world.RemoveStatic(previouslyRemoved ? handle : new StaticHandle(-1));

        Assert.Equal(installed, ((IPhysicsStaticGeometrySource)world).StaticGeometryGeneration);
        using var next = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();
        if (!candidate) Assert.True(next.GeometryGeneration > old.GeometryGeneration);
        var current = proof.QuerySupportFootprint(next, request, [], []);
        Assert.Equal(CapsuleFeatureStatus.Complete, current.Status);
        proof.AssertFootprintCurrent(current, next);
        PhysicsEvidenceAssertions.Refuses(world, PhysicsEvidenceCurrentnessFailure.WrongLease,
            () => proof.AssertFootprintCurrent(old, next));
        Assert.Equal(!previouslyRemoved, world.Raycast(new(0, 2, 0), -Vector3.UnitY, 4, out _));
    }

    [Fact]
    public void MissingStaticRemovalIsRefusedDuringReadLease()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        long installed = ((IPhysicsStaticGeometrySource)world).StaticGeometryGeneration;
        using var lease = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease();

        Assert.Throws<System.InvalidOperationException>(() => world.RemoveStatic(new StaticHandle(-1)));

        lease.AssertCurrent();
        Assert.Equal(installed, ((IPhysicsStaticGeometrySource)world).StaticGeometryGeneration);
    }

    [Fact]
    public void StaticGenerationSurvivesReadsDynamicsStepsAndRebases()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        var source = Assert.IsAssignableFrom<IPhysicsStaticGeometrySource>(world);
        long empty = source.StaticGeometryGeneration;
        var handle = world.AddStatic(new BoxShape(Vector3.One), Pose.Identity);
        long installed = source.StaticGeometryGeneration;
        Assert.True(installed > empty);
        using var view = world.CreateQueryViewExcludingStatics([]);
        Assert.Equal(installed, Assert.IsAssignableFrom<IPhysicsStaticGeometrySource>(view).StaticGeometryGeneration);
        long read;
        using (var lease = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease()) read = lease.GeometryGeneration;
        var body = world.AddDynamic(new SphereShape(0.5f), Pose.At(new(0, 5, 0)), new(1));
        var anchor = world.AddConstraint(ConstraintDescription.BallSocketJoint(ConstraintAttachment.OnBody(body),
            ConstraintAttachment.AtWorld(Pose.At(new(0, 5, 0))), Vector3.Zero, Vector3.Zero));
        world.Step(1f / 30f);
        world.Rebase(new(8, 10, -16));
        world.RemoveConstraint(anchor);
        world.RemoveDynamic(body);
        Assert.Equal(installed, source.StaticGeometryGeneration);
        using (var lease = ((IPhysicsQueryLeaseSource)world).AcquireQueryReadLease()) Assert.NotEqual(read, lease.GeometryGeneration);
        world.RemoveStatic(handle);
        Assert.True(source.StaticGeometryGeneration > installed);
    }
}
