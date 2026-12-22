using System;
using System.Collections.Generic;
using System.IO;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Replays flag map steps through the shipping TileCollisionMap.</summary>
internal static class TileMapParityTests
{
    internal static TileRowFrame Replay(TileCommand command)
    {
        using var payload = new BinaryReader(new MemoryStream(command.Payload));
        uint operation = payload.ReadUInt32();
        if (operation is not (MapOracle.FlagsAt or MapOracle.KeyOrder))
            throw new InvalidDataException($"Unknown Collision operation {operation}.");
        var map = new TileCollisionMap(payload.ReadInt32());
        TileCoord[] tiles = Many(payload, () => new TileCoord(payload.ReadInt32(), payload.ReadInt32(), payload.ReadInt32()));

        var rows = new List<TileRow>();
        while (payload.BaseStream.Position < payload.BaseStream.Length)
        {
            Apply(payload, map);
            foreach (TileCoord tile in tiles)
            {
                rows.Add(new(1, TileFieldType.Bool, map.HasRegion(tile.Region) ? 1u : 0u));
                rows.Add(new(2, TileFieldType.U16, (ulong)map.Get(tile.X, tile.Z, tile.Plane)));
            }
            if (operation != MapOracle.KeyOrder) continue;
            rows.Add(new(3, TileFieldType.U32, (uint)map.Regions.Count));
            foreach (RegionCoord region in map.Regions)
            {
                rows.Add(new(4, TileFieldType.I32, (uint)region.Rx));
                rows.Add(new(5, TileFieldType.I32, (uint)region.Rz));
            }
        }
        return TileOracleTests.AssertRows(command, [.. rows]);
    }

    private static void Apply(BinaryReader payload, TileCollisionMap map)
    {
        foreach (RegionCoord removed in Many(payload, Region)) map.RemoveRegion(removed);
        for (uint left = payload.ReadUInt32(); left != 0; left--)
        {
            RegionCoord region = Region();
            // Clear needs a far edge, which the region at the signed limit does not have.
            if (map.HasRegion(region))
                for (int plane = 0; plane < map.PlaneCount; plane++) map.Clear(region.Rect, plane);
            else
                map.EnsureRegion(region);
            foreach ((int index, TileCollisionFlags flags) in Many(payload, () => (payload.ReadInt32(), (TileCollisionFlags)payload.ReadUInt32())))
            {
                int tile = index % TileRegion.TileCount;
                map.Or(region.OriginX + tile % TileRegion.Size, region.OriginZ + tile / TileRegion.Size,
                    index / TileRegion.TileCount, flags);
            }
        }
        // A native writer sends the enumeration order of the live map, so the listed order has to be exactly that.
        Assert.Equal(Many(payload, Region), map.Regions);

        RegionCoord Region() => new(payload.ReadInt32(), payload.ReadInt32());
    }

    private static T[] Many<T>(BinaryReader payload, Func<T> read)
    {
        var values = new T[payload.ReadUInt32()];
        for (int i = 0; i < values.Length; i++) values[i] = read();
        return values;
    }
}
