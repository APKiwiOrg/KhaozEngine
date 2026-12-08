using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Physics.Jolt;

internal sealed class JoltWorldGate
{
    private static readonly string[] Required =
    [
        nameof(khaoz_physics_world_create), nameof(khaoz_physics_world_destroy), nameof(khaoz_physics_apply),
        nameof(khaoz_physics_step_prepare), nameof(khaoz_physics_publish), nameof(khaoz_physics_read),
        nameof(khaoz_physics_install_shape), nameof(khaoz_physics_shape_geometry), nameof(khaoz_physics_query),
        nameof(khaoz_physics_install_dynamic), nameof(khaoz_physics_read_dynamic), nameof(khaoz_physics_rebase),
        nameof(khaoz_physics_rebase_readback), nameof(khaoz_physics_preview_rebase),
        nameof(khaoz_physics_checkpoint_read), nameof(khaoz_physics_checkpoint_restore),
        nameof(khaoz_physics_checkpoint_failure), nameof(khaoz_physics_checkpoint_rebind),
        nameof(khaoz_physics_checkpoint_validate_body), nameof(khaoz_physics_checkpoint_shape),
        nameof(khaoz_physics_trace_settings),
    ];

    internal static unsafe NativeWorldHandle CreateNative(khaoz_world_desc descriptor,
        JoltPhysicsWorld.EvidenceReadInterceptor? evidenceReadInterceptor)
    {
        RequireNative();
        var native = NativeWorldHandle.Create(descriptor);
        try
        {
            khaoz_rebase_evidence preview = new() { origin = new() { x = 1 } };
            if (Supports(khaoz_leaf_record_kind.KHAOZ_RECORD_LEAF_EVIDENCE, null) &&
                Supports(khaoz_leaf_record_kind.KHAOZ_RECORD_LIVE_LEAF_EVIDENCE, null) &&
                Supports(khaoz_leaf_record_kind.KHAOZ_RECORD_REBASE_LEAF_EVIDENCE, &preview) &&
                SupportsOrigin())
                return native;

            var probe = NativeLibraryGate.Probe();
            throw new PhysicsBackendUnavailableException(PhysicsBackendUnavailableReason.MissingEvidenceRecords,
                probe.RuntimeIdentifier, probe.ExpectedAbi, probe.ActualAbi);
        }
        catch
        {
            native.Dispose();
            throw;
        }

        bool Supports(khaoz_leaf_record_kind kind, void* request)
        {
            khaoz_counts counts = default;
            int status = native.Read(0, (khaoz_record_kind)kind, request, 0, &counts);
            if (evidenceReadInterceptor is not null)
                status = evidenceReadInterceptor(false, (uint)kind, null, status, ref counts);
            return status == 0 && counts.written == 0 && counts.required == 0;
        }

        // Checkpoint restore reads the native origin, which an older library of the same ABI cannot supply.
        bool SupportsOrigin()
        {
            khaoz_vec3 origin = new() { x = float.NaN, y = float.NaN, z = float.NaN };
            khaoz_counts counts = default;
            int status = native.Read(0, khaoz_record_kind.KHAOZ_RECORD_LIVE_ORIGIN, &origin, 1, &counts);
            if (evidenceReadInterceptor is not null)
                status = evidenceReadInterceptor(false, (uint)khaoz_record_kind.KHAOZ_RECORD_LIVE_ORIGIN, &origin,
                    status, ref counts);
            return status == 0 && counts.written == 1 && counts.required == 1 &&
                origin.x == 0 && origin.y == 0 && origin.z == 0;
        }
    }

    internal static void RequireNative()
    {
        try
        {
            nint library = NativeLibraryGate.Require();
            foreach (string symbol in Required)
                if (!NativeLibrary.TryGetExport(library, symbol, out _))
                    throw new NativeLibraryUnavailableException(
                        NativeLibraryGate.Probe() with { Status = NativeProbeStatus.MissingExport });

        }
        catch (NativeLibraryUnavailableException error)
        {
            var reason = error.Reason switch
            {
                NativeProbeStatus.UnsupportedRid => PhysicsBackendUnavailableReason.UnsupportedRid,
                NativeProbeStatus.LoadFailed => PhysicsBackendUnavailableReason.LoadFailed,
                NativeProbeStatus.MissingExport => PhysicsBackendUnavailableReason.MissingExport,
                NativeProbeStatus.AbiMismatch => PhysicsBackendUnavailableReason.AbiMismatch,
                _ => throw new InvalidOperationException("Unexpected native runtime probe status.", error),
            };
            throw new PhysicsBackendUnavailableException(reason, error.RuntimeIdentifier,
                error.ExpectedAbi, error.ActualAbi, error);
        }
    }

    internal sealed class Holder
    {
        internal int Reads;
        internal int Writes;
        internal bool QueryLease;
        internal bool MutationLease;
        internal IPhysicsBorrowedQueryLeaseState? TransientLease;
    }

    private readonly object _sync = new();
    private readonly ThreadLocal<Holder> _holders = new(static () => new Holder());
    private readonly HashSet<long> _abandoned = [];
    private long _nextTicket;
    private long _servingTicket;
    private int _readers;
    private bool _writer;

    internal Action? QueuedReaderObserverForTests { get; set; }

    internal Interval EnterRead(bool explicitLease = false)
    {
        Holder holder = _holders.Value!;
        if (explicitLease && (holder.QueryLease || holder.Writes > 0))
            throw new InvalidOperationException("A query lease cannot start inside another lease or a mutation.");

        if (holder.Reads == 0 && holder.Writes == 0)
        {
            lock (_sync)
            {
                if (_nextTicket != _servingTicket)
                {
                    // The observer only signals while the queue state is protected.
                    QueuedReaderObserverForTests?.Invoke();
                    do
                    {
                        Monitor.Wait(_sync);
                    }
                    while (_nextTicket != _servingTicket);
                }
                _readers++;
            }
        }
        holder.Reads++;
        if (explicitLease)
            holder.QueryLease = true;
        return new(this, holder, write: false, explicitLease);
    }

    internal Interval EnterWrite(bool explicitLease = false)
    {
        Holder holder = _holders.Value!;
        if (holder.Reads > 0)
            throw new InvalidOperationException("A physics read interval cannot mutate its world.");
        if (explicitLease && holder.Writes > 0)
            throw new InvalidOperationException("A static mutation lease cannot start inside another mutation.");

        if (holder.Writes == 0)
        {
            lock (_sync)
            {
                long ticket = _nextTicket++;
                Monitor.PulseAll(_sync);
                try
                {
                    while (ticket != _servingTicket || _readers > 0)
                        Monitor.Wait(_sync);
                }
                catch
                {
                    if (ticket == _servingTicket)
                        AdvanceTicket();
                    else
                        _abandoned.Add(ticket);
                    throw;
                }

                _writer = true;
            }
        }
        holder.Writes++;
        if (explicitLease)
            holder.MutationLease = true;
        return new(this, holder, write: true, explicitLease);
    }

    private void ExitRead(Holder holder)
    {
        if (--holder.Reads != 0 || holder.Writes != 0)
            return;

        lock (_sync)
        {
            if (--_readers == 0)
                Monitor.PulseAll(_sync);
        }
    }

    private void ExitWrite(Holder holder)
    {
        if (--holder.Writes != 0)
            return;

        lock (_sync)
        {
            _writer = false;
            AdvanceTicket();
        }
    }

    private void AdvanceTicket()
    {
        _servingTicket++;
        while (_abandoned.Remove(_servingTicket))
            _servingTicket++;
        Monitor.PulseAll(_sync);
    }

    internal bool WaitForQueuedWriter(TimeSpan timeout)
    {
        long start = Stopwatch.GetTimestamp();
        lock (_sync)
        {
            while (_nextTicket - _servingTicket == (_writer ? 1 : 0) + _abandoned.Count)
            {
                TimeSpan left = timeout - Stopwatch.GetElapsedTime(start);
                if (left <= TimeSpan.Zero || !Monitor.Wait(_sync, left))
                    return false;
            }
            return true;
        }
    }

    internal readonly struct Interval(JoltWorldGate gate, Holder holder, bool write, bool explicitLease) : IDisposable
    {
        internal Holder ThreadHolder => holder;

        internal bool IsHeld => write ? holder.MutationLease : holder.QueryLease;

        public void Dispose()
        {
            if (write)
            {
                if (explicitLease)
                    holder.MutationLease = false;
                gate.ExitWrite(holder);
            }
            else
            {
                if (explicitLease)
                    holder.QueryLease = false;
                gate.ExitRead(holder);
            }
        }
    }
}
