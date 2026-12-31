using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Collision;
using KhaozEngine.Navigation;

namespace KhaozEngine.Tests.Navigation;

/// <summary>A route of the reference search with the facts that its plain arrays give: the price of its cells, how
/// many cells were opened, and whether the straight way was free.</summary>
internal readonly record struct ReferenceRoute(NavPath Path, double Price, int Expanded, bool InSight = false);

/// <summary>A second grid search, written plainly and apart from the engine's, that judges its answers. It allocates
/// whole-map arrays for each question and knows neither slices nor the refusal before a search. The grids, the space
/// and the graph are input for both, and no other code of the engine's planner may be called here.</summary>
internal sealed partial class ReferenceGridPathPlanner : IRegionPathPlanner
{
    /// <summary>Diagonal step-cost multiplier over the orthogonal step (in cell units).</summary>
    static readonly float Sqrt2 = MathF.Sqrt(2f);

    /// <summary>Neighbor X offsets, fixed order: the four orthogonals first, then the four diagonals.
    /// Iterating this in order (paired with <see cref="NeighborDz"/>) keeps expansion deterministic.</summary>
    static readonly int[] NeighborDx = { 1, -1, 0, 0, 1, 1, -1, -1 };

    /// <summary>Neighbor Z offsets, paired index-for-index with <see cref="NeighborDx"/>. Indices 0-3
    /// are orthogonal steps, indices 4-7 are diagonal steps.</summary>
    static readonly int[] NeighborDz = { 0, 0, 1, -1, 1, -1, 1, -1 };

    readonly NavSpace _space;
    readonly ReferencePlannerSpatialBound _spatialBound;

    /// <summary>Running sum of each earlier layer's cell count, so node id
    /// <c>layerOffset[layer] + z * layer.Width + x</c> is unique across the whole space.</summary>
    readonly int[] _layerOffset;

    /// <summary>Total node count across every layer, the length of the search's per-node arrays.</summary>
    readonly int _totalNodes;

    /// <summary>The links that leave a node, in the order of the map.</summary>
    readonly Dictionary<int, List<(int ToId, float CostMeters, NavLinkKind Kind)>> _linkEdges;

    /// <summary>Cost of crossing a <see cref="NavLinkKind.Hop"/> link, in multiples of the source layer's
    /// <see cref="NavGrid.CellSize"/>. Set from the constructor knob.</summary>
    readonly float _hopCostCells;

    /// <summary>Builds a planner that searches <paramref name="space"/>. <paramref name="hopCostCells"/> is
    /// the cost of crossing a <see cref="NavLinkKind.Hop"/> link, in multiples of the source layer's
    /// <see cref="NavGrid.CellSize"/> (default 4). It must be positive. A <see cref="NavLinkKind.Stair"/>
    /// link costs at least its spatial metric span and one source cell. The cached ratio bounds links on every layer.</summary>
    public ReferenceGridPathPlanner(NavSpace space, float hopCostCells = 4f)
        : this(space, hopCostCells, null)
    {
    }

    ReferenceGridPathPlanner(NavSpace space, float hopCostCells, NavTraversalGraph? traversal)
    {
        _space = space ?? throw new ArgumentNullException(nameof(space));
        _traversal = traversal;
        if (hopCostCells <= 0f)
            throw new ArgumentOutOfRangeException(nameof(hopCostCells), hopCostCells, "Hop cost cells must be positive.");
        _hopCostCells = hopCostCells;

        IReadOnlyList<NavGrid> layers = _space.Layers;
        _layerOffset = new int[layers.Count];
        int total = 0;
        for (int i = 0; i < layers.Count; i++)
        {
            _layerOffset[i] = total;
            total += layers[i].Width * layers[i].Height;
        }
        _totalNodes = total;

        _spatialBound = new ReferencePlannerSpatialBound(_space, _traversal, LinkCost);
        _linkEdges = new Dictionary<int, List<(int ToId, float CostMeters, NavLinkKind Kind)>>();
        foreach (NavLink link in traversal?.Links ?? _space.Links)
        {
            int fromId = _layerOffset[link.FromLayer] + link.FromZ * layers[link.FromLayer].Width + link.FromX;
            int toId = _layerOffset[link.ToLayer] + link.ToZ * layers[link.ToLayer].Width + link.ToX;

            float costMeters = LinkCost(link, _spatialBound.Distance(
                link.FromLayer, link.FromX, link.FromZ, link.ToLayer, link.ToX, link.ToZ));

            if (!_linkEdges.TryGetValue(fromId, out List<(int ToId, float CostMeters, NavLinkKind Kind)>? targets))
            {
                targets = [];
                _linkEdges[fromId] = targets;
            }
            targets.Add((toId, costMeters, link.Kind));
        }
    }

    public NavPath FindPath(Vector3 start, Vector3 goal, float agentRadius, PathQueryBudget budget)
        => Ask(start, goal, agentRadius, budget).Path;

    /// <summary>The route to a point with the facts of its search.</summary>
    internal ReferenceRoute Ask(Vector3 start, Vector3 goal, float agentRadius, PathQueryBudget budget)
    {
        ValidateTraversalRadius(agentRadius);
        int startLayer = _space.LayerAt(start);
        int goalLayer = _space.LayerAt(goal);
        var goalXz = new Vector2(goal.X, goal.Z);
        Vector2? startPoint = SnapToPassable(startLayer, _space.Layers[startLayer], new Vector2(start.X, start.Z),
            agentRadius, budget.SnapRadius, out _);
        Vector2? goalSnap = SnapToPassable(goalLayer, _space.Layers[goalLayer], goalXz, agentRadius, budget.SnapRadius,
            out bool goalSnappedOwnCell);
        if (startPoint is not { } from || goalSnap is null) return new(NavPath.Unreachable, 0d, 0);

        // The goal keeps its exact place only when its own cell won the snap.
        Vector2 goalPoint = goalSnappedOwnCell && _traversal is null ? goalXz : goalSnap.Value;
        if (_traversal is null && _spatialBound.Scale == 1d && startLayer == goalLayer &&
            HasLineOfSight(_space.Layers[startLayer], from, goalPoint, agentRadius))
        {
            double dx = (double)from.X - goalPoint.X, dz = (double)from.Y - goalPoint.Y;
            return new(new NavPath(NavPathStatus.Complete, new[] { new NavWaypoint(goalPoint, goalLayer) }),
                Math.Sqrt(dx * dx + dz * dz), 0, InSight: true);
        }

        return RunAStar(startLayer, from, goalLayer, goalPoint, agentRadius, budget);
    }

    /// <summary>The factor below which no step or link is cheaper than its length.</summary>
    internal double PriceBound => _spatialBound.Scale;

    /// <summary>Whether a search from either point starts in one cell.</summary>
    internal bool SharesStart(Vector3 first, Vector3 second, float agentRadius, float snapRadius)
        => StartCell(first, agentRadius, snapRadius) is { } cell && StartCell(second, agentRadius, snapRadius) == cell;

    (int Layer, int X, int Z)? StartCell(Vector3 feet, float agentRadius, float snapRadius)
    {
        int layer = _space.LayerAt(feet);
        NavGrid grid = _space.Layers[layer];
        if (SnapToPassable(layer, grid, new Vector2(feet.X, feet.Z), agentRadius, snapRadius, out _) is not { } centre) return null;
        (int x, int z) = grid.CellOf(centre.X, centre.Y);
        return (layer, x, z);
    }

    /// <summary>
    /// Finds the passable cell nearest <paramref name="worldXz"/> in <paramref name="grid"/> for an
    /// agent of <paramref name="agentRadius"/>. Searches Chebyshev rings centered on the cell
    /// containing <paramref name="worldXz"/>, from ring 0 up to
    /// <c>ceil(snapRadius / grid.CellSize)</c>. The first ring with any passable cell wins, and within
    /// that ring the cell minimizing squared distance from <paramref name="worldXz"/> to its center
    /// wins (ties keep whichever is found first, scanning z low to high then x low to high within the
    /// ring). Returns the winning cell's world-space center, or null when no passable cell was found
    /// in range. <paramref name="snappedToOwnCell"/> reports whether the winning cell is the one
    /// <paramref name="worldXz"/> itself falls in.
    /// </summary>
    Vector2? SnapToPassable(int layer, NavGrid grid, Vector2 worldXz, float agentRadius, float snapRadius, out bool snappedToOwnCell)
    {
        (int queryX, int queryZ) = grid.CellOf(worldXz.X, worldXz.Y);
        if (_traversal is not null) return SnapTraversal(layer, queryX, queryZ, out snappedToOwnCell);
        int maxRing = (int)MathF.Ceiling(snapRadius / grid.CellSize);

        for (int ring = 0; ring <= maxRing; ring++)
        {
            bool found = false;
            int bestX = 0, bestZ = 0;
            Vector2 bestCenter = default;
            float bestDistanceSq = float.PositiveInfinity;

            for (int z = queryZ - ring; z <= queryZ + ring; z++)
            {
                for (int x = queryX - ring; x <= queryX + ring; x++)
                {
                    if (Math.Max(Math.Abs(x - queryX), Math.Abs(z - queryZ)) != ring)
                    {
                        continue;
                    }

                    if (!grid.InBounds(x, z) || Blocks(layer, agentRadius, x, z))
                    {
                        continue;
                    }

                    Vector2 center = grid.CellCenter(x, z);
                    float distanceSq = Vector2.DistanceSquared(center, worldXz);
                    if (distanceSq < bestDistanceSq)
                    {
                        bestDistanceSq = distanceSq;
                        bestCenter = center;
                        bestX = x;
                        bestZ = z;
                        found = true;
                    }
                }
            }

            if (found)
            {
                snappedToOwnCell = bestX == queryX && bestZ == queryZ;
                return bestCenter;
            }
        }

        snappedToOwnCell = false;
        return null;
    }

    /// <summary>
    /// True when a straight line from <paramref name="fromWorldXz"/> to <paramref name="toWorldXz"/>
    /// crosses no cell that <see cref="Blocks(NavGrid, float, int, int)"/> for <paramref name="agentRadius"/>, via
    /// <see cref="GridRay.IsClear"/>.
    /// </summary>
    /// <remarks>
    /// GridRay walks axis-aligned local cells. Both endpoints are inverse-transformed through the
    /// grid's translation and yaw before tracing, so path smoothing tests the same cells as A*.
    /// </remarks>
    static bool HasLineOfSight(NavGrid grid, Vector2 fromWorldXz, Vector2 toWorldXz, float agentRadius)
    {
        Vector2 localFrom = grid.WorldToLocal(fromWorldXz);
        Vector2 localTo = grid.WorldToLocal(toWorldXz);

        return GridRay.IsClear(
            localFrom, localTo, grid.CellSize,
            (x, z) => Blocks(grid, agentRadius, x, z),
            includeEndpointCells: false);
    }

    /// <summary>True when an agent of <paramref name="agentRadius"/> does not fit at
    /// (<paramref name="cx"/>, <paramref name="cz"/>) in <paramref name="grid"/>. The shared blocked
    /// predicate for snapping, the line-of-sight fast path, A* neighbor and link expansion, and the
    /// string pull.</summary>
    static bool Blocks(NavGrid grid, float agentRadius, int cx, int cz) => !grid.IsPassable(cx, cz, agentRadius);
}
