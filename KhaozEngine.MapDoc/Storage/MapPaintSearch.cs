using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Storage;

internal readonly record struct MapPaintSearch(MapSurfaceScope Window, MapEffectiveContext Context)
{
    internal MapCellRect? Cells(MapSurfaceRef paint)
    {
        if (TargetId(paint) is not { } id || Context.SurfaceOrDefault(id) is not { } target)
            return null;

        return Cells(Window.WorldRectangle(), paint, target,
            Context.Transform(MapPrefabChildKind.Surface, paint.Id)?.Transform,
            Context.Transform(MapPrefabChildKind.Surface, id)?.Transform);
    }

    internal static string? TargetId(MapSurfaceRef surface) =>
        surface.Role == MapSurfaceRole.PaintOverride ? surface.PaintTargetSurfaceId : null;

    internal static MapCellRect Cells(MapExactRect window, MapSurfaceRef paint, MapSurfaceRef target,
        MapEffectiveTransform? paintPose = null, MapEffectiveTransform? targetPose = null)
    {
        var local = targetPose is { } targetPlaced
            ? MapComposedSurfaceSource.LocalRectangle(window.Corners(), targetPlaced) : window;
        var halo = MapSurfaceRanges.World(MapSurfaceRanges.Cells(local, target.Frame), target.Frame);
        if (paintPose is not { } paintPlaced || paintPose == targetPose)
            return MapSurfaceRanges.CoveringCells(halo, paint.Frame);

        return MapSurfaceRanges.CoveringCells(
            MapComposedSurfaceSource.LocalRectangle(halo.Corners(), paintPlaced, targetPose), paint.Frame);
    }
}
