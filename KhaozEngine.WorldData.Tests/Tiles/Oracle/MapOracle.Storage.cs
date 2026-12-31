using System;
using System.Collections.Generic;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen map storage, without the recorded cases.</summary>
internal static partial class MapOracle
{
    private const int Size = 64, TileCount = Size * Size;

    private const ushort Blocked = 1;

    internal readonly record struct RegionCoord(int Rx, int Rz);

    internal static bool HasRegion(Dictionary<RegionCoord, ushort[][]> regions, RegionCoord c) => regions.ContainsKey(c);

    internal static void RemoveRegion(Dictionary<RegionCoord, ushort[][]> regions, RegionCoord c) => regions.Remove(c);

    internal static void EnsureRegion(Dictionary<RegionCoord, ushort[][]> regions, int planeCount, RegionCoord c)
    {
        if (regions.ContainsKey(c)) return;
        var planes = new ushort[planeCount][];
        for (int p = 0; p < planeCount; p++) planes[p] = new ushort[TileCount];
        regions.Add(c, planes);
    }

    internal static ushort[][] Storage(Dictionary<RegionCoord, ushort[][]> regions, RegionCoord c) =>
        regions.TryGetValue(c, out ushort[][]? planes) ? planes : throw new InvalidOperationException();

    internal static ushort Get(Dictionary<RegionCoord, ushort[][]> regions, int planeCount, int x, int z, int plane)
    {
        if ((uint)plane >= (uint)planeCount) return Blocked;
        if (!regions.TryGetValue(Of(x, z), out ushort[][]? planes)) return Blocked;
        return planes[plane][Index(x, z)];
    }

    internal static void Or(Dictionary<RegionCoord, ushort[][]> regions, int x, int z, int plane, ushort flags)
    {
        if (!regions.TryGetValue(Of(x, z), out ushort[][]? planes)) return;
        planes[plane][Index(x, z)] |= flags;
    }

    internal static void Clear(Dictionary<RegionCoord, ushort[][]> regions, int x, int z, int plane)
    {
        if (!regions.TryGetValue(Of(x, z), out ushort[][]? planes)) return;
        planes[plane][Index(x, z)] = 0;
    }

    internal static RegionCoord Of(int x, int z) => new(CoordinatesOracle.FloorDiv(x, Size), CoordinatesOracle.FloorDiv(z, Size));

    private static int Index(int x, int z) => CoordinatesOracle.FloorMod(z, Size) * Size + CoordinatesOracle.FloorMod(x, Size);
}
