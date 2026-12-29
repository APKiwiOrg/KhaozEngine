using System;

namespace KhaozEngine.TileWorld;

internal static class TileLayerValues
{
    internal static unsafe ushort Read(TileNativeBlock? block, int layer, int index)
    {
        if (block is null) return 0;
        ushort value = layer < 3 ? ((ushort*)block.Data)[index] : ((byte*)block.Data)[index];
        GC.KeepAlive(block);
        return value;
    }

    internal static unsafe bool Same(TileNativeBlock? a, TileNativeBlock? b, int layer)
    {
        if (ReferenceEquals(a, b)) return true;
        int size = TileRegion.TileCount * (layer < 3 ? sizeof(ushort) : sizeof(byte));
        bool equal;
        if (a is null || b is null)
        {
            var block = a ?? b!;
            equal = !new ReadOnlySpan<byte>(block.Data, size).ContainsAnyExcept((byte)0);
        }
        else equal = new ReadOnlySpan<byte>(a.Data, size).SequenceEqual(new ReadOnlySpan<byte>(b.Data, size));
        GC.KeepAlive(a);
        GC.KeepAlive(b);
        return equal;
    }
}
