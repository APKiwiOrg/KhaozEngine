using System;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class WearableClothContactWindowTests
{
    [Theory]
    [InlineData(10f)]
    [InlineData(1000000f)]
    public void WarpCompressionHasNoShearEnergy(float shearStiffness)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        using var session = new WearableClothSession(world);
        Vector3[] rest = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY];
        var bind = WearableClothReviewTests.Panel(rest) with
        {
            MaterialCoordinates = ImmutableArray.Create(Vector2.Zero, Vector2.UnitX, Vector2.UnitY),
            Stiffness = new(28800, 28800, shearStiffness),
        };
        bind.Nodes[0] = bind.Nodes[0] with { MaxDistance = 0 };
        bind.Nodes[1] = bind.Nodes[1] with { MaxDistance = 0 };
        bind.Nodes[2] = bind.Nodes[2] with { Fitted = .99f * Vector3.UnitY };
        var pose = new WearableClothPose(1, rest, rest, default);
        Assert.True(session.TryRebind(bind, pose, out var status), status.ToString());
        Assert.Equal(WearableClothRefusal.None, session.Advance(new(1d / 120, new[] { pose }, pose)).Reason);
        // The area of 0.5 and unit inverse mass give alpha = 1 for this tick.
        Assert.InRange(session.CurrentMaterial[2].Y, .99499f, .99501f);
        Assert.InRange(MathF.Abs(session.CurrentMaterial[2].X), 0, .000001f);
    }

    [Fact]
    public void InteriorSweepWitnessCanClearARecoverableGrazingPass()
    {
        Vector3[] nodes = [new(-.015f, 0, -.015f), new(.015f, 0, -.015f), new(0, 0, .015f)];
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        using var session = new WearableClothSession(world);
        var bind = WearableClothReviewTests.Panel(nodes) with { StaticFriction = .5f, KineticFriction = .3f };
        Pose start = Pose.At(new(-.1f, .0497f, 0)), end = Pose.At(new(.1f, .0497f, 0));
        ulong sphere = world.InstallClothSupport(new SphereShape(.05f), start, 307, 0);
        var opening = new WearableClothPose(1, nodes, nodes, new[] { world.ClothSupportAt(sphere, start) });
        Assert.True(session.TryRebind(bind, opening, out var status), status.ToString());
        var closing = opening with { Supports = new[] { world.ClothSupportAt(sphere, end) } };
        var frame = new WearableClothFrame(1d / 120, new[] { closing }, closing);
        Assert.Equal(WearableClothRefusal.None, session.Advance(frame).Reason);
        Assert.InRange(session.RawContact.Witness.Fraction, .499f, .501f);
        Assert.InRange(session.RawContact.Witness.SignedDistance, -.000301f, -.000299f);
        var proof = new ClothVisibleSurfaceOracle(bind);
        Assert.True(proof.TryStage(new(0, default, opening), nodes, out var initial));
        proof.Accept(initial, opening.Supports.Span);
        Assert.True(proof.TryStage(frame, session.CurrentMaterial, out _));
        Assert.Contains(session.NativeContactEvidence.ToArray(), particle =>
            particle.contact.normal_response > 0 && particle.velocity.y < 0 && particle.velocity.x > 0);
        Assert.Contains(session.CaptureWitnesses(), row =>
            row.Support == sphere && row.SupportMotion.X > .19f && row.Load > 0 && row.Normal.Y < -.99f);
    }

    [Fact]
    public void FallbackOpeningSweepsAcrossRepresentedStatic()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });
        using var session = new WearableClothSession(world);
        world.AddStatic(new BoxShape(new(.5f)), Pose.Identity);
        Vector3[] nodes = [new(0, 2, 0), new(.2f, 2, 0), new(0, 2, .2f)];
        var bind = WearableClothReviewTests.Panel(nodes) with { VisibleFaces = [new(3, 4, 5)] };
        var below = nodes.Select(p => p - 4 * Vector3.UnitY);
        var opening = new WearableClothPose(1, nodes, nodes.Concat(below).ToArray(), default);
        Assert.True(session.TryRebind(bind, opening, out var status), status.ToString());
        ulong accepted = session.Surface.Generation;
        var closing = opening with { Fallback = nodes.Concat(nodes).ToArray() };
        status = session.Advance(new(1d / 120, new[] { closing }, closing));
        Assert.Equal(WearableClothRefusal.VisibleSupport, status.Reason);
        Assert.Equal(accepted, session.Surface.Generation);
    }

    [Fact]
    public void GravityDragPredictionDiscoversFirstRadiusContact()
    {
        var (height, _, contact) = OnPlate(.00125f, 1);
        Assert.True(contact);
        Assert.InRange(height, .000749f, .000751f);
    }

    [Fact]
    public void FrictionlessParticleRetainsFreeTangentialTravel()
    {
        var (_, travel, contact) = OnPlate(.00074f, 0);
        Assert.True(contact);
        const float freeTravel = .5f * (1 + 1f / WearableClothSession.SolverIterations) * 9.81f / (120 * 120);
        Assert.InRange(travel, freeTravel - .000003f, freeTravel + .000003f);
    }

    [Fact]
    public void ClearApproachingFaceReceivesPhysicalLoadInsideAuthoredRadius()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        using var session = new WearableClothSession(world);
        Vector3[] nodes = [new(-.1f, .05065f, -.1f), new(.1f, .05065f, -.1f), new(0, .05065f, .1f)];
        var bind = WearableClothReviewTests.Panel(nodes);
        ulong id = world.InstallClothSupport(new SphereShape(.05f), Pose.Identity, 306, 0);
        var pose = new WearableClothPose(1, nodes, nodes, new[] { world.ClothSupportAt(id, Pose.Identity) });
        Assert.True(session.TryRebind(bind, pose, out var status), status.ToString());
        Assert.Equal(WearableClothRefusal.None, session.Advance(new(1d / 120, new[] { pose }, pose)).Reason);
        Assert.Contains(session.NativeContactEvidence.ToArray(), v => v.contact.normal_response > 0);
    }

    [Fact]
    public void EdgeProjectionConsumesTheSharedFitAllowance()
    {
        Vector3[] nodes = [new(-.05f, .0495f, -.025f), new(.05f, .0495f, -.025f), new(0, .0495f, .025f)];
        var bind = WearableClothReviewTests.Panel(nodes) with
        {
            Edges = Enumerable.Repeat(new WearableClothEdge(0, 1, .1f, 0), 32768).ToArray(),
        };
        var support = new WearableClothSupport(1, Pose.Identity, Vector3.Zero, .05f);
        var pose = new WearableClothPose(1, nodes, nodes, new[] { support });
        var proof = new ClothVisibleSurfaceOracle(bind);
        Vector3[] corrected = (Vector3[])nodes.Clone();
        Assert.False(proof.TryFit(new(0, default, pose), corrected, out var candidate, out _));
        Assert.Equal(WearableClothRefusal.WorkLimit, candidate.Refusal);
        Assert.Equal(nodes, corrected);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FaceSlidingAcrossASmallStaticFeatureReceivesFriction(bool mesh)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = new(3, -9.81f, 0) });
        using var session = new WearableClothSession(world);
        Vector3[] nodes = [new(-.1f, .0007f, -.1f), new(.1f, .0007f, -.1f), new(0, .0007f, .1f)];
        var bind = WearableClothReviewTests.Panel(nodes) with { StaticFriction = .8f, KineticFriction = .5f };
        if (mesh)
            world.AddStatic(new TriangleMeshShape([new(-.01f, 0, -.01f), new(0, 0, .01f), new(.01f, 0, -.01f)],
                [0, 1, 2]), Pose.Identity);
        else
            world.AddStatic(new BoxShape(new(.01f)), Pose.At(new(0, -.01f, 0)));
        var pose = new WearableClothPose(1, nodes, nodes, default);
        Assert.True(session.TryRebind(bind, pose, out var status), status.ToString());
        Assert.Equal(WearableClothRefusal.None, session.Advance(new(1d / 120, new[] { pose }, pose)).Reason);
        Assert.Contains(session.NativeContactEvidence.ToArray(), v =>
            v.contact.normal_response > 0 && v.contact.friction_velocity_delta.x < 0);
    }

    [Fact]
    public void OrdinaryAndRegisteredPlateGiveTheSameTangentialResponse()
    {
        var ordinary = Slide(false);
        var registered = Slide(true);
        Assert.True(registered.Friction < -.00001f);
        Assert.InRange(MathF.Abs(ordinary.Travel - registered.Travel), 0, .000001f);
        Assert.InRange(MathF.Abs(ordinary.Friction - registered.Friction), 0, .000001f);

        static (float Travel, float Friction) Slide(bool registered)
        {
            using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = new(3, -9.81f, 0) });
            using var session = new WearableClothSession(world);
            Vector3[] nodes = [new(0, .00074f, 0), new(.1f, .00074f, 0), new(0, .00074f, .1f)];
            var bind = WearableClothReviewTests.Panel(nodes) with { StaticFriction = .8f, KineticFriction = .5f };
            var plate = new BoxShape(new(1, .1f, 1));
            var pose = new WearableClothPose(1, nodes, nodes, default);
            var location = Pose.At(new(0, -.1f, 0));
            if (registered)
            {
                ulong body = world.InstallClothSupport(plate, location, 308, 0);
                pose = pose with { Supports = new[] { world.ClothSupportAt(body, location) } };
            }
            else
                world.AddStatic(plate, location);
            Assert.True(session.TryRebind(bind, pose, out var status), status.ToString());
            Assert.Equal(WearableClothRefusal.None, session.Advance(new(1d / 120, new[] { pose }, pose)).Reason);
            var particle = session.NativeContactEvidence[0];
            Assert.True(particle.contact.normal_response > 0);
            return (particle.current.x, particle.contact.friction_delta.x);
        }
    }

    [Fact]
    public void CollapsedMetricKeepsItsGenerationWhileTheSharedWorldAdvances()
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        using var invalid = new WearableClothSession(world);
        using var healthy = new WearableClothSession(world);
        Vector3[] nodes = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY];
        var bind = WearableClothReviewTests.Panel(nodes) with
        {
            MaterialCoordinates = ImmutableArray.Create(Vector2.Zero, Vector2.UnitX, Vector2.UnitY),
            Stiffness = new(28800),
        };
        bind.Nodes[0] = bind.Nodes[0] with { MaxDistance = 0 };
        bind.Nodes[1] = bind.Nodes[1] with { MaxDistance = 0 };
        var pose = new WearableClothPose(1, nodes, nodes, default);
        Assert.True(invalid.TryRebind(bind, pose, out var status), status.ToString());
        Assert.True(healthy.TryRebind(WearableClothReviewTests.Panel(nodes), pose, out status), status.ToString());
        ulong old = invalid.Surface.Generation, other = healthy.Surface.Generation;
        var collapsed = pose with { Skin = new[] { Vector3.Zero, Vector3.Zero, Vector3.UnitY } };
        WearableClothSession[] sessions = [invalid, healthy];
        WearableClothStatus[] outcomes = new WearableClothStatus[2];
        WearableClothSession.AdvanceBatch(sessions,
            [new(1d / 120, new[] { collapsed }, collapsed), new(1d / 120, new[] { pose }, pose)], outcomes);
        Assert.Equal(WearableClothRefusal.InvalidMaterial, outcomes[0].Reason);
        Assert.Equal(old, invalid.Surface.Generation);
        Assert.Equal(WearableClothRefusal.None, outcomes[1].Reason);
        Assert.True(healthy.Surface.Generation > other);
        Assert.True(healthy.CurrentMaterial[0].Y < nodes[0].Y);
        Assert.Equal(1ul, world.CompletedTick);
        for (int tick = 2; tick <= 3; tick++)
        {
            var frame = new WearableClothFrame(tick / 120d, new[] { pose }, pose);
            WearableClothSession.AdvanceBatch(sessions, [frame, frame], outcomes);
            Assert.Equal(WearableClothRefusal.None, outcomes[1].Reason);
        }
        Assert.Equal(WearableClothRefusal.None, outcomes[0].Reason);
        Assert.True(invalid.Surface.Generation > old);
        Assert.Equal(3ul, world.CompletedTick);
    }

    private static (float Height, float Travel, bool Contact) OnPlate(float y, float drag)
    {
        using var world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = new(9.81f, -9.81f, 0) });
        using var session = new WearableClothSession(world);
        Vector3[] nodes = [new(0, y, 0), new(.1f, y, 0), new(0, y, .1f)];
        var bind = WearableClothReviewTests.Panel(nodes) with { NormalAirDrag = drag };
        Pose plate = Pose.At(new(0, -.1f, 0));
        ulong id = world.InstallClothSupport(new BoxShape(new(1, .1f, 1)), plate, 305, 0);
        var pose = new WearableClothPose(1, nodes, nodes, new[] { world.ClothSupportAt(id, plate) });
        Assert.True(session.TryRebind(bind, pose, out var status), status.ToString());
        Assert.Equal(WearableClothRefusal.None, session.Advance(new(1d / 120, new[] { pose }, pose)).Reason);
        Vector3 point = session.CurrentMaterial[0];
        return (point.Y, point.X, session.NativeContactEvidence[0].contact.support == id);
    }
}
