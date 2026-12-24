using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.WorldData;

/// <summary>Replays Coordinates steps through the shipping TileWorld conversions and BigInteger.</summary>
internal static class TileCoordinatesRows
{
    internal static TileRowFrame Replay(TileCommand command)
    {
        int[] operands = [.. command.Payload.Chunk(sizeof(int)).Skip(1).Select(word => BitConverter.ToInt32(word))];
        IEnumerable<TileRow> rows = command.Word(0) switch
        {
            CoordinatesOracle.RegionOf => Regions(operands),
            CoordinatesOracle.RegionRect => operands.Chunk(5).SelectMany(Rectangle),
            CoordinatesOracle.Truncate => operands.Select(bits => Signed(1, (int)Single(bits))),
            CoordinatesOracle.TileSpace => operands.Chunk(3).SelectMany(Conversion),
            CoordinatesOracle.SquareSum => Distances(operands),
            CoordinatesOracle.Area => Wide((new BigInteger(operands[2]) - operands[0] + 1) * (new BigInteger(operands[3]) - operands[1] + 1)),
            uint operation => throw new InvalidDataException($"Unknown Coordinates operation {operation}."),
        };
        return TileOracleTests.AssertRows(command, [.. rows]);
    }

    private static TileRow[] Regions(int[] operands)
    {
        var tile = new TileCoord(operands[0], operands[1], 0);
        return [Signed(1, tile.Region.Rx), Signed(2, tile.Region.Rz), Signed(3, tile.LocalX), Signed(4, tile.LocalZ)];
    }

    private static TileRow[] Rectangle(int[] operands)
    {
        RegionCoord region = new RegionCoord(operands[0], operands[1]).Offset(operands[2], operands[3]);
        TileRect rect = region.Rect;
        TileRect? grown = Refusable<TileRect, ArgumentOutOfRangeException>(() => rect.Expand(operands[4]));
        return
        [
            Signed(1, region.Rx), Signed(2, region.Rz), Signed(3, region.OriginX), Signed(4, region.OriginZ),
            Signed(5, Refusable<int, InvalidOperationException>(() => rect.X1)),
            Signed(6, Refusable<int, InvalidOperationException>(() => rect.Z1)),
            Signed(7, grown?.X), Signed(8, grown?.Z), Signed(9, grown?.Width), Signed(10, grown?.Height),
        ];
    }

    private static TileRow[] Conversion(int[] operands)
    {
        float tileSize = Single(operands[2]);
        Vector3 world = TileWorldSpace.ToWorld(Single(operands[0]), 0f, Single(operands[1]), tileSize);
        return
        [
            TileRow.Float(1, world.X), TileRow.Float(2, world.Z),
            TileRow.Float(3, TileWorldSpace.TileX(world.X, tileSize)),
            TileRow.Float(4, TileWorldSpace.TileZ(world.Z, tileSize)),
            TileRow.Double(5, TileWorldSpace.TileX((double)world.X, tileSize)),
            TileRow.Double(6, TileWorldSpace.TileZ((double)world.Z, tileSize)),
        ];
    }

    private static IEnumerable<TileRow> Distances(int[] operands)
    {
        BigInteger? last = null;
        foreach (int[] pair in operands.Chunk(4))
        {
            BigInteger square = BigInteger.Pow(new BigInteger(pair[0]) - pair[2], 2) + BigInteger.Pow(new BigInteger(pair[1]) - pair[3], 2);
            foreach (TileRow row in Wide(square)) yield return row;
            yield return Signed(3, last is { } earlier ? Math.Sign(square.CompareTo(earlier)) : null);
            last = square;
        }
    }

    private static TileRow[] Wide(BigInteger value) =>
        [new(1, TileFieldType.U64, (ulong)(value & ulong.MaxValue)), new(2, TileFieldType.U8, (ulong)(value >> 64))];

    private static TileRow Signed(uint id, int? value) =>
        new(id, TileFieldType.I32, (uint)value.GetValueOrDefault(), Present: value.HasValue);

    private static float Single(int bits) => BitConverter.Int32BitsToSingle(bits);

    private static TValue? Refusable<TValue, TRefusal>(Func<TValue> read) where TValue : struct where TRefusal : Exception
    {
        try { return read(); }
        catch (TRefusal) { return null; }
    }
}
