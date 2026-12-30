using System;
using System.Numerics;

namespace KhaozEngine.Navigation;

public sealed partial class GridPathPlanner
{
    readonly record struct PlannerLink(int ToId, float CostMeters, NavLinkKind Kind);

    // Narrow observations for the #1712 cost-policy contract. Neither changes planner state.
    internal double SpatialBoundScaleForTests => _spatialBound.Scale;
    internal float LinkCostMetersForTests(NavLink link) => LinkCost(link);

    float LinkCost(NavLink link) => LinkCost(link,
        _spatialBound.Distance(link.FromLayer, link.FromX, link.FromZ, link.ToLayer, link.ToX, link.ToZ));

    float LinkCost(NavLink link, double spatialSpan)
        => PlannerLinkPrices.Cost(_space, link, spatialSpan, _hopCostCells);

    static NavWaypointKind WaypointKind(NavLinkKind? kind) => kind switch
    {
        NavLinkKind.Hop => NavWaypointKind.Hop,
        NavLinkKind.Drop => NavWaypointKind.Drop,
        _ => NavWaypointKind.Walk,
    };
}
