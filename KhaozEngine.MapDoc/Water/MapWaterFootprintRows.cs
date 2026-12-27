using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Water;

/// <summary>Reads validated footprint cells in row order, preserving the first owner of overlapping cells.</summary>
internal sealed class MapWaterFootprintRows
{
    MapSpaceFootprint? _first;
    Dictionary<(long Z, long X), MapSpaceFootprint>? _combined;

    internal MapSpaceFootprint? FullSlot => _combined is null &&
        _first?.SlotCells.Count == MapPatchKey.SlotCells * MapPatchKey.SlotCells ? _first : null;

    internal void Add(MapSpaceFootprint footprint)
    {
        if (_first is null) { _first = footprint; return; }
        if (_combined is null)
        {
            _combined = new();
            AddCells(_first);
        }
        AddCells(footprint);
    }

    void AddCells(MapSpaceFootprint footprint)
    {
        foreach (var cell in Cells(footprint)) _combined!.TryAdd(cell.Key, cell.Value);
    }

    internal KeyValuePair<(long Z, long X), MapSpaceFootprint>[] Ordered() =>
        _combined is not null ? _combined.OrderBy(c => c.Key).ToArray() : Cells(_first!).ToArray();

    static IEnumerable<KeyValuePair<(long Z, long X), MapSpaceFootprint>> Cells(MapSpaceFootprint footprint)
    {
        long x = checked(footprint.Lattice.SlotX * MapPatchKey.SlotCells);
        long z = checked(footprint.Lattice.SlotZ * MapPatchKey.SlotCells);
        // Acquired payload digests require strictly ascending distinct indices inside the slot.
        foreach (int cell in footprint.SlotCells)
            yield return new((checked(z + cell / MapPatchKey.SlotCells), checked(x + cell % MapPatchKey.SlotCells)), footprint);
    }
}
