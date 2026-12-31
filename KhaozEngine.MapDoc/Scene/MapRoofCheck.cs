using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Prefabs;

namespace KhaozEngine.MapDoc.Scene;

/// <summary>Why no window can draw an object as the roof that its map names.</summary>
public enum MapRoofFault { Animated, Missing }

/// <summary>A roof name that fails. The building is null when the map itself gives the name.</summary>
public sealed record MapRoofFinding(MapRoofFault Fault, string? BuildingId, string PlacementId, string? AssetId)
{
    public string Message => (BuildingId is { } building ? $"The building '{Shown(building)}'" : "The map") + $" names '{Shown(PlacementId)}' as a roof, but " +
        (Fault == MapRoofFault.Animated ? $"its asset '{Shown(AssetId!)}' is animated, so every window with this object is refused."
            : "no such object exists" + (BuildingId is null ? "." : ", so every window with the building is refused."));

    /// <summary>A name as a message shows it, cut after 192 bytes in UTF-8 as in a native refusal.</summary>
    internal static string Shown(string name)
    {
        const int most = 192;
        if (Encoding.UTF8.GetByteCount(name) <= most) return name;
        int bytes = 0, length = 0;
        foreach (var rune in name.EnumerateRunes())
        {
            if ((bytes += rune.Utf8SequenceLength) > most) break;
            length += rune.Utf16SequenceLength;
        }
        return name[..length] + "...";
    }
}

/// <summary>Checks the roof names of a whole map for its author, before a player meets a refused window.</summary>
public static class MapRoofCheck
{
    /// <summary>Every bad roof name, those of the map first and then by building and object. Null skips the animated assets.</summary>
    public static IReadOnlyList<MapRoofFinding> Find(MapDocument document, MapAssetClosure assets, IReadOnlySet<string>? animatedAssetIds) =>
        Find(document, assets, Named(document, assets), animatedAssetIds);

    /// <summary>The asset of each named object, null for a name without one. A name whose object went with its building is left out.</summary>
    internal static IReadOnlyDictionary<string, string?> Named(MapDocument document, MapAssetClosure assets)
    {
        long count = Count(document, assets);
        int limit = new MapPrefabExpansionLimits().MaxReferenceEdges;
        if (count > limit)
            throw new MapDocumentException(MapDocumentRefusal.WorkCapacityExceeded, $"The map gives {count} roof names, and {limit} are allowed.")
            { DocumentId = document.Id, Budget = nameof(MapPrefabExpansionLimits.MaxReferenceEdges), ActualCount = count, Limit = limit, Operation = nameof(MapRoofCheck) };
        var objects = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (_, name) in Names(document, assets)) objects.TryAdd(name, null);
        if (objects.Count == 0) return objects;
        foreach (var placement in Placements(document))
            if (objects.ContainsKey(placement.Id)) objects[placement.Id] = placement.AssetId ?? "";
        foreach (var building in Standing(document)) Locate(building, assets, objects);
        foreach (string gone in MapSceneRoofs.Gone(document.Prefabs))
            if (objects.TryGetValue(gone, out var asset) && asset is null) objects.Remove(gone);
        return objects;
    }

    internal static IReadOnlyList<MapRoofFinding> Find(MapDocument document, MapAssetClosure assets, IReadOnlyDictionary<string, string?> objects, IReadOnlySet<string>? animatedAssetIds)
    {
        // The routing compares ordinal, whatever the set of the caller does.
        var animated = new HashSet<string>(animatedAssetIds ?? new HashSet<string>(), StringComparer.Ordinal);
        if (objects.Values.All(asset => asset is not null && !animated.Contains(asset))) return [];
        return Array.AsReadOnly(Names(document, assets).Where(name => objects.TryGetValue(name.Id, out var asset) && (asset is null || animated.Contains(asset)))
            .Select(name => new MapRoofFinding(objects[name.Id] is null ? MapRoofFault.Missing : MapRoofFault.Animated, name.Building, name.Id, objects[name.Id]))
            .Distinct().OrderBy(f => f.BuildingId, StringComparer.Ordinal).ThenBy(f => f.PlacementId, StringComparer.Ordinal).ToArray());
    }

    /// <summary>How many roof names the map and its standing buildings give, a shared list once for each building.</summary>
    static long Count(MapDocument document, MapAssetClosure assets) =>
        (document.BuildingIntent?.Roofs.Count ?? 0) + Standing(document).Sum(building => (long)assets.BorrowPrefab(building.ResourceId).Roofs.Count);

    internal static IEnumerable<MapPrefabInstance> Standing(MapDocument document) => (document.Prefabs?.Instances ?? []).Where(building => !building.Removed);

    static IEnumerable<(string? Building, string Id)> Names(MapDocument document, MapAssetClosure assets)
    {
        foreach (var roof in document.BuildingIntent?.Roofs ?? []) yield return (null, roof.Id);
        foreach (var building in Standing(document))
        {
            var roofs = assets.BorrowPrefab(building.ResourceId).Roofs;
            foreach (var roof in roofs)
                if (roof.Scope == MapPrefabReferenceScope.World) yield return (building.Id, roof.Id);
            if (roofs.All(roof => roof.Scope == MapPrefabReferenceScope.World)) continue;
            var worlds = building.Bindings.Entries.Where(binding => !binding.Removed).ToLookup(binding => binding.Child, binding => binding.WorldId);
            var removed = building.Overrides.Count == 0 ? null : Reconcile(building, assets).Removed;
            foreach (var roof in roofs)
                if (roof.Scope == MapPrefabReferenceScope.Local && new MapPrefabChildKey(roof.Kind, roof.Id) is var child && removed?.Contains(child) != true)
                    yield return (building.Id, worlds[child].FirstOrDefault() ?? roof.Id);
        }
    }

    static void Locate(MapPrefabInstance building, MapAssetClosure assets, Dictionary<string, string?> objects)
    {
        Dictionary<MapPrefabChildKey, string>? standing = null;
        foreach (var binding in building.Bindings.Entries)
        {
            if (binding.Removed || binding.Child.Kind != MapPrefabChildKind.Placement || !objects.ContainsKey(binding.WorldId)) continue;
            standing ??= Children(building, assets).ToDictionary(child => child.Key, child => child.Value.AssetId ?? "");
            if (standing.TryGetValue(binding.Child, out var asset)) objects[binding.WorldId] = asset;
        }
    }

    static IEnumerable<MapPrefabPlacementChild> Children(MapPrefabInstance building, MapAssetClosure assets)
    {
        if (building.Overrides.Count == 0) return assets.BorrowPrefab(building.ResourceId).Children.OfType<MapPrefabPlacementChild>();
        var reconciled = Reconcile(building, assets);
        return reconciled.EffectiveAsset.Children.OfType<MapPrefabPlacementChild>().Where(child => !reconciled.Removed.Contains(child.Key));
    }

    static MapPrefabReconciledAsset Reconcile(MapPrefabInstance building, MapAssetClosure assets)
    {
        var prefab = assets.BorrowPrefab(building.ResourceId);
        return MapPrefabMaterializationOverrides.Reconcile(prefab, building.Overrides, MapPrefabReuse.ForVerifiedAsset(prefab, building.Overrides));
    }

    /// <summary>The placements of the document, those of tiles that are not loaded straight from their files.</summary>
    static IEnumerable<MapPlacement> Placements(MapDocument document)
    {
        foreach (var placement in document.Placements) yield return placement;
        if (document.Tiles is not { IsPartial: true, SourceDirectory: { } directory } tiles) yield break;
        using var stored = MapDocumentSource.OpenTiled(directory);
        foreach (var tile in tiles.Entries.Where(tile => !tile.Loaded))
            foreach (var placement in MapSceneMetadataReader.Read(stored, tile, new(new()))) yield return placement;
    }
}
