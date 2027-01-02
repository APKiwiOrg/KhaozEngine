using System.Linq;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Tests.WorldData.MapScenes;
using Xunit;

namespace KhaozEngine.Tests.WorldData.MapReading;

/// <summary>What a window costs depends on what lies under it, and not on how far the map goes on.</summary>
public sealed class MapRoomRowSceneTests
{
    [Theory]
    [InlineData(RowLead.None, false, false)]
    [InlineData(RowLead.None, false, true)]
    [InlineData(RowLead.None, true, false)]
    [InlineData(RowLead.None, true, true)]
    [InlineData(RowLead.Walls, false, false)]
    [InlineData(RowLead.Walls, false, true)]
    [InlineData(RowLead.Walls, true, false)]
    [InlineData(RowLead.Walls, true, true)]
    [InlineData(RowLead.Stairs, false, false)]
    [InlineData(RowLead.Stairs, false, true)]
    [InlineData(RowLead.Stairs, true, false)]
    [InlineData(RowLead.Stairs, true, true)]
    [InlineData(RowLead.Parents, false, false)]
    [InlineData(RowLead.Parents, false, true)]
    public void FiftyRoomsInARow_CostNoMoreThanFive(RowLead lead, bool toTheWest, bool posed)
    {
        foreach (bool floorsAlone in new[] { false, true })
            Assert.Equal(Cost(5, floorsAlone), Cost(50, floorsAlone));

        (long Reads, string Patches, string Records) Cost(int rooms, bool floorsAlone)
        {
            var window = Acquire(rooms, toTheWest, lead, posed, floorsAlone);
            Assert.True(window.Status == MapSceneStatus.CompleteForScope, string.Join('|', window.Findings));
            var view = window.Scene!.SurfaceView;
            return (window.Work.PayloadReads, string.Join(',', view.Witness.Present.Select(p => p.Key)), string.Join(',', view.Witness.Records.Select(r => r.Id)));
        }
    }

    /// <summary>A parent is the space around a room, so this depth is the nesting of rooms and not their number. Each level costs one patch, up to the limit that names itself.</summary>
    [Fact]
    public void RoomsInsideEachOther_CostOnePatchForEachLevel()
    {
        int[] levels = [3, 4, 5, 6, 7, 8, 9];
        int alone = Patches(3, RowLead.None);
        Assert.Equal(levels.Select(rooms => alone + rooms - 3), levels.Select(rooms => Patches(rooms, RowLead.Parents)));
        var deeper = Acquire(10, toTheWest: true, RowLead.Parents, posed: false);
        Assert.Equal(MapSceneStatus.CapacityExceeded, deeper.Status);
        Assert.Equal(new MapSceneCapacity("MaxRecordDepth", 9, 8), deeper.Capacity);

        static int Patches(int rooms, RowLead lead) => Acquire(rooms, toTheWest: true, lead, posed: false).Scene!.SurfaceView.Witness.Present.Count;
    }

    static MapScopedSceneResult Acquire(int rooms, bool toTheWest, RowLead lead, bool posed, bool floorsAlone = false)
    {
        var (document, assets) = MapScenesRoomRow.Build(rooms, toTheWest, lead, posed);
        using var stored = MapDocumentSource.FromDocument(MapDocumentFile.LoadText(MapDocumentFile.SaveText(document)));
        return MapScenesWindow.Open(stored, assets).Acquire(MapScenesRoomRow.Window(toTheWest, floorsAlone));
    }
}
