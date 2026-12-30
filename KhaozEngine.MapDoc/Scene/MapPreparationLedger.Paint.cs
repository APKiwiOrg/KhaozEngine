using System;

namespace KhaozEngine.MapDoc.Scene;

internal sealed partial class MapPreparationLedger
{
    internal PaintWorkspace? BeginPaint(Action discard)
    {
        if (!CanObservePaintReplay) return null;
        bool ownsStore = _optional is null;
        var store = _optional ?? Optional(static () => { })!;
        return store.BeginPaint(discard, ownsStore);
    }

    bool CanObservePaintReplay => FundResident is null && RequestingBytes is null &&
        AllocationAdmitted is null && PeakChanged is null && Changed is null;

    internal sealed class PaintWorkspace(OptionalWorkspace store, Action discard, bool ownsStore) : IDisposable
    {
        internal long Bytes { get; set; }
        internal bool OwnsStore => ownsStore;
        internal bool TryReserve(long bytes) => store.ReservePaint(this, bytes);
        internal bool CanReplay(long bytes) => store.CanReplayPaint(this, bytes);
        internal void Discard() => discard();
        public void Dispose() => store.ReleasePaint(this);
    }
}
