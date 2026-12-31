using System;
using System.Linq;
using System.Runtime.CompilerServices;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;

namespace KhaozEngine.Tests.TileWorld;

/// <summary>What the document keeps about written regions stays true when a write is taken back or repeated.</summary>
public sealed class TileTouchedRegionTests
{
    [Fact]
    [Trait("Issue", "2467")]
    public void AFailedStepKeepsAnEarlierChangeInTheNextHandOver()
    {
        var world = TileWorldTestData.FlatWorld(1, default, new RegionCoord(1, 0));
        var writer = new TileRowWriter();
        ulong from = world.Collect(null, null, writer).At;
        world.SetUnderlay(1, 1, 0, 2);

        using (TileWorldStep.Begin(world)) world.SetUnderlay(TileRegion.Size + 1, 1, 0, 2);

        var handover = world.Collect(new(from), null, writer);
        Assert.Equal(default, Assert.Single(handover.Loaded).Region.Coord);
    }

    [Fact]
    [Trait("Issue", "2467")]
    public void SavedContentIsComparedAgainAfterEachAnswer()
    {
        var world = TileWorldTestData.FlatWorld(1);
        world.TrackSavedContent();
        ushort saved = world.GetUnderlay(1, 1, 0);

        for (int round = 0; round < 2; round++)
        {
            Write(2);
            Assert.False(world.SavedContent!.Matches(world));
            Write(saved);
            Assert.True(world.SavedContent!.Matches(world));
        }

        using (TileWorldStep.Begin(world))
        {
            world.SetUnderlay(1, 1, 0, 2);
            Assert.False(world.SavedContent!.Matches(world));
        }
        Assert.True(world.SavedContent!.Matches(world));

        void Write(ushort material)
        {
            using var step = TileWorldStep.Begin(world);
            world.SetUnderlay(1, 1, 0, material);
            step.Keep();
        }
    }

    [Fact]
    [Trait("Issue", "2467")]
    public void ASaveThatInstallsAnOlderCaptureStillSeesTheLaterEdit()
    {
        using var tmp = new TempDir();
        string home = tmp.Sub("home");
        var world = TileWorldTestData.FlatWorld(1);
        TileWorldFile.Save(world, home);
        world.TrackSavedContent();
        using (var lease = TileSaveLock.Acquire(home, create: false))
        using (var pending = TilePendingSave.Prepare(world, lease, TileNativeVersionSave.Instance, force: false, replace: false))
        {
            using (var step = TileWorldStep.Begin(world))
            {
                world.SetUnderlay(1, 1, 0, 2);
                step.Keep();
            }
            pending.ThrowIfFailed(pending.Commit());
        }

        Assert.False(world.SavedContent!.Matches(world));
    }

    [Fact]
    [Trait("Issue", "2467")]
    public void AMarkerIsFoundByItsNameAfterDirectAndTakenBackRenames()
    {
        var world = TileWorldTestData.FlatWorld(1);
        var marker = world.SetMarker("gate", 1, 1, 0);
        Assert.Same(marker, world.FindMarker("gate"));

        marker.Name = "door";
        Assert.Same(marker, world.FindMarker("door"));
        using (TileWorldStep.Begin(world))
        {
            marker.Name = "hatch";
            Assert.Same(marker, world.FindMarker("hatch"));
        }

        Assert.Null(world.FindMarker("hatch"));
        Assert.Same(marker, world.FindMarker("door"));
        Assert.True(world.RemoveMarker("door"));
        Assert.Null(world.FindMarker("door"));
    }

    [Theory]
    [InlineData("deleted")]
    [InlineData("in a region that a taken back step made")]
    [InlineData("set in a taken back step")]
    public void ALookedUpMarkerNameIsLetGoWithItsMarker(string marker)
    {
        var world = TileWorldTestData.FlatWorld(1, new RegionCoord(5, 5));

        WeakReference name = LookUpAndDrop(world, marker);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(name.IsAlive);
        GC.KeepAlive(world);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference LookUpAndDrop(TileWorldDocument world, string marker)
        {
            string name = Guid.NewGuid().ToString();
            if (marker != "in a region that a taken back step made") world.GetOrCreateRegion(default);
            if (marker == "deleted")
            {
                Set();
                Assert.True(world.DeleteRegion(default));
            }
            else
                using (TileWorldStep.Begin(world))
                {
                    world.GetOrCreateRegion(default);
                    Set();
                }
            return new(name);

            void Set()
            {
                world.SetMarker(name, 1, 1, 0);
                Assert.NotNull(world.FindMarker(name));
            }
        }
    }

    [Fact]
    [Trait("Issue", "2467")]
    public void AMarkerOfATakenBackDeleteIsFoundAfterALookupDuringTheStep()
    {
        var world = TileWorldTestData.FlatWorld(1, default, new RegionCoord(1, 0));
        var marker = world.SetMarker("gate", 1, 1, 0);

        using (TileWorldStep.Begin(world))
        {
            world.DeleteRegion(default);
            Assert.Null(world.FindMarker("gate"));
        }

        Assert.Same(marker, world.FindMarker("gate"));
        world.SetMarker("gate", TileRegion.Size + 1, 1, 0);
        Assert.Single(world.AllMarkers(), item => item.Name == "gate");
    }

    [Fact]
    [Trait("Issue", "2467")]
    public void ATakenBackDeleteLeavesTheSourceMarkerToTheNextDelete()
    {
        using var tmp = new TempDir();
        string home = tmp.Sub("home");
        var made = TileWorldTestData.FlatWorld(1);
        made.SetMarker("gate", 1, 1, 0);
        TileWorldFile.Save(made, home);
        var source = TileWorldSource.Open(home);
        source.EnsureLoaded(default(RegionCoord));

        using (TileWorldStep.Begin(source.Document)) source.Document.DeleteRegion(default);
        Assert.True(source.Document.DeleteRegion(default));

        Assert.Null(source.FindMarker("gate"));
    }

    [Fact]
    [Trait("Issue", "2467")]
    public void ATakenBackUnloadIsNotHeldAgainstALaterUndo()
    {
        using var tmp = new TempDir();
        string home = tmp.Sub("home");
        var made = TileWorldTestData.FlatWorld(1);
        long id = made.AddObject("tree", 1, 1, 0, 0).Id;
        TileWorldFile.Save(made, home);
        var source = TileWorldSource.Open(home);
        source.EnsureLoaded(default(RegionCoord));
        var world = source.Document;
        using (TileWorldStep.Begin(world)) Assert.True(source.Unload(default));

        var history = new TileEditHistory();
        history.Execute(world, new RemoveObjectCommand(TileWorldTestData.EditingCatalogs(), id));

        Assert.True(history.Undo(world));
        Assert.NotNull(world.FindObject(id));
    }

    [Fact]
    [Trait("Issue", "2467")]
    public void ATakenBackLoadStillCountsItsRegionWhenItComesAgain()
    {
        using var tmp = new TempDir();
        string home = tmp.Sub("home");
        var east = new RegionCoord(1, 0);
        var made = TileWorldTestData.FlatWorld(1, default, east);
        long id = made.AddObject("tree", 1, 1, 0, 0).Id;
        made.GetRegion(east)!.Objects.Add(new() { Id = id, ArchetypeId = "tree", X = TileRegion.Size + 1, Z = 1 });
        TileWorldFile.Save(made, home);
        var source = TileWorldSource.Open(home);
        source.EnsureLoaded(default(RegionCoord));
        var world = source.Document;
        using (TileWorldStep.Begin(world)) source.EnsureLoaded(east);
        source.EnsureLoaded(east);

        var history = new TileEditHistory();
        history.Execute(world, new RemoveObjectCommand(TileWorldTestData.EditingCatalogs(), id));

        Assert.True(history.Undo(world));
        Assert.Equal(2, world.AllObjects().Count(item => item.Id == id));
    }
}
