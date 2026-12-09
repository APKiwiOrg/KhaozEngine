using System;
using System.Numerics;

namespace KhaozEngine.Physics.Jolt;

public sealed partial class JoltPhysicsWorld : IPhysicsTransientQueryLeaseSource
{
    public IPhysicsQueryLease AcquireQueryReadLease() => AcquireQueryReadLease(null);

    internal IPhysicsQueryLease AcquireQueryReadLease(JoltQueryView? view)
    {
        var interval = _gate.EnterRead(explicitLease: true);
        try
        {
            RequireLive();
            view?.ThrowIfDisposed();
            SupportQueryDiagnostics.Record(SupportQueryCounter.PhysicsLeases);
            return new QueryLease(this, interval, view: view);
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
            SupportQueryDiagnostics.Record(SupportQueryCounter.PhysicsLeases);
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

    internal void ObserveQueuedReaderForTests(Action? observer) => _gate.QueuedReaderObserverForTests = observer;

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

    private sealed class QueryLease(JoltPhysicsWorld owner, JoltWorldGate.Interval interval, bool reusable = false,
        JoltQueryView? view = null)
        : Lease(owner, interval, reusable), IPhysicsQueryLease, IPhysicsBorrowedQueryLeaseState
    {
        public bool AuthorizesProofReceiver(IPhysicsWorld receiver) => view is not null
            ? ReferenceEquals(receiver, view)
            : ReferenceEquals(receiver, Owner) ||
                (receiver is JoltQueryView selected && ReferenceEquals(selected.SourceWorld, Owner));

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

        PhysicsFootprintEvidence IPhysicsBorrowedQueryLeaseState.QueryFootprint(in PhysicsBorrowedQueryLease lease,
            long acquisition, IPhysicsSupportFootprint receiver, in SupportFootprintRequest request,
            Span<SupportFootprintMember> members, Span<ulong> joins, QueryFilter filter)
        {
            AssertAcquisition(acquisition);
            if (!ReferenceEquals(receiver, Owner))
                throw new ArgumentException("The borrower was not issued by this footprint receiver.", nameof(receiver));
            var result = Owner.QuerySupportFootprint(this, request, members, joins, filter);
            return result.Status == CapsuleFeatureStatus.Complete ? new(result.BindLease(null), lease) : new(result);
        }

        void IPhysicsBorrowedQueryLeaseState.AssertFootprintCurrent(in PhysicsBorrowedQueryLease lease,
            long acquisition, IPhysicsSupportFootprint receiver, in PhysicsFootprintEvidence evidence)
        {
            AssertAcquisition(acquisition);
            var result = evidence.Result;
            if (!ReferenceEquals(receiver, Owner))
                throw new PhysicsEvidenceCurrentnessException(PhysicsEvidenceCurrentnessFailure.WrongReceiver,
                    result.Origin, result.GeometryGeneration);
            if (!evidence.BorrowedLease.IsSame(lease))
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
