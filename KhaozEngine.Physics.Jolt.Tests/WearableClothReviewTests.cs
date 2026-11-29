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
        Vector3[] fitted = [new(.2f, 0, .2f), new(.4f, 0, .2f), new(.2f, 0, .4f)];
        ulong prop = world.InstallClothSupport(new BoxShape(Vector3.One), Pose.Identity, 500, 0);
        var pose = new WearableClothPose(1, fitted, fitted, default);
        var bind = Panel(fitted);

        Assert.False(session.TryRebind(bind, pose, out var omitted));
        Assert.Equal(WearableClothRefusal.SupportValidation, omitted.Reason);
        var substitute = new WearableClothSupport(prop, Pose.Identity, new(.01f));
        Assert.True(new ClothVisibleSurfaceOracle(bind).TryStage(
            new(0, default, pose with { Supports = new[] { substitute } }), fitted, out _));
        Assert.False(session.TryRebind(bind, pose with { Supports = new[] { substitute } }, out var forged));
        Assert.Equal(WearableClothRefusal.SupportValidation, forged.Reason);
        Assert.Equal(0ul, session.Surface.Generation);
    }

    [Fact]
    public void ExistingStaticBlocksFitWithEmptyRegistry()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        using var session = new WearableClothSession(world);
        Vector3[] points = [new(.1f, 0, .1f), new(.3f, 0, .1f), new(.1f, 0, .3f)];
        world.AddStatic(new BoxShape(Vector3.One), Pose.Identity);
        var pose = new WearableClothPose(1, points, points, default);

        Assert.False(session.TryRebind(Panel(points), pose, out var result));
        Assert.Equal(WearableClothRefusal.VisibleSupport, result.Reason);
        Assert.Equal(0ul, session.Surface.Generation);
    }

    [Fact]
    public void CorrectedMaterialIsTheNextNativeOpening()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        using var session = new WearableClothSession(world);
        Vector3[] points = [new(-.05f, .0495f, -.025f), new(.05f, .0495f, -.025f), new(0, .0495f, .05f)];
        Pose support = Pose.At(-.002f * Vector3.UnitY);
        ulong body = world.InstallClothSupport(new SphereShape(.05f), support, 505, 0);
        var pose = new WearableClothPose(1, points, points, new[] { world.ClothSupportAt(body, support) });
        Assert.True(session.TryRebind(Panel(points), pose, out var status), status.ToString());

        var moved = pose with
        {
            Supports = new[] { world.ClothSupportAt(body, Pose.Identity) },
        };
        status = session.Advance(new(1d / 120, new[] { moved }, moved));
        Assert.Equal(WearableClothRefusal.None, status.Reason);
        Assert.Equal(WearableClothRefusal.VisibleSupport, session.RawContact.Reason);
        var corrected = session.CurrentMaterial.ToArray();
        Assert.True(corrected[0].Y - session.NativeContactEvidence[0].contact.before_friction.y > .0001f);

        float upwardTravel = session.NativeContactEvidence[0].velocity.y / 120;
        var retreat = pose;
        status = session.Advance(new(2d / 120, new[] { retreat }, retreat));
        Assert.Equal(WearableClothRefusal.None, status.Reason);
        for (int i = 0; i < corrected.Length; i++)
            Assert.Equal(corrected[i], JoltPhysicsWorld.Vector(session.NativeContactEvidence[i].previous));

        float expectedGravity = 9.81f * (17f / 32f) / (120 * 120);
        float expectedHeight = corrected[0].Y + upwardTravel - expectedGravity;
        Assert.InRange(session.NativeContactEvidence[0].current.y, expectedHeight - .00012f, expectedHeight + .00012f);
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
    public void InwardSkinMotionDoesNotCancelTheRecordedContactLoad()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        using var session = new WearableClothSession(world);
        Vector3[] nodes = [new(0, .00075f, 0), new(.2f, .00075f, 0), new(0, .00075f, .2f)];
        var bind = Panel(nodes);
        bind = bind with { Nodes = Array.ConvertAll(bind.Nodes, n => n with { MaxDistance = .01f }) };
        Pose floor = Pose.At(new(0, -.1f, 0));
        ulong support = world.InstallClothSupport(new BoxShape(new(1, .1f, 1)), floor, 1005, 0);
        var opening = new WearableClothPose(1, nodes, nodes, new[] { world.ClothSupportAt(support, floor) });
        Assert.True(session.TryRebind(bind, opening, out var status), status.ToString());

        var inward = opening with { Skin = Array.ConvertAll(nodes, position => position - .014f * Vector3.UnitY) };
        session.Advance(new(1d / 120, new[] { inward }, inward));
        var reading = session.NativeContactEvidence[0];
        Assert.Equal(support, reading.contact.support);
        Assert.InRange(MathF.Abs(reading.current.y - reading.previous.y), 0, .000001f);
        Assert.True(reading.contact.normal_response > .001f);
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

        Vector3 shift = new(3, 1, 4);
        Vector3[] shifted = Array.ConvertAll(fitted, n => n + shift);
        above = new WearableClothPose(2, shifted, shifted, new[] { world.ClothSupportAt(blade, Pose.At(Vector3.UnitY + shift)) });
        Assert.Equal(WearableClothRefusal.None, session.Rebase(shift, above).Reason);
        Assert.Equal(1, session.RefusedSinceTick);
        Assert.Equal(generation, session.Surface.Generation);
        Assert.Equal(Array.ConvertAll(visible, n => n + shift), session.Surface.Current.ToArray());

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
        Assert.True(status.Witness.Fraction is > 0 and < 1);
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

    [Fact]
    public void RemovedOutfitColliderStopsSupportingNativeParticles()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        using var session = new WearableClothSession(world);
        Vector3[] nodes = [new(0, .00075f, 0), new(.2f, .00075f, 0), new(0, .00075f, .2f)];
        var bind = Panel(nodes);
        Pose floor = Pose.At(new(0, -.1f, 0));
        ulong old = world.InstallClothSupport(new BoxShape(new(.5f, .1f, .5f)), floor, 1001, 0);
        var pose = new WearableClothPose(1, nodes, nodes, new[] { world.ClothSupportAt(old, floor) });
        Assert.True(session.TryRebind(bind, pose, out var status), status.ToString());
        Assert.Equal(WearableClothRefusal.None, session.Advance(new(1d / 120, new[] { pose }, pose)).Reason);
        Assert.Equal(old, session.NativeContactEvidence[0].contact.support);

        world.RemoveCosmeticClothSupport(old);
        Pose unused = Pose.At(new(6, -.1f, 0));
        ulong replacement = world.InstallClothSupport(new BoxShape(new(.5f, .1f, .5f)), unused, 1002, 0);
        var changed = pose with { Epoch = 2, Supports = new[] { world.ClothSupportAt(replacement, unused) } };
        Assert.True(session.TryRebind(bind with { Source = 2 }, changed, out status), status.ToString());
        Assert.Equal(WearableClothRefusal.None, session.Advance(new(2d / 120, new[] { changed }, changed)).Reason);
        Assert.Equal(0ul, session.NativeContactEvidence[0].contact.support);
        Assert.True(session.NativeContactEvidence[0].current.y < nodes[0].Y);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FaceFitRespectsMaxDistanceAndBackstop(bool backstop)
    {
        Vector3[] nodes = [new(-.05f, .0495f, -.025f), new(.05f, .0495f, -.025f), new(0, .0495f, .025f)];
        var bind = Panel(nodes);
        bind = bind with { Nodes = Array.ConvertAll(bind.Nodes, n => n with
        {
            MaxDistance = backstop ? .1f : .0001f, BackstopRadius = backstop ? .01f : 0,
        }) };
        float centerY = backstop ? .099f : 0;
        var support = new WearableClothSupport(1, Pose.At(new Vector3(0, centerY, 0)), Vector3.Zero, .05f);
        var pose = new WearableClothPose(1, nodes, nodes, new[] { support });
        var proof = new ClothVisibleSurfaceOracle(bind);
        Vector3[] corrected = (Vector3[])nodes.Clone();

        Assert.False(proof.TryFit(new(0, default, pose), corrected, out var candidate, out var raw));
        Assert.Equal(WearableClothRefusal.VisibleSupport, raw.Reason);
        Assert.Equal(WearableClothFitFailure.SkinConstraint, candidate.Status.FitFailure);
        Assert.Equal(nodes, corrected);
    }

    [Fact]
    public void ProjectionAndReproofShareTheNarrowCandidateBudget()
    {
        Vector3[] nodes = [new(-.05f, .0495f, -.025f), new(.05f, .0495f, -.025f), new(0, .0495f, .025f)];
        var repeated = new WearableClothTriangle[350];
        Array.Fill(repeated, new WearableClothTriangle(0, 2, 1));
        var bind = Panel(nodes) with { VisibleFaces = repeated };
        var support = new WearableClothSupport(1, Pose.Identity, Vector3.Zero, .05f);
        var pose = new WearableClothPose(1, nodes, nodes, new[] { support });
        Vector3[] corrected = (Vector3[])nodes.Clone();
        var proof = new ClothVisibleSurfaceOracle(bind);

        Assert.False(proof.TryFit(new(0, default, pose), corrected, out var candidate, out var raw));
        Assert.Equal(WearableClothRefusal.VisibleSupport, raw.Reason);
        Assert.Equal(WearableClothRefusal.WorkLimit, candidate.Refusal);
        Assert.Equal(512, candidate.Status.NarrowCandidates);
        Assert.Equal(nodes, corrected);
    }

    [Fact]
    public void ArticulatedLowerCapsuleCrossesReconstructedLayersWhileProxyStaysClear()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        using var session = new WearableClothSession(world);
        Vector3[] nodes = [new(-.2f, -.2f, 0), new(0, .2f, 0), new(.2f, -.2f, 0)];
        Vector3[] fallback = new Vector3[6];
        var detail = new WearableClothDetail[6];
        Vector3[] unit = [Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ];
        for (int i = 0; i < 3; i++)
        {
            detail[i] = new(i, 0, unit[i], .025f);
            detail[i + 3] = new(i + 3, 0, unit[i], .03f);
        }
        var bind = Panel(nodes) with { VisibleFaces = [new(0, 1, 2), new(3, 5, 4)], Detail = detail };
        Pose lower = new(new(0, -.4f, .025f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .2f));
        Pose upper = new(new(0, .4f, .025f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -.2f));
        ulong body = world.InstallClothSupport(new CapsuleShape(.003f, .075f), lower, 1003, 0);
        var open = new WearableClothPose(1, nodes, fallback, new[] { world.ClothSupportAt(body, lower) });
        var close = open with { Supports = new[] { world.ClothSupportAt(body, upper) } };
        Assert.True(session.TryRebind(bind, open, out var status), status.ToString());
        Assert.True(new ClothVisibleSurfaceOracle(bind).TryStage(new(0, default, close), nodes, out _));
        var proxy = new ClothVisibleSurfaceOracle(Panel(nodes));
        var proxyOpen = open with { Fallback = nodes };
        Assert.True(proxy.TryStage(new(0, default, proxyOpen), nodes, out var accepted));
        proxy.Accept(accepted, proxyOpen.Supports.Span);
        Assert.True(proxy.TryStage(new(1d / 120, default, close with { Fallback = nodes }), nodes, out _));

        status = session.Advance(new(1d / 120, new[] { close }, close));
        Assert.Equal(WearableClothRefusal.VisibleSupport, status.Reason);
        Assert.Equal(body, status.Witness.Support);
        Assert.True(status.Witness.Fraction is > 0 and < 1);
        Assert.Equal(0, status.Witness.Face);
    }

    internal static WearableClothBind Panel(Vector3[] fitted) => new(1,
        Array.ConvertAll(fitted, point => new WearableClothNode(point, point, 1, 4, 0, 0,
            (ulong)Array.IndexOf(fitted, point))),
        [new(0, 2, 1)], [], [], [], [new(0, 2, 1)], .00075f, 0, 0, 0);
}
