using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class RigidBodyRebaseTests
{
    private const float Dt = 1f / 60f;
    private static readonly BoxShape Box = new(new Vector3(0.5f));

    [Fact]
    public void RebaseBeforeSleepMatchesUnshiftedControl()
    {
        Vector3 shift = new(96, 0, -96);
        var control = ObserveRebase(Vector3.Zero);
        var rebased = ObserveRebase(shift);

        Assert.InRange(control.FirstSleepTick, 12, 120);
        Assert.Equal(control.FirstSleepTick, rebased.FirstSleepTick);
        Assert.NotEmpty(control.Witnesses);
        Assert.Equal(control.Witnesses.Length, rebased.Witnesses.Length);
        for (int i = 0; i < control.Witnesses.Length; ++i)
            Assert.InRange(Vector3.Distance(control.Witnesses[i], rebased.Witnesses[i]), 0, 0.001f);
        Assert.InRange(Vector3.Distance(control.AnchorRelative, rebased.AnchorRelative), 0, 0.001f);
    }

    [Fact]
    public void InvalidRebaseDoesNotPublishOriginOrGeometry()
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        IPhysicsWorld seam = world;
        world.AddStatic(Box, Pose.Identity);
        var origin = new Vector3(128, 0, 128);
        seam.Rebase(origin);
        long generation = world.StaticGeometryGeneration;
        var before = Assert.Single(world.CopyLiveLeafBounds());
        var from = new Vector3(0, 2, 0) - origin;
        Assert.True(world.Raycast(from, -Vector3.UnitY, 4, out RayHit hitBefore));

        Assert.Throws<ArgumentOutOfRangeException>(() => seam.Rebase(new Vector3(float.PositiveInfinity, 0, 0)));

        Assert.Equal(origin, seam.Origin);
        Assert.Equal(generation, world.StaticGeometryGeneration);
        Assert.Equal(before, Assert.Single(world.CopyLiveLeafBounds()));
        Assert.True(world.Raycast(from, -Vector3.UnitY, 4, out RayHit hitAfter));
        Assert.Equal(hitBefore, hitAfter);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RebasedCompletedCompoundBoundsEncloseRepresentedGeometry(bool replaceBody)
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        const float halfExtent = 0.0058f;
        var box = new BoxShape(new Vector3(halfExtent));
        var compound = new CompoundShape(
        [
            new(box, Pose.At(-halfExtent * Vector3.UnitX)),
            new(box, Pose.At(halfExtent * Vector3.UnitX)),
        ]);
        var pose = new Pose(new Vector3(0.0041f, 0, 0),
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 4));
        StaticHandle original = world.AddStatic(compound, pose);
        world.Step(Dt);
        ulong tick = world.CompletedTick;
        var originalBounds = world.ReadCompletedLeafBounds().Span[1];
        if (replaceBody)
        {
            world.RemoveStatic(original);
            world.AddStatic(compound, pose);
        }

        world.Rebase(new Vector3(-100_000, 0, 0));

        Assert.Equal(tick, world.CompletedTick);
        var live = world.CopyLiveLeafBounds()[1];
        var completed = world.ReadCompletedLeafBounds().Span[1];
        var rotation = live.pose.orientation;
        double z = rotation.z;
        double radiusX = halfExtent * (Math.Abs(1 - 2 * z * z) + Math.Abs(2 * rotation.w * z));
        double representedUpperX = live.pose.position.x + radiusX;
        Assert.True(live.maximum.x >= representedUpperX);
        Assert.True(completed.maximum.x >= representedUpperX);
        Assert.Equal((ulong)original.Value, completed.logical_id);
        Assert.Equal(originalBounds.shape, completed.shape);
        live.logical_id = completed.logical_id;
        live.shape = completed.shape;
        Assert.Equal(live, completed);
    }

    [Fact]
    public void WinchExtendsFromCoincidentAnchorsWithoutGravity()
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        DynamicBodyHandle load = world.AddDynamic(Box, Pose.Identity, DynamicBodyDescription.WithMass(1));
        world.AddConstraint(ConstraintDescription.DistanceJoint(ConstraintAttachment.AtWorld(Vector3.Zero),
            ConstraintAttachment.OnBody(load), Vector3.Zero, Vector3.Zero, 0, 2).WithWinch(1));
        Assert.Equal(Vector3.Zero, world.GetDynamicPose(load).Position);

        for (int tick = 0; tick < 120; ++tick)
            world.Step(Dt);

        Assert.InRange(world.GetDynamicPose(load).Position.Length(), 0.95f, 1.05f);
    }

    [Fact]
    public void KinematicBodiesHaveNonstaticQueryMobility()
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        world.AddDynamic(Box, Pose.Identity, new DynamicBodyDescription(0));
        Vector3 from = 2 * Vector3.UnitY;
        Assert.True(world.Raycast(from, -Vector3.UnitY, 4, out RayHit hit, QueryFilter.DynamicsOnly));
        Assert.Null(hit.Body);
        Assert.False(world.Raycast(from, -Vector3.UnitY, 4, out _, QueryFilter.StaticsOnly));
    }

    private static (int FirstSleepTick, Vector3[] Witnesses, Vector3 AnchorRelative) ObserveRebase(Vector3 origin)
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        IPhysicsWorld seam = world;
        world.AddStatic(new BoxShape(new Vector3(3, 0.5f, 3)), Pose.At(-0.5f * Vector3.UnitY));
        DynamicBodyHandle crate = world.AddDynamic(Box, Pose.At(0.5f * Vector3.UnitY), new DynamicBodyDescription(1));

        var pivot = new Vector3(8, 5, 0);
        DynamicBodyHandle bob = world.AddDynamic(Box, Pose.At(pivot + Vector3.UnitX),
            new DynamicBodyDescription(1) { SleepThreshold = 0 });
        world.AddConstraint(ConstraintDescription.HingeJoint(ConstraintAttachment.AtWorld(pivot),
            ConstraintAttachment.OnBody(bob), Vector3.Zero, -Vector3.UnitX, Vector3.UnitZ, Vector3.UnitZ));

        for (int i = 0; i < 12; ++i)
            world.Step(Dt);
        Assert.True(world.IsAwake(crate));
        if (origin != Vector3.Zero)
            seam.Rebase(origin);

        world.Step(Dt);
        var contacts = world.ReadCompletedContacts().Span;
        var witnesses = new Vector3[contacts.Length];
        for (int i = 0; i < witnesses.Length; ++i)
            witnesses[i] = new Vector3(contacts[i].witness_a.x, contacts[i].witness_a.y, contacts[i].witness_a.z) + origin;

        for (int tick = 13; tick <= 120; ++tick)
        {
            if (!world.IsAwake(crate))
                return (tick, witnesses, world.GetDynamicPose(bob).Position - (pivot - origin));
            world.Step(Dt);
        }
        return (0, witnesses, default);
    }
}
