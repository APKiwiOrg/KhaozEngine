using System;
using System.IO;
using KhaozEngine.TileEdit;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using Xunit;
using SaveBackend = KhaozEngine.Tests.TileEdit.TileEditSaveOutcomeTests.SaveBackend;

namespace KhaozEngine.Tests.TileEdit;

public sealed class TileEditSaveDestinationTests
{
    private static readonly RegionCoord Key = new(0, 0);

    [Fact]
    [Trait("Issue", "2300")]
    public void A_save_copy_from_a_command_refuses_before_creating_the_destination()
    {
        using var tmp = new TempDir();
        var session = TileEditSaveOutcomeTests.Open(tmp);
        string copy = tmp.Sub("copy");

        session.Execute(_ => new SnapshotRectCommand("Try save", new(4, 4, 1, 1), [0], doc =>
        {
            var refusal = Assert.Throws<TileWorldException>(() => session.SaveCopy(copy));
            Assert.Equal(TileWorldRefusal.StepRunning, refusal.Reason);
            doc.SetUnderlay(4, 4, 0, 1);
        }));

        Assert.False(Directory.Exists(copy));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Uncertain_first_save_stays_dirty_and_either_candidate_can_be_retried(bool published, bool replaceFolder)
    {
        using var tmp = new TempDir();
        var backend = new SaveBackend(tmp) { Outcome = TileWorldSaveOutcome.Uncertain, PublishUncertain = published };
        string path = tmp.Sub("home");
        var doc = new TileWorldDocument { Id = "first" };
        doc.GetOrCreateRegion(Key);
        doc.SetMarker("m", 5, 5, 0);
        doc.TrackSavedContent();
        var editor = new TileEditingDocument(doc, TileWorldCatalogs.Greybox());
        doc.FindMarker("m")!.X = 6;

        Assert.Equal(TileWorldSaveOutcome.Uncertain, Assert.Throws<TileWorldException>(() => Save(doc, path, backend)).SaveOutcome);
        Assert.Equal(published, TileWorldFile.Exists(path));
        doc.FindMarker("m")!.X = 5;
        Assert.True(editor.IsDirty);
        if (replaceFolder)
        {
            Directory.Move(path, tmp.Sub("previous"));
            TileEditTestWorld.NewSession(path, new TileEditSession());
        }

        backend.Outcome = TileWorldSaveOutcome.Saved;
        Save(doc, path, backend);

        Assert.False(editor.IsDirty);
        Assert.Equal(5, TileWorldFile.Load(path).FindMarker("m")!.X);
    }

    [Fact]
    public void A_moved_home_becomes_the_source_path_only_after_commit()
    {
        using var tmp = new TempDir();
        string original = tmp.Sub("world");
        string moved = tmp.Sub("moved");
        TileEditTestWorld.NewSession(original);
        var backend = new TileEditNativeRetryTests.ReportedOutcomeBackend(publishUncertain: false);
        var session = new TileEditSession(null, backend);
        session.Open(original);
        var doc = session.Editing!.Document;
        Directory.Move(original, moved);
        doc.SetMarker("m", 6, 5, 0);

        backend.NextOutcome = TileWorldSaveOutcome.Refused;
        Assert.Throws<TileWorldException>(() => Save(doc, moved, backend));
        Assert.Equal(original, doc.Source!.Directory);
        backend.NextOutcome = TileWorldSaveOutcome.Uncertain;
        Assert.Throws<TileWorldException>(() => Save(doc, moved, backend));
        Assert.Equal(original, doc.Source.Directory);

        Save(doc, moved, TileNativeVersionSave.Instance);

        Assert.Equal(moved, doc.Source.Directory);
        Assert.False(Directory.Exists(original));
        Assert.True(doc.Source.Unload(Key));
        Assert.Equal(6, Assert.Single(doc.Source.EnsureLoaded(Key)!.Markers).X);
        Assert.Equal(moved, session.DocumentPath);
        Assert.Equal(moved, session.Summary().Path);
        Assert.Equal(TileEditTestWorld.CatalogJson, File.ReadAllText(Assert.Single(session.CatalogPaths)));
        session.Execute(_ => new SetMarkerCommand("after move", 7, 5, 0));
        session.Save();
        Assert.Equal(7, TileWorldFile.Load(moved).FindMarker("after move")!.X);
        Assert.False(Directory.Exists(original));
    }

    [Fact]
    public void A_repeat_copy_writes_a_region_that_was_saved_at_home_then_reloaded()
    {
        using var tmp = new TempDir();
        var session = TileEditSaveOutcomeTests.Open(tmp);
        string path = tmp.Sub("world");
        string copy = tmp.Sub("copy");
        var doc = session.Editing!.Document;
        doc.SetMarker("m", 5, 5, 0);
        session.SaveCopy(copy);
        doc.FindMarker("m")!.X = 6;
        session.Save();
        Assert.True(doc.Source!.Unload(Key));
        doc.Source.EnsureLoaded(Key);

        session.SaveCopy(copy);

        Assert.Equal(6, TileWorldFile.Load(copy).FindMarker("m")!.X);
        Assert.Equal(path, doc.Source.Directory);
        Assert.False(session.Summary().Dirty);
    }

    [Fact]
    public void A_spent_plan_cannot_publish_a_second_time()
    {
        using var tmp = new TempDir();
        var backend = TileNativeVersionSave.Instance;
        var session = TileEditSaveOutcomeTests.Open(tmp, backend);
        var doc = session.Editing!.Document;
        string path = tmp.Sub("world");
        using var lease = TileSaveLock.Acquire(path, create: false);
        using var pending = TilePendingSave.Prepare(doc, lease, backend, force: false, replace: false);
        Assert.Equal(TileWorldSaveOutcome.Saved, pending.Commit());
        var acknowledged = doc.SaveState;
        string manifest = TileWorldFile.ManifestPath(path);
        File.AppendAllText(manifest, "\n");
        byte[] after = File.ReadAllBytes(manifest);

        Assert.Throws<InvalidOperationException>(() => pending.Commit());

        Assert.Same(acknowledged, doc.SaveState);
        Assert.Equal(after, File.ReadAllBytes(manifest));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Uncertain_home_allows_only_regions_common_to_both_candidates_to_unload(bool changeRegion, bool changeDisk)
    {
        using var tmp = new TempDir();
        var backend = new SaveBackend(tmp);
        var session = TileEditSaveOutcomeTests.Open(tmp, backend);
        var doc = session.Editing!.Document;
        doc.SetMarker("m", 5, 5, 0);
        session.Save();
        backend.Outcome = TileWorldSaveOutcome.Uncertain;
        doc.DisplayName = "Next";
        if (changeRegion) doc.FindMarker("m")!.X = 6;
        if (changeDisk)
        {
            string path = tmp.Sub("world");
            var disk = TileWorldFile.Load(path);
            disk.SetMarker("m", 7, 5, 0);
            TileWorldFile.Save(disk, path);
        }
        Assert.Equal(TileWorldSaveOutcome.Uncertain,
            Assert.Throws<TileWorldException>(() => session.Save(replace: changeDisk)).SaveOutcome);

        if (changeRegion || changeDisk)
        {
            Assert.Equal(TileWorldRefusal.RegionDirty, Assert.Throws<TileWorldException>(() => doc.Source!.Unload(Key)).Reason);
            Assert.Equal(changeRegion ? 6 : 5, doc.FindMarker("m")!.X);
        }
        else
        {
            Assert.True(doc.Source!.Unload(Key));
            Assert.Equal(5, Assert.Single(doc.Source.EnsureLoaded(Key)!.Markers).X);
        }
        Assert.True(session.Summary().Dirty);
    }

    [Theory]
    [InlineData(TileWorldRefusal.WorldSaveCopyIsHome)]
    [InlineData(TileWorldRefusal.WorldChangedOnDisk)]
    [InlineData(TileWorldRefusal.WorldSaveRequiresLoadedRegions)]
    public void Destination_refusals_preserve_the_disk_and_the_document(TileWorldRefusal reason)
    {
        using var tmp = new TempDir();
        var backend = TileNativeVersionSave.Instance;
        string home = tmp.Sub("world");
        TileEditTestWorld.NewSession(home);
        bool partial = reason == TileWorldRefusal.WorldSaveRequiresLoadedRegions;
        var source = TileWorldSource.Open(home);
        var doc = source.Document;
        if (!partial) source.EnsureLoaded(Key);
        doc.DisplayName = "In memory";
        string target = home;
        bool copy = reason == TileWorldRefusal.WorldSaveCopyIsHome;
        if (copy)
        {
            target = tmp.Sub("alias");
            Directory.CreateSymbolicLink(target, home);
        }
        if (reason == TileWorldRefusal.WorldChangedOnDisk)
        {
            Directory.Move(home, tmp.Sub("original"));
            TileEditTestWorld.NewSession(home);
        }
        byte[] manifest = File.ReadAllBytes(TileWorldFile.ManifestPath(target));
        byte[] region = File.ReadAllBytes(TileWorldFile.RegionPath(target, Key));
        var state = doc.SaveState;

        var error = Assert.Throws<TileWorldException>(() =>
            Save(doc, target, backend, replace: partial, copy: copy, force: reason == TileWorldRefusal.WorldChangedOnDisk));

        Assert.Equal(reason, error.Reason);
        Assert.Equal(TileWorldSaveOutcome.Refused, error.SaveOutcome);
        Assert.Equal(manifest, File.ReadAllBytes(TileWorldFile.ManifestPath(target)));
        Assert.Equal(region, File.ReadAllBytes(TileWorldFile.RegionPath(target, Key)));
        Assert.Same(state, doc.SaveState);
        Assert.Equal(home, source.Directory);
        Assert.Equal("In memory", doc.DisplayName);
        Assert.Equal(!partial, source.IsLoaded(Key));
    }

    internal static void Save(TileWorldDocument doc, string path, ITileSaveBackend backend,
        bool replace = false, bool copy = false, bool force = false)
    {
        using var lease = TileSaveLock.Acquire(path, create: true);
        using var pending = TilePendingSave.Prepare(doc, lease, backend, force, replace, copyOnly: copy);
        pending.ThrowIfFailed(pending.Commit());
    }
}
