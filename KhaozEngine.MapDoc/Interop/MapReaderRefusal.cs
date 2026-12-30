using System;
using System.Globalization;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.MapDoc.Interop;

/// <summary>Turns the refusals of the native map reader into the exceptions of the managed one.</summary>
internal static unsafe class MapReaderRefusal
{
    internal static void Check(int status)
    {
        if (status == (int)KHAOZ_ERROR_OUT_OF_MEMORY) throw new InsufficientMemoryException("The native map reader is out of memory.");
        if (status != (int)KHAOZ_OK) throw new InvalidOperationException($"The native map reader returned {(khaoz_status_code)status}.");
    }

    /// <summary>Accepts only the short buffer that a read without one reports for a record that exists.</summary>
    internal static void RequireRecord(int status, ulong record)
    {
        if (status == (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY) return;
        Check(status);
        throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"The refusal of the native map reader has no record {record}."));
    }

    internal static void ThrowIfRefused(int status, in khaoz_map_refusal refusal)
    {
        Check(status);
        if (refusal.present == 0) return;
        using var detail = MapRefusalHandle.Adopt(refusal.detail);
        var first = ReadRecord(detail, 0);
        // Empty for a check that stops at its first refusal, because the factory makes a finding of a missing list.
        var findings = new MapDocumentFinding[refusal.records - 1];
        for (int i = 0; i < findings.Length; i++) findings[i] = ReadRecord(detail, (ulong)i + 1);
        throw MapDocumentRefusalFactory.FromFinding(first, first.Message, findings: findings);
    }

    static MapDocumentFinding ReadRecord(MapRefusalHandle detail, ulong record) => detail.Use(token =>
    {
        uint required;
        RequireRecord(khaoz_map_read_refusal(token, record, null, 0, &required), record);
        var bytes = new byte[required];
        fixed (byte* first = bytes) Check(khaoz_map_read_refusal(token, record, first, required, &required));
        return MapRefusalRecord.Read(bytes);
    });
}
