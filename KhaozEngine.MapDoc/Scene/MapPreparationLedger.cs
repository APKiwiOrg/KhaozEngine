using System;
using System.Collections.Generic;

namespace KhaozEngine.MapDoc.Scene;

/// <summary>Before-work admission of live modeled capacity, independent of garbage collection.</summary>
internal sealed partial class MapPreparationLedger(long allowance, string limitName, object? source = null)
{
    Window? _window;
    OptionalWorkspace? _optional;
    PeakObservation? _observation;
    long _external;
    readonly Dictionary<object, MapPreparationReservation> _legacy = new();
    long _workspaceBytes;
    internal long WorkspaceBytes => checked(_workspaceBytes + (_optional?.Bytes ?? 0));
    internal long RetainedBytes { get; private set; }
    internal long PeakBytes { get; private set; }
    internal Action<long>? PeakChanged { get; set; }
    internal long Allowance => allowance;
    internal long OptionalEvictions { get; private set; }
    void Observe()
    {
        long live = checked(WorkspaceBytes + RetainedBytes + _external);
        if (_workspaceObservers != 0) _workspacePeak = Math.Max(_workspacePeak, RequiredBytes);
        if (live > PeakBytes)
        {
            PeakBytes = live;
            PeakChanged?.Invoke(live);
        }
        for (var observer = _observation; observer is not null; observer = observer.Previous)
            observer.Sample(live);
    }
    internal int RetainedReceipts { get; private set; }
    internal Action? Changed { get; set; }
    internal void ReceiptChanged(int delta) { RetainedReceipts = checked(RetainedReceipts + delta); Changed?.Invoke(); }
    internal void Notify() => Changed?.Invoke();
    internal object WindowIdentity => (object?)_window ?? this;
    internal IDisposable? ReferenceWindow(long bytes, object? origin, ICollection<object>? references)
    {
        if (_window is null) return null;
        var covered = new HashSet<object>(ReferenceEqualityComparer.Instance);
        Cover(origin);
        foreach (var reference in references ?? []) Cover(reference);
        return _window.Reference(bytes, covered);
        void Cover(object? key)
        { for (var view = key as Window; view is not null; view = view.Parent) covered.Add(view); }
    }
    // Required preflights can use the bytes held by the revocable workspace.
    internal long Remaining
    {
        get
        {
            long remaining = allowance - RequiredBytes;
            for (var view = _window; view is not null; view = view.Parent)
                remaining = Math.Min(remaining, view.Remaining);
            return remaining;
        }
    }
    internal OptionalWorkspace? Optional(Action discard)
    {
        if (_optional is not null) return null;
        return _optional = new(this, _window, discard);
    }

    void MakeRoom(decimal bytes) => MakeRoom(bytes, _window);

    void MakeRoom(decimal bytes, Window? start, Window? stop = null, bool chargeRoot = true)
    {
        if (bytes <= 0 || _optional is not { Bytes: > 0 } store || FitsWithoutEviction(bytes, start, stop, chargeRoot)) return;
        store.DropPaint();
        if (FitsWithoutEviction(bytes, start, stop, chargeRoot)) return;
        store.DropCells();
        if (!FitsWithoutEviction(bytes, start, stop, chargeRoot)) store.Dispose();
    }

    bool FitsWithoutEviction(decimal bytes, Window? start, Window? stop = null, bool chargeRoot = true)
    {
        if (chargeRoot && bytes > allowance - WorkspaceBytes - RetainedBytes - _external) return false;
        for (var view = start; view != stop; view = view!.Parent)
            if (bytes > view!.Allowance - view.Total) return false;
        return true;
    }

    internal sealed class OptionalWorkspace(MapPreparationLedger ledger, Window? window, Action discardMembership) : IDisposable
    {
        PaintWorkspace? _paint;
        long _cellBytes;
        Action? _discardCells;
        bool _cellsReserved;
        internal long Bytes { get; private set; }
        internal bool Active => ReferenceEquals(ledger._optional, this);

        internal bool TryReserve(long bytes)
        {
            if (ledger._workspaceObservers != 0) ledger._optionalRequests++;
            if (!CanReserve(bytes)) return false;
            if (bytes > ledger.Remaining - Bytes) DropPaint();
            if (bytes > ledger.Remaining - Bytes) DropCells();
            if (bytes > ledger.Remaining - Bytes || !ledger.FundOptional(bytes)) return false;
            Reserve(bytes);
            return true;
        }

        internal bool TryReserveCells(long bytes, Action discardCells)
        {
            if (_cellsReserved || !CanReserve(bytes) || bytes > ledger.Remaining - Bytes || !ledger.FundOptional(bytes)) return false;
            _cellsReserved = true;
            _cellBytes = bytes;
            _discardCells = discardCells;
            Reserve(bytes);
            return _discardCells is not null;
        }

        internal PaintWorkspace? BeginPaint(Action discard, bool ownsStore) =>
            _paint is null && CanReserve(0) ? _paint = new(this, discard, ownsStore) : null;

        internal bool ReservePaint(PaintWorkspace paint, long bytes)
        {
            if (ledger._workspaceObservers != 0) ledger._optionalRequests++;
            if (!ReferenceEquals(_paint, paint) || !CanReserve(bytes) ||
                bytes > ledger.Remaining - Bytes || !ledger.FundOptional(bytes)) return false;
            paint.Bytes += bytes;
            Reserve(bytes);
            return true;
        }

        internal bool CanReplayPaint(PaintWorkspace paint, long bytes) =>
            ReferenceEquals(_paint, paint) && CanReserve(bytes) && ledger.CanObservePaintReplay &&
                ledger.FitsWithoutEviction(bytes, window);

        internal void ReleasePaint(PaintWorkspace paint)
        {
            if (ReferenceEquals(_paint, paint)) DropPaint();
        }

        internal void DropPaint(bool releaseStore = true)
        {
            if (_paint is not { } paint) return;
            _paint = null;
            paint.Discard();
            if (paint.Bytes != 0)
            {
                ledger.OptionalEvictions++;
                Release(paint.Bytes);
            }
            if (releaseStore && paint.OwnsStore && Bytes == 0 && Active) ledger._optional = null;
        }

        bool CanReserve(long bytes) => bytes >= 0 && Active && ReferenceEquals(ledger._window, window);

        void Reserve(long bytes)
        {
            Bytes += bytes;
            Adjust(window, bytes);
            ledger.Observe();
            ledger.ObserveResidentAllocation();
            ledger.Notify();
        }

        internal void DropCells()
        {
            if (_discardCells is not { } drop) return;
            long bytes = _cellBytes;
            _discardCells = null;
            _cellBytes = 0;
            ledger.OptionalEvictions++;
            drop();
            Release(bytes);
        }

        internal void Release(long bytes)
        {
            if (!Active) return;
            Bytes -= bytes;
            Adjust(window, -bytes);
            ledger.Notify();
        }

        internal long Credit(Window view)
        {
            for (var ancestor = window; ancestor is not null; ancestor = ancestor.Parent)
                if (ReferenceEquals(ancestor, view)) return Bytes;
            return 0;
        }
        internal bool OwnedBy(Window view) => ReferenceEquals(window, view);

        public void Dispose()
        {
            if (!Active) return;
            DropPaint(releaseStore: false);
            DropCells();
            ledger.OptionalEvictions++;
            discardMembership();
            Adjust(window, -Bytes);
            Bytes = 0;
            ledger._optional = null;
            ledger.Notify();
        }
    }
    internal MapSceneCapacity Capacity(decimal additional)
    {
        Window? binding = null;
        long remaining = allowance - RequiredBytes;
        for (var view = _window; view is not null; view = view.Parent)
            if (view.Remaining <= remaining) { remaining = view.Remaining; binding = view; }
        return binding is null ? new(limitName, RequiredBytes + additional, allowance)
            : binding.Capacity(additional);
    }
    internal MapPreparationReservation Workspace(MapSceneAdmission admission) => new(this, _window, false, admission);
    internal Window OpenWindow(long bytes, string name, long reused)
    {
        if (bytes < 0 || reused < 0) throw new MapSceneCapacityException(name, reused, checked(bytes + reused));
        return new(this, _window, checked(bytes + reused), name, reused);
    }
    internal void ReserveLegacy(long bytes, MapSceneAdmission admission)
    {
        object key = (object?)_window ?? this;
        if (!_legacy.TryGetValue(key, out var owner)) _legacy.Add(key, owner = new(this, _window, true, admission));
        owner.Reserve(bytes);
    }
    internal void ReleaseLegacy(long bytes)
    {
        object key = (object?)_window ?? this;
        if (!_legacy.TryGetValue(key, out var owner)) throw new ArgumentOutOfRangeException(nameof(bytes));
        owner.Release(bytes);
    }
    internal void Add(Window? view, long bytes, bool retained, bool alreadyResident = false)
    {
        MakeRoom(bytes);
        bool refused = bytes < 0 || bytes > Remaining;
        Request(bytes, bytes, view, null, refused);
        if (refused) throw new MapSceneCapacityException(Capacity(bytes));
        if (!alreadyResident) { FundRequired(bytes); _residentWorkBytes += bytes; }
        if (retained) RetainedBytes += bytes; else _workspaceBytes += bytes;
        Adjust(view, bytes);
        Observe();
        try { if (bytes > 0) AllocationAdmitted?.Invoke(bytes); }
        catch { Remove(view, bytes, retained, alreadyResident ? bytes : 0); throw; }
    }
    internal void Remove(Window? view, long bytes, bool retained, long alreadyResident = 0)
    {
        _residentWorkBytes -= bytes - alreadyResident;
        if (retained) RetainedBytes = checked(RetainedBytes - bytes); else _workspaceBytes = checked(_workspaceBytes - bytes);
        Adjust(view, -bytes);
    }
    internal void Transfer(long bytes)
    { _workspaceBytes -= bytes; RetainedBytes += bytes; }
    internal void ReturnToWorkspace(long bytes)
    { RetainedBytes -= bytes; _workspaceBytes += bytes; }
    internal void Reattribute(Window? source, Window? destination, long bytes)
    {
        Window? binding = null, stop = null;
        for (var view = destination; view is not null; view = view.Parent)
        {
            bool covered = false;
            for (var previous = source; previous is not null; previous = previous.Parent)
                if (previous == view) { covered = true; break; }
            if (covered) { stop = view; break; }
            if (binding is null || view.Remaining < binding.Remaining) binding = view;
        }
        MakeRoom(bytes, destination, stop, chargeRoot: false);
        bool refused = binding is not null && bytes > binding.Remaining;
        Request(0, bytes, destination, stop, refused);
        if (refused) throw new MapSceneCapacityException(binding!.Capacity(bytes));
        // Common ancestors already include this inventory. Only its attribution changes, not root demand.
        Adjust(source, -bytes);
        Adjust(destination, bytes);
        Observe();
    }
    static void Adjust(Window? view, long bytes)
    { for (; view is not null; view = view.Parent) view.Live = checked(view.Live + bytes); }

    internal sealed class Window : IDisposable
    {
        readonly MapPreparationLedger _owner;
        readonly long _allowance, _reused;
        readonly string _name;
        long _external;
        bool _disposed;
        internal Window? Parent { get; }
        internal long Live;
        internal long Ordinal { get; }
        internal long Allowance => _allowance;
        internal string LimitName => _name;
        internal long Reused => _reused;
        internal long Total => checked(_reused + Live);
        internal long RequiredTotal => Total - (_owner._optional?.Credit(this) ?? 0);
        internal long Remaining => _allowance - RequiredTotal;
        internal Window(MapPreparationLedger owner, Window? parent, long allowance, string name, long reused)
        {
            _owner = owner; Parent = parent; _allowance = allowance; _name = name; _reused = reused;
            Ordinal = ++owner._nextWindow;
            owner._window = this;
        }
        internal MapSceneCapacity Capacity(decimal bytes) => new(_name, (decimal)RequiredTotal + bytes, _allowance);
        internal MapSceneCapacity RefuseReference(long bytes, Window start, Window? stop, ICollection<object> covered)
        {
            _owner.Request(0, bytes, start, stop, true, covered);
            return Capacity(bytes);
        }
        internal IDisposable ReferenceOnly(long bytes)
        {
            var covered = new HashSet<object>(ReferenceEqualityComparer.Instance);
            if (Parent is not null) covered.Add(Parent);
            return Reference(bytes, covered);
        }
        internal IDisposable Reference(long bytes, HashSet<object> covered)
        {
            Window? stop = this;
            while (stop is not null && !covered.Contains(stop)) stop = stop.Parent;
            return ReferenceUntil(bytes, stop);
        }
        internal IDisposable ReferenceUntil(long bytes, Window? stop)
        {
            _owner.MakeRoom(bytes, this, stop, chargeRoot: false);
            Window? binding = null;
            for (var view = this; view != stop; view = view!.Parent)
                if (binding is null || view!.Remaining < binding.Remaining) binding = view;
            bool refused = bytes < 0 || binding is not null && bytes > binding.Remaining;
            _owner.Request(0, bytes, this, stop, refused);
            if (refused) throw new MapSceneCapacityException((binding ?? this).Capacity(bytes));
            AdjustReference(this, stop, bytes);
            _owner.Observe();
            return new ReferenceLease(this, stop, bytes);
        }
        static void AdjustReference(Window start, Window? stop, long bytes)
        { for (var view = start; view != stop; view = view!.Parent) view!.Live = checked(view.Live + bytes); }
        sealed class ReferenceLease(Window window, Window? stop, long bytes) : IDisposable
        {
            bool _disposed;
            public void Dispose() { if (_disposed) return; _disposed = true; AdjustReference(window, stop, -bytes); }
        }
        internal void ChargeExternal(long bytes)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _owner.MakeRoom(bytes);
            bool refused = bytes < 0 || bytes > _owner.Remaining;
            _owner.Request(bytes, bytes, this, null, refused);
            if (refused) throw new MapSceneCapacityException(_owner.Capacity(bytes));
            _owner.FundRequired(bytes);
            _owner._residentWorkBytes += bytes;
            _owner._external += bytes; _external += bytes; Adjust(this, bytes);
            _owner.Observe();
            _owner.ObserveResidentAllocation();
            _owner.Notify();
        }
        public void Dispose()
        {
            if (_disposed) return;
            if (_owner._window != this) throw new InvalidOperationException("Preparation windows must close in nesting order.");
            if (_owner._optional is { } store && store.OwnedBy(this)) store.Dispose();
            _disposed = true; _owner._window = Parent;
            _owner._external -= _external; Adjust(this, -_external);
            _owner._residentWorkBytes -= _external;
        }
    }
}
