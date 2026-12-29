using System;
using System.IO;
using System.Linq;
using static KhaozEngine.MapDoc.Foliage.MapFoliageGenerationContext;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapSceneFoliageOwnerBudgetTests
{
    [Fact]
    public void GenerationAdmitsRuleChecksBeforeProjectingAPlacement()
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", "maps", "shore");
        var doc = MapDocumentFile.LoadText(File.ReadAllText(Path.Combine(directory, "whole.json")));
        var rule = doc.Foliage!.Layers[0].ClearanceRules[0];
        var placement = doc.Placements.First(p => p.AssetId == rule.AssetId && p.Tags.Contains(rule.PlacementTag!));
        var child = new MapPrefabPlacementChild(new(MapPrefabChildKind.Placement, "probe"), placement);
        var scan = new MapSceneScan(new());
        var bounded = new MapFoliageWindowMetadata(doc.Foliage, ruleLimit: 0);
        var detail = Assert.Throws<MapSceneCapacityException>(() => bounded.Add(child, new(0, 0, 0, 0, 1), scan));
        Assert.Equal(("MaxFoliageRuleChecks", 1m, 0L), (detail.LimitName, detail.Requested, detail.Allowance));
        new MapFoliageWindowMetadata(doc.Foliage).Add(child, new(0, 0, 0, 0, 1), scan);
    }

    [Fact]
    public void WindowVisitsOwnerKeysOncePerLayerAndBoundsRepeatedIndexWork()
    {
        const int owners = 16;
        var index = new SpatialIndex(Enumerable.Repeat(new Bounds(0, 0, 8, 8), owners).ToArray());
        var emitted = new int[owners];
        int candidates = 0, exact = 0, visiting = 0;
        foreach (int offset in new[] { 0, 1, 2, 3 })
        {
            Bounds chunk = new(offset, 0, offset + 1, 1);
            exact += index.Query(chunk, out _).Count;
            visiting += index.Query(chunk, out _, emitted, 1, steps => candidates += steps).Count;
        }
        Assert.Equal(4 * owners, exact);
        Assert.Equal(owners, visiting);
        Assert.True(candidates >= exact);

        string folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map", "maps", "shore");
        var doc = MapDocumentFile.LoadText(File.ReadAllText(Path.Combine(folder, "whole.json")));
        var assets = MapAssetClosure.Load(doc.NativeAssets, new MapDirectoryAssetSource(folder));
        using var source = MapDocumentSource.FromDocument(doc);
        var captured = MapSceneSource.Capture(source, assets);
        Assert.Equal(MapSceneSourceStatus.Ready, captured.Status);
        var surfaces = new MapSurfaceScope(WorldFrame.Origin, new(-64, -64), new(64, 64), null, null,
            Enum.GetValues<MapSurfaceRole>(), null, new());
        var scope = new MapSceneScope(surfaces, new(-4, -4, -4, 8, 4, 8), MapSceneChannels.All);
        var available = MapFoliageWindowCapture.Capture(captured.Source!, scope, new());
        Assert.Equal(MapFoliageStatus.Complete, available.Status);
        const int limit = 0;
        var refused = MapFoliageWindowCapture.Capture(captured.Source!, scope, new(), limit);
        Assert.Equal(MapFoliageStatus.CapacityExceeded, refused.Status);
        var detail = Assert.IsType<MapSceneCapacity>(refused.Capacity);
        Assert.Equal(("MaxFoliageOwnerWork", (decimal)limit + 1, (long)limit),
            (detail.LimitName, detail.Requested, detail.Allowance));
    }
}
