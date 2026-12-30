using System;
using System.Numerics;
using KhaozEngine.Navigation;

namespace KhaozEngine.Tests.Navigation;

internal sealed partial class ReferenceGridPathPlanner
{
    float LinkCost(NavLink link, double span)
    {
        NavGrid from = _space.Layers[link.FromLayer], to = _space.Layers[link.ToLayer];
        if (link.Kind == NavLinkKind.Hop) return from.CellSize * _hopCostCells;
        if (link.Kind == NavLinkKind.Drop)
        {
            Vector2 a = from.CellCenter(link.FromX, link.FromZ), b = to.CellCenter(link.ToX, link.ToZ);
            double dx = Math.Abs((double)a.X - b.X), dz = Math.Abs((double)a.Y - b.Y);
            double fall = (double)from.RestingHeightAt(link.FromX, link.FromZ)!.Value - to.RestingHeightAt(link.ToX, link.ToZ)!.Value;
            return (float)(Math.Max(dx, dz) + (Sqrt2 - 1d) * Math.Min(dx, dz) + fall);
        }
        double minimum = Math.Max(from.CellSize, span);
        if (!double.IsFinite(minimum) || minimum > float.MaxValue)
            throw new ArgumentException("Stair cost must be representable.", nameof(link));
        float cost = (float)minimum;
        return cost < minimum ? MathF.BitIncrement(cost) : cost;
    }
}
