using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;

namespace KhaozEngine.Tests.TileWorld.Editing;

/// <summary>Headless tests for <see cref="CompositeCommand"/> and <see cref="SnapshotRectCommand"/>: the
/// apply-forwards revert-backwards order, the atomicity of a composite whose child throws part way, and the
/// snapshot's exact restore of layers, corner heights, objects and markers, including the derived height layer
/// that only a re-null puts back byte for byte.</summary>
public class CompositeAndSnapshotTests
{
    static readonly TileWorldCatalogs Cat = TileWorldTestData.EditingCatalogs();

    static TileEditingDocument Editing(out TileWorldDocument doc)
    {
        doc = TileWorldTestData.FlatWorld();
        return new TileEditingDocument(doc, Cat);
    }

    // Writes one underlay and appends to a shared log on both directions, so a test can read the exact order a
    // composite drove its children in rather than inferring it from the document.
    sealed class RecordingCommand : TileCommandBase
    {
        readonly List<string> _log;
        readonly string _name;
        readonly int _x;
        readonly TileWorldException? _applyFailure;
        readonly TileWorldException? _revertFailure;
        ushort _old;

        public RecordingCommand(List<string> log, string name, int x, TileWorldException? applyFailure = null,
            TileWorldException? revertFailure = null) : base(name)
        {
            _log = log;
            _name = name;
            _x = x;
            _applyFailure = applyFailure;
            _revertFailure = revertFailure;
            Dirty.Add(new TileDirtyRect(new TileRect(x, 0, 1, 1), 0));
        }

        public override void Apply(TileWorldDocument doc)
        {
            if (_applyFailure is not null) throw _applyFailure;
            _log.Add($"apply {_name}");
            _old = doc.GetUnderlay(_x, 0, 0);
            doc.SetUnderlay(_x, 0, 0, 9);
        }

        public override void Revert(TileWorldDocument doc)
        {
            _log.Add($"revert {_name}");
            if (_revertFailure is not null) throw _revertFailure;
            doc.SetUnderlay(_x, 0, 0, _old);
        }
    }

    [Fact]
    public void A_composite_applies_forwards_and_reverts_backwards()
    {
        TileEditingDocument ed = Editing(out TileWorldDocument doc);
        var log = new List<string>();
        var composite = new CompositeCommand("Three", new ITileCommand[]
        {
            new RecordingCommand(log, "a", 1),
            new RecordingCommand(log, "b", 2),
            new RecordingCommand(log, "c", 3),
        });

        ed.Execute(composite);

        Assert.Equal("Three", composite.Label);
        Assert.Equal(new[] { "apply a", "apply b", "apply c" }, log);
        Assert.Equal(9, doc.GetUnderlay(2, 0, 0));

        log.Clear();
        Assert.True(ed.Undo());
        Assert.Equal(new[] { "revert c", "revert b", "revert a" }, log);
        Assert.Equal(1, doc.GetUnderlay(2, 0, 0));

        log.Clear();
        Assert.True(ed.Redo());
        Assert.Equal(new[] { "apply a", "apply b", "apply c" }, log);
    }

    [Fact]
    public void A_composite_hands_out_every_child_rect_and_never_merges()
    {
        var log = new List<string>();
        var composite = new CompositeCommand("Two", new ITileCommand[]
        {
            new RecordingCommand(log, "a", 1),
            new RecordingCommand(log, "b", 2),
        });

        Assert.Equal(
            new[] { new TileDirtyRect(new TileRect(1, 0, 1, 1), 0), new TileDirtyRect(new TileRect(2, 0, 1, 1), 0) },
            composite.DirtyRects.ToArray());
        Assert.Equal(2, composite.Commands.Count);
        Assert.False(composite.TryMerge(new CompositeCommand("Two", composite.Commands)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Issue", "2300")]
    public void A_child_that_throws_restores_the_world_and_rethrows_the_same_failure(bool revertWouldThrow)
    {
        TileEditingDocument ed = Editing(out TileWorldDocument doc);
        var log = new List<string>();
        var failure = new TileWorldException("apply failed");
        var forbidden = revertWouldThrow ? new TileWorldException("unexpected revert") : null;
        var composite = new CompositeCommand("Doomed",
        [
            new RecordingCommand(log, "a", 1),
            new RecordingCommand(log, "b", 2, revertFailure: forbidden),
            new RecordingCommand(log, "c", 3, applyFailure: failure),
        ]);

        var ex = Assert.Throws<TileWorldException>(() => ed.Execute(composite));

        Assert.Same(failure, ex);
        Assert.Equal(new[] { "apply a", "apply b" }, log);
        Assert.Equal(1, doc.GetUnderlay(1, 0, 0));
        Assert.Equal(1, doc.GetUnderlay(2, 0, 0));
        Assert.False(ed.History.CanUndo);
        Assert.False(ed.IsDirty);
    }

    // Throws once where it is told to: before the wrapped command writes, or after it.
    sealed class StubbornCommand(ITileCommand inner) : ITileCommand
    {
        public bool FailNextApply { get; set; }
        public bool FailNextRevert { get; set; }
        public bool AfterWriting { get; init; }

        public string Label => inner.Label;
        public IEnumerable<TileDirtyRect> DirtyRects => inner.DirtyRects;
        public bool TryMerge(ITileCommand next) => false;

        public void Apply(TileWorldDocument doc)
        {
            bool fail = FailNextApply;
            FailNextApply = false;
            Run(() => inner.Apply(doc), fail);
        }

        public void Revert(TileWorldDocument doc)
        {
            bool fail = FailNextRevert;
            FailNextRevert = false;
            Run(() => inner.Revert(doc), fail);
        }

        void Run(Action write, bool fail)
        {
            if (!fail || AfterWriting) write();
            if (fail) throw new TileWorldException("told to fail");
        }
    }

    static ITileCommand Paint(ushort material, int x = 2) => new SetTilesCommand(new(x, 2, 2, 2), 0, material, null, null, null, null);

    [Theory]
    [InlineData("remove")]
    [InlineData("place and rotate")]
    [InlineData("delete, create and paint")]
    [InlineData("a group in the group")]
    public void An_undo_that_throws_keeps_the_world_and_stacks_and_can_be_retried(string rest)
    {
        TileEditingDocument ed = Editing(out TileWorldDocument doc);
        long tree = doc.AddObject("tree", 5, 5, 0, 0).Id;
        ed.Execute(Paint(4));
        string before = TileWorldHash.OfWorld(doc);
        var first = new StubbornCommand(Paint(7));
        long next = doc.NextObjectId;
        var composite = new CompositeCommand("Many", rest switch
        {
            "remove" => [first, new RemoveObjectCommand(Cat, tree)],
            "place and rotate" => [first, new PlaceObjectCommand(Cat, "tree", 9, 9, 0, 0), new RotateObjectCommand(Cat, next, 1)],
            "delete, create and paint" => [first, new DeleteRegionCommand(default), new CreateRegionCommand(default), Paint(8, x: 6)],
            _ => [new CompositeCommand("Inner", [first, Paint(8)]), Paint(9)],
        });
        ed.Execute(composite);
        string after = TileWorldHash.OfWorld(doc);
        ed.Execute(Paint(6));
        Assert.True(ed.Undo());

        first.FailNextRevert = true;
        Assert.Throws<TileWorldException>(() => ed.Undo());

        Assert.Equal(after, TileWorldHash.OfWorld(doc));
        Assert.Equal((2, 1), (ed.History.UndoDepth, ed.History.RedoDepth));
        Assert.True(ed.Undo());
        Assert.Equal(before, TileWorldHash.OfWorld(doc));
        Assert.Equal((1, 2), (ed.History.UndoDepth, ed.History.RedoDepth));
        Assert.True(ed.Redo());
        Assert.Equal(after, TileWorldHash.OfWorld(doc));
        Assert.True(ed.Redo());
        Assert.Equal((ushort)6, doc.GetUnderlay(2, 2, 0));
    }

    [Fact]
    [Trait("Issue", "2300")]
    public void A_direct_group_revert_that_throws_leaves_every_child_applied_for_retry()
    {
        TileWorldDocument doc = TileWorldTestData.FlatWorld(1);
        string before = TileWorldHash.OfWorld(doc);
        var first = new StubbornCommand(Paint(7)) { AfterWriting = true };
        var composite = new CompositeCommand("Group", [first, Paint(8, x: 6)]);
        composite.Apply(doc);
        string applied = TileWorldHash.OfWorld(doc);
        first.FailNextRevert = true;

        Assert.Throws<TileWorldException>(() => composite.Revert(doc));

        Assert.Equal(applied, TileWorldHash.OfWorld(doc));
        composite.Revert(doc);
        Assert.Equal(before, TileWorldHash.OfWorld(doc));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void After_a_failed_undo_or_redo_the_world_collision_rebuilds_and_dirty_state_stay(bool redo)
    {
        TileEditingDocument ed = Editing(out TileWorldDocument doc);
        var step = new StubbornCommand(new SetTilesCommand(new(3, 3, 1, 1), 0, null, null, null, null, TileSettings.Blocked)) { AfterWriting = true };
        ed.Execute(step);
        if (redo) Assert.True(ed.Undo());
        ed.MarkSaved();
        var expectedRebuilds = ed.PendingRebuilds.ToArray();
        TileSettings settings = doc.GetSettings(3, 3, 0);
        TileCollisionFlags flags = ed.Collision.Get(3, 3, 0);
        var depths = (ed.History.UndoDepth, ed.History.RedoDepth);

        step.FailNextApply = step.FailNextRevert = true;
        Assert.Throws<TileWorldException>(() => redo ? ed.Redo() : ed.Undo());

        Assert.Equal(settings, doc.GetSettings(3, 3, 0));
        Assert.Equal(flags, ed.Collision.Get(3, 3, 0));
        Assert.Equal(expectedRebuilds, ed.PendingRebuilds.ToArray());
        Assert.Equal(depths, (ed.History.UndoDepth, ed.History.RedoDepth));
        Assert.False(ed.IsDirty);
    }

    [Fact]
    public void Two_applies_of_one_command_have_separate_undo_records()
    {
        TileWorldDocument doc = TileWorldTestData.FlatWorld();
        var history = new TileEditHistory();
        var place = new PlaceObjectCommand(Cat, "tree", 5, 5, 0, 0);
        history.Execute(doc, place);
        long first = place.ObjectId!.Value;
        history.Execute(doc, place);
        long second = place.ObjectId!.Value;
        Assert.NotEqual(first, second);

        Assert.True(history.Undo(doc));
        Assert.NotNull(doc.FindObject(first));
        Assert.Null(doc.FindObject(second));
        Assert.True(history.Undo(doc));
        Assert.Empty(doc.AllObjects());
        Assert.True(history.Redo(doc));
        Assert.True(history.Redo(doc));
        Assert.Equal(new[] { first, second }, doc.AllObjects().Select(o => o.Id).Order().ToArray());
    }

    [Fact]
    public void An_edit_after_an_undo_that_threw_does_not_join_its_step()
    {
        TileWorldDocument doc = TileWorldTestData.FlatWorld();
        long tree = doc.AddObject("tree", 5, 5, 0, 0).Id;
        var history = new TileEditHistory();
        var move = new JoinsEverything();
        history.Execute(doc, move);
        Assert.Throws<TileWorldException>(() => history.Undo(doc));
        history.Execute(doc, new RemoveObjectCommand(Cat, tree));
        Assert.Equal(2, history.UndoDepth);
    }

    sealed class JoinsEverything() : TileCommandBase("Drag")
    {
        public override void Apply(TileWorldDocument doc) { }
        public override void Revert(TileWorldDocument doc) => throw new TileWorldException("revert failed");
        public override bool TryMerge(ITileCommand next) => true;
    }

    [Theory]
    [InlineData(int.MaxValue - 10, 1)]
    [InlineData(1, int.MaxValue - 10)]
    [InlineData(int.MaxValue - 64, 1)] // Only its far corners lie in the last region.
    public void A_snapshot_beside_the_end_of_the_world_comes_back(int x, int z)
    {
        var doc = new TileWorldDocument { Id = "edge", PlaneCount = 1 };
        doc.GetOrCreateRegion(RegionCoord.Of(x, z));
        doc.GetOrCreateRegion(RegionCoord.Of(x + 1, z));
        doc.SetUnderlay(x, z, 0, 3);
        doc.SetCornerHeightCm(x + 1, z, 0, 50);
        var history = new TileEditHistory();
        var failure = new TileWorldException("mutation failed");

        Assert.Same(failure, Assert.Throws<TileWorldException>(() => history.Execute(doc, Stamp(failure))));
        AssertValues(3, 50);
        history.Execute(doc, Stamp(null));
        AssertValues(7, 90);
        Assert.True(history.Undo(doc));
        AssertValues(3, 50);

        void AssertValues(ushort underlay, short corner) =>
            Assert.Equal((underlay, corner), (doc.GetUnderlay(x, z, 0), doc.CornerHeightCm(x + 1, z, 0)));

        SnapshotRectCommand Stamp(Exception? fail) => new("Stamp", new TileRect(x, z, 1, 1), [0], d =>
        {
            d.SetUnderlay(x, z, 0, 7);
            d.SetCornerHeightCm(x + 1, z, 0, 90);
            if (fail is not null) throw fail;
        });
    }

    [Fact]
    public void An_empty_composite_applies_and_reverts_cleanly()
    {
        TileEditingDocument ed = Editing(out TileWorldDocument doc);
        var composite = new CompositeCommand("Nothing", Array.Empty<ITileCommand>());

        ed.Execute(composite);

        Assert.Empty(composite.DirtyRects);
        Assert.True(ed.Undo());
        Assert.Single(doc.Regions);
    }

    [Fact]
    public void A_snapshot_restores_layers_heights_objects_and_markers_exactly()
    {
        TileWorldDocument doc = TileWorldTestData.FlatWorld();
        doc.SetUnderlay(5, 5, 0, 3);
        doc.SetOverlay(5, 5, 0, 4);
        doc.SetOverlayShape(5, 5, 0, TileOverlayShape.DiagonalHalf);
        doc.SetOverlayRotation(5, 5, 0, 2);
        doc.SetSettings(5, 5, 0, TileSettings.Indoors);
        doc.SetCornerHeightCm(5, 5, 0, 150);
        TileObject inside = doc.AddObject("tree", 6, 6, 0, 1, new[] { "old" });
        doc.SetMarker("inside", 6, 5, 0, new[] { "m" });
        var ed = new TileEditingDocument(doc, Cat);
        string before = TileWorldHash.OfWorld(doc);

        var snapshot = new SnapshotRectCommand("Stamp", new TileRect(4, 4, 4, 4), new[] { 0 }, d =>
        {
            d.SetUnderlay(5, 5, 0, 6);
            d.SetOverlay(5, 5, 0, 0);
            d.SetOverlayShape(5, 5, 0, TileOverlayShape.Full);
            d.SetOverlayRotation(5, 5, 0, 0);
            d.SetSettings(5, 5, 0, TileSettings.None);
            d.SetCornerHeightCm(5, 5, 0, -40);
            d.RemoveObject(inside.Id);
            d.AddObject("bush", 4, 4, 0, 0);
            d.RemoveMarker("inside");
            d.SetMarker("added", 7, 7, 0, new[] { "new" });
        });
        ed.Execute(snapshot);

        Assert.Equal(6, doc.GetUnderlay(5, 5, 0));
        Assert.Equal(-40, doc.CornerHeightCm(5, 5, 0));
        Assert.Null(doc.FindObject(inside.Id));
        Assert.Null(doc.FindMarker("inside"));
        Assert.NotNull(doc.FindMarker("added"));
        Assert.NotEqual(before, TileWorldHash.OfWorld(doc));

        Assert.True(ed.Undo());

        Assert.Equal(3, doc.GetUnderlay(5, 5, 0));
        Assert.Equal(4, doc.GetOverlay(5, 5, 0));
        Assert.Equal(TileOverlayShape.DiagonalHalf, doc.GetOverlayShape(5, 5, 0));
        Assert.Equal(2, doc.GetOverlayRotation(5, 5, 0));
        Assert.Equal(TileSettings.Indoors, doc.GetSettings(5, 5, 0));
        Assert.Equal(150, doc.CornerHeightCm(5, 5, 0));
        TileObject back = doc.FindObject(inside.Id)!;
        Assert.Equal(inside.Id, back.Id);
        Assert.Equal(6, back.X);
        Assert.Equal(6, back.Z);
        Assert.Equal(1, back.Rotation);
        Assert.Equal(new[] { "old" }, back.Tags);
        TileMarker marker = doc.FindMarker("inside")!;
        Assert.Equal(6, marker.X);
        Assert.Equal(new[] { "m" }, marker.Tags);
        Assert.Null(doc.FindMarker("added"));
        Assert.Single(doc.AllObjects());
        Assert.Equal(before, TileWorldHash.OfWorld(doc));
    }

    [Fact]
    public void A_snapshot_replays_the_first_effect_without_rerunning_its_action()
    {
        TileEditingDocument ed = Editing(out TileWorldDocument doc);
        ushort value = 11;
        var snapshot = new SnapshotRectCommand("Paint", new TileRect(4, 4, 2, 2), [0], d => d.SetUnderlay(4, 4, 0, value++));

        ed.Execute(snapshot);
        Assert.Equal((ushort)11, doc.GetUnderlay(4, 4, 0));
        Assert.True(ed.Undo());
        Assert.Equal((ushort)1, doc.GetUnderlay(4, 4, 0));
        Assert.True(ed.Redo());
        Assert.Equal((ushort)11, doc.GetUnderlay(4, 4, 0));
        Assert.True(ed.Undo());
        Assert.Equal((ushort)1, doc.GetUnderlay(4, 4, 0));
    }

    [Fact]
    public void A_snapshot_puts_a_derived_height_layer_back_to_derived_on_a_higher_plane()
    {
        TileEditingDocument ed = Editing(out TileWorldDocument doc);
        var region = new RegionCoord(0, 0);
        Assert.Null(doc.GetRegion(region)!.Plane(1).Heights);
        string before = TileWorldHash.OfWorld(doc);

        var snapshot = new SnapshotRectCommand("Lift", new TileRect(4, 4, 4, 4), new[] { 1 },
            d => d.SetCornerHeightCm(5, 5, 1, 900));
        ed.Execute(snapshot);

        // The first write materialises the whole plane, which is a different thing on disk from "derive from
        // plane 0 plus the plane lift", so only putting the null back restores the document byte for byte.
        Assert.NotNull(doc.GetRegion(region)!.Plane(1).Heights);
        Assert.Equal(900, doc.CornerHeightCm(5, 5, 1));

        Assert.True(ed.Undo());

        Assert.Null(doc.GetRegion(region)!.Plane(1).Heights);
        Assert.Equal(300, doc.CornerHeightCm(5, 5, 1));
        Assert.Equal(before, TileWorldHash.OfWorld(doc));
    }

    [Fact]
    public void A_mutation_that_throws_part_way_is_rolled_back_and_the_exception_carries_on()
    {
        TileWorldDocument doc = TileWorldTestData.FlatWorld();
        doc.SetUnderlay(5, 5, 0, 3);
        doc.SetCornerHeightCm(5, 5, 0, 150);
        TileObject standing = doc.AddObject("tree", 6, 6, 0, 1, new[] { "old" });
        doc.SetMarker("here", 6, 5, 0, null);
        var ed = new TileEditingDocument(doc, Cat);
        string before = TileWorldHash.OfWorld(doc);

        var failure = new TileWorldException("mutation failed");
        var snapshot = new SnapshotRectCommand("Half a stamp", new TileRect(4, 4, 4, 4), new[] { 0 }, d =>
        {
            d.SetUnderlay(5, 5, 0, 9);
            d.SetCornerHeightCm(5, 5, 0, -40);
            d.RemoveObject(standing.Id);
            d.AddObject("bush", 4, 4, 0, 0);
            d.RemoveMarker("here");
            throw failure;
        });

        TileWorldException ex = Assert.Throws<TileWorldException>(() => ed.Execute(snapshot));

        // The pre-image is already in hand when the mutation throws, so there is no reason to leave the rect
        // half stamped and every reason not to: this command is discarded rather than pushed onto the stack.
        Assert.Same(failure, ex);
        Assert.Equal(3, doc.GetUnderlay(5, 5, 0));
        Assert.Equal(150, doc.CornerHeightCm(5, 5, 0));
        Assert.Equal(6, doc.FindObject(standing.Id)!.X);
        Assert.NotNull(doc.FindMarker("here"));
        Assert.Single(doc.AllObjects());
        Assert.Equal(before, TileWorldHash.OfWorld(doc));
        Assert.Equal(0, ed.History.UndoDepth);
        Assert.False(ed.IsDirty);
    }

    [Fact]
    public void A_snapshot_reports_its_rect_on_every_listed_plane()
    {
        var rect = new TileRect(4, 4, 6, 7);
        var snapshot = new SnapshotRectCommand("Stamp", rect, new[] { 0, 2 }, _ => { });

        Assert.Equal(
            new[] { new TileDirtyRect(rect, 0), new TileDirtyRect(rect, 2) },
            snapshot.DirtyRects.ToArray());
    }

    [Fact]
    public void A_snapshot_takes_back_its_writes_outside_the_declared_rect()
    {
        TileWorldDocument doc = TileWorldTestData.FlatWorld();
        TileObject reaching = doc.AddObject("hall", 3, 5, 0, 0, null);
        var ed = new TileEditingDocument(doc, Cat);
        var snapshot = new SnapshotRectCommand("Clear", new TileRect(4, 4, 4, 4), [0], d =>
        {
            d.RemoveObject(reaching.Id);
            d.SetSettings(20, 20, 0, TileSettings.Blocked);
        });
        ed.Execute(snapshot);
        Assert.Null(doc.FindObject(reaching.Id));
        Assert.Equal(TileCollisionFlags.Blocked, ed.Collision.Get(20, 20, 0));
        Assert.Contains(ed.PendingRebuilds, area => area.Plane == 0 && area.Rect.Contains(20, 20));

        Assert.True(ed.Undo());

        Assert.NotNull(doc.FindObject(reaching.Id));
        Assert.Equal(TileSettings.None, doc.GetSettings(20, 20, 0));
        Assert.Equal(TileCollisionFlags.None, ed.Collision.Get(20, 20, 0));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Issue", "2300")]
    public void Undo_rebuilds_the_footprint_last_baked_before_a_catalog_shrink(bool grewOnRedo)
    {
        var doc = TileWorldTestData.FlatWorld(1, default, new(1, 0));
        var catalogs = TileWorldTestData.EditingCatalogs();
        var beam = catalogs.Archetype("beam")!;
        var editor = new TileEditingDocument(doc, catalogs);
        if (grewOnRedo)
        {
            beam.SizeX = 1;
            editor.Execute(new PlaceObjectCommand(catalogs, "beam", 63, 10, 0, 0));
            Assert.True(editor.Undo());
            beam.SizeX = 3;
            Assert.True(editor.Redo());
        }
        else
            editor.Execute(new SnapshotRectCommand("Place beam", new(4, 4, 1, 1), [0],
                d => d.AddObject("beam", 63, 10, 0, 0)));

        CheckFreshBake();
        for (int x = 63; x <= 65; x++)
            Assert.Contains(editor.PendingRebuilds, area => area.Plane == 0 && area.Rect.Contains(x, 10));
        editor.AcknowledgeRebuilds();
        beam.SizeX = 1;

        Assert.True(editor.Undo());

        CheckFreshBake();
        for (int x = 63; x <= 65; x++)
            Assert.Contains(editor.PendingRebuilds, area => area.Plane == 0 && area.Rect.Contains(x, 10));

        void CheckFreshBake()
        {
            var fresh = TileCollisionBaker.Bake(doc, catalogs);
            Assert.Equal(fresh.Regions, editor.Collision.Regions);
            foreach (RegionCoord coord in fresh.Regions)
            {
                using var expected = new TileCollisionFlagsView(fresh.Block(coord));
                using var actual = new TileCollisionFlagsView(editor.Collision.Block(coord));
                Assert.Equal(expected.Plane(0).ToArray(), actual.Plane(0).ToArray());
            }
        }
    }

    [Fact]
    [Trait("Issue", "2300")]
    public void A_snapshot_rebuilds_the_placed_objects_footprint_outside_its_declared_rect()
    {
        var doc = TileWorldTestData.FlatWorld(1, default, new(1, 0));
        var editor = new TileEditingDocument(doc, Cat);
        var footprint = new TileRect(63, 10, 3, 2);
        var stamp = new SnapshotRectCommand("Place hall", new(4, 4, 1, 1), [0],
            d => d.AddObject("hall", 63, 10, 0, 1));

        editor.Execute(stamp);
        Check(TileCollisionFlags.Blocked);
        editor.AcknowledgeRebuilds();
        Assert.True(editor.Undo());
        Check(TileCollisionFlags.None);
        editor.AcknowledgeRebuilds();
        Assert.True(editor.Redo());
        Check(TileCollisionFlags.Blocked);

        void Check(TileCollisionFlags flags)
        {
            Assert.Equal(flags, editor.Collision.Get(65, 11, 0));
            Assert.Contains(new TileDirtyRect(footprint, 0), editor.PendingRebuilds);
            Assert.DoesNotContain(editor.PendingRebuilds, area => area.Plane == 0 && area.Rect.Contains(64, 13));
        }
    }

    [Fact]
    [Trait("Issue", "2300")]
    public void Snapshot_rebuilds_keep_order_and_skip_footprints_already_covered()
    {
        var doc = TileWorldTestData.FlatWorld(2);
        var editor = new TileEditingDocument(doc, Cat);
        var named = new TileRect(4, 4, 1, 1);
        var hall = new TileRect(12, 12, 3, 2);
        var stamp = new SnapshotRectCommand("Place objects", named, [0], d =>
        {
            d.AddObject("tree", named.X, named.Z, 0, 0);
            d.AddObject("hall", hall.X, hall.Z, 0, 1);
            d.AddObject("tree", 13, 12, 0, 0);
            d.AddObject("tree", 13, 12, 1, 0);
        });

        editor.Execute(stamp);

        TileDirtyRect[] expected = [new(named, 0), new(hall, 0), new(new(13, 12, 1, 1), 1)];
        Assert.Equal(expected, editor.PendingRebuilds);
    }
}
