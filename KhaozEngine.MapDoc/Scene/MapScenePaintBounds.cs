using System;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Scene;

internal readonly record struct MapScenePaintBounds(double MinX, double MinZ, double MaxX, double MaxZ)
{
    static readonly MapEffectiveTransform Identity = new(0, 0, 0, 0, 1);
    internal MapBox3 Box => new(MinX, double.NegativeInfinity, MinZ, MaxX, double.PositiveInfinity, MaxZ);

    internal static MapScenePaintBounds Around(MapCellRect cells, MapSurfaceRef painter, MapSurfaceRef target,
        MapEffectiveTransform? paintPose, MapEffectiveTransform? targetPose)
    {
        var placed = paintPose ?? targetPose ?? Identity;
        var raw = MapSceneResourceBounds.Rectangle(cells, painter.Frame, placed);
        double cell = MapPaintSearch.WorldCell(target, targetPose);
        double cellsToEdge = Math.Max(1, Math.Ceiling(MapPartialPaintCompiler.OutlineSearchReachMetres / cell));
        double pad = double.IsFinite(cellsToEdge) ? (cellsToEdge + 1) * cell : MapPartialPaintCompiler.OutlineSearchReachMetres + cell;
        double limit = Math.Max(Magnitude(raw), Math.Max(Offset(placed), Offset(targetPose ?? Identity)));
        return Widen(raw, (Turned(paintPose, targetPose) ? 2 * pad : pad) + Rounding(limit + pad));
    }

    internal static MapBox3 Query(MapExactRect window, bool turned)
    {
        MapBox3 corners = new(window.MinX.ToDouble(), double.NegativeInfinity, window.MinZ.ToDouble(),
            window.MaxX.ToDouble(), double.PositiveInfinity, window.MaxZ.ToDouble());
        // The two projections box a turned rectangle, so their excess grows with the scope.
        double projection = turned ? corners.MaxX - corners.MinX + corners.MaxZ - corners.MinZ : 0;
        return Widen(corners, projection + Rounding(Magnitude(corners) + projection)).Box;
    }

    internal static bool Turned(MapEffectiveTransform? paint, MapEffectiveTransform? target) =>
        (paint?.YawRadians ?? 0) != 0 || (target?.YawRadians ?? 0) != 0;

    static double Magnitude(MapBox3 box) => Math.Max(Math.Max(Math.Abs(box.MinX), Math.Abs(box.MaxX)),
        Math.Max(Math.Abs(box.MinZ), Math.Abs(box.MaxZ)));
    static double Offset(MapEffectiveTransform pose) => Math.Max(Math.Abs(pose.X), Math.Abs(pose.Z));
    static double Rounding(double magnitude) => Math.ScaleB(Math.Max(1, magnitude), -18);
    static MapScenePaintBounds Widen(MapBox3 box, double margin) => new(Math.BitDecrement(box.MinX - margin),
        Math.BitDecrement(box.MinZ - margin), Math.BitIncrement(box.MaxX + margin), Math.BitIncrement(box.MaxZ + margin));
}
