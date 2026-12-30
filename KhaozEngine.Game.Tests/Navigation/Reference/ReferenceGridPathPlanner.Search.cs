using System;
using System.Collections.Generic;
using System.Numerics;

using KhaozEngine.Navigation;

namespace KhaozEngine.Tests.Navigation;

internal sealed partial class ReferenceGridPathPlanner
{
    ReferenceRoute RunAStar(
        int startLayer, Vector2 startPoint, int goalLayer, Vector2 goalPoint,
        float agentRadius, PathQueryBudget budget)
    {
        NavGrid goalGrid = _space.Layers[goalLayer];
        (int goalX, int goalZ) = goalGrid.CellOf(goalPoint.X, goalPoint.Y);
        double PointHeuristic(int layer, int x, int z)
            => _spatialBound.Point(layer, x, z, goalLayer, goalX, goalZ);
        Vector3 target = CellFeet(goalLayer, goalX, goalZ);
        double PointProgress(int layer, int x, int z)
        {
            Vector3 feet = CellFeet(layer, x, z);
            double dx = (double)feet.X - target.X;
            double dy = (double)feet.Y - target.Y;
            double dz = (double)feet.Z - target.Z;
            return dx * dx + dy * dy + dz * dz;
        }
        return RunSearch(startLayer, startPoint,
            (layer, x, z) => layer == goalLayer && x == goalX && z == goalZ,
            PointHeuristic, PointProgress, goalPoint, agentRadius, budget);
    }

    // The priority bounds the price that is left. Progress only chooses the end of a partial route.
    ReferenceRoute RunSearch(int startLayer, Vector2 startPoint,
        Func<int, int, int, bool> isGoal, Func<int, int, int, double> priority,
        Func<int, int, int, double> progress, Vector2? goalPoint, float agentRadius, PathQueryBudget budget)
    {
        NavGrid startGrid = _space.Layers[startLayer];
        (int startX, int startZ) = startGrid.CellOf(startPoint.X, startPoint.Y);
        int startId = _layerOffset[startLayer] + startZ * startGrid.Width + startX;

        // Far from the origin a cell's centre can round past the last cell of the map.
        if ((uint)startId >= (uint)_totalNodes) return new(NavPath.Unreachable, 0d, 0);

        var gScore = new double[_totalNodes];
        var cameFrom = new int[_totalNodes];
        var cameBy = new NavLinkKind?[_totalNodes];
        var closed = new bool[_totalNodes];
        for (int i = 0; i < _totalNodes; i++)
        {
            gScore[i] = double.PositiveInfinity;
            cameFrom[i] = -1;
        }

        var open = new PriorityQueue<int, (double F, int Seq)>();
        int seq = 0;

        gScore[startId] = 0d;
        double startHeuristic = priority(startLayer, startX, startZ);
        open.Enqueue(startId, (startHeuristic, seq++));

        int closestNode = startId;
        double closestHeuristic = progress(startLayer, startX, startZ);
        int expanded = 0;
        bool reachedGoal = false;

        while (open.Count > 0)
        {
            if (expanded >= budget.MaxExpandedNodes)
            {
                break;
            }

            int current = open.Dequeue();
            if (closed[current])
            {
                continue; // A stale duplicate left behind by an earlier relaxation.
            }

            closed[current] = true;
            expanded++;

            (int layer, int cx, int cz) = Decode(current);
            NavGrid grid = _space.Layers[layer];
            int width = grid.Width;
            int baseOffset = _layerOffset[layer];

            double heuristic = progress(layer, cx, cz);
            if (heuristic < closestHeuristic)
            {
                closestHeuristic = heuristic;
                closestNode = current;
            }

            if (isGoal(layer, cx, cz))
            {
                // Pin a popped success even when it ties the start's partial-progress score.
                reachedGoal = true;
                closestNode = current;
                break;
            }

            double gCurrent = gScore[current];
            for (int i = 0; i < NeighborDx.Length; i++)
            {
                int nx = cx + NeighborDx[i];
                int nz = cz + NeighborDz[i];
                if (!grid.InBounds(nx, nz) || Blocks(layer, agentRadius, nx, nz) ||
                    !CanWalk(layer, cx, cz, nx, nz))
                {
                    continue;
                }

                bool diagonal = i >= 4;
                if (diagonal &&
                    (Blocks(layer, agentRadius, nx, cz) || Blocks(layer, agentRadius, cx, nz)))
                {
                    continue; // Corner-cut prevention: both orthogonal companions must be passable.
                }

                int neighborId = baseOffset + nz * width + nx;
                if (closed[neighborId])
                {
                    continue;
                }

                double tentative = gCurrent + ReferencePlannerWalkingPrices.Cost(grid.CellSize, diagonal);
                if (tentative < gScore[neighborId])
                {
                    gScore[neighborId] = tentative;
                    cameFrom[neighborId] = current;
                    cameBy[neighborId] = null;
                    double f = tentative + priority(layer, nx, nz);
                    open.Enqueue(neighborId, (f, seq++));
                }
            }

            if (_linkEdges.TryGetValue(current, out List<(int ToId, float CostMeters, NavLinkKind Kind)>? links))
            {
                foreach ((int targetId, float costMeters, NavLinkKind kind) in links)
                {
                    if (closed[targetId] || budget.WalkOnly && kind != NavLinkKind.Stair)
                    {
                        continue;
                    }

                    (int tLayer, int tx, int tz) = Decode(targetId);
                    if (Blocks(tLayer, agentRadius, tx, tz) || !CanCross(new(layer, cx, cz, tLayer, tx, tz)))
                    {
                        continue;
                    }

                    double tentative = gCurrent + costMeters;
                    if (tentative < gScore[targetId])
                    {
                        gScore[targetId] = tentative;
                        cameFrom[targetId] = current;
                        cameBy[targetId] = kind;
                        double f = tentative + priority(tLayer, tx, tz);
                        open.Enqueue(targetId, (f, seq++));
                    }
                }
            }
        }

        // Success pins the endpoint. Otherwise retain the earliest strict progress improvement.
        if (!reachedGoal && closestNode == startId)
        {
            return new(NavPath.Unreachable, 0d, expanded);
        }

        return new(Reconstruct(cameFrom, cameBy, closestNode, reachedGoal, goalPoint, agentRadius), gScore[closestNode], expanded);
    }

    /// <summary>The waypoints of the cells from the start to <paramref name="target"/>. A plain route to a point is
    /// pulled straight between two links, and both ends of a link stay.</summary>
    NavPath Reconstruct(int[] cameFrom, NavLinkKind?[] cameBy, int target, bool reachedGoal, Vector2? goalPoint, float agentRadius)
    {
        var chain = new List<int>();
        for (int node = target; node != -1; node = cameFrom[node])
        {
            chain.Add(node);
        }
        chain.Reverse();
        if (_traversal is not null || goalPoint is null) return ReconstructTraversal(chain, cameBy, reachedGoal);

        int count = chain.Count;
        var cells = new (int Layer, int Cx, int Cz)[count];
        for (int i = 0; i < count; i++)
        {
            cells[i] = Decode(chain[i]);
        }

        var waypoints = new List<NavWaypoint>();
        bool firstRun = true;
        int runStart = 0;
        while (runStart < count)
        {
            int runEnd = runStart;
            while (runEnd + 1 < count && cameBy[chain[runEnd + 1]] is null)
            {
                runEnd++;
            }

            int layer = cells[runStart].Layer;
            NavGrid grid = _space.Layers[layer];

            // A link lands on a waypoint of its own kind, and a drop that opens the route also needs its edge.
            if (!firstRun || runEnd == runStart && count > 1 && cameBy[chain[1]] == NavLinkKind.Drop)
            {
                waypoints.Add(new NavWaypoint(grid.CellCenter(cells[runStart].Cx, cells[runStart].Cz), layer)
                {
                    Kind = Marker(cameBy[chain[runStart]]),
                });
            }

            int anchor = runStart;
            while (anchor < runEnd)
            {
                Vector2 anchorCenter = grid.CellCenter(cells[anchor].Cx, cells[anchor].Cz);
                int best = anchor + 1;
                for (int candidate = runEnd; candidate > anchor; candidate--)
                {
                    Vector2 candidateCenter = grid.CellCenter(cells[candidate].Cx, cells[candidate].Cz);
                    if (HasLineOfSight(grid, anchorCenter, candidateCenter, agentRadius))
                    {
                        best = candidate;
                        break;
                    }
                }

                waypoints.Add(new NavWaypoint(grid.CellCenter(cells[best].Cx, cells[best].Cz), layer));
                anchor = best;
            }

            firstRun = false;
            runStart = runEnd + 1;
        }

        // The route ends on the exact goal, but a body that dropped lands on the cell first and walks from there.
        if (reachedGoal)
        {
            var end = new NavWaypoint(goalPoint.Value, cells[^1].Layer);
            if (waypoints.Count == 0 || waypoints[^1].Kind == NavWaypointKind.Drop && waypoints[^1].Position != end.Position)
                waypoints.Add(end);
            else if (waypoints[^1].Kind != NavWaypointKind.Drop)
                waypoints[^1] = waypoints[^1] with { Position = end.Position };
        }

        return new NavPath(reachedGoal ? NavPathStatus.Complete : NavPathStatus.Partial, waypoints);
    }

    /// <summary>Decodes a flat node id into its layer index and grid cell (cx, cz), inverting the
    /// <c>layerOffset[layer] + z * width + x</c> addressing.</summary>
    (int Layer, int Cx, int Cz) Decode(int id)
    {
        int layer = _layerOffset.Length - 1;
        while (layer > 0 && id < _layerOffset[layer])
        {
            layer--;
        }
        int local = id - _layerOffset[layer];
        int width = _space.Layers[layer].Width;
        return (layer, local % width, local / width);
    }

}
