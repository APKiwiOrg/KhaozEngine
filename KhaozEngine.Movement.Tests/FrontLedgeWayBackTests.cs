using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Movement;

/// <summary>Bodies that hang on a ledge without room for a stand, beside a ledge that lies a step lower.</summary>
public sealed class FrontLedgeWayBackTests
{
    private static readonly MoveTuning Tuning = ContactDropFixture.Tuning with { CapsuleRadius = 0.3f, WalkSpeed = 2f, RunSpeed = 4f };
    private static readonly Vector3 Up = new(0f, Tuning.CapsuleHalfHeight, 0f);

    // Every rise is a step that the body can take: from the ground to the front ledge, and from there to the carrying one.
    [Theory]
    [Trait("Issue", "2595")]
    [InlineData(0.11f, -0.15f, 0.25f, 0.3f)]
    [InlineData(0.11f, -0.15f, 0.36f, 0.37f)]
    [InlineData(-0.05f, 0.01f, 0.25f, 0.3f)]
    [InlineData(0.03f, -0.07f, 0.25f, 0.3f, 1f, 0.3f)]
    public void ABodyBesideALowerLedgeComesBackToIt(float x, float z, float lower, float drop,
        float cell = 0.25f, float offset = 0f)
    {
        float high = drop + lower;
        using var scene = new ContactDropFixture(drop, Tuning, new(-2f - offset, -2f - offset, 2f - offset, 2f - offset,
            cell, 10, 14, Tuning.MaxSlopeRadians, 4096, 16384),
            install: (world, builder) =>
            {
                ContactNavigationFixture.Box(world, builder, "carrying", new(-8, 0, -8), new(0, high, 0));
                ContactNavigationFixture.Box(world, builder, "wall", new(-8, high, -8), new(-0.35f, high + 2.5f, 0));
            });
        GroundNavigation whole = scene.Capture.BuildProfile(Tuning, default, new GroundProfileOptions { MaxDropMetres = 6 });
        using var pieces = new PathWorldLoader(whole).LoadAll();
        var body = new MoveState { Position = new Vector3(x, high, z) + Up, Grounded = true, SpeedScale = 1f };
        for (int tick = 0; tick < 15; tick++) body = NpcGroundMovement.Hold(body, PiecesWalk.Dt, Tuning, scene.Context);
        Assert.Equal(high, body.Position.Y - Up.Y, 2);
        foreach (GroundNavigation map in new[] { whole, pieces.Navigation })
        {
            var walk = new PiecesWalk(new MoveToRange(map, null, new() { Stall = new(15, 0.01f) }), body, Tuning,
                ReachTarget.Point(new Vector3(-1.5f, drop, 0.75f) + Up), 0.65f, run: false, scene.Context);
            Vector3 start = walk.Feet;
            RangeMoveStatus status = RangeMoveStatus.Following;
            for (int tick = 0; tick < 200 && status == RangeMoveStatus.Following; tick++) status = walk.Tick().Status;
            Assert.True(status == RangeMoveStatus.InRange, FormattableString.Invariant($"From {start} it ends {status} at {walk.Feet}. The way back from the start leads to {map.Map.WayBack(start)}."));
        }
    }

    // The steps over the front ledge join the floor to the one that carries the body, and the nearest stand lies on it,
    // right below the edge.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NobodyGoesDownMoreThanAStepAtOnce(bool run)
    {
        const float front = 0.3f, high = 0.6f;
        using var scene = new ContactDropFixture(front, Tuning, new(-2.125f, -2.125f, 1.875f, 1.875f, 0.25f, 10, 14, Tuning.MaxSlopeRadians, 4096, 16384),
            install: (world, builder) => ContactNavigationFixture.Box(world, builder, "carrying", new(-8, 0, -8), new(0, high, 0)));
        GroundNavigation whole = scene.Capture.BuildProfile(Tuning, default, new GroundProfileOptions { MaxDropMetres = 6 });
        using var pieces = new PathWorldLoader(whole).LoadAll();
        var body = new MoveState { Position = new Vector3(0.15f, high, 0.25f) + Up, Grounded = true, SpeedScale = 1f };
        for (int tick = 0; tick < 15; tick++) body = NpcGroundMovement.Hold(body, PiecesWalk.Dt, Tuning, scene.Context);
        Assert.Equal(high, body.Position.Y - Up.Y, 2);
        foreach (GroundNavigation map in new[] { whole, pieces.Navigation })
        {
            var walk = new PiecesWalk(new MoveToRange(map, null, new() { Stall = new(15, 0.01f) }), body, Tuning,
                ReachTarget.Point(new Vector3(-1.5f, front, 0.75f) + Up), 0.65f, run, scene.Context);
            float before = walk.Feet.Y;
            walk.Go(60, _ => Look());
            Look();

            void Look()
            {
                Assert.True(before - walk.Feet.Y <= Tuning.StepHeight + 0.001f, FormattableString.Invariant($"Down from {before} to {walk.Feet}."));
                before = walk.Feet.Y;
            }
        }
    }
}
