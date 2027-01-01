using System.Linq;

namespace KhaozEngine.TileWorld;

public static partial class TileWorldFile
{
    internal static TileFoliageLayerDto FoliageToDto(TileFoliageLayer layer) => FoliageToDto(layer, layer.CopyDensity());

    /// <summary>The same with density that the caller gives, which saves the copy where nobody keeps the result.</summary>
    internal static TileFoliageLayerDto FoliageToDto(TileFoliageLayer layer, byte[] density) => new()
    {
        Id = layer.Id,
        Plane = layer.Plane,
        OriginX = layer.OriginX,
        OriginZ = layer.OriginZ,
        CellSize = layer.CellSize,
        Width = layer.Width,
        Height = layer.Height,
        Density = density,
        Seed = layer.Seed,
        Spacing = layer.Spacing,
        ScaleMin = layer.ScaleMin,
        ScaleMax = layer.ScaleMax,
        RootOffset = layer.RootOffset,
        Archetypes = layer.Archetypes.Select(x => new TileFoliageArchetypeDto { Id = x.Id, Weight = x.Weight }).ToList(),
        AllowedUnderlays = layer.AllowedUnderlays.Count == 0 ? null : layer.AllowedUnderlays.ToList(),
        ExcludeIndoors = layer.ExcludeIndoors,
        ExcludeSolidObjects = layer.ExcludeSolidObjects,
        DoorClearance = layer.DoorClearance,
        EdgeFade = layer.EdgeFade,
    };
}
