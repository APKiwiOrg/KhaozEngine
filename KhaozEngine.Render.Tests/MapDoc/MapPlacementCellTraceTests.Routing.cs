using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed partial class MapPlacementCellTraceTests
{
    [Fact]
    public void PlacementRoutingMatchesTheManagedPartition()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", "maps", "shore");
        var doc = MapDocumentFile.Load(Path.Combine(folder, "whole.json"));
        var assets = MapAssetClosure.Load(doc.NativeAssets, new MapDirectoryAssetSource(folder));
        using var original = MapDocumentSource.FromDocument(doc);
        var roofs = MapScenesWindow.Require("shore", MapScenesWindow.Open(original, assets).Acquire(MapScenesWindow.Full));
        using var releaseRoofs = roofs.PreparationOwnership;
        Assert.NotEmpty(roofs.CapturedBuildingIntent.Roofs);
        string asset = roofs.Placements.First(p => roofs.CapturedBuildingIntent.Roofs.Any(r => r.Id == p.PlacementId)).AssetId;
        var originalIntent = doc.BuildingIntent!;
        doc.BuildingIntent = new MapBuildingIntent(originalIntent.PayloadVersion, [], [], originalIntent.Lights, originalIntent.Markers)
        { Storeys = originalIntent.Storeys };
        if (Environment.GetEnvironmentVariable("KE_MAP_SPACES_UPDATE") is { } directory)
            MapDocumentFile.Save(doc, Path.Combine(directory, "placement-cell-routing-open.json"));
        using var edited = MapDocumentSource.FromDocument(doc);
        var open = MapScenesWindow.Require("shore", MapScenesWindow.Open(edited, assets).Acquire(MapScenesWindow.Full));
        using var releaseOpen = open.PreparationOwnership;
        var rows = new List<string> { "case\tasset\tstatus\troutes" };

        Add("ordinary", roofs, new([], 256), []);
        Add("cluster", roofs, Policy(asset, 30, []), []);
        Add("animated-roof", roofs, new([], 256), [asset]);
        Add("animated", open, new([], 256), [asset]);
        Add("animated-unclustered-layer", open, Policy(asset, 0, []), [asset]);
        Add("animated-cluster", open, Policy(asset, 30, []), [asset]);
        Add("unknown-animated", open, new([], 256), ["absent-asset"]);
        Add("blank-animated", open, new([], 256), ["\u2003"]);
        Add("unknown-layer-asset", roofs, Policy("absent-asset", 30, []), []);
        int lods = assets.GetAsset(asset).LodResourceIds.Count;
        Add("lod-count", roofs, Policy(asset, 30, Enumerable.Range(1, lods + 1).Select(i => (float)i).ToArray()), []);
        Compare("placement-cell-routing.tsv", rows);

        void Add(string label, MapScopedScene scene, MapPlacementPolicy policy, string[] animated)
        {
            var result = MapPlacementRouting.Create(scene, policy, animated.ToHashSet(StringComparer.Ordinal));
            string routes = result.Routing is { } accepted
                ? string.Join(',', scene.Placements.Select(p => p.PlacementId + "/" + accepted.Entries[p.PlacementId]))
                : result.RoofPlacementId is { } roof ? $"{roof}/{result.RoofAssetId}" : "-";
            rows.Add(FormattableString.Invariant($"{label}\t{asset}\t{result.Status}\t{routes}"));
        }
    }

    static MapPlacementPolicy Policy(string asset, float distance, IReadOnlyList<float> lods) =>
        new([new MapPlacementLayer("props", new HashSet<string>(StringComparer.Ordinal) { asset }, lods, 0, 256, distance,
            0, 0, true)], 256);
}
