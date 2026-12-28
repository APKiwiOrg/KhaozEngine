using System;
using System.Buffers.Binary;
using System.Text;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_refusal_family;
using static KhaozEngine.Native.Interop.khaoz_tiles_scalar_presence;
using static KhaozEngine.Native.Interop.khaoz_tiles_refusal_field;
using static KhaozEngine.Native.Interop.khaoz_tiles_wire_type;

namespace KhaozEngine.TileWorld;

internal sealed class TileAdmissionException(khaoz_tiles_admission_reason reason) :
    InvalidOperationException($"Native tiles refused admission ({reason}).")
{
    public khaoz_tiles_admission_reason Reason { get; } = reason;
    public RegionCoord? Region { get; init; }
    public int? Plane { get; init; }
    public string? Field { get; init; }
}

internal static class TileNativeRefusal
{
    internal static void ThrowIfFailed(int status, in khaoz_tiles_refusal value)
    {
        using TileStoreHandle? detail = value.detail == 0
            ? null
            : TileStoreHandle.AdoptRefusalDetail(value.detail);
        if (status != 0)
            throw new InvalidOperationException($"Native tiles operation returned {(khaoz_status_code)status}.");
        if (value.present == 0)
            return;
        if (value.present == 1 && value.family == (byte)KHAOZ_TILES_FAMILY_ADMISSION && value.has_reason == 1)
        {
            var code = (khaoz_tiles_admission_reason)value.reason;
            if (!Enum.IsDefined(code) || (code == khaoz_tiles_admission_reason.KHAOZ_TILES_UNCOVERED_FIELD) != (detail is not null))
                throw new InvalidOperationException("Invalid tiles admission refusal.");
            throw new TileAdmissionException(code)
            {
                Region = Has(value, KHAOZ_TILES_HAS_REGION) ? new RegionCoord(value.rx, value.rz) : null,
                Plane = Has(value, KHAOZ_TILES_HAS_PLANE) ? value.plane : null,
                Field = detail?.Borrow(ReadField),
            };
        }
        if (value.present != 1 || value.family != (byte)KHAOZ_TILES_FAMILY_WORLD || value.has_reason != 1)
            throw new InvalidOperationException("Native tiles returned an unsupported refusal record.");

        var reason = (TileWorldRefusal)value.reason;
        if (!Enum.IsDefined(reason))
            throw new InvalidOperationException("Native tiles returned an unknown world refusal reason.");
        if ((reason == TileWorldRefusal.RegionPlaneCountMismatch) != (detail is not null))
            throw new InvalidOperationException("Native tiles returned an unsupported world refusal detail.");
        var planeCounts = detail?.Borrow(ReadPlaneCounts);
        throw new TileWorldException(reason, $"Native tiles refused the world operation ({reason}).")
        {
            Region = Has(value, KHAOZ_TILES_HAS_REGION) ? new RegionCoord(value.rx, value.rz) : null,
            Plane = Has(value, KHAOZ_TILES_HAS_PLANE) ? value.plane : null,
            ObjectId = Has(value, KHAOZ_TILES_HAS_OBJECT_ID) ? value.object_id : null,
            ActualPlaneCount = planeCounts?.Actual,
            ExpectedPlaneCount = planeCounts?.Expected,
        };
    }

    private static unsafe (int Actual, int Expected) ReadPlaneCounts(ulong token)
    {
        Span<byte> data = stackalloc byte[28];
        uint actual;
        fixed (byte* dst = data)
            if (khaoz_tiles_read_refusal(token, dst, (uint)data.Length, &actual) != (int)KHAOZ_OK || actual != data.Length)
                throw new InvalidOperationException("Unreadable tiles plane-count refusal detail.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(data) != 2)
            throw new InvalidOperationException("Invalid tiles plane-count refusal detail.");
        return (ReadPlaneCount(data[4..16], KHAOZ_TILES_FIELD_ACTUAL_PLANE_COUNT),
            ReadPlaneCount(data[16..], KHAOZ_TILES_FIELD_EXPECTED_PLANE_COUNT));
    }

    private static int ReadPlaneCount(ReadOnlySpan<byte> field, khaoz_tiles_refusal_field id)
    {
        if (BinaryPrimitives.ReadUInt16LittleEndian(field) != (ushort)id || field[2] != (byte)KHAOZ_TILES_WIRE_I32 ||
            field[3] != 1 || BinaryPrimitives.ReadUInt32LittleEndian(field[4..]) != 4)
            throw new InvalidOperationException("Invalid tiles plane-count refusal field.");
        return BinaryPrimitives.ReadInt32LittleEndian(field[8..]);
    }

    internal static unsafe string ReadField(ulong token)
    {
        uint count;
        if (khaoz_tiles_read_refusal(token, null, 0, &count) != (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY || count <= 12)
            throw new InvalidOperationException("Missing tiles admission detail.");
        var data = new byte[count];
        uint actual;
        fixed (byte* dst = data)
            if (khaoz_tiles_read_refusal(token, dst, count, &actual) != (int)KHAOZ_OK || actual != count)
                throw new InvalidOperationException("Unreadable tiles admission detail.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(data) != 1 ||
            BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4)) != (ushort)khaoz_tiles_refusal_field.KHAOZ_TILES_FIELD_FIELD ||
            data[6] != (byte)khaoz_tiles_wire_type.KHAOZ_TILES_WIRE_UTF8 || data[7] != 1 ||
            BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8)) != count - 12)
            throw new InvalidOperationException("Invalid tiles admission detail.");
        return new UTF8Encoding(false, true).GetString(data.AsSpan(12));
    }

    internal static bool Has(in khaoz_tiles_refusal value, khaoz_tiles_scalar_presence flag) =>
        (value.scalar_presence & (ulong)flag) != 0;
}
