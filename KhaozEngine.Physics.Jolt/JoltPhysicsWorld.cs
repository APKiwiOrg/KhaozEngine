using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Physics.Geometry;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

internal enum JoltWorkerMode
{
    Single = (int)khaoz_worker_mode.KHAOZ_WORKER_SINGLE,
    Pool = (int)khaoz_worker_mode.KHAOZ_WORKER_POOL,
}

internal readonly record struct JoltWorldOptions(Vector3 Gravity, uint BodyCapacity, uint PairCapacity,
    uint ContactCapacity, uint ScratchCapacity, JoltWorkerMode WorkerMode)
{
    internal static JoltWorldOptions Default { get; } = new(new Vector3(0f, -9.81f, 0f), 4096, 8192, 8192,
        16 * 1024 * 1024, JoltWorkerMode.Single);
}

internal sealed partial class JoltPhysicsWorld : IPhysicsWorld, IPhysicsQueryLeaseSource,
    IPhysicsConcurrentReadSource, IPhysicsStaticMutationSource
{
    private readonly NativeWorldHandle _native;
    private readonly EvidenceReadInterceptor? _evidenceReadInterceptor;

    private readonly JoltWorldGate _gate = new();
    private readonly JoltEvidencePublisher _proofEvidence;
    private readonly JoltFootprintWorkspacePool _footprintWorkspaces = new();
    private bool _disposed;
    private bool _faulted;
    private long _geometryGeneration;
    private long _staticGeneration;
    private TickEvidence _evidence;
    private TickReadback _completedReadback = new();
    private TickReadback _pendingReadback = new();

    private readonly record struct TickEvidence(ulong Tick, ReadOnlyMemory<khaoz_body_record> Bodies,
        ReadOnlyMemory<khaoz_contact_record> Contacts);

    private sealed class TickReadback
    {
        internal khaoz_body_record[] Bodies = [];
        internal khaoz_contact_record[] Contacts = [];

        internal void Reserve(int bodyCount, int contactCount)
        {
            if (Bodies.Length < bodyCount) Bodies = new khaoz_body_record[bodyCount];
            if (Contacts.Length < contactCount) Contacts = new khaoz_contact_record[contactCount];
        }
    }

    private JoltPhysicsWorld(NativeWorldHandle native, EvidenceReadInterceptor? evidenceReadInterceptor)
    {
        _native = native;
        _evidenceReadInterceptor = evidenceReadInterceptor;
        _proofEvidence = new(this);
    }

    internal Dictionary<int, khaoz_installed_shape> InstalledStatics => _statics;

    internal khaoz_geometry_manifest[] CopyShapeManifest(ulong shape)
    {
        try
        {
            return CopyShapeGeometry<khaoz_geometry_manifest>(shape, khaoz_geometry_kind.KHAOZ_GEOMETRY_MANIFEST);
        }
        catch (PhysicsWorldException ex) when (ex.Reason == PhysicsWorldFailureReason.Unsupported)
        {
            return [];
        }
    }

    internal static unsafe JoltPhysicsWorld Create(in JoltWorldOptions options,
        EvidenceReadInterceptor? evidenceReadInterceptor = null)
    {
        NativeWorldHandle native = NativeWorldHandle.Create(new khaoz_world_desc
        {
            byte_size = (uint)sizeof(khaoz_world_desc),
            abi_version = KhaozNative.KHAOZ_NATIVE_ABI_VERSION,
            gravity = PhysicsBatch.Vector(options.Gravity),
            body_capacity = options.BodyCapacity,
            pair_capacity = options.PairCapacity,
            contact_capacity = options.ContactCapacity,
            scratch_capacity = options.ScratchCapacity,
            worker_mode = (uint)options.WorkerMode,
        });
        try
        {
            return new JoltPhysicsWorld(native, evidenceReadInterceptor);
        }
        catch
        {
            native.Dispose();
            throw;
        }
    }

    internal ulong CompletedTick
    {
        get
        {
            using var read = _gate.EnterRead();
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _evidence.Tick;
        }
    }

    public long StaticGeometryGeneration
    {
        get
        {
            using var read = _gate.EnterRead();
            RequireLive();
            return _staticGeneration;
        }
    }

    internal ReadOnlyMemory<khaoz_body_record> ReadCompletedBodies()
    {
        using var read = _gate.EnterRead();
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _evidence.Bodies.ToArray();
    }

    internal ReadOnlyMemory<khaoz_contact_record> ReadCompletedContacts()
    {
        using var read = _gate.EnterRead();
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _evidence.Contacts.ToArray();
    }

    internal ReadOnlyMemory<khaoz_leaf_bounds> ReadCompletedLeafBounds()
    {
        using var read = _gate.EnterRead();
        ObjectDisposedException.ThrowIf(_disposed, this);
        return CopyTick<khaoz_leaf_bounds>(_evidence.Tick,
            (khaoz_record_kind)khaoz_leaf_record_kind.KHAOZ_RECORD_LEAF_BOUNDS);
    }

    public void Step(float dt) => StepCore(dt, 4, default, default, 0, default);

    internal void StepCloth(ReadOnlySpan<WearableClothSession> sessions, ReadOnlySpan<WearableClothFrame> frames,
        int tick, Span<WearableClothStatus> outcomes) => StepCore(1f / WearableClothSession.TickHz, 1,
            sessions, frames, tick, outcomes);

    private unsafe void StepCore(float dt, uint collisionSteps, ReadOnlySpan<WearableClothSession> sessions,
        ReadOnlySpan<WearableClothFrame> frames, int tick, Span<WearableClothStatus> outcomes)
    {
        using var write = _gate.EnterWrite();
        RequireLive();
        if (!float.IsFinite(dt) || dt <= 0)
            throw new ArgumentOutOfRangeException(nameof(dt), dt, "The timestep must be finite and positive.");

        long generation = checked(_geometryGeneration + 1);
        ulong pending = 0;
#if KHAOZ_MANAGED_COST_PROBES
        int status;
        using (sessions.IsEmpty ? default : ClothPhaseTrace.Enter(ClothPhase.Unattributed))
            status = _native.Prepare(dt, collisionSteps, &pending);
#else
        int status = _native.Prepare(dt, collisionSteps, &pending);
#endif
        if (status != 0)
        {
            RefreshFaultState();
            PhysicsBatch.Check(status);
        }

        ulong completed = 0;
        try
        {
            var bodies = CopyTick(pending, khaoz_record_kind.KHAOZ_RECORD_BODY, ref _pendingReadback.Bodies);
            var contacts = CopyTick(pending, khaoz_record_kind.KHAOZ_RECORD_CONTACT, ref _pendingReadback.Contacts);
#if KHAOZ_MANAGED_COST_PROBES
            long proofStart = JoltCostScope.Mark();
            long priorCopies = JoltCostScope.CopyTicks;
#endif
            if (!_proofEvidence.TryStage(pending, generation, out var staged))
                throw new PhysicsEvidencePublicationException(pending, generation);
#if KHAOZ_MANAGED_COST_PROBES
            JoltCostScope.Published(proofStart, priorCopies);
#endif
            _completedReadback.Reserve(bodies.Length, contacts.Length);
            var evidence = new TickEvidence(pending, bodies, contacts);
            if (!sessions.IsEmpty)
            {
                var supports = CopyTick<khaoz_leaf_bounds>(pending,
                    (khaoz_record_kind)khaoz_leaf_record_kind.KHAOZ_RECORD_LEAF_BOUNDS);
                for (int i = 0; i < sessions.Length; i++)
                {
                    var outcome = sessions[i].ReadTick(frames[i].Ticks.Span[tick], supports);
                    if (outcomes[i].Reason == WearableClothRefusal.None)
                        outcomes[i] = outcome;
                }
            }
            PhysicsBatch.Check(_native.Publish(pending, true, &completed));
#if KHAOZ_MANAGED_COST_PROBES
            proofStart = JoltCostScope.Mark();
            priorCopies = JoltCostScope.CopyTicks;
#endif
            _proofEvidence.Published(generation, staged);
            _evidence = evidence;
            (_completedReadback, _pendingReadback) = (_pendingReadback, _completedReadback);
            _geometryGeneration = generation;
#if KHAOZ_MANAGED_COST_PROBES
            JoltCostScope.Published(proofStart, priorCopies);
#endif
        }
        catch
        {
            _native.Publish(pending, false, &completed);
            _faulted = true;
            throw;
        }
    }

    private unsafe void RefreshFaultState()
    {
        ulong completed = 0;
        _faulted = _native.Publish(0, false, &completed) == (int)khaoz_status_code.KHAOZ_ERROR_FAULTED;
    }

    private void RequireLive()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_faulted)
            PhysicsBatch.Check((int)khaoz_status_code.KHAOZ_ERROR_FAULTED);
    }

    public void Dispose()
    {
        using var write = _gate.EnterWrite();
        if (_disposed)
            return;
        _disposed = true;
        _footprintWorkspaces.Dispose();
        _native.Dispose();
        _statics.Clear();
        _dynamics.Clear();
        _constraints.Clear();
        _evidence = default;
        _completedReadback.Bodies = _pendingReadback.Bodies = [];
        _completedReadback.Contacts = _pendingReadback.Contacts = [];
        _proofEvidence.Clear();
    }
}
