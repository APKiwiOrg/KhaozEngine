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

    [Fact]
    public void A_child_that_throws_reverts_the_children_already_applied_and_rethrows()
    {
        TileEditingDocument ed = Editing(out TileWorldDocument doc);
        var log = new List<string>();
        var failure = new TileWorldException("apply failed");
        var composite = new CompositeCommand("Doomed", new ITileCommand[]
        {
            new RecordingCommand(log, "a", 1),
            new RecordingCommand(log, "b", 2),
            new RecordingCommand(log, "c", 3, applyFailure: failure),
        });

        TileWorldException ex = Assert.Throws<TileWorldException>(() => ed.Execute(composite));

        Assert.Same(failure, ex);
        Assert.Equal(new[] { "apply a", "apply b", "revert b", "revert a" }, log);
        Assert.Equal(1, doc.GetUnderlay(1, 0, 0));
        Assert.Equal(1, doc.GetUnderlay(2, 0, 0));
        Assert.Equal(0, ed.History.UndoDepth);
        Assert.False(ed.IsDirty);
    }

    [Fact]
    public void A_rollback_that_throws_finishes_the_rest_and_keeps_the_original_failure_first()
    {
        TileEditingDocument ed = Editing(out TileWorldDocument doc);
        var log = new List<string>();
        var failure = new TileWorldException("apply failed");
        var rollbackFailure = new TileWorldException("rollback failed");
        var composite = new CompositeCommand("Stuck", new ITileCommand[]
        {
            new RecordingCommand(log, "a", 1),
            new RecordingCommand(log, "b", 2, revertFailure: rollbackFailure),
            new RecordingCommand(log, "c", 3, applyFailure: failure),
        });

        AggregateException ex = Assert.Throws<AggregateException>(() => ed.Execute(composite));

        // b's failed revert must not stop a's, and must not become the exception the caller sees first: the
        // apply failure is the one that explains the edit.
        Assert.Equal(new[] { "apply a", "apply b", "revert b", "revert a" }, log);
        Assert.Equal(2, ex.InnerExceptions.Count);
        Assert.Same(failure, ex.InnerExceptions[0]);
        Assert.Same(rollbackFailure, ex.InnerExceptions[1]);
        Assert.Equal(1, doc.GetUnderlay(1, 0, 0));
        Assert.Equal(0, ed.History.UndoDepth);
    }

    sealed class StubbornCommand(ITileCommand inner) : ITileCommand
    {
        public bool FailNextRevert { get; set; }
        public bool FailAfterNextApply { get; set; }

        public string Label => inner.Label;
        public IEnumerable<TileDirtyRect> DirtyRects => inner.DirtyRects;
        public bool TryMerge(ITileCommand next) => false;

        public void Apply(TileWorldDocument doc)
        {
            inner.Apply(doc);
            bool fail = FailAfterNextApply;
            FailAfterNextApply = false;
            if (fail) throw new TileWorldException("apply failed");
        }

        public void Revert(TileWorldDocument doc)
        {
            bool fail = FailNextRevert;
            FailNextRevert = false;
            if (fail) throw new TileWorldException("revert failed");
            inner.Revert(doc);
        }
    }

    [Theory]
    [InlineData("remove")]
    [InlineData("place and rotate")]
    [InlineData("delete, create and paint")]
    public void An_undo_after_one_that_threw_reverts_only_the_children_still_applied(string rest)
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
            _ => [first, new DeleteRegionCommand(default), new CreateRegionCommand(default), Paint(8, x: 6)],
        });
        ed.Execute(composite);
        string after = TileWorldHash.OfWorld(doc);

        foreach (bool applyAgain in new[] { false, true })
        {
            first.FailNextRevert = true;
            Assert.Throws<TileWorldException>(() => ed.Undo());
            Assert.Equal(2, ed.History.UndoDepth);
            // Applied again as a whole, so the next revert has every child to take back.
            if (applyAgain) composite.Apply(doc);
            Assert.True(ed.Undo());
            Assert.Equal(before, TileWorldHash.OfWorld(doc));
            Assert.True(ed.Redo());
            Assert.Equal(after, TileWorldHash.OfWorld(doc));
        }
        Assert.True(ed.Undo());
        Assert.True(ed.Undo());

        static ITileCommand Paint(ushort material, int x = 2) => new SetTilesCommand(new(x, 2, 2, 2), 0, material, null, null, null, null);
    }

    static ITileCommand Block() => new SetTilesCommand(new(3, 3, 1, 1), 0, null, null, null, null, TileSettings.Blocked);

    static void AssertBlocked(TileEditingDocument ed, bool blocked)
    {
        Assert.Equal(blocked, ed.Document.GetSettings(3, 3, 0) == TileSettings.Blocked);
        Assert.Equal(blocked, (ed.Collision.Get(3, 3, 0) & TileCollisionFlags.Blocked) != 0);
        Assert.Contains(new TileDirtyRect(new(3, 3, 1, 1), 0), ed.PendingRebuilds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_undo_that_stops_half_way_is_a_change_and_no_save_of_it_names_a_later_state(bool saveBetween)
    {
        TileEditingDocument ed = Editing(out _);
        ed.MarkSaved();
        var first = new StubbornCommand(new SetTilesCommand(new(5, 5, 1, 1), 0, 7, null, null, null, null));
        ed.Execute(new CompositeCommand("Two", [first, Block()]));
        AssertBlocked(ed, true);

        for (int round = 0; round < 2; round++)
        {
            // The first round leaves a save from before the step, the second one a save of the whole step.
            ed.AcknowledgeRebuilds();
            first.FailNextRevert = true;
            Assert.Throws<TileWorldException>(() => ed.Undo());
            Assert.True(ed.IsDirty);
            AssertBlocked(ed, false);
            if (saveBetween)
            {
                ed.MarkSaved();
                Assert.False(ed.IsDirty);
            }

            Assert.True(ed.Undo());
            Assert.Equal(saveBetween || round == 1, ed.IsDirty);
            Assert.True(ed.Redo());
            Assert.True(ed.IsDirty);
            AssertBlocked(ed, true);
            ed.MarkSaved();
        }
        Assert.True(ed.Undo());
        Assert.True(ed.Redo());
        Assert.False(ed.IsDirty);
    }

    [Fact]
    public void A_redo_that_stops_half_way_is_a_change_until_the_next_save_of_a_whole_state()
    {
        TileEditingDocument ed = Editing(out _);
        var step = new StubbornCommand(Block());
        ed.Execute(step);
        Assert.True(ed.Undo());
        ed.MarkSaved();
        ed.AcknowledgeRebuilds();
        step.FailAfterNextApply = true;
        Assert.Throws<TileWorldException>(() => ed.Redo());
        Assert.True(ed.IsDirty);
        AssertBlocked(ed, true);
        ed.MarkSaved();
        Assert.False(ed.IsDirty);

        // Back at the depth of that save, but without what it held.
        Assert.True(ed.Redo());
        Assert.True(ed.Undo());
        AssertBlocked(ed, false);
        Assert.True(ed.IsDirty);

        // A new edit drops the step, so a save counts again.
        step.FailAfterNextApply = true;
        Assert.Throws<TileWorldException>(() => ed.Redo());
        ed.Execute(new SetTilesCommand(new(8, 8, 1, 1), 0, 6, null, null, null, null));
        ed.MarkSaved();
        Assert.True(ed.Undo());
        Assert.True(ed.Redo());
        Assert.False(ed.IsDirty);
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
    public void A_snapshot_reruns_its_mutation_on_redo_without_recapturing()
    {
        TileEditingDocument ed = Editing(out TileWorldDocument doc);
        int runs = 0;
        var snapshot = new SnapshotRectCommand("Paint", new TileRect(4, 4, 2, 2), new[] { 0 }, d =>
        {
            runs++;
            d.SetUnderlay(4, 4, 0, (ushort)(10 + runs));
        });

        ed.Execute(snapshot);
        Assert.Equal(11, doc.GetUnderlay(4, 4, 0));
        Assert.True(ed.Undo());
        Assert.Equal(1, doc.GetUnderlay(4, 4, 0));
        Assert.True(ed.Redo());
        Assert.Equal(2, runs);
        Assert.Equal(12, doc.GetUnderlay(4, 4, 0));

        // The redo must not have recaptured, so a second undo still restores the ORIGINAL underlay rather than
        // the 11 the first apply left behind.
        Assert.True(ed.Undo());
        Assert.Equal(1, doc.GetUnderlay(4, 4, 0));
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
    public void A_snapshot_does_not_capture_an_object_whose_anchor_is_outside_the_rect()
    {
        TileWorldDocument doc = TileWorldTestData.FlatWorld();
        // The hall is anchored at x 3, one tile west of the rect, and is 2 wide, so its footprint reaches into
        // the rect at x 4. Only the ANCHOR decides, which is the documented limitation of the snapshot.
        TileObject reaching = doc.AddObject("hall", 3, 5, 0, 0, null);
        var ed = new TileEditingDocument(doc, Cat);

        var snapshot = new SnapshotRectCommand("Clear", new TileRect(4, 4, 4, 4), new[] { 0 },
            d => d.RemoveObject(reaching.Id));
        ed.Execute(snapshot);
        Assert.Null(doc.FindObject(reaching.Id));

        Assert.True(ed.Undo());
        Assert.Null(doc.FindObject(reaching.Id));
    }
}
