using System;
using System.Linq;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_worldstore_change_cause;
using static KhaozEngine.Native.Interop.khaoz_worldstore_change_kind;
using static KhaozEngine.Tests.WorldData.TileNativeWorldReadback;

namespace KhaozEngine.Tests.WorldData;

public sealed class TileNativeWorldCauseTests
{
    private const ushort Body = 1, Order = 3, Source = 6;
    private static readonly RegionCoord Home = default, Other = new(1, 0), Last = new(2, 0);

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnAbandonedPrepareRetriesTheCurrentCatalogAndKnownRegionEdits(bool deleteKnown)
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        var source = Open(files.Directory);
        var doc = source.Document;
        Assert.NotNull(source.EnsureLoaded(Home));
        Assert.NotNull(source.EnsureLoaded(Last));
        var firstCatalogs = TileProductFixture.Catalogs();
        var nextCatalogs = TileProductFixture.Catalogs();
        nextCatalogs.Material(9)!.Name = "changed soil";
        var world = TileNativeWorld.Of(doc);
        try
        {
            var shown = world.Publish(firstCatalogs);
            using var original = shown.Hold();
            doc.SetUnderlay(0, 0, 0, 4);
            if (deleteKnown) Assert.True(doc.DeleteRegion(Other));
            world.FailAfterPrepareForTests();
            Assert.Throws<InvalidOperationException>(() => world.Ask(firstCatalogs));
            Assert.Same(shown, world.Shown);

            doc.SetUnderlay(0, 0, 0, 5);
            var version = world.Ask(deleteKnown ? firstCatalogs : nextCatalogs);
            using var after = version.Hold();
            Assert.Equal(shown.Lineage, version.Lineage);
            Assert.Equal(deleteKnown, shown.Binding == version.Binding);
            Assert.Equal("soil", Catalog(in original).Materials.Single(row => row.Key == 9).Value.Name);
            Assert.Equal(deleteKnown ? "soil" : "changed soil", Catalog(in after).Materials.Single(row => row.Key == 9).Value.Name);
            Assert.Null(Region(in original, Home).Region.Plane(0).Underlay);
            Assert.Equal(5, Region(in after, Home).Region.Plane(0).Underlay![0]);

            var changes = Changes(in original, in after);
            Assert.DoesNotContain(changes, row => row.key.kind == Order);
            var (manifest, flags) = Manifest(in after);
            Assert.Equal(new[] { Home, Last }, manifest.Regions.Where((_, i) => flags[i] == 1).Select(row => new RegionCoord(row.Rx, row.Rz)));
            var (earlier, earlierFlags) = Manifest(in original);
            Assert.Equal(0, earlierFlags[0]);
            string hash = Assert.IsType<string>(earlier.Regions[0].Hash);
            Assert.Contains(earlier.Markers, row => row.Name == "dock");
            if (deleteKnown)
            {
                AssertChange(changes, Source, Other, KHAOZ_WORLDSTORE_REMOVED, KHAOZ_WORLDSTORE_EDIT);
                Assert.DoesNotContain(manifest.Regions, row => row.Rx == Other.Rx && row.Rz == Other.Rz);
                Assert.DoesNotContain(manifest.Markers, row => row.Name == "dock");
            }
            else
            {
                Assert.Equal(hash, Assert.Single(manifest.Regions, row => row.Rx == Other.Rx && row.Rz == Other.Rz).Hash);
                Assert.Contains(manifest.Markers, row => row.Name == "dock");
            }
        }
        finally { world.End(); }
    }

    [NativeTheory]
    [InlineData("unread")]
    [InlineData("hidden")]
    [InlineData("shown")]
    public void SavingAndUnloadingAnEditUsesTheLastShownCutoff(string observation)
    {
        var expectedCause = observation == "shown" ? KHAOZ_WORLDSTORE_RESIDENCY : KHAOZ_WORLDSTORE_EDIT;
        using var files = new TileFormatParityTests.ManifestFile([]);
        var source = Open(files.Directory);
        var doc = source.Document;
        var region = source.EnsureLoaded(Home)!;
        var world = TileNativeWorld.Of(doc);
        try
        {
            var initial = world.Publish();
            using var original = initial.Hold();
            // Move the marker into an invalid position without changing its owning region.
            var marker = doc.SetMarker("gate", 1, 2, 0);
            marker.X = TileRegion.Size;
            var badSave = Assert.Throws<TileWorldException>(() => TileWorldFile.Save(doc, files.Directory));
            Assert.Equal(TileWorldRefusal.RegionMarkerOutsideBounds, badSave.Reason);
            Assert.Equal(Home, badSave.Region);
            var dirtyUnload = Assert.Throws<TileWorldException>(() => source.Unload(Home));
            Assert.Equal(TileWorldRefusal.RegionDirty, dirtyUnload.Reason);
            Assert.Equal(Home, dirtyUnload.Region);
            Assert.Same(region, doc.GetRegion(Home));

            marker.X = 9;
            TileWorldFile.Save(doc, files.Directory);
            Assert.False(region.Dirty);
            Assert.True(doc.DeleteRegion(Other));
            var basis = observation switch
            {
                "shown" => world.Publish(),
                "hidden" => PrepareWithoutShowing(world, initial),
                _ => initial,
            };
            using var before = basis.Hold();
            Assert.True(source.Unload(Home));
            using var after = world.Publish().Hold();

            var changes = Changes(in before, in after);
            AssertChange(changes, Body, Home, KHAOZ_WORLDSTORE_REMOVED, expectedCause);
            AssertChange(changes, Source, Home, KHAOZ_WORLDSTORE_ADDED, expectedCause);
            AssertChange(changes, Order, Home, KHAOZ_WORLDSTORE_CHANGED, expectedCause);
            Assert.DoesNotContain(changes, row => row.key is { kind: Source, x: 2, z: 0 });
            AssertChange(Changes(in original, in after), Source, Other, KHAOZ_WORLDSTORE_REMOVED, KHAOZ_WORLDSTORE_EDIT);
            var (manifest, flags) = Manifest(in after);
            Assert.All(flags, flag => Assert.Equal(0, flag));
            Assert.DoesNotContain(manifest.Regions, entry => entry.Rx == Other.Rx && entry.Rz == Other.Rz);
            var known = Assert.Single(manifest.Regions, entry => entry.Rx == Home.Rx && entry.Rz == Home.Rz);
            Assert.Equal(doc.UnloadedRegionHashes[Home], known.Hash);
            Assert.Equal(9, Assert.Single(manifest.Markers, item => item.Name == "gate").X);
            Assert.Contains(Manifest(in original).Manifest.Regions, entry => entry.Rx == Other.Rx && entry.Rz == Other.Rz);
            Assert.Equal(1, Assert.Single(Region(in original, Home).Region.Markers).X);
        }
        finally { world.End(); }
    }

    [NativeTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void KnownDeletionAndResidentRestoreReportOnlyTheirEdits(bool deleteKnown)
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        var source = Open(files.Directory);
        var doc = source.Document;
        var loaded = source.EnsureLoaded(Home)!;
        var world = TileNativeWorld.Of(doc);
        try
        {
            var shown = world.Publish();
            using var original = shown.Hold();
            var key = deleteKnown ? Other : Home;
            Assert.True(doc.DeleteRegion(key));
            if (deleteKnown)
            {
                using var hidden = world.Ask().Hold();
                doc.SetMarker("gate", 9, 2, 0);
                using var after = world.Publish().Hold();
                var changes = Changes(in original, in after);
                AssertChange(changes, Source, Other, KHAOZ_WORLDSTORE_REMOVED, KHAOZ_WORLDSTORE_EDIT);
                AssertChange(changes, Body, Home, KHAOZ_WORLDSTORE_CHANGED, KHAOZ_WORLDSTORE_EDIT);
                Assert.DoesNotContain(changes, row => row.key.kind == Order);
                Assert.DoesNotContain(changes, row => row.key is { kind: Source, x: 2, z: 0 });
                var manifest = Manifest(in after).Manifest;
                Assert.DoesNotContain(manifest.Regions, row => row.Rx == Other.Rx && row.Rz == Other.Rz);
                Assert.DoesNotContain(manifest.Markers, row => row.Name == "dock");
                Assert.Equal(9, Assert.Single(Region(in after, Home).Region.Markers).X);
                Assert.Contains(Manifest(in original).Manifest.Markers, row => row.Name == "dock");
                Assert.Equal(1, Assert.Single(Region(in hidden, Home).Region.Markers).X);

                string previousHash = doc.UnloadedRegionHashes[Last];
                string replacement = previousHash[..^1] + (previousHash[^1] == '0' ? '1' : '0');
                doc.UnloadedRegionHashes[Last] = replacement;
                using var rehashed = world.Publish().Hold();
                var sourceChanges = Changes(in after, in rehashed).Where(row => row.key is { area: 2, kind: Source }).ToArray();
                Assert.Single(sourceChanges);
                AssertChange(sourceChanges,
                    Source, Last, KHAOZ_WORLDSTORE_CHANGED, KHAOZ_WORLDSTORE_RESIDENCY);
                Assert.Equal(replacement,
                    Assert.Single(Manifest(in rehashed).Manifest.Regions, row => row.Rx == Last.Rx && row.Rz == Last.Rz).Hash);
            }
            else
            {
                using var deleted = world.Publish().Hold();
                Assert.False(loaded.Dirty);
                doc.RestoreRegion(loaded);
                using var restored = world.Publish().Hold();
                var changes = Changes(in deleted, in restored);
                AssertChange(changes, Body, Home, KHAOZ_WORLDSTORE_ADDED, KHAOZ_WORLDSTORE_EDIT);
                AssertChange(changes, Order, Home, KHAOZ_WORLDSTORE_CHANGED, KHAOZ_WORLDSTORE_EDIT);
                Assert.Equal(1, Assert.Single(Region(in restored, Home).Region.Markers).X);
                Assert.Same(loaded, doc.GetRegion(Home));
                Assert.Equal(1, Assert.Single(Region(in original, Home).Region.Markers).X);
            }
        }
        finally { world.End(); }
    }

    [NativeFact]
    public void LoadingAKnownRegionRemovesItsSourceWithResidencyCause()
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        var source = Open(files.Directory);
        var world = TileNativeWorld.Of(source.Document);
        try
        {
            using var known = world.Publish().Hold();
            Assert.NotNull(source.EnsureLoaded(Home));
            using var resident = world.Publish().Hold();
            var changes = Changes(in known, in resident);
            AssertChange(changes, Body, Home, KHAOZ_WORLDSTORE_ADDED, KHAOZ_WORLDSTORE_RESIDENCY);
            AssertChange(changes, Source, Home, KHAOZ_WORLDSTORE_REMOVED, KHAOZ_WORLDSTORE_RESIDENCY);
            AssertChange(changes, Order, Home, KHAOZ_WORLDSTORE_CHANGED, KHAOZ_WORLDSTORE_RESIDENCY);
            Assert.NotNull(Assert.Single(Manifest(in known).Manifest.Regions, row => row.Rx == Home.Rx && row.Rz == Home.Rz).Hash);
            Assert.Null(Assert.Single(Manifest(in resident).Manifest.Regions, row => row.Rx == Home.Rx && row.Rz == Home.Rz).Hash);
        }
        finally { world.End(); }
    }

    private static TileVersion PrepareWithoutShowing(TileNativeWorld world, TileVersion shown)
    {
        var hidden = world.Ask();
        Assert.NotSame(shown, hidden);
        Assert.Same(shown, world.Shown);
        return shown;
    }

    private static khaoz_worldstore_change[] Changes(in TileVersionHold before, in TileVersionHold after) =>
        TileVersionReads.Changes(before.ProductLease(out _), after.ProductLease(out _));

    private static void AssertChange(khaoz_worldstore_change[] changes, ushort kind, RegionCoord key,
        khaoz_worldstore_change_kind action, khaoz_worldstore_change_cause cause)
    {
        var row = Assert.Single(changes, row => row.key.area == 2 && row.key.kind == kind && row.key.x == key.Rx && row.key.z == key.Rz);
        Assert.Equal(((byte)action, (byte)cause), (row.kind, row.cause));
    }

    private static TileWorldSource Open(string path)
    {
        var doc = new TileWorldDocument { Id = "causes", PlaneCount = 1 };
        doc.GetOrCreateRegion(Home);
        doc.SetMarker("gate", 1, 2, 0);
        doc.GetOrCreateRegion(Other);
        doc.SetMarker("dock", TileRegion.Size, 0, 0);
        doc.GetOrCreateRegion(Last);
        TileWorldFile.Save(doc, path);
        return TileWorldSource.Open(path);
    }
}
