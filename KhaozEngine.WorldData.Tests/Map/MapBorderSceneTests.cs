using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>A scene that ends beside a patch shows all of it or nothing, and refuses nothing for it.</summary>
public sealed class MapBorderSceneTests
{
    [Theory]
    [InlineData(BorderCase.WallFarBefore, false)]
    [InlineData(BorderCase.WallJustBefore, true)]
    [InlineData(BorderCase.WallInside, true)]
    [InlineData(BorderCase.WallBesideOnZ, true)]
    [InlineData(BorderCase.WallAtTheCorner, true)]
    [InlineData(BorderCase.RowFarBefore, false)]
    [InlineData(BorderCase.RowJustBefore, true)]
    [InlineData(BorderCase.TurnedFarBefore, false)]
    [InlineData(BorderCase.TurnedJustBefore, true)]
    [InlineData(BorderCase.TurnedAndScaled, true)]
    [InlineData(BorderCase.TurnedAcross, true)]
    [InlineData(BorderCase.ScaledBeside, true)]
    [InlineData(BorderCase.FloorFarBefore, false)]
    [InlineData(BorderCase.FloorJustBefore, true)]
    [InlineData(BorderCase.FloorFarOut, true)]
    [InlineData(BorderCase.FineFloorFarOut, true)]
    [InlineData(BorderCase.TurnedFloorFarOut, true)]
    public void APatchBesideTheWindow_IsThereWithAllItsRecordsOrNotAtAll(BorderCase border, bool found)
    {
        var (document, view) = Open(border, out _);
        string floor = border switch
        {
            BorderCase.FloorFarBefore or BorderCase.FloorJustBefore => MapScenesBorders.Third,
            BorderCase.FloorFarOut or BorderCase.FineFloorFarOut or BorderCase.TurnedFloorFarOut => MapScenesBorders.Distant,
            _ => MapScenesBorders.Floor,
        };
        MapSurfacePatch beside = document.Surfaces.Patches.Values.Single(p => p.Key.SurfaceId == floor && p.Key.SlotX != 0);
        Assert.Equal(found, view.Meets(beside.Key));
        foreach (MapPatchKey key in view.Witness.Present.Select(p => p.Key).Where(view.Meets))
            Assert.Equal(document.Surfaces.Patches[key].Records.Select(r => r.Id).Order(StringComparer.Ordinal), view.RecordsIn(key).Select(r => r.Id).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ARingOfAPatchBesideTheWindow_LiesWhereItsPoseSays()
    {
        var (document, view) = Open(BorderCase.RingOfTheNextPatch, out Opened opened);
        var point = new MapFramePoint(WorldFrame.Origin, new(82, 2, -1));
        Assert.Contains(MapScenesBorders.Ring, view.Witness.Records.Select(r => r.Id));
        Assert.Equal(new MapSpaceMembership(MapPrefabResolver.Expand(document, opened.Assets).CompleteView()).Query(point).SpaceId,
            new MapSpaceMembership(view).Query(point).SpaceId);
    }

    [Theory]
    [InlineData(BorderCase.SeatBesideTheWindow)]
    [InlineData(BorderCase.StripUnderATree)]
    public void ATreeThatLooksForItsGroundBesideTheWindow_StandsAsInTheWholeMap(BorderCase border)
    {
        var (document, _) = Open(border, out Opened opened);
        Assert.Equal(Tree(MapPrefabResolver.Expand(document, opened.Assets).Placements), Tree(opened.Scene.Placements));
        static MapTransform Tree(IEnumerable<MapResolvedPlacement> placements) => placements.Single(p => p.PlacementId == "tree-1").Transform;
    }

    [Fact]
    public void GroundBetweenTwoPaintedBuildings_IsNotAskedForItsRecords()
    {
        var (document, _) = Open(BorderCase.TwoPaintedBuildings, out Opened opened);
        Assert.Equal(MapPrefabResolver.Expand(document, opened.Assets).PaintRegions[MapScenesBorders.Painted].Regions.Count,
            opened.Scene.PaintRegions[MapScenesBorders.Painted].Regions.Count);
    }

    /// <summary>A window for the floors alone asks for the ceiling through the footprint of the cave. It gives each record in the same form as a window for everything.</summary>
    [Theory]
    [InlineData(BorderCase.Cave, BorderCase.CaveByItsFloors)]
    [InlineData(BorderCase.CaveFarOut, BorderCase.CaveFarOutByItsFloors)]
    public void ARoomOverTheCeilingOfACave_ComesWithItsParent(BorderCase everything, BorderCase floors)
    {
        string[] records = Held(everything);
        Assert.Subset(records.ToHashSet(), new HashSet<string> { "world", MapScenesBorders.Attic, MapScenesBorders.Attic + "-domain" });
        Assert.Equal(records, Held(floors));
        static string[] Held(BorderCase border) => [.. Open(border, out _).View.Witness.Records.Select(r => r.Id)];
    }

    /// <summary>The scene has read the first patch for one record and the second one never. That one names a floor which the scene does not know.</summary>
    [Theory]
    [InlineData(BorderCase.WallFarBefore, 20)]
    [InlineData(BorderCase.RowFarBefore, 2)]
    public void AViewBeyondItsScene_NamesThePatchThatTheSceneDidNotReadWhole(BorderCase border, long slot)
    {
        var (_, view) = Open(border, out Opened opened);
        var beyond = opened.Scene.Product.Acquire(view.Scope with { LocalMax = view.Scope.LocalMax + new System.Numerics.Vector2(2, 0) });
        Assert.Equal(MapAcquireStatus.Incomplete, beyond.Status);
        Assert.Contains(beyond.Witness.Unavailable, u => u.Key == new MapPatchKey(MapScenesBorders.Floor, slot, 0) && u.Status == MapPatchStatus.Unloaded);
    }

    sealed record Opened(KhaozEngine.MapDoc.Assets.MapAssetClosure Assets, MapScopedScene Scene);

    static (MapDocument Document, KhaozEngine.MapDoc.Storage.MapScopedSurfaces View) Open(BorderCase border, out Opened opened)
    {
        var (_, document, assets, window) = MapScenesBorders.Build(border);
        using var stored = MapDocumentSource.FromDocument(MapDocumentFile.LoadText(MapDocumentFile.SaveText(document)));
        MapScopedSceneResult result = MapScenesWindow.Open(stored, assets).Acquire(window);
        Assert.True(result.Status == MapSceneStatus.CompleteForScope, string.Join('|', result.Findings));
        opened = new(assets, result.Scene!);
        return (document, result.Scene!.SurfaceView);
    }
}
