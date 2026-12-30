namespace KhaozEngine.TileWorld;

internal static class TileEditConflicts
{
    internal static TileWorldException Region(RegionCoord coord) =>
        new(TileWorldRefusal.EditConflict, $"Region {coord} no longer matches the edit.") { Region = coord };

    internal static TileWorldException Unloaded(RegionCoord coord) =>
        new(TileWorldRefusal.RegionNotLoaded, $"Load region {coord} before replaying the edit.") { Region = coord };

    internal static TileWorldException Object(RegionCoord coord, long id) =>
        new(TileWorldRefusal.EditConflict, $"Object {id} in region {coord} conflicts with the edit.")
        { Region = coord, ObjectId = id };

    internal static TileWorldException Marker(RegionCoord coord, string name) =>
        new(TileWorldRefusal.EditConflict, $"Marker '{name}' in region {coord} conflicts with the edit.")
        { Region = coord, MarkerName = name };

    internal static TileWorldException Field(string field, RegionCoord? region = null, string? layerId = null) =>
        new(TileWorldRefusal.EditConflict, $"World field {field} conflicts with the edit.")
        { Field = field, Region = region, LayerId = layerId };

    internal static TileWorldException Foliage(string id) =>
        new(TileWorldRefusal.EditConflict, $"Foliage layer '{id}' conflicts with the edit.") { LayerId = id };

    internal static TileWorldException Layer(RegionCoord coord, int plane, int layer, int index)
    {
        int x = coord.OriginX + index % TileRegion.Size;
        int z = coord.OriginZ + index / TileRegion.Size;
        return new(TileWorldRefusal.EditConflict, $"Tile ({x}, {z}, {plane}) conflicts with the edit.")
        { Region = coord, Plane = plane, TileX = x, TileZ = z, Tile = new(x, z, plane), LayerName = TilePlaneData.LayerName(layer) };
    }
}
