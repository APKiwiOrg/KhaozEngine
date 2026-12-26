using System;

namespace KhaozEngine.MapDoc.Scene;

internal sealed partial class MapPreparationLedger
{
    long _residentWorkBytes;
    internal Func<long, long, bool, bool>? FundResident { get; set; }
    internal Action<long>? ResidentAllocationObserved { get; set; }
    internal long PreparationBytesForResidency => _residentWorkBytes + (_optional?.Bytes ?? 0);
    internal void MarkAlreadyResident(long bytes) => _residentWorkBytes -= bytes;
    long ResidentWorkCeiling => allowance - (RequiredBytes - _residentWorkBytes);

    bool FundOptional(long bytes) => FundResident?.Invoke(PreparationBytesForResidency + bytes, ResidentWorkCeiling, false) ?? true;

    void FundRequired(long bytes)
    {
        if (FundResident is not { } fund || bytes == 0) return;
        if (_optional is { Bytes: > 0 } store)
        {
            if (FundOptional(bytes)) return;
            store.DropCells();
            if (FundOptional(bytes)) return;
            store.Dispose();
        }
        fund(PreparationBytesForResidency + bytes, ResidentWorkCeiling, true);
    }
}
