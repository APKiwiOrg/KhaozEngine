using System;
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

public sealed class TileRendererLeaseTests
{
    private static readonly RegionCoord Edited = new(2, 0);
    private static readonly TileReadScope Height = new([Edited], Layers: 1, Plane: 0);

    private static TileRendererLease Acquire(TileNativeMirror owner, TileWorldCatalogs catalogs)
    {
        bool leased = owner.TryAcquireRendererLease(catalogs, out var lease, out var issue);
        Assert.Equal((true, TileLiveIssue.None), (leased, issue));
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
        using var owner = document.StartNativeMirror();
        using var first = Acquire(owner, catalogs);
        AssertAdmitted(first);
        ulong generation = first.Generation, token = first.Token;

        Edit(document, 70);
        using var scoped = TileNativeMirror.Read(document, null, Height);
        Assert.True(scoped.Generation > generation);
        using var last = Acquire(owner, catalogs);
        Assert.Equal(first.Lineage, last.Lineage);
        Assert.True(last.Generation > scoped.Generation);

        owner.Dispose();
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
        using var owner = document.StartNativeMirror();
        var ended = Acquire(owner, catalogs);
        ended.Dispose();
        using var next = Acquire(owner, catalogs);
        ended.Dispose();
        owner.Dispose();
        AssertAdmitted(next);
    }

    [NativeFact]
    public void HoldingTheNewestLeaseCopiesNothingAndAnEditPublishesOnce()
    {
        var document = Complete();
        var catalogs = Catalogs();
        using var owner = document.StartNativeMirror();
        using var held = Acquire(owner, catalogs);
        using (var read = Read(document, catalogs)) Assert.Equal(held.Token, read.ProductLease(out _));
        using (var again = Acquire(owner, catalogs)) Assert.Equal(held.Token, again.Token);

        Edit(document, 70);
        using var next = Acquire(owner, catalogs);
        using (var again = Acquire(owner, catalogs)) Assert.Equal(next.Token, again.Token);
        Assert.Equal(held.Generation + 1, next.Generation);
        // A block that both versions share is no change, so the older one keeps only these of its own.
        Assert.All(TileVersionReads.Changes(held.Token, next.Token), change =>
            Assert.Equal((Edited.Rx, Edited.Rz, next.Generation), (change.key.x, change.key.z, change.generation)));
    }

    [NativeFact]
    public void AChangedCatalogRefusesTheOldBinding()
    {
        var document = Complete();
        var catalogs = Catalogs();
        using var owner = document.StartNativeMirror();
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
        using var owner = document.StartNativeMirror();
        using var held = Acquire(owner, catalogs);
        Edit(document, 70);
        owner.FailNextCaptureForTests();
        Assert.Throws<InvalidOperationException>(() => owner.TryAcquireRendererLease(catalogs, out _, out _));
        AssertAdmitted(held);
        ulong pending = owner.PendingForTests.generation;
        Assert.NotEqual(0UL, pending);
        using var lease = Acquire(owner, catalogs);
        Assert.Equal(pending, lease.Generation);
    }

    [Fact]
    public void AClosedOwnerLeasesNothingFromTheNextOne()
    {
        var document = Complete();
        var closed = document.StartNativeMirror();
        closed.Dispose();
        using var open = document.StartNativeMirror();
        Assert.Throws<ObjectDisposedException>(() => closed.TryAcquireRendererLease(Catalogs(), out _, out _));
    }
}
