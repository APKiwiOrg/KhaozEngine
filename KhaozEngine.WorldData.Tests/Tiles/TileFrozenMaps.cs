using System.Collections.Generic;
using KhaozEngine.Tests.WorldData.Tiles.Oracle;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.WorldData;

/// <summary>The frozen map with the flags that a product map holds now.</summary>
internal static class TileFrozenMaps
{
    internal static MovementOracle.Map Of(TileCollisionMap map)
    {
        var regions = new Dictionary<MapOracle.RegionCoord, ushort[][]>();
        foreach (RegionCoord region in map.Regions)
        {
            MapOracle.EnsureRegion(regions, map.PlaneCount, new(region.Rx, region.Rz));
            for (int plane = 0; plane < map.PlaneCount; plane++)
                for (int z = 0; z < TileRegion.Size; z++)
                    for (int x = 0; x < TileRegion.Size; x++)
                        MapOracle.Or(regions, region.OriginX + x, region.OriginZ + z, plane,
                            (ushort)map.Get(region.OriginX + x, region.OriginZ + z, plane));
        }
        return new(regions, map.PlaneCount);
    }
}
