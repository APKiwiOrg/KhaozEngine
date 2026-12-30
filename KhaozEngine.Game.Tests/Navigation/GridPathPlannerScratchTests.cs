using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using KhaozEngine.Navigation;
using Xunit;

namespace KhaozEngine.Tests.Navigation;

/// <summary>
/// The working memory that a planner reuses (KhaozEngine#1288): a warmed query allocates only the path it returns,
/// and overlapping queries on one planner never share it.
/// </summary>
[Collection("AllocSensitive")]
public class GridPathPlannerScratchTests
{
    const int Size = 128;
    const float AgentRadius = 0.25f;
    static readonly PathQueryBudget Budget = new() { MaxExpandedNodes = 100_000, SnapRadius = 3f };

    // Open ground with a wall the straight line from Start to Goal crosses, so a point query runs A* and
    // the string pull rather than the line-of-sight fast path.
    static readonly NavSpace WalledSpace = NavSpace.Single(NavGrid.FromSurfaces(Size, Size, 0.5f, 0f, 0f,
        (x, z) => new NavSurfaceSample(!(x == 64 && z >= 40 && z < 90), 0f, 2f), 0.5f, 1f, -1f, 2f));

    static readonly Vector3 Start = new(20f, 0f, 32f);
    static readonly Vector3 Goal = new(44f, 0f, 32f);

    [Fact]
    public void WarmedPointQueryAllocatesOnlyItsPath()
    {
        var planner = new GridPathPlanner(WalledSpace);
        AssertAllocatesOnlyThePath("point query",
            () => planner.FindPath(Start, Goal, AgentRadius, Budget));
    }

    [Fact]
    public void WarmedRegionQueryAllocatesOnlyItsPath()
    {
        var planner = new GridPathPlanner(WalledSpace);
        var region = new NavGoalRegion(Goal, 1f, feet => Vector3.Distance(feet, Goal) <= 1f);
        AssertAllocatesOnlyThePath("region query",
            () => planner.FindPath(Start, region, AgentRadius, Budget));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WarmedSlicedRequestAllocatesOnlyItsPath(bool reachable)
    {
        IIncrementalRegionPathPlanner planner = new GridPathPlanner(WalledSpace);
        var region = new NavGoalRegion(Goal, 1f, feet => reachable && Vector3.Distance(feet, Goal) <= 1f);
        using var pool = planner.CreateWorkspaces(1, Budget);
        PathPlanRequest Pending()
        {
            PathPlanRequest request = planner.BeginPath(Start, region, AgentRadius, Budget, pool);
            request.Advance(new(1));
            Assert.Null(request.Result);
            return request;
        }
        NavPath path;
        using (PathPlanRequest warm = Pending())
        {
            warm.Advance(new(int.MaxValue));
            path = Assert.IsType<NavPath>(warm.Result);
        }
        Assert.Equal(reachable ? NavPathStatus.Complete : NavPathStatus.Unreachable, path.Status);

        using PathPlanRequest request = Pending();
        long allocated = AllocationMeasurement.Measure("publishing advance", () => request.Advance(new(int.MaxValue)));

        Assert.NotNull(request.Result);
        Assert.Equal(reachable ? PathBytes(path) : 0, allocated);
    }

    [Fact]
    public void WarmedRefusedQueryAllocatesNothing()
    {
        var planner = new GridPathPlanner(WalledSpace);
        var region = new NavGoalRegion(Goal, 1f, _ => false);
        NavPath Refused() => planner.FindPath(Start, region, AgentRadius, Budget);
        Assert.Equal(NavPathStatus.Unreachable, Refused().Status);

        AllocationMeasurement.NoPerCallAllocation("refused query", () => Refused());
    }

    [Fact]
    public void ASpaceDoesNotOutliveItsPlanners()
    {
        WeakReference space = PlanOnce();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(space.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference PlanOnce()
    {
        NavSpace space = NavSpace.Single(NavGrid.FromWalkable(8, 8, 1f, 0f, 0f, (_, _) => true));
        NavPath path = new GridPathPlanner(space).FindPath(new(0.5f, 0f, 0.5f), new Vector3(6.5f, 0f, 6.5f), 0f, Budget);
        Assert.Equal(NavPathStatus.Complete, path.Status);
        return new WeakReference(space);
    }

    [Fact]
    public void ConcurrentQueriesOnOnePlannerMatchSequentialRoutes()
    {
        var corpus = new PlannerCorpus(4001);
        NavSpace space = corpus.NextSpace(surfaces: true);
        var reference = new GridPathPlanner(space);
        var queries = new List<(Vector3 Start, Vector3 Goal, NavGoalRegion Region)>();
        for (int i = 0; i < 24; i++) queries.Add((corpus.NextPoint(), corpus.NextPoint(), corpus.NextRegion()));
        var expected = new List<(NavPath Point, NavPath Region)>();
        foreach ((Vector3 start, Vector3 goal, NavGoalRegion region) in queries)
            expected.Add((reference.FindPath(start, goal, 0f, PathQueryBudget.Default),
                reference.FindPath(start, region, 0f, PathQueryBudget.Default)));

        var planner = new GridPathPlanner(space);
        const int threads = 4;
        using var gate = new Barrier(threads);
        var failures = new List<Exception>();
        var workers = new Thread[threads];
        for (int t = 0; t < threads; t++)
        {
            int offset = t * 5;
            workers[t] = new Thread(() =>
            {
                try
                {
                    gate.SignalAndWait();
                    for (int round = 0; round < 10; round++)
                        for (int i = 0; i < queries.Count; i++)
                        {
                            int q = (i + offset + round) % queries.Count;
                            (Vector3 start, Vector3 goal, NavGoalRegion region) = queries[q];
                            GridPathPlannerEqualityCorpusTests.AssertSame(expected[q].Point,
                                planner.FindPath(start, goal, 0f, PathQueryBudget.Default), null, $"point {q}");
                            GridPathPlannerEqualityCorpusTests.AssertSame(expected[q].Region,
                                planner.FindPath(start, region, 0f, PathQueryBudget.Default), null, $"region {q}");
                        }
                }
                catch (Exception e)
                {
                    lock (failures) failures.Add(e);
                }
            });
            workers[t].Start();
        }
        foreach (Thread worker in workers) worker.Join();

        Assert.Empty(failures);
    }

    [Fact]
    public void RegionPredicateMayQueryTheSamePlanner()
    {
        var planner = new GridPathPlanner(WalledSpace);
        var reference = new ReferenceGridPathPlanner(WalledSpace);
        NavGoalRegion Region(IPathPlanner inner) => new(Goal, 1f, feet =>
            Vector3.Distance(feet, Goal) <= 1f &&
            inner.FindPath(Goal, feet, AgentRadius, Budget).Status == NavPathStatus.Complete);

        GridPathPlannerEqualityCorpusTests.AssertSame(
            reference.FindPath(Start, Region(reference), AgentRadius, Budget),
            planner.FindPath(Start, Region(planner), AgentRadius, Budget), null, "re-entrant region");
    }

    static void AssertAllocatesOnlyThePath(string description, Func<NavPath> query)
    {
        NavPath path = query();
        Assert.Equal(NavPathStatus.Complete, path.Status);
        Assert.True(path.Waypoints.Count > 1, $"{description} should exercise the search, not the straight shot");
        query();

        long expected = PathBytes(path);
        long actual = AllocationMeasurement.Measure(description, () => GC.KeepAlive(query()));
        Assert.True(actual == expected, $"{description} allocated {actual} bytes, its path alone costs {expected}");
    }

    // An equal path built directly allocates its waypoint array, the read-only view and the path.
    static long PathBytes(NavPath path)
    {
        Func<NavPath> pathOnly = () => new NavPath(path.Status, new NavWaypoint[path.Waypoints.Count]);
        pathOnly();
        return AllocationMeasurement.Measure("path alone", () => GC.KeepAlive(pathOnly()));
    }
}
