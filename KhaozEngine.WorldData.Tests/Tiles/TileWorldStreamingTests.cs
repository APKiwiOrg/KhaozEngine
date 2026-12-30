using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.WorldData;

[Collection("AllocSensitive")]
public sealed class TileWorldStreamingTests
{
    [NativeFact]
    public void A_relative_save_lease_keeps_its_original_destination_after_the_working_directory_changes()
    {
        using var first = new TileFormatParityTests.ManifestFile([]);
        using var elsewhere = new TileFormatParityTests.ManifestFile([]);
        string target = Path.Combine(first.Directory, "world");
        string bystander = Path.Combine(elsewhere.Directory, "world");
        var document = MakeWorld(target, "original");
        MakeWorld(bystander, "unrelated");
        var otherFiles = TileWorldFiles.Open(bystander);
        document.Id = "edited original";
        string original = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = first.Directory;
            using var lease = TileSaveLock.Acquire("world", create: false);
            Environment.CurrentDirectory = elsewhere.Directory;

            using var pending = TilePendingSave.Prepare(document, lease, TileNativeVersionSave.Instance, force: true, replace: false);
            pending.ThrowIfFailed(pending.Commit());
        }
        finally { Environment.CurrentDirectory = original; }

        Assert.Equal("edited original", TileWorldFile.Load(target).Id);
        Assert.Equal(otherFiles.ManifestText, TileWorldFiles.Open(bystander).ManifestText);
        Assert.Equal("unrelated", TileWorldFile.Load(bystander).Id);
    }

    [NativeFact]
    public void AStreamAndRawViewKeepTheOpenedRevisionAndTheResolvedDirectory()
    {
        using var first = new TileFormatParityTests.ManifestFile([]);
        using var elsewhere = new TileFormatParityTests.ManifestFile([]);
        var doc = MakeWorld(first.Directory, "original");
        string current = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = Path.GetDirectoryName(first.Directory)!;
            string directory = Path.Combine(".", Path.GetFileName(first.Directory));
            var source = TileWorldSource.Open(directory);
            var files = TileWorldFiles.Open(directory);
            var row = Assert.Single(files.Regions);
            string path = TileWorldFile.RegionPath(first.Directory, row.Region);
            byte[] original = File.ReadAllBytes(path);
            Environment.CurrentDirectory = elsewhere.Directory;

            Assert.Null(files.ReadRegionFile(new(99, 99)));
            Assert.Equal(original, files.ReadRegionFile(row.Region));
            doc.GetRegion(row.Region)!.Objects[0].ArchetypeId = "changed";
            doc.GetRegion(row.Region)!.Dirty = true;
            TileWorldFile.Save(doc, first.Directory);

            foreach (Action read in new Action[] { () => source.EnsureLoaded(row.Region), () => files.ReadRegionFile(row.Region) })
            {
                var error = Assert.Throws<TileWorldException>(read);
                Assert.Equal(TileWorldRefusal.RegionHashMismatch, error.Reason);
                Assert.Equal((TileWorldFile.RegionPath(directory, row.Region), row.Region, row.Hash),
                    (error.SourceName, error.Region, error.ExpectedHash));
            }
            Assert.False(source.IsLoaded(row.Region));
            Assert.Equal("changed", Assert.Single(TileWorldFile.Load(first.Directory).AllObjects()).ArchetypeId);
        }
        finally { Environment.CurrentDirectory = current; }
    }

    [NativeFact]
    public void AWriteBeforeStreamingIsVisibleInTheNextNativeVersion()
    {
        using var fixture = new TileFormatParityTests.ManifestFile([]);
        var doc = MakeWorld(fixture.Directory, "edited");
        RegionCoord next = new(1, 0);
        doc.GetOrCreateRegion(next);
        doc.AddObject("second", next.OriginX + 1, next.OriginZ + 1, 0, 0);
        TileWorldFile.Save(doc, fixture.Directory);

        var source = TileWorldSource.Open(fixture.Directory);
        var first = source.EnsureLoaded(default(RegionCoord))!;
        var native = TileNativeWorld.Of(source.Document);
        try
        {
            using var before = native.Ask().Hold();
            first.Objects[0].ArchetypeId = "changed";
            source.Document.PlaneCount = 2;
            var failure = Assert.Throws<TileWorldException>(() => source.EnsureLoaded(next));
            Assert.Equal(TileWorldRefusal.RegionPlaneCountMismatch, failure.Reason);
            Assert.Equal(TileWorldFile.RegionPath(fixture.Directory, next), failure.SourceName);
            Assert.Equal(next, failure.Region);
            Assert.Equal(1, failure.ActualPlaneCount);
            Assert.Equal(2, failure.ExpectedPlaneCount);
            Assert.False(source.IsLoaded(next));
            Assert.Same(first, Assert.Single(source.Document.Regions).Value);

            source.Document.PlaneCount = 1;
            native.FailNextHandoverForTests();
            var streamed = source.EnsureLoaded(next)!;
            Assert.Equal(0UL, streamed.EditedAt);
            Assert.Equal("second", Assert.Single(streamed.Objects).ArchetypeId);

            Assert.Throws<OutOfMemoryException>(() => native.Ask());
            using var after = native.Ask().Hold();
            Assert.Equal("edited", Assert.Single(before.CopyRegion(first.Coord).Objects).ArchetypeId);
            Assert.Equal("changed", Assert.Single(after.CopyRegion(first.Coord).Objects).ArchetypeId);
            Assert.Equal("second", Assert.Single(after.CopyRegion(next).Objects).ArchetypeId);
        }
        finally { native.End(); }
    }

    [NativeFact]
    public async Task ConcurrentLoadsCanBeHandedToAnotherThread()
    {
        using var first = new TileFormatParityTests.ManifestFile([]);
        using var second = new TileFormatParityTests.ManifestFile([]);
        MakeWorld(first.Directory, "first");
        MakeWorld(second.Directory, "second");
        using var overlap = new Barrier(2);

        Task<TileWorldDocument> Load(string directory) => Task.Factory.StartNew(() =>
        {
            if (!overlap.SignalAndWait(TimeSpan.FromSeconds(30))) throw new TimeoutException();
            return TileWorldFile.Load(directory);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        var worlds = await Task.WhenAll(Load(first.Directory), Load(second.Directory));
        Assert.Equal(new[] { "first", "second" }, new[] { worlds[0].Id, worlds[1].Id });
        foreach (var world in worlds)
        {
            var marker = world.SetMarker("main-thread", 1, 1, 0);
            Assert.Equal(marker.Coord, world.FindMarker("main-thread")!.Coord);
        }
    }

    internal static TileWorldDocument MakeWorld(string directory, string id)
    {
        var doc = new TileWorldDocument { Id = id, PlaneCount = 1 };
        doc.GetOrCreateRegion(default);
        doc.SetUnderlay(1, 1, 0, 7);
        doc.AddObject(id, 1, 1, 0, 0);
        TileWorldFile.Save(doc, directory);
        return doc;
    }
}
