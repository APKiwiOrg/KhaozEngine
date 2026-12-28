using System;
using System.Buffers.Binary;
using System.Linq;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

public sealed class TileRowWriterTests
{
    [NativeFact]
    public void TextsAndTagRunsKeepTheirUnitsAndShareEqualPlaces()
    {
        TileObject[] items =
        [
            new() { ArchetypeId = null! },
            new() { ArchetypeId = "a\uD800", Tags = [null!, "", "a\uD800"] },
            new() { ArchetypeId = "a\uD800", Tags = [null!, "", "a\uD800"] },
            new() { ArchetypeId = "other", Tags = [] },
            new() { ArchetypeId = "" },
        ];
        TileNativeBlock block = new TileRowWriter().Write(items);
        for (int i = 0; i < items.Length; i++)
        {
            TileObject read = TilePackedRowReader.Object(block, i);
            Assert.Equal(items[i].ArchetypeId, read.ArchetypeId);
            Assert.Equal(items[i].Tags?.ToArray(), read.Tags?.ToArray());
        }

        byte[] bytes = TilePackedRowReader.Bytes(block);
        var textPlace = bytes.AsSpan(40 + 24, 8);
        var tagPlace = bytes.AsSpan(40 + 32, 8);
        Assert.True(textPlace.SequenceEqual(bytes.AsSpan(80 + 24, 8)));
        Assert.True(tagPlace.SequenceEqual(bytes.AsSpan(80 + 32, 8)));
        Assert.Equal((uint)block.TextUnits, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(160 + 24)));
        Assert.Equal(19, block.TextUnits);
    }

    [NativeFact]
    public void NamesWithEqualEndsKeepTheirDistinctMiddleUnits()
    {
        TileMarker[] markers = [.. Enumerable.Range(0, 2000).Select(i => new TileMarker { Name = $"same-start-{(char)i}-same-end" })];
        TileNativeBlock block = new TileRowWriter().Write(markers);
        Assert.Equal(markers.Sum(item => item.Name.Length), block.TextUnits);
        for (int i = 0; i < markers.Length; i++)
            Assert.Equal(markers[i].Name, TilePackedRowReader.Marker(block, i).Name);
    }

    [NativeFact]
    public void OversizeTagRunIsRefusedBeforeAllocationAndTheWriterCanRetry()
    {
        var writer = new TileRowWriter();
        var item = new TileObject { ArchetypeId = "tree" };
        string text = new('x', 1 << 20);
        item.Tags = Enumerable.Repeat(text, 2048).ToArray();
        TileObject[] items = [item];
        Assert.Throws<TileRowSizeException>(() => writer.Write(items));

        item.Tags = ["small"];
        var block = writer.Write(items);
        Assert.Equal(item.ArchetypeId, TilePackedRowReader.Object(block, 0).ArchetypeId);
        Assert.Equal(item.Tags.ToArray(), TilePackedRowReader.Object(block, 0).Tags!.ToArray());
    }
}
