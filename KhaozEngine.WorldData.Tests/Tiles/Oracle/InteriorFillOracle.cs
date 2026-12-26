using System;
using System.Collections.Generic;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

/// <summary>Frozen walk of <c>TileInteriorFill</c> over plain regions. <c>KhaozEngine.Render.Tests</c> compiles this file too and holds it against the shipping one.</summary>
internal static class InteriorFillOracle
{
    internal const int MaxTiles = 4096;
    private const int Size = 64, Indoors = 2;

    /// <summary>One region with the settings of each of its planes, null where a plane has none.</summary>
    internal readonly record struct Rooms(int Rx, int Rz, byte[]?[] Settings);

    /// <summary>Why the walk stopped early: a plane that the document or a region lacks, or a layer that ends before the tile.</summary>
    internal enum Stop { None, DocumentPlane, RegionPlane, Layer }

    internal readonly record struct Tile(int X, int Z);

    /// <summary>The tiles by z, then x, or the first region that could not answer.</summary>
    internal readonly record struct Fill(Stop Stopped, int Rx, int Rz, Tile[] Tiles, bool Truncated, int X, int Z, int Width, int Height);

    /// <summary>O's order of the neighbours decides which tiles a fill at the cap keeps.</summary>
    internal static Fill Rebuild(Rooms[] regions, int planeCount, int seedX, int seedZ, int plane)
    {
        if ((uint)plane >= (uint)planeCount) return Failed(Stop.DocumentPlane, 0, 0);
        Stop stop = Read(regions, seedX, seedZ, plane, out bool indoors, out Rooms at);
        if (stop != Stop.None) return Failed(stop, at.Rx, at.Rz);
        if (!indoors) return Failed(Stop.None, 0, 0);

        int minX = seedX, maxX = seedX, minZ = seedZ, maxZ = seedZ;
        bool truncated = false;
        var tiles = new HashSet<long>();
        var frontier = new Queue<long>();
        tiles.Add(Pack(seedX, seedZ));
        frontier.Enqueue(Pack(seedX, seedZ));
        while (frontier.Count > 0 && !truncated)
        {
            long from = frontier.Dequeue();
            int x = (int)(from >> 32), z = (int)from;
            for (int i = 0; i < 4 && !truncated; i++)
            {
                int nx = x + (i == 0 ? -1 : i == 1 ? 1 : 0), nz = z + (i == 2 ? -1 : i == 3 ? 1 : 0);
                long key = Pack(nx, nz);
                if (tiles.Contains(key)) continue;
                stop = Read(regions, nx, nz, plane, out indoors, out at);
                if (stop != Stop.None) return Failed(stop, at.Rx, at.Rz);
                if (!indoors) continue;
                if (tiles.Count >= MaxTiles)
                {
                    truncated = true;
                    continue;
                }
                tiles.Add(key);
                frontier.Enqueue(key);
                minX = Math.Min(minX, nx);
                maxX = Math.Max(maxX, nx);
                minZ = Math.Min(minZ, nz);
                maxZ = Math.Max(maxZ, nz);
            }
        }

        var found = new Tile[tiles.Count];
        int next = 0;
        for (int z = 0; z <= maxZ - minZ; z++)
            for (int x = 0; x <= maxX - minX; x++)
                if (tiles.Contains(Pack(minX + x, minZ + z))) found[next++] = new(minX + x, minZ + z);
        return new(Stop.None, 0, 0, found, truncated, minX, minZ, maxX - minX + 1, maxZ - minZ + 1);
    }

    private static Fill Failed(Stop stop, int rx, int rz) => new(stop, rx, rz, new Tile[0], false, 0, 0, 0, 0);

    /// <summary>A tile outside every region is not indoors.</summary>
    private static Stop Read(Rooms[] regions, int x, int z, int plane, out bool indoors, out Rooms region)
    {
        indoors = false;
        region = default;
        int rx = x >> 6, rz = z >> 6;
        for (int i = 0; i < regions.Length; i++)
        {
            if (regions[i].Rx != rx || regions[i].Rz != rz) continue;
            region = regions[i];
            if (plane >= region.Settings.Length) return Stop.RegionPlane;
            byte[]? settings = region.Settings[plane];
            int index = (z & (Size - 1)) * Size + (x & (Size - 1));
            if (settings is null) return Stop.None;
            if (index >= settings.Length) return Stop.Layer;
            indoors = (settings[index] & Indoors) != 0;
            return Stop.None;
        }
        return Stop.None;
    }

    private static long Pack(int x, int z) => ((long)x << 32) | (uint)z;
}
