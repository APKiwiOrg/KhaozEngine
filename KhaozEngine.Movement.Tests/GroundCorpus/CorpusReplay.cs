using System;
using System.Collections.Generic;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using Xunit;
using GridSearchRequest = KhaozEngine.Navigation.GridPathPlanner.GridSearchRequest;

namespace KhaozEngine.Tests.Movement.GroundCorpus;

internal sealed class CorpusReplay(GroundNavigation navigation)
{
    private readonly Dictionary<uint, GroundNavigation> _views = new() { [0] = navigation };
    private readonly CorpusRoutePrice _prices = new(navigation);

    internal CorpusAnswer Answer(CorpusQuestion question)
    {
        if (!_views.TryGetValue(question.Excluded, out var view))
            _views.Add(question.Excluded, view = navigation.ExcludingAreas(question.Excluded));
        return question.Kind switch
        {
            QuestionKind.FootprintPoint => new SegmentAnswer(view.Footprint.Accepts(question.From)),
            QuestionKind.FootprintSegment => new SegmentAnswer(view.Footprint.AcceptsSegment(question.From, question.To)),
            QuestionKind.WalkSegment => new SegmentAnswer(view.AllowsSegment(question.From, question.To)),
            QuestionKind.Path => FindPath(view, question),
            _ => throw new ArgumentOutOfRangeException(nameof(question)),
        };
    }

    private RouteAnswer FindPath(GroundNavigation view, CorpusQuestion question)
    {
        NavGoalRegion? region = question.Goal.Kind == GoalKind.Point ? null : question.Goal.Region(view);
        GridPathPlanner? grid = view.SupportsPlanningRequests ? view.RequestGrid : null;
        var before = grid?.WorkForTests;
        NavPath raw = Search(view, question, region, question.Budget.MaxExpandedNodes);
        var after = grid?.WorkForTests;
        int certificate = before is null ? -1 : after!.Value.Certificates - before.Value.Certificates;
        NavPath final = question.Straighten
            ? new RouteStraightener(new SegmentAdmissionFixture.FixedPath(raw), view.Space, view.AllowsSegment)
                .FindPath(question.From, question.To, view.AgentRadius, question.Budget)
            : raw;

        WaypointBits[] rawBits = WaypointBits.Copy(raw), finalBits = WaypointBits.Copy(final);
        int expanded = -1;
        if (before is not null && after == before || certificate == 1) expanded = 0;

        SliceAnswer[] slices = [];
        if (question.Slice)
        {
            if (region is null || grid is null)
                throw new InvalidOperationException("This question has no incremental C# entry point.");
            slices = [Slice(view, question, region, finalBits, raw.Status, 31, out expanded),
                Slice(view, question, region, finalBits, raw.Status, 193, out int wideExpanded)];
            Assert.Equal(expanded, wideExpanded);
        }
        else if (raw.Status == NavPathStatus.Complete)
        {
            expanded = MinimumCompleteLimit(view, question, region, raw.Waypoints.Count);
        }

        double price = _prices.Sum(view, question, raw);
        return new(raw.Status, BitConverter.DoubleToInt64Bits(price), expanded, certificate, rawBits, finalBits, slices);
    }

    private static NavPath Search(GroundNavigation view, CorpusQuestion question, NavGoalRegion? region, int limit)
    {
        var budget = new PathQueryBudget
        {
            MaxExpandedNodes = limit,
            SnapRadius = question.Budget.SnapRadius,
            WalkOnly = question.Budget.WalkOnly,
        };
        return region is null ? view.Planner.FindPath(question.From, question.To, view.AgentRadius, budget)
            : view.Planner.FindPath(question.From, region, view.AgentRadius, budget);
    }

    // The synchronous cap is checked before each pop. The first cap that completes is the goal's expansion ordinal.
    private static int MinimumCompleteLimit(GroundNavigation view, CorpusQuestion question, NavGoalRegion? region,
        int waypoints)
    {
        int low = Math.Max(1, waypoints), cap = question.Budget.MaxExpandedNodes;
        int high = low;
        while (high < cap && Search(view, question, region, high).Status != NavPathStatus.Complete)
        {
            low = high + 1;
            high = Math.Min(cap, high * 2);
        }
        while (low < high)
        {
            int limit = low + (high - low) / 2;
            if (Search(view, question, region, limit).Status == NavPathStatus.Complete) high = limit;
            else low = limit + 1;
        }
        return low;
    }

    private static SliceAnswer Slice(GroundNavigation view, CorpusQuestion question, NavGoalRegion region,
        WaypointBits[] expected, NavPathStatus status, int quota, out int expanded)
    {
        IIncrementalRegionPathPlanner planner = question.Straighten
            ? new RouteStraightener(view) : (IIncrementalRegionPathPlanner)view.Planner;
        using var pool = planner.CreateWorkspaces(1, question.Budget);
        using var request = (GridSearchRequest)planner.BeginPath(question.From, region, view.AgentRadius, question.Budget, pool);
        var work = new PathWorkByKind();
        int calls = 0;
        while (request.State == PathPlanState.Pending)
        {
            long before = request.WorkSpent;
            request.AdvanceForTests(new(quota), work);
            Assert.True(++calls <= 100_000 && request.WorkSpent > before, "The sliced request stopped making progress.");
        }
        Assert.Equal(PathPlanState.Ready, request.State);
        var route = Assert.IsType<NavPath>(request.Result);
        Assert.Equal(status, route.Status);
        Assert.Equal(expected, WaypointBits.Copy(route));
        Assert.Equal(request.WorkSpent, work.Total);

        // Every expanded node examines eight neighbours, except the terminal goal, which examines none.
        long visit = 8L * PathWorkWeights.For(GridPathPlanner.SearchPhase.Neighbor);
        Assert.Equal(0L, work[PathWorkKind.Neighbor] % visit);
        expanded = checked((int)(work[PathWorkKind.Neighbor] / visit)) + (status == NavPathStatus.Complete ? 1 : 0);
        var totals = new long[(int)PathWorkKind.Count];
        for (int i = 0; i < totals.Length; i++) totals[i] = work[(PathWorkKind)i];
        return new(quota, calls, totals);
    }
}
