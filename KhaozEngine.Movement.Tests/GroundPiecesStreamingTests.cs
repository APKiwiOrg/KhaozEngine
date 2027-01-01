using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using KhaozEngine.Locomotion;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Movement;

/// <summary>Movers on a path world whose blocks come, go and are replaced while they walk.</summary>
[Collection("AllocSensitive")]
public sealed class GroundPiecesStreamingTests
{
    private const float Dt = PiecesWalk.Dt;
    private static readonly RouteApproachOptions Waits = new() { StraightenRoutes = true, Stall = new(15, 0.05f) };
    private static readonly RouteApproachOptions GoesOn = Waits with { GoesWithoutMissingBlocks = true };

    private static PathWorldLoader Field(ulong oldBlockBytes = 1 << 20, uint blockLimit = 0)
        => new(PiecesField.Whole, PiecesField.InOneSquare, oldBlockBytes, blockLimit);

    // The way leads through the gaps of both walls, over the first three blocks.
    private static PiecesWalk Walk(GroundNavigation map, GroundMoveContext context, PathFollowConfig? follow = null,
        RouteApproachOptions? options = null) => new(new MoveToRange(map, follow, options ?? Waits),
        PiecesField.At(55.5f, 20.5f), PiecesField.Tuning, PiecesField.Target(150.5f, 50.5f), 0.5f, run: true, context);

    private static PathFollowConfig Planned(PathPlanWorkspaces pool, int quota = int.MaxValue)
        => new() { Planning = new(new(quota), pool) };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMoverWaitsForItsBlocksAndThenWalksAsOverTheWholeMap(bool pooled)
    {
        using PathWorldLoader pieces = Field();
        using GroundMoveContext context = PiecesField.Ground();
        using PathPlanWorkspaces? pool = pooled ? pieces.Navigation.CreatePlanningWorkspaces(2) : null;
        PathFollowConfig? follow = pool is null ? null : Planned(pool);
        PiecesWalk first = Walk(pieces.Navigation, context, follow), second = Walk(pieces.Navigation, context, follow);

        // Longer than a stall, and each block is asked for once by both of them.
        var wanted = new List<NavBlockPlace>();
        for (int tick = 0; tick < 60; tick++)
        {
            Assert.Equal(RangeMoveStatus.WaitingForPath, first.Tick().Status);
            Assert.Equal(RangeMoveStatus.WaitingForPath, second.Tick().Status);
            wanted.Clear();
            pieces.World.TakeWanted(wanted);
            Assert.Equal([new NavBlockPlace(0, 0)], wanted);
        }
        var loaded = new List<NavBlockPlace>();
        for (int tick = 0; tick < 40 && first.Tick().Status == RangeMoveStatus.WaitingForPath; tick++)
        {
            Assert.Equal(RangeMoveStatus.WaitingForPath, second.Tick().Status);
            wanted.Clear();
            pieces.World.TakeWanted(wanted);
            // A pool hands a route over on the tick after its last block, when nobody asks for one.
            if (wanted.Count == 0) continue;
            loaded.Add(Assert.Single(wanted));
            pieces.Load(loaded[^1]);
        }

        Assert.Equal(loaded.Distinct(), loaded);
        Assert.InRange(loaded.Count, 3, pieces.Blocks.Count - 1);
        PiecesWalk whole = Walk(PiecesField.Whole, context);
        whole.Body = second.Body;
        List<WalkTick> walked = second.Go(1500);
        PiecesWalk.Same(whole.Go(1500), walked);
        Assert.Equal(RangeMoveStatus.InRange, walked[^1].Status);
    }

    [Fact]
    public void AMoverThatGoesOnWithoutAMissingBlockWalksToTheEndOfTheLoadedGround()
    {
        using PathWorldLoader pieces = Field();
        using GroundMoveContext context = PiecesField.Ground();
        pieces.Load(new NavBlockPlace(0, 0));
        PiecesWalk walk = Walk(pieces.Navigation, context, options: GoesOn);

        List<WalkTick> walked = walk.Go(200);
        Assert.DoesNotContain(walked, tick => tick.Status == RangeMoveStatus.WaitingForPath);
        Assert.InRange(walk.Feet.X, 62f, 64f - PiecesField.Tuning.CapsuleRadius);
        Assert.Equal(0, pieces.LoadWanted());

        pieces.LoadAll();
        Assert.Equal(RangeMoveStatus.InRange, walk.Go(1500)[^1].Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReplacedBlockUnderTheRouteIsPlannedAgainInTheSameTick(bool pooled)
    {
        using PathWorldLoader pieces = Field().LoadAll();
        using GroundMoveContext context = PiecesField.Ground();
        using PathPlanWorkspaces? pool = pooled ? pieces.Navigation.CreatePlanningWorkspaces(1) : null;
        PiecesWalk whole = Walk(PiecesField.Whole, context), walk = Walk(pieces.Navigation, context, pool is null ? null : Planned(pool));
        int[] edits = [17, 18, 95, 160];
        NavPath? route = null;

        List<WalkTick> walked = walk.Go(1500, tick =>
        {
            if (edits.Contains(tick - 1)) Assert.NotSame(route, walk.Mover.ActivePathForTests);
            if (!edits.Contains(tick)) return;
            route = walk.Mover.ActivePathForTests;
            pieces.Edit(new((int)walk.Feet.X / 64, (int)walk.Feet.Z / 64));
        });

        Assert.All(walked.SkipLast(1), tick => Assert.Equal(RangeMoveStatus.Following, tick.Status));
        PiecesWalk.Same(whole.Go(1500, tick => { if (edits.Contains(tick)) whole.Mover.Reset(); }), walked);
    }

    [Fact]
    public void AnEditInAnotherSquareChangesNothing()
    {
        using PathWorldLoader pieces = new PathWorldLoader(PiecesField.Whole, PiecesField.InTwoSquares).LoadAll();
        using GroundMoveContext context = PiecesField.Ground();
        PiecesWalk whole = Walk(PiecesField.Whole, context), walk = Walk(pieces.Navigation, context);
        walk.Tick();
        NavPath route = Assert.IsType<NavPath>(walk.Mover.ActivePathForTests);
        List<WalkTick> walked = walk.Go(1500, tick =>
        {
            Assert.Same(route, walk.Mover.ActivePathForTests);
            if (tick % 20 == 0) Assert.Equal(0u, pieces.Edit(new(tick / 20 % 4, 5)).reason);
        });

        PiecesWalk.Same([.. whole.Go(1500).Skip(1)], walked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnIdleMoverAndOneThatIsGoneHoldNoChangeUp(bool throwAway)
    {
        // No byte of an old block may stay.
        using PathWorldLoader pieces = Field(oldBlockBytes: 0).LoadAll();
        using GroundMoveContext context = PiecesField.Ground();
        PiecesWalk? idle = Start();
        if (throwAway) idle = null;

        foreach (NavBlockPlace place in pieces.Blocks) Assert.Equal(0u, pieces.Edit(place).reason);
        pieces.Unload([.. pieces.Blocks]);

        Assert.Equal(0ul, pieces.OldBlocks.bytes);
        pieces.LoadAll();
        if (idle is not null) Assert.Equal(RangeMoveStatus.InRange, idle.Go(1500)[^1].Status);

        [MethodImpl(MethodImplOptions.NoInlining)]
        PiecesWalk Start()
        {
            PiecesWalk walk = Walk(pieces.Navigation, context);
            Assert.Equal(RangeMoveStatus.Following, walk.Tick().Status);
            return walk;
        }
    }

    [Fact]
    public void AnArrivedMoverKeepsItsRouteWithoutHoldingUpAnEdit()
    {
        using PathWorldLoader pieces = Field(oldBlockBytes: 0).LoadAll();
        using GroundMoveContext context = PiecesField.Ground();
        PiecesWalk walk = Walk(pieces.Navigation, context);
        Assert.Equal(RangeMoveStatus.Following, walk.Tick().Status);
        NavPath held = Assert.IsType<NavPath>(walk.Mover.ActivePathForTests);
        walk.Body = PiecesField.At(160.5f, 20.5f);
        walk.Target = PiecesField.Target(160.5f, 20.5f);
        Assert.Equal(RangeMoveStatus.InRange, walk.Tick().Status);
        Assert.Same(held, walk.Mover.ActivePathForTests);
        Assert.True(held.IsCurrent);

        Assert.Equal(0u, pieces.Edit(pieces.BlockAt(walk.Feet)).reason);

        Assert.Equal(0ul, pieces.OldBlocks.bytes);
        walk.Mover.Reset();
    }

    [Fact]
    public void AWaitingRequestLeavesItsSearchToTheOthersAndComesBack()
    {
        using PathWorldLoader pieces = Field();
        using GroundMoveContext context = PiecesField.Ground();
        using PathPlanWorkspaces pool = pieces.Navigation.CreatePlanningWorkspaces(1);
        pieces.Load(new NavBlockPlace(0, 0));
        PiecesWalk far = Walk(pieces.Navigation, context, Planned(pool)), near = Walk(pieces.Navigation, context, Planned(pool));
        near.Target = PiecesField.Target(30.5f, 20.5f);

        Assert.Equal(RangeMoveStatus.WaitingForPath, far.Tick().Status);
        near.Tick();
        far.Tick();
        Assert.Equal(RangeMoveStatus.Following, near.Tick().Status);
        for (int tick = 0; tick < 40 && far.Tick().Status == RangeMoveStatus.WaitingForPath; tick++) pieces.LoadWanted();

        Assert.Equal(RangeMoveStatus.Following, far.Tick().Status);
    }

    [Fact]
    public void AWaitingMoverFollowsItsTarget()
    {
        using PathWorldLoader pieces = Field();
        using GroundMoveContext context = PiecesField.Ground();
        pieces.Load(new NavBlockPlace(0, 0));
        PiecesWalk walk = Walk(pieces.Navigation, context);
        Assert.Equal(RangeMoveStatus.WaitingForPath, walk.Tick().Status);

        walk.Target = PiecesField.Target(30.5f, 20.5f);

        Assert.Equal(RangeMoveStatus.InRange, walk.Go(200)[^1].Status);
    }

    [Fact]
    public void ALimitOfBlocksEndsAQuestionAndTheMoverTriesAgainAfterItsCooldown()
    {
        using PathWorldLoader pieces = Field(blockLimit: 2).LoadAll();
        using GroundMoveContext context = PiecesField.Ground();
        PiecesWalk walk = Walk(pieces.Navigation, context);

        Assert.All(walk.Go(100), tick => Assert.Equal(RangeMoveStatus.Unreachable, tick.Status));
        walk.Target = PiecesField.Target(30.5f, 20.5f);
        Assert.Equal(RangeMoveStatus.InRange, walk.Go(400)[^1].Status);
    }

    [Fact]
    public void APursuitSaysThatTheMapIsNotLoaded()
    {
        using PathWorldLoader pieces = Field();
        using GroundMoveContext context = PiecesField.Ground();
        var pursuit = new GroundPursuit(pieces.Navigation);
        MoveState body = PiecesField.At(55.5f, 20.5f);
        ReachTarget target = PiecesField.Target(80.5f, 20.5f);
        var settings = new GroundPursuitSettings(200f, 400f, 0.5f);
        var missing = new GroundPursuitResult(GroundPursuitStatus.NoPath, default, 0f, GroundPursuitDetail.MapNotLoaded);

        Assert.Equal(missing, pursuit.Admit(body, PiecesField.Tuning, target, settings, context));
        pieces.Load(new(0, 0), new(1, 0));
        Assert.Equal(GroundPursuitStatus.Ready, pursuit.Admit(body, PiecesField.Tuning, target, settings, context).Status);
        Assert.Equal(GroundPursuitStatus.Travelling, pursuit.Tick(body, PiecesField.Tuning, target, Dt, context).Status);
        pieces.Unload(new NavBlockPlace(1, 0));
        Assert.Equal(missing, pursuit.Tick(body, PiecesField.Tuning, target, Dt, context));
        Assert.Equal(0, pieces.LoadWanted());
    }

    [Fact]
    public void AMoverPlansAgainWhenItsBlocksGoAndWaitsForThem()
    {
        using PathWorldLoader pieces = Field().LoadAll();
        using GroundMoveContext context = PiecesField.Ground();
        PiecesWalk waits = Walk(pieces.Navigation, context), goesOn = Walk(pieces.Navigation, context, options: GoesOn);
        waits.Go(20);
        goesOn.Go(20);

        pieces.Unload([.. pieces.Blocks]);

        // Under the second one there is no ground at all now.
        Assert.Equal(RangeMoveStatus.WaitingForPath, waits.Tick().Status);
        Assert.Equal(RangeMoveStatus.Unreachable, goesOn.Tick().Status);
        Assert.False(pieces.Navigation.AllowsSegment(waits.Feet, waits.Feet));
        for (int tick = 0; tick < 40 && waits.Tick().Status == RangeMoveStatus.WaitingForPath; tick++) pieces.LoadWanted();
        Assert.Equal(RangeMoveStatus.InRange, waits.Go(1500)[^1].Status);
    }

    [Fact]
    public void WalkingAndStandingTicksAllocateNothingInCSharp()
    {
        using PathWorldLoader pieces = Field().LoadAll();
        using GroundMoveContext context = PiecesField.Ground();
        // The first way creates what the process keeps.
        Walk(pieces.Navigation, context).Go(1500);
        PiecesWalk walking = Walk(pieces.Navigation, context), standing = Walk(pieces.Navigation, context);
        walking.Tick();
        standing.Tick();
        long bytes = 0;
        RangeMoveStatus status = default;
        for (int tick = 0; tick < 1500 && status != RangeMoveStatus.InRange; tick++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            status = walking.Mover.Tick(walking.Body, PiecesField.Tuning, walking.Target, 0.5f, true, Dt, context).Status;
            // One that stands for three seconds plans again, which allocates.
            if (tick < 60) standing.Mover.Tick(standing.Body, PiecesField.Tuning, standing.Target, 0.5f, true, Dt, context);
            bytes += GC.GetAllocatedBytesForCurrentThread() - before;
            walking.Tick();
        }

        Assert.Equal(RangeMoveStatus.InRange, status);
        Assert.Equal(0, bytes);
    }

    [Fact]
    public void PublishingMoreBlocksInOneChangeAllocatesTheSameManagedBytes()
    {
        using PathWorldLoader pieces = Field().LoadAll();
        pieces.Unload([.. pieces.Blocks]);
        pieces.Load(pieces.Blocks[0]);
        long one = pieces.LastChangeBytes;

        pieces.Load([.. pieces.Blocks.Skip(1)]);

        Assert.Equal(one, pieces.LastChangeBytes);
    }
}
