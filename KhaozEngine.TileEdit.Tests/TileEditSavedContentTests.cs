using System;
using KhaozEngine.TileEdit;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;

namespace KhaozEngine.Tests.TileEdit;

[Trait("Issue", "2414")]
public sealed class TileEditSavedContentTests
{
    [Fact]
    public void Undo_and_redo_of_a_saved_stamp_keep_its_id_and_saved_content()
    {
        using var tmp = new TempDir();
        string path = tmp.Sub("world");
        var session = TileEditSaveOutcomeTests.Open(tmp);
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
        Assert.False(session.Redo().Dirty);
        Assert.False(session.Summary().Dirty);
        Assert.Equal(saved, Assert.Single(document.AllObjects()).Id);
        Assert.Equal(saved, Assert.Single(TileWorldFile.Load(path).AllObjects()).Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Direct_marker_edit_survives_exact_command_undo_before_or_after_a_handover(bool handOver)
    {
        using var tmp = new TempDir();
        string path = tmp.Sub("world");
        var session = TileEditSaveOutcomeTests.Open(tmp);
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
    public void Redo_at_the_saved_depth_is_dirty_only_if_its_authored_content_differs(bool gameCommand)
    {
        using var tmp = new TempDir();
        var session = TileEditSaveOutcomeTests.Open(tmp);
        int x = 5;
        session.Execute(_ => gameCommand
            ? new LiveMarkerCommand(() => x)
            : new SnapshotRectCommand("Move a marker", new TileRect(4, 4, 5, 5), [0],
                world => world.SetMarker("m", x, 5, 0)));
        session.Save();
        int savedDepth = session.Editing!.History.UndoDepth;
        Assert.True(session.Undo().Dirty);
        x = 6;

        Assert.Equal(gameCommand, session.Redo().Dirty);
        Assert.Equal(savedDepth, session.Editing.History.UndoDepth);
        Assert.Equal(gameCommand, session.Summary().Dirty);
        Assert.Equal(gameCommand ? 6 : 5, session.Editing.Document.FindMarker("m")!.X);
    }

    sealed class LiveMarkerCommand(Func<int> x) : TileCommandBase("Move a marker")
    {
        public override void Apply(TileWorldDocument doc) => doc.SetMarker("m", x(), 5, 0);
        public override void Revert(TileWorldDocument doc) => doc.RemoveMarker("m");
    }

    [Fact]
    public void Direct_edit_after_a_dirty_summary_can_restore_the_saved_content()
    {
        using var tmp = new TempDir();
        var session = TileEditSaveOutcomeTests.Open(tmp);
        session.Execute(_ => new SetMarkerCommand("m", 5, 5, 0));
        session.Save();
        var marker = session.Editing!.Document.FindMarker("m")!;
        marker.X = 6;
        Assert.True(session.Summary().Dirty);

        marker.X = 5;

        Assert.False(session.Summary().Dirty);
    }

    [Fact]
    public void Wrapping_the_same_world_again_and_marking_history_cannot_acknowledge_an_unsaved_home_edit()
    {
        using var tmp = new TempDir();
        var session = TileEditSaveOutcomeTests.Open(tmp);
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
        var backend = TileNativeVersionSave.Instance;
        string path = tmp.Sub("world");
        var session = TileEditTestWorld.NewSession(path);
        session.Execute(_ => new SetMarkerCommand("m", 5, 5, 0));
        session.Save();
        var source = TileWorldSource.Open(path);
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
