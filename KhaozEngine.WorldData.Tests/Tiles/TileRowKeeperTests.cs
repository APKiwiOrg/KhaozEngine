using System;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

public sealed class TileRowKeeperTests
{
    [NativeFact]
    public void DetachedEditsDiscardRowsAndLeaveAlreadyLentBytesIntact()
    {
        var document = new TileWorldDocument();
        TileRegion region = document.GetOrCreateRegion(default);
        var item = new TileObject { ArchetypeId = "tree" };
        var marker = new TileMarker { Name = "door" };
        region.Objects.Add(item);
        region.Markers.Add(marker);
        var writer = new TileRowWriter();
        var objects = region.ObjectRows.Lend(writer)!;
        var markers = region.MarkerRows.Lend(writer)!;
        Assert.True(document.RemoveRegion(region.Coord));
        ulong time = document.Now;

        item.ArchetypeId = "shrub";
        marker.Name = "window";
        Assert.Equal(time, document.Now);
        Assert.False(region.ObjectRows.IsMarked);
        Assert.False(region.MarkerRows.IsMarked);
        Assert.Equal((0UL, 0UL), (region.ObjectRows.Token, region.MarkerRows.Token));
        Assert.Equal("tree", TilePackedRowReader.Object(objects, 0).ArchetypeId);
        Assert.Equal("door", TilePackedRowReader.Marker(markers, 0).Name);
        Assert.Equal("shrub", TilePackedRowReader.Object(region.ObjectRows.Lend(writer)!, 0).ArchetypeId);
        Assert.Equal("window", TilePackedRowReader.Marker(region.MarkerRows.Lend(writer)!, 0).Name);
    }
}
