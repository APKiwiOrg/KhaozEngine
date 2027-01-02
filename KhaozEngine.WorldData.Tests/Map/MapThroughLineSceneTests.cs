using System;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>The lines of a wall lead a window to the next floor as long as that floor lies near the window.</summary>
public sealed class MapThroughLineSceneTests
{
    static readonly int Usual = new MapQueryLimits().MaxPageReads;

    [Theory]
    [InlineData(LineWay.FarPatch, false)]
    [InlineData(LineWay.FarPatch, true)]
    [InlineData(LineWay.FarPatchAndCeiling, false)]
    [InlineData(LineWay.FarPatchAndCeiling, true)]
    [InlineData(LineWay.SlotsBeside, false)]
    [InlineData(LineWay.SlotsBeside, true)]
    public void AWallOnLinesBehindOtherLines_IsHeldByItsScene(LineWay way, bool tiled)
    {
        var (document, assets) = MapScenesThroughLine.Build(way);
        DirectoryInfo folder = Directory.CreateTempSubdirectory("through-line-");
        try
        {
            if (tiled) MapDocumentFile.SaveTiled(document, folder.FullName);
            using var stored = tiled ? MapDocumentSource.OpenTiled(folder.FullName) : MapDocumentSource.FromDocument(document);
            var scene = MapScenesWindow.Require(way.ToString(), MapScenesWindow.Open(stored, assets).Acquire(MapScenesThroughLine.Window));
            Assert.Contains(MapScenesThroughLine.Over, scene.SurfaceView.Witness.Records.Select(r => r.Id));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(LineWay.FarPatch)]
    [InlineData(LineWay.SlotsBeside)]
    [InlineData(LineWay.LineThenCeiling)]
    public void AWallOnLinesBehindOtherLines_IsHeldByAWindowOverTheFloors(LineWay way)
    {
        var (document, assets) = MapScenesThroughLine.Build(way);
        MapScopedSurfaces view = MapPrefabResolver.Expand(document, assets, new(), null, MapDocumentSurfaceSource.Capture(document))
            .Acquire(MapScenesThroughLine.Window.Surfaces with { Roles = [MapSurfaceRole.SupportFloor] });
        Assert.Equal(MapAcquireStatus.Complete, view.Status);
        Assert.Contains(MapScenesThroughLine.Over, view.Witness.Records.Select(r => r.Id));
    }

    /// <summary>Each house leads to its neighbours, and a window reads those within reach. Behind that the row may go on as it likes, and a quarter of the default page reads stays free.</summary>
    [Fact]
    public void ARowOfMovedHouses_CostsTheSameHoweverLongItIs()
    {
        Assert.Equal(Read(12, 0), Read(30, 0));
        Assert.Equal(Read(50, 0, 25, 49), Read(200, 0, 100, 199));

        static string Read(int houses, params int[] over)
        {
            var (document, assets) = MapScenesThroughLine.Row(houses);
            using var stored = MapDocumentSource.FromDocument(document);
            MapSceneSource source = MapScenesWindow.Open(stored, assets);
            MapEffectiveResources resources = MapPrefabResolver.Expand(document, assets, new(), null, MapDocumentSurfaceSource.Capture(document));
            return string.Join(' ', over.Select(house =>
            {
                MapScopedSceneResult scene = source.Acquire(MapScenesThroughLine.House(house, 0, pages: Usual * 3 / 4));
                Assert.True(scene.Status == MapSceneStatus.CompleteForScope, string.Join('|', scene.Findings));
                // A window without a scene looks into every floor that a pose moves, so only its patches stay the same.
                MapScopedSurfaces window = resources.Acquire(MapScenesThroughLine.House(house, 0, pages: 4096).Surfaces);
                Assert.Equal(MapAcquireStatus.Complete, window.Status);
                return (scene.Work.PayloadReads, window.Witness.Present.Count);
            }));
        }
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(5, 4)]
    [InlineData(9, 8)]
    public void ARowOfStillHouses_HoldsSharedWallsOverTheWindow(int house, int neighbour)
    {
        var (document, assets) = MapScenesThroughLine.Row(10, posed: false);
        using var stored = MapDocumentSource.FromDocument(document);
        var scene = MapScenesWindow.Require($"house-{house}",
            MapScenesWindow.Open(stored, assets).Acquire(MapScenesThroughLine.House(house, 0, Usual)));
        Assert.Contains(scene.SurfaceView.Witness.Records, record => record.Id == $"house-{neighbour}-0-to-house-{house}-0");
    }

    /// <summary>The exception from the quarter that stays free. Houses that share walls on all four sides lead a window on in both directions, and a large block is refused by name.</summary>
    [Theory]
    [InlineData(8, 122, true)]
    [InlineData(12, 225, false)]
    public void ABlockOfMovedHouses_OpensOrNamesItsPageReads(int side, int pages, bool opens)
    {
        var (document, assets) = MapScenesThroughLine.Block(side);
        using var stored = MapDocumentSource.FromDocument(document);
        MapSceneSource source = MapScenesWindow.Open(stored, assets);
        MapScopedSceneResult Over(int limit) => source.Acquire(MapScenesThroughLine.House(side / 2, side / 2, limit));

        Assert.Equal(opens ? MapSceneStatus.CompleteForScope : MapSceneStatus.CapacityExceeded, Over(Usual).Status);
        Assert.Equal(MapSceneStatus.CompleteForScope, Over(pages).Status);
        MapScopedSceneResult refused = Over(pages - 1);
        Assert.Equal((MapSceneStatus.CapacityExceeded, new MapSceneCapacity("MaxPageReads", pages, pages - 1)), (refused.Status, refused.Capacity));
    }
}
