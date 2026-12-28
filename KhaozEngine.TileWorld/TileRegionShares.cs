using System;
using System.Runtime.InteropServices;

namespace KhaozEngine.TileWorld;

[StructLayout(LayoutKind.Sequential)]
internal struct TileSharedBlock
{
    internal ulong Token;
    internal nint Address;
    internal uint Kind;
    internal uint Slots;
    internal uint TextUnits;
    internal uint Reserved;
}

[StructLayout(LayoutKind.Sequential)]
internal struct TileSharedRegion
{
    internal uint PlaneCount;
    internal uint Reserved;
    internal TileSharedBlock Objects;
    internal TileSharedBlock Markers;
}

/// <summary>Owns the native shares of one region until they pass to their wrappers.</summary>
internal sealed class TileRegionShares(int planes) : IDisposable
{
    private readonly TileSharedBlock[] _layers = new TileSharedBlock[checked(planes * TilePlaneData.LayerCount)];
    private TileSharedRegion _region;

    internal Span<TileSharedBlock> Layers => _layers;
    internal ref TileSharedRegion Region => ref _region;

    internal TileNativeBlock? TakeLayer(int plane, int layer) =>
        Take(ref _layers[checked(plane * TilePlaneData.LayerCount + layer)]);

    internal TileNativeBlock? TakeObjects() => Take(ref _region.Objects);
    internal TileNativeBlock? TakeMarkers() => Take(ref _region.Markers);

    private static TileNativeBlock? Take(ref TileSharedBlock slot)
    {
        if (slot.Token == 0) return null;
        TileSharedBlock block = slot;
        slot = default;
        return TileNativeBlock.Adopt(block.Token, block.Address, (TileBlockKind)block.Kind,
            unchecked((int)block.Slots), unchecked((int)block.TextUnits));
    }

    public void Dispose()
    {
        ReleaseAll();
        GC.SuppressFinalize(this);
    }

    ~TileRegionShares() => ReleaseAll();

    private void ReleaseAll()
    {
        foreach (ref var layer in _layers.AsSpan()) Release(ref layer);
        Release(ref _region.Objects);
        Release(ref _region.Markers);
    }

    private static void Release(ref TileSharedBlock slot)
    {
        ulong token = slot.Token;
        slot = default;
        TileNativeBlock.ReleaseToken(token);
    }
}
