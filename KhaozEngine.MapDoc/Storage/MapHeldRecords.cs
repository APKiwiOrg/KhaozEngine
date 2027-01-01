using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Storage;

/// <summary>Which records of the patches in a set count. A patch that was read for one record is whole, and only some of its records count.</summary>
internal sealed class MapHeldRecords
{
    readonly Dictionary<MapPatchKey, HashSet<string>> _some = [];

    internal long Bytes => _some.Values.Sum(ids => 128L + 48L * ids.Count);
    /// <summary>False while no window has held all records of the patch.</summary>
    internal bool AllOf(MapPatchKey key) => !_some.ContainsKey(key);
    internal bool Holds(MapPatchKey key, string id) => !_some.TryGetValue(key, out var ids) || ids.Contains(id);

    /// <summary>Takes in what a window holds of a patch and returns the bytes that this adds. <paramref name="known"/> tells that an earlier window has read it.</summary>
    internal long Add(MapScopedSurfaces view, MapPatchKey key, bool known)
    {
        long before = Bytes;
        if (view.Meets(key)) _some.Remove(key);
        else if (!known || !AllOf(key))
        {
            if (!_some.TryGetValue(key, out var ids)) _some.Add(key, ids = new(StringComparer.Ordinal));
            ids.UnionWith(view.BorrowRecordsIn(key).Select(r => r.Id));
        }
        return Math.Max(0, Bytes - before);
    }
}
