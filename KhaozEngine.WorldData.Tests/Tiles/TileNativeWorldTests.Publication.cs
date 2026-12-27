using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_admission_reason;
using static KhaozEngine.Native.Interop.khaoz_worldstore_change_cause;
using static KhaozEngine.Tests.WorldData.TileNativeWorldReadback;

namespace KhaozEngine.Tests.WorldData;

public sealed partial class TileNativeWorldTests
{
    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void PublishingWithTheShownCatalogRestartsFromTheShownBinding(bool explicitCatalog)
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        doc.GetOrCreateRegion(Home);
        doc.GetOrCreateRegion(Far);
        doc.SetUnderlay(Home.OriginX, Home.OriginZ, 0, 1);
        doc.SetUnderlay(Far.OriginX, Far.OriginZ, 0, 9);
        var catalog = ReadCatalog("shown");
        var world = TileNativeWorld.Of(doc);
        try
        {
            var first = world.Publish(catalog);
            using var initial = first.Hold();
            var hidden = world.Ask(ReadCatalog("another origin"));
            using var discarded = hidden.Hold();
            Assert.Same(first, world.Shown);
            Assert.Equal(first.Generation, NativeGeneration(world));
            Assert.NotEqual(first.Binding, hidden.Binding);

            catalog.Material(1)!.Name = "edited without publishing";
            doc.SetUnderlay(Home.OriginX, Home.OriginZ, 0, 2);
            var current = explicitCatalog ? world.Publish(ReadCatalog("shown")) : world.Publish();
            Assert.Same(current, world.Shown);
            Assert.Equal(doc.Now, current.At);
            Assert.Equal(first.Lineage, current.Lineage);
            Assert.Equal(first.Binding, current.Binding);
            Assert.True(current.Generation > hidden.Generation);
            Assert.Equal(current.Generation, NativeGeneration(world));
            Assert.Equal("Ground", Assert.Single(Catalog(current).Materials).Value.Name);
            Assert.Equal(1, Region(in initial, Home).Region.Plane(0).Underlay![0]);
            Assert.Equal(1, Region(in discarded, Home).Region.Plane(0).Underlay![0]);
            using var latest = current.Hold();
            Assert.Equal(2, Region(in latest, Home).Region.Plane(0).Underlay![0]);
            Assert.Equal(Region(in initial, Far).Revision, Region(in latest, Far).Revision);
            var changes = TileVersionReads.Changes(initial.ProductLease(out _), latest.ProductLease(out _));
            Assert.DoesNotContain(changes, row => row.key is { area: 2, kind: 0 or 2 });
        }
        finally { world.End(); }
    }

    [NativeFact]
    public void ParameterlessFirstPublishLeavesAHiddenCatalogUnselected()
    {
        var doc = new TileWorldDocument();
        var world = TileNativeWorld.Of(doc);
        try
        {
            var hidden = world.Ask(ReadCatalog("hidden"));
            using var held = hidden.Hold();
            Assert.Null(world.Shown);
            Assert.Equal(0UL, NativeGeneration(world));
            var shown = world.Publish();
            Assert.Equal(0UL, shown.Binding);
            Assert.NotEqual(0UL, held.Version.Binding);
            Assert.Equal(shown.Generation, NativeGeneration(world));
            Assert.Same(shown, world.Publish());
        }
        finally { world.End(); }
    }

    [NativeFact]
    public void ParameterlessPublishKeepsItsCapturedCatalogIfAWriterTookOver()
    {
        var doc = new TileWorldDocument();
        doc.GetOrCreateRegion(Home);
        var world = TileNativeWorld.Of(doc);
        try
        {
            var catalogs = ReadCatalog("original");
            var first = world.Publish(catalogs);
            var hidden = world.Ask(ReadCatalog("hidden"));
            using var foreign = PrepareFromNative(world, hidden, 1, out _);
            ShowFromNative(world, foreign);
            catalogs.Material(1)!.Name = "changed in C#";
            var next = world.Publish();
            Assert.NotEqual(first.Lineage, next.Lineage);
            var material = Assert.Single(Catalog(next).Materials);
            Assert.Equal(("original", "Ground"), (material.SourceName, material.Value.Name));
            Assert.Same(next, world.Shown);
        }
        finally { world.End(); }
    }

    [NativeFact]
    public void UnchangedPublishReturnsTheShownVersionWithoutDisturbingAHiddenNativeHead()
    {
        var world = TileNativeWorld.Of(new TileWorldDocument());
        try
        {
            var catalog = ReadCatalog("shown");
            var shown = world.Publish(catalog);
            using var foreign = PrepareFromNative(world, shown, 0, out ulong generation);
            TileVersion? latest = null;
            void PublishAgain() => latest = world.Publish(catalog);
            long[] allocated = AllocationMeasurement.Measure("unchanged publication", PublishAgain, [PublishAgain]);
            Assert.Equal(0L, Assert.Single(allocated));
            Assert.Same(shown, latest);
            Assert.Equal(shown.Generation, NativeGeneration(world));
            ShowFromNative(world, foreign);
            Assert.Equal(generation, NativeGeneration(world));
        }
        finally { world.End(); }
    }

    [NativeTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void StaleBaseAbandonsHiddenVersionsAndResetsOnlyForAForeignShow(bool foreignShown, bool duringPublish)
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        doc.GetOrCreateRegion(Home);
        doc.UnloadedRegionHashes.Add(Far, "KNOWN");
        doc.SetUnderlay(Home.OriginX, Home.OriginZ, 0, 3);
        var world = TileNativeWorld.Of(doc);
        try
        {
            var first = world.Publish();
            using var shown = first.Hold();
            doc.SetUnderlay(Home.OriginX, Home.OriginZ, 0, 4);
            var hidden = world.Ask();
            using var earlier = hidden.Hold();
            using var foreign = PrepareFromNative(world, hidden, 1, out ulong foreignGeneration);
            if (foreignShown) ShowFromNative(world, foreign);
            if (!duringPublish) doc.DisplayName = "after the foreign prepare";

            var refusal = Assert.Throws<TileAdmissionException>(() => duringPublish ? world.Publish() : world.Ask());
            Assert.Equal(KHAOZ_TILES_STALE_BASE, refusal.Reason);
            Assert.Same(foreignShown ? null : first, world.Shown);
            Assert.Equal(3, Region(in shown, Home).Region.Plane(0).Underlay![0]);
            Assert.Equal(4, Region(in earlier, Home).Region.Plane(0).Underlay![0]);
            var retry = world.Publish();
            Assert.Equal(foreignShown, first.Lineage != retry.Lineage);
            if (!foreignShown) Assert.True(retry.Generation > foreignGeneration);
            Assert.Equal(4, ReadRegion(retry, Home).Plane(0).Underlay![0]);
            Assert.Equal("KNOWN", Manifest(retry).Manifest.Regions[0].Hash);
        }
        finally { world.End(); }
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUncertainPublishRecoversTheVersionNativeAlreadyShows(bool hasShown)
    {
        var doc = new TileWorldDocument();
        doc.GetOrCreateRegion(Home);
        var world = TileNativeWorld.Of(doc);
        try
        {
            if (hasShown) _ = world.Publish();
            Assert.True(doc.DeleteRegion(Home));
            var prepared = world.Ask();
            ulong cut = prepared.At;
            Assert.True(doc.UnloadedRegionHashes.EditedSince(Home, 0));
            world.FailAfterPublishForTests();
            Assert.Throws<InvalidOperationException>(() => world.Publish());
            Assert.Same(prepared, world.Shown);
            Assert.Equal(prepared.Generation, NativeGeneration(world));
            Assert.Equal(cut, world.Shown!.At);
            Assert.False(doc.UnloadedRegionHashes.EditedSince(Home, 0));
            Assert.Empty(doc.UnloadedRegionHashes.Since(0));
            Assert.Same(prepared, world.Publish());
        }
        finally { world.End(); }
    }

    [NativeFact]
    public void ARefusedPublishKeepsTheDepartureHistoryForTheRetry()
    {
        var doc = new TileWorldDocument();
        doc.GetOrCreateRegion(Home);
        var world = TileNativeWorld.Of(doc);
        try
        {
            var shown = world.Publish();
            Assert.True(doc.DeleteRegion(Home));
            var hidden = world.Ask();
            using var foreign = PrepareFromNative(world, hidden, 0, out _);

            var refusal = Assert.Throws<TileAdmissionException>(() => world.Publish());
            Assert.Equal(KHAOZ_TILES_STALE_BASE, refusal.Reason);
            Assert.Same(shown, world.Shown);
            Assert.True(doc.UnloadedRegionHashes.EditedSince(Home, shown.At));
            Assert.False(doc.UnloadedRegionHashes.Since(shown.At)[Home].Known);
            var retry = world.Publish();
            Assert.Empty(Manifest(retry).Manifest.Regions);
            Assert.Empty(doc.UnloadedRegionHashes.Since(shown.At));
        }
        finally { world.End(); }
    }

    [NativeFact]
    public void AnUnconfirmedPrepareReplyAbandonsTheHiddenHeadBeforeRetrying()
    {
        var doc = new TileWorldDocument();
        doc.GetOrCreateRegion(Home);
        var world = TileNativeWorld.Of(doc);
        try
        {
            var shown = world.Publish();
            doc.DisplayName = "edit";
            world.LosePrepareReplyForTests();
            Assert.Throws<InvalidOperationException>(() => world.Ask());
            Assert.Same(shown, world.Shown);
            Assert.Equal(shown.Generation, NativeGeneration(world));
            var retry = world.Ask();
            Assert.Equal(shown.Lineage, retry.Lineage);
            Assert.Equal("edit", Manifest(retry).Manifest.DisplayName);
        }
        finally { world.End(); }
    }

    [NativeFact]
    public void AStaleDocumentTokenIsDroppedBeforeRetrying()
    {
        var doc = new TileWorldDocument();
        doc.GetOrCreateRegion(Home);
        var world = TileNativeWorld.Of(doc);
        try
        {
            var shown = world.Publish();
            using var old = shown.Hold();
            Assert.Equal((int)KHAOZ_OK, khaoz_worldstore_destroy_document(world.WriterForTests));
            doc.DisplayName = "after native close";
            Assert.Throws<InvalidOperationException>(() => world.Ask());
            Assert.Null(world.Shown);
            Assert.Equal("", Manifest(in old).Manifest.DisplayName);
            var retry = world.Ask();
            Assert.NotEqual(shown.Lineage, retry.Lineage);
            Assert.Equal("after native close", Manifest(retry).Manifest.DisplayName);
            Assert.Equal(Home, Coordinate(Assert.Single(Manifest(retry).Manifest.Regions)));
        }
        finally { world.End(); }
    }

    private static TileWorldDocument? _returnedWorld;

    private sealed class ReturnsWorld(TileWorldDocument document)
    {
        ~ReturnsWorld() => _returnedWorld = document;
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AResurrectedWorldReopensClosedOwnerHandles(bool edit)
    {
        var start = TileLayerTests.Settle();
        ulong lineage = LeaveWorld();
        TileLayerTests.Settle();
        ReadAndDrop(lineage, edit);
        Assert.Equal(start, TileLayerTests.Settle());

        [MethodImpl(MethodImplOptions.NoInlining)]
        static ulong LeaveWorld()
        {
            var doc = new TileWorldDocument { PlaneCount = 1 };
            doc.GetOrCreateRegion(Home);
            doc.SetUnderlay(Home.OriginX, Home.OriginZ, 0, 3);
            var world = TileNativeWorld.Of(doc);
            var catalogs = ReadCatalog("returned");
            ulong lineage = world.Publish(catalogs).Lineage;
            catalogs.Material(1)!.Name = "changed after the publication";
            _ = new ReturnsWorld(doc);
            return lineage;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ReadAndDrop(ulong lineage, bool edit)
        {
            var doc = Assert.IsType<TileWorldDocument>(_returnedWorld);
            _returnedWorld = null;
            var world = TileNativeWorld.Of(doc);
            try
            {
                Assert.True(world.Shown!.IsClosed);
                if (edit) doc.SetUnderlay(Home.OriginX, Home.OriginZ, 0, 4);
                var recovered = edit ? world.Publish() : world.Ask();
                Assert.NotEqual(lineage, recovered.Lineage);
                Assert.Equal(doc.Now, recovered.At);
                Assert.Equal(edit ? 4 : 3, ReadRegion(recovered, Home).Plane(0).Underlay![0]);
                if (!edit) return;
                var material = Assert.Single(Catalog(recovered).Materials);
                Assert.Equal(("returned", "Ground"), (material.SourceName, material.Value.Name));
            }
            finally { world.End(); }
        }
    }

    [NativeFact]
    public void AbandonRetiresOnlyTheHiddenShareAndTheNextQuestionKeepsTheLiveEdit()
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        doc.GetOrCreateRegion(Home);
        doc.SetUnderlay(Home.OriginX, Home.OriginZ, 0, 1);
        var world = TileNativeWorld.Of(doc);
        try
        {
            var visible = world.Publish();
            using var held = visible.Hold();
            doc.SetUnderlay(Home.OriginX, Home.OriginZ, 0, 2);
            var hidden = world.Ask();
            doc.SetUnderlay(Home.OriginX, Home.OriginZ, 0, 3);

            var before = TileLayerTests.Settle();
            world.Abandon();
            Assert.Same(visible, world.Shown);
            Assert.Equal(visible.Generation, NativeGeneration(world));
            var after = TileLayerTests.Settle();
            Assert.Equal(before.Buffers - 1, after.Buffers);
            Assert.Equal(1, Region(in held, Home).Region.Plane(0).Underlay![0]);
            Assert.Throws<ObjectDisposedException>(() => { using var unused = hidden.Hold(); });
            var retry = world.Ask();
            Assert.Equal(hidden.Lineage, retry.Lineage);
            Assert.True(retry.Generation > hidden.Generation);
            Assert.Equal(3, ReadRegion(retry, Home).Plane(0).Underlay![0]);
        }
        finally { world.End(); }
    }

    [NativeFact]
    public void RepeatedHiddenDeparturesKeepOneEntryPerRegionUntilPublish()
    {
        var doc = new TileWorldDocument { PlaneCount = 1 };
        var region = doc.GetOrCreateRegion(Home);
        var world = TileNativeWorld.Of(doc);
        try
        {
            var shown = world.Publish();
            TileVersion? last = null;
            for (int i = 0; i < 8; i++)
            {
                Assert.True(doc.RemoveRegion(Home));
                last = world.Ask();
                var (key, departure) = Assert.Single(doc.UnloadedRegionHashes.Since(shown.At));
                Assert.Equal(Home, key);
                Assert.Equal(last.At, departure.At);
                Assert.True(doc.UnloadedRegionHashes.EditedSince(Home, shown.At));
                if (i == 7) break;
                doc.RestoreRegion(region);
                _ = world.Ask();
            }
            Assert.Same(last, world.Publish());
            Assert.Empty(doc.UnloadedRegionHashes.Since(shown.At));
            Assert.False(doc.UnloadedRegionHashes.EditedSince(Home, shown.At));
        }
        finally { world.End(); }
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALoadAndReturnUseTheEditCutoffOfTheShownVersion(bool edit)
    {
        const ushort orderKind = 3, sourceKind = 6;
        using var files = new TileFormatParityTests.ManifestFile([]);
        var original = new TileWorldDocument { Id = "publication", PlaneCount = 1 };
        original.GetOrCreateRegion(Home);
        original.GetOrCreateRegion(Far);
        TileWorldFile.Save(original, files.Directory);
        var source = TileWorldSource.Open(files.Directory);
        var doc = source.Document;
        var world = TileNativeWorld.Of(doc);
        try
        {
            var (known, loaded) = Manifest(world.Publish());
            Assert.Equal(new byte[] { 0, 0 }, loaded);
            Assert.Equal(new HashSet<RegionCoord> { Home, Far }, known.Regions.Select(Coordinate).ToHashSet());
            Assert.NotNull(source.EnsureLoaded(Home));
            Assert.NotNull(source.EnsureLoaded(Far));
            var first = world.Publish();
            using var earlier = first.Hold();
            if (edit)
            {
                doc.SetUnderlay(Home.OriginX, Home.OriginZ, 0, 7);
                _ = world.Ask();
                TileWorldFile.Save(doc, files.Directory);
            }
            Assert.True(source.Unload(Home));
            Assert.NotNull(source.EnsureLoaded(Home));
            world.Abandon();
            var reordered = world.Publish();
            using var latest = reordered.Hold();
            Assert.Equal(new[] { Far, Home }, Manifest(in latest).Manifest.Regions.Select(row => new RegionCoord(row.Rx, row.Rz)));
            var changes = TileVersionReads.Changes(earlier.ProductLease(out _), latest.ProductLease(out _));
            var order = Assert.Single(changes, row => row.key is { area: 2, kind: orderKind });
            Assert.Equal((byte)(edit ? KHAOZ_WORLDSTORE_EDIT : KHAOZ_WORLDSTORE_RESIDENCY), order.cause);

            Assert.True(source.Unload(Home));
            using var departed = world.Publish().Hold();
            changes = TileVersionReads.Changes(latest.ProductLease(out _), departed.ProductLease(out _));
            var hash = Assert.Single(changes, row => row.key is { area: 2, kind: sourceKind });
            Assert.Equal((byte)KHAOZ_WORLDSTORE_RESIDENCY, hash.cause);
        }
        finally { world.End(); }
    }

    private static unsafe ulong NativeGeneration(TileNativeWorld world)
    {
        khaoz_worldstore_lease_info info;
        Assert.Equal((int)KHAOZ_OK, khaoz_worldstore_lease_current(world.WriterForTests, &info));
        using var lease = TileStoreHandle.AdoptLease(info.lease);
        return info.generation;
    }

    private static unsafe TileStoreHandle PrepareFromNative(TileNativeWorld world, TileVersion basis, uint loaded, out ulong generation)
    {
        var input = new khaoz_tiles_handover
        {
            byte_size = (uint)sizeof(khaoz_tiles_handover), abi_version = KHAOZ_NATIVE_ABI_VERSION,
            lineage = basis.Lineage, @base = basis.Generation, loaded_count = loaded,
        };
        khaoz_tiles_publication_info info;
        khaoz_worldstore_lease_info lease;
        khaoz_tiles_refusal refusal;
        TileNativeRefusal.ThrowIfFailed(khaoz_tiles_prepare_version(world.WriterForTests, &input, &info, &lease, &refusal), refusal);
        generation = info.generation;
        return TileStoreHandle.AdoptLease(lease.lease);
    }

    private static unsafe void ShowFromNative(TileNativeWorld world, TileStoreHandle lease)
    {
        lease.Borrow(token =>
        {
            khaoz_tiles_refusal refusal;
            TileNativeRefusal.ThrowIfFailed(khaoz_tiles_publish_version(world.WriterForTests, token, &refusal), refusal);
            return true;
        });
    }
}
