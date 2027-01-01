using System;
using System.Buffers;
using System.Numerics;
using KhaozEngine.Movement;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;
using static KhaozEngine.Tests.Movement.Fixtures.PiecesField;

namespace KhaozEngine.Tests.Movement;

public sealed class GroundPiecesRequestTests
{
    private static readonly Vector3 Start = new(75.5f, 0, 50.5f);
    private static readonly PathWorkBudget All = new(int.MaxValue);

    [Fact]
    public void ARequestThatRejoinsKeepsItsPlaceAheadOfNewRequests()
    {
        using var pieces = Edge();
        using var pool = pieces.Navigation.CreatePlanningWorkspaces(1);
        IIncrementalRegionPathPlanner planner = new GroundPlanner(pieces.Navigation, false, MissingBlocks.Wait);

        using var returning = Ask(40.5f);
        returning.Advance(All);
        using var owner = Ask(80.5f);
        owner.Advance(new(1));
        pieces.Load(new NavBlockPlace(0, 0));
        returning.Advance(All);
        owner.Advance(All);
        using var newcomer = Ask(85.5f);
        newcomer.Advance(All);
        PathPlanState newcomerBeforeReturning = newcomer.State;
        returning.Advance(All);
        newcomer.Advance(All);

        owner.Result?.LetGo();
        returning.Result?.LetGo();
        newcomer.Result?.LetGo();
        Assert.Equal(PathPlanState.Pending, newcomerBeforeReturning);
        Assert.Equal(PathPlanState.Ready, returning.State);
        Assert.Equal(PathPlanState.Ready, newcomer.State);

        PathPlanRequest Ask(float x) => planner.BeginPath(Start, SegmentAdmissionFixture.Goal(new(x, 0, 50.5f)),
            Tuning.CapsuleRadius, PathQueryBudget.Default, pool);
    }

    [Fact]
    public void DisposingThePoolCancelsARequestThatGaveUpItsSlot()
    {
        using var pieces = Edge();
        using var context = Ground();
        using var pool = pieces.Navigation.CreatePlanningWorkspaces(1);
        var config = new PathFollowConfig { Planning = new(All, pool) };
        var waiting = new MoveToRange(pieces.Navigation, config);
        var near = new MoveToRange(pieces.Navigation, config);
        Assert.Equal(RangeMoveStatus.WaitingForPath, Tick(waiting, 40.5f, context));
        Tick(near, 80.5f, context);

        pool.Dispose();

        bool pending = waiting.PlanningPending;
        waiting.Reset();
        near.Reset();
        Assert.False(pending);
    }

    [Theory]
    [InlineData(false, 75.5f, false)]
    [InlineData(true, 75.5f, false)]
    [InlineData(false, 75.6f, false)]
    [InlineData(true, 75.6f, false)]
    [InlineData(true, 75.6f, true)]
    public void AMoverFailsLikeOneOnAWholeMapWhenItsNativeMapIsGone(bool leased, float bodyX, bool finished)
    {
        using var pieces = Edge();
        using var context = Ground();
        using var pool = pieces.Navigation.CreatePlanningWorkspaces(1);
        var mover = new MoveToRange(pieces.Navigation, leased ? new() { Planning = new(All, pool) } : null);
        Assert.Equal(RangeMoveStatus.WaitingForPath, Tick(mover, 40.5f, context));
        if (finished)
        {
            Assert.Equal(1, pieces.LoadWanted());
            Assert.Equal(RangeMoveStatus.WaitingForPath, Tick(mover, 40.5f, context));
            Assert.Equal(0, pieces.LoadWanted());
        }

        pieces.World.Dispose();

        Assert.Throws<InvalidOperationException>(() => Tick(mover, 40.5f, context, bodyX));
        Assert.False(mover.PlanningPending);
        Assert.Empty(pieces.World.Searches);
    }

    [Fact]
    public void AWaitingMoverRetargetsEvenWithinTheUsualCorridorTolerance()
    {
        using var pieces = Edge();
        using var context = Ground();
        var mover = new MoveToRange(pieces.Navigation);
        // The column around 63.5 belongs to the goal and is missing. The next goal begins behind it.
        Assert.Equal(RangeMoveStatus.WaitingForPath, Tick(mover, 64f, context));

        RangeMoveStatus next = Tick(mover, 65.3f, context);

        mover.Reset();
        Assert.Equal(RangeMoveStatus.Following, next);
    }

    [Fact]
    public void AGoalThatCanBeReachedNeedsNoGroundBesideIt()
    {
        using var pieces = Edge();
        using var context = Ground();
        var mover = new MoveToRange(pieces.Navigation);

        // The square of the goal ends in the loaded column around 64.5, and its rim reaches the missing one.
        Assert.Equal(RangeMoveStatus.Following, Tick(mover, 65.1f, context));

        Assert.Equal(0, pieces.LoadWanted());
        mover.Reset();
        Assert.Equal(GroundPursuitStatus.Ready, new GroundPursuit(pieces.Navigation).Admit(At(75.5f, 50.5f), Tuning,
            Target(65.1f, 50.5f), new(200f, 400f, 0.5f), context).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AGoalOfTheCallerIsJudgedOnTheMapThatIsSearched(bool betweenTwoSlices)
    {
        GroundNavigation raised = SegmentAdmissionFixture.Flat(128, 64, Tuning.CapsuleRadius, ground: 0.25f);
        using var pieces = Edge();
        bool changed = betweenTwoSlices;
        var goal = new NavGoalRegion(new(80.5f, 0f, 50.5f), 0.5f, feet =>
        {
            if (!changed) pieces.Show(raised);
            changed = true;
            return feet.Y == 0f;
        });

        NavPath route = betweenTwoSlices ? Sliced()
            : pieces.Navigation.Planner.FindPath(Start, goal, Tuning.CapsuleRadius, PathQueryBudget.Default);

        route.LetGo();
        Assert.Equal(NavPathStatus.Unreachable, route.Status);

        NavPath Sliced()
        {
            using var pool = pieces.Navigation.CreatePlanningWorkspaces(1);
            IIncrementalRegionPathPlanner planner = new GroundPlanner(pieces.Navigation, false, MissingBlocks.Wait);
            using var request = planner.BeginPath(Start, goal, Tuning.CapsuleRadius, PathQueryBudget.Default, pool);
            request.Advance(new(1));
            pieces.Show(raised);
            request.Advance(All);
            request.Advance(All);
            return Assert.IsType<NavPath>(request.Result);
        }
    }

    [Fact]
    public void AMapThatNeverStaysMakesTheFollowerAskAgainOnTheNextTick()
    {
        using var pieces = Edge();
        bool changes = true;
        var goal = new NavGoalRegion(new(80.5f, 0f, 50.5f), 0.5f, feet =>
        {
            if (feet.X < 80f) return false;
            if (changes) Assert.Equal(0u, pieces.Edit(new(1, 0)).reason);
            return true;
        });
        var follower = new PathFollower(new AtOnce(pieces.Navigation.Planner));

        Assert.Equal(PathFollowState.WaitingForPath, follower.Tick(Start, goal, Tuning.CapsuleRadius, 0.01f).State);
        Assert.Equal(PathFollowState.WaitingForPath, follower.Tick(Start, goal, Tuning.CapsuleRadius, 0.01f).State);
        changes = false;
        Assert.Equal(PathFollowState.Following, follower.Tick(Start, goal, Tuning.CapsuleRadius, 0.01f).State);
        follower.Reset();
    }

    [Fact]
    public void AGoalThatThrowsLeavesItsListOfCellsToTheNextQuestion()
    {
        using var pieces = Edge();
        khaoz_nav_cell[] pooled = ArrayPool<khaoz_nav_cell>.Shared.Rent(1);
        ArrayPool<khaoz_nav_cell>.Shared.Return(pooled);
        var goal = new NavGoalRegion(new(80.5f, 0f, 50.5f), 0.5f, _ => throw new NotSupportedException());

        Assert.Throws<NotSupportedException>(() =>
            pieces.Navigation.Planner.FindPath(Start, goal, Tuning.CapsuleRadius, PathQueryBudget.Default));

        khaoz_nav_cell[] next = ArrayPool<khaoz_nav_cell>.Shared.Rent(1);
        ArrayPool<khaoz_nav_cell>.Shared.Return(next);
        Assert.Same(pooled, next);
    }

    [Fact]
    public void ARegionPredicateOnlySeesCentresInItsSquareEvenWithBlocksMissing()
    {
        using var pieces = Edge();
        var anchor = new Vector3(64f, 0f, 50.5f);
        const float extent = 0.6f;
        var goal = new NavGoalRegion(anchor, extent, feet =>
        {
            Assert.InRange(feet.X, anchor.X - extent, anchor.X + extent);
            Assert.InRange(feet.Z, anchor.Z - extent, anchor.Z + extent);
            return true;
        });

        NavPath route = pieces.Navigation.Planner.FindPath(Start, goal, Tuning.CapsuleRadius, PathQueryBudget.Default);

        route.LetGo();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACancelledQuestionKeepsNoOldSearchBlocks(bool lostItsStartToAChange)
    {
        using var pieces = Edge();
        using var pool = pieces.Navigation.CreatePlanningWorkspaces(1);
        IIncrementalRegionPathPlanner planner = new GroundPlanner(pieces.Navigation, false, MissingBlocks.Wait);
        using var request = planner.BeginPath(Start, SegmentAdmissionFixture.Goal(new(80.5f, 0, 50.5f)),
            Tuning.CapsuleRadius, PathQueryBudget.Default, pool);
        if (lostItsStartToAChange)
            using (pieces.World.Revision.BeginChange()) request.Advance(new(1));
        else
            request.Advance(new(1));
        Assert.Equal(PathPlanState.Pending, request.State);

        request.Cancel();
        pieces.Unload(new NavBlockPlace(1, 0));

        Assert.Equal(0ul, pieces.OldBlocks.searches);
    }

    [Fact]
    public void AStoppedPursuitKeepsNoOldSearchBlocks()
    {
        using var pieces = Edge();
        using var context = Ground();
        var pursuit = new GroundPursuit(pieces.Navigation);
        var found = pursuit.Admit(At(75.5f, 50.5f), Tuning, Target(40.5f, 50.5f), new(200f, 400f, 0.5f), context);
        Assert.Equal(GroundPursuitDetail.MapNotLoaded, found.Detail);

        pieces.Unload(new NavBlockPlace(1, 0));

        Assert.Equal(0ul, pieces.OldBlocks.searches);
    }

    [Fact]
    public void AnAreaDiagnosticKeepsNoOldRouteBlocks()
    {
        using var pieces = new PathWorldLoader(SegmentAdmissionFixture.Flat(64, 64, Tuning.CapsuleRadius,
            (x, _) => x == 20 ? 1u : 0u), InOneSquare).LoadAll();
        using var context = Ground();
        var pursuit = new GroundPursuit(pieces.Navigation.ExcludingAreas(1));
        var found = pursuit.Admit(At(15.5f, 20.5f), Tuning, Target(27.5f, 20.5f), new(200f, 400f, 0.5f), context);
        Assert.Equal(GroundPursuitDetail.ExcludedArea, found.Detail);

        pieces.Unload(new NavBlockPlace(0, 0));

        Assert.Equal(0ul, pieces.OldBlocks.routes);
    }

    private static PathWorldLoader Edge()
    {
        var pieces = new PathWorldLoader(SegmentAdmissionFixture.Flat(128, 64, Tuning.CapsuleRadius), InOneSquare);
        pieces.Load(new NavBlockPlace(1, 0));
        return pieces;
    }

    private static RangeMoveStatus Tick(MoveToRange mover, float targetX, GroundMoveContext context, float bodyX = 75.5f)
        => mover.Tick(At(bodyX, 50.5f), Tuning, Target(targetX, 50.5f), 0.5f, true, 0.6f, context).Status;

    /// <summary>A planner that offers no requests.</summary>
    private sealed class AtOnce(IRegionPathPlanner planner) : IRegionPathPlanner
    {
        public NavPath FindPath(Vector3 start, Vector3 goal, float agentRadius, PathQueryBudget budget)
            => planner.FindPath(start, goal, agentRadius, budget);

        public NavPath FindPath(Vector3 start, NavGoalRegion goal, float agentRadius, PathQueryBudget budget)
            => planner.FindPath(start, goal, agentRadius, budget);
    }
}
