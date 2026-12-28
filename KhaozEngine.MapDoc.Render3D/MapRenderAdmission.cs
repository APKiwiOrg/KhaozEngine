using KhaozEngine.Diagnostics;
using DemandDiagnostics = KhaozEngine.Diagnostics.CapacityDemandDiagnostics;
using System;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Render3D;

namespace KhaozEngine.MapDoc.Render3D;

/// <summary>One aggregate allowance. Accepted, pending and retiring allocations never earn speculative credit.</summary>
public sealed class MapRenderAdmission
{
    readonly object _gate = new();
    readonly MapRenderBudgets _budgets;
    long _inFlightCpu, _inFlightStaging, _retiringUploads;
    internal bool HasRetiringUploads { get { lock (_gate) return _retiringUploads != 0; } }
    internal MapRenderLifetime Lifetime { get; }
    public long CpuBytes => Lifetime.CpuBytes;
    public long GpuBytes => Lifetime.GpuBytes;
    internal long AvailableCpuBytes { get { lock (_gate) return _budgets.MaxResidentCpuBytes - CpuBytes; } }
    public MapRenderAdmission(MapRenderBudgets budgets) : this(budgets, new()) { }
    internal MapRenderAdmission(MapRenderBudgets budgets, MapRenderLifetime lifetime)
    { ArgumentNullException.ThrowIfNull(budgets); budgets.Validate(); _budgets = budgets; Lifetime = lifetime; }
    public MapUploadReservation? TryReserve(SceneUploadDemand demand) => TryReserve(demand, out _);
    public MapUploadReservation? TryReserve(SceneUploadDemand demand, out MapSceneCapacity? capacity) =>
        TryReserve(demand, out capacity, null);

    internal MapUploadReservation? TryReserve(SceneUploadDemand demand, out MapSceneCapacity? capacity,
        MapRenderBuildProgress? progress)
    {
        using var demandScope = DemandDiagnostics.Enter(this, "MapRenderAdmission.TryReserve");
        ArgumentNullException.ThrowIfNull(demand);
        if (string.IsNullOrEmpty(demand.InputDigest) || demand.OwnedGpuBytes < 0 || demand.PeakStagingGpuBytes < 0 ||
            demand.PeakCpuBytes < 0 || demand.MaxRetiredGpuBytes < 0 || demand.MaxRetiredGpuBytes > demand.OwnedGpuBytes || demand.TransferBytes < 0 ||
            demand.Capacity.RetainedCpuBytes < 0 || demand.Capacity.RetainedCpuBytes > demand.PeakCpuBytes)
            throw new ArgumentException("Invalid renderer upload demand.", nameof(demand));
        lock (_gate)
        {
            capacity = null;
            long available = _budgets.MaxResidentGpuBytes - GpuBytes;
            if (DemandDiagnostics.Check(this, "MapRenderAdmission.MaxResidentGpuBytes.1", "MaxResidentGpuBytes", GpuBytes, (decimal)demand.OwnedGpuBytes + demand.PeakStagingGpuBytes, _budgets.MaxResidentGpuBytes, demand.OwnedGpuBytes > available || demand.PeakStagingGpuBytes > available - demand.OwnedGpuBytes, CapacityDemandLifetime.Transient, allowanceSource: _budgets))
                capacity = new(nameof(MapRenderBudgets.MaxResidentGpuBytes), (decimal)GpuBytes + demand.OwnedGpuBytes + demand.PeakStagingGpuBytes, _budgets.MaxResidentGpuBytes);
            else if (DemandDiagnostics.Check(this, "MapRenderAdmission.MaxResidentCpuBytes.1", "MaxResidentCpuBytes", CpuBytes, demand.PeakCpuBytes, _budgets.MaxResidentCpuBytes, demand.PeakCpuBytes > _budgets.MaxResidentCpuBytes - CpuBytes, CapacityDemandLifetime.Transient, allowanceSource: _budgets))
                capacity = new(nameof(MapRenderBudgets.MaxResidentCpuBytes), (decimal)CpuBytes + demand.PeakCpuBytes, _budgets.MaxResidentCpuBytes);
            else if (DemandDiagnostics.Check(this, "MapRenderAdmission.MaxInFlightUploadCpuBytes.1", "MaxInFlightUploadCpuBytes", _inFlightCpu, demand.PeakCpuBytes, _budgets.MaxInFlightUploadCpuBytes, demand.PeakCpuBytes > _budgets.MaxInFlightUploadCpuBytes - _inFlightCpu, CapacityDemandLifetime.Transient, allowanceSource: _budgets))
                capacity = new(nameof(MapRenderBudgets.MaxInFlightUploadCpuBytes), (decimal)_inFlightCpu + demand.PeakCpuBytes, _budgets.MaxInFlightUploadCpuBytes);
            else if (DemandDiagnostics.Check(this, "MapRenderAdmission.MaxInFlightUploadStagingGpuBytes.1", "MaxInFlightUploadStagingGpuBytes", _inFlightStaging, demand.PeakStagingGpuBytes, _budgets.MaxInFlightUploadStagingGpuBytes, demand.PeakStagingGpuBytes > _budgets.MaxInFlightUploadStagingGpuBytes - _inFlightStaging, CapacityDemandLifetime.Transient, allowanceSource: _budgets))
                capacity = new(nameof(MapRenderBudgets.MaxInFlightUploadStagingGpuBytes), (decimal)_inFlightStaging + demand.PeakStagingGpuBytes, _budgets.MaxInFlightUploadStagingGpuBytes);
            if (capacity is not null) return null;
            long gpu = demand.OwnedGpuBytes + demand.PeakStagingGpuBytes;
            _inFlightCpu += demand.PeakCpuBytes; _inFlightStaging += demand.PeakStagingGpuBytes;
            progress?.Upload(_inFlightCpu);
            Lifetime.Gpu(gpu); Lifetime.Cpu(demand.PeakCpuBytes);
            return new(this, demand, gpu);
        }
    }
    internal CpuLease? TryReserveCpu(long bytes) => TryReserveCpu(bytes, out _);
    internal CpuLease? TryReserveCpu(long bytes, out MapSceneCapacity? capacity, bool reportRefusal = true)
    {
        lock (_gate)
        {
            if (bytes < 0) throw new ArgumentOutOfRangeException(nameof(bytes));
            capacity = null;
            long current = CpuBytes;
            bool refused = bytes > _budgets.MaxResidentCpuBytes - current;
            if (refused && !reportRefusal) return null;
            if (DemandDiagnostics.Check(this, "MapRenderAdmission.MaxResidentCpuBytes.2", "MaxResidentCpuBytes", current, bytes, _budgets.MaxResidentCpuBytes, refused, CapacityDemandLifetime.Transient, allowanceSource: _budgets))
            { capacity = new(nameof(MapRenderBudgets.MaxResidentCpuBytes), (decimal)current + bytes, _budgets.MaxResidentCpuBytes); return null; }
            Lifetime.Cpu(bytes); return new(this, bytes);
        }
    }
    internal CpuLease ReserveCpu(long bytes)
    {
        var lease = TryReserveCpu(bytes, out var capacity);
        return lease ?? throw new MapSceneCapacityException(capacity!.LimitName, capacity.Requested, capacity.Allowance);
    }
    internal CpuLease CreateBuildLease() => new(this, 0);
    internal void RetirementStarted() { lock (_gate) _retiringUploads++; }
    internal void ReleaseUpload(long cpu, long gpu, bool claimed, long inFlightCpu = 0, long inFlightStaging = 0, bool retiring = false)
    {
        lock (_gate)
        {
            _inFlightCpu -= inFlightCpu; _inFlightStaging -= inFlightStaging;
            if (retiring) _retiringUploads--;
            Lifetime.Cpu(-cpu); Lifetime.Gpu(-gpu); if (claimed) Lifetime.Released();
        }
    }
    internal sealed class CpuLease : IDisposable
    {
        sealed class Shared(MapRenderAdmission owner, long bytes)
        {
            internal readonly object Gate = new();
            internal MapRenderAdmission Owner => owner;
            internal long Bytes = bytes;
            internal int Owners = 1;
        }
        readonly Shared _shared;
        bool _disposed;
        internal CpuLease(MapRenderAdmission owner, long bytes) => _shared = new(owner, bytes);
        CpuLease(Shared shared) => _shared = shared;
        internal long Bytes { get { lock (_shared.Gate) { ObjectDisposedException.ThrowIf(_disposed, this); return _shared.Bytes; } } }
        internal int OwnerCount { get { lock (_shared.Gate) return _shared.Owners; } }
        internal CpuLease Retain()
        {
            lock (_shared.Gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                checked { _shared.Owners++; }
                return new(_shared);
            }
        }
        internal CpuLease? TryRetainLive()
        {
            lock (_shared.Gate)
            {
                if (_shared.Owners == 0) return null;
                checked { _shared.Owners++; }
                return new(_shared);
            }
        }
        internal CpuLease Split(long value)
        {
            lock (_shared.Gate)
            {
                RequireExclusive();
                if (value < 0 || value > _shared.Bytes) throw new ArgumentOutOfRangeException(nameof(value));
                _shared.Bytes -= value; return new(_shared.Owner, value);
            }
        }
        internal void ReduceTo(long value)
        {
            lock (_shared.Gate)
            {
                RequireExclusive();
                if (value < 0 || value > _shared.Bytes) throw new ArgumentOutOfRangeException(nameof(value));
                _shared.Owner.Lifetime.Cpu(value - _shared.Bytes); _shared.Bytes = value;
            }
        }
        internal bool TryGrow(long required, long preferred, bool reportRefusal, out MapSceneCapacity? capacity)
        {
            var owner = _shared.Owner;
            lock (owner._gate)
            lock (_shared.Gate)
            {
                RequireExclusive();
                capacity = null;
                if (required <= _shared.Bytes) return true;
                long current = owner.CpuBytes;
                long allowance = owner._budgets.MaxResidentCpuBytes;
                long needed = required - _shared.Bytes;
                long available = allowance - current;
                bool refused = needed > available;
                long growth = preferred - _shared.Bytes <= available ? preferred - _shared.Bytes : needed;
                if (!refused || reportRefusal)
                    DemandDiagnostics.Check(owner, "MapRenderAdmission.BuildCpu", nameof(MapRenderBudgets.MaxResidentCpuBytes),
                        current, refused ? needed : growth, allowance, refused, CapacityDemandLifetime.Transient, allowanceSource: owner._budgets);
                if (refused)
                {
                    if (reportRefusal) capacity = new(nameof(MapRenderBudgets.MaxResidentCpuBytes), (decimal)current + needed, allowance);
                    return false;
                }
                owner.Lifetime.Cpu(growth);
                _shared.Bytes += growth;
                return true;
            }
        }
        void RequireExclusive()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_shared.Owners != 1) throw new InvalidOperationException("A retained CPU charge cannot be resized.");
        }
        public void Dispose()
        {
            lock (_shared.Gate)
            {
                if (_disposed) return; _disposed = true;
                if (--_shared.Owners == 0) _shared.Owner.Lifetime.Cpu(-_shared.Bytes);
            }
        }
    }
}
