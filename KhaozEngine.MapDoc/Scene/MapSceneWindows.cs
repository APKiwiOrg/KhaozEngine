using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Scene;

/// <summary>The windows that a scene opens over its ground. It reads whole what they find before it opens the first.</summary>
internal sealed class MapSceneWindows(MapSceneData data, bool placed)
{
    readonly List<MapExactRect> _windows = [];

    /// <summary>True when the first window holds all of <paramref name="window"/>, which then finds nothing more.</summary>
    internal bool InMain(MapSurfaceScope window) => _windows[0].Contains(window.WorldRectangle());

    /// <summary>Takes in a window and gives the box in which the index knows all that it finds, with the rule that tells it from the rest.
    /// Windows of plants are placed: they search the patches of the scene, and not the map.</summary>
    internal (MapBox3 Box, Func<MapSceneResourceKey, bool> Finds) Open(MapSurfaceScope window)
    {
        var rect = window.WorldRectangle();
        _windows.Add(rect);
        var own = Box(0);
        if (placed) return (own, Ground);
        var cells = new Dictionary<string, MapCellRect>(StringComparer.Ordinal);
        // The search looks up to two cells beside the window, on a turned floor in the box of the turned window, and a float can miss by less than a metre.
        double half = data.PosedFloors ? Math.Max(own.MaxX - own.MinX, own.MaxZ - own.MinZ) / 2 : 0;
        return (Box(1 + 3 * data.WidestCell + half), key => Ground(key) && (MapSceneSpatialIndex.Touches(own, data.MetadataByKey[key].Bounds!.Value) || Searched(key)));

        MapBox3 Box(double more) => new(rect.MinX.ToDouble() - more, double.NegativeInfinity, rect.MinZ.ToDouble() - more,
            rect.MaxX.ToDouble() + more, double.PositiveInfinity, rect.MaxZ.ToDouble() + more);
        bool Searched(MapSceneResourceKey key)
        {
            if (!data.NativePatches.TryGetValue(key, out var patch)) return false;
            string id = patch.Key.SurfaceId;
            if (!cells.TryGetValue(id, out var near))
                cells.Add(id, near = MapSurfaceRanges.Cells(MapComposedSurfaceSource.NativeScope(window, Pose(MapPrefabChildKind.Surface, id)).WorldRectangle(), data.NativeRefs[id].Frame));
            return patch.Cells.Overlaps(near);
        }
    }

    static bool Ground(MapSceneResourceKey key) => key.Kind is "Surface" or "Record" or "Patch";

    /// <summary>True when a patch that the scene has read for some of its records counts for a window as a whole.</summary>
    internal bool Reach(MapSurfacePatch patch) => patch.Records.OfType<MapPrismDomain>().Any(LiesOver) || placed &&
        Touch(MapEffectiveGeometry.Bounds(data.NativeRefs[patch.Key.SurfaceId].Frame, Kernel(MapPrefabChildKind.Surface, patch.Key.SurfaceId), patch));

    // A ring can reach over ground of the scene where no patch lies.
    bool LiesOver(MapPrismDomain ring) =>
        MapEffectiveGeometry.Outline(Kernel(MapPrefabChildKind.Record, ring.Id), ring).ToArray() is { Length: > 0 } outline && Touch(MapEffectiveGeometry.Bounds(outline));
    bool Touch(MapExactRect ground) => _windows.Exists(window => window.Touches(ground));
    MapEffectiveTransform? Pose(MapPrefabChildKind kind, string id) => data.NativePoseByKey.GetValueOrDefault((kind, id))?.Transform;
    MapResourceTransform? Kernel(MapPrefabChildKind kind, string id) => Pose(kind, id) is { } pose ? new(pose) : null;
}
