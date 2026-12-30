using System;
using System.Collections.Generic;

namespace KhaozEngine.MapDoc.Scene;

internal sealed partial class MapPreparationLedger
{
    long _residentWorkBytes;
    internal Func<long, long, bool, bool>? FundResident { get; set; }
    Action<long>? _observeResidentAllocation;
    HashSet<MapPreparationReservation>? _residentReceiptsForTests;
    internal Action<long>? ResidentAllocationObserved
    {
        get => _observeResidentAllocation;
        set
        {
            _observeResidentAllocation = value;
            if (value is null) _residentReceiptsForTests = null;
        }
    }
    internal long PreparationBytesForResidency => _residentWorkBytes + (_optional?.Bytes ?? 0);
    internal void MarkAlreadyResident(long bytes) => _residentWorkBytes -= bytes;
    long ResidentWorkCeiling => allowance - (RequiredBytes - _residentWorkBytes);

    internal void ObserveResidentAllocation()
    {
        if (ResidentAllocationObserved is not { } observe) return;
        long owned = LiveBytes;
        if (_residentReceiptsForTests is not null)
            foreach (var receipt in _residentReceiptsForTests) owned -= receipt.ExternallyFundedBytes;
        observe(owned);
    }

    internal void ObserveReceipt(MapPreparationReservation receipt)
    {
        if (ResidentAllocationObserved is null) return;
        if (receipt.ExternallyFundedBytes == 0) _residentReceiptsForTests?.Remove(receipt);
        else (_residentReceiptsForTests ??= []).Add(receipt);
    }

    bool FundOptional(long bytes) => FundResident?.Invoke(PreparationBytesForResidency + bytes, ResidentWorkCeiling, false) ?? true;

    void FundRequired(long bytes)
    {
        if (FundResident is not { } fund || bytes == 0) return;
        if (_optional is { Bytes: > 0 } store)
        {
            if (FundOptional(bytes)) return;
            store.DropPaint();
            if (FundOptional(bytes)) return;
            store.DropCells();
            if (FundOptional(bytes)) return;
            store.Dispose();
        }
        fund(PreparationBytesForResidency + bytes, ResidentWorkCeiling, true);
    }
}
