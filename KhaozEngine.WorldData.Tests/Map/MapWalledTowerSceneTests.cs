using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>The walls and stairs of a building come by their own shape, before it is unpacked and afterwards.</summary>
public sealed class MapWalledTowerSceneTests
{
    /// <summary>The stairs along a ring have a floor of their own. The list of the building names them there, and the index of a map knows no ring.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWindowInTheMiddle_HoldsWhatCrossesIt(bool unpacked) => Assert.Equal(
        [MapScenesWalledTower.Slope, .. unpacked ? Array.Empty<string>() : [MapScenesWalledTower.StairsAlongARing], MapScenesWalledTower.StairsAlongTheWall, MapScenesWalledTower.StairsWithoutAWall, MapScenesWalledTower.Wall, MapScenesWalledTower.Borrowed],
        WallsOfTheTower(Acquire(unpacked, MapScenesWalledTower.Middle)));

    [Fact]
    public void AWindowBesideTheBuilding_HoldsNoneOfThem() => Assert.Empty(WallsOfTheTower(Acquire(unpacked: false, MapScenesWalledTower.Beside)));

    /// <summary>No line of a leaning wall touches the window, and the wall still gets there and is refused by its name.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALeaningWall_IsRefusedByTheWindowBetweenItsChains(bool unpacked)
    {
        MapScopedSurfaces view = Acquire(unpacked, MapScenesWalledTower.Middle).SurfaceView;
        var wall = Assert.Single(Records(view).OfType<MapWallStrip>(), w => w.Id == Building + MapScenesWalledTower.Slope);
        var error = Assert.Throws<MapDocumentException>(() => MapWallStripCompiler.Compile(wall, Chain(wall.LowerChain), Chain(wall.UpperChain)));
        Assert.Equal((MapDocumentRefusal.GeometryVertexSequenceInvalid, wall.Id), (error.Reason, error.RecordId));

        MapChainResolution Chain(MapRecordRef reference) => MapBoundaryGeometry.ResolveChain((MapBoundaryChain)Records(view).Single(r => r.Id == reference.Id), view);
    }

    const string Building = "prefab/tower/Record/";

    static MapScopedScene Acquire(bool unpacked, MapSceneScope window)
    {
        var (document, assets) = MapScenesWalledTower.Build(unpacked);
        using var stored = MapDocumentSource.FromDocument(MapDocumentFile.LoadText(MapDocumentFile.SaveText(document)));
        return MapScenesWindow.Require("tower", MapScenesWindow.Open(stored, assets).Acquire(window));
    }

    static IEnumerable<string> WallsOfTheTower(MapScopedScene scene) => Records(scene.SurfaceView)
        .Where(r => r is (MapWallStrip or MapVerticalLink) && r.Id.StartsWith(Building, StringComparison.Ordinal)).Select(r => r.Id[Building.Length..]).Order();

    static IEnumerable<MapTopologyRecord> Records(MapScopedSurfaces view) =>
        view.Witness.Records.Select(r => view.TryRecord(r, out MapTopologyRecord? record, out _) ? record! : throw new InvalidOperationException(r.Id));
}
