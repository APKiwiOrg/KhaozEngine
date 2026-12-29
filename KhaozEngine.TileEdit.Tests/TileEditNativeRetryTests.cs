using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using KhaozEngine.TileEdit;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileEdit;

public sealed class TileEditNativeRetryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Normal_retry_of_an_uncertain_replace_saves_the_editors_region(bool published)
    {
        using var tmp = new TempDir();
        string path = tmp.Sub("world");
        var legacy = TileEditTestWorld.NewSession(path);
        legacy.Editing!.Document.SetCornerHeightCm(1, 1, 0, 5);
        legacy.Save();
        var backend = new ReportedOutcomeBackend(published);
        var session = new TileEditSession(null, backend);
        session.Open(path);
        session.Editing!.Document.DisplayName = "Our revision";
        var other = new TileEditSession(null, TileNativeVersionSave.Instance);
        other.Open(path);
        other.Editing!.Document.SetCornerHeightCm(1, 1, 0, 7);
        other.Save();

        backend.NextOutcome = TileWorldSaveOutcome.Uncertain;
        Assert.Equal(TileWorldSaveOutcome.Uncertain,
            Assert.Throws<TileWorldException>(() => session.Save(replace: true)).SaveOutcome);
        Assert.Equal(published ? 5 : 7, TileWorldFile.Load(path).CornerHeightCm(1, 1, 0));

        var saved = session.Save();
        var reopened = TileWorldFile.Load(path);
        Assert.Equal(5, reopened.CornerHeightCm(1, 1, 0));
        Assert.Equal("Our revision", reopened.DisplayName);
        Assert.Equal(TileWorldHash.OfWorld(reopened), saved.WorldHash);
        Assert.False(session.Summary().Dirty);
    }

    [Fact]
    public void Ordinary_uncertain_retry_keeps_a_hand_formatted_region_named_by_both_candidates()
    {
        using var tmp = new TempDir();
        string path = tmp.Sub("world");
        var legacy = TileEditTestWorld.NewSession(path);
        var other = new RegionCoord(1, 0);
        var document = legacy.Editing!.Document;
        document.GetOrCreateRegion(other);
        legacy.Save();
        string regionPath = TileWorldFile.RegionPath(path, other);
        File.AppendAllText(regionPath, "\n");
        byte[] raw = File.ReadAllBytes(regionPath);
        string hash = TileWorldHash.OfRegionBytes(raw);
        string manifestPath = TileWorldFile.ManifestPath(path);
        var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!;
        var row = manifest["regions"]!.AsArray().Single(node => node!["rx"]!.GetValue<int>() == other.Rx)!;
        row["hash"] = hash;
        File.WriteAllText(manifestPath, manifest.ToJsonString());
        File.SetLastWriteTimeUtc(regionPath, new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc));
        var before = File.GetLastWriteTimeUtc(regionPath);

        var backend = new ReportedOutcomeBackend(publishUncertain: false) { NextOutcome = TileWorldSaveOutcome.Uncertain };
        var session = new TileEditSession(null, backend);
        session.Open(path);
        session.Editing!.Document.SetCornerHeightCm(1, 1, 0, 5);
        Assert.Equal(TileWorldSaveOutcome.Uncertain,
            Assert.Throws<TileWorldException>(() => session.Save()).SaveOutcome);
        session.Save();

        var world = TileWorldFiles.Open(path);
        Assert.Equal(hash, world.Regions.Single(item => item.Region == other).Hash);
        Assert.Equal(raw, world.ReadRegionFile(other));
        Assert.Equal(before, File.GetLastWriteTimeUtc(regionPath));
        Assert.Equal(5, TileWorldFile.Load(path).CornerHeightCm(1, 1, 0));
    }

    [Fact]
    public void Explicit_replace_rebuilds_a_folder_swapped_under_the_same_path()
    {
        using var tmp = new TempDir();
        string path = tmp.Sub("world");
        var session = TileEditTestWorld.NewSession(path, new TileEditSession(null, TileNativeVersionSave.Instance));
        session.Editing!.Document.SetCornerHeightCm(1, 1, 0, 5);
        string replacement = tmp.Sub("replacement");
        var other = TileEditTestWorld.NewSession(replacement);
        other.Editing!.Document.SetCornerHeightCm(1, 1, 0, 7);
        other.Save();
        Directory.Move(path, tmp.Sub("old"));
        Directory.Move(replacement, path);

        Assert.Equal(TileWorldRefusal.WorldChangedOnDisk, Assert.Throws<TileWorldException>(() => session.Save()).Reason);
        Assert.Equal(7, TileWorldFile.Load(path).CornerHeightCm(1, 1, 0));

        var saved = session.Save(replace: true);
        var reopened = TileWorldFile.Load(path);
        Assert.Equal(5, reopened.CornerHeightCm(1, 1, 0));
        Assert.Equal(TileWorldHash.OfWorld(reopened), saved.WorldHash);
        Assert.False(session.Summary().Dirty);
    }

    [Fact]
    public void Session_save_refuses_a_missing_home_without_recreating_it()
    {
        using var tmp = new TempDir();
        string home = tmp.Sub("world");
        var session = TileEditTestWorld.NewSession(home, new TileEditSession(null, TileNativeVersionSave.Instance));
        Directory.Move(home, tmp.Sub("moved"));

        var error = Assert.Throws<TileWorldException>(() => session.Save());

        Assert.Equal(home, error.WorldDirectory);
        Assert.False(Directory.Exists(home));
        Assert.Equal(home, session.DocumentPath);
    }

    internal sealed class ReportedOutcomeBackend(bool publishUncertain) : ITileSaveBackend
    {
        internal TileWorldSaveOutcome? NextOutcome { get; set; }

        public TilePreparedSave Prepare(TileSaveLock lease, TileSaveDestination destination, TileVersionHold version,
            RegionCoord[] changed, bool create)
        {
            var inner = TileNativeVersionSave.Instance.Prepare(lease, destination, version, changed, create);
            if (NextOutcome is not { } outcome) return inner;
            NextOutcome = null;
            return new ReportedOutcomeReceipt(inner, outcome, publishUncertain);
        }
    }

    private sealed class ReportedOutcomeReceipt(TilePreparedSave inner, TileWorldSaveOutcome reported, bool publishUncertain)
        : TilePreparedSave
    {
        internal override TileSavedManifest Previous => inner.Previous;
        internal override TileSavedManifest Next => inner.Next;
        internal override IReadOnlyDictionary<RegionCoord, string> ResidentHashes => inner.ResidentHashes;

        internal override TileWorldSaveOutcome Commit()
        {
            if (reported == TileWorldSaveOutcome.Uncertain && publishUncertain)
            {
                var outcome = inner.Commit();
                if (outcome != TileWorldSaveOutcome.Saved) return outcome;
            }
            return reported;
        }

        internal override void ThrowFailure() => inner.ThrowFailure();

        public override void Dispose()
        {
            if (RetainedNext) inner.RetainSnapshots(RetainedPrevious);
            inner.Dispose();
        }
    }
}
