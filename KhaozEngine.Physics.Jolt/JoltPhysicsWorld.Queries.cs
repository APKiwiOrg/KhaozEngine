using System;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

internal sealed partial class JoltPhysicsWorld : IPhysicsTransientQueryLeaseSource
{
    public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out RayHit hit, QueryFilter filter = default)
        => RaycastCore(origin, direction, maxDistance, out hit, filter, view: null);

    internal bool RaycastCore(Vector3 origin, Vector3 direction, float maxDistance, out RayHit hit, QueryFilter filter,
        JoltQueryView? view)
    {
        var request = new khaoz_query
        {
            kind = (uint)khaoz_query_kind.KHAOZ_QUERY_RAY,
            pose = PhysicsBatch.Pose(Pose.At(origin)),
            direction = PhysicsBatch.Vector(direction),
            max_distance = maxDistance,
        };
        khaoz_query_result result = Query(request, filter, view);
        hit = result.fields == 0 ? default : new RayHit(result.distance, Vector(result.witness), Vector(result.normal),
            StaticIdentity(result));
        return result.fields != 0;
    }

    public bool SweepCapsule(CapsuleShape capsule, Pose pose, Vector3 direction, float maxDistance, out SweepHit hit,
        QueryFilter filter = default)
        => SweepCapsuleCore(capsule, pose, direction, maxDistance, out hit, filter, view: null);

    internal bool SweepCapsuleCore(CapsuleShape capsule, Pose pose, Vector3 direction, float maxDistance,
        out SweepHit hit, QueryFilter filter, JoltQueryView? view)
    {
        using var read = EnterQuery(view);
        ArgumentNullException.ThrowIfNull(capsule);
        var request = new khaoz_query
        {
            kind = (uint)khaoz_query_kind.KHAOZ_QUERY_CAPSULE_SWEEP,
            flags = filter.CullBackFaces ? (uint)khaoz_query_flags.KHAOZ_QUERY_CULL_BACK_FACES : 0,
            pose = PhysicsBatch.Pose(pose),
            direction = PhysicsBatch.Vector(direction),
            max_distance = maxDistance,
            radius = capsule.Radius,
            length = capsule.Length,
        };
        khaoz_query_result result = QueryUnderRead(request, filter, view);
        hit = result.fields == 0 ? default : new SweepHit(result.distance, Vector(result.witness), Vector(result.normal),
            StaticIdentity(result));
        return result.fields != 0;
    }

    public bool ComputePenetration(CapsuleShape capsule, Pose pose, out Vector3 mtv)
        => ComputePenetrationCore(capsule, pose, out mtv, view: null);

    internal bool ComputePenetrationCore(CapsuleShape capsule, Pose pose, out Vector3 mtv, JoltQueryView? view)
    {
        using var read = EnterQuery(view);
        ArgumentNullException.ThrowIfNull(capsule);
        var request = new khaoz_query
        {
            kind = (uint)khaoz_query_kind.KHAOZ_QUERY_CAPSULE_PENETRATION,
            pose = PhysicsBatch.Pose(pose),
            radius = capsule.Radius,
            length = capsule.Length,
        };
        khaoz_query_result result = QueryUnderRead(request, QueryFilter.StaticsOnly, view);
        mtv = result.fields == 0 ? default : Vector(result.normal) * result.distance;
        return result.fields != 0;
    }

    public IPhysicsWorldQueryView CreateQueryViewExcludingStatics(ReadOnlySpan<StaticHandle> excludedStatics)
    {
        using var read = EnterQuery();
        var ids = new ulong[excludedStatics.Length];
        for (int i = 0; i < ids.Length; i++)
        {
            int id = excludedStatics[i].Value;
            if (!_statics.ContainsKey(id))
                throw new ArgumentException($"StaticHandle {id} is not a live static.", nameof(excludedStatics));
            ids[i] = (ulong)id;
        }
        return new JoltQueryView(this, ids);
    }

    internal JoltWorldGate.Interval EnterQuery(JoltQueryView? view = null)
    {
        var interval = _gate.EnterRead();
        try
        {
            RequireLive();
            view?.ThrowIfDisposed();
            return interval;
        }
        catch
        {
            interval.Dispose();
            throw;
        }
    }

    internal void DisposeView(JoltQueryView view)
    {
        using var write = _gate.EnterWrite();
        view.MarkDisposed();
    }

    internal khaoz_query_result ReadFixtureQuery(khaoz_query request) => Query(request, default, view: null);

    private khaoz_query_result Query(khaoz_query request, QueryFilter filter, JoltQueryView? view)
    {
        using var read = EnterQuery(view);
        return QueryUnderRead(request, filter, view);
    }

    private unsafe khaoz_query_result QueryUnderRead(khaoz_query request, QueryFilter filter, JoltQueryView? view)
    {
        ReadOnlySpan<ulong> excluded = view == null ? [] : view.ExcludedIds;
        fixed (ulong* ids = excluded)
        {
            var selection = new khaoz_selection
            {
                excluded_ids = ids,
                excluded_count = (uint)excluded.Length,
                expected_generation = (ulong)_geometryGeneration,
                layer_mask = filter.Layers,
                mobility_mask = filter.Mobility switch
                {
                    QueryMobility.All => 0,
                    QueryMobility.Statics => (uint)khaoz_mobility.KHAOZ_MOBILITY_STATIC,
                    QueryMobility.Dynamics => (uint)(khaoz_mobility.KHAOZ_MOBILITY_KINEMATIC | khaoz_mobility.KHAOZ_MOBILITY_DYNAMIC),
                    _ => throw new ArgumentOutOfRangeException(nameof(filter)),
                },
            };
            khaoz_query_result result = default;
            khaoz_counts counts = default;
            int status = KhaozNative.khaoz_physics_query(_native.Token, &selection, &request, 1, &result, 1, &counts);
            GC.KeepAlive(_native);
            PhysicsBatch.Check(status);
            return result;
        }
    }

    private static StaticHandle? StaticIdentity(khaoz_query_result result) =>
        result.mobility == (uint)khaoz_mobility.KHAOZ_MOBILITY_STATIC ? new StaticHandle(checked((int)result.logical_id)) : null;

    internal static Vector3 Vector(khaoz_vec3 value) => new(value.x, value.y, value.z);

    public IPhysicsQueryLease AcquireQueryReadLease()
    {
        var interval = _gate.EnterRead(explicitLease: true);
        try
        {
            RequireLive();
            return new QueryLease(this, interval);
        }
        catch
        {
            interval.Dispose();
            throw;
        }
    }

    PhysicsBorrowedQueryLease IPhysicsTransientQueryLeaseSource.AcquireTransientQueryLease()
    {
        var interval = _gate.EnterRead(explicitLease: true);
        try
        {
            RequireLive();
            var holder = interval.ThreadHolder;
            var lease = (QueryLease?)holder.TransientLease;
            if (lease is null)
            {
                lease = new QueryLease(this, interval, reusable: true);
                holder.TransientLease = lease;
            }
            else lease.Begin(this, interval);
            return new(lease, lease.Acquisition);
        }
        catch
        {
            interval.Dispose();
            throw;
        }
    }

    public IPhysicsStaticMutationLease AcquireStaticMutationLease()
    {
        var interval = _gate.EnterWrite(explicitLease: true);
        try
        {
            RequireLive();
            return new MutationLease(this, interval);
        }
        catch
        {
            interval.Dispose();
            throw;
        }
    }

    internal bool WaitForQueuedWriter(TimeSpan timeout) => _gate.WaitForQueuedWriter(timeout);

    private abstract class Lease(JoltPhysicsWorld owner, JoltWorldGate.Interval interval, bool reusable = false) : IDisposable
    {
        private readonly int _thread = Environment.CurrentManagedThreadId;
        private JoltWorldGate.Interval _interval = interval;
        private JoltPhysicsWorld? _owner = owner;
        private bool _disposed;

        protected JoltPhysicsWorld Owner => _owner!;
        public IPhysicsWorld SourceWorld => Owner;
        public Vector3 Origin { get; private set; } = owner._origin;

        protected void BeginInterval(JoltPhysicsWorld nextOwner, JoltWorldGate.Interval next)
        {
            _owner = nextOwner;
            _interval = next;
            _disposed = false;
            Origin = nextOwner._origin;
        }

        public void AssertCurrent()
        {
            RequireOwnerThread();
            ObjectDisposedException.ThrowIf(_disposed, this);
            Owner.RequireLive();
            if (!_interval.IsHeld || Owner._origin != Origin || !IsCurrent())
                throw new InvalidOperationException("The physics lease no longer describes its owner.");
        }

        public void Dispose()
        {
            RequireOwnerThread();
            if (_disposed)
                return;
            _disposed = true;
            _interval.Dispose();
            if (reusable)
            {
                _owner = null;
                _interval = default;
            }
        }

        protected void RequireOwnerThread()
        {
            if (Environment.CurrentManagedThreadId != _thread)
                throw new InvalidOperationException("A physics lease belongs to its acquiring thread.");
        }

        protected abstract bool IsCurrent();
    }

    private sealed class QueryLease(JoltPhysicsWorld owner, JoltWorldGate.Interval interval, bool reusable = false)
        : Lease(owner, interval, reusable), IPhysicsQueryLease, IPhysicsBorrowedQueryLeaseState
    {
        public long GeometryGeneration { get; private set; } = owner._geometryGeneration;

        internal long Acquisition { get; private set; } = 1;

        internal void Begin(JoltPhysicsWorld owner, JoltWorldGate.Interval interval)
        {
            Acquisition = checked(Acquisition + 1);
            BeginInterval(owner, interval);
            GeometryGeneration = Owner._geometryGeneration;
        }

        long IPhysicsBorrowedQueryLeaseState.AssertCurrent(long acquisition)
        {
            AssertAcquisition(acquisition);
            return GeometryGeneration;
        }

        void IPhysicsBorrowedQueryLeaseState.Release(long acquisition)
        {
            RequireOwnerThread();
            if (acquisition == Acquisition) Dispose();
        }

        SupportFootprintResult IPhysicsBorrowedQueryLeaseState.QueryFootprint(in PhysicsBorrowedQueryLease lease,
            long acquisition, IPhysicsSupportFootprint receiver, in SupportFootprintRequest request,
            Span<SupportFootprintMember> members, Span<ulong> joins, QueryFilter filter)
        {
            AssertAcquisition(acquisition);
            if (!ReferenceEquals(receiver, Owner))
                throw new ArgumentException("The borrower was not issued by this footprint receiver.", nameof(receiver));
            var result = Owner.QuerySupportFootprint(this, request, members, joins, filter);
            return result.Status == CapsuleFeatureStatus.Complete ? result.BindLease(null, lease) : result;
        }

        void IPhysicsBorrowedQueryLeaseState.AssertFootprintCurrent(in PhysicsBorrowedQueryLease lease,
            long acquisition, IPhysicsSupportFootprint receiver, in SupportFootprintResult result)
        {
            AssertAcquisition(acquisition);
            if (!ReferenceEquals(receiver, Owner))
                throw new PhysicsEvidenceCurrentnessException(PhysicsEvidenceCurrentnessFailure.WrongReceiver,
                    result.Origin, result.GeometryGeneration);
            if (!result.BorrowedLease.IsSame(lease))
                throw new PhysicsEvidenceCurrentnessException(PhysicsEvidenceCurrentnessFailure.WrongLease,
                    result.Origin, result.GeometryGeneration);
            Owner.AssertFootprintCurrent(result.BindLease(this), this);
        }

        private void AssertAcquisition(long acquisition)
        {
            RequireOwnerThread();
            ObjectDisposedException.ThrowIf(acquisition != Acquisition, this);
            AssertCurrent();
        }

        protected override bool IsCurrent() => Owner._geometryGeneration == GeometryGeneration;
    }

    private sealed class MutationLease(JoltPhysicsWorld owner, JoltWorldGate.Interval interval)
        : Lease(owner, interval), IPhysicsStaticMutationLease
    {
        public long StaticGeometryGeneration
        {
            get
            {
                AssertCurrent();
                return Owner._staticGeneration;
            }
        }

        protected override bool IsCurrent() => true;
    }
}
