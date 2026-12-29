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

    internal static TileFoliageLayer FoliageFromDto(TileFoliageLayerDto dto, int? layerIndex = null)
    {
        if (dto is null)
            throw new TileFoliageArgumentException(TileWorldRefusal.FoliageLayerNull,
                TileFoliageLayer.InvalidMessage("layer entry cannot be null"), null)
            { LayerIndex = layerIndex };
        if (dto.Archetypes is null)
            throw new TileFoliageArgumentException(TileWorldRefusal.FoliageArchetypesNull,
                TileFoliageLayer.InvalidMessage($"layer '{dto.Id}' archetypes cannot be null"), null)
            { LayerId = dto.Id };
        return new TileFoliageLayer(
            dto.Id, dto.Plane, dto.OriginX, dto.OriginZ, dto.CellSize, dto.Width, dto.Height, dto.Density,
            dto.Seed, dto.Spacing, dto.ScaleMin, dto.ScaleMax, dto.RootOffset,
            dto.Archetypes.Select((x, index) => x is null
                ? throw new TileFoliageArgumentException(TileWorldRefusal.FoliageArchetypeNull,
                    TileFoliageLayer.InvalidMessage($"layer '{dto.Id}' archetype entry cannot be null"), null)
                { LayerId = dto.Id, ArchetypeIndex = index }
                : new TileFoliageArchetype(x.Id, x.Weight)), dto.AllowedUnderlays,
            dto.ExcludeIndoors, dto.ExcludeSolidObjects, dto.DoorClearance, dto.EdgeFade);
    }
}
