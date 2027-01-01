using System;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Scene;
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
