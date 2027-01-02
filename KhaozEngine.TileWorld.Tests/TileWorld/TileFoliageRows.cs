using System.Linq;
using KhaozEngine.TileWorld;

namespace KhaozEngine.Tests.TileWorld;

/// <summary>Builds a foliage layer from a row of a world file through the public constructor.</summary>
internal static class TileFoliageRows
{
    internal static TileFoliageLayer Layer(TileFoliageLayerDto dto, int? layerIndex = null)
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
