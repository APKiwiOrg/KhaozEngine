using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Physics.Geometry;

namespace KhaozEngine.Physics.Jolt;

public enum JoltWorkerMode
{
    Single = (int)khaoz_worker_mode.KHAOZ_WORKER_SINGLE,
    Pool = (int)khaoz_worker_mode.KHAOZ_WORKER_POOL,
}

public readonly record struct JoltWorldOptions(Vector3 Gravity, uint BodyCapacity, uint PairCapacity,
    uint ContactCapacity, uint ScratchCapacity, JoltWorkerMode WorkerMode)
{
    public static JoltWorldOptions Default { get; } = new(new Vector3(0f, -9.81f, 0f), 65_536, 8192, 8192,
        16 * 1024 * 1024, JoltWorkerMode.Single);
}

public sealed partial class JoltPhysicsWorld : IPhysicsWorld, IDisposable, IPhysicsQueryLeaseSource,
    IPhysicsConcurrentReadSource, IPhysicsStaticMutationSource
{
    private readonly NativeWorldHandle _native;
    private readonly EvidenceReadInterceptor? _evidenceReadInterceptor;
    private readonly JoltEvidencePublisher _proofEvidence;
    private readonly JoltFootprintWorkspacePool _footprintWorkspaces = new();
    private readonly JoltContactWorkspacePool _contactWorkspaces = new();
    private readonly JoltProofWorkspacePool<CapsuleSweepProofScratch> _sweepWorkspaces = new(static () => new());
    private readonly JoltProofWorkspacePool<CapsuleFeatureWorkspace> _featureWorkspaces = new(static () => new());
    private readonly JoltProofWorkspacePool<JoltNeighborhoodWorkspace> _neighborhoodWorkspaces = new(static () => new());
    private readonly JoltProofWorkspacePool<JoltStaticEvidence> _evidenceWorkspaces = new(static () => new());

    private readonly JoltWorldGate _gate = new();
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

    internal ulong NativeTokenForTests => _native.Token;

    public static JoltPhysicsWorld Create(JoltWorldOptions options) => Create(options, null);

    internal static unsafe JoltPhysicsWorld Create(JoltWorldOptions options, EvidenceReadInterceptor? evidenceReadInterceptor)
    {
        NativeWorldHandle native = JoltWorldGate.CreateNative(new khaoz_world_desc
        {
            byte_size = (uint)sizeof(khaoz_world_desc),
            abi_version = KhaozNative.KHAOZ_NATIVE_ABI_VERSION,
            gravity = PhysicsBatch.Vector(options.Gravity),
            body_capacity = options.BodyCapacity,
            pair_capacity = options.PairCapacity,
            contact_capacity = options.ContactCapacity,
            scratch_capacity = options.ScratchCapacity,
            worker_mode = (uint)options.WorkerMode,
        }, evidenceReadInterceptor);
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
        khaoz_leaf_bounds[] records = [];
        return CopyTick(_evidence.Tick, (khaoz_record_kind)khaoz_leaf_record_kind.KHAOZ_RECORD_LEAF_BOUNDS, ref records);
    }

    public unsafe void Step(float dt)
    {
        using var write = _gate.EnterWrite();
        RequireLive();
        if (!float.IsFinite(dt) || dt <= 0)
            throw new ArgumentOutOfRangeException(nameof(dt), dt, "The timestep must be finite and positive.");

        long generation = checked(_geometryGeneration + 1);
        ulong pending = 0;
        int status = _native.Prepare(dt, 4, &pending);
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
            if (!_proofEvidence.TryStage(pending, generation, out var staged))
                throw new PhysicsEvidencePublicationException(pending, generation);
            _completedReadback.Reserve(bodies.Length, contacts.Length);
            PhysicsBatch.Check(_native.Publish(pending, true, &completed));
            _proofEvidence.Published(generation, staged);
            (_completedReadback, _pendingReadback) = (_pendingReadback, _completedReadback);
            _evidence = new TickEvidence(completed, bodies, contacts);
            _geometryGeneration = generation;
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
        _native.Dispose();
        _proofEvidence.Clear();
        _footprintWorkspaces.Dispose();
        _contactWorkspaces.Dispose();
        _sweepWorkspaces.Dispose();
        _featureWorkspaces.Dispose();
        _neighborhoodWorkspaces.Dispose();
        _evidenceWorkspaces.Dispose();
        _statics.Clear();
        _dynamics.Clear();
        _constraints.Clear();
        _evidence = default;
        _completedReadback.Bodies = _pendingReadback.Bodies = [];
        _completedReadback.Contacts = _pendingReadback.Contacts = [];
    }
}
