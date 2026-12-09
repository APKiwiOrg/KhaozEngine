using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class RigidBodyRebaseTests
{
    private const float Dt = 1f / 60f;
    private static readonly BoxShape Box = new(new Vector3(0.5f));

    [Fact, Trait("Category", "Native")]
    public void RebaseKeepsImpendingSleepAndActiveContact()
    {
        using JoltPhysicsWorld control = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        using JoltPhysicsWorld rebased = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var baseline = InstallSleepAndContact(control);
        var shifted = InstallSleepAndContact(rebased);
        IPhysicsWorld controlSeam = control;
        IPhysicsWorld rebasedSeam = rebased;

        control.Step(Dt);
        control.Step(Dt);
        for (int i = 0; i < 120 && controlSeam.IsAwake(baseline.Sleeper); ++i)
        {
            rebased.Step(Dt);
            control.Step(Dt);
        }
        Assert.False(controlSeam.IsAwake(baseline.Sleeper));
        Assert.True(rebasedSeam.IsAwake(shifted.Sleeper));

        Vector3 origin = new(96, 0, -96);
        var before = ContactsFor(rebased, shifted.Contact);
        Assert.NotEmpty(before);
        rebasedSeam.Rebase(origin);
        var retained = ContactsFor(rebased, shifted.Contact);
        Assert.Equal(before.Select(row => row.normal), retained.Select(row => row.normal));
        for (int i = 0; i < before.Length; ++i)
            AssertPosition(Vector(before[i].witness_a), Vector(retained[i].witness_a) + origin);

        rebased.Step(Dt);
        Assert.True(rebasedSeam.IsAwake(shifted.Sleeper));
        rebased.Step(Dt);
        Assert.Equal(controlSeam.IsAwake(baseline.Sleeper), rebasedSeam.IsAwake(shifted.Sleeper));
        Assert.True(controlSeam.IsAwake(baseline.Contact));
        Assert.True(rebasedSeam.IsAwake(shifted.Contact));
        Assert.Equal(control.ReadCompletedContacts().Length, rebased.ReadCompletedContacts().Length);
        var expected = ContactsFor(control, baseline.Contact);
        var actual = ContactsFor(rebased, shifted.Contact);
        Assert.NotEmpty(expected);
        Assert.Equal(expected.Select(row => row.normal), actual.Select(row => row.normal));
        AssertPosition(controlSeam.GetDynamicPose(baseline.Sleeper).Position,
            rebasedSeam.GetDynamicPose(shifted.Sleeper).Position + origin);
        AssertPosition(controlSeam.GetDynamicPose(baseline.Contact).Position,
            rebasedSeam.GetDynamicPose(shifted.Contact).Position + origin);
    }

    private static (DynamicBodyHandle Sleeper, DynamicBodyHandle Contact) InstallSleepAndContact(IPhysicsWorld world)
    {
        world.AddStatic(new BoxShape(new Vector3(16, 0.5f, 16)), Pose.At(-0.5f * Vector3.UnitY));
        DynamicBodyHandle sleeper = world.AddDynamic(new SphereShape(0.5f), Pose.At(new Vector3(8, 0.5f, 0)),
            DynamicBodyDescription.WithMass(1));
        DynamicBodyHandle contact = world.AddDynamic(new SphereShape(0.5f), Pose.At(0.5f * Vector3.UnitY),
            new DynamicBodyDescription(1) { SleepThreshold = 0 });
        return (sleeper, contact);
    }

    private static khaoz_contact_record[] ContactsFor(JoltPhysicsWorld world, DynamicBodyHandle body)
        => world.ReadCompletedContacts().ToArray()
            .Where(row => row.body_a == (ulong)body.Value || row.body_b == (ulong)body.Value).ToArray();

    private static Vector3 Vector(khaoz_vec3 value) => new(value.x, value.y, value.z);

    private static void AssertPosition(Vector3 expected, Vector3 actual)
        => Assert.InRange(Vector3.Distance(expected, actual), 0, 0.001f);

    [Fact, Trait("Category", "Native")]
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

    [Fact, Trait("Category", "Native")]
    public void MutationLeaseRefusesUseAfterOriginChanges()
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        using (var mutation = world.AcquireStaticMutationLease())
        {
            Vector3 original = mutation.Origin;
            ((IPhysicsWorld)world).Rebase(new Vector3(32, 0, 0));

            Assert.Throws<InvalidOperationException>(mutation.AssertCurrent);
            Assert.Equal(original, mutation.Origin);
        }

        using var read = world.AcquireQueryReadLease();
        read.AssertCurrent();
        Assert.Equal(new Vector3(32, 0, 0), read.Origin);
    }

    [Theory, Trait("Category", "Native")]
    [InlineData(false)]
    [InlineData(true)]
    public void InvalidRebaseDoesNotPublishOriginOrGeometry(bool finiteTarget)
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        IPhysicsWorld seam = world;
        world.AddStatic(Box, Pose.Identity);
        world.Step(Dt);
        var origin = new Vector3(128, 0, 128);
        seam.Rebase(origin);
        long generation = world.StaticGeometryGeneration;
        var before = Assert.Single(world.CopyLiveLeafBounds());
        var completed = Assert.Single(world.ReadCompletedBodies().ToArray());
        ulong tick = world.CompletedTick;
        var from = new Vector3(0, 2, 0) - origin;
        Assert.True(world.Raycast(from, -Vector3.UnitY, 4, out RayHit hitBefore));

        if (finiteTarget)
        {
            var refusal = Assert.Throws<PhysicsWorldException>(() => seam.Rebase(new Vector3(-float.MaxValue, 0, 0)));
            Assert.Equal(PhysicsWorldFailureReason.InvalidArgument, refusal.Reason);
        }
        else
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => seam.Rebase(new Vector3(float.PositiveInfinity, 0, 0)));
        }

        Assert.Equal(tick, world.CompletedTick);
        Assert.Equal(completed, Assert.Single(world.ReadCompletedBodies().ToArray()));
        Assert.Equal(origin, seam.Origin);
        Assert.Equal(generation, world.StaticGeometryGeneration);
        Assert.Equal(before, Assert.Single(world.CopyLiveLeafBounds()));
        Assert.True(world.Raycast(from, -Vector3.UnitY, 4, out RayHit hitAfter));
        Assert.Equal(hitBefore, hitAfter);
    }

    [Theory, Trait("Category", "Native")]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Issue", "2117")]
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
        var offsetCompound = new CompoundShape(
        [
            new(box, Pose.At(new Vector3(0.003f, 0, 0))),
            new(box, Pose.At(new Vector3(0.003f, 0.03f, 0))),
        ]);
        // Shifting the body origin directly rounds down while shifting the centre of mass rounds up.
        DynamicBodyHandle offsetBody = world.AddDynamic(offsetCompound, Pose.At(new Vector3(0.002f, 8, 0)),
            DynamicBodyDescription.WithMass(1));
        world.Step(Dt);
        ulong tick = world.CompletedTick;
        var originalBounds = world.ReadCompletedLeafBounds().Span[1];
        StaticHandle current = original;
        if (replaceBody)
        {
            world.RemoveStatic(original);
            current = world.AddStatic(compound, pose);
        }

        ((IPhysicsWorld)world).Rebase(new Vector3(-100_000, 0, 0));

        Assert.Equal(tick, world.CompletedTick);
        var dynamicRow = Assert.Single(world.ReadCompletedBodies().ToArray(), row => row.logical_id == (ulong)offsetBody.Value);
        Pose livePose = world.GetDynamicPose(offsetBody);
        Assert.Equal(livePose.Position, Vector(dynamicRow.pose.position));
        var orientation = dynamicRow.pose.orientation;
        Assert.Equal(livePose.Orientation, new Quaternion(orientation.x, orientation.y, orientation.z, orientation.w));
        var live = Assert.Single(world.CopyLiveLeafBounds(), row => row.logical_id == (ulong)current.Value && row.leaf_id == 1);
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

    [Fact, Trait("Category", "Native")]
    public void WinchExtendsFromCoincidentAnchorsWithoutGravity()
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        DynamicBodyHandle load = ((IPhysicsWorld)world).AddDynamic(Box, Pose.Identity, DynamicBodyDescription.WithMass(1));
        ((IPhysicsWorld)world).AddConstraint(ConstraintDescription.DistanceJoint(ConstraintAttachment.AtWorld(Vector3.Zero),
            ConstraintAttachment.OnBody(load), Vector3.Zero, Vector3.Zero, 0, 2).WithWinch(1));
        Assert.Equal(Vector3.Zero, ((IPhysicsWorld)world).GetDynamicPose(load).Position);

        for (int tick = 0; tick < 120; ++tick)
            world.Step(Dt);

        Assert.InRange(((IPhysicsWorld)world).GetDynamicPose(load).Position.Length(), 0.95f, 1.05f);
    }

    [Theory, Trait("Category", "Native")]
    [InlineData(false)]
    [InlineData(true)]
    public void KinematicBodiesHaveNonstaticQueryMobility(bool mesh)
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        PhysicsShape shape = mesh
            ? new TriangleMeshShape([new(-1, 0, -1), new(-1, 0, 1), new(1, 0, 1), new(1, 0, -1)], [0, 2, 1, 0, 3, 2])
            : Box;
        var body = world.AddDynamic(shape, Pose.Identity,
            new DynamicBodyDescription(0) { LinearVelocity = Vector3.UnitX });
        world.Step(Dt);
        AssertPosition(Dt * Vector3.UnitX, world.GetDynamicPose(body).Position);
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
        DynamicBodyHandle crate = ((IPhysicsWorld)world).AddDynamic(Box, Pose.At(0.5f * Vector3.UnitY), new DynamicBodyDescription(1));

        var pivot = new Vector3(8, 5, 0);
        DynamicBodyHandle bob = ((IPhysicsWorld)world).AddDynamic(Box, Pose.At(pivot + Vector3.UnitX),
            new DynamicBodyDescription(1) { SleepThreshold = 0 });
        ((IPhysicsWorld)world).AddConstraint(ConstraintDescription.HingeJoint(ConstraintAttachment.AtWorld(pivot),
            ConstraintAttachment.OnBody(bob), Vector3.Zero, -Vector3.UnitX, Vector3.UnitZ, Vector3.UnitZ));

        for (int i = 0; i < 12; ++i)
            world.Step(Dt);
        Assert.True(((IPhysicsWorld)world).IsAwake(crate));
        if (origin != Vector3.Zero)
            seam.Rebase(origin);

        world.Step(Dt);
        var contacts = world.ReadCompletedContacts().Span;
        var witnesses = new Vector3[contacts.Length];
        for (int i = 0; i < witnesses.Length; ++i)
            witnesses[i] = new Vector3(contacts[i].witness_a.x, contacts[i].witness_a.y, contacts[i].witness_a.z) + origin;

        for (int tick = 13; tick <= 120; ++tick)
        {
            if (!((IPhysicsWorld)world).IsAwake(crate))
                return (tick, witnesses, ((IPhysicsWorld)world).GetDynamicPose(bob).Position - (pivot - origin));
            world.Step(Dt);
        }
        return (0, witnesses, default);
    }
}
