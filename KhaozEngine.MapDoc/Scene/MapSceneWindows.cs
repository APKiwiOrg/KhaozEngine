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
    List<int>? _windowsWithoutPaint;
    List<MapExactRect>? _paintOnlyWindows;
    bool _mainPaint;

    internal IEnumerable<MapExactRect> PaintRectangles
    {
        get
        {
            int start = _mainPaint ? 0 : 1;
            for (int i = start; i < _windows.Count; i++)
                if (_windowsWithoutPaint is null || _windowsWithoutPaint.BinarySearch(i) < 0)
                    yield return _windows[i];
            if (_paintOnlyWindows is { } paintOnly)
                foreach (var window in paintOnly) yield return window;
        }
    }

    internal bool MainIncludesPaint => _mainPaint;
    internal void OpenForPaint(MapSurfaceScope window) => (_paintOnlyWindows ??= []).Add(window.WorldRectangle());

    /// <summary>True when the main window covers the seat's ground.</summary>

    internal IReadOnlyList<MapExactRect> Places => _windows;
    internal bool InMain(MapSurfaceScope window) => _windows[0].Contains(window.WorldRectangle());

    /// <summary>Takes in a window and gives the box in which the index knows all that it finds, with the rule that tells it from the rest.
    /// Windows of plants are placed: they search the patches of the scene, and not the map.</summary>
    internal (MapBox3 Box, Func<MapSceneResourceKey, bool> Finds) Open(MapSurfaceScope window)
    {
        var rect = window.WorldRectangle();
        bool paint = window.Roles.Contains(MapSurfaceRole.PaintOverride);
        if (_windows.Count == 0) _mainPaint = paint;
        else if (!paint)
        {
            MapSceneAdmission.Current?.ReserveBytes(16);
            (_windowsWithoutPaint ??= []).Add(_windows.Count);
        }
        _windows.Add(rect);
        var own = Box(0);
        if (placed) return (own, Ground);
        double half = data.PosedFloors ? Math.Max(own.MaxX - own.MinX, own.MaxZ - own.MinZ) / 2 : 0;
        // Only the last floor is remembered, because nobody would pay for a table of all floors beside the window.
        string? floor = null;
        MapCellRect near = default;
        // A double loses metres there when the place of a turned floor is taken from it.
        double far = Math.Max(Math.Max(Math.Abs(own.MinX), Math.Abs(own.MaxX)), Math.Max(Math.Abs(own.MinZ), Math.Abs(own.MaxZ))), lost = far / (1L << 48);
        var wide = Box(data.SearchReach + half + (lost > 1 ? lost : 0));
        wide = new(Math.BitDecrement(wide.MinX), wide.MinY, Math.BitDecrement(wide.MinZ), Math.BitIncrement(wide.MaxX), wide.MaxY, Math.BitIncrement(wide.MaxZ));
        return (wide, key => Ground(key) && (MapSceneSpatialIndex.Touches(own, data.MetadataByKey[key].Bounds!.Value) || Searched(key)));

        MapBox3 Box(double more) => new(rect.MinX.ToDouble() - more, double.NegativeInfinity, rect.MinZ.ToDouble() - more,
            rect.MaxX.ToDouble() + more, double.PositiveInfinity, rect.MaxZ.ToDouble() + more);
        bool Searched(MapSceneResourceKey key)
        {
            if (!data.NativePatches.TryGetValue(key, out var patch)) return false;
            string id = patch.Key.SurfaceId;
            if (id != floor)
                (floor, near) = (id, MapSurfaceRanges.Cells(MapComposedSurfaceSource.NativeScope(window, Pose(MapPrefabChildKind.Surface, id)).WorldRectangle(), data.NativeRefs[id].Frame));
            return patch.Cells.Overlaps(near);
        }
    }

    static bool Ground(MapSceneResourceKey key) => key.Kind is "Surface" or "Record" or "Patch";

    /// <summary>True when a window that searches the patches of the scene finds this one.</summary>
    internal bool Meets(MapSurfacePatch patch) => placed &&
        Touch(MapEffectiveGeometry.Bounds(data.NativeRefs[patch.Key.SurfaceId].Frame, Kernel(MapPrefabChildKind.Surface, patch.Key.SurfaceId), patch));

    /// <summary>The records at their real place. One can lie over a window where no patch does, and the index of the map knows its place without the pose of its floor.</summary>
    internal MapRecordShapes Shapes(MapSurfaceSet read) => new(Frame, Kernel, new MapStoredRecords(read).Find, read.Patches.ContainsKey);

    internal MapLatticeFrame Frame(string id) => data.NativeRefs.TryGetValue(id, out MapSurfaceRef? surface) ? surface.Frame
        : throw new MapDocumentException(MapDocumentRefusal.ReferenceMissing, "required surface is undeclared: " + id) { SurfaceId = id, FieldPath = "Surface" };
    internal bool Touch(MapExactRect ground) => _windows.Exists(window => window.Touches(ground));
    MapEffectiveTransform? Pose(MapPrefabChildKind kind, string id) => data.NativePoseByKey.GetValueOrDefault((kind, id))?.Transform;
    internal MapResourceTransform? Kernel(MapPrefabChildKind kind, string id) => Pose(kind, id) is { } pose ? new(pose) : null;
}
