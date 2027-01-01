using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Scene;

/// <summary>Tells which of the patches that a scene has read for some of their records count for a window as a whole. <paramref name="read"/> grows while the scene reads.</summary>
internal sealed class MapSceneReached(MapSceneWindows windows, MapSurfaceSet read)
{
    // The walls and links of a patch that did not count, with the patches that they stand in and that were not here.
    readonly Dictionary<MapPatchKey, List<(MapTopologyRecord Record, MapPatchKey[] Elsewhere)>> _open = [];
    readonly SortedSet<MapPatchKey> _near = [];
    readonly MapRecordShapes _shapes = windows.Shapes(read);

    /// <summary>The next patch near a window that a wall or a link of a read patch stands in and that was not here.</summary>
    internal MapPatchKey? NextNear()
    {
        while (_near.Count != 0)
        {
            MapPatchKey key = _near.Min;
            _near.Remove(key);
            if (!read.Patches.ContainsKey(key)) return key;
        }
        return null;
    }

    internal bool Counts(MapSurfacePatch patch)
    {
        bool asked = _open.TryGetValue(patch.Key, out var open);
        if (!asked && windows.Meets(patch)) return true;
        IEnumerable<MapTopologyRecord> records = asked ? [.. open!.Where(Known).Select(o => o.Record)] : patch.Records.Where(r => !MapRecordShapes.CoversCellsOf(patch.Key, r));
        if (asked) open!.RemoveAll(Known);
        else _open.Add(patch.Key, open = []);
        foreach (MapTopologyRecord record in records)
            if (_shapes.LiesOver(record, windows.Touch)) return true;
            else if (_shapes.Elsewhere(record).ToArray() is { Length: > 0 } elsewhere)
            {
                MapSceneAdmission.Current?.ReserveBytes(checked(64L + 24L * elsewhere.Length));
                open!.Add((record, elsewhere));
                foreach (MapPatchKey key in elsewhere)
                    if (_shapes.IsNear(key, windows.Touch) && _near.Add(key)) MapSceneAdmission.Current?.ReserveBytes(64);
            }
        return false;

        bool Known((MapTopologyRecord Record, MapPatchKey[] Elsewhere) row) => Array.Exists(row.Elsewhere, read.Patches.ContainsKey);
    }
}
