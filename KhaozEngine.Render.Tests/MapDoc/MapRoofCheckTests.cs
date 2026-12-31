using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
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

    static IReadOnlyList<MapRoofFinding> Find(string map, string? animated)
    {
        string root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "map");
        var doc = MapPlacementCellTraceTests.RoofMaps(root).Single(m => m.Name == map).Doc;
        using var documents = MapDocumentSource.FromDocument(doc);
        var source = MapSceneSource.Capture(documents, MapAssetClosure.Load(doc.NativeAssets, new MapScenesUnionAssets(root))).Source!;
        return MapRoofCheck.Find(source, animated is null ? null : new HashSet<string> { animated });
    }
}
