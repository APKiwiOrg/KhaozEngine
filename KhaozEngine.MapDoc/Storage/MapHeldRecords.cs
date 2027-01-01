using System;
using System.Collections.Generic;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Storage;

/// <summary>Which records of the patches in a set count. A patch that was read for one record is whole, and only some of its records count.</summary>
internal sealed class MapHeldRecords
{
    const long ListBytes = 128, NameBytes = 32;

    sealed class Names
    {
        internal readonly HashSet<string> Ids = new(StringComparer.Ordinal);
        internal long Bytes;
    }

    readonly Dictionary<MapPatchKey, Names> _some = [];
    long _index, _names;

    /// <summary>What the lists take, with their spare room.</summary>
    internal long Bytes => _index + _names;
    /// <summary>False while no window has held all records of the patch.</summary>
    internal bool AllOf(MapPatchKey key) => !_some.ContainsKey(key);
    internal bool Holds(MapPatchKey key, string id) => !_some.TryGetValue(key, out var names) || names.Ids.Contains(id);

    /// <summary>Takes in what a window holds of a patch, and pays for the room before it takes it. <paramref name="known"/> tells that an earlier window has read the patch.</summary>
    internal void Add(MapScopedSurfaces view, MapPatchKey key, bool known, MapPreparationReservation workspace)
    {
        if (view.Meets(key))
        {
            if (_some.Remove(key, out var gone)) Pay(-ListBytes - gone.Bytes);
            return;
        }
        if (known && AllOf(key)) return;
        if (!_some.TryGetValue(key, out var names))
        {
            MapPreparationCollections.Dictionary(_some, workspace, ref _index);
            Pay(ListBytes);
            _some.Add(key, names = new());
        }
        foreach (var record in view.BorrowRecordsIn(key))
        {
            if (names.Ids.Contains(record.Id)) continue;
            long before = names.Bytes;
            MapPreparationCollections.Set(names.Ids, workspace, ref names.Bytes, NameBytes);
            _names += names.Bytes - before;
            names.Ids.Add(record.Id);
        }

        void Pay(long bytes)
        {
            if (bytes < 0) workspace.Release(-bytes);
            else workspace.Reserve(bytes);
            _names += bytes;
        }
    }
}
