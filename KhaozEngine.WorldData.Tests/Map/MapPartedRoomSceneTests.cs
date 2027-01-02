using System;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;
using static KhaozEngine.Tests.WorldData.MapScenes.MapScenesPartedRoom;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>A public map whose room and ring would be stored in two patches.</summary>
public sealed class MapPartedRoomSceneTests
{
    [Fact]
    public void TheEditThatPartsThem_IsRefused()
    {
        Refused([], RingAway);
        Refused([], RoomUp, RingAway);
        Refused([RingAway], RoomUp);

        static void Refused(MapRecordAnchorMove[] before, params MapRecordAnchorMove[] moves)
        {
            var (document, assets) = Build(before);
            AssertParted(() => MapDocumentTerrainEdits.Prepare(document, assets, new MapReanchorRecords(moves)));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMapThatPartsThem_IsNeitherSavedNorShown(bool roomMovedToo)
    {
        var (document, assets) = Build(roomMovedToo ? [RingAway, RoomUp] : [RingAway]);
        AssertParted(() => MapDocumentFile.SaveText(document));
        MapDocument stored = MapDocumentFile.LoadText(MapSurfaceIncidenceCase.Text(document));
        foreach (MapSceneScope window in new[] { OverTheRoom, OverTheRing })
        {
            AssertParted(() => MapScopedSurfaces.Acquire(MapDocumentSurfaceSource.Capture(stored), window.Surfaces, []));
            using var source = MapDocumentSource.FromDocument(stored);
            Assert.Equal(MapSceneStatus.Corrupt, MapScenesWindow.Open(source, assets).Acquire(window).Status);
        }
    }

    static void AssertParted(Func<object> read)
    {
        var error = Assert.Throws<MapDocumentException>(read);
        Assert.Equal((MapDocumentRefusal.SpacePrismPatchMismatch, Room), (error.Reason, error.SpaceId));
    }
}
