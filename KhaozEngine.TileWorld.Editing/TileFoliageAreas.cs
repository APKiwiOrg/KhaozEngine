using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.TileWorld.Editing;

/// <summary>The tiles that the raster of a changed foliage layer covers.</summary>
static class TileFoliageAreas
{
    /// <summary>The areas that a command declares. Those of a foliage command name its layer, also inside a composite.</summary>
    internal static IEnumerable<TileDirtyRect> Declared(ITileCommand command) => command switch
    {
        ITileFoliageCommand foliage => foliage.DirtyRects.Select(area => area with { FoliageLayerId = foliage.LayerId }),
        CompositeCommand group => group.Commands.SelectMany(Declared),
        _ => command.DirtyRects,
    };

    /// <summary>One area over the old and the new raster, or one for each when the layer changed its plane.</summary>
    internal static IEnumerable<TileDirtyRect> Extents(TileFoliageLayer? before, TileFoliageLayer? after, float tileSize)
    {
        TileDirtyRect? previous = before is null ? null : Extent(before, tileSize), current = after is null ? null : Extent(after, tileSize);
        if (previous is { } old && current is { } now && old.Plane == now.Plane)
            return [new(old.Rect.Union(now.Rect), now.Plane)];
        return new[] { previous, current }.OfType<TileDirtyRect>();
    }

    static TileDirtyRect Extent(TileFoliageLayer layer, float tileSize)
    {
        float x1 = layer.OriginX + ((layer.Width - 1) * layer.CellSize);
        float z1 = layer.OriginZ + ((layer.Height - 1) * layer.CellSize);
        int minX = (int)MathF.Floor(MathF.Min(TileWorldSpace.TileX(layer.OriginX, tileSize),
            TileWorldSpace.TileX(x1, tileSize)));
        int maxX = (int)MathF.Floor(MathF.Max(TileWorldSpace.TileX(layer.OriginX, tileSize),
            TileWorldSpace.TileX(x1, tileSize)));
        int minZ = (int)MathF.Floor(MathF.Min(TileWorldSpace.TileZ(layer.OriginZ, tileSize),
            TileWorldSpace.TileZ(z1, tileSize)));
        int maxZ = (int)MathF.Floor(MathF.Max(TileWorldSpace.TileZ(layer.OriginZ, tileSize),
            TileWorldSpace.TileZ(z1, tileSize)));
        return new TileDirtyRect(TileRect.FromCorners(minX, minZ, maxX, maxZ), layer.Plane);
    }
}
