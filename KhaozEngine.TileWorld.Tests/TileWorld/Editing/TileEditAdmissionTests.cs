using System;
using System.Collections.Generic;
using System.IO;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Editing;

public sealed class TileEditAdmissionTests
{
    static readonly TileRect Tile = new(4, 4, 1, 1);

    [Theory]
    [InlineData("save")]
    [InlineData("publish")]
    [InlineData("renderer publication")]
    [InlineData("open editor")]
    [InlineData("mark saved")]
    [InlineData("acknowledge")]
    [InlineData("clear history")]
    [InlineData("seal gesture")]
    [InlineData("execute")]
    [InlineData("undo")]
    [InlineData("redo")]
    [InlineData("collision")]
    [Trait("Issue", "2300")]
    public void A_command_refuses_operations_that_cannot_run_inside_its_step(string operation)
    {
        using var temp = new TempDir();
        var doc = TileWorldTestData.FlatWorld(1);
        var catalogs = TileWorldCatalogs.Greybox();
        var editor = new TileEditingDocument(doc, catalogs);
        TileNativeWorld native = TileNativeWorld.Of(doc);
        string path = temp.Sub("world");
        editor.Execute(Block());
        var originalRebuilds = new List<TileDirtyRect>(editor.PendingRebuilds);
        TileVersion? shown = null;
        var nested = new SnapshotRectCommand("Try operation", Tile, [0], d =>
        {
            Action forbidden = operation switch
            {
                "save" => () => TileWorldFile.Save(d, path),
                "publish" => () => native.Publish(),
                "renderer publication" => () => native.TryPublishForRenderer(catalogs, out _),
                "open editor" => () => new TileEditingDocument(d, catalogs),
                "mark saved" => editor.MarkSaved,
                "acknowledge" => editor.AcknowledgeRebuilds,
                "clear history" => editor.History.Clear,
                "seal gesture" => editor.History.SealGesture,
                "execute" => () => editor.Execute(Block()),
                "undo" => () => editor.Undo(),
                "redo" => () => editor.Redo(),
                "collision" => () => editor.Collision.RemoveRegion(default),
                _ => throw new ArgumentOutOfRangeException(nameof(operation)),
            };

            shown = native.Shown;
            Assert.NotNull(shown);
            Assert.Equal(TileWorldRefusal.StepRunning, Assert.Throws<TileWorldException>(forbidden).Reason);
            Assert.Same(shown, native.Shown);
            Assert.Equal(originalRebuilds, editor.PendingRebuilds);
            d.SetUnderlay(4, 4, 0, 2);
        });

        editor.Execute(nested);

        Assert.Equal(2, editor.History.UndoDepth);
        Assert.Equal((ushort)2, doc.GetUnderlay(4, 4, 0));
        Assert.True(editor.Collision.HasRegion(default));
        Assert.NotSame(shown, native.Shown);
        Assert.Equal(doc.Now, native.Shown?.At);
        Assert.False(Directory.Exists(path));
    }

    [Fact]
    public void A_pending_rebuild_view_cannot_consume_the_editors_work()
    {
        var doc = TileWorldTestData.FlatWorld(1);
        var editor = new TileEditingDocument(doc, TileWorldCatalogs.Greybox());
        editor.Execute(Block());

        var list = Assert.IsAssignableFrom<IList<TileDirtyRect>>(editor.PendingRebuilds);
        Assert.Throws<NotSupportedException>(list.Clear);
        Assert.Contains(new TileDirtyRect(Tile, 0), editor.PendingRebuilds);
        editor.AcknowledgeRebuilds();
        Assert.Empty(editor.PendingRebuilds);
    }

    [Fact]
    [Trait("Issue", "2300")]
    public void A_listener_that_throws_leaves_the_edit_committed()
    {
        var doc = TileWorldTestData.FlatWorld(1);
        var editor = new TileEditingDocument(doc, TileWorldCatalogs.Greybox());
        var failure = new InvalidOperationException("listener failed");
        editor.CommandApplied += _ => throw failure;

        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => editor.Execute(Block())));

        Assert.Equal(TileSettings.Blocked, doc.GetSettings(4, 4, 0));
        Assert.Equal(TileCollisionFlags.Blocked, editor.Collision.Get(4, 4, 0));
        Assert.True(editor.IsDirty);
        Assert.Equal(1, editor.History.UndoDepth);
        Assert.Contains(new TileDirtyRect(Tile, 0), editor.PendingRebuilds);
    }

    [Fact]
    [Trait("Issue", "2300")]
    public void A_clean_read_during_a_failed_command_does_not_hide_an_unsaved_write()
    {
        var doc = TileWorldTestData.FlatWorld(1);
        var editor = new TileEditingDocument(doc, TileWorldCatalogs.Greybox());
        string original = doc.DisplayName;
        doc.DisplayName = "Unsaved title";
        var failure = new InvalidOperationException("Edit failed");
        var command = new SnapshotRectCommand("Restore title", Tile, [0], d =>
        {
            d.DisplayName = original;
            Assert.False(editor.IsDirty);
            throw failure;
        });

        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => editor.Execute(command)));

        Assert.True(editor.IsDirty);
        Assert.Equal("Unsaved title", doc.DisplayName);
        Assert.False(editor.History.CanUndo);
    }

    [Theory]
    [InlineData("throw")]
    [InlineData("paint")]
    [InlineData("dirty")]
    [InlineData("collision")]
    [Trait("Issue", "2300")]
    public void A_failed_or_writing_merge_leaves_the_world_and_the_prepared_edit_alone(string operation)
    {
        var doc = TileWorldTestData.FlatWorld(1);
        var editor = new TileEditingDocument(doc, TileWorldCatalogs.Greybox());
        var failure = new InvalidOperationException("merge failed");
        doc.GetRegion(default)!.Dirty = true;
        editor.Execute(new MergeProbe(() =>
        {
            if (operation == "throw") throw failure;
            if (operation == "paint") doc.SetUnderlay(4, 4, 0, 9);
            if (operation == "dirty") doc.GetRegion(default)!.Dirty = false;
            if (operation == "collision") editor.Collision.RemoveRegion(default);
        }));
        editor.AcknowledgeRebuilds();

        if (operation == "collision")
        {
            var refused = Assert.Throws<TileWorldException>(() => editor.Execute(Block()));
            Assert.Equal(TileWorldRefusal.StepRunning, refused.Reason);
        }
        else
        {
            var actual = Assert.Throws<InvalidOperationException>(() => editor.Execute(Block()));
            if (operation == "throw") Assert.Same(failure, actual);
        }

        Assert.Equal((ushort)1, doc.GetUnderlay(4, 4, 0));
        Assert.Equal(TileSettings.None, doc.GetSettings(4, 4, 0));
        Assert.Equal(TileCollisionFlags.None, editor.Collision.Get(4, 4, 0));
        Assert.True(doc.GetRegion(default)!.Dirty);
        Assert.Equal(1, editor.History.UndoDepth);
        Assert.Empty(editor.PendingRebuilds);
    }

    [Fact]
    [Trait("Issue", "2300")]
    public void A_catalog_write_in_merge_refreshes_the_prepared_collision()
    {
        var doc = TileWorldTestData.FlatWorld(1);
        var catalogs = TileWorldCatalogs.Greybox();
        var tree = catalogs.Archetypes["tree"];
        tree.CollisionKind = TileCollisionKind.None;
        doc.AddObject("tree", 4, 4, 0, 0);
        var editor = new TileEditingDocument(doc, catalogs);
        editor.Execute(new MergeProbe(() => tree.CollisionKind = TileCollisionKind.Solid));

        editor.Execute(new SetTilesCommand(Tile, 0, null, null, null, null, TileSettings.Indoors));

        Assert.Equal(TileCollisionFlags.Blocked, editor.Collision.Get(4, 4, 0));
        Assert.Equal(2, editor.History.UndoDepth);
    }

    [Fact]
    [Trait("Issue", "2300")]
    public void Engine_parts_share_the_groups_step_and_leave_no_individual_apply()
    {
        var doc = TileWorldTestData.FlatWorld(1);
        TileWorldStep? first = null, second = null;
        var root = new SnapshotRectCommand("First", Tile, [0], d => first = d.Step);
        var leaf = new SnapshotRectCommand("Second", Tile, [0], d =>
        {
            second = d.Step;
            d.SetUnderlay(4, 4, 0, 7);
        });
        var group = new CompositeCommand("Outer", [root, new CompositeCommand("Inner", [leaf])]);

        group.Apply(doc);

        Assert.NotNull(first);
        Assert.Same(first, second);
        Assert.Throws<InvalidOperationException>(() => leaf.Revert(doc));
        Assert.Equal((ushort)7, doc.GetUnderlay(4, 4, 0));
    }

    static SetTilesCommand Block() => new(Tile, 0, null, null, null, null, TileSettings.Blocked);

    sealed class MergeProbe(Action merge) : TileCommandBase("Merge probe")
    {
        public override void Apply(TileWorldDocument doc) { }
        public override void Revert(TileWorldDocument doc) { }

        public override bool TryMerge(ITileCommand next)
        {
            merge();
            return false;
        }
    }
}
