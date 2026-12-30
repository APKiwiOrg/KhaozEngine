using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

/// <summary>How long a packed block of rows lives after a write to its list.</summary>
[Collection("AllocSensitive")]
public sealed class TileReplacedRowsTests
{
    [NativeFact]
    public void RowsThatNobodyBorrowsEndWithTheWriteThatReplacesThem()
    {
        TileLayerTests.Settle();
        var (doc, door) = Room();
        var world = TileNativeWorld.Of(doc);
        try
        {
            world.Ask();
            var before = TileNativeBlock.UsageForTests();
            for (int i = 0; i < 50; i++)
            {
                door.Rotation = (door.Rotation + 1) & 3;
                doc.FindMarker("gate")!.X = i & 7;
                world.Ask();
            }
            Assert.Equal(before, TileNativeBlock.UsageForTests());
        }
        finally { world.End(); }
    }

    [NativeFact]
    public void RowsThatAStepKeepsComeBackWithIt()
    {
        var (doc, door) = Room();
        var world = TileNativeWorld.Of(doc);
        try
        {
            var catalogs = TileWorldCatalogs.Greybox();
            string before = TileWorldHash.OfRegion(doc.GetRegion(default)!);
            world.Ask(catalogs);
            using (TileWorldStep.Begin(doc))
            {
                // Both steps note the same block, and the outer one needs it again after the inner one brought it back.
                using (TileWorldStep.Begin(doc)) Change(1);
                world.Ask(catalogs);
                Assert.Equal(before, TileWorldHash.OfRegion(doc.GetRegion(default)!));
                Change(2);
            }
            world.Ask(catalogs);
            Assert.Equal(before, TileWorldHash.OfRegion(doc.GetRegion(default)!));

            void Change(int rotation)
            {
                door.Rotation = rotation;
                doc.FindMarker("gate")!.X = 3 + rotation;
                world.Ask(catalogs);
                door.Rotation = rotation + 1;
            }
        }
        finally { world.End(); }
    }

    [NativeFact]
    public void RowsOfTheSavedContentAreStillThereWhenAnEditIsTakenBackByHand()
    {
        var (doc, door) = Room();
        doc.TrackSavedContent();
        door.Rotation = 1;
        doc.FindMarker("gate")!.X = 5;
        Assert.False(doc.SavedContent!.Matches(doc));
        door.Rotation = 0;
        doc.FindMarker("gate")!.X = 1;
        Assert.True(doc.SavedContent!.Matches(doc));
    }

    [NativeFact]
    public void RowsOfTwoRegionsOutliveAWriteToOneOfThem()
    {
        var (doc, door) = Room();
        var rows = doc.GetRegion(default)!.ObjectRows.Lend(new TileRowWriter())!;
        var twin = new TileRegion(default, 1);
        TileLoadedRows.Load(twin, rows, null);
        rows.Return();
        twin.Objects[0].Rotation = 2;
        Assert.False(rows.HasEnded);
        door.Rotation = 1;
        Assert.True(rows.HasEnded);
    }

    private static (TileWorldDocument Doc, TileObject Door) Room()
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        doc.GetOrCreateRegion(default);
        doc.SetMarker("gate", 1, 1, 0);
        for (int i = 0; i < 20; i++) doc.AddObject("tree", 10 + i, 10, 0, 0);
        return (doc, doc.AddObject("wall", 3, 3, 0, 0));
    }
}
