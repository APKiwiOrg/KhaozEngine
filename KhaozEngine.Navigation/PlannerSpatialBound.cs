using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Navigation;

/// <summary>A construction-time cost per metre lower bound in one metric shared by every layer.</summary>
internal sealed class PlannerSpatialBound
{
    readonly IReadOnlyList<NavGrid> _layers;
    readonly bool _sharedFrame;

    internal double Scale { get; }

    internal PlannerSpatialBound(NavSpace space, NavTraversalGraph? traversal, Func<NavLink, double, float> linkCost)
    {
        _layers = space.Layers;
        _sharedFrame = SharedFrame(_layers);
        NavGrid first = _layers[0];

        double scale = 1d;
        // In a shared frame the walking span is exactly its existing orthogonal/diagonal cost.
        // Otherwise use actual world centres, including float rounding in translated/yawed grids.
        if (_sharedFrame && (!float.IsFinite(PlannerWalkingPrices.Cost(first.CellSize, false)) ||
            !float.IsFinite(PlannerWalkingPrices.Cost(first.CellSize, true)))) scale = 0d;
        if (!_sharedFrame)
            for (int layer = 0; layer < _layers.Count; layer++)
                scale = Math.Min(scale, WalkingScale(layer, traversal));
        foreach (NavLink link in traversal?.Links ?? space.Links)
        {
            double span = Distance(link.FromLayer, link.FromX, link.FromZ, link.ToLayer, link.ToX, link.ToZ);
            float cost = linkCost(link, span);
            scale = Constrain(scale, cost, span);
        }
        Scale = scale;
    }

    internal double Point(int layer, int x, int z, int goalLayer, int gx, int gz)
        => Scale == 0d ? 0d : Scale * Distance(layer, x, z, goalLayer, gx, gz);

    internal double Distance(int layer, int x, int z, int goalLayer, int gx, int gz)
    {
        if (_sharedFrame)
        {
            return SharedSpan(_layers[layer].CellSize, x, z, gx, gz);
        }
        return WorldDistance(_layers[layer].CellCenter(x, z), _layers[goalLayer].CellCenter(gx, gz));
    }

    /// <summary>Whether every layer places its cells on one grid.</summary>
    internal static bool SharedFrame(IReadOnlyList<NavGrid> layers)
    {
        NavGrid first = layers[0];
        bool shared = true;
        foreach (NavGrid grid in layers)
            shared &= grid.OriginX == first.OriginX && grid.OriginZ == first.OriginZ &&
                grid.CellSize == first.CellSize && grid.YawRadians == first.YawRadians;
        return shared;
    }

    /// <summary>The metric between two cells of one frame, without building a whole bound.</summary>
    internal static double Span(IReadOnlyList<NavGrid> layers, bool sharedFrame, NavLink link)
        => sharedFrame
            ? SharedSpan(layers[link.FromLayer].CellSize, link.FromX, link.FromZ, link.ToX, link.ToZ)
            : WorldDistance(layers[link.FromLayer].CellCenter(link.FromX, link.FromZ),
                layers[link.ToLayer].CellCenter(link.ToX, link.ToZ));

    // Sum the actual edge prices in double, just as the search does.
    static double SharedSpan(float cell, int x, int z, int gx, int gz)
    {
        int dx = Math.Abs(x - gx), dz = Math.Abs(z - gz);
        int diagonals = Math.Min(dx, dz);
        double span = Math.Abs(dx - dz) * (double)PlannerWalkingPrices.Cost(cell, false);
        if (diagonals != 0) span += diagonals * (double)PlannerWalkingPrices.Cost(cell, true);
        return span;
    }

    internal double Region(int layer, int x, int z, PlannerRegionBounds members, Vector2 anchor, float extent)
    {
        if (Scale == 0d) return 0d;
        double span;
        if (_sharedFrame)
        {
            // Membership uses rounded world feet. Its actual cell indices still share the cost metric.
            (int gx, int gz) = members.Closest(x, z);
            span = Distance(layer, x, z, layer, gx, gz);
        }
        else
        {
            Vector2 centre = _layers[layer].CellCenter(x, z);
            double dx = Math.Max(Math.Abs((double)centre.X - anchor.X) - extent, 0d);
            double dz = Math.Max(Math.Abs((double)centre.Y - anchor.Y) - extent, 0d);
            span = Math.Sqrt(dx * dx + dz * dz);
        }
        return Scale * span;
    }

    double WalkingScale(int layer, NavTraversalGraph? traversal)
    {
        NavGrid grid = _layers[layer];
        double scale = 1d;
        for (int z = 0; z < grid.Height; z++)
            for (int x = 0; x < grid.Width; x++)
            {
                if (!grid.IsPassable(x, z, 0f)) continue;
                for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dz == 0) continue;
                        int nx = x + dx, nz = z + dz;
                        if (!grid.IsPassable(nx, nz, 0f) ||
                            traversal is not null && !traversal.CanWalkNeighbor(layer, x, z, nx, nz)) continue;
                        bool diagonal = dx != 0 && dz != 0;
                        if (diagonal && (!grid.IsPassable(nx, z, 0f) || !grid.IsPassable(x, nz, 0f))) continue;
                        scale = Constrain(scale, PlannerWalkingPrices.Cost(grid.CellSize, diagonal),
                            WorldDistance(grid.CellCenter(x, z), grid.CellCenter(nx, nz)));
                    }
            }
        return scale;
    }

    static double Constrain(double scale, float cost, double span)
    {
        if (!float.IsFinite(cost) || !double.IsFinite(span)) return 0d;
        if (span == 0d) return scale; // A purely vertical link imposes no spatial constraint.
        if (cost <= 0f) return 0d;
        if (cost >= span) return scale;
        // An undercutting division may round upward. Keep its ratio conservatively below it.
        return Math.Min(scale, Math.BitDecrement(cost / span));
    }

    static double WorldDistance(Vector2 from, Vector2 to)
    {
        double dx = (double)from.X - to.X, dz = (double)from.Y - to.Y;
        return Math.Sqrt(dx * dx + dz * dz);
    }
}
