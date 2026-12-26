using System.Threading;

namespace KhaozEngine.MapDoc.Foliage;

/// <summary>One cell's cardinal outcomes packed into the existing 12-bit patch slot field.</summary>
internal struct MapFoliageCardinalSlots(int slotCell)
{
    const int SlotBits = 12;
    const int OutcomeBits = 4;
    const int OutcomeMask = (1 << OutcomeBits) - 1;
    const int RefusalBase = 3;
    internal const int Clear = 1, Blocked = 2;
    int _bits = slotCell;

    internal readonly int SlotCell => _bits & ((1 << SlotBits) - 1);

    internal int Read(int index) => (Volatile.Read(ref _bits) >>> Shift(index)) & OutcomeMask;

    internal void Publish(int index, int outcome)
    {
        if (outcome <= OutcomeMask) Interlocked.Or(ref _bits, outcome << Shift(index));
    }

    static int Shift(int index) => SlotBits + OutcomeBits * index;

    internal static int Refused(MapFoliageStatus status) => RefusalBase + (int)status;

    internal static bool Accepted(int outcome, MapFoliageWork work) => outcome >= RefusalBase
        ? throw new MapFoliageRefusal((MapFoliageStatus)(outcome - RefusalBase), work, "cardinal support refused")
        : outcome == Clear;

    internal static (MapFoliageSupportCell? Cell, int Index) Find(MapFoliageSupportGrid grid, long x, long z)
    {
        if (grid.Cells.TryGetValue((x, z), out var cell)) return (cell, 0);
        // A hole or rim cell uses a fixed adjacent owner, whichever candidate first asks about it.
        if (grid.Cells.TryGetValue((x + 1, z), out cell)) return (cell, 1);
        if (grid.Cells.TryGetValue((x - 1, z), out cell)) return (cell, 2);
        if (grid.Cells.TryGetValue((x, z + 1), out cell)) return (cell, 3);
        if (grid.Cells.TryGetValue((x, z - 1), out cell)) return (cell, 4);
        return default;
    }
}

internal sealed class MapFoliageCardinalWork
{
    long _checks;
    internal bool EveryNeighbourForTests { get; init; }
    internal long Checks => Interlocked.Read(ref _checks);
    internal void Check() => Interlocked.Increment(ref _checks);
}
