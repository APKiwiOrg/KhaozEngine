using System;
using System.Collections.Generic;
using System.IO;
using KhaozEngine.TileEdit;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;

namespace KhaozEngine.Tests.TileEdit;

public sealed class TileEditSaveOutcomeTests
{
    [Theory]
    [InlineData(TileWorldSaveOutcome.Saved, true)]
    [InlineData(TileWorldSaveOutcome.SavedWithLeftovers, true)]
    [InlineData(TileWorldSaveOutcome.Uncertain, false)]
    [InlineData(TileWorldSaveOutcome.Refused, false)]
    public void Editor_acknowledges_only_the_committed_home_outcomes(TileWorldSaveOutcome outcome, bool committed)
    {
        using var tmp = new TempDir();
        string path = tmp.Sub("world");
        var backend = new SaveBackend(tmp) { Outcome = outcome };
        var session = Open(tmp, backend);
        var doc = session.Editing!.Document;
        var names = doc.Source!.Markers;
        session.Execute(_ => new SetMarkerCommand("m", 5, 5, 0));

        if (outcome == TileWorldSaveOutcome.Saved) session.Save();
        else Assert.Equal(outcome, Assert.Throws<TileWorldException>(() => session.Save()).SaveOutcome);

        Assert.Equal(!committed, session.Summary().Dirty);
        Assert.Equal(committed, doc.Source.FindMarker("m") is not null);
        Assert.Equal(committed, TileWorldFile.Load(path).FindMarker("m") is not null);
        Assert.Equal(committed, names.Count == 1);
        if (outcome == TileWorldSaveOutcome.Uncertain)
        {
            Assert.True(session.Undo().Dirty);
            Assert.Null(doc.FindMarker("m"));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void An_uncertain_save_accepts_either_candidate_and_refuses_a_third_revision(bool published, bool overwritten)
    {
        using var tmp = new TempDir();
        var backend = new SaveBackend(tmp) { Outcome = TileWorldSaveOutcome.Uncertain, PublishUncertain = published };
        var session = Open(tmp, backend);
        session.Execute(_ => new SetMarkerCommand("m", 5, 5, 0));
        Assert.Equal(TileWorldSaveOutcome.Uncertain, Assert.Throws<TileWorldException>(() => session.Save()).SaveOutcome);
        string path = tmp.Sub("world");
        var disk = TileWorldFile.Load(path);
        Assert.Equal(published, disk.FindMarker("m") is not null);
        if (overwritten)
        {
            disk.DisplayName = "Another editor";
            TileWorldFile.Save(disk, path);
        }
        backend.Outcome = TileWorldSaveOutcome.Saved;

        if (overwritten)
        {
            var error = Assert.Throws<TileWorldException>(() => session.Save());
            Assert.Equal(TileWorldRefusal.WorldChangedOnDisk, error.Reason);
            Assert.True(session.Summary().Dirty);
            Assert.Equal("Another editor", TileWorldFile.Load(path).DisplayName);
        }
        else
        {
            session.Save();
            Assert.False(session.Summary().Dirty);
            Assert.Equal(5, TileWorldFile.Load(path).FindMarker("m")!.X);
        }
    }

    [Fact]
    [Trait("Issue", "2414")]
    public void Copy_of_a_direct_edit_keeps_home_dirty_and_reports_the_missing_catalog()
    {
        using var tmp = new TempDir();
        var backend = new SaveBackend(tmp);
        var session = Open(tmp, backend);
        session.Execute(_ => new SetMarkerCommand("m", 5, 5, 0));
        session.Save();
        session.Editing!.Document.FindMarker("m")!.X = 6;

        var copy = session.SaveCopy(tmp.Sub("copy"));

        Assert.Equal(TileEditTestWorld.CatalogFileName, Assert.Single(copy.UnresolvedCatalogPaths!));
        Assert.True(session.Summary().Dirty);
        Assert.Equal(5, TileWorldFile.Load(tmp.Sub("world")).FindMarker("m")!.X);
        Assert.Equal(6, TileWorldFile.Load(copy.Path).FindMarker("m")!.X);
        session.Save();
        Assert.False(session.Summary().Dirty);
        Assert.Equal(6, TileWorldFile.Load(tmp.Sub("world")).FindMarker("m")!.X);
    }

    [Fact]
    public void Competing_editor_gets_a_region_diff_and_can_explicitly_replace_with_its_work()
    {
        using var tmp = new TempDir();
        var backend = new SaveBackend(tmp);
        var earlier = Open(tmp, backend);
        string path = tmp.Sub("world");
        var later = new TileEditSession(null, backend);
        later.Open(path);
        earlier.Execute(_ => new SetMarkerCommand("first", 5, 5, 0));
        earlier.Save();
        later.Execute(_ => new SetMarkerCommand("second", 6, 5, 0));

        var error = Assert.Throws<TileWorldException>(() => later.Save());
        Assert.Equal(TileWorldRefusal.WorldChangedOnDisk, error.Reason);
        Assert.Equal(path, error.WorldDirectory);
        Assert.NotEqual(error.ExpectedHash, error.ActualHash);
        Assert.True(error.DiskChange!.RegionComparisonAvailable);
        Assert.Equal(new RegionCoord(0, 0), Assert.Single(error.DiskChange.ChangedRegions));
        Assert.Empty(error.DiskChange.AddedRegions);
        Assert.Empty(error.DiskChange.RemovedRegions);
        Assert.True(later.Summary().Dirty);
        Assert.NotNull(later.Editing!.Document.FindMarker("second"));
        Assert.NotNull(TileWorldFile.Load(path).FindMarker("first"));

        later.Save(replace: true);
        Assert.NotNull(TileWorldFile.Load(path).FindMarker("second"));
        Assert.False(later.Summary().Dirty);
    }

    [Fact]
    public void Tracked_unload_refuses_an_edit_that_did_not_set_the_region_dirty_flag()
    {
        using var tmp = new TempDir();
        var session = Open(tmp, new SaveBackend(tmp));
        session.Execute(_ => new SetMarkerCommand("m", 5, 5, 0));
        session.Save();
        var doc = session.Editing!.Document;
        var key = new RegionCoord(0, 0);
        doc.FindMarker("m")!.X = 6;
        Assert.False(doc.GetRegion(key)!.Dirty);

        var error = Assert.Throws<TileWorldException>(() => doc.Source!.Unload(key));
        Assert.Equal(TileWorldRefusal.RegionDirty, error.Reason);
        Assert.Equal(key, error.Region);
        session.Save();
        Assert.True(doc.Source!.Unload(key));
        Assert.Equal(6, Assert.Single(doc.Source.EnsureLoaded(key)!.Markers).X);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Acknowledgment_preparation_and_a_lost_commit_reply_leave_the_home_content_unacknowledged(bool lostReply)
    {
        using var tmp = new TempDir();
        var backend = new SaveBackend(tmp) { LoseReply = lostReply, OmitResidentHash = !lostReply };
        var session = Open(tmp, backend);
        string path = tmp.Sub("world");
        session.Execute(_ => new SetMarkerCommand("m", 5, 5, 0));

        if (lostReply)
            Assert.Equal(TileWorldSaveOutcome.Uncertain, Assert.Throws<TileWorldException>(() => session.Save()).SaveOutcome);
        else
            Assert.Throws<InvalidDataException>(() => session.Save());

        Assert.True(session.Summary().Dirty);
        Assert.Null(session.Editing!.Document.Source!.FindMarker("m"));
        Assert.Equal(lostReply, TileWorldFile.Load(path).FindMarker("m") is not null);
    }

    [Theory]
    [InlineData(TileWorldSaveOutcome.Saved, true, true)]
    [InlineData(TileWorldSaveOutcome.SavedWithLeftovers, true, true)]
    [InlineData(TileWorldSaveOutcome.Uncertain, false, true)]
    [InlineData(TileWorldSaveOutcome.Refused, false, false)]
    public void Create_keeps_the_prior_session_until_the_new_world_is_committed(TileWorldSaveOutcome outcome,
        bool installed, bool onDisk)
    {
        using var tmp = new TempDir();
        var backend = new SaveBackend(tmp) { Outcome = outcome, PublishUncertain = true };
        var session = Open(tmp, backend);
        string next = tmp.Sub("created");

        if (outcome == TileWorldSaveOutcome.Saved)
            Assert.False(session.Create(next, "created", "New", 1, 1f, []).Summary.Dirty);
        else
            Assert.Equal(outcome, Assert.Throws<TileWorldException>(() =>
                session.Create(next, "created", "New", 1, 1f, [])).SaveOutcome);

        Assert.Equal(installed ? next : tmp.Sub("world"), session.DocumentPath);
        Assert.Equal(onDisk, TileWorldFile.Exists(next));
        Assert.False(session.Summary().Dirty);
    }

    [Fact]
    public void Formatting_only_change_refuses_save_with_a_complete_empty_region_diff()
    {
        using var tmp = new TempDir();
        var session = Open(tmp, new SaveBackend(tmp));
        string path = tmp.Sub("world");
        File.AppendAllText(TileWorldFile.ManifestPath(path), "\n");
        session.Execute(_ => new SetMarkerCommand("m", 5, 5, 0));

        var refusal = Assert.Throws<TileWorldException>(() => session.Save());

        Assert.Equal(TileWorldRefusal.WorldChangedOnDisk, refusal.Reason);
        Assert.NotEqual(refusal.ExpectedHash, refusal.ActualHash);
        var difference = refusal.DiskChange!;
        Assert.True(difference.RegionComparisonAvailable);
        Assert.False(difference.OtherManifestChanged);
        Assert.Empty(difference.AddedRegions);
        Assert.Empty(difference.RemovedRegions);
        Assert.Empty(difference.ChangedRegions);
        Assert.True(session.Summary().Dirty);
    }

    [Fact]
    public void Conflict_diff_lists_added_and_removed_regions_in_coordinate_order()
    {
        using var tmp = new TempDir();
        string path = tmp.Sub("world");
        TileEditTestWorld.NewSession(path);
        var disk = TileWorldFile.Load(path);
        var removed = new RegionCoord(1, 0);
        disk.GetOrCreateRegion(removed);
        TileWorldFile.Save(disk, path);
        var session = new TileEditSession(null, new SaveBackend(tmp));
        session.Open(path);
        var first = new RegionCoord(2, -1);
        var second = new RegionCoord(-1, 1);
        disk.DeleteRegion(removed);
        disk.GetOrCreateRegion(second);
        disk.GetOrCreateRegion(first);
        TileWorldFile.Save(disk, path);

        var refusal = Assert.Throws<TileWorldException>(() => session.Save());

        Assert.Equal(TileWorldRefusal.WorldChangedOnDisk, refusal.Reason);
        Assert.Equal(new[] { first, second }, refusal.DiskChange!.AddedRegions);
        Assert.Equal(removed, Assert.Single(refusal.DiskChange.RemovedRegions));
        Assert.Empty(refusal.DiskChange.ChangedRegions);
    }

    private static TileEditSession Open(TempDir tmp, SaveBackend backend)
    {
        string path = tmp.Sub("world");
        TileEditTestWorld.NewSession(path);
        var session = new TileEditSession(null, backend);
        session.Open(path);
        return session;
    }

    private sealed class SaveBackend(TempDir tmp) : ITileSaveBackend
    {
        private static readonly RegionCoord Key = new(0, 0);
        internal TileWorldSaveOutcome Outcome { get; set; } = TileWorldSaveOutcome.Saved;
        internal bool PublishUncertain { get; init; }
        internal bool LoseReply { get; init; }
        internal bool OmitResidentHash { get; init; }

        public TilePreparedSave Prepare(TileSaveLock lease, TileSaveDestination destination, TileVersionHold version,
            RegionCoord[] changed, bool create)
        {
            var previous = Read(lease.AbsoluteDirectory);
            if (!destination.Replace && destination.Baseline is { } baseline &&
                !SameRevision(baseline.Known, previous) &&
                (baseline.Attempted is null || !SameRevision(baseline.Attempted, previous)))
                throw TileSaveConflict.Describe(lease, destination, baseline.Known.Hash, previous.Hash, null);

            string stage = tmp.Sub(Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            var region = TileFileWriter.WriteRegion(version, Key);
            var manifest = TileFileWriter.WriteManifest(version, [], []);
            File.WriteAllBytes(TileWorldFile.ManifestPath(stage), manifest.Bytes);
            return new Plan(lease.AbsoluteDirectory, previous, Read(stage), region, manifest,
                Outcome, PublishUncertain, LoseReply, OmitResidentHash);
        }

        private static bool SameRevision(TileSavedManifest a, TileSavedManifest b) =>
            StringComparer.OrdinalIgnoreCase.Equals(a.Hash, b.Hash);

        private static TileSavedManifest Read(string path)
        {
            if (!TileWorldFile.Exists(path)) return new(default, null);
            using var capture = TileManifestCapture.Read(path, path);
            return capture.Open(null, trackSaveState: true).SavedManifest!;
        }

        private sealed class Plan(string path, TileSavedManifest before, TileSavedManifest after,
            TileFileBytes region, TileFileBytes manifest, TileWorldSaveOutcome outcome, bool publishUncertain,
            bool loseReply, bool omitResidentHash) : TilePreparedSave
        {
            internal override TileSavedManifest Previous => before;
            internal override TileSavedManifest Next => after;
            internal override IReadOnlyDictionary<RegionCoord, string> ResidentHashes { get; } =
                omitResidentHash ? new Dictionary<RegionCoord, string>() : new Dictionary<RegionCoord, string> { [Key] = region.Hash };

            internal override TileWorldSaveOutcome Commit()
            {
                if (outcome is TileWorldSaveOutcome.Saved or TileWorldSaveOutcome.SavedWithLeftovers ||
                    (outcome == TileWorldSaveOutcome.Uncertain && publishUncertain))
                {
                    Directory.CreateDirectory(Path.Combine(path, TileWorldFile.RegionsDirectoryName));
                    TileWorldFile.WriteAtomic(TileWorldFile.RegionPath(path, Key), region.Bytes);
                    TileWorldFile.WriteAtomic(TileWorldFile.ManifestPath(path), manifest.Bytes);
                }
                if (loseReply) throw new IOException("The commit reply was lost.");
                return outcome;
            }

            internal override void ThrowFailure() => throw new TileWorldException(TileWorldRefusal.WorldSaveIoFailed, "Save interrupted.");
            public override void Dispose() { }
        }
    }
}
