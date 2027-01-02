using System;
using System.Numerics;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using Xunit;
using static KhaozEngine.Navigation.NavRouteAnswer;

namespace KhaozEngine.Tests.Movement;

public sealed class GroundPursuitRouteTests
{
    private const float Radius = 0.6f;

    private static GroundPursuitRoute Route(Func<int, NavRouteAnswer> level)
    {
        var path = new NavPath(NavPathStatus.Complete, [new(new(5f, 0f), 0), new(new(10f, 0f), 0), new(new(10f, 5f), 0)]);
        var goal = new NavGoalRegion(new(10f, 0f, 5f), 1f, _ => true);
        Assert.Equal(GroundPursuitDetail.None,
            GroundPursuitRoute.Validate(path, new Levels(level), goal, Vector3.Zero, (_, _) => true, out GroundPursuitRoute? route));
        return route!;
    }

    [Theory]
    [InlineData((int)Yes, (int)No, true, 10f)]
    [InlineData((int)No, (int)Yes, true, 10f)]
    [InlineData((int)No, (int)No, false, 5f)]
    [InlineData((int)Unknown, (int)No, true, 5f)]
    [InlineData((int)No, (int)Unknown, true, 5f)]
    [InlineData((int)Unknown, (int)Unknown, true, 5f)]
    [InlineData((int)Unknown, (int)Yes, true, 10f)]
    [InlineData((int)Unsure, (int)Unsure, true, 10f)]
    [InlineData((int)Unsure, (int)No, true, 10f)]
    [InlineData((int)No, (int)Unsure, true, 10f)]
    [InlineData((int)Unsure, (int)Unknown, true, 5f)]
    public void OnlyAnotherLevelOnBothLegsLeavesTheRoute(int active, int next, bool stays, float x)
    {
        GroundPursuitRoute route = Route(index => index == 0 ? (NavRouteAnswer)active : index == 1 ? (NavRouteAnswer)next : No);

        Assert.Equal(stays, route.Advance(new(5.1f, 0f, 0f), Radius, (_, _) => true));
        Assert.Equal(x, route.Active.X);
    }

    [Theory]
    [InlineData((int)Yes)]
    [InlineData((int)No)]
    [InlineData((int)Unknown)]
    [InlineData((int)Unsure)]
    public void TheLevelDecidesNothingFarBeforeAWaypoint(int answer)
    {
        GroundPursuitRoute route = Route(_ => (NavRouteAnswer)answer);

        foreach (Vector3 position in new Vector3[] { new(0f, 0f, 0f), new(4.3f, 9f, 0f), new(4.9f, 0f, 0.7f) })
        {
            Assert.True(route.Advance(position, Radius, (_, _) => true));
            Assert.Equal(5f, route.Active.X);
        }
    }

    private sealed class Levels(Func<int, NavRouteAnswer> level) : NavRouteMap
    {
        internal override bool IsSameAs(NavRouteMap other) => ReferenceEquals(this, other);

        internal override NavRouteAnswer OnLevel(NavPath path, int index, Vector2 begin, Vector3 feet) => level(index);

        internal override NavRouteAnswer FindRest(NavPath path, Span<Vector3> feet, int first = 0)
        {
            for (int i = 0; i < feet.Length; i++) feet[i] = new(path.Waypoints[i].Position.X, 0f, path.Waypoints[i].Position.Y);
            return Yes;
        }

        internal override NavRouteAnswer Drop(NavPath path, int index, out NavRouteDrop drop)
        {
            drop = default;
            return No;
        }
    }
}
