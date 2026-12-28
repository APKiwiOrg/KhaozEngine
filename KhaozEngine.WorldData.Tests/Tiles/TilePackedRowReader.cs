using System;
using System.Buffers.Binary;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

internal static unsafe class TilePackedRowReader
{
    internal static TileObject Object(TileNativeBlock block, int slot)
    {
        Assert.Equal(TileBlockKind.Objects, block.Kind);
        ReadOnlySpan<byte> row = new((byte*)block.Data + slot * 40, 40);
        ReadOnlySpan<byte> text = new((byte*)block.Data + block.Slots * 40, block.TextUnits * 2);
        var item = new TileObject
        {
            Id = BinaryPrimitives.ReadInt64LittleEndian(row),
            X = Int(row[8..]),
            Z = Int(row[12..]),
            Plane = Int(row[16..]),
            Rotation = Int(row[20..]),
            ArchetypeId = Text(Place(row[24..], text))!,
            Tags = Tags(Place(row[32..], text)),
        };
        GC.KeepAlive(block);
        return item;
    }

    internal static TileMarker Marker(TileNativeBlock block, int slot)
    {
        Assert.Equal(TileBlockKind.Markers, block.Kind);
        ReadOnlySpan<byte> row = new((byte*)block.Data + slot * 28, 28);
        ReadOnlySpan<byte> text = new((byte*)block.Data + block.Slots * 28, block.TextUnits * 2);
        var item = new TileMarker
        {
            X = Int(row),
            Z = Int(row[4..]),
            Plane = Int(row[8..]),
            Name = Text(Place(row[12..], text))!,
            Tags = Tags(Place(row[20..], text)),
        };
        GC.KeepAlive(block);
        return item;
    }

    internal static byte[] Bytes(TileNativeBlock block)
    {
        int slotBytes = block.Kind == TileBlockKind.Objects ? 40 : 28;
        byte[] bytes = new ReadOnlySpan<byte>(block.Data, block.Slots * slotBytes + block.TextUnits * 2).ToArray();
        GC.KeepAlive(block);
        return bytes;
    }

    private static int Int(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadInt32LittleEndian(bytes);

    private static byte[]? Place(ReadOnlySpan<byte> place, ReadOnlySpan<byte> text)
    {
        int offset = Int(place);
        int length = Int(place[4..]);
        if (length != -1) return text.Slice(offset * 2, length * 2).ToArray();
        Assert.Equal(0, offset);
        return null;
    }

    private static string? Text(byte[]? units) => units is null ? null : string.Create(units.Length / 2, units,
        static (chars, bytes) =>
        {
            for (int i = 0; i < chars.Length; i++)
                chars[i] = (char)BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i * 2));
        });

    private static TileList<string>? Tags(byte[]? run)
    {
        if (run is null) return null;
        var tags = new TileList<string>();
        int count = Int(run);
        int at = 4;
        for (int i = 0; i < count; i++)
        {
            int units = Int(run.AsSpan(at));
            at += 4;
            if (units == -1) tags.Add(null!);
            else
            {
                tags.Add(Text(run.AsSpan(at, units * 2).ToArray())!);
                at += units * 2;
            }
        }
        Assert.Equal(run.Length, at);
        return tags;
    }
}
