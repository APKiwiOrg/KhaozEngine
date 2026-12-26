using System;
using System.Collections.Generic;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Storage;

/// <summary>Skips the footprint cells that cannot touch an exact window. The caller still tests every cell that is left.</summary>
internal static class MapFootprintCellRange
{
    /// <summary>The near cells of a footprint in an effective world, or every cell of a posed lattice.</summary>
    internal static IReadOnlyList<int> Near(MapEffectiveContext context, MapSpaceFootprint footprint, MapExactRect window,
        MapAcquisitionWork? work)
    {
        if (work is { EveryFootprintCellForTests: true }) return footprint.SlotCells;
        return context.Transform(MapPrefabChildKind.Surface, footprint.Lattice.SurfaceId) is null
            ? Near(context.Surface(footprint.Lattice.SurfaceId).Frame, footprint, window, work) : footprint.SlotCells;
    }

    /// <summary>The near cells in the footprint's own order, or every cell unless its whole slot is representable.</summary>
    internal static IReadOnlyList<int> Near(MapLatticeFrame frame, MapSpaceFootprint footprint, MapExactRect window,
        MapAcquisitionWork? work)
    {
        if (work is { EveryFootprintCellForTests: true }) return footprint.SlotCells;
        MapExactValue unit = frame.CellUnitMetres.Exact();
        var (_, slotX, slotZ) = footprint.Lattice;
        if (!Representable(slotX, unit) || !Representable(slotZ, unit))
            return footprint.SlotCells;
        var (firstX, lastX) = Touching(window.MinX, window.MaxX, unit);
        var (firstZ, lastZ) = Touching(window.MinZ, window.MaxZ, unit);
        if (frame.RowDirection == MapRowDirection.NegativeZ) (firstZ, lastZ) = (-lastZ - 1, -firstZ - 1);
        var (minX, maxX) = InSlot(firstX, lastX, slotX);
        var (minZ, maxZ) = InSlot(firstZ, lastZ, slotZ);
        if (minX > maxX || minZ > maxZ) return Array.Empty<int>();
        // The digest check of an acquired patch admits only ascending cells inside the slot, so none is out of range here.
        var near = new List<int>();
        foreach (int cell in footprint.SlotCells)
        {
            int x = cell % MapPatchKey.SlotCells, z = cell / MapPatchKey.SlotCells;
            if (x >= minX && x <= maxX && z >= minZ && z <= maxZ) near.Add(cell);
        }
        return near;
    }

    // Reducing a corner's fraction only shortens it, so the largest index times the numerator bounds every corner of the slot.
    static bool Representable(long slot, MapExactValue unit) =>
        (Int128.Abs(slot) + 1) * MapPatchKey.SlotCells * unit.Numerator <= long.MaxValue;

    // Cell i spans i to i + 1 units. Solves min <= (i + 1) * unit and max >= i * unit, so a shared edge still touches.
    static (Int128 First, Int128 Last) Touching(MapExactValue min, MapExactValue max, MapExactValue unit) =>
        (-Floor(-(Int128)min.Numerator * unit.Denominator, (Int128)min.Denominator * unit.Numerator) - 1,
            Floor((Int128)max.Numerator * unit.Denominator, (Int128)max.Denominator * unit.Numerator));

    static Int128 Floor(Int128 numerator, Int128 denominator) => numerator / denominator - (numerator % denominator < 0 ? 1 : 0);

    static (int Min, int Max) InSlot(Int128 first, Int128 last, long slot)
    {
        Int128 origin = (Int128)slot * MapPatchKey.SlotCells;
        return ((int)Int128.Clamp(first - origin, 0, MapPatchKey.SlotCells), (int)Int128.Clamp(last - origin, -1, MapPatchKey.SlotCells - 1));
    }
}
