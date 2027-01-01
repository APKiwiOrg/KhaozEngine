using System;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Water;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>What a far patch stores beside the one record that a window needs refuses neither the scene nor its plants.</summary>
public sealed class MapFarPatchSceneTests
{
    [Theory]
    [InlineData("shore", FarRecord.ChainOfOtherGround, false)]
    [InlineData("shore", FarRecord.ChainOfOtherGround, true)]
    [InlineData("shore", FarRecord.StripOfANearChain, false)]
    [InlineData("shore", FarRecord.StripOfANearChain, true)]
    [InlineData("shore", FarRecord.StripOfTwoWindows, false)]
    [InlineData("shore", FarRecord.StripOfTwoWindows, true)]
    [InlineData("shore", FarRecord.LineBehindARow, false)]
    [InlineData("shore", FarRecord.LineBehindARow, true)]
    [InlineData("shore", FarRecord.LineBesideTheWindow, false)]
    [InlineData("shore", FarRecord.LineBesideTheWindow, true)]
    [InlineData("yard", FarRecord.ChainOfOtherGround, false)]
    [InlineData("yard", FarRecord.ChainOfOtherGround, true)]
    [InlineData("yard", FarRecord.StripOfANearChain, false)]
    [InlineData("yard", FarRecord.StripOfANearChain, true)]
    public void APublicMap_GivesItsSceneAndItsPlants(string map, FarRecord record, bool tiled) => Open(map, record, tiled, _ => { });

    /// <summary>The ring of a room lies where its pose says, and its room comes with it when that is over the window.</summary>
    [Theory]
    [InlineData(FarRecord.RingWithAPose, false, false)]
    [InlineData(FarRecord.RingWithAPose, true, false)]
    [InlineData(FarRecord.RingOverNoGround, false, true)]
    [InlineData(FarRecord.RingOverNoGround, true, true)]
    [InlineData(FarRecord.RingMovedOverNoGround, false, true)]
    [InlineData(FarRecord.RingMovedOverNoGround, true, true)]
    public void ARingInAFarPatch_IsHeldWhereItLies(FarRecord record, bool tiled, bool held) => Open("shore", record, tiled, scene =>
        Assert.Equal(held, scene.SurfaceView.Witness.Records.Any(r => r.Id == MapScenesFarPatch.Ring)));

    /// <summary>The list of a map compares a wall with the ground before a pose moves any of it. So it names the wall for the ground of each chain, and that one is under the window.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWallBetweenTwoGroundsWithPosesOfTheirOwn_ComesFromAThirdPatch(bool tiled) => Open("shore", FarRecord.WallOfTwoPoses, tiled, scene =>
        Assert.Contains(MapScenesFarPatch.PosedWall, scene.SurfaceView.Witness.Records.Select(r => r.Id)));

    /// <summary>A patch that is read for another record gives what lies over the window, also where a pose has moved it there and the list of the map does not say so.</summary>
    [Theory]
    [InlineData(FarRecord.WallOfAMovedLine, false, MapScenesFarPatch.MovedWall)]
    [InlineData(FarRecord.WallOfAMovedLine, true, MapScenesFarPatch.MovedWall)]
    [InlineData(FarRecord.WallBeforeItsMovedLine, false, MapScenesFarPatch.MovedWall)]
    [InlineData(FarRecord.WallBeforeItsMovedLine, true, MapScenesFarPatch.MovedWall)]
    [InlineData(FarRecord.WallsOfUnreadLines, false, MapScenesFarPatch.MovedWall + "," + MapScenesFarPatch.WallBehind)]
    [InlineData(FarRecord.WallsOfUnreadLines, true, MapScenesFarPatch.MovedWall + "," + MapScenesFarPatch.WallBehind)]
    [InlineData(FarRecord.WallBehindHeights, false, MapScenesFarPatch.MovedPortal + "," + MapScenesFarPatch.WallBehind)]
    [InlineData(FarRecord.WallBehindHeights, true, MapScenesFarPatch.MovedPortal + "," + MapScenesFarPatch.WallBehind)]
    [InlineData(FarRecord.SeamAndPortalOnMovedGround, false, MapScenesFarPatch.MovedPortal + "," + MapScenesFarPatch.MovedSeam)]
    [InlineData(FarRecord.SeamAndPortalOnMovedGround, true, MapScenesFarPatch.MovedPortal + "," + MapScenesFarPatch.MovedSeam)]
    public void WhatAFarPatchStoresOverTheWindow_IsHeld(FarRecord record, bool tiled, string held) => Open("shore", record, tiled, scene => Assert.Equal(held.Split(','),
        scene.SurfaceView.Witness.Records.Select(r => r.Id).Where(id => id is MapScenesFarPatch.MovedWall or MapScenesFarPatch.WallBehind or MapScenesFarPatch.MovedSeam or MapScenesFarPatch.MovedPortal).Order()));

    /// <summary>Two floors store the same rings and differ only in the size of their cells.</summary>
    [Theory]
    [InlineData(FineCells.Float)]
    [InlineData(FineCells.Double)]
    public void ARoom_IsHeldHoweverSmallTheCellsAre(FineCells cells)
    {
        MapScopedSceneResult window = FineFloor(cells);
        Assert.True(window.Status == MapSceneStatus.CompleteForScope, string.Join('|', window.Findings));
        Assert.Equal(["high", "high-domain", "loft", "loft-domain"],
            window.Scene!.SurfaceView.Witness.Records.Where(r => r.Anchor.SurfaceId == "fine").Select(r => r.Id).Except(["world"]).Order());
        using var water = MapWaterScopedCompiler.Compile(window.Scene, 2);
        Assert.True(water.Status == MapSceneStatus.CompleteForScope, string.Join('|', water.Findings));
    }

    static MapScopedSceneResult FineFloor(FineCells cells)
    {
        var (document, assets) = MapScenesFineFloor.Build(cells);
        using var stored = MapDocumentSource.FromDocument(MapDocumentFile.LoadText(MapDocumentFile.SaveText(document)));
        return MapScenesWindow.Open(stored, assets).Acquire(MapScenesFineFloor.Window);
    }

    static void Open(string map, FarRecord record, bool tiled, Action<MapScopedScene> check)
    {
        var (document, assets) = MapScenesFarPatch.Build(map, record);
        DirectoryInfo folder = Directory.CreateTempSubdirectory("far-patch-");
        try
        {
            if (tiled) MapDocumentFile.SaveTiled(document, folder.FullName);
            using var stored = tiled ? MapDocumentSource.OpenTiled(folder.FullName) : MapDocumentSource.FromDocument(document);
            MapSceneSource source = MapScenesWindow.Open(stored, assets);
            MapSceneScope scope = MapScenesFarPatch.Window(record);
            MapScopedSceneResult window = source.Acquire(scope);
            Assert.True(window.Status == MapSceneStatus.CompleteForScope, string.Join('|', window.Findings));
            check(window.Scene!);
            var plants = MapFoliageGenerationContext.CaptureWindow(source, scope);
            Assert.True(plants.Status == MapFoliageStatus.Complete, string.Join('|', plants.Findings));
            Assert.NotEmpty(document.Foliage!.Layers.SelectMany(layer => plants.Context!.ChunksFor(layer.Id)));
        }
        finally { folder.Delete(recursive: true); }
    }
}
