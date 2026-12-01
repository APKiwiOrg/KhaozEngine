using System;
using System.Numerics;
using System.Threading;

namespace KhaozEngine.Physics.Jolt;

internal sealed partial class JoltQueryView(JoltPhysicsWorld owner, ulong[] excludedIds) : IPhysicsWorldQueryView,
    IPhysicsConcurrentReadSource, IPhysicsQueryLeaseSource
{
    private bool _disposed;

    public IPhysicsWorld SourceWorld => owner;
    internal ReadOnlySpan<ulong> ExcludedIds => excludedIds;

    public Vector3 Origin
    {
        get
        {
            using var read = owner.EnterQuery(this);
            return SourceWorld.Origin;
        }
    }

    public IPhysicsQueryLease AcquireQueryReadLease()
    {
        IPhysicsQueryLease lease = owner.AcquireQueryReadLease();
        try
        {
            ThrowIfDisposed();
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out RayHit hit, QueryFilter filter = default)
        => owner.RaycastCore(origin, direction, maxDistance, out hit, filter, this);

    public bool SweepCapsule(CapsuleShape capsule, Pose pose, Vector3 direction, float maxDistance, out SweepHit hit,
        QueryFilter filter = default)
        => owner.SweepCapsuleCore(capsule, pose, direction, maxDistance, out hit, filter, this);

    public bool ComputePenetration(CapsuleShape capsule, Pose pose, out Vector3 mtv)
        => owner.ComputePenetrationCore(capsule, pose, out mtv, this);

    public Pose GetDynamicPose(DynamicBodyHandle handle)
    {
        using var read = owner.EnterQuery(this);
        return SourceWorld.GetDynamicPose(handle);
    }

    public void GetDynamicVelocity(DynamicBodyHandle handle, out Vector3 linear, out Vector3 angular)
    {
        using var read = owner.EnterQuery(this);
        SourceWorld.GetDynamicVelocity(handle, out linear, out angular);
    }

    public bool IsAwake(DynamicBodyHandle handle)
    {
        using var read = owner.EnterQuery(this);
        return SourceWorld.IsAwake(handle);
    }

    public StaticHandle AddStatic(PhysicsShape shape, Pose pose, PhysicsMaterial? material = null)
        => throw MutationDenied();

    public void RemoveStatic(StaticHandle handle) => throw MutationDenied();

    public DynamicBodyHandle AddDynamic(PhysicsShape shape, Pose pose, DynamicBodyDescription body,
        PhysicsMaterial? material = null) => throw MutationDenied();

    public void RemoveDynamic(DynamicBodyHandle handle) => throw MutationDenied();

    public void SetDynamicVelocity(DynamicBodyHandle handle, Vector3 linear, Vector3 angular) => throw MutationDenied();

    public ConstraintHandle AddConstraint(in ConstraintDescription description) => throw MutationDenied();

    public void RemoveConstraint(ConstraintHandle handle) => throw MutationDenied();

    public void SetConstraintTarget(ConstraintHandle handle, float target) => throw MutationDenied();

    public void Step(float dt) => throw MutationDenied();

    public void Rebase(Vector3 newOrigin) => throw MutationDenied();

    public IPhysicsWorldQueryView CreateQueryViewExcludingStatics(ReadOnlySpan<StaticHandle> excludedStatics)
        => throw MutationDenied();

    public void Dispose()
    {
        if (!Volatile.Read(ref _disposed))
            owner.DisposeView(this);
    }

    internal void MarkDisposed() => Volatile.Write(ref _disposed, true);

    internal void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private NotSupportedException MutationDenied()
    {
        using var read = owner.EnterQuery(this);
        return new NotSupportedException("Physics query views do not support mutations.");
    }
}
