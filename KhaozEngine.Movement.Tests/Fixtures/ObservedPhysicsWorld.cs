using KhaozEngine.Tests.Physics;
using System;
using System.Numerics;
using KhaozEngine.Physics;

namespace KhaozEngine.Tests.Movement.Fixtures;

// A logical source without the optional static-generation marker, backed by real Bepu read gates.
internal sealed class ObservedPhysicsWorld : PhysicsForwarder, IPhysicsQueryLeaseSource
{
    internal IPhysicsWorld Backend { get; }
    internal int ViewCreations { get; private set; }
    internal int ViewDisposals { get; private set; }
    internal int SourceDisposals { get; private set; }
    internal ObservedPhysicsWorld() : this(PhysicsBackendWorlds.CreateDefault(Vector3.Zero)) { }
    ObservedPhysicsWorld(IPhysicsWorld backend) : base(backend) => Backend = backend;
    public IPhysicsQueryLease AcquireQueryReadLease() => new Read(this, ((IPhysicsQueryLeaseSource)Backend).AcquireQueryReadLease());
    public override IPhysicsWorldQueryView CreateQueryViewExcludingStatics(ReadOnlySpan<StaticHandle> handles)
    {
        ViewCreations++;
        return new View(this, Backend.CreateQueryViewExcludingStatics(handles));
    }
    public override void Dispose() { SourceDisposals++; Backend.Dispose(); }

    sealed class Read(IPhysicsWorld source, IPhysicsQueryLease inner) : IPhysicsQueryLease
    {
        public IPhysicsWorld SourceWorld => source;
        public long GeometryGeneration => inner.GeometryGeneration;
        public Vector3 Origin => inner.Origin;
        public void AssertCurrent() => inner.AssertCurrent();
        public void Dispose() => inner.Dispose();
    }

    sealed class View(ObservedPhysicsWorld owner, IPhysicsWorldQueryView inner) : PhysicsForwarder(inner),
        IPhysicsWorldQueryView, IPhysicsQueryLeaseSource, IPhysicsCapsuleContacts, IPhysicsCapsuleSweep, IPhysicsSupportFootprint
    {
        public IPhysicsWorld SourceWorld => owner;
        public IPhysicsQueryLease AcquireQueryReadLease() => owner.AcquireQueryReadLease();
        public CapsuleContactResult QueryCapsuleContacts(CapsuleShape capsule, Pose pose, float separation,
            Span<CapsuleContact> destination, QueryFilter filter = default) =>
            ((IPhysicsCapsuleContacts)inner).QueryCapsuleContacts(capsule, pose, separation, destination, filter);
        public CapsuleSweepResult SweepCapsuleCertified(CapsuleShape capsule, Pose pose, Vector3 displacement,
            QueryFilter filter = default) => ((IPhysicsCapsuleSweep)inner).SweepCapsuleCertified(capsule, pose, displacement, filter);
        public SupportFootprintResult QuerySupportFootprint(IPhysicsQueryLease lease, in SupportFootprintRequest request,
            Span<SupportFootprintMember> members, Span<ulong> joins, QueryFilter filter = default) =>
            throw new NotSupportedException("The lifecycle observer does not manufacture footprint certificates.");
        public void AssertFootprintCurrent(in SupportFootprintResult result, IPhysicsQueryLease lease) =>
            throw new NotSupportedException("The lifecycle observer does not manufacture footprint certificates.");
        public override void Dispose() { inner.Dispose(); owner.ViewDisposals++; }
    }
}

internal abstract class PhysicsForwarder(IPhysicsWorld inner) : IPhysicsWorld
{
    public Vector3 Origin => inner.Origin;
    public bool CanRebase => inner.CanRebase;
    public StaticHandle AddStatic(PhysicsShape shape, Pose pose, PhysicsMaterial? material = null) => inner.AddStatic(shape, pose, material);
    public void RemoveStatic(StaticHandle handle) => inner.RemoveStatic(handle);
    public DynamicBodyHandle AddDynamic(PhysicsShape shape, Pose pose, DynamicBodyDescription body, PhysicsMaterial? material = null) =>
        inner.AddDynamic(shape, pose, body, material);
    public void RemoveDynamic(DynamicBodyHandle handle) => inner.RemoveDynamic(handle);
    public Pose GetDynamicPose(DynamicBodyHandle handle) => inner.GetDynamicPose(handle);
    public void GetDynamicVelocity(DynamicBodyHandle handle, out Vector3 linear, out Vector3 angular) =>
        inner.GetDynamicVelocity(handle, out linear, out angular);
    public void SetDynamicVelocity(DynamicBodyHandle handle, Vector3 linear, Vector3 angular) => inner.SetDynamicVelocity(handle, linear, angular);
    public bool IsAwake(DynamicBodyHandle handle) => inner.IsAwake(handle);
    public ConstraintHandle AddConstraint(in ConstraintDescription description) => inner.AddConstraint(description);
    public void RemoveConstraint(ConstraintHandle handle) => inner.RemoveConstraint(handle);
    public void SetConstraintTarget(ConstraintHandle handle, float target) => inner.SetConstraintTarget(handle, target);
    public void Step(float dt) => inner.Step(dt);
    public bool Raycast(Vector3 origin, Vector3 direction, float maximum, out RayHit hit, QueryFilter filter = default) =>
        inner.Raycast(origin, direction, maximum, out hit, filter);
    public bool SweepCapsule(CapsuleShape capsule, Pose pose, Vector3 direction, float maximum, out SweepHit hit, QueryFilter filter = default) =>
        inner.SweepCapsule(capsule, pose, direction, maximum, out hit, filter);
    public bool ComputePenetration(CapsuleShape capsule, Pose pose, out Vector3 mtv) => inner.ComputePenetration(capsule, pose, out mtv);
    public virtual IPhysicsWorldQueryView CreateQueryViewExcludingStatics(ReadOnlySpan<StaticHandle> handles) =>
        inner.CreateQueryViewExcludingStatics(handles);
    public void Rebase(Vector3 origin) => inner.Rebase(origin);
    public virtual void Dispose() => inner.Dispose();
}
