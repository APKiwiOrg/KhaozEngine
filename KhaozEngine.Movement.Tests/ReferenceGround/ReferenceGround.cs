using System;
using System.Numerics;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;
using KhaozEngine.Tests.Navigation;
using Xunit;

namespace KhaozEngine.Tests.Movement;

/// <summary>The reference search with a profile's areas, and its segment rule, that judge the native ones.</summary>
internal sealed class ReferenceGround
{
    private readonly GroundNavigation _navigation;
    private readonly ReferenceGridPathPlanner _reference;

    internal ReferenceGround(GroundNavigation navigation)
    {
        _navigation = navigation;
        _reference = new ReferenceGridPathPlanner(navigation.Graph.Space, navigation.Graph, allowsTraversal:
            navigation.AreaExclusionSource is null ? null : link => ContactTerrainAreaExclusions.Allows(navigation, link));
    }

    internal ReferenceRoute Ask(Vector3 start, Vector3 goal, PathQueryBudget budget)
        => Resolve(_navigation, goal, out _)
            ? From(start, at => _reference.Ask(at, goal, _navigation.AgentRadius, budget)) : new(NavPath.Unreachable, 0d, 0);

    internal ReferenceRoute Ask(Vector3 start, NavGoalRegion goal, PathQueryBudget budget)
        => From(start, at => _reference.Ask(at, goal, _navigation.AgentRadius, budget));

    // The route of a body near an edge is the stand that it goes back to and the route from there.
    private ReferenceRoute From(Vector3 start, Func<Vector3, ReferenceRoute> ask)
    {
        if (Resolve(_navigation, start, out _)) return ask(start);
        if (_navigation.Map.WayBack(start) is not { } place) return new(NavPath.Unreachable, 0d, 0);
        Assert.True(Resolve(_navigation, place, out (int Layer, int X, int Z) stand), $"Nobody stands at {place}.");
        ReferenceRoute there = ask(place);
        var first = new NavWaypoint(new(place.X, place.Z), stand.Layer);
        return there.Path.Waypoints.Count == 0 || there.Path.Waypoints[0].Position == first.Position ? there
            : there with { Path = new(there.Path.Status, [first, .. there.Path.Waypoints]) };
    }

    /// <summary>Whether a finished route from <paramref name="start"/> still serves a body at <paramref name="feet"/>.</summary>
    internal bool SharesStart(Vector3 start, Vector3 feet)
    {
        if (!Resolve(_navigation, feet, out _))
            return !Resolve(_navigation, start, out _) && _navigation.Map.WayBack(feet) is { } place &&
                _navigation.Map.WayBack(start) == place;
        Vector3? from = Resolve(_navigation, start, out _) ? start : _navigation.Map.WayBack(start);
        return from is { } at && StartCell(at) is { } first && StartCell(feet) == first;
    }

    private (int Layer, int X, int Z)? StartCell(Vector3 feet)
    {
        int layer = _navigation.Graph.Space.LayerAt(feet);
        NavGrid grid = _navigation.Graph.Space.Layers[layer];
        (int x, int z) = grid.CellOf(feet.X, feet.Z);
        if (grid.ClearanceAt(x, z) == 0 || !_navigation.Graph.IsNodePassable(layer, x, z)) return null;
        if (_navigation.AreaExclusionSource is not null &&
            !ContactTerrainAreaExclusions.Allows(_navigation, new NavLink(layer, x, z, layer, x, z))) return null;
        return (layer, x, z);
    }

    internal static bool Resolve(GroundNavigation navigation, Vector3 feet, out (int Layer, int X, int Z) node)
    {
        node = default;
        if (!navigation.Footprint.Accepts(feet)) return false;
        double best = double.PositiveInfinity;
        for (int layer = 0; layer < navigation.Graph.Space.Layers.Count; layer++)
        {
            NavGrid grid = navigation.Graph.Space.Layers[layer];
            (int x, int z) = grid.CellOf(feet.X, feet.Z);
            if (grid.RestingHeightAt(x, z) is not float y) continue;
            double distance = Math.Abs((double)feet.Y - y);
            if (distance >= best) continue;
            best = distance;
            node = (layer, x, z);
        }
        return best <= Math.Max(navigation.StepHeight, GroundTraversalProbe.ArrivalTolerance) &&
            navigation.Graph.IsNodePassable(node.Layer, node.X, node.Z);
    }

    internal static bool AllowsSegment(GroundNavigation navigation, Vector3 fromFeet, Vector3 toFeet)
    {
        if (!Resolve(navigation, fromFeet, out var from) || !Resolve(navigation, toFeet, out var to) ||
            !navigation.Footprint.AcceptsSegment(fromFeet, toFeet)) return false;
        NavTraversalGraph graph = navigation.Graph;
        if (from.Layer != to.Layer) return graph.CanWalk(from.Layer, from.X, from.Z, to.Layer, to.X, to.Z);
        NavGrid grid = navigation.Graph.Space.Layers[from.Layer];
        int x = from.X, z = from.Z;
        double dx = (double)toFeet.X - fromFeet.X, dz = (double)toFeet.Z - fromFeet.Z;
        int sx = Math.Sign(dx), sz = Math.Sign(dz);
        double nextX = x == to.X ? double.PositiveInfinity : Crossing(fromFeet.X, dx, grid.OriginX, grid.CellSize, x, sx);
        double nextZ = z == to.Z ? double.PositiveInfinity : Crossing(fromFeet.Z, dz, grid.OriginZ, grid.CellSize, z, sz);
        double strideX = sx == 0 ? double.PositiveInfinity : grid.CellSize / Math.Abs(dx);
        double strideZ = sz == 0 ? double.PositiveInfinity : grid.CellSize / Math.Abs(dz);
        while (x != to.X || z != to.Z)
        {
            // Equal boundary crossings take the diagonal edge directly.
            int nx = nextX <= nextZ ? x + sx : x, nz = nextZ <= nextX ? z + sz : z;
            if (!graph.CanWalk(from.Layer, x, z, from.Layer, nx, nz)) return false;
            if (nx != x) nextX = nx == to.X ? double.PositiveInfinity : nextX + strideX;
            if (nz != z) nextZ = nz == to.Z ? double.PositiveInfinity : nextZ + strideZ;
            x = nx;
            z = nz;
        }
        return true;
    }

    private static double Crossing(float start, double delta, float origin, float size, int cell, int direction)
        => direction == 0 ? double.PositiveInfinity
            : (origin + (cell + (direction > 0 ? 1d : 0d)) * size - start) / delta;
}
