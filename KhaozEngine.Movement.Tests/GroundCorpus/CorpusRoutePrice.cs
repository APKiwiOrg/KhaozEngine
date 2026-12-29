using System;
using System.Linq;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;

namespace KhaozEngine.Tests.Movement.GroundCorpus;

internal sealed class CorpusRoutePrice
{
    private readonly ILookup<(int Layer, int X, int Z), NavLink> _links;
    private readonly GridPathPlanner _prices;

    internal CorpusRoutePrice(GroundNavigation navigation)
    {
        _links = navigation.Graph.Links.ToLookup(link => (link.FromLayer, link.FromX, link.FromZ));
        _prices = navigation.SupportsPlanningRequests ? navigation.RequestGrid
            : new(navigation.Space, navigation.Graph);
    }

    internal double Sum(GroundNavigation view, CorpusQuestion question, NavPath path)
    {
        int layer = view.Space.LayerAt(question.From);
        var (x, z) = view.Space.Layers[layer].CellOf(question.From.X, question.From.Z);
        double price = 0d;
        foreach (var waypoint in path.Waypoints)
        {
            var grid = view.Space.Layers[waypoint.Layer];
            var (tx, tz) = grid.CellOf(waypoint.Position.X, waypoint.Position.Y);
            if ((layer, x, z) == (waypoint.Layer, tx, tz) && waypoint.Kind == NavWaypointKind.Walk) continue;

            var edge = new NavLink(layer, x, z, waypoint.Layer, tx, tz);
            float cost = WalkingPrice(view, edge, waypoint.Kind);
            foreach (var link in _links[(layer, x, z)])
            {
                if ((link with { Kind = NavLinkKind.Stair }) != edge || !Matches(link.Kind, waypoint.Kind)) continue;
                // Only walk markers can name either a regular exit or a stair.
                if (waypoint.Kind == NavWaypointKind.Walk && view.Footprint.HasAreaExclusions &&
                    !ContactTerrainAreaExclusions.Allows(view, link)) continue;
                cost = Math.Min(cost, _prices.LinkCostMetersForTests(link));
            }
            if (!float.IsFinite(cost)) cost = WalkingPrice(view, edge, waypoint.Kind, checkExclusions: false);
            if (!float.IsFinite(cost))
                throw new InvalidOperationException($"No priced edge from ({layer}, {x}, {z}) to ({waypoint.Layer}, {tx}, {tz}).");
            price += cost;
            (layer, x, z) = (waypoint.Layer, tx, tz);
        }
        return price;
    }

    private static float WalkingPrice(GroundNavigation view, NavLink edge, NavWaypointKind kind, bool checkExclusions = true)
    {
        if (kind != NavWaypointKind.Walk || edge.FromLayer != edge.ToLayer || !view.Graph.CanWalkNeighbor(
            edge.FromLayer, edge.FromX, edge.FromZ, edge.ToX, edge.ToZ)) return float.PositiveInfinity;
        bool diagonal = edge.FromX != edge.ToX && edge.FromZ != edge.ToZ;
        if (checkExclusions && view.Footprint.HasAreaExclusions &&
            (!ContactTerrainAreaExclusions.Allows(view, edge) || diagonal &&
             (!AllowsCell(view, edge.FromLayer, edge.ToX, edge.FromZ) ||
              !AllowsCell(view, edge.FromLayer, edge.FromX, edge.ToZ)))) return float.PositiveInfinity;
        return PlannerWalkingPrices.Cost(view.Space.Layers[edge.FromLayer].CellSize, diagonal);
    }

    private static bool AllowsCell(GroundNavigation view, int layer, int x, int z)
        => ContactTerrainAreaExclusions.Allows(view, new(layer, x, z, layer, x, z));

    private static bool Matches(NavLinkKind link, NavWaypointKind waypoint) => (link, waypoint) switch
    {
        (NavLinkKind.Stair, NavWaypointKind.Walk) or (NavLinkKind.Hop, NavWaypointKind.Hop) or
            (NavLinkKind.Drop, NavWaypointKind.Drop) => true,
        _ => false,
    };
}
