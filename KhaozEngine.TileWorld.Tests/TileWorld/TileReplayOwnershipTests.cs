using System;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

public sealed class TileReplayOwnershipTests
{
    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public void AfterCrossWorldRollbackTheEditorFindsItsOwnObject(bool? keepOuter)
    {
        var world = new TileWorldDocument();
        var local = world.GetOrCreateRegion(default);
        var other = new TileWorldDocument();
        var foreign = other.GetOrCreateRegion(default);
        var transferred = world.AddObject("tree", 3, 3, 0, 0, ["original"]);
        var history = new TileEditHistory();
        using (var outer = keepOuter.HasValue ? TileWorldStep.Begin(world) : null)
        {
            var fail = new SnapshotRectCommand("Transfer", new(3, 3, 1, 1), [0], _ =>
            {
                Assert.True(local.Objects.Remove(transferred));
                foreign.Objects.Add(transferred);
                throw new InvalidOperationException();
            });
            Assert.Throws<InvalidOperationException>(() => Execute(fail));
            Assert.Same(transferred, Assert.Single(foreign.Objects));
            Assert.NotSame(transferred, Assert.Single(local.Objects));
            Execute(new SetObjectTagsCommand(transferred.Id, ["local"]));
            Assert.Equal("local", Assert.Single(Assert.Single(local.Objects).Tags!));
            Assert.Equal("original", Assert.Single(transferred.Tags!));
            if (keepOuter == true) outer!.Keep();
        }
        var restored = Assert.Single(local.Objects);
        Assert.Same(restored, world.FindObject(transferred.Id));
        Assert.Equal(keepOuter == false ? "original" : "local", Assert.Single(restored.Tags!));
        world.MoveObject(transferred.Id, 4, 3, 0);
        Assert.Equal(4, restored.X);
        Assert.Equal(3, transferred.X);
        Assert.True(world.RemoveObject(transferred.Id));
        Assert.Empty(local.Objects);
        Assert.Same(transferred, Assert.Single(foreign.Objects));

        void Execute(ITileCommand command)
        {
            if (keepOuter.HasValue) command.Apply(world);
            else history.Execute(world, command);
        }
    }

    [Fact]
    public void AfterCrossWorldRollbackMarkerEditsStayInTheirWorld()
    {
        var world = new TileWorldDocument();
        var local = world.GetOrCreateRegion(default);
        var other = new TileWorldDocument();
        var foreign = other.GetOrCreateRegion(default);
        var transferred = world.SetMarker("gate", 3, 3, 0, ["original"]);
        using (TileWorldStep.Begin(world))
        {
            Assert.True(local.Markers.Remove(transferred));
            foreign.Markers.Add(transferred);
        }
        var restored = Assert.Single(local.Markers);
        Assert.Same(restored, world.FindMarker("gate"));
        restored.Tags![0] = "local";
        Assert.Same(transferred, other.FindMarker("gate"));
        Assert.Equal("original", Assert.Single(transferred.Tags!));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AReplayKeepsLiveRowsWhenItsMoveCreatesOrDeletesARegion(bool createDestination)
    {
        var world = new TileWorldDocument();
        var source = world.GetOrCreateRegion(default);
        var destination = new RegionCoord(1, 0);
        if (!createDestination) world.GetOrCreateRegion(destination);
        var item = world.AddObject("tree", 3, 3, 0, 0);
        var marker = world.SetMarker("gate", 3, 3, 0);
        var history = new TileEditHistory();
        var move = new SnapshotRectCommand("Transfer", new(3, 3, 65, 1), [0], doc =>
        {
            var east = doc.GetOrCreateRegion(destination);
            doc.MoveObject(item.Id, 67, 3, 0);
            Assert.True(source.Markers.Remove(marker));
            marker.X = 67;
            east.Markers.Add(marker);
            if (!createDestination) doc.DeleteRegion(source.Coord);
        });
        history.Execute(world, move);
        Assert.Same(item, world.FindObject(item.Id));
        Assert.Same(marker, world.FindMarker(marker.Name));
        Assert.True(history.Undo(world));
        Assert.Same(item, Assert.Single(world.GetRegion(source.Coord)!.Objects));
        Assert.Same(marker, Assert.Single(world.GetRegion(source.Coord)!.Markers));
        Assert.Equal(3, item.X);
        Assert.Equal(3, marker.X);
        Assert.True(history.Redo(world));
        Assert.Same(item, Assert.Single(world.GetRegion(destination)!.Objects));
        Assert.Same(marker, Assert.Single(world.GetRegion(destination)!.Markers));
        Assert.Equal(67, item.X);
        Assert.Equal(67, marker.X);
    }
}
