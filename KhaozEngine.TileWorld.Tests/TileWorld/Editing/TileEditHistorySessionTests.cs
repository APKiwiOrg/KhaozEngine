using System;
using System.Linq;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Editing;

public sealed class TileEditHistorySessionTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(10)]
    [Trait("Issue", "2300")]
    public void Every_stroke_in_one_region_can_be_undone_and_redone(int count)
    {
        TileWorldDocument doc = TileWorldTestData.FlatWorld(1);
        var history = new TileEditHistory();
        string[] expected = new string[count + 1];
        expected[0] = TileWorldHash.OfWorld(doc);
        for (int i = 0; i < count; i++)
        {
            history.Execute(doc, Paint(4 + i, (ushort)(2 + i)));
            expected[i + 1] = TileWorldHash.OfWorld(doc);
        }
        for (int i = count - 1; i >= 0; i--)
        {
            Assert.True(history.Undo(doc));
            Assert.Equal(expected[i], TileWorldHash.OfWorld(doc));
        }
        for (int i = 1; i <= count; i++)
        {
            Assert.True(history.Redo(doc));
            Assert.Equal(expected[i], TileWorldHash.OfWorld(doc));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [Trait("Issue", "2300")]
    public void History_replays_across_saves_and_region_reloads(bool lazy, bool duplicates)
    {
        using var temp = new TempDir();
        string path = temp.Sub("world");
        RegionCoord a = default, b = new(1, 0);
        TileWorldDocument initial = TileWorldTestData.FlatWorld(1, a, b);
        var left = initial.AddObject("tree", 3, 3, 0, 0);
        var right = initial.AddObject("tree", 66, 3, 0, 0);
        initial.SetMarker("gate", 5, 6, 0);
        if (duplicates)
        {
            right.Id = left.Id;
            initial.GetRegion(b)!.Markers.Add(new TileMarker { Name = "gate", X = 66, Z = 6, Plane = 0 });
        }
        TileWorldFile.Save(initial, path);
        TileWorldDocument doc = lazy ? TileWorldSource.Open(path).Document : TileWorldFile.Load(path);
        TileWorldSource source = doc.Source!;
        Assert.NotNull(source.EnsureLoaded(a));
        var history = new TileEditHistory();
        var catalogs = TileWorldCatalogs.Greybox();
        var place = new PlaceObjectCommand(catalogs, "tree", 4, 4, 0, 0);
        string[] worlds = new string[8];
        worlds[0] = TileWorldHash.OfWorld(doc);
        history.Execute(doc, Paint(3, 2));
        worlds[1] = TileWorldHash.OfWorld(doc);
        Assert.NotNull(source.EnsureLoaded(b));
        history.Execute(doc, new RemoveMarkerCommand("gate"));
        worlds[2] = TileWorldHash.OfWorld(doc);
        history.Execute(doc, new SnapshotRectCommand("Remove left tree", new(3, 3, 1, 1), [0],
            d => d.GetRegion(a)!.Objects.RemoveAt(0)));
        worlds[3] = TileWorldHash.OfWorld(doc);
        history.Execute(doc, place);
        worlds[4] = TileWorldHash.OfWorld(doc);
        long firstPlacement = place.ObjectId!.Value;
        history.Execute(doc, new MoveObjectCommand(catalogs, firstPlacement, 68, 4, 0));
        worlds[5] = TileWorldHash.OfWorld(doc);
        TileWorldFile.Save(doc, path);
        Assert.True(source.Unload(b));
        history.Execute(doc, place);
        Assert.NotEqual(firstPlacement, place.ObjectId);
        Assert.NotNull(source.EnsureLoaded(b));
        worlds[6] = TileWorldHash.OfWorld(doc);
        history.Execute(doc, Paint(66, 3));
        worlds[7] = TileWorldHash.OfWorld(doc);

        for (int i = worlds.Length - 2; i >= 0; i--)
        {
            Reload();
            Assert.True(history.Undo(doc));
            Assert.Equal(worlds[i], TileWorldHash.OfWorld(doc));
        }
        Assert.Equal(duplicates ? 2 : 1, doc.AllObjects().Count(o => o.Id == left.Id));
        Assert.Equal(duplicates ? 2 : 1, doc.AllMarkers().Count(m => m.Name == "gate"));

        for (int i = 1; i < worlds.Length; i++)
        {
            Reload();
            Assert.True(history.Redo(doc));
            Assert.Equal(worlds[i], TileWorldHash.OfWorld(doc));
        }

        var choices = new Random(2300);
        int position = worlds.Length - 1;
        for (int i = 0; i < 12; i++)
        {
            if (choices.Next(2) == 0) Reload();
            bool undo = position == worlds.Length - 1 || position > 0 && choices.Next(2) == 0;
            Assert.True(undo ? history.Undo(doc) : history.Redo(doc));
            position += undo ? -1 : 1;
            Assert.Equal(worlds[position], TileWorldHash.OfWorld(doc));
        }

        void Reload()
        {
            TileWorldFile.Save(doc, path);
            Assert.True(source.Unload(a));
            Assert.True(source.Unload(b));
            Assert.NotNull(source.EnsureLoaded(b));
            Assert.NotNull(source.EnsureLoaded(a));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Issue", "2300")]
    public void Only_an_overlap_refuses_undo_and_neither_loses_later_paint(bool overwrite)
    {
        TileWorldDocument doc = TileWorldTestData.FlatWorld(1);
        var history = new TileEditHistory();
        history.Execute(doc, Paint(4, 2));
        int painted = overwrite ? 4 : 5;
        doc.SetUnderlay(painted, 4, 0, 3);

        if (overwrite)
        {
            var refusal = Assert.Throws<TileWorldException>(() => history.Undo(doc));
            Assert.Equal(TileWorldRefusal.EditConflict, refusal.Reason);
            Assert.Equal(new TileCoord(4, 4, 0), refusal.Tile);
            Assert.Equal((1, 0), (history.UndoDepth, history.RedoDepth));
        }
        else
        {
            Assert.True(history.Undo(doc));
            Assert.Equal((ushort)1, doc.GetUnderlay(4, 4, 0));
        }

        Assert.Equal((ushort)3, doc.GetUnderlay(painted, 4, 0));
    }

    [Fact]
    [Trait("Issue", "2300")]
    public void A_redo_and_save_keep_direct_writes_in_other_parts_of_the_world()
    {
        using var temp = new TempDir();
        RegionCoord a = default, b = new(1, 0);
        TileWorldDocument doc = TileWorldTestData.FlatWorld(1, a, b);
        long id = doc.AddObject("tree", 68, 4, 0, 0).Id;
        var history = new TileEditHistory();
        history.Execute(doc, Paint(4, 2));
        Assert.True(history.Undo(doc));
        doc.SetUnderlay(68, 4, 0, 3);
        doc.DisplayName = "Retained";
        doc.FindObject(id)!.Rotation = 3;

        Assert.True(history.Redo(doc));
        TileWorldFile.Save(doc, temp.Path);
        TileWorldDocument loaded = TileWorldFile.Load(temp.Path);

        Assert.Equal((ushort)2, loaded.GetUnderlay(4, 4, 0));
        Assert.Equal((ushort)3, loaded.GetUnderlay(68, 4, 0));
        Assert.Equal("Retained", loaded.DisplayName);
        Assert.Equal(3, loaded.FindObject(id)!.Rotation);
    }

    [Fact]
    [Trait("Issue", "2300")]
    public void Clearing_history_preserves_the_current_saved_position_and_content()
    {
        TileWorldDocument doc = TileWorldTestData.FlatWorld(1);
        var editor = new TileEditingDocument(doc, TileWorldCatalogs.Greybox());
        editor.Execute(Paint(4, 2));
        editor.MarkSaved();
        editor.History.Clear();

        Assert.Equal((0, 0), (editor.History.UndoDepth, editor.History.RedoDepth));
        Assert.False(editor.IsDirty);
        Assert.Equal((ushort)2, doc.GetUnderlay(4, 4, 0));

        editor.Execute(Paint(4, 3));
        editor.History.Clear();
        Assert.True(editor.IsDirty);
        Assert.Equal((ushort)3, doc.GetUnderlay(4, 4, 0));
    }

    static SetTilesCommand Paint(int x, ushort value) =>
        new(new(x, 4, 1, 1), 0, value, null, null, null, null);
}
