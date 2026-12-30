using System;
using System.Buffers;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Movement;

public sealed partial class GroundNavigation
{
    /// <summary>The whole baked map, for tools and tests, or null when this profile holds only loaded parts of one.</summary>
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
        khaoz_nav_cell[] rented = ListCells(centre, MathF.Max(halfExtent, grid.CellSize), out int count);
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

    private unsafe khaoz_nav_cell[] ListCells(Vector3 centre, float halfExtent, out int count)
    {
        NavNativeHandle view = NativeView;
        var anchor = new khaoz_nav_vector { x = centre.X, y = centre.Y, z = centre.Z };
        khaoz_nav_cell[] cells = ArrayPool<khaoz_nav_cell>.Shared.Rent(64);
        while (true)
        {
            uint needed = 0;
            int status;
            fixed (khaoz_nav_cell* first = cells)
                status = khaoz_nav_list_cells(view.Token, anchor, halfExtent, first, (uint)cells.Length, &needed);
            GC.KeepAlive(view);
            if (status == (int)khaoz_status_code.KHAOZ_OK)
            {
                count = (int)needed;
                return cells;
            }
            ArrayPool<khaoz_nav_cell>.Shared.Return(cells);
            if (status != (int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY)
                NavNativeStatus.ThrowIfFailed(status, "stand");
            cells = ArrayPool<khaoz_nav_cell>.Shared.Rent(checked((int)needed));
        }
    }
}
