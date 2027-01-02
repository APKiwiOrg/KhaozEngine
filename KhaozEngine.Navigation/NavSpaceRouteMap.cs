using System;
using System.Numerics;

namespace KhaozEngine.Navigation;

/// <summary>A whole map, whose layers name the level of each waypoint.</summary>
internal sealed class NavSpaceRouteMap(NavSpace space) : NavRouteMap
{
    private readonly NavSpace _space = space;

    internal override bool IsSameAs(NavRouteMap other)
        => other is NavSpaceRouteMap whole && ReferenceEquals(_space, whole._space);

    internal override NavRouteAnswer OnLevel(NavPath path, int index, Vector2 begin, Vector3 feet)
        => _space.LayerAt(feet) == path.Waypoints[index].Layer ? NavRouteAnswer.Yes : NavRouteAnswer.No;

    internal override NavRouteAnswer FindRest(NavPath path, Span<Vector3> feet, int first = 0)
    {
        for (int i = 0; i < feet.Length; i++)
        {
            NavWaypoint waypoint = path.Waypoints[first + i];
            if ((uint)waypoint.Layer >= (uint)_space.Layers.Count ||
                !float.IsFinite(waypoint.Position.X) || !float.IsFinite(waypoint.Position.Y)) return NavRouteAnswer.No;
            NavGrid grid = _space.Layers[waypoint.Layer];
            (int x, int z) = grid.CellOf(waypoint.Position.X, waypoint.Position.Y);
            if (grid.RestingHeightAt(x, z) is not float height || !float.IsFinite(height)) return NavRouteAnswer.No;
            feet[i] = new(waypoint.Position.X, height, waypoint.Position.Y);
        }
        return NavRouteAnswer.Yes;
    }

    internal override NavRouteAnswer Drop(NavPath path, int index, out NavRouteDrop drop)
    {
        if (index == 0) throw new InvalidOperationException("A Drop requires a mandatory source waypoint.");
        NavWaypoint source = path.Waypoints[index - 1], landing = path.Waypoints[index];
        NavGrid from = _space.Layers[source.Layer], to = _space.Layers[landing.Layer];
        var (sx, sz) = from.CellOf(source.Position.X, source.Position.Y);
        var (tx, tz) = to.CellOf(landing.Position.X, landing.Position.Y);
        float sy = from.RestingHeightAt(sx, sz) ?? throw new InvalidOperationException("Drop source has no physical height.");
        float ty = to.RestingHeightAt(tx, tz) ?? throw new InvalidOperationException("Drop landing has no physical height.");
        Vector2 start = from.CellCenter(sx, sz), end = to.CellCenter(tx, tz);
        var link = new NavLink(source.Layer, sx, sz, landing.Layer, tx, tz) { Kind = NavLinkKind.Drop };
        drop = new(new(link, new(start.X, sy, start.Y), new(end.X, ty, end.Y)), World: null);
        return NavRouteAnswer.Yes;
    }
}
