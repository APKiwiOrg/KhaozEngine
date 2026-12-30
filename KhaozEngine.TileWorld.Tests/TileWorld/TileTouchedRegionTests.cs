using KhaozEngine.TileWorld;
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
}
