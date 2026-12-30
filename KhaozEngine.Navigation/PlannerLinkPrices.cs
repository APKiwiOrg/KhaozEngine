using System;
using System.Numerics;

namespace KhaozEngine.Navigation;

/// <summary>The price in metres of one directed link, shared by the grid search and the native map.</summary>
internal static class PlannerLinkPrices
{
    internal const float DefaultHopCostCells = 4f;

    static readonly float Sqrt2 = MathF.Sqrt(2f);

    internal static float Cost(NavSpace space, NavLink link, double spatialSpan, float hopCostCells = DefaultHopCostCells)
    {
        NavGrid from = space.Layers[link.FromLayer], to = space.Layers[link.ToLayer];
        if (link.Kind == NavLinkKind.Hop) return from.CellSize * hopCostCells;
        if (link.Kind != NavLinkKind.Drop)
        {
            double minimum = Math.Max(from.CellSize, spatialSpan);
            if (!double.IsFinite(minimum) || minimum > float.MaxValue)
                throw new ArgumentException("Stair cost must be representable.", nameof(link));
            float rounded = (float)minimum;
            // Rounding down would discount the metric and weaken the construction-time bound.
            return rounded < minimum ? FloatUlp.Up(rounded) : rounded;
        }
        float sourceY = from.RestingHeightAt(link.FromX, link.FromZ) ??
            throw new ArgumentException("Drop endpoints require physical heights.", nameof(link));
        float targetY = to.RestingHeightAt(link.ToX, link.ToZ) ??
            throw new ArgumentException("Drop endpoints require physical heights.", nameof(link));
        double descent = (double)sourceY - targetY;
        if (descent <= 0) throw new ArgumentException("Drop links must descend.", nameof(link));
        Vector2 a = from.CellCenter(link.FromX, link.FromZ), b = to.CellCenter(link.ToX, link.ToZ);
        double dx = Math.Abs((double)a.X - b.X), dz = Math.Abs((double)a.Y - b.Y);
        double cost = Math.Max(dx, dz) + (Sqrt2 - 1d) * Math.Min(dx, dz) + descent;
        if (!double.IsFinite(cost) || cost > float.MaxValue)
            throw new ArgumentException("Drop cost must be representable.", nameof(link));
        return (float)cost;
    }
}
