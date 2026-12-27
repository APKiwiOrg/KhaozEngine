using System;
using System.Buffers.Binary;
using System.IO;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

public sealed class TileRegionRowsTests
{
    [Theory]
    [InlineData(14u, 22u)]
    [InlineData(25u, 31u)]
    public void ARowThatIsAbsentIsRefusedAndNotLeftOut(uint presence, uint last)
    {
        var region = new TileRegion(default, 1);
        region.Objects.Add(new() { ArchetypeId = "oak" });
        region.Markers.Add(new() { Name = "gate" });
        byte[] rows = TileRegionRows.Stage(region).Encode();
        Assert.Equal((1, 1), Counts(TileRegionRows.Decode(rows)));

        // The frame stays whole, so only the absent row can be refused.
        using var absent = new MemoryStream();
        absent.Write(rows, 0, 4);
        uint fields = 0;
        for (int at = 4; at < rows.Length;)
        {
            var field = rows.AsSpan(at);
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(field);
            field = field[..(10 + BinaryPrimitives.ReadInt32LittleEndian(field[6..]))];
            at += field.Length;
            if (id == presence) field[^1] = 0;
            if (id > presence && id <= last) continue;
            absent.Write(field);
            fields++;
        }
        BinaryPrimitives.WriteUInt32LittleEndian(absent.GetBuffer(), fields);
        Assert.True(absent.Length < rows.Length);
        Assert.Throws<InvalidDataException>(() => TileRegionRows.Decode(absent.ToArray()));
    }

    private static (int, int) Counts(TileRegionRows rows) => (rows.Region.Objects.Count, rows.Region.Markers.Count);
}
