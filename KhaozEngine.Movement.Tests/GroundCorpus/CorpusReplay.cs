using System;
using System.Collections.Generic;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using Xunit;

namespace KhaozEngine.Tests.Movement.GroundCorpus;

/// <summary>Asks the run-time search each recorded question.</summary>
internal sealed class CorpusReplay(GroundNavigation navigation) : IDisposable
{
    private readonly Dictionary<uint, GroundNavigation> _views = new() { [0] = navigation };
    private PathPlanWorkspaces? _pool;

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
        GroundRoute Ask(bool straighten) => view.Ask(region is null
            ? GroundQuery.ToPoint(view, question.From, question.To, question.Budget, straighten)
            : GroundQuery.ToRegion(view, question.From, region, question.Budget, straighten));

        GroundRoute raw = Ask(false);
        GroundRoute final = question.Straighten ? Ask(true) : raw;
        SliceAnswer[] slices = [];
        if (question.Slice)
        {
            if (region is null || !ReferenceEquals(navigation, view))
                throw new InvalidOperationException("This question has no recorded incremental entry point.");
            slices = [Slice(view, question, region, final.Path, 31), Slice(view, question, region, final.Path, 193)];
        }

        return new(raw.Path.Status, BitConverter.DoubleToInt64Bits(raw.Price), raw.Expanded, raw.Certified ? 1 : 0,
            WaypointBits.Copy(raw.Path), WaypointBits.Copy(final.Path), slices);
    }

    private SliceAnswer Slice(GroundNavigation view, CorpusQuestion question, NavGoalRegion region, NavPath expected,
        int quota)
    {
        IIncrementalRegionPathPlanner planner = new GroundPlanner(view, question.Straighten);
        _pool ??= view.CreatePlanningWorkspaces(1, PathQueryBudget.Default);
        using var request = planner.BeginPath(question.From, region, view.AgentRadius, question.Budget, _pool);
        int calls = 0;
        while (request.State == PathPlanState.Pending)
        {
            long before = request.WorkSpent;
            request.Advance(new(quota));
            Assert.True(++calls <= 100_000 && (request.State == PathPlanState.Ready || request.WorkSpent > before),
                "The sliced request stopped making progress.");
        }
        Assert.Equal(PathPlanState.Ready, request.State);
        var route = Assert.IsType<NavPath>(request.Result);
        Assert.Equal(expected.Status, route.Status);
        Assert.Equal(WaypointBits.Copy(expected), WaypointBits.Copy(route));
        // The recorded sets count units by kind. A native request reports their sum.
        return new(quota, calls, [request.WorkSpent]);
    }

    public void Dispose() => _pool?.Dispose();
}
