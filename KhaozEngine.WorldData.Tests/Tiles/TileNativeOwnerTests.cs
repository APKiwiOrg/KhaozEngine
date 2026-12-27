using System;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_identity_kind;
using static KhaozEngine.Native.Interop.khaoz_tiles_operation;
using static KhaozEngine.Tests.WorldData.TileProductFixture;

namespace KhaozEngine.Tests.WorldData;

public sealed class TileNativeOwnerTests
{
    private static unsafe int Ask(ulong lease, khaoz_tiles_read_context context)
    {
        var request = new khaoz_tiles_requirement
        {
            byte_size = (uint)sizeof(khaoz_tiles_requirement), abi_version = KHAOZ_NATIVE_ABI_VERSION,
            operation = (byte)KHAOZ_TILES_REGION, context = context,
        };
        khaoz_tiles_admission_result result;
        khaoz_tiles_refusal refusal;
        return khaoz_tiles_check_admission(lease, &request, &result, &refusal);
    }

    private static unsafe int Capture(ulong writer)
    {
        khaoz_worldstore_lease_info lease;
        return khaoz_worldstore_lease_current(writer, &lease);
    }

    [NativeFact]
    public void TheCopyEndsWithItsLastLease()
    {
        var document = Complete();
        var catalogs = Catalogs();
        using var owner = document.StartNativeMirror();
        using var first = TileNativeMirror.Read(document, catalogs, TileReadScope.Full);
        using var last = TileNativeMirror.Read(document, catalogs, TileReadScope.Full);
        ulong writer = owner.WriterForTests, lease = first.ProductLease(out var context);

        owner.Dispose();
        Assert.Null(document.NativeMirror);
        Assert.Null(document.TileTracking);
        Assert.Equal((int)KHAOZ_ERROR_STALE_HANDLE, Capture(writer));

        first.Dispose();
        Assert.Equal(25, last.CopyRegion(default).Planes[0].Heights![0]);
        Assert.Equal((int)KHAOZ_OK, TileClearanceBridgeTests.OnAThreadOfItsOwn(() => Ask(lease, context)));

        last.Dispose();
        Assert.Equal((int)KHAOZ_ERROR_STALE_HANDLE, Ask(lease, context));
    }

    [NativeFact]
    public void AReopenedDocumentStartsAgain()
    {
        TileWorldDocument document = Complete(), fresh = Complete();
        var catalogs = Catalogs();
        using var earlier = document.StartNativeMirror();
        using var held = TileNativeMirror.Read(document, catalogs, TileReadScope.Full);
        ulong lease = held.ProductLease(out var context);
        var journal = document.TileTracking;
        document.SetCornerHeightCm(0, 0, 0, 40);
        earlier.FailNextCaptureForTests();
        Assert.Throws<InvalidOperationException>(() => TileNativeMirror.Read(document, catalogs, TileReadScope.Full).Dispose());
        Assert.NotEqual(0UL, earlier.PendingForTests.generation);
        earlier.Dispose();

        document.SetCornerHeightCm(0, 0, 0, 70);
        fresh.SetCornerHeightCm(0, 0, 0, 70);
        using var owner = document.StartNativeMirror();
        using var read = TileNativeMirror.Read(document, catalogs, TileReadScope.Full);
        Assert.False(read.SharesLineageForTests(held));
        held.Dispose();
        Assert.Equal((int)KHAOZ_ERROR_STALE_HANDLE, Ask(lease, context));
        Assert.NotSame(journal, document.TileTracking);
        Assert.Equal(TileWorldHash.OfWorldAndCatalogs(fresh, catalogs), read.ReadIdentity(KHAOZ_TILES_IDENTITY_COMBINED));
        CompareProducts(fresh, document, catalogs, catalogs);

        RegionCoord added = new(5, 5);
        document.GetOrCreateRegion(added);
        ulong edit = document.TileTracking!.PendingSerialForTests(added);
        Assert.NotEqual(0UL, edit);
        using var next = TileNativeMirror.Read(document, catalogs, TileReadScope.Full);
        Assert.Equal(edit, next.IncludedForTests(added));
    }

    [Fact]
    public void ASecondOwnerIsRefused()
    {
        var document = new TileWorldDocument();
        using var first = document.StartNativeMirror();
        Assert.Throws<InvalidOperationException>(() => document.StartNativeMirror());
        Assert.Same(first, document.NativeMirror);
        first.Dispose();

        using var second = document.StartNativeMirror();
        var journal = document.StartTileTracking();
        first.Dispose();
        Assert.Same(second, document.NativeMirror);
        Assert.Same(journal, document.TileTracking);
    }

    [Fact]
    public void ADocumentWithoutAnOwnerNeverGetsACopy()
    {
        using var files = new TileFormatParityTests.ManifestFile([]);
        var authored = new TileWorldDocument { Id = "unowned" };
        authored.GetOrCreateRegion(default);
        TileWorldFile.Save(authored, files.Directory);
        var document = TileWorldFile.Load(files.Directory);
        document.SetCornerHeightCm(0, 0, 0, 70);
        document.GetOrCreateRegion(new(1, 0));
        TileWorldFile.Save(document, files.Directory);
        Assert.Throws<InvalidOperationException>(() => TileNativeMirror.Read(document, null, TileReadScope.Full).Dispose());
        Assert.Null(document.NativeMirror);
        Assert.Null(document.TileTracking);
    }
}
