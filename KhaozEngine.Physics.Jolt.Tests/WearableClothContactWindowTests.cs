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
        var proof = new ClothVisibleSurfaceOracle(WearableClothReviewTests.Panel(nodes));
        var sphere = new WearableClothSupport(1, Pose.At(new(-.1f, .0497f, 0)), Vector3.Zero, .05f);
        var opening = new WearableClothPose(1, nodes, nodes, new[] { sphere });
        Assert.True(proof.TryStage(new(0, default, opening), nodes, out var initial));
        proof.Accept(initial, opening.Supports.Span);
        var closing = opening with { Supports = new[] { sphere with { Pose = Pose.At(new(.1f, .0497f, 0)) } } };
        var frame = new WearableClothFrame(1d / 120, default, closing);
        Vector3[] material = (Vector3[])nodes.Clone();
        Assert.True(proof.TryFit(frame, material, out var candidate, out var raw), candidate.Status.ToString());
        Assert.InRange(raw.Witness.Fraction, .01f, .99f);
        Assert.True(proof.TryStage(frame, material, out _));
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
