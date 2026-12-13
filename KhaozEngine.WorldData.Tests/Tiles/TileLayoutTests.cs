using System;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_scalar_presence;

namespace KhaozEngine.Tests.WorldData;

public sealed unsafe class TileLayoutTests
{
    [NativeFact]
    public void RecordsMatchC11Layout()
    {
        Assert.Equal(KHAOZ_NATIVE_ABI_VERSION, khaoz_native_abi_version());
        CheckLayout<khaoz_tiles_byte_view>(24, 8,
            (nameof(khaoz_tiles_byte_view.byte_size), 0), (nameof(khaoz_tiles_byte_view.abi_version), 4),
            (nameof(khaoz_tiles_byte_view.bytes), 8), (nameof(khaoz_tiles_byte_view.count), 16),
            (nameof(khaoz_tiles_byte_view.reserved), 20));
        CheckLayout<khaoz_tiles_digest256>(32, 1, (nameof(khaoz_tiles_digest256.bytes), 0));
        CheckLayout<khaoz_tiles_refusal>(48, 8,
            (nameof(khaoz_tiles_refusal.present), 0), (nameof(khaoz_tiles_refusal.family), 1),
            (nameof(khaoz_tiles_refusal.has_reason), 2), (nameof(khaoz_tiles_refusal.reserved), 3),
            (nameof(khaoz_tiles_refusal.reason), 4), (nameof(khaoz_tiles_refusal.scalar_presence), 8),
            (nameof(khaoz_tiles_refusal.rx), 16), (nameof(khaoz_tiles_refusal.rz), 20),
            (nameof(khaoz_tiles_refusal.plane), 24), (nameof(khaoz_tiles_refusal.reserved2), 28),
            (nameof(khaoz_tiles_refusal.object_id), 32), (nameof(khaoz_tiles_refusal.detail), 40));
    }

    [Fact]
    public void RefusalNumbersStayFrozen()
    {
        CheckVocabulary<khaoz_tiles_refusal_family>(5, "85a47536303d3e2d62b89dbf885ad1a4c17f50701f93129a74da0aafce30b915");
        CheckVocabulary<khaoz_tiles_scalar_presence>(3, "45a5d44c004723c0e3394e000917418c31a4fc3e0a06d7e0c026d9bc4ca38f2e");
        CheckVocabulary<khaoz_tiles_refusal_reason>(146, "26d2745a5bc990614e387ae2bb8328b51649837aeb4493b9deb16b5c847886fa");
        CheckVocabulary<khaoz_tiles_wire_type>(11, "8cf772ec9985be1fdc2da02ec969a857ba8c0fd1f8fc6499ed232ad2bd33f061");
        CheckVocabulary<khaoz_tiles_refusal_field>(101, "afbf8f2a69d17742c249bcb7438b1335a8420b4d068feb76b0df5cc94ebeb7b6");

        Assert.Equal(
            Enum.GetValues<khaoz_tiles_refusal_reason>().Select(value => (value.ToString(), (int)value)),
            Enum.GetValues<TileWorldRefusal>().Select(value => (
                "KHAOZ_TILES_REASON_" + Regex.Replace(value.ToString(), "(?<=[a-z0-9])(?=[A-Z])", "_").ToUpperInvariant(),
                (int)value)));
    }

    [Fact]
    public void ReasonZeroAndZeroIdentifiersArePresentOnlyWithTheirFlags()
    {
        TileNativeRefusal.ThrowIfFailed((int)KHAOZ_OK, default);
        var refusal = new khaoz_tiles_refusal
        {
            present = 1,
            family = (byte)khaoz_tiles_refusal_family.KHAOZ_TILES_FAMILY_WORLD,
            reason = 0,
            scalar_presence = (ulong)(KHAOZ_TILES_HAS_REGION | KHAOZ_TILES_HAS_PLANE | KHAOZ_TILES_HAS_OBJECT_ID),
        };
        Assert.Throws<InvalidOperationException>(() => TileNativeRefusal.ThrowIfFailed((int)KHAOZ_OK, refusal));
        refusal.has_reason = 1;
        var present = Assert.Throws<TileWorldException>(() => TileNativeRefusal.ThrowIfFailed((int)KHAOZ_OK, refusal));
        Assert.Equal(TileWorldRefusal.RegionMissing, present.Reason);
        Assert.Equal(new RegionCoord(0, 0), present.Region);
        Assert.Equal(0, present.Plane);
        Assert.Equal(0L, present.ObjectId);

        refusal.scalar_presence = 0;
        var absent = Assert.Throws<TileWorldException>(() => TileNativeRefusal.ThrowIfFailed((int)KHAOZ_OK, refusal));
        Assert.Equal(TileWorldRefusal.RegionMissing, absent.Reason);
        Assert.Null(absent.Region);
        Assert.Null(absent.Plane);
        Assert.Null(absent.ObjectId);
    }

    [NativeFact]
    public void DisposedLeaseStaysLiveUntilBorrowEnds()
    {
        var description = new khaoz_worldstore_document_desc
        {
            byte_size = (uint)sizeof(khaoz_worldstore_document_desc),
            abi_version = KHAOZ_NATIVE_ABI_VERSION,
        };
        ulong documentToken;
        Assert.Equal((int)KHAOZ_OK, khaoz_worldstore_create_document(&description, &documentToken));
        using var document = TileStoreHandle.AdoptDocument(documentToken);
        khaoz_worldstore_lease_info info;
        Assert.Equal((int)KHAOZ_OK, khaoz_worldstore_lease_current(documentToken, &info));
        using var lease = TileStoreHandle.AdoptLease(info.lease);
        document.Dispose();

        var counts = lease.Borrow(token =>
        {
            lease.Dispose();
            khaoz_worldstore_change_counts borrowedCounts;
            Assert.Equal((int)KHAOZ_OK, khaoz_worldstore_read_changes(token, token, null, 0, &borrowedCounts));
            return borrowedCounts;
        });

        Assert.Equal(0u, counts.written);
        Assert.Equal(0u, counts.required);
        Assert.Equal((int)KHAOZ_ERROR_STALE_HANDLE,
            khaoz_worldstore_read_changes(info.lease, info.lease, null, 0, &counts));
    }

    private static void CheckLayout<T>(int size, int alignment, params (string Field, int Offset)[] fields)
        where T : unmanaged
    {
        Assert.Equal(size, sizeof(T));
        AlignmentProbe<T> probe = default;
        Assert.Equal(alignment, Unsafe.ByteOffset(ref probe.Prefix, ref Unsafe.As<T, byte>(ref probe.Value)));
        Assert.NotEmpty(fields);
        foreach (var (field, offset) in fields)
            Assert.Equal(offset, Marshal.OffsetOf<T>(field));
    }

    private static void CheckVocabulary<T>(int count, string hash) where T : struct, Enum
    {
        var values = Enum.GetValues<T>();
        Assert.Equal(count, values.Length);
        string lines = string.Concat(values.Select(value =>
            string.Create(CultureInfo.InvariantCulture, $"{value}={Convert.ToInt32(value, CultureInfo.InvariantCulture)}\n")));
        Assert.Equal(hash, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(lines))));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AlignmentProbe<T> where T : unmanaged
    {
        public byte Prefix;
        public T Value;
    }
}
