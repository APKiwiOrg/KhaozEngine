using System.IO;

namespace KhaozEngine.TileWorld;

internal static class TileFileMaterializer
{
    /// <summary>Consumes the shares and builds a detached region before the caller attaches it.</summary>
    internal static TileRegion TakeRegion(TileRegionShares shares, RegionCoord coord, int planes)
    {
        using (shares)
        {
            if (shares.Region.PlaneCount != planes || shares.Layers.Length != (long)planes * TilePlaneData.LayerCount)
                throw new InvalidDataException("Invalid shared tile region plane count.");

            var region = new TileRegion(coord, planes);
            var layers = new TileNativeBlock?[shares.Layers.Length];
            TileNativeBlock? objects = null, markers = null;
            try
            {
                int at = 0;
                for (int i = 0; i < planes; i++)
                {
                    var plane = region.Planes[i];
                    plane.Heights = Load<short>(0);
                    plane.Underlay = Load<ushort>(1);
                    plane.Overlay = Load<ushort>(2);
                    plane.OverlayShape = Load<byte>(3);
                    plane.OverlayRotation = Load<byte>(4);
                    plane.Settings = Load<byte>(5);

                    TileLayer<T>? Load<T>(int layer) where T : unmanaged, System.IEquatable<T>
                    {
                        var block = layers[at++] = shares.TakeLayer(i, layer);
                        return block is null ? null : TileLayer<T>.FromShared(block);
                    }
                }

                objects = shares.TakeObjects();
                markers = shares.TakeMarkers();
                TileLoadedRows.Load(region, objects, markers);
                return region;
            }
            catch
            {
                foreach (var layer in layers) layer?.ReleaseUnpublishedShare();
                objects?.ReleaseUnpublishedShare();
                markers?.ReleaseUnpublishedShare();
                throw;
            }
        }
    }
}
