using KhaozEngine.TileEdit;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;

namespace KhaozEngine.Tests.TileEdit;

[Trait("Issue", "2414")]
public sealed class TileEditSavedContentTests
{
    [Fact]
    public void Exact_stamp_undo_is_clean_but_a_replayed_stamp_at_the_saved_depth_is_dirty()
    {
        using var tmp = new TempDir();
        string path = tmp.Sub("world");
        var session = TileEditSaveOutcomeTests.Open(tmp, new(tmp));
        var document = session.Editing!.Document;
        var prefab = new TilePrefab
        {
            Width = 1, Height = 1, PlaneCount = 1, Planes = [null], Objects = [new() { ArchetypeId = "tree" }],
        };
        long before = document.NextObjectId;

        session.Execute(_ => TileEditOps.PlacePrefab(prefab, 10, 10, 0, 0));
        Assert.False(session.Undo().Dirty);
        Assert.Empty(document.AllObjects());
        Assert.True(document.NextObjectId > before);
        session.Redo();
        session.Save();
        long saved = Assert.Single(document.AllObjects()).Id;
        Assert.True(session.Undo().Dirty);
        Assert.True(session.Redo().Dirty);
        Assert.True(session.Summary().Dirty);
        Assert.NotEqual(saved, Assert.Single(document.AllObjects()).Id);
        Assert.Equal(saved, Assert.Single(TileWorldFile.Load(path).AllObjects()).Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Direct_marker_edit_survives_exact_command_undo_before_or_after_a_handover(bool handOver)
    {
        using var tmp = new TempDir();
        string path = tmp.Sub("world");
        var session = TileEditSaveOutcomeTests.Open(tmp, new(tmp));
        var document = session.Editing!.Document;
        session.Execute(_ => new SetMarkerCommand("a", 5, 5, 0));
        session.Execute(_ => new SetMarkerCommand("b", 6, 5, 0));
        session.Save();
        session.Execute(_ => new SetMarkerCommand("a", 7, 5, 0));
        if (handOver) TileNativeWorld.Of(document).Ask();
        document.FindMarker("b")!.X = 8;
        session.Execute(_ => new SetMarkerCommand("c", 9, 5, 0));

        Assert.True(session.Undo(2).Dirty);
        Assert.True(session.Summary().Dirty);
        Assert.Equal(5, document.FindMarker("a")!.X);
        Assert.Equal(8, document.FindMarker("b")!.X);
        Assert.Null(document.FindMarker("c"));
        Assert.Equal(6, TileWorldFile.Load(path).FindMarker("b")!.X);

        session.Save();
        Assert.False(session.Summary().Dirty);
        Assert.Equal(8, TileWorldFile.Load(path).FindMarker("b")!.X);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Snapshot_redo_uses_its_resulting_content_at_the_same_history_depth(bool changeOnReplay)
    {
        using var tmp = new TempDir();
        var session = TileEditSaveOutcomeTests.Open(tmp, new(tmp));
        int x = 5;
        session.Execute(_ => new SnapshotRectCommand("Move a marker", new TileRect(4, 4, 5, 5), [0],
            world => world.SetMarker("m", x, 5, 0)));
        session.Save();
        Assert.True(session.Undo().Dirty);
        if (changeOnReplay) x = 6;

        Assert.Equal(changeOnReplay, session.Redo().Dirty);
        Assert.Equal(changeOnReplay, session.Summary().Dirty);
        Assert.Equal(x, session.Editing!.Document.FindMarker("m")!.X);
    }

    [Fact]
    public void Direct_edit_after_a_dirty_summary_can_restore_the_saved_content()
    {
        using var tmp = new TempDir();
        var session = TileEditSaveOutcomeTests.Open(tmp, new(tmp));
        session.Execute(_ => new SetMarkerCommand("m", 5, 5, 0));
        session.Save();
        var marker = session.Editing!.Document.FindMarker("m")!;
        marker.X = 6;
        Assert.True(session.Summary().Dirty);

        marker.X = 5;

        Assert.False(session.Summary().Dirty);
    }

    [Fact]
    public void Legacy_save_keeps_history_based_dirty_and_leaves_unmarked_regions_alone()
    {
        using var tmp = new TempDir();
        string path = tmp.Sub("world");
        var session = TileEditTestWorld.NewSession(path, new TileEditSession(null, backend: null));
        session.Execute(_ => new SetMarkerCommand("m", 5, 5, 0));
        session.Save();
        var doc = session.Editing!.Document;
        string regionPath = TileWorldFile.RegionPath(path, new RegionCoord(0, 0));
        byte[] before = System.IO.File.ReadAllBytes(regionPath);
        doc.FindMarker("m")!.X = 6;

        Assert.False(session.Summary().Dirty);
        session.Save();

        Assert.Equal(before, System.IO.File.ReadAllBytes(regionPath));
    }

    [Fact]
    public void Wrapping_the_same_world_again_and_marking_history_cannot_acknowledge_an_unsaved_home_edit()
    {
        using var tmp = new TempDir();
        var session = TileEditSaveOutcomeTests.Open(tmp, new(tmp));
        session.Execute(_ => new SetMarkerCommand("m", 5, 5, 0));
        session.Save();
        var editor = session.Editing!;
        editor.Document.FindMarker("m")!.X = 6;
        var reopened = new TileEditingDocument(editor.Document, editor.Catalogs);

        Assert.True(editor.IsDirty);
        Assert.True(reopened.IsDirty);
        editor.MarkSaved();
        Assert.True(editor.IsDirty);
        Assert.Equal(5, TileWorldFile.Load(tmp.Sub("world")).FindMarker("m")!.X);

        session.Save();

        Assert.False(editor.IsDirty);
        Assert.False(reopened.IsDirty);
        Assert.Equal(6, TileWorldFile.Load(tmp.Sub("world")).FindMarker("m")!.X);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_first_wrapper_recognizes_authored_edits_but_bare_streaming_is_clean(bool edit)
    {
        using var tmp = new TempDir();
        var backend = new TileEditSaveOutcomeTests.SaveBackend(tmp);
        string path = tmp.Sub("world");
        var session = TileEditTestWorld.NewSession(path);
        session.Execute(_ => new SetMarkerCommand("m", 5, 5, 0));
        session.Save();
        var source = TileWorldSource.OpenCore(path, null, trackSaveState: true);
        source.EnsureLoaded(new RegionCoord(0, 0));
        if (edit) source.Document.FindMarker("m")!.X = 6;

        var editor = new TileEditingDocument(source.Document, TileWorldCatalogs.Greybox());

        Assert.Equal(edit, editor.IsDirty);
        if (edit)
        {
            editor.MarkSaved();
            Assert.True(editor.IsDirty);
            Assert.Equal(5, TileWorldFile.Load(path).FindMarker("m")!.X);
            TileEditSaveDestinationTests.Save(source.Document, path, backend);
            Assert.False(editor.IsDirty);
            Assert.Equal(6, TileWorldFile.Load(path).FindMarker("m")!.X);
        }
    }
}
