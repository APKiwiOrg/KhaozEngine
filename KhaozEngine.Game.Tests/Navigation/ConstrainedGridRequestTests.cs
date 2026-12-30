using System;
using KhaozEngine.Navigation;
using Xunit;
using GridPlanningWorkspaces = KhaozEngine.Navigation.GridPathPlanner.GridSearchRequest.GridPlanningWorkspaces;
using static KhaozEngine.Tests.Navigation.GridSearchRequestFixtures;

namespace KhaozEngine.Tests.Navigation;

public sealed class ConstrainedGridRequestTests
{
    [Fact]
    public void ConstrainedPlannerRefusesBothIncrementalDoorsWithoutCallingTheConstraint()
    {
        var space = NavSpace.Single(DisconnectedPlannerFixture.Grid(1, 1, (_, _) => true));
        var graph = new NavTraversalGraph(space, 0f, 1f, [new NavTraversalLayer(1, 1, [true], [0])], []);
        var constrainedPlanner = new GridPathPlanner(space, graph, _ => throw new InvalidOperationException());
        IIncrementalRegionPathPlanner constrained = constrainedPlanner;
        IIncrementalRegionPathPlanner plain = new GridPathPlanner(space, graph);
        using var pool = plain.CreateWorkspaces(1, PathQueryBudget.Default);
        Assert.True(plain.SupportsRequests);
        Assert.False(constrained.SupportsRequests);
        Assert.Throws<NotSupportedException>(() => constrained.CreateWorkspaces(1, PathQueryBudget.Default));
        Assert.Throws<NotSupportedException>(() => constrained.BeginPath(Start, End(1), 0f, PathQueryBudget.Default, pool));
        Assert.Throws<NotSupportedException>(() =>
            new GridPlanningWorkspaces(constrainedPlanner, 1, PathQueryBudget.Default));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void PointOnlyGridRefusesWorkspacesBeforeCheckingTheCount(int count)
    {
        IIncrementalRegionPathPlanner pointOnly =
            new GridPathPlanner(NavSpace.Single(NavGrid.FromWalkable(3, 1, 1f, 0f, 0f, (_, _) => true)));

        Assert.False(pointOnly.SupportsRequests);
        Assert.Throws<NotSupportedException>(() => pointOnly.CreateWorkspaces(count, PathQueryBudget.Default));
    }

    [Fact]
    public void PointOnlyGridRefusesRegionBeginBeforeCheckingPoolOwnership()
    {
        IIncrementalRegionPathPlanner pointOnly =
            new GridPathPlanner(NavSpace.Single(NavGrid.FromWalkable(3, 1, 1f, 0f, 0f, (_, _) => true)));
        IIncrementalRegionPathPlanner physical = Corridor(3);
        using var foreign = physical.CreateWorkspaces(1, PathQueryBudget.Default);

        Assert.False(pointOnly.SupportsRequests);
        Assert.Throws<NotSupportedException>(() =>
            pointOnly.BeginPath(Start, End(3), 0f, PathQueryBudget.Default, foreign));
    }
}
