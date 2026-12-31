using System;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_tiles_region_state;
using static KhaozEngine.Native.Interop.khaoz_worldstore_change_cause;

namespace KhaozEngine.TileWorld;

internal static unsafe class TileNativeRegionHash
{
    internal static string Of(TileRegion region)
    {
        var writer = new TileRowWriter();
        var planes = new khaoz_tiles_plane_blocks[region.Planes.Length];
        var layers = new TileNativeBlock?[checked(planes.Length * TilePlaneData.LayerCount)];
        for (int i = 0; i < planes.Length; i++)
        {
            var plane = layers.AsSpan(i * TilePlaneData.LayerCount, TilePlaneData.LayerCount);
            region.Plane(i).MarkLayers(plane);
            for (int j = 0; j < plane.Length; j++) planes[i].layers[j] = plane[j]?.Token ?? 0;
        }
        TileNativeBlock? objects = null, markers = null;
        try
        {
            objects = region.ObjectRows.Lend(writer);
            markers = region.MarkerRows.Lend(writer);
            fixed (khaoz_tiles_plane_blocks* blocks = planes)
            {
                var input = new khaoz_tiles_region_blocks
                {
                    rx = region.Coord.Rx, rz = region.Coord.Rz, state = (byte)KHAOZ_TILES_REGION_LOADED,
                    cause = (byte)KHAOZ_WORLDSTORE_RESIDENCY, plane_count = (uint)planes.Length,
                    planes = blocks, objects = objects?.Token ?? 0, markers = markers?.Token ?? 0,
                };
                khaoz_tiles_digest256 digest;
                khaoz_tiles_refusal refusal;
                int status = khaoz_tiles_hash_region_blocks(&input, &digest, &refusal);
                TileNativeRefusal.ThrowIfFailed(status, refusal);
                return Convert.ToHexStringLower(digest.bytes);
            }
        }
        finally
        {
            GC.KeepAlive(layers);
            objects?.Return();
            markers?.Return();
        }
    }
}
