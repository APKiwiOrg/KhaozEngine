using System;
using System.Linq;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

/// <summary>How long a packed block of rows lives after a write to its list.</summary>
[Collection("AllocSensitive")]
public sealed class TileReplacedRowsTests
{
    public enum Reader { Handover, Hash, DirtyCheck, StepTakenBack, RefusedRows, RefusedSave, LostHandover }

    [NativeTheory]
    [InlineData(Reader.Handover)]
    [InlineData(Reader.Hash)]
    [InlineData(Reader.DirtyCheck)]
    [InlineData(Reader.StepTakenBack)]
    [InlineData(Reader.RefusedRows)]
    [InlineData(Reader.RefusedSave)]
    [InlineData(Reader.LostHandover)]
    public void RowsThatNobodyBorrowsEndWithTheWriteThatReplacesThem(Reader reader)
    {
        TileLayerTests.Settle();
        var (doc, door) = Room();
        doc.GetOrCreateRegion(new(1, 0));
        doc.SetMarker("far", 70, 1, 0);
        TileObject farDoor = doc.AddObject("wall", 70, 3, 0, 0);
        doc.TrackSavedContent();
        var world = TileNativeWorld.Of(doc);
        try
        {
            Turn(1);
            world.Ask();
            var before = TileNativeBlock.UsageForTests();
            for (int i = 2; i < 50; i++) Read(i);
            world.Ask();
            Assert.Equal(before, TileNativeBlock.UsageForTests());
        }
        finally { world.End(); }

        void Turn(int i)
        {
            door.Rotation = farDoor.Rotation = i & 3;
            doc.FindMarker("gate")!.X = 2 + (i & 3);
            doc.FindMarker("far")!.X = 70 + (i & 3);
        }

        void Read(int i)
        {
            using var step = reader == Reader.StepTakenBack ? TileWorldStep.Begin(doc) : null;
            Turn(i);
            switch (reader)
            {
                case Reader.RefusedRows:
                    // The rows of the first region and the objects of the second are packed by then.
                    TileNativeBlock.FailCreationAfterForTests(3);
                    Assert.Throws<OutOfMemoryException>(() => { world.Ask(); });
                    TileNativeBlock.FailNextCreationForTests();
                    Assert.Throws<OutOfMemoryException>(() => { TileWorldHash.OfRegion(doc.GetRegion(new(1, 0))!); });
                    return;
                case Reader.RefusedSave:
                    TileNativeBlock.FailCreationAfterForTests(3);
                    Assert.Throws<OutOfMemoryException>(() => { _ = new TileSavedContent(doc); });
                    return;
                case Reader.LostHandover:
                    world.FailAfterPrepareForTests();
                    Assert.Throws<InvalidOperationException>(() => { world.Ask(); });
                    return;
                case Reader.Hash:
                    TileWorldHash.OfRegion(doc.GetRegion(default)!);
                    return;
                default:
                    world.Ask();
                    if (reader == Reader.DirtyCheck) Assert.False(doc.SavedContent!.Matches(doc));
                    return;
            }
        }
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
    public void ADirtyCheckRefusesRowsThatFitInNoBlockBeforeItWritesThemOut()
    {
        var (doc, door) = Room();
        doc.TrackSavedContent();
        door.Tags = Enumerable.Repeat(new string('x', 1 << 20), 2048).ToArray();
        Assert.Throws<TileRowSizeException>(() => doc.SavedContent!.Matches(doc));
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
