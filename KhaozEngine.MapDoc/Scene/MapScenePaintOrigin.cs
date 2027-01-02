using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Scene;

internal sealed class MapScenePaintOrigin(MapEffectiveResolutionInput authored, MapAssetClosure assets)
{
    readonly MapPrefabInstance? _instance = authored.Prefabs?.Instances.SingleOrDefault();
    Dictionary<(MapPrefabChildKind Kind, string Id), MapPrefabChildKey>? _bindings;
    Dictionary<MapPrefabChildKey, MapPrefabChild>? _definitions;

    internal IReadOnlyList<MapSurfacePatch> Patches(MapPrefabSurfaceChild surface)
    {
        if (_instance is null)
            throw new MapSceneSourceException(MapSceneStatus.Invalid, $"Paint geometry has no prefab: {surface.Surface.Id}.");
        _bindings ??= _instance.Bindings.Entries.Where(binding => !binding.Removed)
            .ToDictionary(binding => (binding.Child.Kind, binding.WorldId), binding => binding.Child);
        if (_definitions is null)
        {
            _definitions = assets.BorrowPrefab(_instance.ResourceId).Children.ToDictionary(child => child.Key);
            foreach (var change in _instance.Overrides)
                switch (change)
                {
                    case MapPrefabReplaceOverride replace: _definitions[change.Child] = replace.Value; break;
                    case MapPrefabAddOverride add: _definitions[change.Child] = add.Value; break;
                }
        }
        if (_bindings.TryGetValue((MapPrefabChildKind.Surface, surface.Surface.Id), out var key) &&
            _definitions.TryGetValue(key, out var child) && child is MapPrefabSurfaceChild original)
            return original.Patches;
        throw new MapSceneSourceException(MapSceneStatus.Invalid, $"Paint geometry has no source: {surface.Surface.Id}.");
    }
}
