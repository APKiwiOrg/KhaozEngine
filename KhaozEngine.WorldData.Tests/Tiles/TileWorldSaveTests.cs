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

    [TileSaveLinkTheory]
    [InlineData("world.json")]
    [InlineData("regions")]
    [InlineData("regions/r_0_0.json")]
    public void Links_are_refused_before_replacing_any_world_files(string relative)
    {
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
    [InlineData(false)]
    [InlineData(true)]
    public void Save_conflict_preserves_the_other_revision_and_its_staged_region(bool staged)
    {
        using var fixture = new TileFormatParityTests.ManifestFile([]);
        string directory = fixture.Directory;
        var original = new TileWorldDocument { Id = "shared", PlaneCount = 1 };
        original.GetOrCreateRegion(First);
        original.GetOrCreateRegion(Second);
        original.SetMarker("first version", 0, 0, 0);
        TileWorldFile.Save(original, directory);
        byte[] oldManifest = File.ReadAllBytes(fixture.Path);

        var earlier = TileWorldSource.Open(directory);
        var edited = Assert.IsType<TileRegion>(earlier.EnsureLoaded(Second));
        earlier.Document.SetMarker("pending edit", Second.OriginX, 0, 0);
        var other = TileWorldFile.Load(directory);
        other.SetMarker("other writer", 1, 1, 0);
        string firstFile = TileWorldFile.RegionPath(directory, First);
        byte[] firstBytes = File.ReadAllBytes(firstFile);
        TileWorldFile.Save(other, directory);
        byte[] changed = File.ReadAllBytes(firstFile);
        string stagingFile = $"{firstFile}.{TileWorldHash.OfRegionBytes(changed)}.new";
        if (staged)
        {
            File.Move(firstFile, stagingFile);
            File.WriteAllBytes(firstFile, firstBytes);
        }
        byte[] manifest = File.ReadAllBytes(fixture.Path);
        string secondFile = TileWorldFile.RegionPath(directory, Second);
        byte[] secondBytes = File.ReadAllBytes(secondFile);

        var failure = Assert.Throws<TileWorldException>(() => TileWorldFile.Save(earlier.Document, directory));

        Assert.Equal(TileWorldRefusal.WorldChangedOnDisk, failure.Reason);
        Assert.Equal(TileWorldSaveOutcome.Refused, failure.SaveOutcome);
        Assert.Equal(TileWorldHash.OfRegionBytes(oldManifest), failure.ExpectedHash);
        Assert.Equal(TileWorldHash.OfRegionBytes(manifest), failure.ActualHash);
        Assert.Equal([First], failure.DiskChange!.ChangedRegions);
        Assert.True(edited.Dirty);
        Assert.Equal(manifest, File.ReadAllBytes(fixture.Path));
        Assert.Equal(secondBytes, File.ReadAllBytes(secondFile));
        Assert.Equal(staged ? firstBytes : changed, File.ReadAllBytes(firstFile));
        if (staged) Assert.Equal(changed, File.ReadAllBytes(stagingFile));
        var reloaded = TileWorldFile.Load(directory);
        Assert.Equal(staged, reloaded.Source!.UsedStagedRegion);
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
        Assert.Equal(bytes, File.ReadAllBytes(file));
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
