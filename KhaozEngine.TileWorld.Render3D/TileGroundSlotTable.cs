using System;
using System.Collections.Generic;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.TileWorld;

/// <summary>The host's slots for every material id that the ground of one region-plane can ask for, as the native
/// mesher reads them.</summary>
internal static class TileGroundSlotTable
{
    /// <summary>The underlays of the region and of one ring of tiles around it, which its corners read, the region's
    /// overlays, and 0 for a corner without ground. Sorted.</summary>
    internal static ushort[] MaterialsOf(TileWorldDocument doc, RegionCoord region, int plane)
    {
        var ids = new HashSet<ushort> { 0 };
        // By coordinate as the mesher reads, because the origin of a far region key wraps onto another region.
        if (doc.RegionAt(region.OriginX, region.OriginZ)?.Plane(plane) is { } rows)
        {
            Collect(rows.Underlay, ids);
            Collect(rows.Overlay, ids);
        }

        int west = region.OriginX - 1, south = region.OriginZ - 1;
        int east = region.OriginX + TileRegion.Size, north = region.OriginZ + TileRegion.Size;
        for (int i = 0; i <= TileRegion.Size + 1; i++)
        {
            ids.Add(doc.GetUnderlay(west + i, south, plane));
            ids.Add(doc.GetUnderlay(west + i, north, plane));
            ids.Add(doc.GetUnderlay(west, south + i, plane));
            ids.Add(doc.GetUnderlay(east, south + i, plane));
        }

        var sorted = new ushort[ids.Count];
        ids.CopyTo(sorted);
        Array.Sort(sorted);
        return sorted;
    }

    internal static khaoz_producers_material_slot[] Map(ushort[] materials, ITileGroundSlotMap slots)
    {
        var table = new khaoz_producers_material_slot[materials.Length];
        for (int i = 0; i < materials.Length; i++)
            table[i] = new khaoz_producers_material_slot { material = materials[i], slot = slots.SlotOf(materials[i]) };
        return table;
    }

    static void Collect(TileLayer<ushort>? layer, HashSet<ushort> ids)
    {
        if (layer is null) return;
        using var read = layer.Read();
        ushort last = 0;
        foreach (ushort id in read.Values)
            if (id != last)
            {
                ids.Add(id);
                last = id;
            }
    }
}
