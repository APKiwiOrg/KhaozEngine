using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using KhaozEngine.Movement;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;
using static KhaozEngine.Tests.Movement.Fixtures.PiecesField;

namespace KhaozEngine.Tests.Movement;

public sealed class GroundPiecesRouteLifetimeTests
{
    [Fact]
    public void ARefusedChangeCannotLeaveASweptRouteCurrent()
    {
        using var pieces = new PathWorldLoader(SegmentAdmissionFixture.Flat(64, 64, Tuning.CapsuleRadius),
            InOneSquare, oldBlockBytes: 0).LoadAll();
        var map = (GroundPathMap)pieces.Navigation.Map;
        using var search = new NavNativeSearch();
        var question = NavNativeQuery.ToPoint(new(5.5f, 0, 5.5f), new(10.5f, 0, 5.5f),
            Tuning.CapsuleRadius, PathQueryBudget.Default);
        var stands = new khaoz_nav_waypoint_stand[64];
        search.AskWorld(map.View, new() { question = question.Question, keep_route = 1 },
            [], new khaoz_nav_waypoint[64], stands, out var hold);
        using var route = Assert.IsType<NavNativeHandle>(hold);
        var tracked = new NavPathStands(pieces.World, stands, route);
        using var drop = route.HoldDrop([new() { x = 0, z = 0 }]);
        Assert.True(tracked.IsCurrent);

        var refused = pieces.Change([], [new(0, 0)]);

        Assert.Equal((uint)khaoz_nav_piece_reason.KHAOZ_NAV_PIECE_REASON_OLD_BLOCKS, refused.reason);
        Assert.False(tracked.IsCurrent);
    }

    [Fact]
    public void HeightAndLevelAreUnknownWhileTheMapChangesAndOnceTheRouteIsReplaced()
    {
        using var pieces = new PathWorldLoader(SegmentAdmissionFixture.Flat(64, 64, Tuning.CapsuleRadius),
            InOneSquare).LoadAll();
        GroundMap map = pieces.Navigation.Map;
        Vector3 start = new(5.5f, 0, 5.5f), end = new(10.5f, 0, 5.5f);
        NavPath path = pieces.Navigation.Planner.FindPath(start, end, Tuning.CapsuleRadius, PathQueryBudget.Default);
        try
        {
            Assert.Equal((NavRouteAnswer.Yes, NavRouteAnswer.Yes), Ask());
            using (pieces.World.Revision.BeginChange())
                Assert.Equal((NavRouteAnswer.Unknown, NavRouteAnswer.Unknown), Ask());
            Assert.Equal((NavRouteAnswer.Yes, NavRouteAnswer.Yes), Ask());

            Assert.Equal(0u, pieces.Edit(new(0, 0)).reason);

            Assert.Equal((NavRouteAnswer.Unknown, NavRouteAnswer.Unknown), Ask());
        }
        finally
        {
            path.LetGo();
        }

        (NavRouteAnswer Height, NavRouteAnswer Level) Ask() => (map.Routes.FindRest(path, new Vector3[path.Waypoints.Count]),
            map.Routes.OnLevel(path, path.Waypoints.Count - 1, new(start.X, start.Z), end));
    }

    [Theory]
    [InlineData(63.8f, true)]
    [InlineData(-1f, false)]
    public void ARouteThatClosedAMissingBlockHearsItsLevelBesideItAndNothingBeyondTheEdge(float x, bool told)
    {
        using var pieces = new PathWorldLoader(SegmentAdmissionFixture.Flat(128, 64, Tuning.CapsuleRadius), InOneSquare);
        pieces.Load(new NavBlockPlace(0, 0));
        NavPath path = new GroundPlanner(pieces.Navigation, straighten: true, MissingBlocks.Close).FindPath(new(5.5f, 0, 5.5f),
            new Vector3(63.5f, 0, 5.5f), Tuning.CapsuleRadius, PathQueryBudget.Default);
        try
        {
            Assert.Equal(told ? NavRouteAnswer.Yes : NavRouteAnswer.Unknown, pieces.Navigation.Map.Routes.OnLevel(path,
                path.Waypoints.Count - 1, new(5.5f, 5.5f), new(x, 0, 5.5f)));
        }
        finally
        {
            path.LetGo();
        }
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void AnAnswerFromAMapThatWasThereInBetweenCountsForNothing(int changes, bool answered)
    {
        GroundNavigation ground = SegmentAdmissionFixture.Flat(64, 64, Tuning.CapsuleRadius);
        GroundNavigation raised = SegmentAdmissionFixture.Flat(64, 64, Tuning.CapsuleRadius, ground: 0.25f);
        using var pieces = new PathWorldLoader(ground, InOneSquare).LoadAll();
        NavPath path = pieces.Navigation.Planner.FindPath(new(5.5f, 0, 5.5f), new Vector3(10.5f, 0, 5.5f),
            Tuning.CapsuleRadius, PathQueryBudget.Default);
        try
        {
            var question = new HeightQuestion(pieces, ground, raised, changes);

            Assert.Equal(answered, path.TryAsk(ref question));

            Assert.True(path.IsCurrent);
            if (answered) Assert.Equal(0f, question.Height);
        }
        finally
        {
            path.LetGo();
        }
    }

    [Fact]
    public void AStepThatAMapInBetweenRefusedLeavesTheStraightRouteAlone()
    {
        GroundNavigation low = SegmentAdmissionFixture.Flat(64, 64, Tuning.CapsuleRadius);
        GroundNavigation high = SegmentAdmissionFixture.Flat(64, 64, Tuning.CapsuleRadius, ground: 3f);
        using var pieces = new PathWorldLoader(low, InOneSquare).LoadAll();
        using var context = Ground();
        bool changes = false;
        var mover = new MoveToRange(new GroundPlanner(pieces.Navigation, straighten: true, MissingBlocks.Wait), low.Graph.Space,
            Allows, null, new RouteApproachOptions { StraightenRoutes = true });
        Assert.Equal(RangeMoveStatus.Following, Tick());
        NavPath route = Assert.IsType<NavPath>(mover.ActivePathForTests);
        Assert.Same(route, mover.Straightener?.LastStraightened);
        changes = true;

        Assert.Equal(RangeMoveStatus.Following, Tick());

        Assert.Same(route, mover.ActivePathForTests);
        mover.Reset();

        RangeMoveStatus Tick() => mover.Tick(At(5.5f, 5.5f), Tuning, Target(20.5f, 9.5f), 0.5f, true, 1f / 30f, context).Status;

        bool Allows(Vector3 from, Vector3 to)
        {
            if (changes) pieces.Show(high);
            bool allowed = pieces.Navigation.AllowsSegment(from, to);
            if (changes) pieces.Show(low);
            return allowed;
        }
    }

    [Fact]
    public void AFollowerOnAWaypointStandsWhileTheMapChangesAndThenGoesOn()
    {
        using var pieces = new PathWorldLoader(SegmentAdmissionFixture.Flat(64, 64, Tuning.CapsuleRadius),
            InOneSquare).LoadAll();
        var follower = new PathFollower(pieces.Navigation.Planner);
        Vector2 waypoint = Tick(new(5.5f, 5.5f)).ActiveWaypoint;

        using (pieces.World.Revision.BeginChange())
        {
            PathFollowOutput held = Tick(waypoint);
            Assert.Equal((PathFollowState.Following, waypoint, Vector2.Zero), (held.State, held.ActiveWaypoint, held.WorldDir));
        }

        Assert.NotEqual(waypoint, Tick(waypoint).ActiveWaypoint);
        follower.Reset();

        PathFollowOutput Tick(Vector2 at) => follower.Tick(new(at.X, 0f, at.Y), new Vector3(20.5f, 0f, 5.5f), Tuning.CapsuleRadius, 0.05f);
    }

    [Fact]
    public void OneChangeOfAMapWaitsForTheOther()
    {
        var revision = new NavMapRevision();
        bool secondRan = false;
        var second = new Thread(() =>
        {
            using (revision.BeginChange()) Volatile.Write(ref secondRan, true);
        });
        using (revision.BeginChange())
        {
            second.Start();
            SpinWait.SpinUntil(() => Volatile.Read(ref secondRan) || second.ThreadState.HasFlag(ThreadState.WaitSleepJoin));

            Assert.False(Volatile.Read(ref secondRan));
            Assert.False(NavMapRevision.IsSettled(revision.Now));
        }
        second.Join();
        Assert.True(NavMapRevision.IsSettled(revision.Now));
    }

    [Fact]
    public void ARevisionDoesNotComeBackAfterFourBillionCounts()
    {
        const long rounds = 1L << 32;
        var revision = new NavMapRevision(rounds);

        Assert.False(revision.IsStill(0));
        Assert.True(revision.IsStill(rounds));
    }

    [Fact]
    public void APathWorldExposesNoWholeMapTopology()
    {
        using var pieces = new PathWorldLoader(SegmentAdmissionFixture.Flat(8, 8, Tuning.CapsuleRadius), InOneSquare);
        Assert.Null(pieces.Navigation.Space);
        Assert.Null(pieces.Navigation.WholeSpace);
    }

    [Fact]
    public void TheLastLegChecksItsOwnStartWhenTheFirstLegWouldCrossMissingGround()
    {
        using var pieces = new PathWorldLoader(SegmentAdmissionFixture.Flat(128, 128, Tuning.CapsuleRadius),
            InOneSquare);
        pieces.Load(new(1, 0), new(1, 1), new(0, 1));
        Vector3 start = new(75.5f, 0, 50.5f), end = new(61.5f, 0, 64.5f), feet = new(63.5f, 0, 64.5f);
        NavPath path = pieces.Navigation.Planner.FindPath(start, end, Tuning.CapsuleRadius, PathQueryBudget.Default);
        try
        {
            Assert.Equal(NavPathStatus.Complete, path.Status);
            Assert.True(path.Waypoints.Count > 1);
            Assert.Equal(NavRouteAnswer.Yes, pieces.Navigation.Map.Routes.OnLevel(
                path, path.Waypoints.Count - 1, new(start.X, start.Z), feet));
        }
        finally
        {
            path.LetGo();
        }
    }

    /// <summary>Asks for the height of the ground, each of the first times on another map that is gone at once.</summary>
    private struct HeightQuestion(PathWorldLoader pieces, GroundNavigation ground, GroundNavigation other, int changes)
        : INavRouteQuestion
    {
        private int _changes = changes;

        internal float Height { get; private set; }

        public void Ask()
        {
            bool changes = _changes-- > 0;
            if (changes) pieces.Show(other);
            var feet = new List<Vector3>();
            pieces.Navigation.FindStands(new(5.5f, 0f, 5.5f), 0f, feet);
            Height = Assert.Single(feet).Y;
            if (changes) pieces.Show(ground);
        }
    }
}
