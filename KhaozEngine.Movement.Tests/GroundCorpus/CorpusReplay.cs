using System;
using System.Collections.Generic;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using Xunit;
using GridSearchRequest = KhaozEngine.Navigation.GridPathPlanner.GridSearchRequest;

namespace KhaozEngine.Tests.Movement.GroundCorpus;

internal sealed class CorpusReplay(GroundNavigation navigation, int narrowQuota = 31, int wideQuota = 193) : IDisposable
{
    private readonly Dictionary<uint, GroundNavigation> _views = new() { [0] = navigation };
    private readonly CorpusRoutePrice _prices = new(navigation);

    private PathPlanWorkspaces? _pool;
    private IIncrementalRegionPathPlanner? _straightener;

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
        var before = view.SynchronousWorkForTests;
        NavPath raw = region is null
            ? view.Planner.FindPath(question.From, question.To, view.AgentRadius, question.Budget)
            : view.Planner.FindPath(question.From, region, view.AgentRadius, question.Budget);
        var after = view.SynchronousWorkForTests;
        int expanded = checked((int)(after.Expanded - before.Expanded));
        int certificate = after.Certificates - before.Certificates;
        NavPath final = question.Straighten
            ? new RouteStraightener(new SegmentAdmissionFixture.FixedPath(raw), view.Space, view.AllowsSegment)
                .FindPath(question.From, question.To, view.AgentRadius, question.Budget)
            : raw;

        WaypointBits[] rawBits = WaypointBits.Copy(raw), finalBits = WaypointBits.Copy(final);
        SliceAnswer[] slices = [];
        if (question.Slice)
        {
            if (region is null || !ReferenceEquals(navigation, view) || !view.SupportsPlanningRequests)
                throw new InvalidOperationException("This question has no incremental C# entry point.");
            slices = [Slice(view, question, region, finalBits, raw.Status, narrowQuota, expanded),
                Slice(view, question, region, finalBits, raw.Status, wideQuota, expanded)];
        }

        double price = _prices.Sum(view, question, raw);
        return new(raw.Status, BitConverter.DoubleToInt64Bits(price), expanded, certificate, rawBits, finalBits, slices);
    }

    private SliceAnswer Slice(GroundNavigation view, CorpusQuestion question, NavGoalRegion region,
        WaypointBits[] expected, NavPathStatus status, int quota, int expanded)
    {
        IIncrementalRegionPathPlanner planner = question.Straighten
            ? _straightener ??= new RouteStraightener(view) : (IIncrementalRegionPathPlanner)view.Planner;
        _pool ??= view.CreatePlanningWorkspaces(1, PathQueryBudget.Default);
        using var request = (GridSearchRequest)planner.BeginPath(question.From, region, view.AgentRadius, question.Budget, _pool);
        var work = new PathWorkByKind();
        int calls = 0;
        while (request.State == PathPlanState.Pending)
        {
            long before = request.WorkSpent;
            request.AdvanceForTests(new(quota), work);
            Assert.True(++calls <= 100_000 && (request.State == PathPlanState.Ready || request.WorkSpent > before),
                "The sliced request stopped making progress.");
        }
        Assert.Equal(PathPlanState.Ready, request.State);
        var route = Assert.IsType<NavPath>(request.Result);
        Assert.Equal(status, route.Status);
        Assert.Equal(expected, WaypointBits.Copy(route));
        Assert.Equal(request.WorkSpent, work.Total);

        // Every expanded node examines eight neighbours, except the terminal goal, which examines none.
        long visit = 8L * PathWorkWeights.For(GridPathPlanner.SearchPhase.Neighbor);
        Assert.Equal(0L, work[PathWorkKind.Neighbor] % visit);
        int slicedExpanded = checked((int)(work[PathWorkKind.Neighbor] / visit)) + (status == NavPathStatus.Complete ? 1 : 0);
        Assert.Equal(expanded, slicedExpanded);
        var totals = new long[(int)PathWorkKind.Count];
        for (int i = 0; i < totals.Length; i++) totals[i] = work[(PathWorkKind)i];
        return new(quota, calls, totals);
    }

    public void Dispose() => _pool?.Dispose();
}
