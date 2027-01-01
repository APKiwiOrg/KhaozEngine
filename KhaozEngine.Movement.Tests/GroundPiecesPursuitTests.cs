using System;
using System.Numerics;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Movement.Fixtures;
using Xunit;
using static KhaozEngine.Tests.Movement.Fixtures.PiecesField;

namespace KhaozEngine.Tests.Movement;

/// <summary>Pursuits on a path world that changes while they judge their route.</summary>
public sealed class GroundPiecesPursuitTests
{
    private static readonly GroundNavigation Low = SegmentAdmissionFixture.Flat(64, 64, Tuning.CapsuleRadius);
    private static readonly GroundNavigation High = SegmentAdmissionFixture.Flat(64, 64, Tuning.CapsuleRadius, ground: 3f);

    [Theory]
    [InlineData(1, true, GroundPursuitStatus.Ready, GroundPursuitDetail.None)]
    [InlineData(2, true, GroundPursuitStatus.Ready, GroundPursuitDetail.None)]
    [InlineData(1, false, GroundPursuitStatus.Ready, GroundPursuitDetail.None)]
    [InlineData(int.MaxValue, true, GroundPursuitStatus.NoPath, GroundPursuitDetail.MapChanged)]
    [InlineData(int.MaxValue, false, GroundPursuitStatus.NoPath, GroundPursuitDetail.MapChanged)]
    public void ARouteIsJudgedAgainWhenTheMapChangedAroundTheFirstTry(int changes, bool putsBack,
        GroundPursuitStatus status, GroundPursuitDetail detail)
    {
        using var pieces = new PathWorldLoader(Low, InOneSquare).LoadAll();
        using var context = Ground();
        var pursuit = new GroundPursuit(new GroundPlanner(pieces.Navigation, straighten: true, MissingBlocks.Stop),
            pieces.Navigation.Map.Routes, Judge, follow: null);

        var found = pursuit.Admit(At(5.5f, 5.5f), Tuning, Target(20.5f, 5.5f), new(200f, 400f, 0.5f), context);

        Assert.Equal((status, detail), (found.Status, found.Detail));
        pursuit.Reset();
        changes = 0;
        pieces.Edit(new(0, 0));
        Assert.Equal(0ul, pieces.OldBlocks.routes);

        bool Judge(Vector3 from, Vector3 to)
        {
            if (changes-- <= 0) return pieces.Navigation.AllowsSegment(from, to);
            if (!putsBack)
            {
                pieces.Edit(new(0, 0));
                return pieces.Navigation.AllowsSegment(from, to);
            }
            pieces.Show(High);
            bool allowed = pieces.Navigation.AllowsSegment(from, to);
            pieces.Show(Low);
            return allowed;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AShortcutOnlyCountsOnTheMapOfTheRoute(bool changes)
    {
        using var pieces = new PathWorldLoader(Low, InOneSquare).LoadAll();
        NavRouteMap map = pieces.Navigation.Map.Routes;
        Vector3 start = new(5.5f, 0f, 3.5f), end = new(9.5f, 0f, 7.5f);
        NavPath path = pieces.Navigation.Planner.FindPath(start, SegmentAdmissionFixture.Goal(end), Tuning.CapsuleRadius,
            PathQueryBudget.Default);
        Assert.Equal(GroundPursuitDetail.None, GroundPursuitRoute.Validate(path, map, SegmentAdmissionFixture.Goal(end),
            start, pieces.Navigation.AllowsSegment, out GroundPursuitRoute? route));
        Vector3 first = route!.Active;

        Assert.True(route.Advance(first, 0.1f, (_, _) =>
        {
            if (changes) pieces.Show(High);
            if (changes) pieces.Show(Low);
            return true;
        }));

        Assert.Equal(changes, route.Active == first);
        route.LetGo();
    }

    [Theory]
    [InlineData(0, GroundPursuitDetail.ExcludedArea)]
    [InlineData(1, GroundPursuitDetail.ExcludedArea)]
    [InlineData(int.MaxValue, GroundPursuitDetail.MapChanged)]
    public void TheReasonOfARefusalOnlyCountsOnTheMapOfTheRefusal(int changes, GroundPursuitDetail reason)
    {
        GroundNavigation split = SegmentAdmissionFixture.Flat(64, 64, Tuning.CapsuleRadius, (x, _) => x == 20 ? 1u : 0u);
        using var pieces = new PathWorldLoader(split, InOneSquare).LoadAll();
        using var context = Ground();
        GroundNavigation around = pieces.Navigation.ExcludingAreas(1);
        // The map is another one for a moment, and the route that ends before the area is current again after that.
        var planner = new Planned(new GroundPlanner(around, straighten: true, MissingBlocks.Stop), () =>
        {
            if (changes-- <= 0) return;
            pieces.Show(High);
            pieces.Show(split);
        });
        var pursuit = new GroundPursuit(planner, around.Map.Routes, around.AllowsSegment, null, around);

        var found = pursuit.Admit(At(15.5f, 20.5f), Tuning, Target(27.5f, 20.5f), new(200f, 400f, 0.5f), context);

        Assert.Equal((GroundPursuitStatus.NoPath, reason), (found.Status, found.Detail));
    }

    /// <summary>A planner after whose answers something happens.</summary>
    private sealed class Planned(IRegionPathPlanner planner, Action after) : IRegionPathPlanner
    {
        public NavPath FindPath(Vector3 start, Vector3 goal, float agentRadius, PathQueryBudget budget)
            => planner.FindPath(start, goal, agentRadius, budget);

        public NavPath FindPath(Vector3 start, NavGoalRegion goal, float agentRadius, PathQueryBudget budget)
        {
            NavPath path = planner.FindPath(start, goal, agentRadius, budget);
            after();
            return path;
        }
    }
}
