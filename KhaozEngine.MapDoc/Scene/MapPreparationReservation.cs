using System;
using System.Collections.Generic;

namespace KhaozEngine.MapDoc.Scene;

/// <summary>One operation or product owns its capacity until explicit release.</summary>
internal sealed class MapPreparationReservation : IDisposable
{
    readonly MapPreparationLedger _ledger;
    internal MapSceneAdmission Admission { get; }
    MapPreparationLedger.Window? _window;
    readonly bool _retained;
    internal MapPreparationReservation(MapPreparationLedger ledger, MapPreparationLedger.Window? window, bool retained, MapSceneAdmission admission)
    { _ledger = ledger; _window = window; _retained = retained; Admission = admission; }
    bool _disposed;
    long _bytes;
    long _alreadyResident;
    IDisposable? _residentOwner;
    MapPreparationDependencies? _dependencies;
    internal long OwnedBytes => _bytes;
    internal long Bytes => checked(_bytes + (_dependencies?.Bytes ?? 0));
    internal MapPreparationReservation WorkspaceInSameWindow() => new(_ledger, _window, false, Admission);
    internal long SharedProductBytes(HashSet<object>? seen = null) => _dependencies?.SharedProductBytes(seen) ?? 0;
    internal object WindowIdentity => (object?)_window ?? _ledger;
    internal long DependOnProduct(IMapPreparationSharedProduct product) => (_dependencies ??= new()).AddProduct(this, product);
    internal IDisposable? ReferenceProductWindow(long bytes, object origin)
    {
        if (_window is null) return null;
        MapPreparationLedger.Window? stop = _window;
        while (stop is not null)
        {
            bool covered = false;
            for (var ancestor = origin as MapPreparationLedger.Window; ancestor is not null; ancestor = ancestor.Parent)
                if (ReferenceEquals(ancestor, stop)) { covered = true; break; }
            if (covered) break;
            stop = stop.Parent;
        }
        return stop == _window ? null : _window.ReferenceUntil(bytes, stop);
    }
    internal long InventoryBytes(HashSet<object> seen, bool includeDependencies = true) =>
        checked(_bytes + (includeDependencies ? _dependencies?.UniqueBytes(seen) ?? 0 : 0));
    internal long RootInventoryBytes(HashSet<object> seen, bool excludeResident = false) => seen.Add(this)
        ? checked((excludeResident ? _bytes - _alreadyResident : _bytes) + (_dependencies?.RootInventoryBytes(seen, excludeResident) ?? 0)) : 0;
    internal void DependOn(MapSceneAdmission admission, object identity, long bytes) =>
        (_dependencies ??= new()).Add(admission, identity, bytes, windowOwner: this);
    internal void Share(MapSceneAdmission admission, object identity) =>
        (_dependencies ??= new()).Add(admission, identity, _bytes, ownership: this);
    internal void Reserve(long bytes, bool alreadyResident = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _ledger.Add(_window, bytes, _retained, alreadyResident);
        if (alreadyResident) _alreadyResident += bytes;
        bool newReceipt = _retained && _bytes == 0 && bytes > 0;
        _bytes += bytes;
        _ledger.ReceiptChanged(newReceipt ? 1 : 0);
        if (alreadyResident) _ledger.ObserveReceipt(this);
        _ledger.ObserveResidentAllocation();
    }
    internal void Release(long bytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (bytes < 0 || bytes > _bytes) throw new ArgumentOutOfRangeException(nameof(bytes));
        long resident = Math.Min(_alreadyResident, bytes);
        _ledger.Remove(_window, bytes, _retained, resident);
        _alreadyResident -= resident;
        bool ended = _retained && _bytes > 0 && _bytes == bytes;
        _bytes -= bytes;
        _ledger.ReceiptChanged(ended ? -1 : 0);
        if (resident != 0) _ledger.ObserveReceipt(this);
    }
    internal MapPreparationReservation Transfer(long bytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        long direct = checked(bytes - (_dependencies?.Bytes ?? 0));
        if (_retained || direct < 0 || direct > _bytes) throw new ArgumentOutOfRangeException(nameof(bytes));
        var owner = new MapPreparationReservation(_ledger, _window, true, Admission)
        { _bytes = direct, _dependencies = _dependencies, _alreadyResident = TransferResident(direct) };
        _dependencies = null;
        _ledger.Transfer(direct); _bytes -= direct;
        _ledger.ReceiptChanged(direct > 0 ? 1 : 0);
        if (owner._alreadyResident != 0) _ledger.ObserveReceipt(owner);
        return owner;
    }
    internal MapPreparationReservation SplitRetained(long bytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_retained || bytes < 0 || bytes > _bytes) throw new ArgumentOutOfRangeException(nameof(bytes));
        var owner = new MapPreparationReservation(_ledger, _window, true, Admission)
        { _bytes = bytes, _alreadyResident = TransferResident(bytes) };
        _bytes -= bytes;
        _ledger.ReceiptChanged(bytes > 0 && _bytes > 0 ? 1 : 0);
        if (owner._alreadyResident != 0) _ledger.ObserveReceipt(owner);
        return owner;
    }
    internal void MarkAlreadyResident()
    {
        _ledger.MarkAlreadyResident(_bytes - _alreadyResident);
        _alreadyResident = _bytes;
        _ledger.ObserveReceipt(this);
    }
    internal long IndependentBytes => _bytes - _alreadyResident;
    internal long ExternallyFundedBytes => _alreadyResident;
    internal void TransferResidentDependencies(Func<long, IDisposable> retain) => _dependencies?.TransferResidentOwnership(retain);
    internal void TransferResidentOwnership(object identity, Func<long, IDisposable> retain)
    {
        if (_residentOwner is not null || IndependentBytes == 0) return;
        OwnResident(Admission.ResidentOwners?.Register(identity, IndependentBytes, retain) ?? retain(IndependentBytes));
    }
    internal void OwnResident(IDisposable owner)
    { _residentOwner = owner; MarkAlreadyResident(); }
    long TransferResident(long bytes)
    {
        long moved = Math.Min(bytes, _alreadyResident);
        _alreadyResident -= moved;
        if (moved != 0) _ledger.ObserveReceipt(this);
        return moved;
    }
    internal void MoveWorkspaceTo(MapPreparationReservation destination, long bytes)
    {
        ObjectDisposedException.ThrowIf(_disposed || destination._disposed, this);
        if (_retained || destination._retained || _ledger != destination._ledger || _window != destination._window || bytes < 0 || bytes > _bytes)
            throw new InvalidOperationException("Workspace can move only between live owners in the same preparation view.");
        _bytes -= bytes; destination._bytes = checked(destination._bytes + bytes);
        destination._alreadyResident += TransferResident(bytes);
        if (destination._alreadyResident != 0) _ledger.ObserveReceipt(destination);
    }
    internal Dependency Borrow(MapPreparationReservation product) => new(this, product);
    internal void ReattributeTo(MapPreparationReservation destination)
    {
        ObjectDisposedException.ThrowIf(_disposed || destination._disposed, this);
        if (!_retained || destination._retained || _ledger != destination._ledger)
            throw new InvalidOperationException("Selective export requires retained inventory in the same ledger.");
        var references = _dependencies?.Rebind(destination);
        try { _ledger.Reattribute(_window, destination._window, _bytes); }
        catch { references?.Dispose(); throw; }
        _dependencies?.Dispose(); _dependencies = references;
        _window = destination._window;
    }

    /// <summary>Admits a dependency in the destination view without consuming its earlier owner on failure.</summary>
    internal sealed class Dependency : IDisposable
    {
        readonly MapPreparationReservation _destination, _product;
        readonly MapPreparationReservation? _foreign;
        readonly IDisposable? _reference;
        readonly MapPreparationDependencies? _dependencies;
        bool _absorbed;
        internal Dependency(MapPreparationReservation destination, MapPreparationReservation product, bool retainDependencies = true)
        {
            ObjectDisposedException.ThrowIf(destination._disposed || product._disposed, product);
            if (destination._retained || !product._retained)
                throw new InvalidOperationException("Only retained inventory can be borrowed by workspace.");
            _destination = destination; _product = product;
            try
            {
                if (destination._ledger == product._ledger)
                    _reference = destination._ledger.ReferenceWindow(product._bytes, product._window, null);
                else
                {
                    _foreign = new(destination._ledger, destination._window, false, destination.Admission);
                    _foreign.Reserve(product._bytes);
                }
                if (retainDependencies) _dependencies = product._dependencies?.Rebind(destination, _foreign);
            }
            catch { Dispose(); throw; }
        }
        internal void Absorb()
        {
            if (_absorbed) return;
            if (_foreign is not null)
            {
                _foreign.MoveWorkspaceTo(_destination, _foreign._bytes);
                _dependencies?.MoveTo(_destination._dependencies ??= new());
                // Every destination allocation and borrowing window is admitted before the source retires.
                _product.Dispose();
            }
            else
            {
                _reference?.Dispose();
                _destination.Absorb(_product);
            }
            _absorbed = true;
        }
        public void Dispose() { _reference?.Dispose(); _dependencies?.Dispose(); _foreign?.Dispose(); }
    }
    internal void Absorb(MapPreparationReservation product, bool retainDependencies = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (product._disposed || product.Bytes == 0) return;
        if (_retained || !product._retained)
            throw new InvalidOperationException("Only retained inventory can transfer into workspace.");
        if (_ledger != product._ledger)
        {
            using var dependency = new Dependency(this, product, retainDependencies);
            dependency.Absorb();
            return;
        }
        if (_window != product._window)
        {
            if (retainDependencies) product.ReattributeTo(this);
            else _ledger.Reattribute(product._window, _window, product._bytes);
        }
        long direct = product._bytes;
        _ledger.ReturnToWorkspace(direct);
        _bytes = checked(_bytes + direct); product._bytes = 0;
        _alreadyResident += product.TransferResident(direct);
        if (_alreadyResident != 0) _ledger.ObserveReceipt(this);
        if (retainDependencies) product._dependencies?.MoveTo(_dependencies ??= new());
        else product._dependencies?.Dispose();
        product._dependencies = null;
        _ledger.ReceiptChanged(direct > 0 ? -1 : 0);
    }
    public void Dispose()
    {
        if (_disposed) return;
        Release(_bytes); _dependencies?.Dispose(); _dependencies = null; _disposed = true;
        _residentOwner?.Dispose(); _residentOwner = null;
    }
}
