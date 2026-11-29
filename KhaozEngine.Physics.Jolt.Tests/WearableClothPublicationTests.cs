using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class WearableClothPublicationTests
{
    [Fact]
    public void CompatibleRebindCannotPublishAStrainRefusal()
    {
        using var world = CreateWorld();
        using var session = new WearableClothSession(world);
        var (bind, opening, stretched) = Band();
        Assert.True(session.TryRebind(bind, opening, out _));
        var accepted = session.Surface;

        Assert.Equal(WearableClothRefusal.ExcessStrain,
            session.Advance(new(1d / 120, new[] { stretched }, stretched)).Reason);
        Assert.False(session.TryRebind(bind, stretched with { Epoch = 2 }, out var status));
        Assert.Equal(WearableClothRefusal.ExcessStrain, status.Reason);
        Assert.Equal(accepted.Generation, session.Surface.Generation);
        Assert.Equal(accepted.Current.ToArray(), session.Surface.Current.ToArray());
    }

    [Fact]
    public void FractionalFrameAt144HzCannotPublishAnOverstrainedBand()
    {
        using var world = CreateWorld();
        using var session = new WearableClothSession(world);
        var (bind, opening, stretched) = Band();
        Assert.True(session.TryRebind(bind, opening, out _));
        const int rate = 144;
        var ticks = new[] { opening, opening, opening, opening };
        Assert.Equal(WearableClothRefusal.None, session.Advance(new(5d / rate, ticks, opening)).Reason);
        ulong accepted = session.Surface.Generation;

        double fractionalFrame = 6 * (double)(1f / rate) / (1f / 120) / 120;
        Assert.Equal(WearableClothRefusal.ExcessStrain, session.Advance(new(fractionalFrame, default, stretched)).Reason);
        Assert.Equal(accepted, session.Surface.Generation);
        Assert.Equal(4ul, world.CompletedTick);
    }

    [Fact]
    public void RetainedRebindChecksAStaticBetweenDisplayAndReplacement()
    {
        using var world = CreateWorld();
        using var session = new WearableClothSession(world);
        var (bind, opening, _) = Band();
        Assert.True(session.TryRebind(bind, opening, out _));

        Vector3[] displaced = Array.ConvertAll(opening.Fallback.ToArray(), point => point + .2f * Vector3.UnitY);
        var display = opening with { Fallback = displaced };
        Assert.Equal(WearableClothRefusal.None, session.Advance(new(1d / 144, default, display, ClothWeight: 0)).Reason);
        var accepted = session.Surface;
        Assert.Equal(displaced, accepted.Current.ToArray());

        world.AddStatic(new BoxShape(new(.1f, .01f, .1f)), Pose.At(new(.035f, .1f, .035f)));
        Assert.False(session.TryRebind(bind, opening with { Epoch = 2 }, out var refusal));
        Assert.Equal(WearableClothRefusal.VisibleSupport, refusal.Reason);
        Assert.NotEqual(0ul, refusal.Witness.Support);
        Assert.Equal(accepted.Generation, session.Surface.Generation);
        Assert.Equal(displaced, session.Surface.Current.ToArray());
    }

    private static JoltPhysicsWorld CreateWorld() =>
        JoltPhysicsWorld.Create(JoltWorldOptions.Default with { Gravity = Vector3.Zero });

    private static (WearableClothBind Bind, WearableClothPose Opening, WearableClothPose Stretched) Band()
    {
        Vector3[] rest = [Vector3.Zero, .1f * Vector3.UnitX, .1f * Vector3.UnitZ];
        Vector3[] stretched = [rest[0], rest[1] + .005f * Vector3.UnitX, rest[2]];
        var bind = WearableClothReviewTests.Panel(rest) with { Edges = [new(0, 1, .1f, 0)] };
        bind.Nodes[0] = bind.Nodes[0] with { MaxDistance = 0 };
        bind.Nodes[1] = bind.Nodes[1] with { MaxDistance = 0 };
        return (bind, new(1, rest, rest, default), new(1, stretched, stretched, default));
    }
}
