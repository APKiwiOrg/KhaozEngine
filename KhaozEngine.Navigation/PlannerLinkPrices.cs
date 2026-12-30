using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Navigation;

/// <summary>The price in metres of each directed link of one space, for the native maps.</summary>
internal sealed class PlannerLinkPrices
{
    static readonly float Sqrt2 = MathF.Sqrt(2f);

    readonly NavSpace _space;
    readonly float _hopCostCells;
    readonly bool _sharedFrame;

    internal PlannerLinkPrices(NavSpace space, float hopCostCells = 4f)
    {
        _space = space;
        _hopCostCells = hopCostCells;
        _sharedFrame = SharedFrame(space.Layers);
    }

    internal float Cost(NavLink link)
    {
        NavGrid from = _space.Layers[link.FromLayer], to = _space.Layers[link.ToLayer];
        if (link.Kind == NavLinkKind.Hop) return from.CellSize * _hopCostCells;
        if (link.Kind != NavLinkKind.Drop)
        {
            double minimum = Math.Max(from.CellSize, Span(link));
            if (!double.IsFinite(minimum) || minimum > float.MaxValue)
                throw new ArgumentException("Stair cost must be representable.", nameof(link));
            float rounded = (float)minimum;
            // Rounding down would discount the distance and weaken the native search's price bound.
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

    // In one frame the span is the price of its walking steps, else the distance of the cell centres.
    double Span(NavLink link)
    {
        NavGrid from = _space.Layers[link.FromLayer];
        if (_sharedFrame)
        {
            int dx = Math.Abs(link.FromX - link.ToX), dz = Math.Abs(link.FromZ - link.ToZ);
            int diagonals = Math.Min(dx, dz);
            double span = Math.Abs(dx - dz) * (double)from.CellSize;
            if (diagonals != 0) span += diagonals * (double)(from.CellSize * Sqrt2);
            return span;
        }
        Vector2 a = from.CellCenter(link.FromX, link.FromZ);
        Vector2 b = _space.Layers[link.ToLayer].CellCenter(link.ToX, link.ToZ);
        double x = (double)a.X - b.X, z = (double)a.Y - b.Y;
        return Math.Sqrt(x * x + z * z);
    }

    static bool SharedFrame(IReadOnlyList<NavGrid> layers)
    {
        NavGrid first = layers[0];
        bool shared = true;
        foreach (NavGrid grid in layers)
            shared &= grid.OriginX == first.OriginX && grid.OriginZ == first.OriginZ &&
                grid.CellSize == first.CellSize && grid.YawRadians == first.YawRadians;
        return shared;
    }
}
