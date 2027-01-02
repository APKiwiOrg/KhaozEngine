using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Movement;

/// <summary>The order and the square of the places that <see cref="GroundNavigation.FindStands"/> lists.</summary>
internal static class GroundStands
{
    /// <summary>Adds the cells of one column and of a square around a point.</summary>
    internal static void Add(ReadOnlySpan<khaoz_nav_cell> cells, (int X, int Z) own, Vector3 centre, float halfExtent,
        List<Vector3> feet)
    {
        foreach (ref readonly khaoz_nav_cell cell in cells)
            if ((cell.x == own.X && cell.z == own.Z) || (Within(cell.feet.x, centre.X, halfExtent) &&
                Within(cell.feet.z, centre.Z, halfExtent)))
                feet.Add(new(cell.feet.x, cell.feet.y, cell.feet.z));
    }

    internal static bool Within(float place, float centre, float halfExtent)
        => Math.Abs((double)place - centre) <= halfExtent;

    internal static int ByPlace(in khaoz_nav_cell a, in khaoz_nav_cell b)
    {
        int row = a.z.CompareTo(b.z);
        if (row != 0) return row;
        int column = a.x.CompareTo(b.x);
        return column != 0 ? column : a.feet.y.CompareTo(b.feet.y);
    }
}
