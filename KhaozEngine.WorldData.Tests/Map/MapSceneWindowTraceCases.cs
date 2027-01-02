using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.Diagnostics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Tests.MapDoc.Prefabs;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed partial class MapSceneAcquisitionTraceTests
{
    [Fact]
    public void Generated_village_windows()
    {
        var trace = new StringBuilder();
        var village = PrefabFixtures.Village();
        VillageMap(trace, village.Document);
        using var source = MapDocumentSource.FromDocument(village.Document);
        var scene = MapScenesWindow.Open(source, village.Assets);
        var full = Scope(-8, -36, 44, 8);
        Assert.Equal(MapSceneStatus.WholeWorldComplete, Window(trace, "village", "all", scene, full).Status);
        string provider;
        System.Numerics.Vector3 seat;
        var annotations = scene.Acquire(full);
        try
        {
            var product = annotations.Scene!.Product;
            var ownSeat = Assert.Single(product.PlacementSupports, candidate => candidate.PlacementId == "a/item");
            provider = ownSeat.Support.Face!.Value.OwnerId;
            seat = Assert.Single(product.Placements, placement => placement.PlacementId == ownSeat.PlacementId).Transform.Position;
            var lamp = Assert.Single(annotations.Scene.EffectiveLights, light => light.Id == "canopy/lamp");
            float x = (float)lamp.Position.X.ToDouble(), z = (float)lamp.Position.Z.ToDouble();
            Window(trace, "village", "light-reach", scene, Scope(x, z - lamp.Radius + 0.25f, x, z - lamp.Radius + 0.5f)
                with { Channels = MapSceneChannels.Annotations });
            var corner = Assert.Single(product.WaterCorners).Value.MinBy(point => point.X);
            x = (float)corner.X.ToDouble();
            z = (float)corner.Z.ToDouble();
            Window(trace, "village", "water-reach", scene, Scope(x - 0.125f, z - 0.125f, x + 0.125f, z + 0.125f)
                with { Channels = MapSceneChannels.Water });
        }
        finally { annotations.Scene?.PreparationOwnership?.Dispose(); }

        for (int seed = 0; seed < 60; seed++)
        {
            var random = new MapGroundRandom(0x76696c6c616765UL, seed);
            float x = random.Below(96) / 2f - 4, z = random.Below(78) / 2f - 34;
            var scope = Scope(x, z, x + random.Below(14) / 2f, z + random.Below(14) / 2f);
            if (seed % 5 == 0) scope = scope with { Channels = (MapSceneChannels)(1 + random.Below((int)MapSceneChannels.All)) };
            if (seed % 7 == 0) scope = scope with { Surfaces = scope.Surfaces with { MinY = -1, MaxY = 7 } };
            if (seed % 11 == 0) scope = scope with { MotionPaddingMetres = random.Below(8) / 4.0 };
            Window(trace, "village", seed.ToString("D2", CultureInfo.InvariantCulture), scene, scope);
        }

        var set = village.Document.Prefabs!;
        var canopy = set.Instances.Single(instance => instance.Id == "canopy");
        var offset = seat - canopy.Transform.Position;
        var (sin, cos) = MathF.SinCos(canopy.Transform.YawRadians);
        var borrowed = new MapPrefabPlacementChild(new(MapPrefabChildKind.Placement, "borrowed-seat"), new MapPlacement
        {
            Id = "borrowed-seat", Kind = "item", AssetId = "item",
            X = (cos * offset.X - sin * offset.Z) / canopy.Transform.Scale,
            Z = (sin * offset.X + cos * offset.Z) / canopy.Transform.Scale,
            Y = null, Scale = 1,
            SupportBinding = new(MapSupportBindingKind.Surface, provider, null, null, null, null),
        })
        { References = [PrefabFixtures.Surf("/value/supportBinding/surfaceId", provider, MapPrefabReferenceScope.World)] };
        const string borrower = "canopy/borrowed-seat";
        var withSeat = canopy with
        {
            Bindings = new([.. canopy.Bindings.Entries, new(borrowed.Key, borrower, ++village.Document.NumericIdHighWaterMark, false)]),
            Overrides = [.. canopy.Overrides, new MapPrefabAddOverride(borrowed.Key, borrowed)],
        };
        village.Document.Prefabs = new(set.PayloadVersion, set.ExpansionVersion,
            set.Instances.Select(instance => instance.Id == canopy.Id ? withSeat : instance).ToArray(), set.Transfers);
        VillageMap(trace, village.Document);
        using (var withCrossSeat = MapDocumentSource.FromDocument(village.Document))
        {
            var cross = Window(trace, "village", "cross-building-seat", MapScenesWindow.Open(withCrossSeat, village.Assets), full);
            Assert.True(cross.Witness.CompleteForScope);
            var seated = Assert.Single(cross.Scene!.Product.PlacementSupports, row => row.PlacementId == borrower);
            Assert.Equal(provider, seated.Support.Face?.OwnerId);
        }

        var instances = set.Instances.Select(instance => instance.Id switch
        {
            "canopy" => instance with
            {
                Removed = true,
                Bindings = new(instance.Bindings.Entries.Select(binding => binding with { Removed = true }).ToArray())
            },
            "tower" => instance with
            {
                Bindings = new(instance.Bindings.Entries.Select(binding => binding.NumericId is null ? binding :
                    binding with { NumericId = ++village.Document.NumericIdHighWaterMark }).ToArray())
            },
            _ => instance,
        }).ToArray();
        village.Document.Prefabs = new(set.PayloadVersion, set.ExpansionVersion, instances, set.Transfers) { Attachments = set.Attachments };
        VillageMap(trace, village.Document);
        using var changed = MapDocumentSource.FromDocument(village.Document);
        Window(trace, "village", "removed-and-renumbered", MapScenesWindow.Open(changed, village.Assets), full);

        var attachment = PrefabFixtures.SupportWithEmbeddedRecord();
        var unpacked = MapPrefabEdits.Prepare(attachment.Document, attachment.Assets, new MapUnpackPrefab("a")).After;
        using var attachmentInput = MapDocumentSource.FromDocument(unpacked);
        var attached = Window(trace, "attachment", "all", MapScenesWindow.Open(attachmentInput, attachment.Assets), full);
        Assert.True(attached.Witness.CompleteForScope, string.Join('\n', attached.Findings));
        Assert.NotEmpty(attached.Scene!.Product.Attachments);

        var linked = PrefabFixtures.LinkedBuildings();
        using var linkedInput = MapDocumentSource.FromDocument(linked.Document);
        Window(trace, "linked-buildings", "all", MapScenesWindow.Open(linkedInput, linked.Assets), full);
        Compare("scene-windows-village.tsv", trace);
    }

    static void VillageMap(StringBuilder trace, MapDocument document) =>
        Row(trace, "M", "yard", JsonNode.Parse(MapDocumentFile.SaveText(document))!.ToJsonString());

    [Fact]
    public void Damage_and_publication_refusals()
    {
        string folder = Path.Combine(MapScenesStorage.Fixtures, "shore");
        string temp = Directory.CreateTempSubdirectory("scene-damage-").FullName;
        var original = MapSurfaceSessionFolder.Snapshot(Path.Combine(folder, "tiled"));
        var trace = new StringBuilder();
        try
        {
            foreach (string damage in new[] { "mp0", "bp0~0", "sp0~1", "manifest-before-publish" })
            {
                MapSurfaceSessionFolder.Restore(temp, original);
                using var source = MapDocumentSource.OpenTiled(temp);
                var scene = MapScenesWindow.Open(source, MapScenesStorage.ReadAssets(folder, source.Manifest));
                MapSceneAdmission? admission = null;
                if (damage == "manifest-before-publish")
                {
                    admission = new(scene.Data.Limits);
                    bool changed = false;
                    admission.ObserveAcquisition().Boundary = boundary =>
                    {
                        if (changed || boundary.Stage != MapAcquisitionStage.ProductCapture || boundary.Entering) return;
                        File.AppendAllText(Path.Combine(temp, "map.json"), "\n");
                        changed = true;
                    };
                }
                else MapSurfaceSessionFolder.Damage(temp, damage);
                var result = Window(trace, "shore", damage, scene, MapScenesWindow.Full, admission: admission);
                Assert.Equal(damage switch
                {
                    "mp0" => MapSceneStatus.Missing,
                    "manifest-before-publish" => MapSceneStatus.Stale,
                    _ => MapSceneStatus.Corrupt,
                }, result.Status);
            }
        }
        finally { Directory.Delete(temp, recursive: true); }
        Compare("scene-windows-damage.tsv", trace);
    }

    [Fact]
    public void Foliage_capture_with_explicit_seats()
    {
        string folder = Path.Combine(MapScenesStorage.Fixtures, "shore");
        using var source = MapDocumentSource.OpenTiled(Path.Combine(folder, "tiled"));
        var scene = MapScenesWindow.Open(source, MapScenesStorage.ReadAssets(folder, source.Manifest));
        var trace = new StringBuilder();
        var scope = Scope(-1, -1, 2, 2) with { Channels = 0 };
        var seats = new[] { Scope(1, 0, 1, 0).Surfaces, Scope(2, 1, 2, 1).Surfaces };
        var layer = scene.Data.FoliageRows.Values.Select(row => row.Layer).First(layer => layer.Id == "bank");
        foreach (bool includeChunk in new[] { false, true })
        {
            var chunks = includeChunk ? new[] { (layer, layer.ChunkDigests.First().Key) } : [];
            var request = new MapFoliageWindowRequest(chunks, new HashSet<MapSceneResourceKey>(), seats);
            var admission = new MapSceneAdmission(scene.Data.Limits);
            var result = MapSceneAcquisition.Run(scene, scope, admission, request);
            try
            {
                Assert.True(result.Witness.CompleteForScope);
                Row(trace, "F", includeChunk, MapSceneTraceRow.Json(seats.Select(seat => seat.LocalMin)),
                    MapSceneTraceRow.Window(result, admission.PeakBytes, full: false));
            }
            finally { result.Scene?.PreparationOwnership?.Dispose(); }
        }
        Compare("scene-windows-foliage.tsv", trace);
    }

    [Fact]
    public void Scene_limit_boundaries()
    {
        string folder = Path.Combine(MapScenesStorage.Fixtures, "shore");
        using var source = MapDocumentSource.OpenTiled(Path.Combine(folder, "tiled"));
        var assets = MapScenesStorage.ReadAssets(folder, source.Manifest);
        var multiTile = MapDocumentFile.Load(Path.Combine(folder, "whole.json"));
        var roof = multiTile.Placements.Single(placement => placement.Id == "roof");
        for (int tile = 1; tile <= 5; tile++)
            multiTile.Placements.Add(new MapPlacement
            {
                Id = "tile-roof-" + tile.ToString(CultureInfo.InvariantCulture),
                AssetId = roof.AssetId, Kind = roof.Kind, Scale = roof.Scale, X = tile * multiTile.TileSize + 1,
                Y = roof.Y, Z = roof.Z, NumericId = ++multiTile.NumericIdHighWaterMark,
            });
        using var manyTiles = MapDocumentSource.FromDocument(multiTile);
        var village = PrefabFixtures.Village();
        using var buildings = MapDocumentSource.FromDocument(village.Document);
        var shoreScope = MapScenesWindow.Full;
        var villageScope = Scope(-8, -36, 44, 8);
        var shoreDemand = Measure(source, assets, shoreScope);
        var villageDemand = Measure(buildings, village.Assets, villageScope);
        var trace = new StringBuilder();
        var defaults = new MapSceneLimits();
        foreach (var (name, replace) in Limits())
        {
            bool prepared = name is nameof(MapSceneLimits.MaxPreparedFaces) or nameof(MapSceneLimits.MaxPreparedBytes);
            var demand = prepared ? villageDemand : shoreDemand;
            long exact = name == nameof(MapSceneLimits.MaxTiles) ? manyTiles.Tiles.Entries.Count : demand[name];
            foreach (long allowance in new[] { exact, exact - 1, Math.Max(0, exact - 5) }.Distinct())
                Run(name, allowance, replace(defaults, allowance), exact, prepared);
        }
        Run("combined", 0, defaults with { MaxMetadataRows = 0, MaxMemberships = 0 }, -1, false);
        Compare("scene-windows-limits.tsv", trace);

        void Run(string label, long allowance, MapSceneLimits limits, long exact, bool villageCase)
        {
            bool tileCase = label == nameof(MapSceneLimits.MaxTiles);
            string map = villageCase ? "village" : tileCase ? "multi-tile-shore" : "shore";
            var capture = MapSceneSource.Capture(villageCase ? buildings : tileCase ? manyTiles : source,
                villageCase ? village.Assets : assets, limits);
            Row(trace, "L", map, label, allowance, MapSceneTraceRow.Capture(capture));
            if (capture.Source is { } scene)
            {
                var result = Window(trace, map, label, scene, villageCase ? villageScope : shoreScope);
                if (allowance == exact) Assert.True(result.Witness.CompleteForScope);
                else Assert.Equal(label, result.Capacity?.LimitName);
            }
            else
            {
                Assert.Equal(MapSceneSourceStatus.CapacityExceeded, capture.Status);
                if (label != "combined") Assert.Equal(label, capture.Capacity?.LimitName);
            }
        }
    }

    static Dictionary<string, long> Measure(MapDocumentSource source, MapAssetClosure assets, MapSceneScope scope)
    {
        var demands = new Dictionary<string, long>(StringComparer.Ordinal);
        using var observed = CapacityDemandDiagnostics.Observe(value =>
        {
            if (value.Refused || value.Lifetime == CapacityDemandLifetime.FinalInventory) return;
            long demand = checked((long)value.Requested);
            demands[value.LimitName] = Math.Max(demands.GetValueOrDefault(value.LimitName), demand);
        });
        var baseline = MapScenesWindow.Open(source, assets).Acquire(scope);
        baseline.Scene?.PreparationOwnership?.Dispose();
        Assert.True(baseline.Witness.CompleteForScope);
        return demands;
    }

    static IEnumerable<(string Name, Func<MapSceneLimits, long, MapSceneLimits> Replace)> Limits()
    {
        yield return (nameof(MapSceneLimits.MaxTiles), (limits, n) => limits with { MaxTiles = (int)n });
        yield return (nameof(MapSceneLimits.MaxMetadataRows), (limits, n) => limits with { MaxMetadataRows = (int)n });
        yield return (nameof(MapSceneLimits.MaxMemberships), (limits, n) => limits with { MaxMemberships = (int)n });
        yield return (nameof(MapSceneLimits.MaxMembershipsPerResource), (limits, n) => limits with { MaxMembershipsPerResource = (int)n });
        yield return (nameof(MapSceneLimits.MaxScannedBytes), (limits, n) => limits with { MaxScannedBytes = n });
        yield return (nameof(MapSceneLimits.MaxMetadataBytes), (limits, n) => limits with { MaxMetadataBytes = n });
        yield return (nameof(MapSceneLimits.MaxSelectedResources), (limits, n) => limits with { MaxSelectedResources = (int)n });
        yield return (nameof(MapSceneLimits.MaxPatchScopes), (limits, n) => limits with { MaxPatchScopes = (int)n });
        yield return (nameof(MapSceneLimits.MaxPreparedFaces), (limits, n) => limits with { MaxPreparedFaces = (int)n });
        yield return (nameof(MapSceneLimits.MaxPreparedBytes), (limits, n) => limits with { MaxPreparedBytes = n });
    }
}
