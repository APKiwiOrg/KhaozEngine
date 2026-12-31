using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Prefabs;

namespace KhaozEngine.MapDoc.Scene;

/// <summary>Why no window can draw an object as the roof that its map names.</summary>
public enum MapRoofFault { Animated, Missing }

/// <summary>A roof name that fails. The building is null when the map itself gives the name.</summary>
public sealed record MapRoofFinding(MapRoofFault Fault, string? BuildingId, string PlacementId, string? AssetId)
{
    public string Message => (BuildingId is { } building ? $"The building '{building}'" : "The map") + $" names '{PlacementId}' as a roof, but " +
        (Fault == MapRoofFault.Animated ? $"its asset '{AssetId}' is animated, so every window with this object is refused."
            : "no such object exists, so every window with the building is refused.");
}

/// <summary>Checks the roof names of a whole map for its author, before a player meets a refused window.</summary>
public static class MapRoofCheck
{
    /// <summary>Every bad roof name, those of the map first and then by building and object. Null skips the animated assets.</summary>
    public static IReadOnlyList<MapRoofFinding> Find(MapSceneSource source, IReadOnlySet<string>? animatedAssetIds)
    {
        ArgumentNullException.ThrowIfNull(source);
        var data = source.Data;
        var assets = new Dictionary<string, string?>(StringComparer.Ordinal);
        var names = data.Roofs.Select(roof => (Building: (string?)null, roof.Id)).ToHashSet();
        foreach (var owner in data.Owners.Values)
        {
            foreach (var placement in owner.Input.Placements) assets[placement.Id] = placement.AssetId;
            if (owner.Input.Prefabs is not { Instances: [var building] }) continue;
            var expanded = MapEffectiveResolutionKernel.Enumerate(owner.Input, data.Assets, metadataOnly: true);
            foreach (var child in expanded.Children.OfType<MapPrefabPlacementChild>()) assets[child.Value.Id] = child.Value.AssetId;
            names.UnionWith(expanded.Roofs.Select(roof => ((string?)building.Id, roof.Id)));
        }
        return Array.AsReadOnly(names.Select(Finding).OfType<MapRoofFinding>()
            .OrderBy(f => f.BuildingId, StringComparer.Ordinal).ThenBy(f => f.PlacementId, StringComparer.Ordinal).ToArray());

        MapRoofFinding? Finding((string? Building, string Id) name) =>
            data.MapRoofs.IsMissing(name.Id) ? new(MapRoofFault.Missing, name.Building, name.Id, null)
            : assets.GetValueOrDefault(name.Id) is { } asset && animatedAssetIds?.Contains(asset) == true
                ? new(MapRoofFault.Animated, name.Building, name.Id, asset) : null;
    }
}
