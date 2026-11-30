using System;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;

namespace KhaozEngine.Tests.Physics.Jolt;

internal sealed class JoltCostQueryMeter(JoltPhysicsWorld world) : IPhysicsWorld, IPhysicsQueryLeaseSource, IPhysicsSupportFootprint
{
    internal readonly record struct QueryCounts(int Footprints, int Sweeps, int Penetrations, int Rays);

    private int _footprints, _sweeps, _penetrations, _rays;

    internal QueryCounts Counts => new(_footprints, _sweeps, _penetrations, _rays);
    internal long AllocatedBytes { get; private set; }
    internal bool CompleteFootprints { get; private set; }
    internal int DistinctProposalPaths { get; private set; }

    internal void Reset()
    {
        _footprints = _sweeps = _penetrations = _rays = 0;
        AllocatedBytes = 0;
        CompleteFootprints = true;
        DistinctProposalPaths = 0;
    }

    public IPhysicsQueryLease AcquireQueryReadLease() => world.AcquireQueryReadLease();

    public SupportFootprintResult QuerySupportFootprint(IPhysicsQueryLease lease, in SupportFootprintRequest request,
        Span<SupportFootprintMember> members, Span<ulong> joins, QueryFilter filter = default)
    {
        _footprints++;
        if (request.AxisProposal.Start.Position != request.FootProposal.Start.Position &&
            request.AxisProposal.Probe.Radius != request.FootProposal.Probe.Radius)
            DistinctProposalPaths++;
        using var measurement = Measure();
        var result = world.QuerySupportFootprint(lease, request, members, joins, filter);
        CompleteFootprints &= result.Status == CapsuleFeatureStatus.Complete && result.Witnesses > 0;
        return result;
    }

    public void AssertFootprintCurrent(in SupportFootprintResult result, IPhysicsQueryLease lease) =>
        world.AssertFootprintCurrent(result, lease);

    public bool SweepCapsule(CapsuleShape capsule, Pose pose, Vector3 direction, float maxDistance, out SweepHit hit,
        QueryFilter filter = default)
    {
        _sweeps++;
        using var measurement = Measure();
        return world.SweepCapsule(capsule, pose, direction, maxDistance, out hit, filter);
    }

    public bool ComputePenetration(CapsuleShape capsule, Pose pose, out Vector3 mtv)
    {
        _penetrations++;
        using var measurement = Measure();
        return world.ComputePenetration(capsule, pose, out mtv);
    }

    public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out RayHit hit, QueryFilter filter = default)
    {
        _rays++;
        using var measurement = Measure();
        return world.Raycast(origin, direction, maxDistance, out hit, filter);
    }

    private Measurement Measure() => new(this, GC.GetAllocatedBytesForCurrentThread());

    private readonly struct Measurement(JoltCostQueryMeter meter, long before) : IDisposable
    {
        public void Dispose() => meter.AllocatedBytes += GC.GetAllocatedBytesForCurrentThread() - before;
    }

    public StaticHandle AddStatic(PhysicsShape shape, Pose pose, PhysicsMaterial? material = null) => throw new NotSupportedException();
    public void RemoveStatic(StaticHandle handle) => throw new NotSupportedException();
    public DynamicBodyHandle AddDynamic(PhysicsShape shape, Pose pose, DynamicBodyDescription body,
        PhysicsMaterial? material = null) => throw new NotSupportedException();
    public void RemoveDynamic(DynamicBodyHandle handle) => throw new NotSupportedException();
    public void SetDynamicVelocity(DynamicBodyHandle handle, Vector3 linear, Vector3 angular) => throw new NotSupportedException();
    public bool IsAwake(DynamicBodyHandle handle) => throw new NotSupportedException();
    public Pose GetDynamicPose(DynamicBodyHandle handle) => throw new NotSupportedException();
    public void GetDynamicVelocity(DynamicBodyHandle handle, out Vector3 linear, out Vector3 angular) => throw new NotSupportedException();
    public ConstraintHandle AddConstraint(in ConstraintDescription description) => throw new NotSupportedException();
    public void RemoveConstraint(ConstraintHandle handle) => throw new NotSupportedException();
    public void SetConstraintTarget(ConstraintHandle handle, float target) => throw new NotSupportedException();
    public void Step(float dt) => throw new NotSupportedException();
    public void Dispose() { }
}
