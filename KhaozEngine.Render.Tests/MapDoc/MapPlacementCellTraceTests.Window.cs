using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed partial class MapPlacementCellTraceTests
{
    [Fact]
    public void PlacementWindowInventoryMatchesManagedCellsAndMemberOrder()
    {
        var rows = new List<string> { "map\twindow\tpolicy\tstatus\tcapacity\tcells\tplacements\troofs" };
        foreach (string name in new[] { "cave", "rooms", "shore" })
        {
            string folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", "maps", name);
            var doc = MapDocumentFile.Load(Path.Combine(folder, "whole.json"));
            var assets = MapAssetClosure.Load(doc.NativeAssets, new MapDirectoryAssetSource(folder));
            using var documents = MapDocumentSource.OpenTiled(Path.Combine(folder, "tiled"), new() { VerifyTileHashes = true });
            var source = MapScenesWindow.Open(documents, assets);
            foreach (bool border in new[] { false, true })
            {
                var window = MapScenesWindow.Require(name, source.Acquire(border ? MapScenesWindow.Border(name) : MapScenesWindow.Full));
                using var release = window.PreparationOwnership;
                Add(name, border, "cluster", window, Policy("tree", 30, []));
                Add(name, border, "ordinary", window, new([], 256));
                if (name == "shore" && !border)
                    Add(name, border, "cluster-budget", window, Policy("tree", 30, []), saturate: true);
            }
        }
        string root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");
        var unionDoc = MapDocumentFile.Load(Path.Combine(root, "placement-cell-roof-union.json"));
        var unionAssets = MapAssetClosure.Load(unionDoc.NativeAssets, new MapDirectoryAssetSource(Path.Combine(root, "maps", "shore")));
        using var unionSource = MapDocumentSource.FromDocument(unionDoc);
        var narrow = MapScenesWindow.Require("shore-union", MapScenesWindow.Open(unionSource, unionAssets)
            .Acquire(MapScenesWindow.Border("shore")));
        using var releaseNarrow = narrow.PreparationOwnership;
        Assert.DoesNotContain(narrow.CapturedBuildingIntent.Roofs, r => r.Id == "door");
        Add("shore-union", true, "cluster", narrow, Policy("tree", 30, []));
        Compare("placement-cell-windows.tsv", rows);

        void Add(string name, bool border, string label, MapScopedScene window, MapPlacementPolicy policy, bool saturate = false)
        {
            var routingResult = MapPlacementRouting.Create(window, policy, new HashSet<string>());
            var routing = Assert.IsType<MapPlacementRouting>(routingResult.Routing);
            var limits = window.Source.Data.Limits;
            var admission = saturate ? new MapSceneAdmission(limits) : null;
            using var active = admission?.Enter();
            using var workspace = admission?.Workspace();
            workspace?.Reserve(limits.MaxPreparedBytes);
            string prefix = FormattableString.Invariant($"{name}\t{(border ? "border" : "full")}\t{label}\t");
            try
            {
                using var cells = MapPlacementCellInventory.Capture(window, routing);
                var ordinary = window.Placements.Where(p => routing.Entries[p.PlacementId] == MapPlacementRoute.Ordinary);
                if (name == "shore-union")
                {
                    Assert.Equal(MapPlacementRoute.Ordinary, routing.Entries["door"]);
                    Assert.Contains(cells.Cells, c => c.RoofIds.Contains("door"));
                }
                var selected = ordinary.Concat(cells.Cells.SelectMany(c => c.Members));
                var roofs = window.CapturedBuildingIntent.Roofs.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
                roofs.UnionWith(cells.Cells.SelectMany(c => c.RoofIds));
                string placements = string.Join(',', selected.Select(p => p.PlacementId).DefaultIfEmpty("-"));
                string roofIds = string.Join(',', selected.Select(p => p.PlacementId).Where(roofs.Contains).DefaultIfEmpty("-"));
                string summaries = string.Join(';', cells.Cells.Select(c => FormattableString.Invariant(
                    $"{c.Key.LayerId}/{c.Key.X}/{c.Key.Z}/{c.Key.Plane}/{c.Key.Cohort}:{string.Join(',', c.Members.Select(p => p.PlacementId))}"))
                    .DefaultIfEmpty("-"));
                rows.Add(prefix + FormattableString.Invariant($"CompleteForScope\t-\t{summaries}\t{placements}\t{roofIds}"));
            }
            catch (MapSceneSourceException error)
            {
                rows.Add(prefix + FormattableString.Invariant($"{error.Status}\t{WindowCapacity(error.Capacity)}\t-\t-\t-"));
            }
            catch (MapSceneCapacityException error)
            {
                rows.Add(prefix + FormattableString.Invariant($"CapacityExceeded\t{WindowCapacity(error.Capacity)}\t-\t-\t-"));
            }
        }
    }

    static string WindowCapacity(MapSceneCapacity? capacity) => capacity is null
        ? "-"
        : FormattableString.Invariant($"{capacity.LimitName},{capacity.Requested},{capacity.Allowance}");
}
