using System;
using System.Linq;
using System.Runtime.CompilerServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Tests.WorldData.TileNativeWorldReadback;
using static KhaozEngine.Native.Interop.khaoz_worldstore_change_cause;
using static KhaozEngine.Native.Interop.khaoz_worldstore_change_kind;

namespace KhaozEngine.Tests.WorldData;

[Collection("AllocSensitive")]
public sealed partial class TileNativeWorldTests
{
    private static readonly RegionCoord Home = new(-2, 1), Far = new(13, -17);

    [NativeFact]
    public void EqualCatalogsReuseTheVersionAndRememberTheLastSelection()
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        var world = TileNativeWorld.Of(doc);
        try
        {
            var first = ReadCatalog("same");
            long sampled = TileCatalogWrites.Count;
            var original = world.Ask(first);
            Assert.InRange(original.CatalogSelection.Stamp, sampled + 1, TileCatalogWrites.Count);
            Assert.True(TileCatalogWrites.Count > sampled);
            Assert.NotEqual(0UL, original.Binding);
            var twin = ReadCatalog("same");
            Assert.Same(original, world.Ask(twin));
            Assert.Same(twin, original.CatalogSelection.Catalogs);
            Assert.Same(original, world.Ask());

            twin.Material(1)!.Name = "Edited";
            var changed = world.Ask(twin);
            Assert.NotEqual(original.Binding, changed.Binding);
            Assert.Equal("Edited", Assert.Single(Catalog(changed).Materials).Value.Name);
            doc.DisplayName = "with unspecified catalog";
            var unspecified = world.Ask();
            Assert.Equal(changed.Binding, unspecified.Binding);
            Assert.Equal("Edited", Assert.Single(Catalog(unspecified).Materials).Value.Name);

            var otherOrigin = ReadCatalog("different");
            otherOrigin.Material(1)!.Name = "Edited";
            var selected = world.Ask(otherOrigin);
            Assert.NotEqual(unspecified.Binding, selected.Binding);
            Assert.Equal("different", Assert.Single(Catalog(selected).Materials).SourceName);
        }
        finally { world.End(); }
    }

    [NativeFact]
    public void AnUnchangedQuestionReusesItsVersionWithoutCallingNativeOrAllocating()
    {
        var doc = new TileWorldDocument();
        var world = TileNativeWorld.Of(doc);
        try
        {
            var catalog = ReadCatalog("clock");
            var version = world.Ask(catalog);
            Assert.Same(version, world.Ask(catalog));
            Assert.Same(world, TileNativeWorld.Of(doc));
            Assert.Null(world.Shown);
            var before = world.HandoversForTests;
            TileVersion? latest = null;
            void Read() => latest = world.Ask(catalog);
            long[] allocated = AllocationMeasurement.Measure("unchanged tile question", Read, [Read]);
            Assert.Equal(0L, Assert.Single(allocated));
            Assert.Same(version, latest);
            Assert.Equal(before, world.HandoversForTests);
        }
        finally { world.End(); }
    }

    [NativeTheory]
    [InlineData("handover storage", false)]
    [InlineData("row block", false)]
    [InlineData("native status", false)]
    [InlineData("handover storage", true)]
    [InlineData("row block", true)]
    [InlineData("native status", true)]
    public void MemoryRefusalKeepsTheBaseAndRetriesTheSameEdit(string failure, bool hasBase)
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        var region = doc.GetOrCreateRegion(Home);
        var world = TileNativeWorld.Of(doc);
        try
        {
            var previous = hasBase ? world.Ask() : null;
            using var held = previous is null ? default : previous.Hold();
            region.Objects.Add(new TileObject { Id = 5, ArchetypeId = "tree", X = Home.OriginX, Z = Home.OriginZ });
            ulong at = doc.Now;
            bool dirty = region.Dirty;
            if (failure == "handover storage") TileHandover.FailNextForTests();
            else if (failure == "row block") TileNativeBlock.FailNextCreationForTests();
            else world.FailNextHandoverForTests();
            try { Assert.Throws<OutOfMemoryException>(() => world.Ask()); }
            finally
            {
                TileHandover.FailNextForTests(false);
                TileNativeBlock.FailNextCreationForTests(false);
            }

            Assert.Equal(at, doc.Now);
            Assert.Null(world.Shown);
            Assert.Equal(failure == "native status", region.ObjectRows.IsMarked);
            Assert.Equal(dirty, region.Dirty);
            if (hasBase) Assert.Empty(Region(in held, Home).Region.Objects);
            var next = world.Ask();
            Assert.Equal(at, next.At);
            if (previous is not null) Assert.Equal(previous.Lineage, next.Lineage);
            Assert.Equal(5L, Assert.Single(ReadRegion(next, Home).Objects).Id);
            Assert.Same(next, world.Ask());
        }
        finally { world.End(); }
    }

    [NativeTheory]
    [InlineData("fresh")]
    [InlineData("hidden")]
    [InlineData("shown")]
    public void AnUncertainPrepareReturnsToTheShownBasisAndKeepsEarlierHolds(string basis)
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        doc.UnloadedRegionHashes.Add(Far, "ABC");
        var region = doc.GetOrCreateRegion(Home);
        var marker = doc.SetMarker("first", Home.OriginX, Home.OriginZ, 0);
        var world = TileNativeWorld.Of(doc);
        try
        {
            var earlier = basis switch
            {
                "hidden" => world.Ask(ReadCatalog("old")),
                "shown" => world.Publish(ReadCatalog("old")),
                _ => null,
            };
            using var held = earlier is null ? default : earlier.Hold();
            marker.Name = "refused";
            world.FailAfterPrepareForTests();
            Assert.Throws<InvalidOperationException>(() => world.Ask(ReadCatalog("abandoned")));
            var shown = basis == "shown" ? earlier : null;
            Assert.Same(shown, world.Shown);
            doc.DisplayName = "after refusal";
            marker.Name = "recovered";
            if (earlier is not null) Assert.Equal("first", Assert.Single(Region(in held, region.Coord).Region.Markers).Name);

            var retry = world.Ask();
            if (earlier is not null)
            {
                Assert.Equal(earlier.Lineage, retry.Lineage);
                Assert.True(retry.Generation > earlier.Generation);
            }
            Assert.Equal(shown?.Binding ?? 0, retry.Binding);
            var (manifest, loaded) = Manifest(retry);
            Assert.Equal(new byte[] { 0, 1 }, loaded);
            Assert.Equal("ABC", manifest.Regions[0].Hash);
            Assert.Equal("after refusal", manifest.DisplayName);
            Assert.Equal("recovered", Assert.Single(ReadRegion(retry, Home).Markers).Name);
        }
        finally { world.End(); }
    }

    [NativeFact]
    public void TwoHoldsOutliveEndAndCopiesOfAHoldEndTogether()
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        doc.GetOrCreateRegion(Home);
        doc.SetUnderlay(Home.OriginX, Home.OriginZ, 0, 3);
        var world = TileNativeWorld.Of(doc);
        world.End();
        Assert.Equal((0L, 0), world.HandoversForTests);

        var first = world.Ask();
        using var left = first.Hold();
        using var right = first.Hold();
        var copy = left;
        world.End();
        doc.SetUnderlay(Home.OriginX, Home.OriginZ, 0, 4);
        try
        {
            var next = world.Ask();
            Assert.NotEqual(first.Lineage, next.Lineage);
            Assert.Equal(3, Region(in left, Home).Region.Plane(0).Underlay![0]);
            copy.Dispose();
            RejectDisposedHold(in left);
            left.Dispose();
            Assert.Equal(3, Region(in right, Home).Region.Plane(0).Underlay![0]);
            Assert.Equal(4, ReadRegion(next, Home).Plane(0).Underlay![0]);
        }
        finally { world.End(); }

        static void RejectDisposedHold(in TileVersionHold hold)
        {
            try { _ = hold.Version; Assert.Fail("A disposed hold exposed its version."); }
            catch (ObjectDisposedException) { }
            try { _ = hold.ProductLease(out _); Assert.Fail("A disposed hold exposed its lease."); }
            catch (ObjectDisposedException) { }
        }
    }

    [NativeFact]
    public void ManyQuestionsRetireEarlierBlocksAndEndReleasesTheLastNativeShare()
    {
        var start = TileLayerTests.Settle();
        CheckUsage(start);
        Assert.Equal(start, TileLayerTests.Settle());
        AskAndDropTheWorld();
        Assert.Equal(start, TileLayerTests.Settle());

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void CheckUsage((ulong Buffers, ulong Bytes, ulong Holders) start)
        {
            var doc = new TileWorldDocument { PlaneCount = 1 };
            doc.GetOrCreateRegion(Home);
            var world = TileNativeWorld.Of(doc);
            try
            {
                var versions = new TileVersion[100];
                for (ushort i = 1; i <= 100; i++)
                {
                    doc.SetUnderlay(Home.OriginX, Home.OriginZ, 0, i);
                    versions[i - 1] = world.Ask();
                }
                var current = TileLayerTests.Settle();
                Assert.Equal(start.Buffers + 1, current.Buffers);
                Assert.Equal(start.Holders + 2, current.Holders);
                world.End();
                Assert.Equal(start.Holders + 1, TileLayerTests.Settle().Holders);
                GC.KeepAlive(versions);
                GC.KeepAlive(doc);
            }
            finally { world.End(); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void AskAndDropTheWorld()
        {
            var doc = new TileWorldDocument { PlaneCount = 1 };
            doc.GetOrCreateRegion(Home);
            doc.SetUnderlay(Home.OriginX, Home.OriginZ, 0, 1);
            _ = TileNativeWorld.Of(doc).Ask();
        }
    }

    [NativeFact]
    public void AHiddenDepartureKeepsItsEditHistoryUntilItIsShown()
    {
        const ushort regionKind = 1;
        var doc = new TileWorldDocument { PlaneCount = 1 };
        doc.AttachRegion(new TileRegion(Home, 1));
        var world = TileNativeWorld.Of(doc);
        try
        {
            var first = world.Publish();
            using var before = first.Hold();
            Assert.True(doc.DeleteRegion(Home));
            using var after = world.Ask().Hold();
            var entries = TileVersionReads.Changes(before.ProductLease(out _), after.ProductLease(out _));
            var gone = Assert.Single(entries, entry => entry.key.kind == regionKind && entry.key.x == Home.Rx && entry.key.z == Home.Rz);
            Assert.Equal((byte)KHAOZ_WORLDSTORE_REMOVED, gone.kind);
            Assert.Equal((byte)KHAOZ_WORLDSTORE_EDIT, gone.cause);
            Assert.True(doc.UnloadedRegionHashes.EditedSince(Home, first.At));
            Assert.False(doc.UnloadedRegionHashes.Since(first.At)[Home].Known);
        }
        finally { world.End(); }
    }

    [NativeFact]
    public void PlaneCountRefusalPreservesItsFieldsAndThePreviousVersion()
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        doc.GetOrCreateRegion(Home);
        var world = TileNativeWorld.Of(doc);
        try
        {
            var first = world.Ask();
            using var held = first.Hold();
            doc.PlaneCount = 2;
            var error = Assert.Throws<TileWorldException>(() => world.Ask());
            Assert.Equal(TileWorldRefusal.RegionPlaneCountMismatch, error.Reason);
            Assert.Equal((Home, 1, 2), (error.Region, error.ActualPlaneCount, error.ExpectedPlaneCount));
            Assert.Equal(1, Manifest(in held).Manifest.PlaneCount);
            Assert.Single(Region(in held, Home).Region.Planes);
            Assert.True(doc.DetachRegion(Home));
            doc.GetOrCreateRegion(Home);
            doc.SetUnderlay(Home.OriginX, Home.OriginZ, 1, 7);
            var repaired = world.Ask();
            Assert.Equal(first.Lineage, repaired.Lineage);
            Assert.Equal(2, Manifest(repaired).Manifest.PlaneCount);
            Assert.Equal(7, ReadRegion(repaired, Home).Plane(1).Underlay![0]);
        }
        finally { world.End(); }
    }

    [NativeFact]
    public void AResidentKnownOverlapIsRefusedAndANullKnownHashReachesTheManifest()
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        doc.GetOrCreateRegion(Home);
        var world = TileNativeWorld.Of(doc);
        try
        {
            var first = world.Ask();
            doc.UnloadedRegionHashes.Add(Home, "overlap");
            Assert.Throws<InvalidOperationException>(() => world.Ask());
            Assert.True(doc.UnloadedRegionHashes.Remove(Home));
            doc.UnloadedRegionHashes.Add(Far, null!);
            var version = world.Ask();
            Assert.Equal(first.Lineage, version.Lineage);
            var (manifest, loaded) = Manifest(version);
            Assert.Equal(new byte[] { 0, 1 }, loaded);
            Assert.Null(manifest.Regions[0].Hash);
            var refused = Assert.Throws<TileWorldException>(() => ReadIdentity(version, manifest, loaded));
            Assert.Equal(TileWorldRefusal.ManifestRegionHashMissing, refused.Reason);
            Assert.Equal(Far, refused.Region);
        }
        finally { world.End(); }
    }

    private static string ReadIdentity(TileVersion version, TileWorldManifest manifest, byte[] loaded)
    {
        using var hold = version.Hold();
        return WorldIdentity(in hold, manifest, loaded);
    }

    private static TileWorldCatalogs ReadCatalog(string origin) => TileWorldCatalogs.LoadJson(
        """{ "materials": [ { "id": 1, "name": "Ground", "color": "#123456" } ] }""", origin);
}
