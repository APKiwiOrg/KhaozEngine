using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Support;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

public sealed class MapUnevenCellSceneTests
{
    [Fact]
    public void APlaceJustBesideAMetre_StandsInItsRoomOverCellsOfManyDigits()
    {
        var (document, assets) = MapScenesUnevenCells.Cave();
        using var stored = MapDocumentSource.FromDocument(document);
        MapScopedScene scene = MapScenesWindow.Require("the cave", MapScenesWindow.Open(stored, assets).Acquire(MapScenesUnevenCells.InTheCave));
        var place = new MapFramePoint(WorldFrame.Origin, new(1e-7f, 1, -.5f));
        MapSupportResult stand = new MapSupportQuery(scene.SurfaceView).Select(new(place, null, null, null, 2, 2, null));
        Assert.Equal((MapSupportStatus.Supported, "cave"), (stand.Status, stand.SpaceId));
        MapMembershipResult room = new MapSpaceMembership(scene.SurfaceView).Query(place);
        Assert.Equal((MapMembershipStatus.Resolved, "cave"), (room.Status, room.SpaceId));
    }
}
