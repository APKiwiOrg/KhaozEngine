using System;
using System.Collections.Generic;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen TileCollisionMap reads and key order over a payload of ordered patches.</summary>
internal static class MapOracle
{
    internal const uint FlagsAt = 1, KeyOrder = 2;
    private const int Size = 64, TileCount = Size * Size;
    private const ushort Blocked = 1;

    internal readonly record struct RegionCoord(int Rx, int Rz);

    internal static TileCommand[] Cases() =>
    [
        Case(16001, FlagsAt, 1,
            [Tile(0, 0, 0), Tile(int.MinValue, int.MaxValue, 0), Tile(int.MaxValue, int.MinValue, 0)],
            Patch([], [], [])),
        Case(16002, FlagsAt, 1,
            [Tile(-64, 0, 0), Tile(-1, 63, 0), Tile(-65, 0, 0), Tile(0, 63, 0), Tile(-64, -1, 0), Tile(-1, 64, 0)],
            Patch([], [Region(-1, 0, Flags(0, 63, 63, 0x0001))], [Key(-1, 0)])),
        Case(16003, FlagsAt, 2,
            [
                Tile(0, 0, 0), Tile(0, 0, 1), Tile(0, 0, -1), Tile(0, 0, 2),
                Tile(0, 0, int.MinValue), Tile(0, 0, int.MaxValue), Tile(64, 0, 2),
            ],
            Patch([], [Region(0, 0, Flags(0, 0, 0, 0x0002), Flags(1, 0, 0, 0x0004))], [Key(0, 0)])),
        Case(16004, FlagsAt, 2,
            [
                Tile(-64, -64, 1), Tile(-1, -64, 1), Tile(-64, -1, 1), Tile(-1, -1, 1),
                Tile(-64, -64, 0), Tile(int.MaxValue, int.MinValue, 0),
            ],
            Patch([],
                [
                    Region(-1, -1, Flags(1, 0, 0, 0x8000), Flags(1, 0, 63, 0x5555), Flags(1, 63, 0, 0xaaaa),
                        Flags(1, 63, 63, 0xffff), Flags(0, 0, 0, 0x0200)),
                    Region(33554431, -33554432, Flags(0, 0, 63, 0xfffe)),
                ],
                [Key(-1, -1), Key(33554431, -33554432)]),
            Patch([], [Region(-1, -1, Flags(1, 0, 0, 0x7fff))], [Key(-1, -1), Key(33554431, -33554432)])),
        Case(16005, FlagsAt, 1, [Tile(5, 6, 0), Tile(6, 5, 0)],
            Patch([], [Region(0, 0)], [Key(0, 0)])),
        Case(16006, FlagsAt, 1, [Tile(5, 6, 0), Tile(6, 5, 0)],
            Patch([], [Region(0, 0)], [Key(0, 0)]),
            Patch([], [Region(0, 0, Flags(0, 6, 5, 0x0004))], [Key(0, 0)])),
        Case(16007, KeyOrder, 1, [Tile(128, 0, 0), Tile(-256, 64, 0), Tile(320, 320, 0)],
            Inserted()),
        Case(16008, KeyOrder, 1, [Tile(128, 0, 0), Tile(-256, 64, 0), Tile(320, 320, 0)],
            Inserted(),
            Patch([Key(2, 0), Key(-1, 3)],
                [Region(5, 5, Flags(0, 0, 0, 0x0008)), Region(-4, 1, Flags(0, 0, 0, 0x0010)), Region(1, 1)],
                [Key(-4, 1), Key(5, 5), Key(0, -2), Key(1, 1)])),
    ];

    private static uint[] Inserted() =>
        Patch([], [Region(2, 0, Flags(0, 0, 0, 0x0002)), Region(-1, 3), Region(0, -2)], [Key(2, 0), Key(-1, 3), Key(0, -2)]);

    internal static TileRow[] Evaluate(in TileCommand input)
    {
        int at = 0;
        uint operation = Next(input, ref at);
        if (operation != FlagsAt && operation != KeyOrder) throw new InvalidOperationException();
        int planeCount = (int)Next(input, ref at);
        int tileCount = (int)Next(input, ref at);
        int tiles = at;
        at += tileCount * 3 * sizeof(uint);

        var regions = new Dictionary<RegionCoord, ushort[][]>();
        var rows = new List<TileRow>();
        while (at < input.Payload.Length)
        {
            Apply(input, ref at, regions, planeCount);
            for (int i = 0, from = tiles; i < tileCount; i++)
            {
                int x = (int)Next(input, ref from), z = (int)Next(input, ref from), plane = (int)Next(input, ref from);
                rows.Add(new(1, TileFieldType.Bool, regions.ContainsKey(Of(x, z)) ? 1u : 0u));
                rows.Add(new(2, TileFieldType.U16, Get(regions, planeCount, x, z, plane)));
            }
            if (operation == KeyOrder) AddKeys(rows, regions);
        }
        return rows.ToArray();
    }

    internal static void Apply(in TileCommand input, ref int at, Dictionary<RegionCoord, ushort[][]> regions, int planeCount)
    {
        for (uint left = Next(input, ref at); left != 0; left--) RemoveRegion(regions, NextRegion(input, ref at));
        for (uint left = Next(input, ref at); left != 0; left--)
        {
            RegionCoord c = NextRegion(input, ref at);
            EnsureRegion(regions, planeCount, c);
            for (int plane = 0; plane < planeCount; plane++) Clear(regions, c, plane);
            for (uint set = Next(input, ref at); set != 0; set--)
            {
                int index = (int)Next(input, ref at), tile = index % TileCount;
                Or(regions, c.Rx * Size + tile % Size, c.Rz * Size + tile / Size, index / TileCount, (ushort)Next(input, ref at));
            }
        }
        // The listed final order is input for the kernel. The dictionary has to reach it by itself.
        uint keys = Next(input, ref at);
        at += (int)keys * 2 * sizeof(uint);
    }

    internal static RegionCoord[] Keys(Dictionary<RegionCoord, ushort[][]> regions)
    {
        var keys = new RegionCoord[regions.Count];
        regions.Keys.CopyTo(keys, 0);
        return keys;
    }

    private static void AddKeys(List<TileRow> rows, Dictionary<RegionCoord, ushort[][]> regions)
    {
        RegionCoord[] keys = Keys(regions);
        rows.Add(new(3, TileFieldType.U32, (uint)keys.Length));
        for (int i = 0; i < keys.Length; i++)
        {
            rows.Add(new(4, TileFieldType.I32, (uint)keys[i].Rx));
            rows.Add(new(5, TileFieldType.I32, (uint)keys[i].Rz));
        }
    }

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

    private static void Clear(Dictionary<RegionCoord, ushort[][]> regions, RegionCoord c, int plane)
    {
        for (int z = 0; z < Size; z++)
            for (int x = 0; x < Size; x++)
                if (regions.TryGetValue(c, out ushort[][]? planes))
                    planes[plane][Index(x, z)] = 0;
    }

    internal static RegionCoord Of(int x, int z) => new(CoordinatesOracle.FloorDiv(x, Size), CoordinatesOracle.FloorDiv(z, Size));

    private static int Index(int x, int z) => CoordinatesOracle.FloorMod(z, Size) * Size + CoordinatesOracle.FloorMod(x, Size);

    private static RegionCoord NextRegion(in TileCommand input, ref int at)
    {
        int rx = (int)Next(input, ref at);
        return new(rx, (int)Next(input, ref at));
    }

    internal static uint Next(in TileCommand input, ref int at)
    {
        uint word = input.Word(at);
        at += sizeof(uint);
        return word;
    }

    private static uint[] Tile(int x, int z, int plane) => [(uint)x, (uint)z, (uint)plane];

    internal static uint[] Key(int rx, int rz) => [(uint)rx, (uint)rz];

    internal static uint[] Flags(int plane, int z, int x, uint bits) => [(uint)(plane * TileCount + z * Size + x), bits];

    internal static uint[] Region(int rx, int rz, params uint[][] flags) => Join([Key(rx, rz), Counted(flags)]);

    internal static uint[] Patch(uint[][] removed, uint[][] regions, uint[][] order) =>
        Join([Counted(removed), Counted(regions), Counted(order)]);

    internal static uint[] Counted(uint[][] parts) => Join([[(uint)parts.Length], Join(parts)]);

    internal static uint[] Join(uint[][] parts)
    {
        int length = 0;
        for (int i = 0; i < parts.Length; i++) length += parts[i].Length;
        var words = new uint[length];
        for (int i = 0, to = 0; i < parts.Length; i++)
            for (int j = 0; j < parts[i].Length; j++) words[to++] = parts[i][j];
        return words;
    }

    internal static TileCommand Case(uint step, uint operation, int planeCount, uint[][] queries, params uint[][] patches)
    {
        uint[] words = Join([[operation, (uint)planeCount], Counted(queries), Join(patches)]);
        byte[] payload = new byte[words.Length * sizeof(uint)];
        for (int i = 0; i < payload.Length; i++)
            payload[i] = (byte)(words[i / sizeof(uint)] >> (8 * (i % sizeof(uint))));
        return TileOracleInput.Collision(step, payload);
    }
}
