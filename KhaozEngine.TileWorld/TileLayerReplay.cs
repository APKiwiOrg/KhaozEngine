using System;

namespace KhaozEngine.TileWorld;

internal static class TileLayerReplay
{
    internal static void Check(TileWorldDocument world, TileRegion region, TileRegionMark current, TileLayerChange change, bool forward)
    {
        int plane = change.Plane, layer = change.Layer;
        var block = current.Planes[plane].Blocks[layer];
        if (plane > 0 && layer == 0)
        {
            bool fixedNow = forward ? change.Fixed.Before : change.Fixed.After;
            if (fixedNow != (block is not null)) throw TileEditConflicts.Layer(region.Coord, plane, layer, 0);
            if (change.Fixed.Before != change.Fixed.After)
            {
                CheckFloor(world, region, current, change, forward, block);
                return;
            }
        }
        ushort[] values = forward ? change.Before : change.After;
        for (int i = 0; i < change.Tiles.Length; i++)
            if (TileLayerValues.Read(block, layer, change.Tiles[i]) != values[i])
                throw TileEditConflicts.Layer(region.Coord, plane, layer, change.Tiles[i]);
    }

    private static void CheckFloor(TileWorldDocument world, TileRegion region, TileRegionMark current, TileLayerChange change,
        bool forward, TileNativeBlock? block)
    {
        if (block is not null)
        {
            var expected = forward ? change.Removed : change.Made;
            if (TileLayerValues.Same(block, expected, 0)) return;
            for (int i = 0; i < TileRegion.TileCount; i++)
                if (TileLayerValues.Read(block, 0, i) != TileLayerValues.Read(expected, 0, i))
                    throw TileEditConflicts.Layer(region.Coord, change.Plane, 0, i);
        }
        else if (forward)
        {
            int lift = change.Plane * world.PlaneHeightCm;
            var ground = current.Planes[0].Blocks[0];
            for (int i = 0; i < TileRegion.TileCount; i++)
            {
                short height = TileWorldDocument.LiftByCm(unchecked((short)TileLayerValues.Read(ground, 0, i)), lift);
                if (unchecked((ushort)height) != change.Before[i])
                    throw TileEditConflicts.Layer(region.Coord, change.Plane, 0, i);
            }
        }
    }

    internal static void Apply(TileRegion region, TileLayerChange change, bool forward)
    {
        var plane = region.Plane(change.Plane);
        int layer = change.Layer;
        if (change.Fixed.Before != change.Fixed.After)
        {
            plane.Install(layer, forward ? change.Made : change.Removed);
        }
        else if (change.Made is { } made)
        {
            var block = plane.Block(layer);
            if (forward && block is null) plane.Install(layer, made);
            else if (!forward && TileLayerValues.Same(block, made, layer)) plane.Install(layer, null);
            else Write(plane, change, forward);
        }
        else Write(plane, change, forward);
        region.Dirty = true;
    }

    private static void Write(TilePlaneData plane, TileLayerChange change, bool forward) =>
        plane.Write(change.Layer, change.Tiles, forward ? change.After : change.Before);
}
