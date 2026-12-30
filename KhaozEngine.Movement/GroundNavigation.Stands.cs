using System;
using System.Buffers;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

public sealed partial class GroundNavigation
{
    /// <summary>The whole baked map, for tools and tests. Every profile has one today, and null is kept for a profile without.</summary>
    public NavSpace? WholeSpace => Space;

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
        NavGrid grid = Space.Layers[0];
        // The centre of the point's own cell always lies within one cell of the point.
        khaoz_nav_cell[] rented = NativeView.RentCells(centre, MathF.Max(halfExtent, grid.CellSize), out int count);
        try
        {
            Span<khaoz_nav_cell> cells = rented.AsSpan(0, count);
            if (Space.Layers.Count > 1) cells.Sort(static (a, b) => ByPlace(a, b));
            (int ownX, int ownZ) = grid.CellOf(centre.X, centre.Z);
            foreach (ref readonly khaoz_nav_cell cell in cells)
                if ((cell.x == ownX && cell.z == ownZ) || InSquare(cell.feet, centre, halfExtent))
                    feet.Add(new(cell.feet.x, cell.feet.y, cell.feet.z));
        }
        finally
        {
            ArrayPool<khaoz_nav_cell>.Shared.Return(rented);
        }
        return GroundMapCoverage.Whole;
    }

    private static int ByPlace(in khaoz_nav_cell a, in khaoz_nav_cell b)
    {
        int row = a.z.CompareTo(b.z);
        if (row != 0) return row;
        int column = a.x.CompareTo(b.x);
        return column != 0 ? column : a.feet.y.CompareTo(b.feet.y);
    }

    private static bool InSquare(in khaoz_nav_vector feet, Vector3 centre, float halfExtent)
        => Math.Abs((double)feet.x - centre.X) <= halfExtent && Math.Abs((double)feet.z - centre.Z) <= halfExtent;
}
