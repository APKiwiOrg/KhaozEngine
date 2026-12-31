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

public sealed class MapRoofCheckTests
{
    [Fact]
    public void AnimatedRoof_IsReportedForTheMapItsOwnBuildingAndADistantOne() => Assert.Equal(
        new MapRoofFinding[] { new(MapRoofFault.Animated, null, "door", "tree"), new(MapRoofFault.Animated, "distant", "door", "tree"), new(MapRoofFault.Animated, "home", "door", "tree") },
        Find("roof-thrice", "tree"));

    [Fact]
    public void AnimatedRoof_IsReportedOnlyWithItsAssetInThePolicyAndAStandingBuilding()
    {
        Assert.Equal(new MapRoofFinding[] { new(MapRoofFault.Animated, "distant", "door", "ordinary-tree") }, Find("roof-alone", "ordinary-tree"));
        Assert.Empty(Find("roof-alone", "tree"));
        Assert.Empty(Find("roof-alone", null));
        Assert.Empty(Find("roof-removed", "ordinary-tree"));
    }

    [Fact]
    public void RoofNameWithoutAnObject_IsReportedWithoutAPolicyToo()
    {
        var missing = new MapRoofFinding[] { new(MapRoofFault.Missing, "distant", "door", null) };
        Assert.Equal(missing, Find("roof-nowhere", null));
        Assert.Equal(missing, Find("roof-nowhere", "tree"));
        // Its object went with a removed building.
        Assert.Empty(Find("roof-gone", "tree"));
    }

    [Fact]
    public void AnimatedRoof_IsMatchedOrdinalWhateverTheSetOfTheCallerDoes()
    {
        var (doc, assets) = RoofMap("roof-alone");
        Assert.Empty(MapRoofCheck.Find(doc, assets, new HashSet<string>(["ORDINARY-TREE"], StringComparer.OrdinalIgnoreCase)));
        Assert.Single(MapRoofCheck.Find(doc, assets, new HashSet<string>(["ordinary-tree"], StringComparer.OrdinalIgnoreCase)));
    }

    /// <summary>The check reads the document alone, so it has to agree with the scene that the renderer asks.</summary>
    [Theory]
    [InlineData("cave")]
    [InlineData("rooms")]
    [InlineData("shore")]
    [InlineData("yard")]
    public void EveryRoofOfTheScene_IsFoundWhenItsAssetIsAnimated(string map)
    {
        string folder = Path.Combine(Root, "maps", map);
        var doc = MapDocumentFile.Load(Path.Combine(folder, "whole.json"));
        var assets = MapAssetClosure.Load(doc.NativeAssets, new MapDirectoryAssetSource(folder));
        using var documents = MapDocumentSource.FromDocument(doc);
        var source = MapScenesWindow.Open(documents, assets);
        var scene = MapScenesWindow.Require(map, source.Acquire(MapScenesWindow.Whole(map)));
        var roofs = scene.Placements.Where(p => source.Data.MapRoofs.IsRoof(p.PlacementId)).ToArray();
        Assert.NotEmpty(roofs);
        foreach (var asset in assets.Assets)
            Assert.Equal(roofs.Where(p => p.AssetId == asset.Id).Select(p => p.PlacementId).Order(StringComparer.Ordinal),
                MapRoofCheck.Find(doc, assets, new HashSet<string> { asset.Id }).Select(f => f.PlacementId).Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ALocalRoofOfARemovedOrReplacedChild_FollowsTheOverride()
    {
        string folder = Path.Combine(Root, "maps", "yard");
        var doc = MapDocumentFile.Load(Path.Combine(folder, "whole.json"));
        var assets = MapAssetClosure.Load(doc.NativeAssets, new MapDirectoryAssetSource(folder));
        string[] Roofs(string asset) => MapRoofCheck.Find(doc, assets, new HashSet<string> { asset }).Select(f => $"{f.BuildingId}:{f.PlacementId}").ToArray();
        Assert.Contains("a:a/roof", Roofs("roof"));
        var child = new MapPrefabChildKey(MapPrefabChildKind.Placement, "roof");
        doc.Prefabs = With(new MapPrefabPlacementOverride(child, null, "item", null));
        Assert.DoesNotContain("a:a/roof", Roofs("roof"));
        Assert.Contains("a:a/roof", Roofs("item"));
        doc.Prefabs = With(new MapPrefabRemoveOverride(child), new MapPrefabRemoveOverride(new(MapPrefabChildKind.RoofLink, "roof-link")));
        Assert.DoesNotContain("a:a/roof", Roofs("roof").Concat(Roofs("item")));

        MapPrefabSet With(params MapPrefabOverride[] changes) => new(1, 1, doc.Prefabs!.Instances.Select(b => b.Id == "a" ?
            b with { Overrides = [.. b.Overrides.Where(o => o.Child != child), .. changes] } : b).ToArray(), doc.Prefabs.Transfers)
        { Attachments = doc.Prefabs.Attachments };
    }

    [Fact]
    public void ANamedObjectThatAChangeHasAdded_IsFoundWithItsAsset()
    {
        string folder = Path.Combine(Root, "maps", "yard");
        var doc = MapDocumentFile.Load(Path.Combine(folder, "whole.json"));
        var assets = MapAssetClosure.Load(doc.NativeAssets, new MapDirectoryAssetSource(folder));
        doc.BuildingIntent = new(1, [], [], [], []) { Roofs = [new(MapPrefabReferenceScope.World, MapPrefabChildKind.Placement, "a/extra-furniture")] };
        Assert.Contains(new MapRoofFinding(MapRoofFault.Animated, null, "a/extra-furniture", "item"), MapRoofCheck.Find(doc, assets, new HashSet<string> { "item" }));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ANameWhoseObjectWentWithARetiredTransfer_IsNoFault(bool retired)
    {
        var (doc, assets) = RoofMap("roof-lost");
        doc.BuildingIntent = new(1, [], [], [], []) { Roofs = [new(MapPrefabReferenceScope.World, MapPrefabChildKind.Placement, "old-door")] };
        doc.Prefabs = new(1, 1, doc.Prefabs!.Instances,
            [new("old-house", new(new(MapPrefabChildKind.Placement, "leaf"), "old-door", 90, false)) { Retired = retired }]);
        Assert.Equal(retired ? [] : [new MapRoofFinding(MapRoofFault.Missing, null, "old-door", null)], MapRoofCheck.Find(doc, assets, null));
    }

    [Fact]
    public void ARoofInATileThatIsNotLoaded_IsReadFromItsFile()
    {
        string folder = Path.Combine(Path.GetTempPath(), "roof-tiles-" + Guid.NewGuid().ToString("N"));
        var (doc, assets) = RoofMap("roof-border");
        try
        {
            MapDocumentFile.SaveTiled(doc, folder);
            var beside = MapTileGrid.CoordOf(1026, .5f, doc.TileSize);
            var window = MapDocumentFile.LoadTiled(folder, new MapTileRect(beside, beside));
            Assert.DoesNotContain(window.Placements, placement => placement.Id == "door");
            Assert.Equal(new MapRoofFinding[] { new(MapRoofFault.Animated, "distant", "door", "ordinary-tree") },
                MapRoofCheck.Find(window, assets, new HashSet<string> { "ordinary-tree" }));
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>What a game answers cannot matter when no named object stands.</summary>
    [Fact]
    public void AMapThatNamesOnlyAnObjectOfARemovedBuilding_IsCheckedWithoutTheGame()
    {
        var (doc, assets) = RoofMap("roof-gone");
        var report = MapRoofReport.Of(doc, "nowhere.map.json", new RefusingHost(), verified: assets);
        Assert.Equal((MapRoofCheckState.Checked, null), (report.State, report.Unchecked));
        Assert.Empty(report.Findings);
        (doc, assets) = RoofMap("roof-lost");
        Assert.Equal(MapRoofCheckState.Failed, MapRoofReport.Of(doc, "nowhere.map.json", new RefusingHost(), verified: assets).State);
    }

    [Fact]
    public void TheMessagesOfAReport_HaveAnUpperEndAndTheFindingsStayComplete()
    {
        string building = new('b', 65536);
        var report = new MapRoofReport(MapRoofCheckState.Checked,
            Enumerable.Range(0, 250).Select(i => new MapRoofFinding(MapRoofFault.Animated, building, $"{i}" + building, building)).ToArray(), null);
        var messages = report.Messages();
        Assert.Equal((250, 101), (report.Findings.Count, messages.Count));
        Assert.Contains("150", messages[^1], StringComparison.Ordinal);
        Assert.All(messages, message => Assert.True(message.Length < 1024));
    }

    [Theory]
    [InlineData("a", 192, 192)]
    [InlineData("a", 193, 192)]
    [InlineData("\u00e9", 97, 96)]
    [InlineData("\U0001F3E0", 49, 48)]
    public void ALongName_IsCutAtAWholeCharacterAfter192Bytes(string character, int count, int shown)
    {
        string name = string.Concat(Enumerable.Repeat(character, count));
        Assert.Equal(string.Concat(Enumerable.Repeat(character, shown)) + (shown == count ? "" : "..."), MapRoofFinding.Shown(name));
    }

    sealed class RefusingHost : IMapNativeRenderHost
    {
        public MapNativeRenderContext Resolve(MapDocument document, string documentPath, string styleId) => throw new InvalidOperationException("The game refuses.");
    }

    [Fact]
    public void MoreRoofNamesThanTheResolverTakes_AreRefusedBeforeTheyAreSpread()
    {
        int limit = new MapPrefabExpansionLimits().MaxReferenceEdges;
        var (doc, assets) = RoofMap("roof-lost");
        // The building gives one name of its own.
        var names = Enumerable.Repeat(new MapPrefabReference(MapPrefabReferenceScope.World, MapPrefabChildKind.Placement, "door"), limit).ToArray();
        doc.BuildingIntent = new(1, [], [], [], []) { Roofs = names[1..] };
        Assert.Equal(new string?[] { null, "distant" }, MapRoofCheck.Find(doc, assets, new HashSet<string> { "ordinary-tree" }).Select(f => f.BuildingId));
        doc.BuildingIntent = new(1, [], [], [], []) { Roofs = names };
        var refused = Assert.Throws<MapDocumentException>(() => MapRoofCheck.Find(doc, assets, null));
        Assert.Equal((MapDocumentRefusal.WorkCapacityExceeded, "MaxReferenceEdges", limit + 1L, (long)limit), (refused.Reason, refused.Budget, refused.ActualCount, refused.Limit));
    }

    static readonly string Root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");

    static (MapDocument Document, MapAssetClosure Assets) RoofMap(string map)
    {
        var doc = MapPlacementCellTraceTests.RoofMaps(Root).Single(m => m.Name == map).Doc;
        return (doc, MapAssetClosure.Load(doc.NativeAssets, new MapScenesUnionAssets(Root)));
    }

    static IReadOnlyList<MapRoofFinding> Find(string map, string? animated)
    {
        var (doc, assets) = RoofMap(map);
        return MapRoofCheck.Find(doc, assets, animated is null ? null : new HashSet<string> { animated });
    }
}
