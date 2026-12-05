using System;

namespace KhaozEngine.Physics;

internal interface IPhysicsBorrowedQueryLeaseState
{
    long AssertCurrent(long acquisition);
    void Release(long acquisition);
    PhysicsFootprintEvidence QueryFootprint(in PhysicsBorrowedQueryLease lease, long acquisition,
        IPhysicsSupportFootprint receiver, in SupportFootprintRequest request, Span<SupportFootprintMember> members, Span<ulong> joins, QueryFilter filter);
    void AssertFootprintCurrent(in PhysicsBorrowedQueryLease lease, long acquisition,
        IPhysicsSupportFootprint receiver, in PhysicsFootprintEvidence evidence);
}

internal readonly struct PhysicsBorrowedQueryLease(IPhysicsBorrowedQueryLeaseState state, long acquisition) : IDisposable
{
    private IPhysicsBorrowedQueryLeaseState State { get; } = state;
    private long Acquisition { get; } = acquisition;

    internal bool IsEmpty => State is null;
    internal bool IsSame(in PhysicsBorrowedQueryLease other) =>
        ReferenceEquals(State, other.State) && Acquisition == other.Acquisition;

    internal long GeometryGeneration => State.AssertCurrent(Acquisition);
    internal void AssertCurrent() => State.AssertCurrent(Acquisition);
    internal PhysicsFootprintEvidence QueryFootprint(IPhysicsSupportFootprint receiver, in SupportFootprintRequest request,
        Span<SupportFootprintMember> members, Span<ulong> joins, QueryFilter filter = default) =>
        State.QueryFootprint(this, Acquisition, receiver, request, members, joins, filter);
    internal void AssertFootprintCurrent(IPhysicsSupportFootprint receiver, in PhysicsFootprintEvidence evidence) =>
        State.AssertFootprintCurrent(this, Acquisition, receiver, evidence);
    public void Dispose() => State?.Release(Acquisition);
}
