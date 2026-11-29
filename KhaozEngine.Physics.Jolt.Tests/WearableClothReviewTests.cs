using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class WearableClothReviewTests
{
    [Fact]
    public void FittedSeedRemainsIndependentOfSkinTargetsThroughBindAndFirstTick()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        using var session = new WearableClothSession(world);
        Vector3[] fitted = [Vector3.Zero, Vector3.UnitX, Vector3.UnitZ];
        Vector3[] skin = Array.ConvertAll(fitted, point => point + Vector3.UnitY);
        var bind = Panel(fitted);
        var pose = new WearableClothPose(1, skin, skin, default);

        Assert.True(session.TryRebind(bind, pose, out var status), status.ToString());
        Assert.Equal(fitted, session.Surface.Current.ToArray());
        Assert.Equal(WearableClothRefusal.None, session.Advance(new(1d / 120, new[] { pose }, pose)).Reason);
        Assert.Equal(fitted, session.Surface.Current.ToArray());
    }

    [Fact]
    public void InstalledPropCannotBeOmittedOrReplacedWithSmallerProof()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        using var session = new WearableClothSession(world);
        Vector3[] fitted = [Vector3.Zero, Vector3.UnitX, Vector3.UnitZ];
        ulong prop = world.InstallClothSupport(new BoxShape(Vector3.One), Pose.Identity, 500, 0);
        var pose = new WearableClothPose(1, fitted, fitted, default);
        var bind = Panel(fitted);

        Assert.False(session.TryRebind(bind, pose, out _));
        var substitute = new WearableClothSupport(prop, Pose.Identity, new(.01f));
        Assert.False(session.TryRebind(bind, pose with { Supports = new[] { substitute } }, out _));
        Assert.Equal(0ul, session.Surface.Generation);
    }

    [Fact]
    public void ClothOnlyColliderIsAbsentFromRigidAndQueryEvidence()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        world.InstallClothSupport(new BoxShape(Vector3.One), Pose.Identity, 500, 0);
        world.Step(1f / 120);

        Assert.Empty(world.ReadCompletedBodies().ToArray());
        Assert.Empty(world.ReadCompletedContacts().ToArray());
        Assert.Empty(world.ReadCompletedLeafBounds().ToArray());
        Assert.False(world.Raycast(3 * Vector3.UnitY, -Vector3.UnitY, 5, out _));
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(.9f)]
    public void DrivenContactMeasuresLoadAndCapsBothFrictionDeltas(float friction)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        using var session = new WearableClothSession(world);
        Vector3[] fitted = [new(0, .00075f, 0), new(.2f, .00075f, 0), new(0, .00075f, .2f)];
        var bind = Panel(fitted) with { StaticFriction = friction, KineticFriction = friction };
        Pose start = Pose.At(new Vector3(0, -.1f, 0));
        ulong plate = world.InstallClothSupport(new BoxShape(new(1, .1f, 1)), start, 501, 1);
        var pose = new WearableClothPose(1, fitted, fitted, new[] { world.ClothSupportAt(plate, start) });
        Assert.True(session.TryRebind(bind, pose, out var status), status.ToString());
        var moved = pose with { Supports = new[] { world.ClothSupportAt(plate, Pose.At(start.Position + new Vector3(.02f, .08f, 0))) } };
        session.Advance(new(1d / 120, new[] { moved }, moved));

        var reading = session.NativeContactEvidence[0].contact;
        Assert.Equal(plate, reading.support);
        Assert.True(reading.normal_response > .04f);
        var displacement = JoltPhysicsWorld.Vector(reading.friction_delta);
        var velocity = JoltPhysicsWorld.Vector(reading.friction_velocity_delta);
        float minimum = friction == 0 ? 0 : .00099f;
        float maximum = friction == 0 ? 0 : .001001f;
        Assert.InRange(displacement.Length(), minimum, maximum);
        Assert.InRange(velocity.Length() / 120, minimum, maximum);
    }

    [Fact]
    public void RefusedTickKeepsPublishedGenerationUntilAValidatedRecovery()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        using var session = new WearableClothSession(world);
        Vector3[] fitted = [Vector3.Zero, .2f * Vector3.UnitX, .2f * Vector3.UnitZ];
        var bind = Panel(fitted);
        var below = Pose.At(-Vector3.UnitY);
        ulong blade = world.InstallClothSupport(new BoxShape(new(.5f, .01f, .5f)), below, 502, 0);
        var opening = new WearableClothPose(1, fitted, fitted, new[] { world.ClothSupportAt(blade, below) });
        Assert.True(session.TryRebind(bind, opening, out var status), status.ToString());
        ulong generation = session.Surface.Generation;
        Vector3[] visible = session.Surface.Current.ToArray();

        var above = opening with { Supports = new[] { world.ClothSupportAt(blade, Pose.At(Vector3.UnitY)) } };
        status = session.Advance(new(1d / 120, new[] { above }, above));
        Assert.Equal(WearableClothRefusal.VisibleSupport, status.Reason);
        Assert.Equal(1, session.RefusedSinceTick);
        Assert.Equal(1ul, world.CompletedTick);
        Assert.Equal(generation, session.Surface.Generation);
        Assert.Equal(visible, session.Surface.Current.ToArray());

        status = session.Advance(new(1.5d / 120, default, above));
        Assert.Equal(WearableClothRefusal.RefusedInterval, status.Reason);
        Assert.Equal(generation, session.Surface.Generation);

        status = session.Advance(new(2d / 120, new[] { above }, above));
        Assert.Equal(WearableClothRefusal.RefusedInterval, status.Reason);
        Assert.Equal(generation, session.Surface.Generation);

        status = session.Advance(new(3d / 120, new[] { above }, above));
        Assert.Equal(WearableClothRefusal.None, status.Reason);
        Assert.True(status.Recovered);
        Assert.Equal(0, session.RefusedSinceTick);
        Assert.True(session.Surface.Generation > generation);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void InstalledPropHitsLiningOuterAndRimIndependently(int face)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        using var session = new WearableClothSession(world);
        Vector3[] panel = [new(-.3f, 0, .02f), new(.3f, 0, .02f), new(0, .6f, .02f)];
        Vector3[] visible = [new(-.3f, 0, 0), new(.3f, 0, 0), new(0, .6f, 0),
            new(-.3f, 0, .04f), new(.3f, 0, .04f), new(0, .6f, .04f)];
        var bind = Panel(panel) with { VisibleFaces = [new(0, 1, 2), new(3, 5, 4), new(0, 3, 1), new(1, 3, 4)] };
        Vector3 center = face switch
        {
            0 => new(0, .2f, 0),
            1 => new(0, .2f, .04f),
            _ => new(-.18f, 0, .01f),
        };
        Pose prop = Pose.At(center);
        ulong body = world.InstallClothSupport(new SphereShape(.004f), prop, 503, 0, cosmeticOnly: false);
        var pose = new WearableClothPose(1, panel, visible, new[] { world.ClothSupportAt(body, prop) });

        Assert.False(session.TryRebind(bind, pose, out var status));
        Assert.Equal(WearableClothRefusal.VisibleSupport, status.Reason);
        Assert.Equal(body, status.Witness.Support);
        Assert.Equal(face, status.Witness.Face);
        Assert.InRange(status.Witness.SignedDistance, -.004001f, -.003999f);
    }

    [Fact]
    public void RotationAloneCanCrossAnInstalledConvexSupportBetweenClearEndpoints()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        using var session = new WearableClothSession(world);
        Vector3[] panel = [new(.3f, -.04f, -.04f), new(.3f, .04f, -.04f), new(.3f, 0, .04f)];
        var bind = Panel(panel);
        Pose start = new(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -.6f));
        Pose end = new(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .6f));
        Vector3[] vertices =
        [
            new(-.31f, -.009f, -.01f), new(-.31f, -.009f, .01f),
            new(-.31f, .009f, -.01f), new(-.31f, .009f, .01f),
            new(.31f, -.009f, -.01f), new(.31f, -.009f, .01f),
            new(.31f, .009f, -.01f), new(.31f, .009f, .01f),
        ];
        ulong rotor = world.InstallClothSupport(new ConvexHullShape(vertices), start, 504, 0);
        var pose = new WearableClothPose(1, panel, panel, new[] { world.ClothSupportAt(rotor, start) });
        var finish = pose with { Supports = new[] { world.ClothSupportAt(rotor, end) } };
        Assert.True(session.TryRebind(bind, pose, out var status), status.ToString());
        Assert.True(new ClothVisibleSurfaceOracle(bind).TryStage(new(0, default, finish), panel, out _));
        var registered = pose.Supports.Span[0];
        vertices[0] = new Vector3(100);
        Assert.Equal(registered.HullVertices, world.ClothSupportAt(rotor, start).HullVertices);
        Assert.True(.31f * MathF.Cos(.6f) + .009f * MathF.Sin(.6f) < .3f);

        status = session.Advance(new(1d / 120, new[] { finish }, finish));
        Assert.Equal(WearableClothRefusal.VisibleSupport, status.Reason);
        Assert.Equal(rotor, status.Witness.Support);
        Assert.Equal(.5f, status.Witness.Fraction);
    }

    [Fact]
    public void CleanMeasuredScoreCannotEraseAWarmupRefusal()
    {
        var receipt = new ClothQualificationReceipt(flat: true, batch: false)
        {
            Score = new(ClothFailure.None, null, [], [], 0, 0, 0, 0, .04f, 0, .02f, 0, 0, 0, 0, 0, 0),
        };
        Assert.True(receipt.Passed);
        receipt.Observe(.2, new(WearableClothRefusal.VisibleSupport, 1, 1));
        receipt.Observe(8, new(WearableClothRefusal.None, 1, 1));

        Assert.False(receipt.Passed);
        Assert.Equal(.2, receipt.FirstRefusal!.Value.Time);
    }

    internal static WearableClothBind Panel(Vector3[] fitted) => new(1,
        Array.ConvertAll(fitted, point => new WearableClothNode(point, point, 1, 4, 0, 0,
            (ulong)Array.IndexOf(fitted, point))),
        [new(0, 2, 1)], [], [], [], [new(0, 2, 1)], .00075f, 0, 0, 0);
}
