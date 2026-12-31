using System;
using System.IO;
using System.Linq;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

/// <summary>What a document looks like when native code has no memory for a layer: as it was, without a mark, and the next try works.</summary>
public sealed class TileLayerOutOfMemoryTests
{
    private const int X = 5, Z = 6;

    private static object[] Values(TileWorldDocument document) =>
        [.. Enumerable.Range(0, 2).Select(plane => (object)(document.CornerHeightCm(X, Z, plane), document.GetUnderlay(X, Z, plane),
            document.GetOverlay(X, Z, plane), document.GetOverlayShape(X, Z, plane), document.GetOverlayRotation(X, Z, plane), document.GetSettings(X, Z, plane)))];

    private static void Set(TileWorldDocument document, string setter, int value)
    {
        switch (setter)
        {
            case "underlay": document.SetUnderlay(X, Z, 0, (ushort)value); break;
            case "overlay": document.SetOverlay(X, Z, 1, (ushort)value); break;
            case "shape": document.SetOverlayShape(X, Z, 0, (TileOverlayShape)value); break;
            case "rotation": document.SetOverlayRotation(X, Z, 1, value); break;
            case "settings": document.SetSettings(X, Z, 0, (TileSettings)value); break;
            case "corner": document.SetCornerHeightCm(X, Z, 0, (short)value); break;
            case "corner above": document.SetCornerHeightCm(X, Z, 1, (short)value); break;
            case "derived heights": document.FillDerivedHeights(document.GetRegion(default)!, 1); break;
            default: throw new ArgumentOutOfRangeException(nameof(setter));
        }
    }

    // A failure that the action did not use up must not reach the next test on this thread.
    private static void WithoutMemory(Action action)
    {
        TileNativeBlock.FailNextCreationForTests();
        try { Assert.Throws<OutOfMemoryException>(action); }
        finally { TileNativeBlock.FailNextCreationForTests(false); }
    }

    /// <summary>A second document over the same layers, as a build takes it.</summary>
    private static TileWorldDocument Snapshot(TileWorldDocument document)
    {
        var snapshot = new TileWorldDocument { PlaneCount = document.PlaneCount, PlaneHeight = document.PlaneHeight };
        foreach (var (from, to) in document.GetRegion(default)!.Planes.Zip(snapshot.GetOrCreateRegion(default).Planes))
            (to.Heights, to.Underlay, to.Overlay, to.OverlayShape, to.OverlayRotation, to.Settings) = (from.Heights?.Copy(), from.Underlay?.Copy(),
                from.Overlay?.Copy(), from.OverlayShape?.Copy(), from.OverlayRotation?.Copy(), from.Settings?.Copy());
        return snapshot;
    }

    [NativeTheory]
    [InlineData("underlay")]
    [InlineData("overlay")]
    [InlineData("shape")]
    [InlineData("rotation")]
    [InlineData("settings")]
    [InlineData("corner")]
    [InlineData("corner above")]
    [InlineData("derived heights")]
    public void AWriteWithoutMemoryLeavesNoMarkAndNoValue(string setter)
    {
        var document = new TileWorldDocument { PlaneCount = 2 };
        var region = document.GetOrCreateRegion(default);

        // The first layer cannot be made.
        FailThenWrite(1);
        // The layer is there and a snapshot shares it, so the write has to move it and cannot.
        var snapshot = Snapshot(document);
        object[] before = Values(snapshot);
        FailThenWrite(2);
        Assert.Equal(before, Values(snapshot));
        Assert.NotEqual(before, Values(document));

        void FailThenWrite(int value)
        {
            bool empty = region.Planes.All(plane => plane.IsEmpty);
            region.Dirty = false;
            // The filled values follow the height of a plane, so another height gives other values.
            if (setter == "derived heights") document.PlaneHeight = value;
            object[] old = Values(document);
            var clock = (document.Now, region.ChangedAt, region.EditedAt);
            WithoutMemory(() => Set(document, setter, value));
            Assert.False(region.Dirty);
            Assert.Equal(clock, (document.Now, region.ChangedAt, region.EditedAt));
            Assert.Equal(empty, region.Planes.All(plane => plane.IsEmpty));
            Assert.Equal(old, Values(document));

            Set(document, setter, value);
            Assert.True(region.Dirty);
            Assert.False(region.Planes.All(plane => plane.IsEmpty));
            Assert.Equal(clock.Now + 1, document.Now);
            Assert.Equal((document.Now, document.Now), (region.ChangedAt, region.EditedAt));
        }
    }

    [NativeFact]
    public void AFileWithoutMemoryLoadsNothingAndThenLoads()
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        string world = Path.Combine(files.Directory, "world");
        var saved = new TileWorldDocument { Id = "memory", PlaneCount = 2 };
        saved.GetOrCreateRegion(default);
        saved.SetUnderlay(X, Z, 0, 3);
        TileWorldFile.Save(saved, world);

        WithoutMemory(() => TileWorldFile.Load(world));
        Assert.Equal(Values(saved), Values(TileWorldFile.Load(world)));

        var streamed = TileWorldSource.Open(world);
        WithoutMemory(() => streamed.EnsureLoaded(default(RegionCoord)));
        Assert.Equal((true, false), (streamed.IsKnown(default), streamed.IsLoaded(default)));
        Assert.NotNull(streamed.EnsureLoaded(default(RegionCoord)));
        Assert.Equal(Values(saved), Values(streamed.Document));
    }

    [NativeFact]
    public void AnEditWithoutMemoryRollsBackAnObjectAddedBeforeItsFirstLayer()
    {
        var document = new TileWorldDocument { PlaneCount = 2 };
        var region = document.GetOrCreateRegion(default);
        var editing = new TileEditingDocument(document, TileWorldCatalogs.Greybox());
        region.Dirty = false;
        var stamps = (region.ChangedAt, region.EditedAt);
        bool added = false;
        var area = new TileRect(X, Z, 1, 1);
        var edit = new SnapshotRectCommand("edit", area, [0], doc =>
        {
            doc.AddObject("tree", X, Z, 0, 0);
            added = true;
            doc.SetUnderlay(X, Z, 0, 3);
        });

        WithoutMemory(() => editing.Execute(edit));

        Assert.True(added);
        Assert.Empty(document.AllObjects());
        Assert.True(region.Plane(0).IsEmpty);
        Assert.False(region.Dirty);
        Assert.Equal(stamps, (region.ChangedAt, region.EditedAt));
        Assert.Equal((0, 0), (editing.History.UndoDepth, editing.History.RedoDepth));

        editing.Execute(new SnapshotRectCommand("place tree", area, [0], doc => doc.AddObject("tree", X, Z, 0, 0)));
        Assert.Single(document.AllObjects());
        Assert.True(editing.Undo());
        Assert.Empty(document.AllObjects());
        Assert.Equal((0, 1), (editing.History.UndoDepth, editing.History.RedoDepth));
    }

    [NativeFact]
    public void AnUndoWithoutMemoryKeepsItsStep()
    {
        var document = new TileWorldDocument { PlaneCount = 2 };
        var region = document.GetOrCreateRegion(default);
        document.SetUnderlay(X, Z, 0, 3);
        object[] before = Values(document);
        var editing = new TileEditingDocument(document, TileWorldCatalogs.Greybox());
        editing.Execute(new SetTilesCommand(new(X, Z, 2, 2), 0, 9, null, null, null, null));
        object[] after = Values(document);

        FailThenMove(editing.Undo, after, before, (1, 0), (0, 1));
        FailThenMove(editing.Redo, before, after, (0, 1), (1, 0));

        void FailThenMove(Func<bool> move, object[] from, object[] to, (int, int) steps, (int, int) moved)
        {
            var snapshot = Snapshot(document);
            region.Dirty = false;
            WithoutMemory(() => move());
            Assert.Equal((steps, false), ((editing.History.UndoDepth, editing.History.RedoDepth), region.Dirty));
            Assert.Equal(from, Values(document));

            Assert.True(move());
            Assert.Equal((moved, true), ((editing.History.UndoDepth, editing.History.RedoDepth), region.Dirty));
            Assert.Equal(to, Values(document));
            Assert.Equal(from, Values(snapshot));
        }
    }
}
