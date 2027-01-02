using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Movement;

/// <summary>Bodies beside a crease of an edge, with a step outside on one side and a deeper drop on the other.</summary>
public sealed class CreaseWayBackTests
{
    private const float High = 0.46f;
    private static readonly MoveTuning Tuning = ContactDropFixture.Tuning with { CapsuleRadius = 0.3f, WalkSpeed = 2f, RunSpeed = 4f };
    private static readonly Vector3 Up = new(0f, Tuning.CapsuleHalfHeight, 0f);

    // The ledge over the step carries the body. Where the one in front of it lies lower, its step back ends on that one,
    // and from there another stand is the nearest.
    [Theory]
    [MemberData(nameof(Creases))]
    public void ABodyBesideTheStepComesBackOverTheDrop(float lower, int turn)
    {
        float ledge = High - lower;
        using var scene = new OrdinaryContactScene(Tuning, extent: new(new(-20, -10, -20), new(20, 12, 20), 0, 10),
            install: (world, builder) =>
            {
                Box("floor", new(-8, -1, -8), new(8, 0, 8));
                Box("step", new(0, 0, -8), new(8, 0.08f, -0.25f));
                Box("ledge", new(-8, 0, -0.25f), new(0, ledge, 8));
                Box("ledge-over-the-step", new(-8, 0, -8), new(0, High, -0.25f));

                void Box(string name, Vector3 from, Vector3 to)
                {
                    Vector3 a = Turned(from, turn), b = Turned(to, turn);
                    ContactNavigationFixture.Box(world, builder, name, Vector3.Min(a, b), Vector3.Max(a, b));
                }
            });
        using GroundMoveContext context = ContactNavigationFixture.Context(scene);
        using PhysicsNavBake capture = PhysicsNavBake.Capture(context,
            new(-3f, -3f, 3f, 3f, 0.25f, 10, 14, Tuning.MaxSlopeRadians, 4096, 16384), _ => 0);
        GroundNavigation whole = capture.BuildProfile(Tuning, default, new GroundProfileOptions { MaxDropMetres = 6 });
        using var pieces = new PathWorldLoader(whole).LoadAll();
        var body = new MoveState { Position = Turned(new(0.05f, High, -0.01f), turn) + Up, Grounded = true, SpeedScale = 1f };
        for (int tick = 0; tick < 15; tick++) body = NpcGroundMovement.Hold(body, PiecesWalk.Dt, Tuning, context);
        Assert.True(body.Grounded && body.Position.Y - Up.Y > High - 0.1f, "The controller does not hold the body there.");
        foreach (GroundNavigation map in new[] { whole, pieces.Navigation })
        foreach (bool slow in new[] { false, true })
        {
            Vector3 start = body.Position - Up;
            Assert.False(map.AllowsSegment(start, start));
            // A slow step is shorter than a centimetre, and another stand can be the nearest after it all the same.
            var options = new RouteApproachOptions { Stall = slow ? null : new(15, 0.1f) };
            var walk = new PiecesWalk(new MoveToRange(map, null, options), body with { SpeedScale = slow ? 0.1f : 1f }, Tuning,
                ReachTarget.Point(Turned(new(-1.375f, ledge, 0.125f), turn) + Up), 0.25f, run: false, context);
            int plans = 0;
            NavPath? last = null;
            RangeMoveStatus status = RangeMoveStatus.Following;
            for (int tick = 0; tick < (slow ? 1500 : 300) && status == RangeMoveStatus.Following; tick++)
            {
                status = walk.Tick().Status;
                if (walk.Mover.ActivePathForTests is not { } path || ReferenceEquals(path, last)) continue;
                last = path;
                plans++;
            }

            string where = FormattableString.Invariant($"Slow {slow}, from {start} it ends {status} at {walk.Feet} with {plans} plans. The way back from the start leads to {map.Map.WayBack(start)}.");
            Assert.True(status == RangeMoveStatus.InRange, where);
            Assert.True(plans <= 2, where);
        }
    }

    // The old controller smooths the height of a body. At the lower ledge it goes on sinking while the body waits, until the
    // map lets it stand. At the higher one the first step only lifts the body.
    [Theory]
    [Trait("Issue", "2595")]
    [InlineData(0.42f, 0f, 0.09f, 0.3f)]
    [InlineData(0.42f, 0f, 0.09f, 0.38f)]
    [InlineData(1.2f, 0.7f, 0.17f, 0.3f)]
    [InlineData(1.2f, 0.7f, 0.17f, 0.38f)]
    [InlineData(0.46f, 0f, 0.09f, 0.3f)]
    [InlineData(0.46f, 0f, 0.09f, 0.38f)]
    [InlineData(0.46f, 0f, 0.01f, 0.3f, 0.12f)]
    [InlineData(0.46f, 0f, 0.01f, 0.3f, 0.07f)]
    [InlineData(0.46f, 0f, 0.01f, 0.38f, 0.07f)]
    [InlineData(0.42f, 0.3f, 0.25f, 0.3f, -0.05f)]
    [InlineData(0.42f, 0.3f, 0.25f, 0.3f, -0.01f)]
    [InlineData(0.42f, 0.3f, 0.25f, 0.38f, -0.05f)]
    [InlineData(0.42f, 0.3f, 0.25f, 0.38f, -0.01f)]
    [InlineData(0.46f, 0.3f, 0.25f, 0.3f, -0.05f)]
    [InlineData(0.46f, 0.3f, 0.25f, 0.3f, -0.01f)]
    [InlineData(0.46f, 0.3f, 0.25f, 0.38f, -0.05f)]
    [InlineData(0.46f, 0.3f, 0.25f, 0.38f, -0.01f)]
    [InlineData(0.42f, 0f, 0.17f, 0.3f, 0.21f, 0.5f, true)]
    [InlineData(1.2f, 0.3f, 0.09f, 0.3f, -0.01f)]
    [InlineData(1.2f, 0.3f, 0.17f, 0.3f, 0.03f, 1f, false, true)]
    [InlineData(1.2f, 0.3f, 0.17f, 0.3f, 0.07f, 1f, false, true)]
    [InlineData(1.2f, 0.3f, 0.25f, 0.3f, 0.15f, 1f, false, true)]
    [InlineData(0.46f, 0f, 0.41f, 0.38f, 0.11f, 0.25f, false, false, -0.02f)]
    public void ABodyThatItsControllerLiftsOrLowersComesBack(float high, float within, float z, float lower,
        float x = 0.15f, float cell = 1f, bool pushed = false, bool run = false, float rise = 0.1f)
    {
        MoveTuning tuning = Tuning with { Controller = MovementControllerKind.Legacy, Water = default };
        using var scene = Crease(high, within, lower, cell, rise, 2f - within);
        GroundNavigation whole = scene.Capture.BuildProfile(tuning, default, new GroundProfileOptions());
        using var pieces = new PathWorldLoader(whole).LoadAll();
        var body = new MoveState { Position = new Vector3(x, MathF.Max(high, high + rise), z) + Up, Grounded = true, SpeedScale = 1f };
        for (int tick = 0; tick < 15; tick++) body = NpcGroundMovement.Hold(body, PiecesWalk.Dt, tuning, scene.Context);
        Vector3 start = body.Position - Up;
        foreach (GroundNavigation map in new[] { whole, pieces.Navigation })
        foreach (bool limited in new[] { false, true })
        {
            Assert.NotNull(map.Map.WayBack(start));
            var options = new RouteApproachOptions { Stall = limited ? new(15, 0.01f) : null };
            var walk = new PiecesWalk(new MoveToRange(map, null, options), body, tuning, ReachTarget.Point(new Vector3(-1.5f, start.Y, 0.3f) + Up), 0.35f, run, scene.Context);
            RangeMoveStatus status = RangeMoveStatus.Following;
            for (int tick = 1; tick <= 300 && status == RangeMoveStatus.Following; tick++)
            {
                if (pushed && tick is 4 or 7) walk.Body = body;
                status = walk.Tick().Status;
            }
            Assert.True(status == RangeMoveStatus.InRange, FormattableString.Invariant($"From {start} with Stall {limited} it ends {status} at {walk.Feet}."));
        }
    }

    [Theory]
    [Trait("Issue", "2595")]
    [InlineData(0.46f, 0f, 0.38f, 0.25f, -0.02f, 0.11f, 0.41f)]
    [InlineData(0.42f, 0.3f, 0.3f, 1f, 0.1f, -0.05f, 0.25f)]
    public void StreamingAFarBlockDoesNotTurnABodyAtACrease(float high, float within, float lower, float cell,
        float rise, float x, float z)
    {
        MoveTuning tuning = Tuning with { Controller = MovementControllerKind.Legacy, Water = default };
        using var scene = Crease(high, within, lower, cell, rise, -2f - within + 65f * cell);
        GroundNavigation whole = scene.Capture.BuildProfile(tuning, default, new GroundProfileOptions());
        using var pieces = new PathWorldLoader(whole, PathWorldPlace.AtTheOrigin(whole.Footprint.Options)).LoadAll();
        var far = new NavBlockPlace(1, 0);
        Assert.Contains(far, pieces.Blocks);
        var body = new MoveState { Position = new Vector3(x, MathF.Max(high, high + rise), z) + Up, Grounded = true, SpeedScale = 1f };
        for (int tick = 0; tick < 15; tick++) body = NpcGroundMovement.Hold(body, PiecesWalk.Dt, tuning, scene.Context);
        var goal = ReachTarget.Point(new Vector3(-1.5f, body.Position.Y, 0.3f));
        PiecesWalk Begin() => new(new MoveToRange(pieces.Navigation), body, tuning, goal, 0.35f, false, scene.Context);
        var control = Begin().Go(200);
        Assert.Equal(RangeMoveStatus.InRange, control[^1].Status);
        var streamed = Begin().Go(200, tick =>
        {
            if (tick % 2 == 0) pieces.Unload(far);
            else pieces.Load(far);
        });
        PiecesWalk.Same(control, streamed);
    }

    [Fact]
    [Trait("Issue", "2595")]
    public void ATemporaryWallAtACreaseLetsTheBodyResumeItsLastGoodDirection()
    {
        MoveTuning tuning = Tuning with { Controller = MovementControllerKind.Legacy, Water = default };
        using var clear = Crease(0.46f, 0f, 0.38f, 0.25f, -0.02f, 2f);
        using var wall = Crease(0.46f, 0f, 0.38f, 0.25f, -0.02f, 2f, wallAt: -0.116f);
        GroundNavigation whole = clear.Capture.BuildProfile(tuning, default, new GroundProfileOptions());
        using var pieces = new PathWorldLoader(whole).LoadAll();
        var body = new MoveState { Position = new Vector3(0.11f, 0.46f, 0.41f) + Up, Grounded = true, SpeedScale = 1f };
        for (int tick = 0; tick < 15; tick++) body = NpcGroundMovement.Hold(body, PiecesWalk.Dt, tuning, clear.Context);
        var goal = ReachTarget.Point(new Vector3(-1.5f, body.Position.Y, 0.3f));
        foreach (GroundNavigation map in new[] { whole, pieces.Navigation })
        {
            var mover = new MoveToRange(map);
            PiecesWalk Walk(MoveState start, GroundMoveContext context) => new(mover, start, tuning, goal, 0.35f, false, context);
            var walk = Walk(body, clear.Context);
            for (int tick = 0; tick < 4; tick++) Assert.Equal(RangeMoveStatus.Following, walk.Tick().Status);
            walk = Walk(walk.Body, wall.Context);
            Assert.Equal(RangeMoveStatus.Unreachable, walk.Tick().Status);

            walk = Walk(walk.Body, clear.Context);
            int firstWait = 1 + (int)Math.Ceiling(2 * PathFollowConfig.Default.ReplanCooldownSeconds / PiecesWalk.Dt);
            Assert.Contains(walk.Go(firstWait), tick => tick.Direction != Vector2.Zero);
            Assert.Equal(RangeMoveStatus.InRange, walk.Go(200)[^1].Status);
        }
    }

    private static ContactDropFixture Crease(float high, float within, float lower, float cell, float rise, float right,
        float? wallAt = null)
    {
        float other = high + rise;
        return new ContactDropFixture(MathF.Min(high, other), Tuning,
            new(-2f - within, -2f - within, right, 2f - within, cell, 10, 14, Tuning.MaxSlopeRadians, 4096, 16384),
            install: (world, builder) =>
            {
                ContactNavigationFixture.Box(world, builder, "kerb", new(0, 0, -8), new(8, other - lower, 0));
                if (rise > 0f) ContactNavigationFixture.Box(world, builder, "higher", new(-8, 0, -8), new(0, other, 0));
                else ContactNavigationFixture.Box(world, builder, "higher", new(-8, 0, 0), new(0, high, 8));
                if (wallAt is { } z) ContactNavigationFixture.Box(world, builder, "stop", new(-8, -1, -8), new(8, 5, z));
            });
    }

    public static TheoryData<float, int> Creases()
    {
        var rows = new TheoryData<float, int> { { 0f, 0 } };
        for (int turn = 0; turn < 8; turn++) rows.Add(0.02f, turn);
        return rows;
    }

    /// <summary>The scene in all four directions, and each of them mirrored.</summary>
    private static Vector3 Turned(Vector3 at, int turn)
    {
        if ((turn & 1) != 0) at.X = -at.X;
        if ((turn & 2) != 0) at.Z = -at.Z;
        return (turn & 4) != 0 ? new(at.Z, at.Y, at.X) : at;
    }
}
