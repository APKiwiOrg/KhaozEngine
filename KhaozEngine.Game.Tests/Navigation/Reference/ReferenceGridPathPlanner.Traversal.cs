using System;
using System.Collections.Generic;
using System.Numerics;

using KhaozEngine.Navigation;

namespace KhaozEngine.Tests.Navigation;

internal sealed partial class ReferenceGridPathPlanner
{
    readonly NavTraversalGraph? _traversal;

    readonly Func<NavLink, bool>? _allowsTraversal;

    /// <summary>Searches the accepted cells, exits and links of a graph over the same grids. A caller's
    /// <paramref name="allowsTraversal"/> can close more: a cell as a link to itself, and each step and link.</summary>
    public ReferenceGridPathPlanner(NavSpace space, NavTraversalGraph traversal, float hopCostCells = 4f,
        Func<NavLink, bool>? allowsTraversal = null)
        : this(ValidateTraversalSpace(space, traversal), hopCostCells, traversal)
        => _allowsTraversal = allowsTraversal;

    static NavSpace ValidateTraversalSpace(NavSpace space, NavTraversalGraph traversal)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(traversal);
        NavSpace snapshot = traversal.Space;
        if (space.Layers.Count != snapshot.Layers.Count || space.Links.Count != snapshot.Links.Count)
            throw new ArgumentException("Space must match the traversal graph's source topology.", nameof(space));
        for (int i = 0; i < space.Layers.Count; i++)
            if (!ReferenceEquals(space.Layers[i], snapshot.Layers[i]))
                throw new ArgumentException("Space must use the traversal graph's source grids.", nameof(space));
        for (int i = 0; i < space.Links.Count; i++)
            if (space.Links[i] != snapshot.Links[i])
                throw new ArgumentException("Space must match the traversal graph's source links.", nameof(space));
        return snapshot;
    }

    void ValidateTraversalRadius(float agentRadius)
    {
        if (_traversal is not null && agentRadius != _traversal.AgentRadius)
            throw new ArgumentException("Query radius must equal the traversal profile radius.", nameof(agentRadius));
    }

    bool Blocks(int layer, float agentRadius, int x, int z)
        => _traversal is null
            ? Blocks(_space.Layers[layer], agentRadius, x, z)
            : Blocks(_space.Layers[layer], 0f, x, z) || !_traversal.IsNodePassable(layer, x, z) ||
                !Allows(new(layer, x, z, layer, x, z));

    bool CanWalk(int layer, int x, int z, int nx, int nz)
        => (_traversal is null || _traversal.CanWalkNeighbor(layer, x, z, nx, nz)) && Allows(new(layer, x, z, layer, nx, nz));

    bool CanCross(NavLink link)
        => (_traversal is null || _traversal.CanTraverse(link.FromLayer, link.FromX, link.FromZ, link.ToLayer, link.ToX, link.ToZ)) &&
            Allows(link);

    bool Allows(NavLink step) => _allowsTraversal is null || _allowsTraversal(step);

    Vector2? SnapTraversal(int layer, int x, int z, out bool snappedToOwnCell)
    {
        snappedToOwnCell = !Blocks(layer, 0f, x, z);
        return snappedToOwnCell ? _space.Layers[layer].CellCenter(x, z) : null;
    }

    // Every cell but the start, which only a link that leaves it keeps.
    NavPath ReconstructTraversal(List<int> chain, NavLinkKind?[] cameBy, bool reachedGoal)
    {
        var waypoints = new List<NavWaypoint>();
        for (int i = chain.Count > 1 && cameBy[chain[1]] is null ? 1 : 0; i < chain.Count; i++)
        {
            (int layer, int x, int z) = Decode(chain[i]);
            waypoints.Add(new NavWaypoint(_space.Layers[layer].CellCenter(x, z), layer) { Kind = Marker(cameBy[chain[i]]) });
        }
        return new NavPath(reachedGoal ? NavPathStatus.Complete : NavPathStatus.Partial, waypoints);
    }

    static NavWaypointKind Marker(NavLinkKind? link) => link switch
    {
        NavLinkKind.Hop => NavWaypointKind.Hop,
        NavLinkKind.Drop => NavWaypointKind.Drop,
        _ => NavWaypointKind.Walk,
    };
}
