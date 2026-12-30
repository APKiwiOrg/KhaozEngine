using System;
using System.Collections.Generic;
using System.Numerics;

using KhaozEngine.Navigation;

namespace KhaozEngine.Tests.Navigation;

internal sealed partial class ReferenceGridPathPlanner
{
    public NavPath FindPath(Vector3 start, NavGoalRegion goal, float agentRadius, PathQueryBudget budget)
        => Ask(start, goal, agentRadius, budget).Path;

    /// <summary>The route to the nearest cell of a region with the facts of its search. It keeps every cell.</summary>
    internal ReferenceRoute Ask(Vector3 start, NavGoalRegion goal, float agentRadius, PathQueryBudget budget)
    {
        ArgumentNullException.ThrowIfNull(goal);
        ValidateTraversalRadius(agentRadius);
        foreach (NavGrid grid in _space.Layers)
            if (!grid.HasSurfaceHeights)
                throw new ArgumentException("Region queries require surface heights on every grid.", nameof(goal));

        int startLayer = _space.LayerAt(start);
        NavGrid startGrid = _space.Layers[startLayer];
        Vector2? startPoint = SnapToPassable(startLayer, startGrid, new Vector2(start.X, start.Z),
            agentRadius, budget.SnapRadius, out _);
        if (startPoint is null) return new(NavPath.Unreachable, 0d, 0);

        var isMember = new bool[_totalNodes];
        var members = new List<Vector3>();
        var memberBounds = ReferencePlannerRegionBounds.Empty;
        for (int layer = 0; layer < _space.Layers.Count; layer++)
        {
            NavGrid grid = _space.Layers[layer];
            for (int z = 0; z < grid.Height; z++)
                for (int x = 0; x < grid.Width; x++)
                {
                    if (Blocks(layer, agentRadius, x, z)) continue;
                    Vector3 feet = CellFeet(layer, x, z);
                    if (Math.Abs((double)feet.X - goal.Anchor.X) > goal.HorizontalExtent ||
                        Math.Abs((double)feet.Z - goal.Anchor.Z) > goal.HorizontalExtent) continue;
                    if (!goal.Contains(feet)) continue;
                    isMember[_layerOffset[layer] + z * grid.Width + x] = true;
                    members.Add(feet);
                    memberBounds = memberBounds.Include(x, z);
                }
        }
        if (members.Count == 0) return new(NavPath.Unreachable, 0d, 0);

        var anchorXz = new Vector2(goal.Anchor.X, goal.Anchor.Z);
        double Priority(int layer, int x, int z)
        {
            return _spatialBound.Region(layer, x, z, memberBounds, anchorXz, goal.HorizontalExtent);
        }
        double Progress(int layer, int x, int z)
        {
            Vector3 feet = CellFeet(layer, x, z);
            double closest = double.PositiveInfinity;
            foreach (Vector3 member in members)
            {
                double dx = (double)feet.X - member.X;
                double dy = (double)feet.Y - member.Y;
                double dz = (double)feet.Z - member.Z;
                closest = Math.Min(closest, dx * dx + dy * dy + dz * dz);
            }
            return closest;
        }

        return RunSearch(startLayer, startPoint.Value,
            (layer, x, z) => isMember[_layerOffset[layer] + z * _space.Layers[layer].Width + x],
            Priority, Progress, null, agentRadius, budget);
    }

    Vector3 CellFeet(int layer, int x, int z)
    {
        NavGrid grid = _space.Layers[layer];
        Vector2 centre = grid.CellCenter(x, z);
        return new Vector3(centre.X, grid.RestingHeightAt(x, z) ?? 0f, centre.Y);
    }

}
