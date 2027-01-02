using System;
using System.Collections.Generic;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Storage;

/// <summary>Finds records by their names. It sorts the names of a patch only when somebody asks for one.</summary>
internal sealed class MapStoredRecords(MapSurfaceSet patches)
{
    readonly Dictionary<MapPatchKey, Dictionary<string, MapTopologyRecord>> _names = [];

    internal MapTopologyRecord? Find(MapRecordRef reference)
    {
        if (_names.TryGetValue(reference.Anchor, out var names)) return names.GetValueOrDefault(reference.Id);
        if (!patches.Patches.TryGetValue(reference.Anchor, out MapSurfacePatch? patch)) return null;
        Scene.MapSceneAdmission.Current?.ReserveBytes(checked(96L + 64L * patch.Records.Count));
        _names.Add(reference.Anchor, names = new(patch.Records.Count, StringComparer.Ordinal));
        foreach (MapTopologyRecord record in patch.Records) names.TryAdd(record.Id, record);
        return names.GetValueOrDefault(reference.Id);
    }
}
