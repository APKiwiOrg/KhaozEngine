using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

public sealed partial class GroundNavigation
{
    /// <summary>The whole baked map, for tools and tests. Every profile has one today, and null is kept for a profile without.</summary>
    public NavSpace? WholeSpace => _graph?.Space;

    /// <summary>Fills <paramref name="feet"/> with every place where the body may stand in the square around a point and
    /// in the point's own cell, by row, column and height.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The point is not finite, or the half extent is negative or not finite.</exception>
    public GroundMapCoverage FindStands(Vector3 centre, float halfExtent, List<Vector3> feet)
    {
        ArgumentNullException.ThrowIfNull(feet);
        if (!float.IsFinite(centre.X) || !float.IsFinite(centre.Y) || !float.IsFinite(centre.Z))
            throw new ArgumentOutOfRangeException(nameof(centre), centre, "The point must be finite.");
        if (!float.IsFinite(halfExtent) || halfExtent < 0f)
            throw new ArgumentOutOfRangeException(nameof(halfExtent), halfExtent, "The half extent must be finite and not negative.");
        feet.Clear();
        return Map.FindStands(centre, halfExtent, feet);
    }
}
