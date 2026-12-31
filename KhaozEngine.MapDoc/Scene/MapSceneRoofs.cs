using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Prefabs;

namespace KhaozEngine.MapDoc.Scene;

/// <summary>Which objects are roofs: those that the map or any standing building names, whatever a window sees of them.</summary>
internal sealed class MapSceneRoofs
{
    internal const long NameBytes = 64;
    readonly HashSet<string> _roofs = new(StringComparer.Ordinal);
    readonly HashSet<string> _missing = new(StringComparer.Ordinal);

    internal bool IsRoof(string placementId) => _roofs.Contains(placementId);

    /// <summary>A name without an object anywhere in the map. The scene of the building that uses it refuses.</summary>
    internal bool IsMissing(string name) => _missing.Contains(name);

    internal void Name(IReadOnlyList<MapPrefabReference> names, MapSceneScan scan)
    {
        foreach (var name in names)
        {
            if (_roofs.Contains(name.Id)) continue;
            scan.RetainBytes(NameBytes);
            _roofs.Add(name.Id);
        }
    }

    /// <summary>Keeps the names of standing objects. The name of an object that went with its building counts for nothing.</summary>
    internal void Finish(MapPrefabSet? prefabs, Func<string, bool> stands)
    {
        _missing.UnionWith(_roofs.Where(name => !stands(name)));
        if (_missing.Count == 0) return;
        _roofs.ExceptWith(_missing);
        _missing.ExceptWith(Gone(prefabs));
    }

    /// <summary>The world IDs of placements whose building, binding or transfer has retired.</summary>
    internal static IEnumerable<string> Gone(MapPrefabSet? prefabs) =>
        (prefabs?.Instances ?? []).SelectMany(instance => instance.Bindings.Entries
            .Where(binding => binding.Child.Kind == MapPrefabChildKind.Placement && (instance.Removed || binding.Removed)).Select(binding => binding.WorldId))
            .Concat((prefabs?.Transfers ?? []).Where(t => t.Retired && t.Binding.Child.Kind == MapPrefabChildKind.Placement).Select(t => t.Binding.WorldId));
}
