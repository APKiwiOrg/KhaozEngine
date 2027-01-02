using System;
using System.IO;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>A window asks for moved floors and ceilings by their slots. Its scene has read what those patches lead to.</summary>
public sealed class MapMovedSlotSceneTests
{
    [Theory]
    [InlineData(SlotCase.StairsOnAFloor)]
    [InlineData(SlotCase.WallOnAFloor)]
    [InlineData(SlotCase.WallOverTheWindow)]
    [InlineData(SlotCase.StairsToAKnownHouse)]
    [InlineData(SlotCase.StairsOnAPaintedFloor)]
    [InlineData(SlotCase.StairsOnACeiling)]
    [InlineData(SlotCase.WallOnACeiling)]
    [InlineData(SlotCase.StairsOnACeilingOverMovedGround)]
    [InlineData(SlotCase.StairsOnACeilingOfABuilding)]
    [InlineData(SlotCase.StairsOnACeilingOverCellsOfTheMap)]
    [InlineData(SlotCase.StairsOnACeilingOverCellsOfAnotherBuilding)]
    public void AWindowOfAScene_HoldsWhatTheSameWindowHoldsWithoutOne(SlotCase slot)
    {
        var (document, assets) = MapScenesMovedSlots.Build(slot);
        string[] alone = Held(MapPrefabResolver.Expand(document, assets, new(), null, MapDocumentSurfaceSource.Capture(document)).Acquire(MapScenesMovedSlots.Window.Surfaces));
        Assert.Equal(slot == SlotCase.WallOverTheWindow, alone.Any(r => r.EndsWith(" " + MapScenesMovedSlots.Wall, StringComparison.Ordinal)));
        DirectoryInfo folder = Directory.CreateTempSubdirectory("khaoz-moved-slots-");
        try
        {
            MapDocumentFile.SaveTiled(document, folder.FullName);
            foreach (bool tiled in new[] { false, true })
            {
                using var stored = tiled ? MapDocumentSource.OpenTiled(folder.FullName) : MapDocumentSource.FromDocument(document);
                MapScopedSceneResult result = MapScenesWindow.Open(stored, assets).Acquire(MapScenesMovedSlots.Window);
                Assert.True(result.Status == MapSceneStatus.CompleteForScope, string.Join('|', result.Findings));
                Assert.Equal(alone, Held(result.Scene!.SurfaceView));
            }
        }
        finally { folder.Delete(recursive: true); }

        static string[] Held(MapScopedSurfaces view)
        {
            Assert.Equal(MapAcquireStatus.Complete, view.Status);
            return [.. view.Witness.Records.Select(r => $"{r.Anchor} {r.Id}").Order(StringComparer.Ordinal)];
        }
    }
}
