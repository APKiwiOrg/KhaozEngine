using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

internal static class TileLayerRecorder
{
    internal static TileLayerChange[] Record(TileRegionMark before, TileRegion after, float planeHeight)
    {
        List<TileLayerChange>? layers = null;
        for (int plane = 0; plane < before.Planes.Length; plane++)
        {
            var oldBlocks = before.Planes[plane].Blocks;
            var current = after.Plane(plane);
            for (int layer = 0; layer < oldBlocks.Length; layer++)
            {
                var old = oldBlocks[layer];
                var next = current.Block(layer);
                if (old == next) continue;
                var change = plane > 0 && layer == 0
                    ? RecordFloor(before.Planes[0].Blocks[0], planeHeight, plane, old, next)
                    : Compare(plane, layer, old, next);
                if (change is not null) (layers ??= []).Add(change);
            }
        }
        return layers?.ToArray() ?? [];
    }

    private static TileLayerChange? RecordFloor(TileNativeBlock? ground, float planeHeight, int plane,
        TileNativeBlock? before, TileNativeBlock? after)
    {
        if (before is not null && after is not null)
            return Compare(plane, 0, before, after) is { } sparse ? sparse with { Fixed = (true, true) } : null;
        if (before is not null) return new(plane, 0, [], [], []) { Fixed = (true, false), Removed = before };
        var derived = new ushort[TileRegion.TileCount];
        int lift = plane * TileWorldDocument.LiftCentimeters(planeHeight);
        for (int i = 0; i < derived.Length; i++)
            derived[i] = unchecked((ushort)TileWorldDocument.LiftByCm((short)TileLayerValues.Read(ground, 0, i), lift));
        return new(plane, 0, [], derived, []) { Fixed = (false, true), Made = after };
    }

    private static TileLayerChange? Compare(int plane, int layer, TileNativeBlock? old, TileNativeBlock? next) =>
        layer < 3 ? Compare<ushort>(plane, layer, old, next) : Compare<byte>(plane, layer, old, next);

    private static unsafe TileLayerChange? Compare<T>(int plane, int layer, TileNativeBlock? old, TileNativeBlock? next)
        where T : unmanaged, IEquatable<T>
    {
        const int count = TileRegion.TileCount;
        Span<T> empty = stackalloc T[count];
        empty.Clear();
        var before = old is null ? empty : new ReadOnlySpan<T>(old.Data, count);
        var after = next is null ? empty : new ReadOnlySpan<T>(next.Data, count);
        Span<ushort> tiles = stackalloc ushort[count];
        int changes = 0;
        const int chunk = 64;
        for (int start = 0; start < count; start += chunk)
        {
            if (before.Slice(start, chunk).SequenceEqual(after.Slice(start, chunk))) continue;
            for (int i = start; i < start + chunk; i++)
                if (!before[i].Equals(after[i])) tiles[changes++] = (ushort)i;
        }
        if (changes == 0)
        {
            GC.KeepAlive(old);
            GC.KeepAlive(next);
            return null;
        }

        var beforeValues = new ushort[changes];
        var afterValues = new ushort[changes];
        for (int i = 0; i < changes; i++)
        {
            int tile = tiles[i];
            T a = before[tile], b = after[tile];
            beforeValues[i] = sizeof(T) == 1 ? *(byte*)&a : *(ushort*)&a;
            afterValues[i] = sizeof(T) == 1 ? *(byte*)&b : *(ushort*)&b;
        }
        GC.KeepAlive(old);
        GC.KeepAlive(next);
        return new(plane, layer, tiles[..changes].ToArray(), beforeValues, afterValues) { Made = old is null ? next : null };
    }

    internal static TileRect Area(RegionCoord region, ReadOnlySpan<ushort> tiles)
    {
        if (tiles.IsEmpty) return new(region.OriginX, region.OriginZ, TileRegion.Size, TileRegion.Size);
        int minX = TileRegion.Size, maxX = 0;
        foreach (ushort index in tiles)
        {
            int x = index % TileRegion.Size;
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
        }
        int minZ = tiles[0] / TileRegion.Size, maxZ = tiles[^1] / TileRegion.Size;
        return new(region.Rx * TileRegion.Size + minX, region.Rz * TileRegion.Size + minZ,
            maxX - minX + 1, maxZ - minZ + 1);
    }

}
