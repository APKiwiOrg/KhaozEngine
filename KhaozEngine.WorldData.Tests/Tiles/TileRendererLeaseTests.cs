using System;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_admission_reason;
using static KhaozEngine.Native.Interop.khaoz_tiles_operation;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

[Collection("AllocSensitive")]
public sealed class TileRendererLeaseTests
{
    private static readonly RegionCoord Edited = new(2, 0);

    private static TileRendererLease Acquire(TileNativeWorld owner, TileWorldCatalogs catalogs)
    {
        Assert.True(owner.TryPublishForRenderer(catalogs, out var lease));
        return lease!;
    }

    private static void Edit(TileWorldDocument document, short height) =>
        document.GetRegion(Edited)!.Planes[0].Heights![0] = height;

    private static unsafe khaoz_tiles_requirement Ask(TileRendererLease context, khaoz_tiles_operation operation) => new()
    {
        byte_size = (uint)sizeof(khaoz_tiles_requirement), abi_version = KHAOZ_NATIVE_ABI_VERSION, operation = (byte)operation,
        context = TileNativeWriter.ContextOf(new() { lineage = context.Lineage, binding = context.Binding }),
    };

    /// <summary>The native side takes the token for the whole world and its catalog, under what the lease says about itself.</summary>
    private static void AssertAdmitted(TileRendererLease lease)
    {
        foreach (var operation in (khaoz_tiles_operation[])[KHAOZ_TILES_WORLD_IDENTITY, KHAOZ_TILES_CATALOG_IDENTITY])
            Assert.Equal(lease.Generation, TileVersionReads.Check(lease.Token, Ask(lease, operation)).generation);
    }

    private static unsafe khaoz_status_code StatusOf(ulong token, khaoz_tiles_requirement request)
    {
        khaoz_tiles_admission_result result;
        khaoz_tiles_refusal refusal;
        return (khaoz_status_code)khaoz_tiles_check_admission(token, &request, &result, &refusal);
    }

    [NativeFact]
    public void ALeaseSurvivesEditsAndRelease()
    {
        var document = Complete();
        var catalogs = Catalogs();
        using var lifetime = TileVersionReads.Open(document);
        var owner = TileNativeWorld.Of(document);
        using var first = Acquire(owner, catalogs);
        AssertAdmitted(first);
        ulong generation = first.Generation, token = first.Token;

        Edit(document, 70);
        using var last = Acquire(owner, catalogs);
        Assert.Equal(first.Lineage, last.Lineage);
        Assert.True(last.Generation > generation);

        owner.End();
        Assert.Equal((generation, token), (first.Generation, first.Token));
        AssertAdmitted(first);
        AssertAdmitted(last);

        var request = Ask(first, KHAOZ_TILES_WORLD_IDENTITY);
        Assert.Equal(KHAOZ_ERROR_STALE_HANDLE, TileClearanceBridgeTests.OnAThreadOfItsOwn(() =>
        {
            AssertAdmitted(first);
            first.Dispose();
            return StatusOf(token, request);
        }));
        Assert.Throws<ObjectDisposedException>(() => first.Token);
        AssertAdmitted(last);
    }

    [NativeFact]
    public void ASecondDisposeLeavesTheNextLeaseAlone()
    {
        var document = Complete();
        var catalogs = Catalogs();
        using var lifetime = TileVersionReads.Open(document);
        var owner = TileNativeWorld.Of(document);
        var ended = Acquire(owner, catalogs);
        ended.Dispose();
        using var next = Acquire(owner, catalogs);
        ended.Dispose();
        owner.End();
        AssertAdmitted(next);
    }

    [NativeFact]
    public void HoldingTheNewestLeaseCopiesNothingAndAnEditPublishesOnce()
    {
        var document = Complete();
        var catalogs = Catalogs();
        using var lifetime = TileVersionReads.Open(document);
        var owner = TileNativeWorld.Of(document);
        using var held = Acquire(owner, catalogs);
        using (var read = Read(document, catalogs)) Assert.Equal(held.Token, read.ProductLease(out _));
        using (var again = Acquire(owner, catalogs)) Assert.Equal(held.Token, again.Token);
        var allocated = AllocationMeasurement.Measure("unchanged renderer lease", WarmLeasePaths, [AcquireAndEnd, AllocateOneLease]);
        Assert.Equal(allocated[0], allocated[1]);

        Edit(document, 70);
        using var next = Acquire(owner, catalogs);
        using (var again = Acquire(owner, catalogs)) Assert.Equal(next.Token, again.Token);
        Assert.Equal(held.Generation + 1, next.Generation);
        using var shown = TileVersionReads.Lease(owner.WriterForTests, out var visible);
        Assert.Equal(next.Generation, visible.generation);
        // A block that both versions share is no change, so the older one keeps only these of its own.
        var changes = TileVersionReads.Changes(held.Token, next.Token);
        Assert.NotEmpty(changes);
        Assert.All(changes, change =>
            Assert.Equal((Edited.Rx, Edited.Rz, next.Generation), (change.key.x, change.key.z, change.generation)));

        void AcquireAndEnd() => Acquire(owner, catalogs).Dispose();
        static void AllocateOneLease() => GC.KeepAlive(new TileRendererLease(default, default));
        void WarmLeasePaths() { AcquireAndEnd(); AllocateOneLease(); }
    }

    [NativeFact]
    public void AChangedCatalogRefusesTheOldBinding()
    {
        var document = Complete();
        var catalogs = Catalogs();
        using var lifetime = TileVersionReads.Open(document);
        var owner = TileNativeWorld.Of(document);
        using var before = Acquire(owner, catalogs);
        catalogs.Archetypes["oak"].SizeX = 3;
        using var after = Acquire(owner, catalogs);

        Assert.Equal(before.Lineage, after.Lineage);
        Assert.Equal(KHAOZ_TILES_WRONG_BINDING, Assert.Throws<TileAdmissionException>(() =>
            TileVersionReads.Check(after.Token, Ask(before, KHAOZ_TILES_CATALOG))).Reason);
        AssertAdmitted(after);
        AssertAdmitted(before);
    }

    [NativeFact]
    public void AFailedCallThrowsAndTheNextLeaseFinishesIt()
    {
        var document = Complete();
        var catalogs = Catalogs();
        using var lifetime = TileVersionReads.Open(document);
        var owner = TileNativeWorld.Of(document);
        using var held = Acquire(owner, catalogs);
        Edit(document, 70);
        owner.FailAfterPrepareForTests();
        Assert.Throws<InvalidOperationException>(() => owner.TryPublishForRenderer(catalogs, out _));
        AssertAdmitted(held);
        Assert.Equal(held.Generation, owner.Shown!.Generation);
        using var lease = Acquire(owner, catalogs);
        Assert.True(lease.Generation > held.Generation);
        using var current = TileVersionReads.Lease(owner.WriterForTests, out var visible);
        Assert.Equal(lease.Generation, visible.generation);
        Assert.Equal(70, Height(lease));
        Assert.Equal(25, Height(held));
    }

    [NativeFact]
    public void ARejectedCatalogLeavesTheShownVersionAvailable()
    {
        var document = Complete();
        using var lifetime = TileVersionReads.Open(document);
        var owner = TileNativeWorld.Of(document);
        using var first = Acquire(owner, Catalogs());
        var invalid = TileWorldCatalogs.LoadJson("""{"materials":[{"id":9,"name":"soil","color":"#ffffff"}]}""", null!);
        Edit(document, 70);
        Assert.False(owner.TryPublishForRenderer(invalid, out var refused));
        Assert.Null(refused);
        Assert.Equal(first.Generation, owner.Shown!.Generation);
        Assert.Equal(25, Height(first));
    }

    [NativeFact]
    public void ARendererCanReadItsVersionWhileTheDocumentPreparesShowsAndAbandons()
    {
        var document = Complete();
        var catalogs = Catalogs();
        using var lifetime = TileVersionReads.Open(document);
        var owner = TileNativeWorld.Of(document);
        using var first = Acquire(owner, catalogs);
        using var meet = new Barrier(2);
        var reader = Task.Factory.StartNew(() =>
        {
            var heights = new short[3];
            Exception? failure = null;
            for (int i = 0; i < heights.Length; i++)
            {
                meet.SignalAndWait();
                try { heights[i] = Height(first); }
                catch (Exception error) { failure ??= error; }
                finally { meet.SignalAndWait(); }
            }
            Assert.Null(failure);
            return heights;
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        Exception? writerFailure = null;
        Step(() => { Edit(document, 70); _ = owner.Ask(catalogs); });
        Step(() => { using var shown = Acquire(owner, catalogs); Assert.Equal(70, Height(shown)); });
        Step(() =>
        {
            Edit(document, 80);
            using var hidden = owner.Ask(catalogs).Hold();
            Assert.Equal(80, hidden.CopyRegion(Edited).Planes[0].Heights![0]);
            owner.Abandon();
            using var current = TileVersionReads.Lease(owner.WriterForTests, out var visible);
            Assert.Equal(70, TileVersionReads.ReadRows(visible.lease, Edited).Region.Planes[0].Heights![0]);
        });
        Assert.Equal([25, 25, 25], reader.GetAwaiter().GetResult());
        Assert.Null(writerFailure);

        void Step(Action write)
        {
            meet.SignalAndWait();
            try { write(); }
            catch (Exception error) { writerFailure ??= error; }
            finally { meet.SignalAndWait(); }
        }
    }

    private static short Height(TileRendererLease lease) => TileVersionReads.ReadRows(lease.Token, Edited).Region.Planes[0].Heights![0];
}
