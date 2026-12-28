using System;

namespace KhaozEngine.TileWorld;

internal sealed class TileSavedRegion
{
    private readonly TileNativeBlock?[] _layers;
    private readonly TileNativeBlock? _objects, _markers;

    internal TileSavedRegion(TileRegion region, TileRowWriter writer)
    {
        _layers = new TileNativeBlock?[region.Planes.Length * TilePlaneData.LayerCount];
        for (int i = 0; i < region.Planes.Length; i++)
            region.Plane(i).MarkLayers(PlaneBlocks(i));
        _objects = region.ObjectRows.Lend(writer);
        _markers = region.MarkerRows.Lend(writer);
    }

    internal bool Matches(TileRegion region, TileRowWriter writer)
    {
        if (region.Planes.Length * TilePlaneData.LayerCount != _layers.Length) return false;
        bool sameBlocks = true;
        var current = new TileNativeBlock?[TilePlaneData.LayerCount];
        for (int i = 0; i < region.Planes.Length; i++)
        {
            region.Plane(i).MarkLayers(current);
            var saved = PlaneBlocks(i);
            for (int j = 0; j < saved.Length; j++) sameBlocks &= ReferenceEquals(saved[j], current[j]);
        }
        sameBlocks &= ReferenceEquals(_objects, region.ObjectRows.Lend(writer));
        sameBlocks &= ReferenceEquals(_markers, region.MarkerRows.Lend(writer));
        if (sameBlocks) return true;
        // The file sorts rows and trims default layers, so distinct blocks can encode the same authored values.
        var savedBytes = TileRegionFile.PreviewCanonical(RestoreDetached(region.Coord));
        return savedBytes.AsSpan().SequenceEqual(TileRegionFile.PreviewCanonical(region));
    }

    private Span<TileNativeBlock?> PlaneBlocks(int i) =>
        _layers.AsSpan(i * TilePlaneData.LayerCount, TilePlaneData.LayerCount);

    private TileRegion RestoreDetached(RegionCoord coord)
    {
        var region = new TileRegion(coord, _layers.Length / TilePlaneData.LayerCount);
        for (int i = 0; i < region.Planes.Length; i++)
        {
            var block = PlaneBlocks(i);
            region.Planes[i] = new TilePlaneData
            {
                Heights = Share<short>(block[0]), Underlay = Share<ushort>(block[1]), Overlay = Share<ushort>(block[2]),
                OverlayShape = Share<byte>(block[3]), OverlayRotation = Share<byte>(block[4]), Settings = Share<byte>(block[5]),
            };
        }
        TileLoadedRows.Load(region, _objects, _markers);
        return region;
    }

    private static TileLayer<T>? Share<T>(TileNativeBlock? block) where T : unmanaged, IEquatable<T> =>
        block is null ? null : TileLayer<T>.FromShared(block);
}
