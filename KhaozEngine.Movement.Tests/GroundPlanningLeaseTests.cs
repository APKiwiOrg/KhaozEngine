using System;
using System.Linq;
using System.Numerics;
using System.Threading;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;
using static KhaozEngine.Tests.Movement.SegmentAdmissionFixture;

namespace KhaozEngine.Tests.Movement;

public sealed class GroundPlanningLeaseTests
{
    private static readonly Vector3 West = new(0.5f, 0f, 0.5f);
    private static readonly Vector3 East = new(7.5f, 0f, 0.5f);
    private static readonly Vector3 North = new(0.5f, 0f, 5.5f);

    private static (GroundNavigation Navigation, IIncrementalRegionPathPlanner Planner) Field()
    {
        GroundNavigation navigation = Flat(8, 6, 0f);
        return (navigation, (IIncrementalRegionPathPlanner)navigation.Planner);
    }

    private static Vector2 End(PathPlanRequest request) => request.Result!.Waypoints[^1].Position;

    private static void Finish(PathPlanRequest request) => request.Advance(new(int.MaxValue));

    [Fact]
    public void WaitersGetTheSlotInTheOrderTheyBegan()
    {
        var (navigation, planner) = Field();
        using var pool = navigation.CreatePlanningWorkspaces(1);
        using var first = planner.BeginPath(West, Goal(East), 0f, PathQueryBudget.Default, pool);
        using var second = planner.BeginPath(West, Goal(North), 0f, PathQueryBudget.Default, pool);
        using var third = planner.BeginPath(East, Goal(West), 0f, PathQueryBudget.Default, pool);

        Finish(third);
        Finish(second);
        Assert.Equal((0, 0), (second.WorkSpent, third.WorkSpent));
        Finish(first);
        Finish(third);
        Assert.Equal(PathPlanState.Pending, third.State);
        Finish(second);
        Finish(third);

        Assert.Equal(new Vector2(0.5f, 5.5f), End(second));
        Assert.Equal(new Vector2(0.5f, 0.5f), End(third));
    }

    [Fact]
    public void ACancelledRequestInTheMiddleOfItsSearchLeavesAFreshSlot()
    {
        var (navigation, planner) = Field();
        using var pool = navigation.CreatePlanningWorkspaces(1);
        using var first = planner.BeginPath(West, Goal(East), 0f, PathQueryBudget.Default, pool);
        first.Advance(new(1));
        first.Advance(new(32));
        using var second = planner.BeginPath(West, Goal(North), 0f, PathQueryBudget.Default, pool);

        first.Cancel();
        Finish(second);

        Assert.Equal((PathPlanState.Cancelled, (NavPath?)null), (first.State, first.Result));
        Assert.Equal(new Vector2(0.5f, 5.5f), End(second));
    }

    // Each search can only be resumed for the last question it was given, so two requests never share one.
    [Fact]
    public void RequestsInterleavedAtTheSmallestQuotaKeepTheirOwnRoutes()
    {
        var (navigation, planner) = Field();
        using var pool = navigation.CreatePlanningWorkspaces(2);
        using var east = planner.BeginPath(West, Goal(East), 0f, PathQueryBudget.Default, pool);
        using var north = planner.BeginPath(West, Goal(North), 0f, PathQueryBudget.Default, pool);

        for (int call = 0; call < 10_000 && (east.Result is null || north.Result is null); call++)
        {
            east.Advance(new(1));
            north.Advance(new(1));
        }

        Assert.Equal(new Vector2(7.5f, 0.5f), End(east));
        Assert.Equal(new Vector2(0.5f, 5.5f), End(north));
    }

    [Fact]
    public void DisposingThePoolCancelsLeasedAndWaitingRequests()
    {
        var (navigation, planner) = Field();
        var pool = navigation.CreatePlanningWorkspaces(1);
        using var leased = planner.BeginPath(West, Goal(East), 0f, PathQueryBudget.Default, pool);
        leased.Advance(new(7));
        using var waiting = planner.BeginPath(West, Goal(North), 0f, PathQueryBudget.Default, pool);

        pool.Dispose();
        pool.Dispose();

        Assert.Equal((PathPlanState.Cancelled, PathPlanState.Cancelled), (leased.State, waiting.State));
        Assert.Throws<ObjectDisposedException>(() =>
            planner.BeginPath(West, Goal(East), 0f, PathQueryBudget.Default, pool));
    }

    [Fact]
    public void AGoalThatThrowsCancelsItsRequestAndPassesTheSlotOn()
    {
        var (navigation, planner) = Field();
        using var pool = navigation.CreatePlanningWorkspaces(1);
        var failure = new InvalidTimeZoneException();
        using var broken = planner.BeginPath(West, new NavGoalRegion(East, 1f, _ => throw failure), 0f,
            PathQueryBudget.Default, pool);
        using var next = planner.BeginPath(West, Goal(East), 0f, PathQueryBudget.Default, pool);

        Assert.Same(failure, Assert.Throws<InvalidTimeZoneException>(() => broken.Advance(new(7))));
        Finish(next);

        Assert.Equal(PathPlanState.Cancelled, broken.State);
        Assert.Equal(new Vector2(7.5f, 0.5f), End(next));
    }

    [Trait(WholeMapOnly.Reason, WholeMapOnly.NativeMap)]
    [Fact]
    public void ASearchThatCannotLetGoOfItsQuestionStillPassesTheSlotOn()
    {
        var (navigation, planner) = Field();
        using var pool = navigation.CreatePlanningWorkspaces(1);
        using var first = planner.BeginPath(West, Goal(East), 0f, PathQueryBudget.Default, pool);
        first.Advance(new(32));
        using var second = planner.BeginPath(West, Goal(North), 0f, PathQueryBudget.Default, pool);
        navigation.NativeView.Dispose();

        first.Cancel();

        // Only a request that holds the slot reaches the released map.
        Assert.Throws<InvalidOperationException>(() => Finish(second));
    }

    [Fact]
    public void APlanThatFailsOrIsRefusedLeavesTheFallbackForTheNext()
    {
        var (navigation, _) = Field();
        var planner = new GroundPlanner(navigation, straighten: true);
        using PathPlanWorkspaces foreign = Field().Navigation.CreatePlanningWorkspaces(1);
        var thrown = new NavGoalRegion(East, 1f, _ => throw new InvalidTimeZoneException());
        int Waypoints() => planner.FindPath(West, Goal(East), 0f, PathQueryBudget.Default).Waypoints.Count;
        int straight = Waypoints();

        planner.FallBackOnce();
        Assert.Throws<InvalidTimeZoneException>(() => planner.FindPath(West, thrown, 0f, PathQueryBudget.Default));
        Assert.Throws<ArgumentException>(() => ((IIncrementalRegionPathPlanner)planner)
            .BeginPath(West, Goal(East), 0f, PathQueryBudget.Default, foreign));

        Assert.True(Waypoints() > straight);
        Assert.Equal(straight, Waypoints());
    }

    [Fact]
    public void AGoalFunctionIsNotAskedWhenTheBodyCannotStandAtTheStart()
    {
        var (navigation, _) = Field();
        int asked = 0;
        var goal = new NavGoalRegion(East, 1f, _ => ++asked > 0);

        NavPath path = navigation.Planner.FindPath(new(-20f, 0f, 0.5f), goal, 0f, PathQueryBudget.Default);

        Assert.Equal((NavPathStatus.Unreachable, 0), (path.Status, asked));
    }

    // A native search refuses a second thread, so a shared one would fail a call here.
    [Fact]
    public void QuestionsAskedByManyThreadsAtOnceEachGetTheirOwnSearch()
    {
        GroundNavigation navigation = Flat(48, 48, 0f);
        Vector3[] goals = [new(47.5f, 0f, 47.5f), new(47.5f, 0f, 0.5f), new(0.5f, 0f, 47.5f), new(20.5f, 0f, 30.5f)];
        NavPath[] alone = goals.Select(goal => navigation.Planner.FindPath(West, goal, 0f, PathQueryBudget.Default))
            .ToArray();
        using var start = new Barrier(goals.Length);
        Exception? failed = null;
        var threads = goals.Select((goal, i) => new Thread(() =>
        {
            start.SignalAndWait();
            try
            {
                for (int call = 0; call < 200; call++)
                    Assert.Equal(alone[i].Waypoints,
                        navigation.Planner.FindPath(West, goal, 0f, PathQueryBudget.Default).Waypoints);
            }
            catch (Exception error)
            {
                Interlocked.CompareExchange(ref failed, error, null);
            }
        })).ToArray();

        foreach (Thread thread in threads) thread.Start();
        foreach (Thread thread in threads) thread.Join();

        Assert.Null(failed);
    }
}
