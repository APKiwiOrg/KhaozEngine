using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

public sealed class TileWorldSaveTests
{
    private static readonly RegionCoord First = new(0, 0);
    private static readonly RegionCoord Second = new(1, 0);
    private static readonly RegionCoord StaleFirst = new(2, 0);
    private static readonly RegionCoord StaleSecond = new(3, 0);
    private static readonly RegionCoord Unloaded = new(4, 0);

    [NativeFact]
    public void A_stop_at_any_save_step_preserves_the_document_and_leaves_the_expected_files()
    {
        (TileSaveFault Fault, bool NewManifest, bool FirstWritten, bool SecondWritten)[] steps =
        [
            (new(TileSaveStep.Lock), false, false, false),
            (new(TileSaveStep.Recover), false, false, false),
            (new(TileSaveStep.Links), false, false, false),
            (new(TileSaveStep.Limits), false, false, false),
            (new(TileSaveStep.Region, First), false, false, false),
            (new(TileSaveStep.Region, Second), false, true, false),
            (new(TileSaveStep.Delete, StaleFirst), false, true, true),
            (new(TileSaveStep.Delete, StaleSecond), false, true, true),
            (new(TileSaveStep.Manifest), false, true, true),
            (new(TileSaveStep.Release), true, true, true),
        ];
        foreach (var (fault, newManifest, firstWritten, secondWritten) in steps)
        {
            using var fixture = new TileFormatParityTests.ManifestFile([]);
            var original = new TileWorldDocument { Id = "old", PlaneCount = 1 };
            foreach (var key in new[] { First, Second, StaleFirst, StaleSecond, Unloaded })
            {
                original.GetOrCreateRegion(key);
                original.SetMarker($"marker {key.Rx}", key.OriginX, key.OriginZ, 0);
            }
            TileWorldFile.Save(original, fixture.Directory);
            var before = TileWorldFiles.Open(fixture.Directory);
            var source = TileWorldSource.Open(fixture.Directory);
            var first = source.EnsureLoaded(First)!;
            var second = source.EnsureLoaded(Second)!;
            var doc = source.Document;
            Assert.True(doc.DeleteRegion(StaleFirst));
            Assert.True(doc.DeleteRegion(StaleSecond));
            doc.Id = "edited";
            var item = doc.AddObject("changed", First.OriginX, 0, 0, 0);
            doc.SetMarker("new marker", Second.OriginX, 1, 0);
            var zeroLayer = new TileLayer<ushort>(TileRegion.TileCount);
            first.Planes[0].Underlay = zeroLayer;
            var known = source.KnownRegions.ToArray();
            var unloadedHashes = doc.UnloadedRegionHashes.ToArray();
            var markerNames = source.Markers.ToArray();

            Assert.Throws<IOException>(() => TileWorldFile.SaveWithLock(doc, fixture.Directory, force: false, fault));

            Assert.Same(item, Assert.Single(first.Objects));
            Assert.Same(zeroLayer, first.Planes[0].Underlay);
            Assert.True(first.Dirty && second.Dirty);
            Assert.Equal(known, source.KnownRegions);
            Assert.Equal(unloadedHashes, doc.UnloadedRegionHashes.ToArray());
            Assert.Equal(markerNames, source.Markers);
            Assert.Equal(firstWritten, Changed(First));
            Assert.Equal(secondWritten, Changed(Second));
            if (fault.Region is { } stale && fault.Step == TileSaveStep.Delete)
                Assert.True(File.Exists(TileWorldFile.RegionPath(fixture.Directory, stale)));
            if (newManifest || !firstWritten)
                Assert.Equal(newManifest ? "edited" : "old", TileWorldFile.Load(fixture.Directory).Id);
            else
                Assert.Equal(TileWorldRefusal.RegionHashMismatch,
                    Assert.Throws<TileWorldException>(() => TileWorldFile.Load(fixture.Directory)).Reason);
            using var released = TileSaveLock.Acquire(fixture.Directory, create: false);
            Assert.True(released.Exclusive);

            bool Changed(RegionCoord key) => !string.Equals(before.Regions.Single(row => row.Region == key).Hash,
                TileWorldHash.OfRegionBytes(File.ReadAllBytes(TileWorldFile.RegionPath(fixture.Directory, key))),
                StringComparison.Ordinal);
        }
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Finish_recovers_the_hash_in_the_manifest_before_removing_leftovers(bool damaged)
    {
        using var fixture = new TileFormatParityTests.ManifestFile([]);
        var doc = new TileWorldDocument { Id = "staged", PlaneCount = 1 };
        doc.GetOrCreateRegion(First);
        doc.SetMarker("retained", 0, 0, 0);
        TileWorldFile.Save(doc, fixture.Directory);
        string normal = TileWorldFile.RegionPath(fixture.Directory, First);
        string expected = Assert.IsType<string>(Assert.Single(TileWorldFiles.Open(fixture.Directory).Regions).Hash);
        string staged = $"{normal}.{expected}.new";
        File.Move(normal, staged);
        string orphan = $"{normal}.{new string('0', 64)}.new";
        File.WriteAllText(orphan, "obsolete");
        File.WriteAllText(normal, "old");
        var loaded = TileWorldFile.Load(fixture.Directory);
        Assert.True(loaded.Source!.UsedStagedRegion);
        if (damaged)
        {
            File.WriteAllText(staged, "damaged");
            var refusal = Assert.Throws<TileWorldException>(() => TileWorldFiles.FinishSave(fixture.Directory));
            Assert.Equal(TileWorldRefusal.WorldSaveRegionUnavailable, refusal.Reason);
            Assert.Equal(First, refusal.Region);
            Assert.Equal(normal, refusal.SourceName);
            Assert.Equal("old", File.ReadAllText(normal));
            Assert.Equal("damaged", File.ReadAllText(staged));
            TileWorldFile.Save(loaded, fixture.Directory, force: true);
        }
        else
        {
            var finished = TileWorldFiles.FinishSave(fixture.Directory);
            Assert.Equal(1, finished.PromotedRegions);
            Assert.Equal(1, finished.RemovedFiles);
            Assert.False(File.Exists(staged));
        }
        Assert.False(File.Exists(orphan));
        var reloaded = TileWorldFile.Load(fixture.Directory);
        Assert.False(reloaded.Source!.UsedStagedRegion);
        Assert.Equal("retained", Assert.Single(reloaded.GetRegion(First)!.Markers).Name);
    }

    [NativeFact]
    public async Task The_save_lock_refuses_a_second_process_and_releases_at_the_end()
    {
        using var fixture = new TileFormatParityTests.ManifestFile([]);
        var doc = new TileWorldDocument { Id = "one" };
        TileWorldFile.Save(doc, fixture.Directory);
        using (var lease = TileSaveLock.Acquire(fixture.Directory, create: false))
            await NativeTestProcess.Run(typeof(TileWorldSaveTests).Assembly,
                new Dictionary<string, string?>(), null, "tile-save-busy", fixture.Directory);
        doc.Id = "two";
        TileWorldFile.Save(doc, fixture.Directory);
        Assert.Equal("two", TileWorldFile.Load(fixture.Directory).Id);
    }

    internal static void CheckBusy(string directory)
    {
        var doc = new TileWorldDocument { Id = "refused" };
        var refusal = Assert.Throws<TileWorldException>(() => TileWorldFile.Save(doc, directory));
        Assert.Equal(TileWorldRefusal.WorldSaveLockBusy, refusal.Reason);
        Assert.Equal("one", TileWorldFile.Load(directory).Id);
    }

    [NativeTheory]
    [InlineData("world.json")]
    [InlineData("regions")]
    [InlineData("regions/r_0_0.json")]
    public void Links_are_refused_before_replacing_any_world_files(string relative)
    {
        if (OperatingSystem.IsWindows() && !Environment.IsPrivilegedProcess) return;
        using var fixture = new TileFormatParityTests.ManifestFile([]);
        var doc = new TileWorldDocument { Id = "original", PlaneCount = 1 };
        doc.GetOrCreateRegion(First);
        doc.SetMarker("kept", 0, 0, 0);
        TileWorldFile.Save(doc, fixture.Directory);
        string link = Path.Combine(fixture.Directory, relative);
        string target = link + ".original";
        byte[] original = File.ReadAllBytes(TileWorldFile.RegionPath(fixture.Directory, First));
        if (relative == "regions")
        {
            Directory.Move(link, target);
            Directory.CreateSymbolicLink(link, target);
        }
        else
        {
            File.Move(link, target);
            File.CreateSymbolicLink(link, target);
        }
        doc.Id = "replacement";
        doc.SetMarker("changed", 1, 1, 0);
        var refusal = Assert.Throws<TileWorldException>(() => TileWorldFile.Save(doc, fixture.Directory, force: true));
        Assert.Equal(TileWorldRefusal.WorldFilePathUnsafe, refusal.Reason);
        Assert.Equal("original", TileWorldFile.Load(fixture.Directory).Id);
        Assert.Equal(original, File.ReadAllBytes(TileWorldFile.RegionPath(fixture.Directory, First)));
        Assert.NotNull(relative == "regions" ? new DirectoryInfo(link).LinkTarget : new FileInfo(link).LinkTarget);
    }

    [NativeTheory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, false, true, true)]
    public void Save_rechecks_a_carried_region_when_another_source_published_a_different_hash(
        bool staged, bool retainedOldBytes, bool unreadableManifest, bool afterRefusal)
    {
        using var fixture = new TileFormatParityTests.ManifestFile([]);
        string directory = fixture.Directory;
        var original = new TileWorldDocument { Id = "shared", PlaneCount = 1 };
        original.GetOrCreateRegion(First);
        original.GetOrCreateRegion(Second);
        original.SetMarker("first version", 0, 0, 0);
        TileWorldFile.Save(original, directory);

        var earlier = TileWorldSource.Open(directory);
        var edited = Assert.IsType<TileRegion>(earlier.EnsureLoaded(Second));
        earlier.Document.SetMarker("pending edit", Second.OriginX, 0, 0);
        var other = TileWorldFile.Load(directory);
        other.SetMarker("other writer", 1, 1, 0);
        string firstFile = TileWorldFile.RegionPath(directory, First);
        byte[] firstBytes = File.ReadAllBytes(firstFile);
        string oldHash = TileWorldHash.OfRegionBytes(firstBytes);
        TileWorldFile.Save(other, directory);
        string newHash = TileWorldHash.OfRegionBytes(File.ReadAllBytes(firstFile));
        string stagingFile = $"{firstFile}.{newHash}.new";
        if (staged) File.Move(firstFile, stagingFile);
        if (staged || retainedOldBytes) File.WriteAllBytes(firstFile, firstBytes);
        if (!retainedOldBytes)
            Assert.Equal(staged, TileWorldFile.Load(directory).Source!.UsedStagedRegion);
        byte[] manifest = File.ReadAllBytes(fixture.Path);
        byte[] secondBytes = File.ReadAllBytes(TileWorldFile.RegionPath(directory, Second));

        if (retainedOldBytes)
        {
            TileWorldFile.Save(earlier.Document, directory);
            Assert.False(edited.Dirty);
            var saved = TileWorldFile.Load(directory);
            Assert.Single(saved.GetRegion(First)!.Markers);
            Assert.Equal("pending edit", Assert.Single(saved.GetRegion(Second)!.Markers).Name);
            return;
        }

        if (afterRefusal)
        {
            var firstFailure = Assert.Throws<TileWorldException>(() => TileWorldFile.Save(earlier.Document, directory));
            Assert.Equal(TileWorldRefusal.RegionHashMismatch, firstFailure.Reason);
            Assert.False(File.Exists(stagingFile));
        }
        var readFault = unreadableManifest ? new TileSaveFault(TileSaveStep.PreviousManifest) : default;
        var failure = Assert.Throws<TileWorldException>(() =>
            TileWorldFile.SaveWithLock(earlier.Document, directory, force: false, readFault));

        Assert.Equal(TileWorldRefusal.RegionHashMismatch, failure.Reason);
        Assert.Equal(First, failure.Region);
        Assert.Equal(oldHash, failure.ExpectedHash);
        Assert.Equal(newHash, failure.ActualHash);
        Assert.True(edited.Dirty);
        Assert.Equal(manifest, File.ReadAllBytes(fixture.Path));
        Assert.Equal(secondBytes, File.ReadAllBytes(TileWorldFile.RegionPath(directory, Second)));
        Assert.Equal(newHash, TileWorldHash.OfRegionBytes(File.ReadAllBytes(firstFile)));
        Assert.False(File.Exists(stagingFile));
        var reloaded = TileWorldFile.Load(directory);
        Assert.Contains(reloaded.GetRegion(First)!.Markers, marker => marker.Name == "other writer");
        Assert.Empty(reloaded.GetRegion(Second)!.Markers);
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Finish_preserves_an_unlisted_normal_region_left_by_an_interrupted_add_or_delete(bool deleted)
    {
        using var fixture = new TileFormatParityTests.ManifestFile([]);
        var document = new TileWorldDocument { Id = "world", PlaneCount = 1 };
        document.GetOrCreateRegion(First);
        var unlisted = deleted ? document.GetOrCreateRegion(Second) : new TileRegion(Second, 1);
        unlisted.Markers.Add(new TileMarker { Name = "authored", X = Second.OriginX });
        string file = TileWorldFile.RegionPath(fixture.Directory, Second);
        byte[] bytes = TileRegionFile.PreviewCanonical(unlisted);
        TileWorldFile.Save(document, fixture.Directory);
        if (deleted)
        {
            Assert.True(document.DeleteRegion(Second));
            TileWorldFile.Save(document, fixture.Directory);
        }
        File.WriteAllBytes(file, bytes);

        TileWorldFinishSaveResult finished = TileWorldFiles.FinishSave(fixture.Directory);

        Assert.Equal(0, finished.RemovedFiles);
        Assert.Equal(bytes, File.ReadAllBytes(file));
        Assert.Null(TileWorldFile.Load(fixture.Directory).GetRegion(Second));
        TileWorldFile.Save(document, fixture.Directory);
        Assert.False(File.Exists(file));
    }

    [NativeFact]
    public void Plane_limit_is_checked_before_rewriting_a_world()
    {
        using var fixture = new TileFormatParityTests.ManifestFile([]);
        var doc = new TileWorldDocument { Id = "valid", PlaneCount = TileWriteBudget.Planes };
        TileWorldFile.Save(doc, fixture.Directory);
        ++doc.PlaneCount;
        var refused = Assert.Throws<TileWorldException>(() => TileWorldFile.Save(doc, fixture.Directory));
        Assert.Equal(TileWorldRefusal.WorldFileLimitExceeded, refused.Reason);
        Assert.Equal("planeCount", refused.Field);
        Assert.Equal(TileWriteBudget.Planes, TileWorldFile.Load(fixture.Directory).PlaneCount);
    }

    [WritableWorldFact]
    [Trait("Category", "Native")]
    public void Opening_a_read_only_world_works_after_the_save_lock_is_refused()
    {
        using var fixture = new TileFormatParityTests.ManifestFile([]);
        var doc = new TileWorldDocument { Id = "original" };
        TileWorldFile.Save(doc, fixture.Directory);
        doc.Id = "replacement";
        TileWorldReadOnlyTests.WithReadOnlyPermissions(fixture.Directory, () =>
        {
            Assert.Throws<UnauthorizedAccessException>(() => File.WriteAllText(Path.Combine(fixture.Directory, "probe"), ""));
            var refusal = Assert.Throws<TileWorldException>(() => TileWorldFile.Save(doc, fixture.Directory));
            Assert.Equal(TileWorldRefusal.WorldSaveLockUnavailable, refusal.Reason);
            Assert.Equal("original", TileWorldFile.Load(fixture.Directory).Id);
        });
    }

    [Xunit.Sdk.XunitTestCaseDiscoverer("KhaozEngine.Tests.Native.NativeFactDiscoverer", "KhaozEngine.TestSupport.Native")]
    sealed class WritableWorldFactAttribute : FactAttribute
    {
        public WritableWorldFactAttribute() =>
            Skip = !OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess
                ? "A privileged POSIX process can write through the test's read-only permissions."
                : new NativeFactAttribute().Skip;
    }

    [NativeFact]
    public void Escape_expansion_cannot_push_a_written_region_over_the_byte_limit()
    {
        using var fixture = new TileFormatParityTests.ManifestFile([]);
        var doc = new TileWorldDocument { Id = "original", PlaneCount = 1 };
        doc.GetOrCreateRegion(First);
        TileWorldFile.Save(doc, fixture.Directory);
        string escaped = new('\u0001', TileWriteBudget.RegionBytes / 6 + 1);
        doc.AddObject("edited", 0, 0, 0, 0, tags: [escaped]);

        var refusal = Assert.Throws<TileWorldException>(() => TileWorldFile.Save(doc, fixture.Directory));

        Assert.Equal(TileWorldRefusal.WorldFileLimitExceeded, refusal.Reason);
        Assert.Equal("bytes", refusal.Field);
        Assert.Equal(First, refusal.Region);
        Assert.Empty(TileWorldFile.Load(fixture.Directory).GetRegion(First)!.Objects);
    }

    [NativeFact]
    public void Manifest_tokens_are_checked_before_rewriting_a_dirty_region()
    {
        using var fixture = new TileFormatParityTests.ManifestFile([]);
        var doc = new TileWorldDocument { Id = "original", PlaneCount = 1 };
        doc.GetOrCreateRegion(First);
        TileWorldFile.Save(doc, fixture.Directory);
        doc.SetMarker("unsaved", 0, 0, 0);
        doc.CatalogPaths.AddRange(Enumerable.Repeat("", TileWriteBudget.JsonTokens + 1));

        var refusal = Assert.Throws<TileWorldException>(() => TileWorldFile.Save(doc, fixture.Directory));

        Assert.Equal(TileWorldRefusal.WorldFileLimitExceeded, refusal.Reason);
        Assert.Equal("jsonTokens", refusal.Field);
        Assert.Empty(TileWorldFile.Load(fixture.Directory).GetRegion(First)!.Markers);
    }
}
