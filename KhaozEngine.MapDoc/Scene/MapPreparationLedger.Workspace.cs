using System;

namespace KhaozEngine.MapDoc.Scene;

internal sealed partial class MapPreparationLedger
{
    int _workspaceObservers;
    long _workspacePeak, _optionalRequests;

    internal WorkspaceObservation MeasureWorkspace(MapSceneAdmission admission) => new(this, admission);

    internal bool TryReplayWorkspace(long bytes)
    {
        if (bytes == 0) return true;
        var window = _window;
        if (!FitsWithoutEviction(bytes, window) || FundResident is not null ||
            RequestingBytes is not null || AllocationAdmitted is not null || PeakChanged is not null || Changed is not null) return false;
        Add(window, bytes, retained: false);
        Remove(window, bytes, retained: false);
        return true;
    }

    internal readonly struct WorkspaceObservation : IDisposable
    {
        readonly MapPreparationLedger _ledger;
        readonly MapSceneAdmission _admission;
        readonly (long Faces, int Scopes, long Payloads, int Resources) _inventory;
        readonly long _start, _outerPeak, _optionalAtStart;

        internal WorkspaceObservation(MapPreparationLedger ledger, MapSceneAdmission admission)
        {
            _ledger = ledger;
            _admission = admission;
            _inventory = admission.PreparedInventory;
            _start = ledger.RequiredBytes;
            _outerPeak = ledger._workspacePeak;
            _optionalAtStart = ledger._optionalRequests;
            ledger._workspacePeak = _start;
            ledger._workspaceObservers++;
        }

        internal long Bytes => _ledger._workspacePeak - _start;
        // A cache hit cannot repeat an optional reservation that may succeed only on a later call.
        internal bool Replayable => _ledger.RequiredBytes == _start && _ledger._optionalRequests == _optionalAtStart &&
            _admission.PreparedInventory == _inventory;

        public void Dispose()
        {
            _ledger._workspaceObservers--;
            _ledger._workspacePeak = _ledger._workspaceObservers == 0 ? 0 : Math.Max(_outerPeak, _ledger._workspacePeak);
        }
    }
}
