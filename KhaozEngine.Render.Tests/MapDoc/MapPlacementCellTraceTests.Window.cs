using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Tests.MapDoc.Scene;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed partial class MapPlacementCellTraceTests
{
    [Fact]
    public void PlacementWindowInventoryMatchesManagedCellsAndMemberOrder()
    {
        var rows = new List<string> { "map\twindow\tpolicy\tface-limit\tpeak\tscopes\tfaces\tresources\tstatus\tcapacity\tcells\tplacements\troofs\tdomains\troof-indexes\trefusal-ids" };
        foreach (string name in new[] { "cave", "rooms", "shore" })
        {
            string folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", "maps", name);
            var doc = MapDocumentFile.Load(Path.Combine(folder, "whole.json"));
            var assets = MapAssetClosure.Load(doc.NativeAssets, new MapDirectoryAssetSource(folder));
            using var documents = MapDocumentSource.OpenTiled(Path.Combine(folder, "tiled"), new() { VerifyTileHashes = true });
            var source = MapScenesWindow.Open(documents, assets);
            foreach (bool border in new[] { false, true })
            {
                long faces = Add(name, border, "cluster", source, Policy("tree", 30, []));
                Add(name, border, "ordinary", source, new([], 256));
                if (name == "cave" && !border)
                    Add(name, border, "cluster-faces", source, Policy("tree", 30, []), faceLimit: checked((int)faces - 1));
                if (name == "shore" && !border)
                {
                    Add(name, border, "cluster-budget", source, Policy("tree", 30, []), saturate: true);
                    Add(name, border, "cluster-animated-budget", source, Policy("tree", 30, []), saturate: true, animated: true);
                }
            }
        }
        string root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");
        var unionDoc = MapDocumentFile.Load(Path.Combine(root, "placement-cell-roof-union.json"));
        var unionAssets = MapAssetClosure.Load(unionDoc.NativeAssets, new PlacementUnionAssets(root));
        using var unionSource = MapDocumentSource.FromDocument(unionDoc);
        var unionScene = MapScenesWindow.Open(unionSource, unionAssets);
        Add("shore-union", true, "cluster", unionScene, Policy("tree", 30, []));
        Add("shore-union", true, "ordinary", unionScene, new([], 256));
        var twoLayers = new MapPlacementPolicy([
            new("props", new HashSet<string> { "tree" }, [], 0, 256, 30, 0, 0, true),
            new("landscape", new HashSet<string> { "ordinary-tree" }, [], 0, 256, 30, 0, 0, true)
        ], 256);
        using (var fixture = NativeSceneFixtures.Create("empty"))
        {
            var doc = fixture.Document;
            doc.NativeAssets = unionDoc.NativeAssets;
            doc.NumericIdHighWaterMark = 2;
            doc.Placements.Add(new() { Id = "fir", Kind = "cosmetic", NumericId = 1, AssetId = "tree", X = 2, Y = 4, Z = 1 });
            doc.Placements.Add(new() { Id = "oak", Kind = "cosmetic", NumericId = 2, AssetId = "ordinary-tree", X = 3, Y = 5, Z = 1 });
            foreach (var variant in new[] { "shore-two-layers", "shore-moved-member" })
            {
                if (variant == "shore-moved-member") doc.Placements[0].X += .25f;
                if (Environment.GetEnvironmentVariable("KE_MAP_SPACES_UPDATE") is { } directory)
                    MapDocumentFile.Save(doc, Path.Combine(directory, "placement-cell-" + variant + ".json"));
                using var documents = MapDocumentSource.FromDocument(doc);
                Add(variant, false, "cluster-two", MapScenesWindow.Open(documents, unionAssets), twoLayers);
            }
        }
        Compare("placement-cell-windows.tsv", rows);

        long Add(string name, bool border, string label, MapSceneSource source, MapPlacementPolicy policy,
            bool saturate = false, int? faceLimit = null, bool animated = false)
        {
            var allowance = faceLimit.HasValue ? source.Data.Limits with { MaxPreparedFaces = faceLimit.Value } : source.Data.Limits;
            var admission = new MapSceneAdmission(allowance);
            var scope = border ? MapScenesWindow.Border(name) : MapScenesWindow.Full;
            var window = MapScenesWindow.Require(name, MapSceneAcquisition.Run(source, scope, saturate ? null : admission));
            using var release = window.PreparationOwnership;
            var routingResult = MapPlacementRouting.Create(window, policy, animated ? new HashSet<string> { "tree" } : []);
            using var active = admission.Enter();
            using var workspace = saturate ? admission.Workspace() : null;
            workspace?.Reserve(allowance.MaxPreparedBytes);
            string Counts() => FormattableString.Invariant(
                $"{name}\t{(border ? "border" : "full")}\t{label}\t{allowance.MaxPreparedFaces}\t{admission.PeakBytes}\t{admission.PatchScopes}\t{admission.PreparedFaces}\t{admission.AdmittedResources.Count}\t");
            if (routingResult.Routing is not { } routing)
            {
                rows.Add(Counts() + FormattableString.Invariant($"{routingResult.Status}\t-\t-\t-\t-\t-\t-\t{(animated ? "props,tree" : "-")}"));
                return admission.PreparedFaces;
            }
            try
            {
                using var cells = MapPlacementCellInventory.Capture(window, routing);
                var ordinary = window.Placements.Where(p => routing.Entries[p.PlacementId] == MapPlacementRoute.Ordinary);
                if (name == "shore-union" && label == "cluster")
                {
                    Assert.DoesNotContain(window.CapturedBuildingIntent.Roofs, r => r.Id == "door");
                    Assert.Equal(MapPlacementRoute.Ordinary, routing.Entries["door"]);
                    Assert.Contains(cells.Cells, c => c.RoofIds.Contains("door"));
                }
                var primaryRoofs = ordinary.Any(p => window.CapturedBuildingIntent.Roofs.Any(r => r.Id == p.PlacementId))
                    ? Assert.IsType<MapRoofEvaluationBuffer>(MapRoofEvaluationBuffer.Prepare(window, admission).Buffer)
                    : null;
                using var releasePrimary = primaryRoofs?.PreparationOwnership;
                var selected = ordinary.Select(p => (Placement: p, Roofs: primaryRoofs))
                    .Concat(cells.Cells.SelectMany(c => c.Members.Select(p => (Placement: p, Roofs: c.RoofEvaluation))));
                if (label == "cluster-two")
                    Assert.Equal(new[] { "landscape", "props" }, cells.Cells.Select(c => c.Key.LayerId));
                var roofs = window.CapturedBuildingIntent.Roofs.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
                roofs.UnionWith(cells.Cells.SelectMany(c => c.RoofIds));
                string placements = string.Join(',', selected.Select(p => p.Placement.PlacementId).DefaultIfEmpty("-"));
                string roofIds = string.Join(',', selected.Select(p => p.Placement.PlacementId).Where(roofs.Contains).DefaultIfEmpty("-"));
                string summaries = string.Join(';', cells.Cells.Select(c => FormattableString.Invariant(
                    $"{c.Key.LayerId}/{c.Key.X}/{c.Key.Z}/{c.Key.Plane}/{c.Key.Cohort}:{string.Join(',', c.Members.Select(p => p.PlacementId))}"))
                    .DefaultIfEmpty("-"));
                string domains = string.Join(';', cells.Cells.Select(c =>
                {
                    long lowest = c.Members.Min(p => checked((long)Math.Floor(NativeMapPlacements.Pose(c.Scene, p).Y)));
                    var (anchor, area) = MapPlacementCells.Domain(c.Key, window.Source.Data.TileSize, lowest);
                    return FormattableString.Invariant($"{anchor.X},{anchor.Y},{anchor.Z},{Bits(area.MinX)},{Bits(area.MinZ)},{Bits(area.MaxX)},{Bits(area.MaxZ)}");
                }).DefaultIfEmpty("-"));
                string indices = string.Join(',', selected.Select(p => WindowRoofIndex(p.Placement.PlacementId, p.Roofs)).DefaultIfEmpty("-"));
                rows.Add(Counts() + FormattableString.Invariant($"CompleteForScope\t-\t{summaries}\t{placements}\t{roofIds}\t{domains}\t{indices}\t-"));
            }
            catch (MapSceneSourceException error)
            {
                rows.Add(Counts() + FormattableString.Invariant($"{error.Status}\t{WindowCapacity(error.Capacity)}\t-\t-\t-\t-\t-\t-"));
            }
            catch (MapSceneCapacityException error)
            {
                rows.Add(Counts() + FormattableString.Invariant($"CapacityExceeded\t{WindowCapacity(error.Capacity)}\t-\t-\t-\t-\t-\t-"));
            }
            return admission.PreparedFaces;
        }
    }

    static string WindowRoofIndex(string placement, MapRoofEvaluationBuffer? buffer)
    {
        if (buffer is not null)
            for (int i = 0; i < buffer.Roofs.Count; i++)
                if (buffer.Roofs[i].RoofPlacementId == placement)
                    return FormattableString.Invariant($"{i}");
        return "-";
    }

    static string WindowCapacity(MapSceneCapacity? capacity) => capacity is null
        ? "-"
        : FormattableString.Invariant($"{capacity.LimitName},{capacity.Requested},{capacity.Allowance}");

    sealed class PlacementUnionAssets(string root) : IMapAssetSource
    {
        readonly MapDirectoryAssetSource _shore = new(Path.Combine(root, "maps", "shore"));
        readonly MapDirectoryAssetSource _union = new(Path.Combine(root, "placement-cell-union"));

        public ReadOnlyMemory<byte> Read(MapAssetRef reference) =>
            (reference.Id.StartsWith("placement-union-", StringComparison.Ordinal) ? _union : _shore).Read(reference);
    }
}
