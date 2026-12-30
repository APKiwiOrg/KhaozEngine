using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Tests.Movement;

/// <summary>A segment guard over a predicate of quarter metre cells, sampled along the line.</summary>
internal sealed class SampledGuard(Func<int, int, bool> standable, float originX, float originZ)
{
    private const float CellSize = 0.25f;

    public bool Allows(Vector3 from, Vector3 to)
    {
        foreach ((double px, double pz) in PointsAlong(new(from.X, from.Z), new(to.X, to.Z)))
        {
            int x = (int)Math.Floor((px - originX) / CellSize);
            int z = (int)Math.Floor((pz - originZ) / CellSize);
            if (x < 0 || z < 0 || x >= 32 || z >= 32 || !standable(x, z)) return false;
        }
        return true;
    }

    internal static IEnumerable<(double X, double Z)> PointsAlong(Vector2 a, Vector2 b)
    {
        double dx = (double)b.X - a.X, dz = (double)b.Y - a.Y;
        int steps = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(dx * dx + dz * dz) / 0.001));
        for (int i = 0; i <= steps; i++)
        {
            double t = (double)i / steps;
            yield return (a.X + t * dx, a.Y + t * dz);
        }
    }
}
