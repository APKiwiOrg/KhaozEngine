using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

internal static class TileLayerRecorder
{
    internal static TileWorldChange Record(TileWorldDocument world, TileWorldStart start, int indexPlace)
    {
        if (world.RegionMembershipVersion != start.RegionMembership || world.ObjectIndexNoteCount != indexPlace)
            throw Unsupported();
        for (int i = 0; i < start.Parts.Length; i++)
            if (world.ChangedAt((TileWorldPart)i) != start.Parts[i]) throw Unsupported();

        List<TileRegionChange>? regions = null;
        List<TileChangedArea>? areas = null;
        TileNativeBlock?[]? blocks = null;
        foreach (var previous in start.Starts)
        {
            if (!previous.Region.NeedsRollback(previous)) continue;
            var region = previous.Region;
            if (!region.ObjectRows.KeptStepMark(previous.Mark.Objects) ||
                !region.MarkerRows.KeptStepMark(previous.Mark.Markers)) throw Unsupported();

            List<TileLayerChange>? layers = null;
            blocks ??= new TileNativeBlock?[TilePlaneData.LayerCount];
            for (int plane = 0; plane < region.Planes.Length; plane++)
            {
                region.Plane(plane).MarkLayers(blocks);
                var before = previous.Mark.Planes[plane].Blocks;
                for (int layer = 0; layer < blocks.Length; layer++)
                {
                    var old = before[layer];
                    var next = blocks[layer];
                    if (old == next) continue;
                    if (plane > 0 && layer == 0) throw Unsupported();
                    if (Compare(plane, layer, old, next) is not { } change) continue;
                    (layers ??= []).Add(change);
                    (areas ??= []).Add(new(Area(region.Coord, change.Tiles), plane, false));
                }
            }
            if (layers is not null) (regions ??= []).Add(new() { Coord = region.Coord, Layers = layers.ToArray() });
        }

        return new() { Document = world, Regions = regions?.ToArray() ?? [], Areas = areas?.ToArray() ?? [] };
    }

    internal static TileLayerChange? Compare(int plane, int layer, TileNativeBlock? old, TileNativeBlock? next) =>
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

    private static TileRect Area(RegionCoord region, ReadOnlySpan<ushort> tiles)
    {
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

    private static NotSupportedException Unsupported() => new("Only changes to tile layers are recorded at this stage.");
}
