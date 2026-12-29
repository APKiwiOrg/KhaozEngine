using System;
using System.Threading;

namespace KhaozEngine.TileWorld;

/// <summary>Keep this view alive until every span borrowed from it is no longer in use.</summary>
internal readonly unsafe ref struct TileCollisionFlagsView(TileNativeBlock? block)
{
    internal Span<ushort> Values => block is null ? default : new(block.Data, block.Slots);

    internal Span<ushort> Plane(int plane) => Values.Slice(plane * TileRegion.TileCount, TileRegion.TileCount);

    internal static ushort Read(TileNativeBlock block, int index)
    {
        ushort flags = Volatile.Read(ref ((ushort*)block.Data)[index]);
        GC.KeepAlive(block);
        return flags;
    }

    internal static void Write(TileNativeBlock block, int index, ushort flags)
    {
        Volatile.Write(ref ((ushort*)block.Data)[index], flags);
        GC.KeepAlive(block);
    }

    public void Dispose() => GC.KeepAlive(block);
}
