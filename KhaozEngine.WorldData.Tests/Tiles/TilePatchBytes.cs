using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using KhaozEngine.Native.Interop;
using KhaozEngine.TileWorld;
using static KhaozEngine.Native.Interop.khaoz_tiles_action;

namespace KhaozEngine.Tests.WorldData;

/// <summary>What one patch hands to native code: which regions go in full, which stay, and each kind of bytes on its own.</summary>
internal sealed unsafe record TilePatchBytes(RegionCoord[] Sent, RegionCoord[] Kept, long Rows, long InlineLayers, int CanonicalTexts,
    long Canonical, long Header, long Density, long Catalog, int Planes)
{
    internal static TilePatchBytes Of(khaoz_tiles_patch_desc patch)
    {
        List<RegionCoord> sent = [], kept = [];
        long rows = 0, layers = 0, canonical = 0;
        int texts = 0;
        uint planes = 0;
        foreach (ref readonly var region in new ReadOnlySpan<khaoz_tiles_patch_region>(patch.regions, (int)patch.region_count))
        {
            if (region.action == (byte)KHAOZ_TILES_RETAIN) kept.Add(new(region.rx, region.rz));
            if (region.action == (byte)KHAOZ_TILES_UPSERT) sent.Add(new(region.rx, region.rz));
            rows += region.row_bytes;
            layers += Fields(region.rows, region.row_bytes, first: 6, last: 11);
            canonical += region.canonical_bytes;
            texts += region.canonical_bytes != 0 ? 1 : 0;
            planes += region.plane_count;
        }
        const uint density = 34;
        return new([.. sent], [.. kept], rows, layers, texts, canonical, patch.header_bytes,
            Fields(patch.header, patch.header_bytes, density, density), patch.catalog_bytes, (int)planes);
    }

    /// <summary>The bytes of the fields between two numbers, without the ten in front of each field.</summary>
    private static long Fields(byte* rows, uint length, uint first, uint last)
    {
        if (length == 0) return 0;
        long found = 0;
        for (var left = new ReadOnlySpan<byte>(rows, (int)length)[sizeof(uint)..]; !left.IsEmpty;)
        {
            uint field = BinaryPrimitives.ReadUInt32LittleEndian(left);
            int size = BinaryPrimitives.ReadInt32LittleEndian(left[6..]);
            if (field >= first && field <= last) found += size;
            left = left[(10 + size)..];
        }
        return found;
    }
}
