using System;
using System.Numerics;

namespace KhaozEngine.Physics.Jolt;

public sealed partial class JoltPhysicsWorld
{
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

    private abstract class Lease(JoltPhysicsWorld owner, JoltWorldGate.Interval interval) : IDisposable
    {
        private readonly int _thread = Environment.CurrentManagedThreadId;
        private bool _disposed;

        protected JoltPhysicsWorld Owner => owner;
        public IPhysicsWorld SourceWorld => Owner;
        public Vector3 Origin { get; } = owner._origin;

        public void AssertCurrent()
        {
            RequireOwnerThread();
            ObjectDisposedException.ThrowIf(_disposed, this);
            Owner.RequireLive();
            if (!interval.IsHeld || Owner._origin != Origin || !IsCurrent())
                throw new InvalidOperationException("The physics lease no longer describes its owner.");
        }

        public void Dispose()
        {
            RequireOwnerThread();
            if (_disposed)
                return;
            _disposed = true;
            interval.Dispose();
        }

        private void RequireOwnerThread()
        {
            if (Environment.CurrentManagedThreadId != _thread)
                throw new InvalidOperationException("A physics lease belongs to its acquiring thread.");
        }

        protected abstract bool IsCurrent();
    }

    private sealed class QueryLease(JoltPhysicsWorld owner, JoltWorldGate.Interval interval)
        : Lease(owner, interval), IPhysicsQueryLease
    {
        public long GeometryGeneration { get; } = owner._geometryGeneration;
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
