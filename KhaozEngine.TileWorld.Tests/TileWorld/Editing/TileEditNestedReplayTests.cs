using System;
using System.Linq;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Editing;

public sealed class TileEditNestedReplayTests
{
    static readonly TileRect AtHome = new(4, 4, 1, 1);

    [Theory]
    [InlineData("snapshot")]
    [InlineData("cancelled snapshot")]
    [InlineData("cancelled placement")]
    [InlineData("engine composite")]
    [InlineData("shared placement")]
    [Trait("Issue", "2300")]
    public void A_games_nested_apply_reuses_its_id_on_every_history_replay(string shape)
    {
        var doc = TileWorldTestData.FlatWorld(1);
        var catalogs = TileWorldCatalogs.Greybox();
        var history = new TileEditHistory();
        var place = new PlaceObjectCommand(catalogs, "tree", 4, 4, 0, 0);
        var snapshot = new SnapshotRectCommand("Nested", AtHome, [0], d =>
        {
            if (shape == "shared placement") place.Apply(d);
            else d.AddObject("tree", 4, 4, 0, 0);
        });
        ITileCommand nested = shape switch
        {
            "engine composite" => new CompositeCommand("Inner", [snapshot, place]),
            "cancelled placement" => place,
            _ => snapshot,
        };
        var game = new GameCommand(d =>
        {
            nested.Apply(d);
            if (shape is "cancelled snapshot" or "cancelled placement")
            {
                nested.Revert(d);
                nested.Apply(d);
            }
            if (shape == "shared placement") place.Apply(d);
        }, d =>
        {
            if (shape == "shared placement") place.Revert(d);
            nested.Revert(d);
        });
        history.Execute(doc, game);
        long[] expected = [.. doc.AllObjects().Select(o => o.Id).Order()];
        Assert.Equal(shape is "shared placement" or "engine composite" ? 2 : 1, expected.Length);
        long tagged = expected[^1];
        history.Execute(doc, new SetObjectTagsCommand(tagged, ["kept"]));

        for (int round = 0; round < 2; round++)
        {
            Assert.True(history.Undo(doc));
            Assert.True(history.Undo(doc));
            Assert.Empty(doc.AllObjects());
            Assert.True(history.Redo(doc));
            Assert.True(history.Redo(doc));
            Assert.Equal(expected, doc.AllObjects().Select(o => o.Id).Order().ToArray());
            Assert.Equal("kept", Assert.Single(doc.FindObject(tagged)!.Tags!));
            if (shape is "shared placement" or "engine composite") Assert.Equal(tagged, place.ObjectId);
        }
    }

    [Fact]
    [Trait("Issue", "2300")]
    public void A_snapshot_applied_directly_after_its_revert_runs_its_action_again()
    {
        var doc = TileWorldTestData.FlatWorld(1);
        ushort value = 6;
        var snapshot = new SnapshotRectCommand("Paint", AtHome, [0], d => d.SetUnderlay(4, 4, 0, value++));
        snapshot.Apply(doc);
        Assert.Equal((ushort)6, doc.GetUnderlay(4, 4, 0));
        snapshot.Revert(doc);
        Assert.Equal((ushort)1, doc.GetUnderlay(4, 4, 0));

        snapshot.Apply(doc);

        Assert.Equal((ushort)7, doc.GetUnderlay(4, 4, 0));
    }

    [Fact]
    [Trait("Issue", "2300")]
    public void An_engine_group_rolls_back_when_one_of_its_parts_throws()
    {
        var doc = TileWorldTestData.FlatWorld(1);
        var history = new TileEditHistory();
        var failure = new InvalidOperationException("child failed");
        var paint = new SetTilesCommand(AtHome, 0, 7, null, null, null, null);
        var fail = new SnapshotRectCommand("Fail", AtHome, [0], _ => throw failure);
        var group = new CompositeCommand("Engine group", [paint, fail]);

        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => history.Execute(doc, group)));

        Assert.Equal((ushort)1, doc.GetUnderlay(4, 4, 0));
        Assert.False(history.CanUndo);
    }

    [Fact]
    [Trait("Issue", "2300")]
    public void A_nested_snapshot_on_an_object_allocated_by_the_game_conflicts_on_redo()
    {
        var doc = TileWorldTestData.FlatWorld(1);
        var history = new TileEditHistory();
        long assigned = 0;
        var snapshot = new SnapshotRectCommand("Turn object", AtHome, [0], d => d.FindObject(assigned)!.Rotation = 1);
        var game = new GameCommand(d =>
        {
            assigned = d.AddObject("tree", 4, 4, 0, 0).Id;
            snapshot.Apply(d);
        }, d =>
        {
            snapshot.Revert(d);
            d.RemoveObject(assigned);
        });
        history.Execute(doc, game);
        long original = assigned;
        Assert.True(history.Undo(doc));

        var refusal = Assert.Throws<TileWorldException>(() => history.Redo(doc));

        Assert.Equal(TileWorldRefusal.EditConflict, refusal.Reason);
        Assert.Equal(original, refusal.ObjectId);
        Assert.Empty(doc.AllObjects());
        Assert.Equal((0, 1), (history.UndoDepth, history.RedoDepth));
    }

    [Fact]
    [Trait("Issue", "2300")]
    public void A_nested_placement_cannot_reuse_an_id_in_an_unloaded_region()
    {
        using var temp = new TempDir();
        RegionCoord other = new(1, 0);
        TileWorldFile.Save(TileWorldTestData.FlatWorld(1, default, other), temp.Path);
        var doc = TileWorldFile.Load(temp.Path);
        var history = new TileEditHistory();
        var place = new PlaceObjectCommand(TileWorldCatalogs.Greybox(), "tree", 4, 4, 0, 0);
        history.Execute(doc, new GameCommand(place.Apply, place.Revert));
        long id = place.ObjectId!.Value;
        Assert.True(history.Undo(doc));
        doc.AddObject("tree", 68, 4, 0, 0).Id = id;
        TileWorldFile.Save(doc, temp.Path);
        Assert.True(doc.Source!.Unload(other));

        var refusal = Assert.Throws<TileWorldException>(() => history.Redo(doc));

        Assert.Equal(TileWorldRefusal.EditConflict, refusal.Reason);
        Assert.Equal(id, refusal.ObjectId);
        Assert.Empty(doc.AllObjects());
        Assert.Equal((0, 1), (history.UndoDepth, history.RedoDepth));
        Assert.NotNull(doc.Source.EnsureLoaded(other));
        Assert.True(doc.RemoveObject(id));
        Assert.True(history.Redo(doc));
        Assert.Equal(id, Assert.Single(doc.AllObjects()).Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Issue", "2300")]
    public void A_merged_game_command_redoes_the_full_gesture(bool growsSnapshot)
    {
        var doc = TileWorldTestData.FlatWorld(1);
        var history = new TileEditHistory();
        var first = new Brush(4, growsSnapshot);
        history.Execute(doc, first);
        history.Execute(doc, new Brush(5, growsSnapshot));
        Assert.Equal(1, history.UndoDepth);

        Assert.True(history.Undo(doc));
        Assert.Equal((ushort)1, doc.GetUnderlay(4, 4, 0));
        Assert.Equal((ushort)1, doc.GetUnderlay(5, 4, 0));
        Assert.True(history.Redo(doc));
        Assert.Equal((ushort)7, doc.GetUnderlay(4, 4, 0));
        Assert.Equal((ushort)7, doc.GetUnderlay(5, 4, 0));
        Assert.True(history.Undo(doc));
        Assert.Equal((ushort)1, doc.GetUnderlay(5, 4, 0));
    }

    [Fact]
    [Trait("Issue", "2300")]
    public void A_merged_game_command_keeps_the_ids_of_each_rerun_engine_group()
    {
        var doc = TileWorldTestData.FlatWorld(1);
        var catalogs = TileWorldCatalogs.Greybox();
        var history = new TileEditHistory();
        var left = new PlaceObjectCommand(catalogs, "tree", 4, 4, 0, 0);
        var right = new PlaceObjectCommand(catalogs, "tree", 5, 4, 0, 0);
        bool placeInSnapshot = true;
        var snapshot = new SnapshotRectCommand("Optional placement", AtHome, [0], d =>
        {
            if (placeInSnapshot) left.Apply(d);
        });
        var leftGroup = new CompositeCommand("Left", [snapshot, left]);
        var rightGroup = new CompositeCommand("Right", [right]);
        ITileCommand? absorbed = null;
        history.Execute(doc, new GameCommand(d =>
        {
            leftGroup.Apply(d);
            absorbed?.Apply(d);
        }, d =>
        {
            absorbed?.Revert(d);
            leftGroup.Revert(d);
        }, next =>
        {
            absorbed = next;
            placeInSnapshot = false;
            return true;
        }));
        history.Execute(doc, new GameCommand(rightGroup.Apply, rightGroup.Revert));
        var ids = (left.ObjectId, right.ObjectId);
        Assert.Equal(1, history.UndoDepth);
        Assert.True(history.Undo(doc));
        Assert.Empty(doc.AllObjects());

        Assert.True(history.Redo(doc));

        Assert.Equal(ids, (left.ObjectId, right.ObjectId));
        Assert.Equal(new[] { ids.Item1!.Value, ids.Item2!.Value }, doc.AllObjects().Select(o => o.Id).Order().ToArray());
    }

    [Fact]
    [Trait("Issue", "2300")]
    public void A_revert_that_applies_a_command_again_takes_that_apply_back_first()
    {
        var doc = TileWorldTestData.FlatWorld(1);
        var history = new TileEditHistory();
        var place = new PlaceObjectCommand(TileWorldCatalogs.Greybox(), "tree", 4, 4, 0, 0);
        long[] left = [];
        history.Execute(doc, new GameCommand(place.Apply, d =>
        {
            place.Apply(d);
            place.Revert(d);
            left = [.. d.AllObjects().Select(o => o.Id)];
            place.Revert(d);
        }));
        long placed = Assert.Single(doc.AllObjects()).Id;

        Assert.True(history.Undo(doc));

        Assert.Equal(new[] { placed }, left);
        Assert.Empty(doc.AllObjects());
    }

    [Fact]
    [Trait("Issue", "2300")]
    public void A_merged_undo_requires_its_absorbed_regions_and_can_be_retried_after_loading()
    {
        using var temp = new TempDir();
        string path = temp.Sub("world");
        RegionCoord home = default, next = new(1, 0);
        TileWorldFile.Save(TileWorldTestData.FlatWorld(1, home, next), path);
        var doc = TileWorldFile.Load(path);
        var history = new TileEditHistory();
        var first = new Brush(4, false) { OmitSecondOnUndo = true };
        history.Execute(doc, first);
        history.Execute(doc, new Brush(68, false));
        TileWorldFile.Save(doc, path);
        Assert.True(doc.Source!.Unload(next));

        var refusal = Assert.Throws<TileWorldException>(() => history.Undo(doc));

        Assert.Equal(TileWorldRefusal.RegionNotLoaded, refusal.Reason);
        Assert.Equal(next, refusal.Region);
        Assert.Equal((ushort)7, doc.GetUnderlay(4, 4, 0));
        Assert.Equal((1, 0), (history.UndoDepth, history.RedoDepth));
        Assert.NotNull(doc.Source.EnsureLoaded(next));
        Assert.Throws<InvalidOperationException>(() => history.Undo(doc));
        Assert.Equal((ushort)7, doc.GetUnderlay(68, 4, 0));
        first.OmitSecondOnUndo = false;
        Assert.True(history.Undo(doc));
        Assert.Equal((ushort)1, doc.GetUnderlay(68, 4, 0));
    }

    [Fact]
    [Trait("Issue", "2300")]
    public void Editing_walk_keeps_collision_dirty_state_and_both_stacks_at_each_position()
    {
        var doc = TileWorldTestData.FlatWorld(1);
        var catalogs = TileWorldCatalogs.Greybox();
        var editor = new TileEditingDocument(doc, catalogs);
        editor.Execute(new SetTilesCommand(AtHome, 0, 2, null, null, null, TileSettings.Blocked));
        editor.Execute(new Brush(5, true));
        editor.Execute(new Brush(6, true));
        editor.Execute(new SnapshotRectCommand("Outside the rect", AtHome, [0], d =>
        {
            d.SetUnderlay(7, 4, 0, 3);
            d.SetSettings(7, 4, 0, TileSettings.Blocked);
            d.AddObject("tree", 10, 10, 0, 0);
        }));
        ushort[][] paints = [[1, 1, 1, 1], [2, 1, 1, 1], [2, 7, 7, 1], [2, 7, 7, 3]];
        int position = paints.Length - 1;
        int saved = position;
        editor.MarkSaved();
        Check();

        doc.SetUnderlay(7, 4, 0, 4);
        var refusal = Assert.Throws<TileWorldException>(() => editor.Undo());
        Assert.Equal(TileWorldRefusal.EditConflict, refusal.Reason);
        Assert.Equal(new TileCoord(7, 4, 0), refusal.Tile);
        Assert.Equal((3, 0), (editor.History.UndoDepth, editor.History.RedoDepth));
        Assert.Equal((ushort)4, doc.GetUnderlay(7, 4, 0));
        Assert.Equal(TileCollisionFlags.Blocked, editor.Collision.Get(7, 4, 0));
        Assert.True(editor.IsDirty);
        CheckCollision();
        doc.SetUnderlay(7, 4, 0, 3);

        var choices = new Random(2300);
        for (int i = 0; i < 20; i++)
        {
            if (choices.Next(4) == 0)
            {
                editor.MarkSaved();
                saved = position;
            }
            bool undo = position == paints.Length - 1 || position > 0 && choices.Next(2) == 0;
            Assert.True(undo ? editor.Undo() : editor.Redo());
            position += undo ? -1 : 1;
            Check();
        }

        void Check()
        {
            Assert.Equal((position, paints.Length - 1 - position), (editor.History.UndoDepth, editor.History.RedoDepth));
            Assert.Equal(position != saved, editor.IsDirty);
            for (int offset = 0; offset < 4; offset++)
            {
                ushort expected = paints[position][offset];
                Assert.Equal(expected, doc.GetUnderlay(4 + offset, 4, 0));
                Assert.Equal(expected == 1 ? TileCollisionFlags.None : TileCollisionFlags.Blocked,
                    editor.Collision.Get(4 + offset, 4, 0));
            }
            CheckCollision();
        }

        void CheckCollision()
        {
            var fresh = TileCollisionBaker.Bake(doc, catalogs);
            RegionCoord coord = Assert.Single(fresh.Regions);
            Assert.Equal(coord, Assert.Single(editor.Collision.Regions));
            using var expected = new TileCollisionFlagsView(fresh.Block(coord));
            using var actual = new TileCollisionFlagsView(editor.Collision.Block(coord));
            Assert.Equal(expected.Plane(0).ToArray(), actual.Plane(0).ToArray());
        }
    }

    sealed class GameCommand(Action<TileWorldDocument> apply, Action<TileWorldDocument> revert,
        Func<ITileCommand, bool>? merge = null) : TileCommandBase("Game")
    {
        public override void Apply(TileWorldDocument doc) => apply(doc);
        public override void Revert(TileWorldDocument doc) => revert(doc);
        public override bool TryMerge(ITileCommand next) => merge?.Invoke(next) ?? false;
    }

    sealed class Brush : TileCommandBase
    {
        readonly int _x;
        readonly bool _grows;
        readonly SnapshotRectCommand _snapshot;
        Brush? _absorbed;
        bool _ranGrownSnapshot;
        internal bool OmitSecondOnUndo { get; set; }

        internal Brush(int x, bool grows) : base("Brush")
        {
            _x = x;
            _grows = grows;
            _snapshot = new("Stroke", new(x, 4, 1, 1), [0], Paint);
        }

        public override void Apply(TileWorldDocument doc)
        {
            _ranGrownSnapshot = _grows && _absorbed is not null;
            _snapshot.Apply(doc);
            if (!_ranGrownSnapshot) _absorbed?._snapshot.Apply(doc);
        }

        public override void Revert(TileWorldDocument doc)
        {
            if (!_ranGrownSnapshot && !OmitSecondOnUndo) _absorbed?._snapshot.Revert(doc);
            _snapshot.Revert(doc);
        }

        public override bool TryMerge(ITileCommand next)
        {
            if (next is not Brush brush) return false;
            _absorbed = brush;
            return true;
        }

        void Paint(TileWorldDocument doc)
        {
            PaintAt(_x);
            if (_ranGrownSnapshot) PaintAt(_absorbed!._x);

            void PaintAt(int x)
            {
                doc.SetUnderlay(x, 4, 0, 7);
                doc.SetSettings(x, 4, 0, TileSettings.Blocked);
            }
        }
    }
}
