using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using KhaozEngine.TileEdit;
using KhaozEngine.TileEdit.Tools;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using ModelContextProtocol;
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
        var backend = outcome == TileWorldSaveOutcome.Saved ? null : new SaveBackend(tmp) { Outcome = outcome };
        var session = Open(tmp, backend);
        var doc = session.Editing!.Document;
        var names = doc.Source!.Markers;
        session.Execute(_ => new SetMarkerCommand("m", 5, 5, 0));

        if (outcome == TileWorldSaveOutcome.Saved) session.Save();
        else
        {
            var tool = new WorldTools(session, new QueryService(session), new MutationService(session));
            var error = Assert.Throws<TileSaveToolException>(() => tool.WorldSave());
            Assert.Equal(outcome, error.Outcome);
            Assert.Equal(outcome, Assert.IsType<TileWorldException>(error.InnerException).SaveOutcome);
        }

        if (backend is not null) Assert.Equal(1, backend.LastPlan!.ReleaseCount);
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
        var session = Open(tmp);
        session.Execute(_ => new SetMarkerCommand("m", 5, 5, 0));
        session.Save();
        var doc = session.Editing!.Document;
        doc.FindMarker("m")!.X = 6;
        Assert.False(doc.GetRegion(new RegionCoord(0, 0))!.Dirty);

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
        var earlier = Open(tmp);
        string path = tmp.Sub("world");
        var later = new TileEditSession(null, TileNativeVersionSave.Instance);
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
    public void A_commit_recheck_conflict_reaches_the_tool_with_the_same_diff_as_a_plan_conflict()
    {
        using var tmp = new TempDir();
        var backend = new SaveBackend(tmp) { ChangeBeforeCommit = true };
        var session = Open(tmp, backend);
        session.Execute(_ => new SetMarkerCommand("m", 6, 5, 0));
        var tool = new WorldTools(session, new QueryService(session), new MutationService(session));

        var error = Assert.IsType<TileWorldException>(Assert.ThrowsAny<McpException>(() => tool.WorldSave()).InnerException);

        Assert.Equal(TileWorldRefusal.WorldChangedOnDisk, error.Reason);
        Assert.Equal(TileWorldSaveOutcome.Refused, error.SaveOutcome);
        var diff = Assert.IsType<TileWorldDiskChange>(error.DiskChange);
        Assert.True(diff.RegionComparisonAvailable);
        Assert.True(diff.OtherManifestChanged);
        Assert.Empty(diff.ChangedRegions);
        Assert.Null(TileWorldFile.Load(tmp.Sub("world")).FindMarker("m"));
        Assert.True(session.Summary().Dirty);
        Assert.Equal(1, backend.LastPlan!.ReleaseCount);
    }

    [Fact]
    public void Tracked_unload_refuses_an_edit_that_did_not_set_the_region_dirty_flag()
    {
        using var tmp = new TempDir();
        var session = Open(tmp);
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

        var doc = session.Editing!.Document;
        var firstPlan = backend.LastPlan!;
        Assert.Equal(1, firstPlan.ReleaseCount);
        Assert.True(session.Summary().Dirty);
        Assert.True(doc.GetRegion(new RegionCoord(0, 0))!.Dirty);
        Assert.NotNull(doc.FindMarker("m"));
        Assert.Null(doc.Source!.FindMarker("m"));
        Assert.Equal(lostReply, TileWorldFile.Load(path).FindMarker("m") is not null);
        if (lostReply)
        {
            backend.LoseReply = false;
            session.Save();
            Assert.False(session.Summary().Dirty);
            Assert.Equal(5, TileWorldFile.Load(path).FindMarker("m")!.X);
            Assert.NotSame(firstPlan, backend.LastPlan);
            Assert.Equal(1, backend.LastPlan!.ReleaseCount);
            Assert.Equal(1, firstPlan.ReleaseCount);
        }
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
        var backend = outcome == TileWorldSaveOutcome.Saved ? null : new SaveBackend(tmp) { Outcome = outcome, PublishUncertain = true };
        var session = Open(tmp, backend);
        string next = tmp.Sub("created");
        var tool = new WorldTools(session, new QueryService(session), new MutationService(session));

        if (outcome == TileWorldSaveOutcome.Saved)
            Assert.False(tool.WorldCreate(next, "created", "New", [], 1).Summary.Dirty);
        else
            Assert.Equal(outcome, Assert.Throws<TileSaveToolException>(() =>
                tool.WorldCreate(next, "created", "New", [], 1)).Outcome);

        Assert.Equal(installed ? next : tmp.Sub("world"), session.DocumentPath);
        Assert.Equal(onDisk, TileWorldFile.Exists(next));
        Assert.False(session.Summary().Dirty);
    }

    [Fact]
    public void Formatting_only_change_refuses_save_with_a_complete_empty_region_diff()
    {
        using var tmp = new TempDir();
        var session = Open(tmp);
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
        TileEditTestWorld.NewSession(path, new TileEditSession());
        var disk = TileWorldFile.Load(path);
        var removed = new RegionCoord(1, 0);
        disk.GetOrCreateRegion(removed);
        TileWorldFile.Save(disk, path);
        var session = new TileEditSession(null, TileNativeVersionSave.Instance);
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

    internal static TileEditSession Open(TempDir tmp, ITileSaveBackend? backend = null)
    {
        string path = tmp.Sub("world");
        TileEditTestWorld.NewSession(path, new TileEditSession());
        var session = new TileEditSession(null, backend ?? TileNativeVersionSave.Instance);
        session.Open(path);
        return session;
    }

    internal sealed class SaveBackend(TempDir tmp) : ITileSaveBackend
    {
        private static readonly RegionCoord Key = new(0, 0);
        internal TileWorldSaveOutcome Outcome { get; set; } = TileWorldSaveOutcome.Saved;
        internal bool PublishUncertain { get; init; }
        internal bool LoseReply { get; set; }
        internal bool OmitResidentHash { get; init; }
        internal bool ChangeBeforeCommit { get; init; }
        internal Plan? LastPlan { get; private set; }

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
            var old = previous.Rows?.Manifest.Regions.Find(row => row.Rx == Key.Rx && row.Rz == Key.Rz);
            bool writeRegion = old is null || destination.Force || destination.Replace || Array.IndexOf(changed, Key) >= 0;
            using (var stagingLease = TileSaveLock.Acquire(stage, create: true))
            {
                var stagingDestination = TileSaveState.Empty.Destination(stage, stage, stagingLease.Folder, force: true, replace: false);
                using var staged = TileNativeVersionSave.Instance.Prepare(stagingLease, stagingDestination, version, [Key], create: false);
                if (staged.Commit() != TileWorldSaveOutcome.Saved) staged.ThrowFailure();
            }
            byte[] region = File.ReadAllBytes(TileWorldFile.RegionPath(stage, Key));
            string manifestPath = TileWorldFile.ManifestPath(stage);
            if (!writeRegion && old is not null)
            {
                var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!;
                manifest["regions"]![0]!["hash"] = old.Hash;
                File.WriteAllText(manifestPath, manifest.ToJsonString());
            }
            return LastPlan = new Plan(lease.AbsoluteDirectory, previous, Read(stage), region, File.ReadAllBytes(manifestPath),
                Outcome, PublishUncertain, LoseReply, OmitResidentHash, writeRegion, ChangeBeforeCommit);
        }

        private static bool SameRevision(TileSavedManifest a, TileSavedManifest b) =>
            StringComparer.OrdinalIgnoreCase.Equals(a.Hash, b.Hash);

        private static TileSavedManifest Read(string path)
        {
            if (!TileWorldFile.Exists(path)) return new(default, null);
            using var capture = TileManifestCapture.Read(path, path);
            return capture.Open(null, trackSaveState: true).SavedManifest!;
        }

        internal sealed class Plan(string path, TileSavedManifest before, TileSavedManifest after,
            byte[] region, byte[] manifest, TileWorldSaveOutcome outcome, bool publishUncertain,
            bool loseReply, bool omitResidentHash, bool writeRegion, bool changeBeforeCommit) : TilePreparedSave
        {
            internal int ReleaseCount { get; private set; }
            internal override TileSavedManifest Previous => before;
            internal override TileSavedManifest Next => after;
            internal override IReadOnlyDictionary<RegionCoord, string> ResidentHashes { get; } =
                omitResidentHash ? new Dictionary<RegionCoord, string>() :
                    new Dictionary<RegionCoord, string> { [Key] = TileWorldHash.OfRegionBytes(region) };

            internal override TileWorldSaveOutcome Commit()
            {
                if (changeBeforeCommit)
                {
                    string manifestPath = TileWorldFile.ManifestPath(path);
                    var other = JsonNode.Parse(File.ReadAllText(manifestPath))!;
                    other["displayName"] = "External edit";
                    File.WriteAllText(manifestPath, other.ToJsonString());
                    return TileWorldSaveOutcome.Refused;
                }
                if (outcome is TileWorldSaveOutcome.Saved or TileWorldSaveOutcome.SavedWithLeftovers ||
                    (outcome == TileWorldSaveOutcome.Uncertain && publishUncertain) || loseReply)
                {
                    Directory.CreateDirectory(Path.Combine(path, TileWorldFile.RegionsDirectoryName));
                    if (writeRegion) TileWorldFile.WriteAtomic(TileWorldFile.RegionPath(path, Key), region);
                    TileWorldFile.WriteAtomic(TileWorldFile.ManifestPath(path), manifest);
                }
                if (loseReply) throw new IOException("The commit reply was lost.");
                return outcome;
            }

            internal override void ThrowFailure()
            {
                if (changeBeforeCommit)
                    throw new TileWorldException(TileWorldRefusal.WorldChangedOnDisk, "Revision changed.")
                    {
                        ExpectedHash = before.Hash,
                        ActualHash = TileWorldHash.OfRegionBytes(File.ReadAllBytes(TileWorldFile.ManifestPath(path))),
                    };
                throw new TileWorldException(TileWorldRefusal.WorldSaveIoFailed, "Save interrupted.");
            }

            public override void Dispose()
            {
                ReleaseCount++;
                if (!RetainedPrevious) before.File?.Dispose();
                if (!RetainedNext) after.File?.Dispose();
            }
        }
    }
}
